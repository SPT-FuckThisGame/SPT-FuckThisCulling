using System;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>Projection helpers shared by the main and the optic query capture: the metric-depth terms and the jitter-stable raster footprint.</summary>
internal static class StableProjection
{
    /// <summary>Extracts the (a,b,c,e) terms that map view depth to NDC depth; zero when the projection is oblique.</summary>
    internal static Vector4 DepthProjectionTerms(ref Matrix4x4 gpuProjection)
    {
        // Scalar NDC depth only identifies view depth when z/w do not depend on view x/y.
        // Unsupported oblique projections disable the metric cap, retaining the NDC bias.
        if (gpuProjection.m20 != 0 || gpuProjection.m21 != 0 || gpuProjection.m30 != 0 || gpuProjection.m31 != 0)
            return Vector4.zero;
        return new Vector4(-gpuProjection.m22, gpuProjection.m23, -gpuProjection.m32, gpuProjection.m33);
    }

    /// <summary>
    /// Returns the rendered projection with the sub-pixel x/y jitter replaced by the stable projection's, or the rendered projection when anything else differs.
    /// The existing shader expands its raster footprint by two full-resolution pixels, so a stable footprint is used only when jitter is within one pixel and
    /// all other projection terms match, retaining coverage of jittered depth.
    /// </summary>
    internal static Matrix4x4 StableQueryProjection(Matrix4x4 rendered, Matrix4x4 stable, int width, int height)
    {
        if (width <= 0 || height <= 0)
            return rendered;
        for (int i = 0; i < 16; i++)
        {
            if (float.IsNaN(stable[i]) || float.IsInfinity(stable[i]) || float.IsNaN(rendered[i]) || float.IsInfinity(rendered[i]))
                return rendered;
            if (i != 8 && i != 9 && Math.Abs(rendered[i] - stable[i]) > 1e-5f)
                return rendered;
        }
        if (Math.Abs(rendered.m02 - stable.m02) * width * .5f > 1f || Math.Abs(rendered.m12 - stable.m12) * height * .5f > 1f)
            return rendered;
        // Never substitute depth/perspective terms, even within the tolerance.
        // Only cancel the subpixel x/y jitter covered by the raster guard.
        rendered.m02 = stable.m02;
        rendered.m12 = stable.m12;
        return rendered;
    }
}
