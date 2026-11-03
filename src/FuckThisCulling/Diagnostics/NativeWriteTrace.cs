using System;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// Test-only seam for native Renderer/LODGroup writes. Production never attaches a sink; each budgeted native write
/// pays one static load and a null check.
/// </summary>
internal static class NativeWriteTrace
{
    /// <summary>Write kind: <c>Renderer.enabled</c>; the value is 0 or 1.</summary>
    internal const int RendererEnabled = 0;
    /// <summary>Write kind: <c>Renderer.forceRenderingOff</c>; the value is 0 or 1.</summary>
    internal const int ForceRenderingOff = 1;
    /// <summary>Write kind: <c>Renderer.shadowCastingMode</c>; the value is the <c>ShadowCastingMode</c> enum cast to int.</summary>
    internal const int ShadowCastingMode = 2;
    /// <summary>Write kind: <c>LODGroup.enabled</c>; the value is 0 or 1.</summary>
    internal const int LodGroupEnabled = 3;

    private static Action<UnityEngine.Object, int, int> _sink;

    /// <summary>Installs the sink. Throws <see cref="InvalidOperationException"/> when one is already attached.</summary>
    /// <param name="sink">Receives the written object, the write kind and the written value.</param>
    internal static void Attach(Action<UnityEngine.Object, int, int> sink)
    {
        if (_sink != null)
            throw new InvalidOperationException("native write trace already attached");
        _sink = sink;
    }

    /// <summary>Removes the sink.</summary>
    internal static void Detach() => _sink = null;

    /// <summary>Reports one native write to the attached sink; no-op without one.</summary>
    /// <param name="target">The renderer or LOD group that was written.</param>
    /// <param name="write">One of the write-kind constants.</param>
    /// <param name="value">The value written.</param>
    internal static void Record(UnityEngine.Object target, int write, int value)
    {
        _sink?.Invoke(target, write, value);
    }
}
