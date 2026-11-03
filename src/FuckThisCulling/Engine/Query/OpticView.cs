using System;
using System.Collections.Generic;
using EFT.CameraControl;
using FuckThisCulling.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

/// <summary>
/// The optic (scope) camera's Hi-Z view: recognition of the optic camera, its own depth pyramid and command buffer, the per-frame view capture, the merge
/// dispatch recorded into the engine's query command buffer, and the live/exit-hold state that makes optic packets reveal-only.
/// </summary>
/// <remarks>
/// <para>
/// Layer 3. It reads the settings, the host, the query boxes, the hide scheduler (to clear pending hides at an optic edge), the held mask, the off-screen
/// behind binding and the decal, near-zone and near-ignore bindings; it never references the engine root or the query pipeline. Everything the root owns arrives
/// as a <see cref="RootSeams"/> delegate (the camera, the failed-open and frozen flags, the diagnostic channel, the root's held-mask flush and box-axes bind) or
/// as a call parameter (the compute shader, the copy/reduce kernels and the bounds buffer). Nothing here is created or released by the root except through
/// <see cref="ReleaseOpticResources"/> and <see cref="Dispose"/>. Main thread only.
/// </para>
/// </remarks>
internal sealed class OpticView
{
    #region Seams

    /// <summary>The engine-root state and operations the optic view needs; the root owns the camera, the failure flags and the diagnostic channel.</summary>
    internal readonly struct RootSeams
    {
        /// <summary>The gameplay camera the engine prepared; read at every use because the root replaces it on a handoff refresh.</summary>
        internal readonly Func<Camera> GameplayCamera;

        /// <summary>Whether the engine is disposed or failed open.</summary>
        internal readonly Func<bool> Inactive;

        /// <summary>Whether the engine is frozen on a snapshot.</summary>
        internal readonly Func<bool> Frozen;

        /// <summary>Whether another diagnostic line may still be written.</summary>
        internal readonly Func<bool> DiagnosticAvailable;

        /// <summary>Writes one diagnostic line through the root (which appends the live/frame suffix).</summary>
        internal readonly Action<string> Diagnostic;

        /// <summary>Uploads the held mask's per-dispatch scalars into the command buffer.</summary>
        internal readonly Action<CommandBuffer> FlushHeldMask;

        /// <summary>Binds the oriented-box axes for a kernel.</summary>
        internal readonly Action<CommandBuffer, int> BindBoxAxes;

        /// <summary>Creates the seams.</summary>
        /// <param name="camera">The gameplay camera.</param>
        /// <param name="inactive">Whether the engine is disposed or failed open.</param>
        /// <param name="frozen">Whether the engine is frozen.</param>
        /// <param name="diagnosticAvailable">Whether another diagnostic line may still be written.</param>
        /// <param name="diagnostic">The diagnostic writer.</param>
        /// <param name="flushHeldMask">The held-mask scalar flush.</param>
        /// <param name="bindBoxAxes">The box-axes bind.</param>
        internal RootSeams(Func<Camera> camera, Func<bool> inactive, Func<bool> frozen, Func<bool> diagnosticAvailable, Action<string> diagnostic,
            Action<CommandBuffer> flushHeldMask, Action<CommandBuffer, int> bindBoxAxes)
        {
            GameplayCamera = camera;
            Inactive = inactive;
            Frozen = frozen;
            DiagnosticAvailable = diagnosticAvailable;
            Diagnostic = diagnostic;
            FlushHeldMask = flushHeldMask;
            BindBoxAxes = bindBoxAxes;
        }
    }

    #endregion

    #region State

    private const float OpticMarginFovScale = 1.15f;
    private const float OpticLensMarginScale = 1.1f;
    private const float OpticExitHoldSeconds = .4f;

