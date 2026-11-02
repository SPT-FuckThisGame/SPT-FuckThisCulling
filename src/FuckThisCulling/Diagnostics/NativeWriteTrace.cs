using System;

namespace FuckThisCulling.Diagnostics;

// Test-only seam for native Renderer/LODGroup writes. Production never attaches a sink; each budgeted native write
// pays one static load and a null check.
internal static class NativeWriteTrace
{
    internal const int RendererEnabled = 0;
    internal const int ForceRenderingOff = 1;
    internal const int ShadowCastingMode = 2;
    internal const int LodGroupEnabled = 3;

    private static Action<UnityEngine.Object, int, int> _sink;

    internal static void Attach(Action<UnityEngine.Object, int, int> sink)
    {
        if (_sink != null)
            throw new InvalidOperationException("native write trace already attached");
        _sink = sink;
    }

    internal static void Detach() => _sink = null;

    internal static void Record(UnityEngine.Object target, int write, int value)
    {
        var sink = _sink;
        if (sink != null)
            sink(target, write, value);
    }
}
