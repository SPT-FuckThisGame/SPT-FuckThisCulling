using System;
using System.Collections.Generic;
using EFT.CameraControl;
using FuckThisCulling.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private const float OpticMarginFovScale = 1.15f;
    private const float OpticLensMarginScale = 1.1f;
    private const float OpticExitHoldSeconds = .4f;
    private static readonly int OpticMarginVpId = Shader.PropertyToID("OpticMarginVP");
    private static readonly int OpticRingHoldId = Shader.PropertyToID("OpticRingHold");
    private readonly List<RenderTexture> _opticLevels = new List<RenderTexture>(13);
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
    private int _diagnosticOpticAttachId;
    private int _diagnosticOpticAttachWidth;
    private int _diagnosticOpticAttachHeight;
    private int _diagnosticOpticAttachLevels;
    private RenderingPath _diagnosticOpticAttachPath;
    private Matrix4x4 _opticQueryVP;
    private Matrix4x4 _opticRasterVP;
    private Matrix4x4 _opticMarginVP;
    private Vector4 _opticDepthProjection;
    private Vector3 _opticPosition;
    private Vector3 _opticRingAnchor;
    private bool _opticRingAnchorValid;
    private Vector4 _opticOutputSize;
    private float _opticNear;
    private float _opticFov;
    private float _opticExitHoldUntil = -1;
    internal long OpticMergedQueries;
    internal long OpticRingHoldMerges;
    internal long OpticRingRevealMerges;

    private bool IsOpticCamera(Camera c)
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
                if (DiagnosticAvailable)
                    ReportDiagnostic("IsOpticCamera resolved: " + DiagnosticCameraIdentity(next));
            }
            _opticManager = manager;
        }
        return c != null && c == _opticCamera;
    }

    private static string DiagnosticCameraIdentity(Camera c) => c == null ? "none" : c.name + " id=" + c.GetInstanceID();

    private void ReportOtherCameraRestore(Camera c, int count)
    {
        var manager = CameraManager.Exist ? CameraManager.Instance : null;
        var resolved = manager == null || manager.OpticCameraManager == null ? null : manager.OpticCameraManager.Camera;
        var target = c.targetTexture;
        ReportDiagnostic(
            "OtherCamera legacy RestoreAll: " + DiagnosticCameraIdentity(c) + " cameraType=" + c.cameraType + " depth=" + c.depth
            + " cullingMask=0x" + c.cullingMask.ToString("X8") + " target=" + (target == null ? "screen" : target.name + " " + target.width + "x" + target.height)
            + " enabled=" + c.enabled + " activeInHierarchy=" + c.gameObject.activeInHierarchy + " resolvedOptic=" + DiagnosticCameraIdentity(resolved)
            + " CameraManager.Exist=" + CameraManager.Exist + " ownedRestored=" + count);
    }

    private bool PrepareOpticCamera(Camera c)
    {
        if (_disposed || _invalid || !IsOpticCamera(c))
            return false;
        Metrics?.Add(RuntimeMetrics.Counter.OpticCameraCalls);
        _opticFrame = Time.frameCount;
        if (EnsureOpticResources())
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

    private bool EnsureOpticResources()
    {
        if (_disposed || _invalid || _opticCamera == null)
            return false;
        if (!_opticKernelsChecked)
        {
            _opticKernelsChecked = true;
            try
            {
                _opticKernelsReady = _shader.HasKernel("MergeOptic");
                if (_opticKernelsReady)
                    _opticMergeKernel = _shader.FindKernel("MergeOptic");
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
            _opticOutputSize = new Vector4(_opticWidth, _opticHeight, 0, 0);
            _opticCommands = new CommandBuffer { name = "Tarkov HiZ optic" };
            RecordOpticPyramid();
            AttachOpticCommands();
            Metrics?.Add(RuntimeMetrics.Counter.OpticPyramidAttach);
            if (DiagnosticAvailable)
            {
                int id = _opticCamera.GetInstanceID();
                var path = _opticCamera.actualRenderingPath;
                if (id != _diagnosticOpticAttachId
                    || _opticWidth != _diagnosticOpticAttachWidth
                    || _opticHeight != _diagnosticOpticAttachHeight
                    || _opticLevels.Count != _diagnosticOpticAttachLevels
                    || path != _diagnosticOpticAttachPath)
                {
                    _diagnosticOpticAttachId = id;
                    _diagnosticOpticAttachWidth = _opticWidth;
                    _diagnosticOpticAttachHeight = _opticHeight;
                    _diagnosticOpticAttachLevels = _opticLevels.Count;
                    _diagnosticOpticAttachPath = path;
                    ReportDiagnostic(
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

    private void RecordOpticPyramid()
    {
        var cb = _opticCommands;
        cb.SetComputeIntParam(_shader, ReversedId, SystemInfo.usesReversedZBuffer ? 1 : 0);
        cb.SetComputeIntParam(_shader, SourceTokenId, 0);
        // The optic pyramid is built from the optic's own depth; the FPS near-ignore box must never reach it.
        BindNearIgnore(cb, null, true);
        BindNoActorMask(cb, _copyKernel);
        cb.BeginSample("FuckThisCulling.OpticHiZ");
        for (int i = 0; i < _opticLevels.Count; i++)
        {
            int k = i == 0 ? _copyKernel : _reduceKernel;
            var dst = _opticLevels[i];
            _sourceSize[0] = i == 0 ? _opticWidth : _opticLevels[i - 1].width;
            _sourceSize[1] = i == 0 ? _opticHeight : _opticLevels[i - 1].height;
            _destSize[0] = dst.width;
            _destSize[1] = dst.height;
            cb.SetComputeIntParams(_shader, SourceSizeId, _sourceSize);
            cb.SetComputeIntParams(_shader, DestinationSizeId, _destSize);
            cb.SetComputeIntParam(_shader, RecordSourceId, i == 0 ? 1 : 0);
            cb.SetComputeBufferParam(_shader, k, DepthInfoId, _opticInfo);
            cb.SetComputeTextureParam(
                _shader,
                k,
                SourceId,
                i == 0 ? new RenderTargetIdentifier(BuiltinRenderTextureType.ResolvedDepth) : new RenderTargetIdentifier(_opticLevels[i - 1]));
            cb.SetComputeTextureParam(_shader, k, DestinationId, dst);
            cb.DispatchCompute(_shader, k, (dst.width + 7) / 8, (dst.height + 7) / 8, 1);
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

    private void CaptureOpticView()
    {
        if (_disposed || _invalid || Frozen || !_host.EngineLive || _host.Mode != TestMode.D || !EnsureOpticResources())
            return;
        var projection = _opticCamera.projectionMatrix;
        var view = _opticCamera.worldToCameraMatrix;
        var query = StableQueryProjection(projection, _opticCamera.nonJitteredProjectionMatrix, _opticWidth, _opticHeight);
        var gpuProjection = GL.GetGPUProjectionMatrix(query, false);
        _opticDepthProjection = DepthProjectionTerms(ref gpuProjection);
        _opticQueryVP = gpuProjection * view;
        _opticRasterVP = GL.GetGPUProjectionMatrix(projection, false) * view;
        _opticPosition = _opticCamera.transform.position;
        _opticNear = _opticCamera.nearClipPlane;
        _opticFov = _opticCamera.fieldOfView;
        // The margin covers the optic view and lens footprint where FPS depth cannot vouch
        // for geometry. Ring results hold existing state near the scope-in position
        // instead of revealing geometry behind the eyepiece.
        var eye = _camera.transform.position;
        var rotation = _opticCamera.transform.rotation;
        float marginHalf = _opticFov * .5f * OpticMarginFovScale;
        var sight = _opticManager != null && _opticManager.OpticCameraManager != null ? _opticManager.OpticCameraManager.CurrentOpticSight : null;
        var lens = sight != null ? sight.LensRenderer : null;
        if (lens != null)
        {
            var b = lens.bounds;
            var toLens = b.center - eye;
            float d = toLens.magnitude;
            if (d > .001f)
                marginHalf = Mathf.Max(
                    marginHalf,
                    (Vector3.Angle(rotation * Vector3.forward, toLens) + Mathf.Atan(b.extents.magnitude / d) * Mathf.Rad2Deg) * OpticLensMarginScale);
        }
        marginHalf = Mathf.Min(marginHalf, 75f);
        var marginView = Matrix4x4.Inverse(Matrix4x4.TRS(eye, rotation, new Vector3(1, 1, -1)));
        _opticMarginVP = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(marginHalf * 2, 1, _opticNear, _opticCamera.farClipPlane), false) * marginView;
        _opticBuiltFrame = Time.frameCount;
    }

    private void ObserveOpticLive()
    {
        _opticLive = _opticFrame == Time.frameCount;
        if (_opticLive && !_wasOpticLive)
        {
            _opticRingAnchorValid = _camera != null;
            if (_opticRingAnchorValid)
                _opticRingAnchor = _camera.transform.position;
            Scheduler.ClearPending();
            Metrics?.Add(RuntimeMetrics.Counter.OpticTransitions);
        }

        // Leaving ADS: the weapon/housing still sweeps across FPS depth for a moment.
        if (!_opticLive && _wasOpticLive)
        {
            Scheduler.ClearPending();
            _opticExitHoldUntil = Time.unscaledTime + OpticExitHoldSeconds;
        }
        _wasOpticLive = _opticLive;
    }

    private bool OpticHoldActive => _opticLive || Time.unscaledTime < _opticExitHoldUntil;

    private void RecordOpticMerge(Slot slot, int groups)
    {
        slot.opticMerged = false;
        if (_disposed || _invalid || !_opticKernelsReady || _opticCommands == null || _opticBuiltFrame != Time.frameCount)
            return;
        var cb = _renderCommands;
        int kernel = _opticMergeKernel;
        _fullSize[0] = _opticWidth;
        _fullSize[1] = _opticHeight;
        cb.SetComputeIntParams(_shader, FullSizeId, _fullSize);
        cb.SetComputeMatrixParam(_shader, VpId, _opticQueryVP);
        cb.SetComputeMatrixParam(_shader, RasterVpId, _opticRasterVP);
        cb.SetComputeMatrixParam(_shader, OpticMarginVpId, _opticMarginVP);
        cb.SetComputeVectorParam(_shader, CameraPositionId, _opticPosition);
        cb.SetComputeFloatParam(_shader, NearPlaneId, _opticNear);
        cb.SetComputeFloatParam(_shader, DepthBiasId, slot.sourceBias);
        var coverage = Boxes.Coverage;
        cb.SetComputeFloatParam(_shader, DepthBiasMaxMetresId, coverage.DepthBiasMaxMetres);
        cb.SetComputeVectorParam(_shader, DepthProjectionId, _opticDepthProjection);
        cb.SetComputeIntParam(_shader, BoxCountId, slot.sourceBoxCount);
        cb.SetComputeIntParam(_shader, LevelCountId, _opticLevels.Count);
        cb.SetComputeIntParam(_shader, TopOriginId, slot.flipY ? 1 : 0);
        cb.SetComputeFloatParam(
            _shader,
            SmallCullDistanceId,
            coverage.SmallDistanceEnabled ? coverage.SmallDistance * Mathf.Tan(_camera.fieldOfView * Mathf.Deg2Rad * .5f) / Mathf.Tan(_opticFov * Mathf.Deg2Rad * .5f) : 0);
        cb.SetComputeIntParam(_shader, DetailModeId, Math.Min(coverage.DetailMode, 1));
        cb.SetComputeVectorParam(_shader, DetailOutputSizeId, _opticOutputSize);
        cb.SetComputeFloatParam(_shader, DetailMinDistanceId, coverage.DetailDistance);
        cb.SetComputeFloatParam(_shader, DetailMaxDiameterId, coverage.DetailDiameter);
        cb.SetComputeFloatParam(_shader, DetailMaxVisibleAreaId, coverage.DetailVisibleArea);
        cb.SetComputeFloatParam(_shader, DetailBoundsScaleId, coverage.BoxScale);
        cb.SetComputeFloatParam(_shader, DetailBoundsPaddingId, coverage.BoxPadding);
        cb.SetComputeFloatParam(_shader, DetailStaticBoundsPaddingId, coverage.StaticBoxPadding);
        cb.SetComputeTextureParam(_shader, kernel, FullDepthId, _opticLevels[0]);
        cb.SetComputeBufferParam(_shader, kernel, DepthInfoId, _opticInfo);
        cb.SetComputeBufferParam(_shader, kernel, BoxesId, _bounds);
        cb.SetComputeBufferParam(_shader, kernel, CompactId, slot.buffer);
        BindBoxAxes(cb, kernel);
        for (int i = 0; i < 13; i++)
            cb.SetComputeTextureParam(_shader, kernel, HizIds[i], _opticLevels[Math.Min(i, _opticLevels.Count - 1)]);
        // Occlusion from an unchanged eye position is independent of view direction:
        // pre-ADS proof stays valid behind the eyepiece; farther movement falls back to reveal.
        bool ringHold = _opticRingAnchorValid && Vector3.Distance(slot.position, _opticRingAnchor) <= _settings.MotionDistance.Value;
        cb.SetComputeIntParam(_shader, OpticRingHoldId, ringHold ? 1 : 0);
        BindDecalPolicy(cb, true);
        BindNearZone(cb, slot, true);
        BindBehind(cb, slot, true);
        BindNearIgnore(cb, slot, true);
        BindNoActorMask(cb, kernel);
        FlushHeldMask(cb);
        HeldMask.Bind(cb, _shader, kernel);
        HeldMask.SetGlimpseMaxArea(cb, _shader, 0);
        cb.DispatchCompute(_shader, kernel, groups, 1, 1);
        slot.opticMerged = true;
        OpticMergedQueries++;
        Metrics?.Add(RuntimeMetrics.Counter.OpticMergedQueries);
        if (ringHold)
            OpticRingHoldMerges++;
        else
            OpticRingRevealMerges++;
    }

    private void ReleaseOpticResources()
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
}