    /// <summary>The view captured this frame; written by <see cref="CaptureOpticView"/> (and the output size by the resource setup), read by <see cref="RecordOpticMerge"/>.</summary>
    private struct CapturedView
    {
        /// <summary>The GPU view-projection of the stabilised query projection.</summary>
        internal Matrix4x4 QueryVP;

        /// <summary>The GPU view-projection of the optic camera's own projection.</summary>
        internal Matrix4x4 RasterVP;

        /// <summary>The view-projection that covers the optic and lens footprint.</summary>
        internal Matrix4x4 MarginVP;

        /// <summary>The depth projection terms of the query projection.</summary>
        internal Vector4 DepthProjection;

        /// <summary>The optic camera's world position.</summary>
        internal Vector3 Position;

        /// <summary>The optic depth size in pixels (width, height, 0, 0).</summary>
        internal Vector4 OutputSize;

        /// <summary>The optic camera's near clip plane.</summary>
        internal float Near;

        /// <summary>The optic camera's vertical field of view in degrees.</summary>
        internal float Fov;
    }

    /// <summary>The attach the last diagnostic line described; a line is written only when it changes.</summary>
    private struct AttachSignature
    {
        /// <summary>The optic camera's instance id.</summary>
        internal int Id;

        /// <summary>The optic depth width in pixels.</summary>
        internal int Width;

        /// <summary>The optic depth height in pixels.</summary>
        internal int Height;

        /// <summary>The number of pyramid levels.</summary>
        internal int Levels;

        /// <summary>The optic camera's actual rendering path.</summary>
        internal RenderingPath Path;
    }

    private readonly PluginSettings _settings;
    private readonly IEngineHost _host;
    private readonly QueryBoxes _boxes;
    private readonly HideScheduler _scheduler;
    private readonly HeldMask _heldMask;
    private readonly BehindHides _behind;
    private readonly DecalPolicy _decal;
    private readonly NearZone _nearZone;
    private readonly NearOccluderIgnore _nearIgnore;
    private readonly RootSeams _seams;
    private readonly int[] _sourceSize = new int[2];
    private readonly int[] _destSize = new int[2];
    private readonly int[] _fullSize = new int[2];
    private readonly List<RenderTexture> _opticLevels = new(13);
    private CameraManager _opticManager;
    private Camera _opticCamera;
    private CommandBuffer _opticCommands;
    private ComputeBuffer _opticInfo;
    private int _opticWidth;
    private int _opticHeight;
    private int _opticFrame = -1;
    private int _opticBuiltFrame = -1;
    private int _opticMergeKernel;
    private bool _opticKernelsChecked;
    private bool _opticKernelsReady;
    private bool _opticResourceFailed;
    private bool _opticUnsupportedLogged;
    private bool _opticLive;
    private bool _wasOpticLive;
    private AttachSignature _diagnosticOpticAttach;
    private CapturedView _view;
    private Vector3 _opticRingAnchor;
    private bool _opticRingAnchorValid;
    private float _opticExitHoldUntil = -1;

    /// <summary>Optic merge dispatches recorded.</summary>
    internal long OpticMergedQueries;

    /// <summary>Optic merges recorded with the ring hold on (the eye stayed within the motion distance of the scope-in position).</summary>
    internal long OpticRingHoldMerges;

    /// <summary>Optic merges recorded with the ring revealing.</summary>
    internal long OpticRingRevealMerges;

    /// <summary>Whether the optic camera rendered this frame, as last observed by <see cref="ObserveOpticLive"/>.</summary>
    internal bool Live => _opticLive;

    /// <summary>The optic camera as last resolved by <see cref="IsOpticCamera"/>; null when none is known.</summary>
    internal Camera OpticCamera => _opticCamera;

    /// <summary>Whether the optic is live or was left less than the exit hold ago, so packets that carry no optic merge stay reveal-only.</summary>
    internal bool OpticHoldActive => _opticLive || Time.unscaledTime < _opticExitHoldUntil;

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

    #endregion

    #region Construction

