using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The per-slot query volumes the GPU tests: the box array, the oriented-box axes, the dirty range and the box policy captured at coverage
/// initialization. Box construction reads scale/padding live until a <see cref="CoverageCapture"/> is taken, exactly as before capture existed.
/// </summary>
/// <remarks>
/// Indexed by registry slot and sized to the sealed registry capacity. Main thread only. Writers mark the slot dirty and <see cref="Flush"/> uploads the
/// dirty slots to the GPU buffers; <see cref="UploadAll"/> uploads everything once at commit.
/// </remarks>
internal sealed class QueryBoxes
{
    /// <summary>
    /// One query box as the GPU reads it: a 32-byte, sequentially laid out world-axis box. The field order is the compute-buffer layout and must match
    /// <c>Visibility.compute</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Box
    {
        /// <summary>World-space box center.</summary>
        internal Vector3 center;

        /// <summary>
        /// Raw reason code for the slot. 1 marks a slot the GPU tests as a visible candidate and 0 one it skips; other values are the persisted reason codes
        /// written by lifecycle and audit code (for example 20 for a retired slot).
        /// </summary>
        internal uint valid;

        /// <summary>World-space half extents after scale and padding.</summary>
        internal Vector3 extent;

        /// <summary>
        /// Material kind in the low bits (0 mesh, 1 tree, 2 pane) plus flags: 256 small-object distance eligibility, 512 static padding, 1024 all-materials mesh decal.
        /// </summary>
        internal uint tag;
    }

    /// <summary>
    /// The oriented-box axes for one slot, a 48-byte, sequentially laid out parallel entry to <see cref="Box"/>. xyz are padded world-space half-axes; w stores
    /// the matching world center.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct BoxAxes
    {
        /// <summary>The padded world-space X half-axis in xyz and the world center X in w.</summary>
        internal Vector4 x;

        /// <summary>The padded world-space Y half-axis in xyz and the world center Y in w.</summary>
        internal Vector4 y;

        /// <summary>The padded world-space Z half-axis in xyz and the world center Z in w.</summary>
        internal Vector4 z;
    }

    /// <summary>
    /// Immutable snapshot of every setting read when coverage initializes. Taken only by InitializeCoverageSteps; the detail output size is re-captured
    /// when the prepared camera is replaced.
    /// </summary>
    internal readonly struct CoverageCapture
    {
        /// <summary>The general box scale applied to the half extents.</summary>
        internal readonly float BoxScale;

        /// <summary>The general box padding in metres.</summary>
        internal readonly float BoxPadding;

        /// <summary>The padding for static kind 0 and 2 renderers in metres; a negative value disables it and the general padding applies.</summary>
        internal readonly float StaticBoxPadding;

        /// <summary>Whether oriented boxes are built (<c>Visibility.OrientedBounds</c>); false restores axis-aligned boxes exactly.</summary>
        internal readonly bool OrientedBounds;

        /// <summary>The cap, in metres, on the metric depth bias.</summary>
        internal readonly float DepthBiasMaxMetres;

        /// <summary>The detail policy mode clamped to 0 to 2; 0 disables it.</summary>
        internal readonly int DetailMode;

        /// <summary>The detail policy distance setting.</summary>
        internal readonly float DetailDistance;

        /// <summary>The detail policy diameter setting.</summary>
        internal readonly float DetailDiameter;

        /// <summary>The detail policy visible-area setting.</summary>
        internal readonly float DetailVisibleArea;

        /// <summary>The held-item glimpse area setting.</summary>
        internal readonly float HeldGlimpseArea;

        /// <summary>The detail output size in pixels at the capture point. A non-positive component disables the detail policy.</summary>
        internal readonly Vector2 DetailOutputSize;

        /// <summary>Whether the small-object distance policy tags boxes.</summary>
        internal readonly bool SmallDistanceEnabled;

        /// <summary>The small-object diameter threshold in metres; a box whose diagonal is at most this gets tag bit 256.</summary>
        internal readonly float SmallDiameter;

        /// <summary>The small-object distance setting.</summary>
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

        /// <summary>The value before the first capture: every value zero except the inherited static padding default of -1 (disabled).</summary>
        internal static CoverageCapture Uncaptured => new(0f, 0f, -1f, false, 0f, 0, 0f, 0f, 0f, 0f, default, false, 0f, 0f);

        /// <summary>Reads every captured setting from the live settings.</summary>
        /// <param name="s">The plugin settings.</param>
        /// <param name="mode">The active test mode; the detail policy applies in <see cref="TestMode.D"/> or while preparing, otherwise <see cref="DetailMode"/> is 0.</param>
        /// <param name="preparing">Whether the capture happens during preparation; the detail policy then applies regardless of <paramref name="mode"/>.</param>
        /// <param name="detailOutputSize">The caller's <c>DetailDisplaySize()</c>, evaluated at the capture point. A non-positive size disables the detail policy.</param>
        /// <returns>The snapshot.</returns>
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

        /// <summary>Copies the snapshot with a new detail output size. Every other value, including <see cref="DetailMode"/>, is kept.</summary>
        /// <param name="detailOutputSize">The new detail output size in pixels.</param>
        /// <returns>The adjusted copy; this value is unchanged.</returns>
        internal CoverageCapture WithDetailOutputSize(Vector2 detailOutputSize) => new(BoxScale, BoxPadding, StaticBoxPadding, OrientedBounds,
            DepthBiasMaxMetres, DetailMode, DetailDistance, DetailDiameter, DetailVisibleArea, HeldGlimpseArea, detailOutputSize,
            SmallDistanceEnabled, SmallDiameter, SmallDistance);
    }

