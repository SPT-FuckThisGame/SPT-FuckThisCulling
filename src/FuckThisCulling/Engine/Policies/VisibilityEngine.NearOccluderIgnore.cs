using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private static readonly int NearIgnoreEnabledId = Shader.PropertyToID("NearIgnoreEnabled");
    private static readonly int NearIgnoreRawDepthId = Shader.PropertyToID("NearIgnoreRawDepth");
    private static readonly int NearIgnoreRectId = Shader.PropertyToID("NearIgnoreRect");
    // Allocated on first bind; reflection-built engines skip field initializers.
    private int[] _nearIgnoreRect;
    // Shader scalars are global, not per kernel, so every command buffer that dispatches a copy/query/merge kernel binds them: a skipped bind would leak the previous dispatch's values.
    // Bound disabled (enabled 0, empty rect) for optic evaluation (slot may then be null), outside mode D, with a zero setting, or with an unusable projection/source size.
    private void BindNearIgnore(CommandBuffer cb, Slot slot, bool optic)
    {
        if (_nearIgnoreRect == null)
            _nearIgnoreRect = new int[4];
        float raw = 0;
        bool on = false;
        if (!optic && _host.Mode == TestMode.D)
        {
            float metres = ClampSetting(_host.NearIgnoreDepth?.Value ?? 0f, 0f, 1.5f, 0f);
            float widthPercent = ClampSetting(_host.NearIgnoreWidth?.Value ?? 0f, 0f, 100f, 0f);
            float heightPercent = ClampSetting(_host.NearIgnoreHeight?.Value ?? 0f, 0f, 100f, 0f);
            on = TryNearIgnore(slot.sourceDepthProjection, SystemInfo.usesReversedZBuffer, metres, widthPercent, heightPercent, _width, _height, _nearIgnoreRect, out raw);
        }
        if (!on)
        {
            raw = 0;
            Array.Clear(_nearIgnoreRect, 0, 4);
        }
        cb.SetComputeIntParam(_shader, NearIgnoreEnabledId, on ? 1 : 0);
        cb.SetComputeFloatParam(_shader, NearIgnoreRawDepthId, raw);
        cb.SetComputeIntParams(_shader, NearIgnoreRectId, _nearIgnoreRect);
    }
    // Raw depth of view depth `metres` via z=(a*d+b)/(c*d+e) with (a,b,c,e)=DepthProjection, plus the centred source-pixel rectangle (x0,y0,x1,y1; max exclusive; pixel centres inside).
    // False (feature off) for a zero/NaN setting, a non-finite or degenerate projection, a projection whose depth slope contradicts the Z convention, or an empty rectangle.
    internal static bool TryNearIgnore(Vector4 projection, bool reversed, float metres, float widthPercent, float heightPercent, int width, int height, int[] rect, out float rawDepth)
    {
        rawDepth = 0;
        if (!(metres > 0) || !(widthPercent > 0) || !(heightPercent > 0) || width <= 0 || height <= 0 || rect == null || rect.Length < 4)
            return false;
        double a = projection.x, b = projection.y, c = projection.z, e = projection.w, d = metres, det = a * e - b * c, w = c * d + e;
        if (double.IsNaN(det) || double.IsInfinity(det) || !(w > 0) || double.IsInfinity(w))
            return false;
        // dz/dd=det/w^2 must be negative in reversed Z and positive otherwise, or the shader's nearer-than comparison would be inverted.
        if (reversed ? !(det < 0) : !(det > 0))
            return false;
        double z = (a * d + b) / w;
        if (double.IsNaN(z) || double.IsInfinity(z))
            return false;
        NearIgnoreSpan(width, widthPercent, out int x0, out int x1);
        NearIgnoreSpan(height, heightPercent, out int y0, out int y1);
        if (x1 <= x0 || y1 <= y0)
            return false;
        rect[0] = x0;
        rect[1] = y0;
        rect[2] = x1;
        rect[3] = y1;
        rawDepth = (float)Math.Min(1.0, Math.Max(0.0, z));
        return true;
    }
    private static void NearIgnoreSpan(int size, float percent, out int lo, out int hi)
    {
        double half = size * Math.Min(percent, 100f) / 200.0, centre = size * .5;
        lo = Math.Max(0, (int)Math.Ceiling(centre - half - .5));
        hi = Math.Min(size, (int)Math.Ceiling(centre + half - .5));
    }
}