    /// <summary>Creates the optic view with no GPU resources; they are created lazily when the optic camera first renders.</summary>
    /// <param name="settings">The plugin settings; the motion distance is read live.</param>
    /// <param name="host">Supplies the engine-live flag and the A/D mode, and receives the unsupported report.</param>
    /// <param name="boxes">The query boxes whose coverage values the merge binds.</param>
    /// <param name="scheduler">The hide scheduler whose pending hides an optic edge clears.</param>
    /// <param name="heldMask">The held mask the merge binds.</param>
    /// <param name="behind">The off-screen behind binding, bound disabled for the merge.</param>
    /// <param name="decal">The decal policy binding.</param>
    /// <param name="nearZone">The near-zone binding.</param>
    /// <param name="nearIgnore">The near-occluder ignore binding.</param>
    /// <param name="seams">The engine-root state and operations.</param>
    internal OpticView(PluginSettings settings, IEngineHost host, QueryBoxes boxes, HideScheduler scheduler, HeldMask heldMask, BehindHides behind, DecalPolicy decal,
        NearZone nearZone, NearOccluderIgnore nearIgnore, RootSeams seams)
    {
        _settings = settings;
        _host = host;
        _boxes = boxes;
        _scheduler = scheduler;
        _heldMask = heldMask;
        _behind = behind;
        _decal = decal;
        _nearZone = nearZone;
        _nearIgnore = nearIgnore;
        _seams = seams;
    }

    #endregion

    #region Recognition

    /// <summary>Resolves the optic camera from the camera manager (releasing the old resources when it changed) and reports whether <paramref name="c"/> is it.</summary>
    internal bool IsOpticCamera(Camera c)
    {
        var manager = CameraManager.Exist ? CameraManager.Instance : null;
        if (!ReferenceEquals(manager, _opticManager) || _opticCamera == null)
        {
            var next = manager == null || manager.OpticCameraManager == null ? null : manager.OpticCameraManager.Camera;
            if (!ReferenceEquals(next, _opticCamera))
            {
                ReleaseOpticResources();
                _opticCamera = next;
                _opticResourceFailed = false;
                if (_seams.DiagnosticAvailable())
                    _seams.Diagnostic("IsOpticCamera resolved: " + DiagnosticCameraIdentity(next));
            }
            _opticManager = manager;
        }
        return c != null && c == _opticCamera;
    }

    private static string DiagnosticCameraIdentity(Camera c) => c == null ? "none" : c.name + " id=" + c.GetInstanceID();

    /// <summary>Writes the diagnostic line for a non-gameplay camera whose render restored geometry.</summary>
    /// <param name="c">The camera that rendered.</param>
    /// <param name="count">How many owned renderers the restore returned.</param>
    internal void ReportOtherCameraRestore(Camera c, int count)
    {
        var manager = CameraManager.Exist ? CameraManager.Instance : null;
        var resolved = manager == null || manager.OpticCameraManager == null ? null : manager.OpticCameraManager.Camera;
        var target = c.targetTexture;
        _seams.Diagnostic(
            "OtherCamera legacy RestoreAll: " + DiagnosticCameraIdentity(c) + " cameraType=" + c.cameraType + " depth=" + c.depth
            + " cullingMask=0x" + c.cullingMask.ToString("X8") + " target=" + (target == null ? "screen" : target.name + " " + target.width + "x" + target.height)
            + " enabled=" + c.enabled + " activeInHierarchy=" + c.gameObject.activeInHierarchy + " resolvedOptic=" + DiagnosticCameraIdentity(resolved)
            + " CameraManager.Exist=" + CameraManager.Exist + " ownedRestored=" + count);
    }

