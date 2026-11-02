using System;
using System.IO;
using UnityEngine;

namespace FuckThisCulling;

// Owns the compute bundle and the shaders loaded from it.
internal sealed class BundleAssets
{
    private AssetBundle _bundle;
    private ComputeShader _shader;
    private Shader _actorMaskShader;
    private bool _actorMaskShaderResolved;

    internal bool Loaded => _bundle != null;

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

    // Optional: a missing or unsupported actor mask shader only disables the IgnoreActors feature (fail-open to today's behaviour); logged once.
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
            Log.Warning("Actor mask shader absent from the runtime bundle; IgnoreActors has no effect. Rebuild assets.");
        else if (!_actorMaskShader.isSupported)
        {
            Log.Warning("Actor mask shader unsupported on this device; IgnoreActors has no effect.");
            _actorMaskShader = null;
        }
    }

    // Cancelled preparation: unload the bundle and the compute shader only; the actor mask shader resolution is kept as it always was.
    internal void Unload()
    {
        var saved = _bundle;
        _bundle = null;
        _shader = null;
        saved.Unload(true);
    }

    internal void UnloadOnDestroy()
    {
        if (_bundle != null)
            _bundle.Unload(true);
    }
}