    /// <summary>What one <see cref="Flush"/> uploaded, for the caller's metrics.</summary>
    internal readonly struct FlushStats
    {
        /// <summary>The number of dirty slots that were flushed.</summary>
        internal readonly int Entries;

        /// <summary>The number of contiguous buffer ranges uploaded.</summary>
        internal readonly int Ranges;

        /// <summary>The number of buffer elements uploaded, including unchanged slots between merged neighbours.</summary>
        internal readonly int Elements;

        /// <summary>Creates the stats of one flush.</summary>
        internal FlushStats(int entries, int ranges, int elements)
        {
            Entries = entries;
            Ranges = ranges;
            Elements = elements;
        }
    }

    private readonly PluginSettings _settings;
    private readonly List<int> _dirty = [];
    private Box[] _boxes;
    private BoxAxes[] _axes;
    private bool[] _oriented;
    private bool[] _boundsDirty;
    private CoverageCapture _coverage = CoverageCapture.Uncaptured;
    private bool _captured;

    /// <summary>Creates empty storage; nothing is readable until <see cref="Allocate"/> (or <see cref="AllocateBoxes"/> and <see cref="AllocateAxes"/>).</summary>
    /// <param name="settings">The settings read live for box policy until a capture is taken.</param>
    internal QueryBoxes(PluginSettings settings)
    {
        _settings = settings;
    }

    #region Allocation and capture

    /// <summary>The number of slots the box array holds; 0 before <see cref="AllocateBoxes"/>.</summary>
    internal int Capacity => _boxes == null ? 0 : _boxes.Length;

    /// <summary>Whether the box array exists.</summary>
    internal bool IsAllocated => _boxes != null;

    /// <summary>Whether the oriented-axes array exists. Allocated separately from the boxes, so it can lag <see cref="IsAllocated"/> during staged startup.</summary>
    internal bool AxesAllocated => _axes != null;

    /// <summary>The captured box policy, or <see cref="CoverageCapture.Uncaptured"/> before <see cref="Capture"/>.</summary>
    internal CoverageCapture Coverage => _coverage;

    /// <summary>Whether a <see cref="CoverageCapture"/> has been taken; from then on box construction reads the capture instead of live settings.</summary>
    internal bool Captured => _captured;