    /// <summary>
    /// The first step of a non-gameplay camera's render: when <paramref name="c"/> is the optic camera, stamps the frame and ensures its resources.
    /// </summary>
    /// <param name="c">The camera that is about to render.</param>
    /// <param name="shader">The visibility compute shader.</param>
    /// <param name="copyKernel">The depth copy kernel.</param>
    /// <param name="reduceKernel">The depth reduce kernel.</param>
    /// <returns>True when the optic camera is supported and handled (the caller returns); false for any other camera or an unsupported optic.</returns>
    internal bool PrepareOpticCamera(Camera c, ComputeShader shader, int copyKernel, int reduceKernel)
    {
        if (_seams.Inactive() || !IsOpticCamera(c))
            return false;
        Metrics?.Add(RuntimeMetrics.Counter.OpticCameraCalls);
        _opticFrame = Time.frameCount;
        if (EnsureOpticResources(shader, copyKernel, reduceKernel))
            return true;
        Metrics?.Add(RuntimeMetrics.Counter.OpticUnsupported);
        if (!_opticUnsupportedLogged)
        {
            _opticUnsupportedLogged = true;
            Log.WarningOnce(
                "optic.unsupported",
                "Optic Hi-Z unavailable; restoring geometry for the optic camera (unsupported camera, compute bundle or depth resources)");
            _host.Report("Optic Hi-Z unavailable; restoring geometry for the optic camera (unsupported camera, compute bundle or depth resources)");
        }
        return false;
    }

    #endregion

    #region Resources

