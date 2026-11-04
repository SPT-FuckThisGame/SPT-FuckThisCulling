using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

/// <summary>
/// The near-occluder ignore binding: a centred source-pixel rectangle whose depths nearer than a metric distance read as a metric range cap instead (they still occlude beyond it).
/// </summary>
internal sealed class NearOccluderIgnore
{
    private readonly PluginSettings _settings;
    private readonly IEngineHost _host;
    // Allocated on first bind, not at construction.
    private int[] _nearIgnoreRect;

    /// <summary>Creates the binding over the live settings.</summary>
    /// <param name="settings">Source of the near-ignore settings.</param>
    /// <param name="host">Supplies the A/D mode.</param>
    internal NearOccluderIgnore(PluginSettings settings, IEngineHost host)
    {
        _settings = settings;
        _host = host;
    }

    #region Binding

    /// <summary>
    /// Binds the ignore flag, raw depth threshold, range-cap raw depth and rectangle for one dispatch set, always (disabled values when the feature is off). Shader scalars are global, not per
    /// kernel, so every command buffer that dispatches a copy/query/merge kernel binds them: a skipped bind would leak the previous dispatch's values.
    /// Bound disabled (enabled 0, empty rect) when the caller asks for it (optic evaluation, or the FPS dispatch while the optic is live; slot may then be null), outside mode D,
    /// with a zero setting, or with an unusable projection/source size.
    /// </summary>
    /// <param name="cb">Command buffer being recorded.</param>
    /// <param name="shader">The Hi-Z compute shader.</param>
    /// <param name="slot">The slot whose depth projection converts the metric distances; null allowed when <paramref name="disabled"/>.</param>
    /// <param name="width">Source width in pixels; unread when <paramref name="disabled"/>.</param>
    /// <param name="height">Source height in pixels; unread when <paramref name="disabled"/>.</param>
    /// <param name="disabled">True to bind the disabled values: the optic evaluation never uses the ignore box, and neither does the FPS dispatch while the optic is live.</param>
    internal void BindNearIgnore(CommandBuffer cb, ComputeShader shader, QuerySlot slot, int width, int height, bool disabled)
    {
        _nearIgnoreRect ??= new int[4];
        float raw = 0;
        float rangeRaw = 0;
        bool on = false;
        if (!disabled && _host.Mode == TestMode.D)
        {
            float metres = DecalPolicy.ClampSetting(_settings.NearIgnoreDepth.Value, 0f, 1.5f, 0f);
            float rangeMetres = DecalPolicy.ClampSetting(_settings.NearIgnoreRange.Value, 10f, 100f, SettingDefaults.NearIgnoreRangeMetres);
            float widthPercent = DecalPolicy.ClampSetting(_settings.NearIgnoreWidth.Value, 0f, 100f, 0f);
            float heightPercent = DecalPolicy.ClampSetting(_settings.NearIgnoreHeight.Value, 0f, 100f, 0f);
            on = TryNearIgnore(slot.sourceDepthProjection, ShaderIds.ReversedZ, metres, rangeMetres, widthPercent, heightPercent, width, height, _nearIgnoreRect, out raw, out rangeRaw);
        }
        if (!on)
        {
            raw = 0;
            rangeRaw = 0;
            Array.Clear(_nearIgnoreRect, 0, 4);
        }
        cb.SetComputeIntParam(shader, ShaderIds.NearIgnoreEnabledId, on ? 1 : 0);
        cb.SetComputeFloatParam(shader, ShaderIds.NearIgnoreRawDepthId, raw);
        cb.SetComputeFloatParam(shader, ShaderIds.NearIgnoreRangeRawDepthId, rangeRaw);
        cb.SetComputeIntParams(shader, ShaderIds.NearIgnoreRectId, _nearIgnoreRect);
    }

    #endregion

    #region Geometry

    /// <summary>
    /// Computes the raw depths of the ignore threshold and of the range cap plus the centred pixel rectangle; false disables the feature. The raw depth of view depth <c>d</c> is
    /// <c>z=(a*d+b)/(c*d+e)</c> with <c>(a,b,c,e)=DepthProjection</c>, evaluated for <c>metres</c> (the threshold) and <c>rangeMetres</c> (what a near-ignored sample reads as); the rectangle is
    /// <c>(x0,y0,x1,y1)</c> in source pixels (max exclusive; pixel centres inside).
    /// False (feature off) for a zero/NaN setting, a range that is not farther than the threshold, a non-finite or degenerate projection (for either distance), a projection whose depth slope
    /// contradicts the Z convention, or an empty rectangle. <paramref name="rect"/> is written only on success.
    /// </summary>
    /// <param name="projection">The slot's depth projection terms <c>(a,b,c,e)</c>.</param>
    /// <param name="reversed">Whether the depth buffer is reversed-Z.</param>
    /// <param name="metres">Linear view depth threshold nearer than which a sample is ignored.</param>
    /// <param name="rangeMetres">Linear view depth an ignored sample reads as; must exceed <paramref name="metres"/>.</param>
    /// <param name="widthPercent">Centred box width as a percentage of <paramref name="width"/>.</param>
    /// <param name="heightPercent">Centred box height as a percentage of <paramref name="height"/>.</param>
    /// <param name="width">Source width in pixels.</param>
    /// <param name="height">Source height in pixels.</param>
    /// <param name="rect">Receives <c>(x0,y0,x1,y1)</c>; at least four elements.</param>
    /// <param name="rawDepth">Raw depth of <paramref name="metres"/>, clamped to 0..1; 0 when the feature is off.</param>
    /// <param name="rangeRawDepth">Raw depth of <paramref name="rangeMetres"/>, clamped to 0..1; 0 when the feature is off.</param>
    internal static bool TryNearIgnore(Vector4 projection, bool reversed, float metres, float rangeMetres, float widthPercent, float heightPercent, int width, int height, int[] rect,
        out float rawDepth, out float rangeRawDepth)
    {
        rawDepth = 0;
        rangeRawDepth = 0;
        if (!(metres > 0) || !(rangeMetres > metres) || !(widthPercent > 0) || !(heightPercent > 0) || width <= 0 || height <= 0 || rect == null || rect.Length < 4)
            return false;
        double a = projection.x, b = projection.y, c = projection.z, e = projection.w, d = metres, r = rangeMetres, det = a * e - b * c, w = c * d + e, wr = c * r + e;
        if (double.IsNaN(det) || double.IsInfinity(det) || !(w > 0) || double.IsInfinity(w) || !(wr > 0) || double.IsInfinity(wr))
            return false;
        // dz/dd=det/w^2 must be negative in reversed Z and positive otherwise, or the shader's nearer-than comparison would be inverted.
        if (reversed ? !(det < 0) : !(det > 0))
            return false;
        double z = (a * d + b) / w, zr = (a * r + b) / wr;
        if (double.IsNaN(z) || double.IsInfinity(z) || double.IsNaN(zr) || double.IsInfinity(zr))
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
        rangeRawDepth = (float)Math.Min(1.0, Math.Max(0.0, zr));
        return true;
    }

    private static void NearIgnoreSpan(int size, float percent, out int lo, out int hi)
    {
        double half = size * Math.Min(percent, 100f) / 200.0, centre = size * .5;
        lo = Math.Max(0, (int)Math.Ceiling(centre - half - .5));
        hi = Math.Min(size, (int)Math.Ceiling(centre + half - .5));
    }

    #endregion
}
