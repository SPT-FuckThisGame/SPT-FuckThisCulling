using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    // xyz are padded world-space half-axes; w stores the matching world center.
    [StructLayout(LayoutKind.Sequential)]
    internal struct BoxAxes
    {
        internal Vector4 x;
        internal Vector4 y;
        internal Vector4 z;
    }

    private sealed partial class Entry
    {
        internal Bounds localBounds;
        internal bool staticBatched, orientedBox;
        internal BoxAxes axes;
    }

    private bool _orientedBounds;
    private BoxAxes[] _boxAxes;
    private ComputeBuffer _axesBounds;
    private static readonly int BoxAxesId = Shader.PropertyToID("BoxAxes");
    private static readonly int OrientedBoxesId = Shader.PropertyToID("OrientedBoxes");

    private static void CaptureBounds(Entry e)
    {
        var renderer = e.renderer;
        e.matrix = renderer.localToWorldMatrix;
        e.rawBounds = renderer.bounds;
        e.localBounds = renderer.localBounds;
        e.staticBatched = renderer.isPartOfStaticBatch;
    }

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

    private void BindBoxAxes(CommandBuffer cb, int kernel)
    {
        cb.SetComputeIntParam(_shader, OrientedBoxesId, _orientedBounds && _axesBounds != null ? 1 : 0);
        if (_axesBounds != null)
            cb.SetComputeBufferParam(_shader, kernel, BoxAxesId, _axesBounds);
    }
}
