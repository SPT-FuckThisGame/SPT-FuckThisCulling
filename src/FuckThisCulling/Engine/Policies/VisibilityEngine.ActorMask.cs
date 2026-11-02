using System;
using FuckThisCulling.Interop;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private enum ActorMaskSource { None, Own, FuckTheseFX }
    private static readonly int IgnoreActorsId = Shader.PropertyToID("IgnoreActors"), ActorMaskId = Shader.PropertyToID("ActorMask"), ActorChainId = Shader.PropertyToID("ActorChain");
    // Allocated lazily on the first masked query; reflection-built engines skip field initializers.
    private Material _actorMaskMaterial;
    private RenderTexture _ownActorMask, _boundActorMask;
    private FtfxActorMask _ftfxActorMask;
    private bool _actorMaskUnavailable;
    private ActorMaskSource _actorMaskSource;
    private int _actorMaskLogs;
    // Diagnostics: the mask the last masked query bound (own pass or FuckTheseFX's, read-only); null while disabled. An Editor snippet may dump it; no runtime readback.
    internal RenderTexture ActorMaskTexture => _boundActorMask;
    internal string ActorMaskSourceName => _actorMaskSource == ActorMaskSource.FuckTheseFX ? "FuckTheseFX" : _actorMaskSource == ActorMaskSource.Own ? "own" : "none";
    // Shader scalars and kernel textures are global to the compute shader, so every dispatch set binds both: IgnoreActors 0 plus the built-in black texture (never read at 0) disables the feature.
    // ActorChain 0 is part of the disabled binding: the optic pyramid, optic merge and every unmasked build read and write plain depths.
    private void BindNoActorMask(CommandBuffer cb, int kernel)
    {
        cb.SetComputeIntParam(_shader, IgnoreActorsId, 0);
        cb.SetComputeIntParam(_shader, ActorChainId, 0);
        cb.SetComputeTextureParam(_shader, kernel, ActorMaskId, Texture2D.blackTexture);
    }
    // Records the mask pass (own source only) before the level-0 copy and binds the mask to the copy and query kernels. A build with a mask writes the actor-flagged pyramid (ActorChain=1).
    private void BindActorMask(CommandBuffer cb, int level0Kernel, int queryKernel)
    {
        RenderTexture texture = null;
        if (_host.Mode == TestMode.D && _settings.IgnoreActors.Value && !_actorMaskUnavailable)
            texture = AcquireActorMask(cb);
        else
        {
            ReleaseOwnActorMask();
            _boundActorMask = null;
            _actorMaskSource = ActorMaskSource.None;
        }
        if (texture == null)
        {
            BindNoActorMask(cb, level0Kernel);
            BindNoActorMask(cb, queryKernel);
            return;
        }
        _boundActorMask = texture;
        cb.SetComputeIntParam(_shader, IgnoreActorsId, 1);
        cb.SetComputeIntParam(_shader, ActorChainId, 1);
        cb.SetComputeTextureParam(_shader, level0Kernel, ActorMaskId, texture);
        cb.SetComputeTextureParam(_shader, queryKernel, ActorMaskId, texture);
    }
    private RenderTexture AcquireActorMask(CommandBuffer cb)
    {
        if (_ftfxActorMask == null)
            _ftfxActorMask = new FtfxActorMask(_camera);
        var shared = _ftfxActorMask.Acquire(_width, _height);
        if (shared != null)
        {
            ReleaseOwnActorMask();
            NoteActorMaskSource(ActorMaskSource.FuckTheseFX, null);
            return shared;
        }
        if (!EnsureOwnActorMask())
            return null;
        // Same capture as FuckTheseFX CameraOcclusion.Record: colour = R8 mask, depth-stencil = the camera target, colour-only clear, fullscreen draw of the stencil pass.
        // Our event is BeforeReflections (after its AfterGBuffer capture), so the camera target's stencil bits 0-1 are already complete. Like FuckTheseFX the target is returned to the camera target afterwards; depth/stencil are never cleared or written.
        cb.BeginSample("FuckThisCulling.ActorMask");
        cb.SetRenderTarget(_ownActorMask, BuiltinRenderTextureType.CameraTarget);
        cb.ClearRenderTarget(false, true, Color.black);
        cb.DrawProcedural(Matrix4x4.identity, _actorMaskMaterial, 0, MeshTopology.Triangles, 3);
        cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
        cb.EndSample("FuckThisCulling.ActorMask");
        NoteActorMaskSource(ActorMaskSource.Own, _ftfxActorMask.Reason);
        return _ownActorMask;
    }
    private bool EnsureOwnActorMask()
    {
        try
        {
            if (_actorMaskMaterial == null)
            {
                var asset = _resolveActorMaskShader?.Invoke();
                if (asset == null || !asset.isSupported)
                {
                    MarkActorMaskUnavailable("shader missing or unsupported");
                    return false;
                }
                if (!SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, FormatUsage.Render))
                {
                    MarkActorMaskUnavailable("R8 render targets unsupported");
                    return false;
                }
                var material = new Material(asset) { hideFlags = HideFlags.HideAndDontSave };
                if (material.passCount < 1)
                {
                    UnityEngine.Object.Destroy(material);
                    MarkActorMaskUnavailable("stencil pass missing");
                    return false;
                }
                _actorMaskMaterial = material;
            }
            if (_ownActorMask != null && _ownActorMask.width == _width && _ownActorMask.height == _height && _ownActorMask.IsCreated())
                return true;
            ReleaseOwnActorMask();
            // Same descriptor as FuckTheseFX GpuAssets.Target: R8_UNorm, no depth, no MSAA, linear, point/clamp.
            var descriptor = new RenderTextureDescriptor(_width, _height) { graphicsFormat = GraphicsFormat.R8_UNorm, depthBufferBits = 0, msaaSamples = 1, sRGB = false };
            var target = new RenderTexture(descriptor) { name = "FuckThisCulling actor mask", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            if (!target.Create())
            {
                UnityEngine.Object.Destroy(target);
                MarkActorMaskUnavailable("allocation failed");
                return false;
            }
            _ownActorMask = target;
            return true;
        }
        catch (Exception error)
        {
            MarkActorMaskUnavailable(error.GetType().Name + ": " + error.Message);
            return false;
        }
    }
    private void MarkActorMaskUnavailable(string reason)
    {
        _actorMaskUnavailable = true;
        _boundActorMask = null;
        _actorMaskSource = ActorMaskSource.None;
        Log.WarningOnce("actor-mask.unavailable." + reason, "Hi-Z actor mask unavailable (" + reason + "); IgnoreActors has no effect, depth is used as before.");
    }
    // One line per source change, capped so a flapping source cannot spam the log.
    private void NoteActorMaskSource(ActorMaskSource source, string fallbackReason)
    {
        if (source == _actorMaskSource)
            return;
        _actorMaskSource = source;
        if (_actorMaskLogs++ >= 8)
            return;
        _host.Diagnostic("Hi-Z actor mask source: " + (source == ActorMaskSource.FuckTheseFX ? "FuckTheseFX stencil mask (shared, read-only)" : "own stencil pass" + (string.IsNullOrEmpty(fallbackReason) ? "" : " (FuckTheseFX: " + fallbackReason + ")")));
    }
    // A replaced camera has a new size and a new FuckTheseFX effect: drop the own target (lazily reallocated at the new size) and the cached bridge.
    private void ResetActorMaskForCamera()
    {
        ReleaseOwnActorMask();
        _ftfxActorMask = null;
        _boundActorMask = null;
        _actorMaskSource = ActorMaskSource.None;
    }
    private void ReleaseOwnActorMask()
    {
        if (_boundActorMask != null && ReferenceEquals(_boundActorMask, _ownActorMask))
            _boundActorMask = null;
        if (_ownActorMask != null)
        {
            _ownActorMask.Release();
            UnityEngine.Object.Destroy(_ownActorMask);
            _ownActorMask = null;
        }
    }
    private void ReleaseActorMask()
    {
        ReleaseOwnActorMask();
        if (_actorMaskMaterial != null)
        {
            UnityEngine.Object.Destroy(_actorMaskMaterial);
            _actorMaskMaterial = null;
        }
        _ftfxActorMask = null;
        _boundActorMask = null;
        _actorMaskSource = ActorMaskSource.None;
    }
}
