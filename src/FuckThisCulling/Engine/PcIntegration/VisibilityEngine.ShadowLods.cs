using UnityEngine;

namespace FuckThisCulling.Engine;

// Engine-side glue of the shadow policy; the state and the shadow renderer writes live in ShadowProxyController. What stays here reads engine state the
// controller must not reference (the preparation flags and the camera mask).
internal sealed partial class VisibilityEngine
{
    // Only the initial map walk adopts standalone proxies.
    internal void CollectSiblingShadowProxy(MeshRenderer renderer)
    {
        if (!_preparing && _host.Mode != TestMode.D)
            return;
        Shadows.CollectSibling(renderer, _pipeline.Mask);
    }

    // Register after all raw bounds and inherited startup hides have been seeded.
    private void InitializeShadowLods()
    {
        var work = PrepareShadowLods();
        while (work.MoveNext())
        { }
    }
    private System.Collections.IEnumerator PrepareShadowLods()
    {
        if (!_preparing && _host.Mode != TestMode.D)
            yield break;
        var work = Shadows.Prepare();
        while (work.MoveNext())
            yield return null;
    }
}
