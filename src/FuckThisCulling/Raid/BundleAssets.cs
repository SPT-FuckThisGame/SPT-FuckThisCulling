using System;
using System.IO;
using UnityEngine;

namespace FuckThisCulling;

/// <summary>
/// Owns the compute bundle and the shaders loaded from it.
/// </summary>
/// <remarks>
/// Main-thread only. The bundle is the <c>fuckthisculling</c> file in <see cref="ModPaths.PluginDir"/>; unloading it destroys every asset loaded from it.
/// </remarks>
internal sealed class BundleAssets
{
    private AssetBundle _bundle;
    private ComputeShader _shader;
    private Shader _actorMaskShader;
    private bool _actorMaskShaderResolved;

    /// <summary>True while the asset bundle is loaded.</summary>
    internal bool Loaded => _bundle != null;

    /// <summary>
    /// Loads the bundle on first use and returns the Hi-Z compute shader, cached until <see cref="Unload"/>.
    /// </summary>
    /// <returns>The Visibility compute shader.</returns>
    /// <exception cref="InvalidOperationException">The bundle cannot be loaded or the shader is absent from it.</exception>
    internal ComputeShader PrepareShader()
    {
        if (_shader != null)
            return _shader;
        if (_bundle == null)
            _bundle = AssetBundle.LoadFromFile(Path.Combine(ModPaths.PluginDir, "fuckthisculling"));
        if (_bundle == null)
            throw new InvalidOperationException("Cannot load fuckthisculling compute bundle");
        _shader = _bundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");
        if (_shader == null)
            throw new InvalidOperationException("Compute shader absent from runtime bundle");
        return _shader;
    }

    /// <summary>
    /// The actor mask shader, or null when it is missing or unsupported. Optional: that only disables the IgnoreActors feature (fail-open to today's behaviour);
    /// logged once per bundle load. Resolved once per bundle load and requires the compute bundle to be loadable.
    /// </summary>
    internal Shader ActorMaskShader
    {
        get
        {
            if (_actorMaskShaderResolved)
                return _actorMaskShader;
            _actorMaskShaderResolved = true;
            if (!Plugin.TryStart("Actor mask shader", ResolveActorMaskShader))
                _actorMaskShader = null;
            return _actorMaskShader;
        }
    }

    private void ResolveActorMaskShader()
    {
        PrepareShader();
        _actorMaskShader = _bundle.LoadAsset<Shader>("Assets/Editor/FuckThisCullingBuild/ActorMask.shader");
        if (_actorMaskShader == null)
        {
            Log.Warning("Actor mask shader absent from the runtime bundle; IgnoreActors has no effect. Rebuild assets.");
        }
        else if (!_actorMaskShader.isSupported)
        {
            Log.Warning("Actor mask shader unsupported on this device; IgnoreActors has no effect.");
            _actorMaskShader = null;
        }
    }

    /// <summary>
    /// Cancelled preparation: unload the bundle with its shaders. Unload(true) destroys every asset loaded from it, including the cached actor mask shader,
    /// so its resolution is dropped too; the next engine re-resolves it from a freshly loaded bundle instead of receiving a destroyed shader.
    /// Callers check <see cref="Loaded"/> first.
    /// </summary>
    internal void Unload()
    {
        var saved = _bundle;
        _bundle = null;
        _shader = null;
        ForgetActorMaskShader();
        saved.Unload(true);
    }

    /// <summary>Plugin teardown: drops the cached actor mask shader resolution and unloads the bundle (with every asset loaded from it) if it is loaded.</summary>
    internal void UnloadOnDestroy()
    {
        ForgetActorMaskShader();
        if (_bundle != null)
            _bundle.Unload(true);
    }

    private void ForgetActorMaskShader()
    {
        _actorMaskShader = null;
        _actorMaskShaderResolved = false;
    }
}
