using System;
using System.Globalization;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// Resolves the display-pixel size the detail policy thresholds against (native SSAA output, else screen times the camera viewport) and keeps the
/// inputs and the provider of the last resolution for captures.
/// </summary>
internal sealed class DetailPixelSpace
{
    private readonly Func<Camera> _camera;
    private Vector2 _detailNativeOutput, _detailScreenSize, _detailSourceSize;
    private Rect _detailViewport;
    // The SSAA component of the camera it was resolved for; the camera is the cache key, compared by reference.
    private Camera _ssaaCamera;
    private global::SSAA _ssaa;

    /// <summary>Creates the resolver over the gameplay camera the root currently holds.</summary>
    /// <param name="camera">Returns the current gameplay camera (the root replaces its camera when a prepared camera changes); null while absent.</param>
    internal DetailPixelSpace(Func<Camera> camera)
    {
        _camera = camera;
    }

    #region Metadata

    /// <summary>Which source supplied the last display size, or why it is unsupported.</summary>
    internal string DetailDisplayProvider { get; private set; } = "not resolved";

    /// <summary>The provider and the inputs of the last resolution, formatted for captures. Formatted on demand, not in the per-frame mapping check.</summary>
    internal string DetailDisplayMetadata => "provider=" + DetailDisplayProvider +
        "; nativeOutput=" + PixelDimensions(_detailNativeOutput) + "; screen=" + PixelDimensions(_detailScreenSize) +
        "; source=" + PixelDimensions(_detailSourceSize) + "; rect=" + _detailViewport.ToString("R", CultureInfo.InvariantCulture);

    private static string PixelDimensions(Vector2 size) => size.x.ToString("R", CultureInfo.InvariantCulture) + "," + size.y.ToString("R", CultureInfo.InvariantCulture);

    private static bool ValidPixelSize(Vector2 size) =>
        !float.IsNaN(size.x) && !float.IsInfinity(size.x) && !float.IsNaN(size.y) && !float.IsInfinity(size.y) && size.x > 0 && size.y > 0;

    #endregion

    #region Resolution

    /// <summary>Validates the pixel inputs and picks the display size; <see cref="Vector2.zero"/> when any input is unusable or the aspect ratios disagree.</summary>
    internal static Vector2 ResolveDetailDisplaySize(bool nativeSsaa, Vector2 nativeOutput, Vector2 screen, Rect viewport, Vector2 source)
    {
        if (!ValidPixelSize(source) || !ValidPixelSize(screen) ||
            float.IsNaN(viewport.x) || float.IsInfinity(viewport.x) || float.IsNaN(viewport.y) || float.IsInfinity(viewport.y) ||
            float.IsNaN(viewport.width) || float.IsInfinity(viewport.width) || float.IsNaN(viewport.height) || float.IsInfinity(viewport.height) ||
            viewport.x < 0 || viewport.y < 0 || viewport.width <= 0 || viewport.height <= 0 || viewport.xMax > 1.00001f || viewport.yMax > 1.00001f)
        {
            return Vector2.zero;
        }
        // Native SSAA uses camera.rect as an INPUT crop below ratio 1.
        // GetOutputWidth/Height already returns the full upscaler destination.
        var output = nativeSsaa ? nativeOutput : new Vector2(screen.x * viewport.width, screen.y * viewport.height);
        if (!ValidPixelSize(output) || Math.Abs(output.x / output.y - source.x / source.y) > .01f)
            return Vector2.zero;
        return output;
    }

    /// <summary>Resolves the display size of the current camera and records the inputs and provider; <see cref="Vector2.zero"/> disables the detail policy.</summary>
    internal Vector2 DetailDisplaySize() => Resolve(_camera(), false, 0, 0);

    /// <summary>
    /// As <see cref="DetailDisplaySize()"/> for a caller that already read the pixel size of the current gameplay camera in the same synchronous step.
    /// </summary>
    /// <param name="camera">The current gameplay camera, the object the camera delegate returns.</param>
    /// <param name="pixelWidth">The <c>pixelWidth</c> the caller read from <paramref name="camera"/> in this step.</param>
    /// <param name="pixelHeight">The <c>pixelHeight</c> the caller read from <paramref name="camera"/> in this step.</param>
    internal Vector2 DetailDisplaySize(Camera camera, int pixelWidth, int pixelHeight) => Resolve(camera, true, pixelWidth, pixelHeight);

    private Vector2 Resolve(Camera camera, bool sourceKnown, int pixelWidth, int pixelHeight)
    {
        _detailNativeOutput = Vector2.zero;
        _detailScreenSize = new Vector2(Screen.width, Screen.height);
        if (camera == null)
        {
            DetailDisplayProvider = "unsupported: camera absent";
            return Vector2.zero;
        }
        _detailViewport = camera.rect;
        _detailSourceSize = sourceKnown ? new Vector2(pixelWidth, pixelHeight) : new Vector2(camera.pixelWidth, camera.pixelHeight);
        try
        {
            // SSAA is [RequireComponent(Camera)] and created with its camera, and EFT caches it per camera the same way (CameraManager.SSAA), so a component added to
            // the same camera later is deliberately not seen. A destroyed cached component still fails the Unity null check below, like GetComponent returning null.
            if (!ReferenceEquals(camera, _ssaaCamera))
            {
                _ssaa = camera.GetComponent<global::SSAA>();
                _ssaaCamera = camera;
            }
            var ssaa = _ssaa;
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

    #endregion
}
