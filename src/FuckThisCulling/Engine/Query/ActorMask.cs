using System;
using FuckThisCulling.Interop;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

/// <summary>
/// The Hi-Z actor mask: an own stencil pass or FuckTheseFX's mask (read-only), bound to the level-0 copy and query kernels so actors do not occlude.
/// Fails open: any unavailable source binds the disabled state and depth is used as before. The FuckTheseFX texture is never written, resized or released.
/// </summary>
internal sealed class ActorMask
{
    /// <summary>The mask currently bound: none (disabled, depth only), the own stencil pass, or FuckTheseFX's shared read-only mask.</summary>
    private enum ActorMaskSource { None, Own, FuckTheseFX }

    private readonly PluginSettings _settings;
    private readonly IEngineHost _host;
    private readonly Func<Shader> _resolveActorMaskShader;
    // Allocated lazily on the first masked query.
    private Material _actorMaskMaterial;
    private RenderTexture _ownActorMask, _boundActorMask;
    private FtfxActorMask _ftfxActorMask;
    private bool _actorMaskUnavailable;
    private ActorMaskSource _actorMaskSource;
    private int _actorMaskLogs;

    /// <summary>Creates the mask over the live settings.</summary>
    /// <param name="settings">Source of the IgnoreActors setting.</param>
    /// <param name="host">Supplies the A/D mode and the diagnostic sink.</param>
    /// <param name="resolveActorMaskShader">Resolves the stencil-pass shader lazily, so the mask never holds a bundle reference; null or a null result fails open.</param>
    internal ActorMask(PluginSettings settings, IEngineHost host, Func<Shader> resolveActorMaskShader)
    {
        _settings = settings;
        _host = host;
        _resolveActorMaskShader = resolveActorMaskShader;
    }

    #region Diagnostics

    /// <summary>
    /// The mask the last masked query bound (own pass or FuckTheseFX's, read-only); null while the feature is disabled. An Editor snippet may dump it; no runtime readback.
    /// </summary>
    internal RenderTexture ActorMaskTexture => _boundActorMask;

    /// <summary>"FuckTheseFX", "own" or "none".</summary>
    internal string ActorMaskSourceName => _actorMaskSource == ActorMaskSource.FuckTheseFX ? "FuckTheseFX" : _actorMaskSource == ActorMaskSource.Own ? "own" : "none";

    #endregion

    #region Binding

    /// <summary>
    /// Binds the disabled mask (IgnoreActors 0, ActorChain 0, black texture) to a kernel. Shader scalars and kernel textures are global to the compute shader,
    /// so every dispatch set binds both: IgnoreActors 0 plus the built-in black texture (never read at 0) disables the feature.
    /// ActorChain 0 is part of the disabled binding: the optic pyramid, optic merge and every unmasked build read and write plain depths.
    /// </summary>
    internal static void BindNoActorMask(CommandBuffer cb, ComputeShader shader, int kernel)
    {
        cb.SetComputeIntParam(shader, ShaderIds.IgnoreActorsId, 0);
        cb.SetComputeIntParam(shader, ShaderIds.ActorChainId, 0);
        cb.SetComputeTextureParam(shader, kernel, ShaderIds.ActorMaskId, Texture2D.blackTexture);
    }

    /// <summary>
    /// Acquires the mask for this build, records the own stencil pass when needed (own source only, before the level-0 copy), and binds the mask (or the
    /// disabled state) to both kernels. A build with a mask writes the actor-flagged pyramid (ActorChain=1).
    /// </summary>
    /// <param name="cb">Command buffer being recorded; the pass is appended to it before the caller's level-0 copy.</param>
    /// <param name="shader">The Hi-Z compute shader.</param>
    /// <param name="camera">The gameplay camera, the FuckTheseFX bridge's lookup key.</param>
    /// <param name="width">Source width in pixels; the own mask's size.</param>
    /// <param name="height">Source height in pixels; the own mask's size.</param>
    /// <param name="level0Kernel">The level-0 copy kernel.</param>
    /// <param name="queryKernel">The query kernel.</param>
    internal void BindActorMask(CommandBuffer cb, ComputeShader shader, Camera camera, int width, int height, int level0Kernel, int queryKernel)
    {
        RenderTexture texture = null;
        if (_host.Mode == TestMode.D && _settings.IgnoreActors.Value && !_actorMaskUnavailable)
        {
            texture = AcquireActorMask(cb, camera, width, height);
        }
        else
        {
            ReleaseOwnActorMask();
            _boundActorMask = null;
            _actorMaskSource = ActorMaskSource.None;
        }
        if (texture == null)
        {
            BindNoActorMask(cb, shader, level0Kernel);
            BindNoActorMask(cb, shader, queryKernel);
            return;
        }
        _boundActorMask = texture;
        cb.SetComputeIntParam(shader, ShaderIds.IgnoreActorsId, 1);
        cb.SetComputeIntParam(shader, ShaderIds.ActorChainId, 1);
        cb.SetComputeTextureParam(shader, level0Kernel, ShaderIds.ActorMaskId, texture);
        cb.SetComputeTextureParam(shader, queryKernel, ShaderIds.ActorMaskId, texture);
    }

    #endregion

    #region Acquisition

    private RenderTexture AcquireActorMask(CommandBuffer cb, Camera camera, int width, int height)
    {
        _ftfxActorMask ??= new FtfxActorMask(camera);
        var shared = _ftfxActorMask.Acquire(width, height);
        if (shared != null)
        {
            ReleaseOwnActorMask();
            NoteActorMaskSource(ActorMaskSource.FuckTheseFX, null);
            return shared;
        }
        if (!EnsureOwnActorMask(width, height))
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

    private bool EnsureOwnActorMask(int width, int height)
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
            if (_ownActorMask != null && _ownActorMask.width == width && _ownActorMask.height == height && _ownActorMask.IsCreated())
                return true;
            ReleaseOwnActorMask();
            // Same descriptor as FuckTheseFX GpuAssets.Target: R8_UNorm, no depth, no MSAA, linear, point/clamp.
            var descriptor = new RenderTextureDescriptor(width, height) { graphicsFormat = GraphicsFormat.R8_UNorm, depthBufferBits = 0, msaaSamples = 1, sRGB = false };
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

    #endregion

    #region Lifetime

    /// <summary>
    /// Drops the own target and the cached FuckTheseFX bridge after the gameplay camera was replaced: the new camera has a new size and a new FuckTheseFX
    /// effect. The own target is lazily reallocated at the new size.
    /// </summary>
    internal void ResetActorMaskForCamera()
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

    /// <summary>Releases the own target and material and drops the FuckTheseFX bridge; the shared texture is never released.</summary>
    internal void ReleaseActorMask()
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

    #endregion
}
