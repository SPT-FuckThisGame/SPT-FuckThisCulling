using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UnityEngine;

namespace FuckThisCulling.Engine;

// The per-slot query volumes the GPU tests: the box array, the oriented-box axes, the dirty range and the box policy captured at coverage
// initialization. Box construction reads scale/padding live until a CoverageCapture is taken, exactly as before capture existed.
internal sealed class QueryBoxes
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Box
    {
        internal Vector3 center;
        internal uint valid;
        internal Vector3 extent;
        internal uint tag;
    }

    // xyz are padded world-space half-axes; w stores the matching world center.
    [StructLayout(LayoutKind.Sequential)]
    internal struct BoxAxes
    {
        internal Vector4 x;
        internal Vector4 y;
        internal Vector4 z;
    }

    // Immutable snapshot of every setting read when coverage initializes. Taken only by InitializeCoverageSteps; the detail output size is re-captured
    // when the prepared camera is replaced.
    internal readonly struct CoverageCapture
    {
        internal readonly float BoxScale;
        internal readonly float BoxPadding;
        internal readonly float StaticBoxPadding;
        internal readonly bool OrientedBounds;
        internal readonly float DepthBiasMaxMetres;
        internal readonly int DetailMode;
        internal readonly float DetailDistance;
        internal readonly float DetailDiameter;
        internal readonly float DetailVisibleArea;
        internal readonly float HeldGlimpseArea;
        internal readonly Vector2 DetailOutputSize;
        internal readonly bool SmallDistanceEnabled;
        internal readonly float SmallDiameter;
        internal readonly float SmallDistance;

        private CoverageCapture(float boxScale, float boxPadding, float staticBoxPadding, bool orientedBounds, float depthBiasMaxMetres, int detailMode,
            float detailDistance, float detailDiameter, float detailVisibleArea, float heldGlimpseArea, Vector2 detailOutputSize,
            bool smallDistanceEnabled, float smallDiameter, float smallDistance)
        {
            BoxScale = boxScale;
            BoxPadding = boxPadding;
            StaticBoxPadding = staticBoxPadding;
            OrientedBounds = orientedBounds;
            DepthBiasMaxMetres = depthBiasMaxMetres;
            DetailMode = detailMode;
            DetailDistance = detailDistance;
            DetailDiameter = detailDiameter;
            DetailVisibleArea = detailVisibleArea;
            HeldGlimpseArea = heldGlimpseArea;
            DetailOutputSize = detailOutputSize;
            SmallDistanceEnabled = smallDistanceEnabled;
            SmallDiameter = smallDiameter;
            SmallDistance = smallDistance;
        }

        // Before the first capture: every value zero except the inherited static padding default of -1 (disabled).
        internal static CoverageCapture Uncaptured => new CoverageCapture(0f, 0f, -1f, false, 0f, 0, 0f, 0f, 0f, 0f, default, false, 0f, 0f);

        // detailOutputSize is the caller's DetailDisplaySize(), evaluated at the capture point. A non-positive size disables the detail policy.
        internal static CoverageCapture Capture(PluginSettings s, TestMode mode, bool preparing, Vector2 detailOutputSize)
        {
            float boxScale = s.BoundsScale.Value;
            float boxPadding = s.BoundsPadding.Value;
            float staticBoxPadding = s.StaticBoundsPadding.Value;
            bool orientedBounds = s.OrientedBounds.Value;
            float depthBiasMaxMetres = s.DepthBiasMaxMetres.Value;
            int detailMode = (preparing || mode == TestMode.D)
                ? Math.Min(2, Math.Max(0, (int)s.DetailPolicy.Value))
                : 0;
            float detailDistance = s.DetailDistance.Value;
            float detailDiameter = s.DetailDiameter.Value;
            float detailVisibleArea = s.DetailVisibleArea.Value;
            float heldGlimpseArea = s.HeldGlimpseArea.Value;
            if (detailOutputSize.x <= 0 || detailOutputSize.y <= 0)
                detailMode = 0;
            return new CoverageCapture(boxScale, boxPadding, staticBoxPadding, orientedBounds, depthBiasMaxMetres, detailMode, detailDistance, detailDiameter,
                detailVisibleArea, heldGlimpseArea, detailOutputSize, s.SmallObjectDistanceCull.Value, s.SmallObjectDiameter.Value, s.SmallObjectDistance.Value);
        }

        internal CoverageCapture WithDetailOutputSize(Vector2 detailOutputSize) => new CoverageCapture(BoxScale, BoxPadding, StaticBoxPadding, OrientedBounds,
            DepthBiasMaxMetres, DetailMode, DetailDistance, DetailDiameter, DetailVisibleArea, HeldGlimpseArea, detailOutputSize,
            SmallDistanceEnabled, SmallDiameter, SmallDistance);
    }

    // What one Flush uploaded, for the caller's metrics.
    internal readonly struct FlushStats
    {
        internal readonly int Entries;
        internal readonly int Ranges;
        internal readonly int Elements;

        internal FlushStats(int entries, int ranges, int elements)
        {
            Entries = entries;
            Ranges = ranges;
            Elements = elements;
        }
    }

    private readonly PluginSettings _settings;
    private readonly List<int> _dirty = new List<int>();
    private Box[] _boxes;
    private BoxAxes[] _axes;
    private bool[] _oriented;
    private bool[] _boundsDirty;
    private CoverageCapture _coverage = CoverageCapture.Uncaptured;
    private bool _captured;

    internal QueryBoxes(PluginSettings settings)
    {
        _settings = settings;
    }

    internal int Capacity => _boxes == null ? 0 : _boxes.Length;
    internal bool IsAllocated => _boxes != null;
    internal bool AxesAllocated => _axes != null;
    internal CoverageCapture Coverage => _coverage;
    internal bool Captured => _captured;

    internal void AllocateBoxes(int capacity) => _boxes = new Box[capacity];

    internal void AllocateAxes(int capacity)
    {
        _axes = new BoxAxes[capacity];
        _oriented = new bool[capacity];
        _boundsDirty = new bool[capacity];
    }

    internal void Allocate(int capacity)
    {
        AllocateBoxes(capacity);
        AllocateAxes(capacity);
    }

    internal void Capture(in CoverageCapture capture)
    {
        _coverage = capture;
        _captured = true;
    }

    internal void RefreshDetailOutputSize(Vector2 size) => _coverage = _coverage.WithDetailOutputSize(size);

    // ---- Per-slot reads and writes ------------------------------------------------------------------------------------------------

    internal Box Get(int slot) => _boxes[slot];
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal uint Valid(int slot) => _boxes[slot].valid;
    internal uint Tag(int slot) => _boxes[slot].tag;
    internal bool IsOriented(int slot) => _oriented[slot];
    internal BoxAxes Axes(int slot) => _axes[slot];
    internal void Set(int slot, in Box box) => _boxes[slot] = box;
    internal void SetValid(int slot, uint valid) => _boxes[slot].valid = valid;

    // Builds the query box for a slot's geometry and records whether it is oriented (and its axes). visibleCandidate is the caller's eligibility verdict.
    internal Box MakeBox(int slot, Bounds b, bool visibleCandidate, byte kind, bool decal, bool dynamic, Bounds local, Matrix4x4 matrix, bool staticBatched)
    {
        uint tag = kind;
        if (decal)
            tag |= 1024u;
        if (_coverage.SmallDistanceEnabled && b.extents.magnitude * 2 <= _coverage.SmallDiameter)
            tag |= 256;
        float staticPadding = _captured ? _coverage.StaticBoxPadding : _settings.StaticBoundsPadding.Value;
        bool useStaticPadding = staticPadding >= 0 && !dynamic && (kind == 0 || kind == 2);
        if (useStaticPadding)
            tag |= 512;
        float scale = _captured ? _coverage.BoxScale : _settings.BoundsScale.Value;
        float padding = useStaticPadding ? staticPadding : _captured ? _coverage.BoxPadding : _settings.BoundsPadding.Value;
        _oriented[slot] = TryOrientedAxes(local, matrix, b, scale, padding, _coverage.OrientedBounds, staticBatched, out _axes[slot]);
        return new Box { center = b.center, extent = b.extents * scale + Vector3.one * padding, tag = tag, valid = visibleCandidate ? 1u : 0u };
    }

    // ---- Dirty range and upload ---------------------------------------------------------------------------------------------------

    internal void MarkDirty(int slot)
    {
        if (_boundsDirty[slot])
            return;
        _boundsDirty[slot] = true;
        _dirty.Add(slot);
    }

    // Uploads every dirty slot, merging neighbours up to 16 lanes apart into one range, and clears the dirty set.
    internal FlushStats Flush(ComputeBuffer bounds, ComputeBuffer axes)
    {
        if (_dirty.Count == 0)
            return default;
        int entries = _dirty.Count, ranges = 0, elements = 0;
        _dirty.Sort();
        int first = _dirty[0];
        int last = first;
        for (int i = 1; i < _dirty.Count; i++)
        {
            int next = _dirty[i];
            if (next - last <= 16)
            {
                last = next;
                continue;
            }

            bounds.SetData(_boxes, first, first, last - first + 1);
            axes?.SetData(_axes, first, first, last - first + 1);
            ranges++;
            elements += last - first + 1;
            first = last = next;
        }
        bounds.SetData(_boxes, first, first, last - first + 1);
        axes?.SetData(_axes, first, first, last - first + 1);
        ranges++;
        elements += last - first + 1;
        foreach (int slot in _dirty)
            _boundsDirty[slot] = false;
        _dirty.Clear();
        return new FlushStats(entries, ranges, elements);
    }

    // Whole-array upload at commit.
    internal void UploadAll(ComputeBuffer bounds, ComputeBuffer axes)
    {
        bounds.SetData(_boxes);
        axes.SetData(_axes);
    }

    // ---- Oriented bounds --------------------------------------------------------------------------------------------------------

    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
    private static Vector3 Abs(Vector3 value) => new Vector3(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));
    private static BoxAxes PackAxes(Vector3 x, Vector3 y, Vector3 z, Vector3 center) => new BoxAxes
    {
        x = new Vector4(x.x, x.y, x.z, center.x),
        y = new Vector4(y.x, y.y, y.z, center.y),
        z = new Vector4(z.x, z.y, z.z, center.z)
    };

    internal static bool TryOrientedAxes(Bounds local, Matrix4x4 matrix, Bounds raw, float scale, float padding, bool enabled, bool staticBatched, out BoxAxes axes)
    {
        var fallback = raw.extents * scale + Vector3.one * padding;
        axes = PackAxes(new Vector3(fallback.x, 0, 0), new Vector3(0, fallback.y, 0), new Vector3(0, 0, fallback.z), raw.center);
        if (!enabled || staticBatched || !Finite(scale) || scale <= 0 || !Finite(padding) || padding < 0 ||
            !Finite(raw.center) || !Finite(raw.extents) || !Finite(local.center) || !Finite(local.extents) ||
            local.extents.x <= 0 || local.extents.y <= 0 || local.extents.z <= 0)
            return false;
        for (int i = 0; i < 16; i++)
            if (!Finite(matrix[i]))
                return false;
        if (matrix.m30 != 0 || matrix.m31 != 0 || matrix.m32 != 0 || matrix.m33 != 1)
            return false;
        var center = matrix.MultiplyPoint3x4(local.center);
        var extent = local.extents * scale;
        var x = matrix.MultiplyVector(new Vector3(extent.x, 0, 0));
        var y = matrix.MultiplyVector(new Vector3(0, extent.y, 0));
        var z = matrix.MultiplyVector(new Vector3(0, 0, extent.z));
        float lx = x.magnitude, ly = y.magnitude, lz = z.magnitude;
        if (!Finite(center) || !Finite(x) || !Finite(y) || !Finite(z) || !Finite(lx) || !Finite(ly) || !Finite(lz) || lx <= 1e-6f || ly <= 1e-6f || lz <= 1e-6f)
            return false;
        var nx = x / lx;
        var ny = y / ly;
        var nz = z / lz;
        if (Mathf.Abs(Vector3.Dot(nx, ny)) > 1e-3f || Mathf.Abs(Vector3.Dot(nx, nz)) > 1e-3f || Mathf.Abs(Vector3.Dot(ny, nz)) > 1e-3f)
            return false;
        // Require both-way agreement with the unpadded scaled world AABB;
        // custom larger or shifted world bounds must not silently narrow proof.
        // Full padding on every axis contains the mesh plus a padding ball,
        // even when its corner envelope extends beyond the padded AABB gates.
        var envelope = Abs(x) + Abs(y) + Abs(z);
        var expected = raw.extents * scale;
        const float epsilon = 1e-3f;
        if (!Finite(envelope) || !Finite(expected) || !Finite(fallback) ||
            Mathf.Abs(center.x - raw.center.x) + Mathf.Abs(envelope.x - expected.x) > epsilon ||
            Mathf.Abs(center.y - raw.center.y) + Mathf.Abs(envelope.y - expected.y) > epsilon ||
            Mathf.Abs(center.z - raw.center.z) + Mathf.Abs(envelope.z - expected.z) > epsilon)
            return false;
        x += nx * padding;
        y += ny * padding;
        z += nz * padding;
        if (!Finite(x) || !Finite(y) || !Finite(z))
            return false;
        axes = PackAxes(x, y, z, center);
        return true;
    }
}