    /// <summary>Allocates the box array, replacing any previous one (all slots zeroed).</summary>
    /// <param name="capacity">The sealed registry slot capacity.</param>
    internal void AllocateBoxes(int capacity) => _boxes = new Box[capacity];

    /// <summary>Allocates the oriented axes, the per-slot oriented flags and the per-slot dirty flags, replacing any previous ones.</summary>
    /// <param name="capacity">The sealed registry slot capacity.</param>
    internal void AllocateAxes(int capacity)
    {
        _axes = new BoxAxes[capacity];
        _oriented = new bool[capacity];
        _boundsDirty = new bool[capacity];
    }

    /// <summary>Allocates boxes and axes together.</summary>
    /// <param name="capacity">The sealed registry slot capacity.</param>
    internal void Allocate(int capacity)
    {
        AllocateBoxes(capacity);
        AllocateAxes(capacity);
    }

    /// <summary>Stores the box policy snapshot and switches box construction from live settings to it.</summary>
    /// <param name="capture">The snapshot from <see cref="CoverageCapture.Capture"/>.</param>
    internal void Capture(in CoverageCapture capture)
    {
        _coverage = capture;
        _captured = true;
    }

    /// <summary>Re-captures only the detail output size, when the prepared camera is replaced.</summary>
    /// <param name="size">The new detail output size in pixels.</param>
    internal void RefreshDetailOutputSize(Vector2 size) => _coverage = _coverage.WithDetailOutputSize(size);

    #endregion

    #region Per-slot reads and writes

    /// <summary>The slot's box, by value.</summary>
    internal Box Get(int slot) => _boxes[slot];

    /// <summary>The slot's raw reason code (<see cref="Box.valid"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal uint Valid(int slot) => _boxes[slot].valid;

    /// <summary>The slot's kind and flag bits (<see cref="Box.tag"/>).</summary>
    internal uint Tag(int slot) => _boxes[slot].tag;

    /// <summary>Whether the slot's axes came from an accepted oriented box (see <see cref="TryOrientedAxes"/>); false means the axes are the axis-aligned fallback.</summary>
    internal bool IsOriented(int slot) => _oriented[slot];

    /// <summary>The slot's oriented axes, by value.</summary>
    internal BoxAxes Axes(int slot) => _axes[slot];

    /// <summary>Stores a box without marking the slot dirty; the caller calls <see cref="MarkDirty"/>.</summary>
    internal void Set(int slot, in Box box) => _boxes[slot] = box;

    /// <summary>Sets the slot's raw reason code without marking the slot dirty; the caller calls <see cref="MarkDirty"/>.</summary>
    internal void SetValid(int slot, uint valid) => _boxes[slot].valid = valid;

    /// <summary>
    /// Builds the query box for a slot's geometry and records whether it is oriented (and its axes). Reads scale and padding from the
    /// <see cref="CoverageCapture"/> once captured, live settings before. Writes the slot's oriented flag and axes but not the box array; the caller stores the result with <see cref="Set"/>.
    /// </summary>
    /// <param name="slot">The registry slot.</param>
    /// <param name="b">The renderer's world bounds.</param>
    /// <param name="visibleCandidate">The caller's eligibility verdict; becomes <see cref="Box.valid"/> 1 or 0.</param>
    /// <param name="kind">The material kind, written to the low tag bits.</param>
    /// <param name="decal">Whether to set the decal tag bit (1024).</param>
    /// <param name="dynamic">Whether the renderer is dynamic; dynamic renderers never take the static padding.</param>
    /// <param name="local">The renderer's local-space bounds, for the oriented box.</param>
    /// <param name="matrix">The renderer's local-to-world matrix, for the oriented box.</param>
    /// <param name="staticBatched">Whether the renderer is part of a static batch, which rules out an oriented box.</param>
    /// <returns>The box; its <c>tag</c> carries the small-object (256) and static-padding (512) bits as the policy decides.</returns>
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

    #endregion

    #region Dirty range and upload

