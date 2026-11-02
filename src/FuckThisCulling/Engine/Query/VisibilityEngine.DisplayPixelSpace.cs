using System;
using System.Globalization;
using UnityEngine;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    internal string DetailDisplayProvider { get; private set; } = "not resolved";
    private Vector2 _detailNativeOutput, _detailScreenSize, _detailSourceSize;
    private Rect _detailViewport;
    // Formatting is on demand for captures, not in the per-frame mapping check.
    internal string DetailDisplayMetadata => "provider=" + DetailDisplayProvider +
        "; nativeOutput=" + PixelDimensions(_detailNativeOutput) + "; screen=" + PixelDimensions(_detailScreenSize) +
        "; source=" + PixelDimensions(_detailSourceSize) + "; rect=" + _detailViewport.ToString("R", CultureInfo.InvariantCulture);
    private static string PixelDimensions(Vector2 size) => size.x.ToString("R", CultureInfo.InvariantCulture) + "," + size.y.ToString("R", CultureInfo.InvariantCulture);
    private static bool ValidPixelSize(Vector2 size) =>
        !float.IsNaN(size.x) && !float.IsInfinity(size.x) && !float.IsNaN(size.y) && !float.IsInfinity(size.y) && size.x > 0 && size.y > 0;

    internal static Vector2 ResolveDetailDisplaySize(bool nativeSsaa, Vector2 nativeOutput, Vector2 screen, Rect viewport, Vector2 source)
    {
        if (!ValidPixelSize(source) || !ValidPixelSize(screen) ||
            float.IsNaN(viewport.x) || float.IsInfinity(viewport.x) || float.IsNaN(viewport.y) || float.IsInfinity(viewport.y) ||
            float.IsNaN(viewport.width) || float.IsInfinity(viewport.width) || float.IsNaN(viewport.height) || float.IsInfinity(viewport.height) ||
            viewport.x < 0 || viewport.y < 0 || viewport.width <= 0 || viewport.height <= 0 || viewport.xMax > 1.00001f || viewport.yMax > 1.00001f)
            return Vector2.zero;
        // Native SSAA uses camera.rect as an INPUT crop below ratio 1.
        // GetOutputWidth/Height already returns the full upscaler destination.
        var output = nativeSsaa ? nativeOutput : new Vector2(screen.x * viewport.width, screen.y * viewport.height);
        if (!ValidPixelSize(output) || Math.Abs(output.x / output.y - source.x / source.y) > .01f)
            return Vector2.zero;
        return output;
    }
    private Vector2 DetailDisplaySize()
    {
        _detailNativeOutput = Vector2.zero;
        _detailScreenSize = new Vector2(Screen.width, Screen.height);
        if (_camera == null)
        {
            DetailDisplayProvider = "unsupported: camera absent";
            return Vector2.zero;
        }
        _detailViewport = _camera.rect;
        _detailSourceSize = new Vector2(_camera.pixelWidth, _camera.pixelHeight);
        try
        {
            var ssaa = _camera.GetComponent<global::SSAA>();
            if (ssaa != null)
            {
                if (!ssaa.isActiveAndEnabled)
                {
                    DetailDisplayProvider = "unsupported: native SSAA inactive";
                    return Vector2.zero;
                }
                _detailNativeOutput = new Vector2(ssaa.GetOutputWidth(), ssaa.GetOutputHeight());
                var output = ResolveDetailDisplaySize(true, _detailNativeOutput, _detailScreenSize, _detailViewport, _detailSourceSize);
                DetailDisplayProvider = output == Vector2.zero ? "unsupported: native SSAA output/aspect" : "native SSAA.GetOutputWidth/Height";
                return output;
            }
            var fallback = ResolveDetailDisplaySize(false, Vector2.zero, _detailScreenSize, _detailViewport, _detailSourceSize);
            DetailDisplayProvider = fallback == Vector2.zero ? "unsupported: screen viewport/aspect" : "screen * genuine non-SSAA viewport";
            return fallback;
        }
        catch (Exception error)
        {
            DetailDisplayProvider = "unsupported: " + error.GetType().Name;
            return Vector2.zero;
        }
    }
}