    private bool EnsureOpticResources(ComputeShader shader, int copyKernel, int reduceKernel)
    {
        if (_seams.Inactive() || _opticCamera == null)
            return false;
        if (!_opticKernelsChecked)
        {
            _opticKernelsChecked = true;
            try
            {
                _opticKernelsReady = shader.HasKernel("MergeOptic");
                if (_opticKernelsReady)
                    _opticMergeKernel = shader.FindKernel("MergeOptic");
                else
                    Log.WarningOnce("optic.kernels", "Optic Hi-Z kernel MergeOptic is absent from the compute bundle; the optic view restores geometry. Rebuild assets.");
            }
            catch (Exception error)
            {
                _opticKernelsReady = false;
                Log.WarningOnce("optic.kernels", "Optic Hi-Z kernels could not be resolved; the optic view restores geometry: " + error.Message);
            }
        }
        int w = _opticCamera.pixelWidth;
        int h = _opticCamera.pixelHeight;
        if (!_opticKernelsReady
            || _opticCamera.cameraType != CameraType.Game
            || _opticCamera.orthographic
            || _opticCamera.actualRenderingPath != RenderingPath.DeferredShading
            || w <= 0
            || h <= 0)
        {
            ReleaseOpticResources();
            return false;
        }

        if (w != _opticWidth || h != _opticHeight)
        {
            ReleaseOpticResources();
            _opticWidth = w;
            _opticHeight = h;
            _opticResourceFailed = false;
        }

        if (_opticResourceFailed)
            return false;
        if (_opticCommands != null)
            return true;
        try
        {
            do
            {
                w = (w + 1) / 2;
                h = (h + 1) / 2;
                if (_opticLevels.Count == 13)
                    throw new InvalidOperationException("Optic viewport exceeds hierarchy capacity");
                var rt = new RenderTexture(w, h, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
                {
                    name = "FuckThisCulling optic",
                    enableRandomWrite = true,
                    filterMode = FilterMode.Point,
                };
                _opticLevels.Add(rt);
                if (!rt.Create())
                    throw new InvalidOperationException("Optic HiZ allocation failed");
            } while (w > 1 || h > 1);
            _opticInfo = new ComputeBuffer(4, 4);
            _view.OutputSize = new Vector4(_opticWidth, _opticHeight, 0, 0);
            _opticCommands = new CommandBuffer { name = "Tarkov HiZ optic" };
            RecordOpticPyramid(shader, copyKernel, reduceKernel);
            AttachOpticCommands();
            Metrics?.Add(RuntimeMetrics.Counter.OpticPyramidAttach);
            if (_seams.DiagnosticAvailable())
            {
                int id = _opticCamera.GetInstanceID();
                var path = _opticCamera.actualRenderingPath;
                if (id != _diagnosticOpticAttach.Id
                    || _opticWidth != _diagnosticOpticAttach.Width
                    || _opticHeight != _diagnosticOpticAttach.Height
                    || _opticLevels.Count != _diagnosticOpticAttach.Levels
                    || path != _diagnosticOpticAttach.Path)
                {
                    _diagnosticOpticAttach.Id = id;
                    _diagnosticOpticAttach.Width = _opticWidth;
                    _diagnosticOpticAttach.Height = _opticHeight;
                    _diagnosticOpticAttach.Levels = _opticLevels.Count;
                    _diagnosticOpticAttach.Path = path;
                    _seams.Diagnostic(
                        "Optic Hi-Z attached: " + DiagnosticCameraIdentity(_opticCamera) + " " + _opticWidth + "x" + _opticHeight
                        + " levels=" + _opticLevels.Count + " path=" + path);
                }
            }
            return true;
        }
        catch (Exception error)
        {
            ReleaseOpticResources();
            _opticResourceFailed = true;
            Log.WarningOnce("optic.resources", "Optic Hi-Z resources could not be created; the optic view restores geometry: " + error.Message);
            return false;
        }
    }

    private void RecordOpticPyramid(ComputeShader shader, int copyKernel, int reduceKernel)
    {
        var cb = _opticCommands;
        cb.SetComputeIntParam(shader, ShaderIds.ReversedId, SystemInfo.usesReversedZBuffer ? 1 : 0);
        cb.SetComputeIntParam(shader, ShaderIds.SourceTokenId, 0);
        // The optic pyramid is built from the optic's own depth; the FPS near-ignore box must never reach it.
        _nearIgnore.BindNearIgnore(cb, shader, null, 0, 0, true);
        ActorMask.BindNoActorMask(cb, shader, copyKernel);
        cb.BeginSample("FuckThisCulling.OpticHiZ");
        for (int i = 0; i < _opticLevels.Count; i++)
        {
            int k = i == 0 ? copyKernel : reduceKernel;
            var dst = _opticLevels[i];
            _sourceSize[0] = i == 0 ? _opticWidth : _opticLevels[i - 1].width;
            _sourceSize[1] = i == 0 ? _opticHeight : _opticLevels[i - 1].height;
            _destSize[0] = dst.width;
            _destSize[1] = dst.height;
            cb.SetComputeIntParams(shader, ShaderIds.SourceSizeId, _sourceSize);
            cb.SetComputeIntParams(shader, ShaderIds.DestinationSizeId, _destSize);
            cb.SetComputeIntParam(shader, ShaderIds.RecordSourceId, i == 0 ? 1 : 0);
            cb.SetComputeBufferParam(shader, k, ShaderIds.DepthInfoId, _opticInfo);
            cb.SetComputeTextureParam(
                shader,
                k,
                ShaderIds.SourceId,
                i == 0 ? new RenderTargetIdentifier(BuiltinRenderTextureType.ResolvedDepth) : new RenderTargetIdentifier(_opticLevels[i - 1]));
            cb.SetComputeTextureParam(shader, k, ShaderIds.DestinationId, dst);
            cb.DispatchCompute(shader, k, (dst.width + 7) / 8, (dst.height + 7) / 8, 1);
        }
        cb.EndSample("FuckThisCulling.OpticHiZ");
    }

    private void AttachOpticCommands()
    {
        var original = _opticCamera.GetCommandBuffers(CameraEvent.BeforeReflections);
        bool attached = false;
        try
        {
            foreach (var cb in original)
                _opticCamera.RemoveCommandBuffer(CameraEvent.BeforeReflections, cb);
            _opticCamera.AddCommandBuffer(CameraEvent.BeforeReflections, _opticCommands);
            foreach (var cb in original)
                _opticCamera.AddCommandBuffer(CameraEvent.BeforeReflections, cb);
            attached = true;
        }
        finally
        {
            if (!attached && _opticCamera != null)
            {
                _opticCamera.RemoveCommandBuffer(CameraEvent.BeforeReflections, _opticCommands);
                foreach (var cb in original)
                    _opticCamera.RemoveCommandBuffer(CameraEvent.BeforeReflections, cb);
                foreach (var cb in original)
                    _opticCamera.AddCommandBuffer(CameraEvent.BeforeReflections, cb);
            }
        }
    }

    /// <summary>Releases the optic pyramid, its depth-info buffer and its command buffer (detaching it from the optic camera first).</summary>
    internal void ReleaseOpticResources()
    {
        _opticBuiltFrame = -1;
        if (_opticCommands != null && _opticCamera != null)
            _opticCamera.RemoveCommandBuffer(CameraEvent.BeforeReflections, _opticCommands);
        _opticCommands?.Release();
        _opticCommands = null;
        _opticInfo?.Release();
        _opticInfo = null;
        if (_opticLevels != null)
        {
            foreach (var rt in _opticLevels)
            {
                rt.Release();
                UnityEngine.Object.Destroy(rt);
            }

            _opticLevels.Clear();
        }
    }

    /// <summary>
    /// The first of the two teardown steps the engine's dispose places apart: detaches the optic command buffer from the optic camera while the engine's own
    /// command buffer is being detached, before the in-flight readbacks are waited on.
    /// </summary>
    internal void DetachOpticCommands()
    {
        if (_opticCommands != null && _opticCamera != null)
            _opticCamera.RemoveCommandBuffer(CameraEvent.BeforeReflections, _opticCommands);
    }

    /// <summary>The second teardown step: releases every resource and forgets the optic camera and its manager.</summary>
    internal void Dispose()
    {
        ReleaseOpticResources();
        _opticCamera = null;
        _opticManager = null;
    }

    #endregion

    #region View and live state

    /// <summary>
    /// Captures the optic view at the optic camera's pre-render: the query and raster view-projections, the depth projection terms and the margin
    /// view-projection that covers the optic and lens footprint. Nothing happens while the engine is inactive, frozen, not live, outside mode D or without resources.
    /// </summary>
    /// <param name="shader">The visibility compute shader.</param>
    /// <param name="copyKernel">The depth copy kernel.</param>
    /// <param name="reduceKernel">The depth reduce kernel.</param>
    internal void CaptureOpticView(ComputeShader shader, int copyKernel, int reduceKernel)
    {
        if (_seams.Inactive() || _seams.Frozen() || !_host.EngineLive || _host.Mode != TestMode.D || !EnsureOpticResources(shader, copyKernel, reduceKernel))
            return;
        var projection = _opticCamera.projectionMatrix;
        var view = _opticCamera.worldToCameraMatrix;
        var query = StableProjection.StableQueryProjection(projection, _opticCamera.nonJitteredProjectionMatrix, _opticWidth, _opticHeight);
        var gpuProjection = GL.GetGPUProjectionMatrix(query, false);
        _view.DepthProjection = StableProjection.DepthProjectionTerms(ref gpuProjection);
        _view.QueryVP = gpuProjection * view;
        _view.RasterVP = GL.GetGPUProjectionMatrix(projection, false) * view;
        _view.Position = _opticCamera.transform.position;
        _view.Near = _opticCamera.nearClipPlane;
        _view.Fov = _opticCamera.fieldOfView;
        // The margin covers the optic view and lens footprint where FPS depth cannot vouch
        // for geometry. Ring results hold existing state near the scope-in position
        // instead of revealing geometry behind the eyepiece.
        var eye = _seams.GameplayCamera().transform.position;
        var rotation = _opticCamera.transform.rotation;
        float marginHalf = _view.Fov * .5f * OpticMarginFovScale;
        var sight = _opticManager != null && _opticManager.OpticCameraManager != null ? _opticManager.OpticCameraManager.CurrentOpticSight : null;
        var lens = sight != null ? sight.LensRenderer : null;
        if (lens != null)
        {
            var b = lens.bounds;
            var toLens = b.center - eye;
            float d = toLens.magnitude;
            if (d > .001f)
            {
                marginHalf = Mathf.Max(
                    marginHalf,
                    (Vector3.Angle(rotation * Vector3.forward, toLens) + Mathf.Atan(b.extents.magnitude / d) * Mathf.Rad2Deg) * OpticLensMarginScale);
            }
        }
        marginHalf = Mathf.Min(marginHalf, 75f);
        var marginView = Matrix4x4.Inverse(Matrix4x4.TRS(eye, rotation, new Vector3(1, 1, -1)));
        _view.MarginVP = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(marginHalf * 2, 1, _view.Near, _opticCamera.farClipPlane), false) * marginView;
        _opticBuiltFrame = Time.frameCount;
    }