    /// <summary>Queues the slot for the next <see cref="Flush"/>. Idempotent until that flush.</summary>
    internal void MarkDirty(int slot)
    {
        if (_boundsDirty[slot])
            return;
        _boundsDirty[slot] = true;
        _dirty.Add(slot);
    }

    /// <summary>
    /// Uploads every dirty slot, merging neighbours up to 16 lanes apart into one range, and clears the dirty set.
    /// </summary>
    /// <param name="bounds">The GPU buffer that mirrors the box array.</param>
    /// <param name="axes">The GPU buffer that mirrors the axes array; null skips the axes upload.</param>
    /// <returns>What was uploaded; default (all zero) when nothing was dirty.</returns>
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

    /// <summary>Uploads the whole box and axes arrays at commit. Does not touch the dirty set.</summary>
    /// <param name="bounds">The GPU buffer that mirrors the box array.</param>
    /// <param name="axes">The GPU buffer that mirrors the axes array.</param>
    internal void UploadAll(ComputeBuffer bounds, ComputeBuffer axes)
    {
        bounds.SetData(_boxes);
        axes.SetData(_axes);
    }

    #endregion

    #region Oriented bounds

    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
    private static Vector3 Abs(Vector3 value) => new(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));
    private static BoxAxes PackAxes(Vector3 x, Vector3 y, Vector3 z, Vector3 center) => new()
    {
        x = new Vector4(x.x, x.y, x.z, center.x),
        y = new Vector4(y.x, y.y, y.z, center.y),
        z = new Vector4(z.x, z.y, z.z, center.z)
    };

    /// <summary>
    /// Builds the oriented box axes for a renderer. <paramref name="axes"/> always receives a usable value: the world-axis fallback (the padded, scaled raw extents
    /// on the world axes around the raw center) unless every validity check passes. Any non-finite input, a degenerate or non-orthogonal basis, a projective
    /// matrix, or an oriented envelope that disagrees with the raw world bounds (custom larger or shifted bounds must not silently narrow proof) rejects the oriented box.
    /// </summary>
    /// <param name="local">The renderer's local-space bounds.</param>
    /// <param name="matrix">The renderer's local-to-world matrix.</param>
    /// <param name="raw">The renderer's world-space bounds.</param>
    /// <param name="scale">The box scale; must be finite and positive.</param>
    /// <param name="padding">The padding in metres; must be finite and nonnegative. Applied to every axis.</param>
    /// <param name="enabled">Whether oriented boxes are enabled; false returns the fallback.</param>
    /// <param name="staticBatched">Whether the renderer is part of a static batch; true returns the fallback.</param>
    /// <param name="axes">The padded world half-axes and world center, oriented on success, the fallback otherwise.</param>
    /// <returns>True when <paramref name="axes"/> is an accepted oriented box.</returns>
    internal static bool TryOrientedAxes(Bounds local, Matrix4x4 matrix, Bounds raw, float scale, float padding, bool enabled, bool staticBatched, out BoxAxes axes)
    {
        var fallback = raw.extents * scale + Vector3.one * padding;
        axes = PackAxes(new Vector3(fallback.x, 0, 0), new Vector3(0, fallback.y, 0), new Vector3(0, 0, fallback.z), raw.center);
        if (!enabled || staticBatched || !Finite(scale) || scale <= 0 || !Finite(padding) || padding < 0 ||
            !Finite(raw.center) || !Finite(raw.extents) || !Finite(local.center) || !Finite(local.extents) ||
            local.extents.x <= 0 || local.extents.y <= 0 || local.extents.z <= 0)
        {
            return false;
        }

        for (int i = 0; i < 16; i++)
        {
            if (!Finite(matrix[i]))
                return false;
        }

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
        {
            return false;
        }

        x += nx * padding;
        y += ny * padding;
        z += nz * padding;
        if (!Finite(x) || !Finite(y) || !Finite(z))
            return false;
        axes = PackAxes(x, y, z, center);
        return true;
    }

    #endregion
}