    /// <summary>
    /// Derives the live flag from this frame's optic render and handles the two edges: rising records the ring anchor, falling starts the exit hold; both clear
    /// the pending hides.
    /// </summary>
    internal void ObserveOpticLive()
    {
        _opticLive = _opticFrame == Time.frameCount;
        if (_opticLive && !_wasOpticLive)
        {
            var camera = _seams.GameplayCamera();
            _opticRingAnchorValid = camera != null;
            if (_opticRingAnchorValid)
                _opticRingAnchor = camera.transform.position;
            _scheduler.ClearPending();
            Metrics?.Add(RuntimeMetrics.Counter.OpticTransitions);
        }

        // Leaving ADS: the weapon/housing still sweeps across FPS depth for a moment.
        if (!_opticLive && _wasOpticLive)
        {
            _scheduler.ClearPending();
            _opticExitHoldUntil = Time.unscaledTime + OpticExitHoldSeconds;
        }
        _wasOpticLive = _opticLive;
    }

    #endregion

    #region Merge

    /// <summary>
    /// Records the optic merge dispatch for one query slot into the engine's query command buffer, between the test-compact dispatch and the change-mask dispatch.
    /// The slot is marked merged only when the optic view was captured this frame; otherwise nothing is recorded.
    /// </summary>
    /// <param name="cb">The engine's query command buffer.</param>
    /// <param name="slot">The query slot being recorded; its compact buffer receives the merged lanes.</param>
    /// <param name="groups">The thread-group count: one thread per packed word.</param>
    /// <param name="shader">The visibility compute shader.</param>
    /// <param name="bounds">The query boxes buffer.</param>
    internal void RecordOpticMerge(CommandBuffer cb, QuerySlot slot, int groups, ComputeShader shader, ComputeBuffer bounds)
    {
        slot.opticMerged = false;
        if (_seams.Inactive() || !_opticKernelsReady || _opticCommands == null || _opticBuiltFrame != Time.frameCount)
            return;
        int kernel = _opticMergeKernel;
        _fullSize[0] = _opticWidth;
        _fullSize[1] = _opticHeight;
        cb.SetComputeIntParams(shader, ShaderIds.FullSizeId, _fullSize);
        cb.SetComputeMatrixParam(shader, ShaderIds.VpId, _view.QueryVP);
        cb.SetComputeMatrixParam(shader, ShaderIds.RasterVpId, _view.RasterVP);
        cb.SetComputeMatrixParam(shader, ShaderIds.OpticMarginVpId, _view.MarginVP);
        cb.SetComputeVectorParam(shader, ShaderIds.CameraPositionId, _view.Position);
        cb.SetComputeFloatParam(shader, ShaderIds.NearPlaneId, _view.Near);
        cb.SetComputeFloatParam(shader, ShaderIds.DepthBiasId, slot.sourceBias);
        var coverage = _boxes.Coverage;
        cb.SetComputeFloatParam(shader, ShaderIds.DepthBiasMaxMetresId, coverage.DepthBiasMaxMetres);
        cb.SetComputeVectorParam(shader, ShaderIds.DepthProjectionId, _view.DepthProjection);
        cb.SetComputeIntParam(shader, ShaderIds.BoxCountId, slot.sourceBoxCount);
        cb.SetComputeIntParam(shader, ShaderIds.LevelCountId, _opticLevels.Count);
        cb.SetComputeIntParam(shader, ShaderIds.TopOriginId, slot.flipY ? 1 : 0);
        cb.SetComputeFloatParam(
            shader,
            ShaderIds.SmallCullDistanceId,
            coverage.SmallDistanceEnabled ? coverage.SmallDistance * Mathf.Tan(_seams.GameplayCamera().fieldOfView * Mathf.Deg2Rad * .5f) / Mathf.Tan(_view.Fov * Mathf.Deg2Rad * .5f) : 0);
        cb.SetComputeIntParam(shader, ShaderIds.DetailModeId, Math.Min(coverage.DetailMode, 1));
        cb.SetComputeVectorParam(shader, ShaderIds.DetailOutputSizeId, _view.OutputSize);
        cb.SetComputeFloatParam(shader, ShaderIds.DetailMinDistanceId, coverage.DetailDistance);
        cb.SetComputeFloatParam(shader, ShaderIds.DetailMaxDiameterId, coverage.DetailDiameter);
        cb.SetComputeFloatParam(shader, ShaderIds.DetailMaxVisibleAreaId, coverage.DetailVisibleArea);
        cb.SetComputeFloatParam(shader, ShaderIds.DetailBoundsScaleId, coverage.BoxScale);
        cb.SetComputeFloatParam(shader, ShaderIds.DetailBoundsPaddingId, coverage.BoxPadding);
        cb.SetComputeFloatParam(shader, ShaderIds.DetailStaticBoundsPaddingId, coverage.StaticBoxPadding);
        cb.SetComputeTextureParam(shader, kernel, ShaderIds.FullDepthId, _opticLevels[0]);
        cb.SetComputeBufferParam(shader, kernel, ShaderIds.DepthInfoId, _opticInfo);
        cb.SetComputeBufferParam(shader, kernel, ShaderIds.BoxesId, bounds);
        cb.SetComputeBufferParam(shader, kernel, ShaderIds.CompactId, slot.buffer);
        _seams.BindBoxAxes(cb, kernel);
        for (int i = 0; i < 13; i++)
            cb.SetComputeTextureParam(shader, kernel, ShaderIds.HizIds[i], _opticLevels[Math.Min(i, _opticLevels.Count - 1)]);
        // Occlusion from an unchanged eye position is independent of view direction:
        // pre-ADS proof stays valid behind the eyepiece; farther movement falls back to reveal.
        bool ringHold = _opticRingAnchorValid && Vector3.Distance(slot.position, _opticRingAnchor) <= _settings.MotionDistance.Value;
        cb.SetComputeIntParam(shader, ShaderIds.OpticRingHoldId, ringHold ? 1 : 0);
        _decal.BindDecalPolicy(cb, shader, true);
        _nearZone.BindNearZone(cb, shader, slot, true);
        _behind.BindDisabled(cb, shader);
        _nearIgnore.BindNearIgnore(cb, shader, slot, 0, 0, true);
        ActorMask.BindNoActorMask(cb, shader, kernel);
        _seams.FlushHeldMask(cb);
        _heldMask.Bind(cb, shader, kernel);
        _heldMask.SetGlimpseMaxArea(cb, shader, 0);
        cb.DispatchCompute(shader, kernel, groups, 1, 1);
        slot.opticMerged = true;
        OpticMergedQueries++;
        Metrics?.Add(RuntimeMetrics.Counter.OpticMergedQueries);
        if (ringHold)
            OpticRingHoldMerges++;
        else
            OpticRingRevealMerges++;
    }

    #endregion
}
