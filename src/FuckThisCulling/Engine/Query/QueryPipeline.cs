using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using FuckThisCulling.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

/// <summary>
/// The GPU producer of the Hi-Z query: the depth pyramid, the bounds, info and change-scan buffers, the GPU timing, the query command buffer and its camera
/// attachment, the readback ring and its callbacks, the per-frame submit (capture, record, readback request) and the readback completion.
/// </summary>
/// <remarks>
/// <para>
/// Layer 3. It reads the settings, the host, the query boxes, the held mask, the off-screen behind binding, the packet guards, the dispatch bindings, the actor
/// mask and the optic view, all handed in at construction; it never references the engine root or the engine core. Everything the root owns (the gameplay camera,
/// the failed-open state, the restore, the failure path, the callback timings, the diagnostic channel, the registry counts) arrives as a <see cref="RootSeams"/>
/// delegate. The root drives the order: its entry checks, <see cref="BeginSubmit"/>, the audit, <see cref="CompleteSubmit"/>; and in <c>Dispose</c> it calls
/// <see cref="Release"/>. The packet generation lives in <see cref="PacketGuards"/>; the retained packet stays with the root. Main thread only.
/// </para>
/// </remarks>
internal sealed class QueryPipeline
{
    #region Seams

    /// <summary>The engine-root state and operations the pipeline needs. Built once by the root constructor; no member allocates per call.</summary>
    internal readonly struct RootSeams
    {
        /// <summary>The gameplay camera the engine prepared; read at every use because the root replaces it on a handoff refresh.</summary>
        internal readonly Func<Camera> GameplayCamera;
        /// <summary>The active runtime-metrics capture, or null.</summary>
        internal readonly Func<RuntimeMetrics> Metrics;
        /// <summary>Whether the engine is disposed or frozen, so a readback arriving now is ignored.</summary>
        internal readonly Func<bool> Stopped;
        /// <summary>Marks the engine failed open with a rejection reason (the root's <c>_invalid</c> and <c>Rejection</c>).</summary>
        internal readonly Action<string> Reject;
        /// <summary>The engine's full restore.</summary>
        internal readonly Action RestoreAll;
        /// <summary>The engine's failure path: marks it invalid, restores everything and reports.</summary>
        internal readonly Action<Exception> Fail;
        /// <summary>Records the milliseconds one readback callback took (the root's callback timings).</summary>
        internal readonly Action<double> CallbackTimed;
        /// <summary>Whether another diagnostic line may still be written.</summary>
        internal readonly Func<bool> DiagnosticAvailable;
        /// <summary>Writes one diagnostic line through the root, which appends the owned count and the live/frame suffix.</summary>
        internal readonly Action<string> Diagnostic;
        /// <summary>Whether a churn trace is armed, which asks the packet snapshot for its version sweep.</summary>
        internal readonly Func<bool> TraceActive;
        /// <summary>The number of registered renderer slots.</summary>
        internal readonly Func<int> RegistryCount;
        /// <summary>The sealed slot capacity of the registry.</summary>
        internal readonly Func<int> RegistryCapacity;
        /// <summary>Whether the host is in mode D, the only mode the offscreen-behind cone and the held mask are bound live in.</summary>
        internal readonly Func<bool> ModeD;

        /// <summary>Creates the seams; the parameters follow the field order.</summary>
        internal RootSeams(Func<Camera> camera, Func<RuntimeMetrics> metrics, Func<bool> stopped, Action<string> reject, Action restoreAll, Action<Exception> fail,
            Action<double> callbackTimed, Func<bool> diagnosticAvailable, Action<string> diagnostic, Func<bool> traceActive, Func<int> registryCount,
            Func<int> registryCapacity, Func<bool> modeD)
        {
            GameplayCamera = camera;
            Metrics = metrics;
            Stopped = stopped;
            Reject = reject;
            RestoreAll = restoreAll;
            Fail = fail;
            CallbackTimed = callbackTimed;
            DiagnosticAvailable = diagnosticAvailable;
            Diagnostic = diagnostic;
            TraceActive = traceActive;
            RegistryCount = registryCount;
            RegistryCapacity = registryCapacity;
            ModeD = modeD;
        }
    }

    #endregion

    #region State

    /// <summary>
    /// One depth-pyramid level with the values the per-frame recording needs, read once when the level is allocated: a RenderTexture's size is fixed after
    /// <c>Create</c> and its identifier is its instance ID, so neither changes until <see cref="ReleaseLevels"/> drops the level.
    /// </summary>
    private readonly struct PyramidLevel
    {
        /// <summary>The level's render texture; owned by the pipeline and destroyed in <see cref="ReleaseLevels"/>.</summary>
        internal readonly RenderTexture Texture;
        /// <summary>The texture as a command-buffer target (the implicit conversion the recording would otherwise repeat per frame).</summary>
        internal readonly RenderTargetIdentifier Id;
        /// <summary>The level's width in texels.</summary>
        internal readonly int Width;
        /// <summary>The level's height in texels.</summary>
        internal readonly int Height;

        /// <summary>Captures a freshly allocated level.</summary>
        /// <param name="texture">The render texture.</param>
        /// <param name="width">Its width, as allocated.</param>
        /// <param name="height">Its height, as allocated.</param>
        internal PyramidLevel(RenderTexture texture, int width, int height)
        {
            Texture = texture;
            Id = texture;
            Width = width;
            Height = height;
        }
    }

    private readonly PluginSettings _settings;
    private readonly QueryBoxes _boxes;
    private readonly HeldMask _heldMask;
    private readonly BehindHides _behind;
    private readonly PacketGuards _guards;
    private readonly ActorMask _actorMask;
    private readonly DecalPolicy _decal;
    private readonly NearOccluderIgnore _nearIgnore;
    private readonly NearZone _nearZone;
    private readonly DetailPixelSpace _detailPixels;
    private readonly OpticView _optic;
    private readonly RootSeams _seams;
    private readonly ComputeShader _shader;
    private readonly List<PyramidLevel> _levels = [];
    private readonly QuerySlot[] _slots = new QuerySlot[3];
    private readonly int[] _sourceSize = new int[2];
    private readonly int[] _destSize = new int[2];
    private ComputeBuffer _bounds;
    private ComputeBuffer _info;
    private ComputeBuffer _axesBounds;
    private ComputeBuffer _previousVisibility;
    private GpuTiming _timing;
    private CommandBuffer _renderCommands;
    private int _width, _height, _words, _mask, _serial, _lastQuery = -1;
    private int _compactWords, _dirtyMaskWords;
    private int _copyKernel, _reduceKernel, _queryKernel, _changeKernel;
    private int _lastSubmissionFrame = -1;
    private bool _depthMapping;

    /// <summary>Queries submitted to the GPU.</summary>
    internal long Submitted { get; private set; }

    /// <summary>Frames that found every ring slot busy or unconsumed and submitted nothing.</summary>
    internal long BusyDrops { get; private set; }

    /// <summary>Readbacks that failed or returned unexpected metadata.</summary>
    internal long ReadbackErrors { get; private set; }

    /// <summary>Creates the pipeline with no GPU resources; the root's staged preparation allocates them step by step. The ring is bound to <paramref name="guards"/> when it is created.</summary>
    internal QueryPipeline(PluginSettings settings, QueryBoxes boxes, HeldMask heldMask, BehindHides behind, PacketGuards guards,
        ActorMask actorMask, DecalPolicy decal, NearOccluderIgnore nearIgnore, NearZone nearZone, DetailPixelSpace detailPixels, OpticView optic,
        ComputeShader shader, RootSeams seams)
    {
        _settings = settings;
        _boxes = boxes;
        _heldMask = heldMask;
        _behind = behind;
        _guards = guards;
        _actorMask = actorMask;
        _decal = decal;
        _nearIgnore = nearIgnore;
        _nearZone = nearZone;
        _detailPixels = detailPixels;
        _optic = optic;
        _shader = shader;
        _seams = seams;
    }

    #endregion

    #region Layout and statistics

    /// <summary>The prepared camera's pixel width.</summary>
    internal int Width => _width;
    /// <summary>The prepared camera's pixel height.</summary>
    internal int Height => _height;
    /// <summary>The prepared camera's culling mask.</summary>
    internal int Mask => _mask;
    /// <summary>The readback payload size in 32-bit words (header, packed lanes, dirty-mask words).</summary>
    internal int Words => _words;
    /// <summary>The packed-lane words including the four header words.</summary>
    internal int CompactWords => _compactWords;
    /// <summary>The readback payload size in bytes.</summary>
    internal int PayloadBytes => _words * 4;
    /// <summary>Whether a query was submitted this frame.</summary>
    internal bool SubmittedThisFrame => _lastSubmissionFrame == Time.frameCount;
    /// <summary>Whether this frame's submit already passed its layout check, which makes a second prepare callback in the same frame a duplicate.</summary>
    internal bool QueriedThisFrame => _lastQuery == Time.frameCount;
    /// <summary>The last GPU Hi-Z pass time in milliseconds, NaN without timing.</summary>
    internal double HiZMs => _timing == null ? double.NaN : _timing.HiZ;
    /// <summary>The last GPU query pass time in milliseconds, NaN without timing.</summary>
    internal double QueryMs => _timing == null ? double.NaN : _timing.Query;
    /// <summary>Timestamp records the native helper dropped; 0 without timing.</summary>
    internal int TimingDrops => _timing == null ? 0 : _timing.Drops;
    /// <summary>Timestamp records the native helper reported invalid; 0 without timing.</summary>
    internal int TimingInvalid => _timing == null ? 0 : _timing.Invalid;
    /// <summary>The accumulated GPU time of both passes in milliseconds, NaN without timing.</summary>
    internal double GpuTotalMs => _timing?.TotalMs ?? double.NaN;
    /// <summary>The number of completed GPU timing samples; 0 without timing.</summary>
    internal int GpuSamples => _timing?.Samples ?? 0;
    /// <summary>Whether GPU timing is running.</summary>
    internal bool GpuEnabled => _timing != null;

    /// <summary>Whether the depth is sampled with the Y axis flipped. Live-tracked: the root writes it at construction, on commit and when the setting changes.</summary>
    internal bool DepthMapping
    {
        get => _depthMapping;
        set => _depthMapping = value;
    }

    /// <summary>Stores the camera layout the pyramid and the readback metadata are checked against.</summary>
    internal void SetLayout(int width, int height, int mask)
    {
        _width = width;
        _height = height;
        _mask = mask;
    }

    /// <summary>The display size of the current gameplay camera's detail output; <see cref="Vector2.zero"/> disables the detail policy.</summary>
    internal Vector2 DetailDisplaySize() => _detailPixels.DetailDisplaySize();

    /// <summary>Drops the actor mask's own target and cached bridge after the gameplay camera was replaced.</summary>
    internal void ResetActorMaskForCamera() => _actorMask.ResetActorMaskForCamera();

    /// <summary>Stores the current decal settings; on a change the root's invalidation runs once.</summary>
    internal void SyncDecalPolicy() => _decal.SyncDecalPolicy();

    /// <summary>Recognizes and prepares an optic camera with the pipeline's shader and kernels; false when the camera is not an optic.</summary>
    internal bool PrepareOpticCamera(Camera c) => _optic.PrepareOpticCamera(c, _shader, _copyKernel, _reduceKernel);

    /// <summary>Captures the optic camera's view with the pipeline's shader and kernels.</summary>
    internal void CaptureOpticView() => _optic.CaptureOpticView(_shader, _copyKernel, _reduceKernel);

    #endregion

    #region Allocation

    /// <summary>Allocates the bounds buffer for the sealed slot capacity.</summary>
    internal void AllocateBounds(int capacity) => _bounds = new ComputeBuffer(capacity, 32);
    /// <summary>Allocates the oriented-box axes buffer for the sealed slot capacity.</summary>
    internal void AllocateAxes(int capacity) => _axesBounds = new ComputeBuffer(capacity, 48);
    /// <summary>Allocates the held mask's words and buffer for the registry's capacity.</summary>
    internal void AllocateHeldMask() => _heldMask.Ensure(_seams.RegistryCapacity(), _seams.RegistryCount());
    /// <summary>Allocates the depth-info buffer.</summary>
    internal void AllocateInfo() => _info = new ComputeBuffer(4, 4);

    /// <summary>Sizes the readback payload for the sealed slot capacity and allocates the previous-visibility buffer of the change scan.</summary>
    internal void AllocateChangeScan(int capacity)
    {
        _compactWords = 4 + (capacity + 3) / 4;
        _dirtyMaskWords = ((_compactWords - 4) + 31) / 32;
        _words = _compactWords + 1 + _dirtyMaskWords;
        _changeKernel = _shader.FindKernel("MarkChangedWords");
        _previousVisibility = new ComputeBuffer(_compactWords - 3, 4);
        _previousVisibility.SetData(new uint[_compactWords - 3]);
    }

    /// <summary>
    /// Binds the packet guards to the ring and creates the ring slots one per step: the compact buffer, its CPU copy, the timing packet and the readback callback,
    /// which is created once per slot.
    /// </summary>
    internal System.Collections.IEnumerator AllocateRingSteps()
    {
        _guards.Bind(_slots.Length);
        for (int i = 0; i < _slots.Length; i++)
        {
            var slot = new QuerySlot { index = i };
            _slots[i] = slot;
            slot.buffer = new ComputeBuffer(_words, 4);
            slot.data = new uint[_words];
            slot.buffer.SetData(slot.data);
            slot.packet = Marshal.AllocHGlobal(8);
            slot.callback = r => Read(slot, r);
            yield return null;
        }
    }

    /// <summary>Creates the depth pyramid for the current layout, one level per step.</summary>
    internal System.Collections.IEnumerator PrepareCameraHierarchySteps()
    {
        int w = _width, h = _height;
        do
        {
            w = (w + 1) / 2;
            h = (h + 1) / 2;
            var rt = new RenderTexture(w, h, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
            {
                name = "FuckThisCulling",
                enableRandomWrite = true,
                filterMode = FilterMode.Point
            };
            _levels.Add(new PyramidLevel(rt, w, h));
            if (!rt.Create())
                throw new InvalidOperationException("HiZ allocation failed");
            yield return null;
        } while (w > 1 || h > 1);
    }

    /// <summary>Throws when the pyramid has more levels than the shader binds.</summary>
    internal void CheckHierarchyCapacity()
    {
        if (_levels.Count > 13)
            throw new InvalidOperationException("Viewport exceeds hierarchy capacity");
    }

    /// <summary>Resolves the copy, reduce and query kernels.</summary>
    internal void ResolveKernels()
    {
        _copyKernel = _shader.FindKernel("CopyDepth");
        _reduceKernel = _shader.FindKernel("ReduceDepth");
        _queryKernel = _shader.FindKernel("TestCompact");
    }

    /// <summary>Starts the GPU timing when the setting is on; a failure is logged once and leaves it off.</summary>
    internal void CreateTiming()
    {
        if (_settings.GpuTimers.Value)
        {
            try
            {
                _timing = new GpuTiming(ModPaths.PluginDir, _levels[0].Texture);
            }
            catch (Exception ex)
            {
                Log.WarningOnce("GpuTiming", "GPU timing unavailable: " + ex.Message);
            }
        }
    }

    /// <summary>Creates the query command buffer.</summary>
    internal void CreateCommands() => _renderCommands = new CommandBuffer { name = "Tarkov HiZ compact" };

    /// <summary>Uploads every box (and its axes) to the GPU buffers.</summary>
    internal void UploadAll() => _boxes.UploadAll(_bounds, _axesBounds);

    /// <summary>Releases the pyramid, stops the timing and clears the commands, ahead of a rebuild for a replaced or resized camera.</summary>
    internal void ResetHierarchy()
    {
        ReleaseLevels();
        DisposeTiming();
        _renderCommands?.Clear();
    }

    /// <summary>
    /// Releases every GPU resource the pipeline owns, in the engine's disposal order: the command buffer, the timing, the ring buffers and packets, the bounds,
    /// info and axes buffers, the held mask, the previous-visibility buffer, the actor mask and the pyramid. Call after the readbacks drained and the optic released.
    /// </summary>
    internal void Release()
    {
        _renderCommands?.Release();
        _renderCommands = null;
        DisposeTiming();
        foreach (var slot in _slots)
        {
            if (slot != null)
            {
                slot.buffer?.Release();
                slot.buffer = null;
                if (slot.packet != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(slot.packet);
                    slot.packet = IntPtr.Zero;
                }
            }
        }

        _bounds?.Release();
        _bounds = null;
        _info?.Release();
        _info = null;
        _axesBounds?.Release();
        _axesBounds = null;
        _heldMask.Release();
        _previousVisibility?.Release();
        _previousVisibility = null;
        _actorMask.ReleaseActorMask();
        ReleaseLevels();
    }

    private void ReleaseLevels()
    {
        foreach (var level in _levels)
        {
            level.Texture.Release();
            UnityEngine.Object.Destroy(level.Texture);
        }
        _levels.Clear();
    }

    private void DisposeTiming()
    {
        _timing?.Dispose();
        _timing = null;
    }

    #endregion

    #region Camera commands

    /// <summary>Inserts the query command buffer first at <see cref="CameraEvent.BeforeReflections"/>, preserving the order of the camera's other buffers; restores them on failure.</summary>
    internal void AttachCameraCommands()
    {
        var camera = _seams.GameplayCamera();
        var original = camera.GetCommandBuffers(CameraEvent.BeforeReflections);
        bool attached = false;
        try
        {
            foreach (var cb in original)
                camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, cb);
            camera.AddCommandBuffer(CameraEvent.BeforeReflections, _renderCommands);
            foreach (var cb in original)
                camera.AddCommandBuffer(CameraEvent.BeforeReflections, cb);
            attached = true;
        }
        finally
        {
            if (!attached && camera != null)
            {
                camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, _renderCommands);
                foreach (var cb in original)
                    camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, cb);
                foreach (var cb in original)
                    camera.AddCommandBuffer(CameraEvent.BeforeReflections, cb);
            }
        }
    }

    /// <summary>Removes the query command buffer from the gameplay camera when both exist.</summary>
    internal void DetachCameraCommands()
    {
        var camera = _seams.GameplayCamera();
        if (_renderCommands != null && camera != null)
            camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, _renderCommands);
    }

    /// <summary>Clears the recorded query commands.</summary>
    internal void ClearCommands() => _renderCommands?.Clear();

    /// <summary>Waits for every pending readback when a ring slot is busy. Only mode, scene and camera teardown calls this; the steady state never waits.</summary>
    internal void WaitBusyReadbacks()
    {
        if (_slots.Any(s => s != null && s.busy))
            AsyncGPUReadback.WaitAllRequests();
    }

    #endregion

    #region Ring

    /// <summary>Clears the ready flag of every ring slot: a discarded packet generation never publishes a result.</summary>
    internal void ClearRing()
    {
        foreach (var slot in _slots)
        {
            if (slot != null)
                slot.ready = false;
        }
    }

    /// <summary>
    /// Picks the newest ready packet of the current generation that is newer than the consumed and retained ones, retires the others as rejected or superseded
    /// and the previous retained packet, and returns the packet to retain.
    /// </summary>
    /// <param name="retained">The currently retained packet, or null.</param>
    /// <param name="lastConsumedToken">The token of the last consumed query.</param>
    /// <param name="metrics">The active metrics capture, or null.</param>
    /// <returns>The newest eligible packet, or <paramref name="retained"/> when none is newer.</returns>
    internal QuerySlot TakeNewest(QuerySlot retained, int lastConsumedToken, RuntimeMetrics metrics)
    {
        QuerySlot newest = null;
        int floor = Math.Max(lastConsumedToken, retained == null ? -1 : retained.token);
        foreach (var s in _slots)
        {
            if (s != retained && s.ready)
            {
                if (s.generation != _guards.Generation || s.token <= floor)
                {
                    metrics?.Add(RuntimeMetrics.Counter.ReadyRejected);
                    s.ready = false;
                    continue;
                }
                if (newest == null || s.token > newest.token)
                    newest = s;
            }
        }

        if (newest == null)
            return retained;
        if (retained != null)
            retained.ready = false;
        foreach (var s in _slots)
        {
            if (s != newest && s.ready)
            {
                metrics?.Add(RuntimeMetrics.Counter.ReadySuperseded);
                s.ready = false;
            }
        }

        return newest;
    }

    /// <summary>The ring slot that carries a query token, or null. Diagnostics only.</summary>
    internal QuerySlot FindSlot(int token)
    {
        foreach (var slot in _slots)
        {
            if (slot != null && slot.token == token && token > 0)
                return slot;
        }

        return null;
    }

    #endregion

    #region Submit

    /// <summary>
    /// The first half of a submit, after the root's entry checks: validates the camera layout (a mismatch fails open and restores) then syncs the decal policy and
    /// stamps the query frame. The root runs the audit between this and <see cref="CompleteSubmit"/>.
    /// </summary>
    /// <param name="c">The gameplay camera that is about to render.</param>
    /// <returns>False when the layout check failed open and the submit must stop.</returns>
    internal bool BeginSubmit(Camera c)
    {
        var coverage = _boxes.Coverage;
        // c is the camera the root's delegate returns (PreRender matched it), so the size read here is the one DetailDisplaySize would read.
        int width = c.pixelWidth, height = c.pixelHeight;
        if (width != _width || height != _height || c.cullingMask != _mask || coverage.DetailMode > 0 && _detailPixels.DetailDisplaySize(c, width, height) != coverage.DetailOutputSize)
        {
            if (_seams.DiagnosticAvailable())
            {
                var display = coverage.DetailMode > 0 ? _detailPixels.DetailDisplaySize(c, width, height) : coverage.DetailOutputSize;
                _seams.Diagnostic("PreRender camera layout restore:" +
                    (width != _width ? " pixelWidth=" + _width + "->" + width : "") +
                    (height != _height ? " pixelHeight=" + _height + "->" + height : "") +
                    (c.cullingMask != _mask ? " cullingMask=0x" + _mask.ToString("X8") + "->0x" + c.cullingMask.ToString("X8") : "") +
                    (coverage.DetailMode > 0 && display != coverage.DetailOutputSize ? " DetailDisplaySize=" + coverage.DetailOutputSize + "->" + display : ""));
            }
            _seams.Reject("camera layout");
            _optic.ReleaseOpticResources();
            _seams.RestoreAll();
            return false;
        }
        _decal.SyncDecalPolicy();
        _lastQuery = Time.frameCount;
        return true;
    }

    /// <summary>
    /// The second half of a submit: uploads the dirty bounds, drains the timing, picks a free ring slot (none: counts a busy drop and clears the commands),
    /// captures the source, records the commands and the readback and marks the slot busy. When the capture or the recording throws, the picked slot goes back to
    /// the free state and the exception propagates; the root clears the commands and fails open.
    /// </summary>
    internal void CompleteSubmit()
    {
        FlushBounds();
        _timing?.Drain();
        QuerySlot slot = null;
        foreach (var s in _slots)
        {
            if (!s.busy && !s.ready)
            {
                slot = s;
                break;
            }
        }

        if (slot == null)
        {
            BusyDrops++;
            _renderCommands?.Clear();
            return;
        }
        try
        {
            // BeginSubmit stamped this callback's frame; the root runs it first in the same synchronous PreRender.
            int frame = _lastQuery;
            PrepareQuerySlot(slot, frame);
            slot.diagnosticWidth = _width;
            slot.diagnosticHeight = _height;
            slot.diagnosticMask = _mask;
            Record(slot);
            slot.busy = true;
            Submitted++;
            var metrics = _seams.Metrics();
            metrics?.Add(RuntimeMetrics.Counter.Submissions);
            _lastSubmissionFrame = frame;
            metrics?.Add(RuntimeMetrics.Counter.FullQuerySubmissions);
        }
        catch
        {
            slot.busy = false;
            slot.ready = false;
            throw;
        }
    }

    private void FlushBounds()
    {
        var stats = _boxes.Flush(_bounds, _axesBounds);
        if (stats.Entries == 0)
            return;
        var metrics = _seams.Metrics();
        metrics?.Add(RuntimeMetrics.Counter.DirtyBoundsEntries, stats.Entries);
        metrics?.Add(RuntimeMetrics.Counter.BoundsUploadRanges, stats.Ranges);
        metrics?.Add(RuntimeMetrics.Counter.BoundsUploadElements, stats.Elements);
    }

    private void CaptureSource(QuerySlot slot, int frame)
    {
        var camera = _seams.GameplayCamera();
        var transform = camera.transform;
        slot.frame = frame;
        slot.position = transform.position;
        slot.rotation = transform.rotation;
        slot.projection = camera.projectionMatrix;
        slot.flipY = _depthMapping;
        slot.queryProjection = StableProjection.StableQueryProjection(slot.projection, camera.nonJitteredProjectionMatrix, _width, _height);
        slot.sourceView = camera.worldToCameraMatrix;
        slot.sourceQueryVP = CensusQueryMatrix(slot, slot.sourceView);
        slot.sourceRasterVP = GL.GetGPUProjectionMatrix(slot.projection, false) * slot.sourceView;
        slot.sourceNear = camera.nearClipPlane;
        slot.sourceBias = _settings.DepthBias.Value;
        slot.detailThresholdScale = DetailPixelSpace.ThresholdScale(_boxes.Coverage.DetailOutputSize.y, slot.queryProjection);
        slot.sourceBoxCount = _seams.RegistryCount();
        _guards.Snapshot(slot.index, _seams.TraceActive());
    }

    // Saves the exact GPU clip-space matrix the query already needs into the slot's census fields (the census compares against it); returns the query view-projection.
    // Frozen mode discards the retained slot, but leaves its slot and packet alive.
    private Matrix4x4 CensusQueryMatrix(QuerySlot slot, Matrix4x4 view)
    {
        slot.censusBoxCount = _seams.RegistryCount();
        var gpuProjection = GL.GetGPUProjectionMatrix(slot.queryProjection, false);
        slot.sourceDepthProjection = StableProjection.DepthProjectionTerms(ref gpuProjection);
        return slot.censusQueryVP = gpuProjection * view;
    }

    private void PrepareQuerySlot(QuerySlot slot, int frame)
    {
        slot.token = ++_serial;
        slot.generation = _guards.Generation;
        CaptureSource(slot, frame);
    }

    #endregion

    #region Recording

    private void Record(QuerySlot slot)
    {
        RecordQueryCommands(slot, new RenderTargetIdentifier(BuiltinRenderTextureType.ResolvedDepth));
    }

    private void RecordQueryCommands(QuerySlot slot, RenderTargetIdentifier sourceDepth)
    {
        var cb = _renderCommands;
        cb.Clear();
        if (_timing != null)
        {
            Marshal.WriteInt32(slot.packet, slot.token);
            cb.IssuePluginEventAndData(_timing.Callback, 0, slot.packet);
        }
        cb.SetComputeIntParam(_shader, ShaderIds.ReversedId, ShaderIds.ReversedZ ? 1 : 0);
        cb.SetComputeIntParam(_shader, ShaderIds.SourceTokenId, slot.token);
        // One bind covers the level-0 copy and the query kernel's FullDepth reads. The ignore is bound disabled while the optic is live (the same flag that makes FPS packets reveal-only and runs the optic merge):
        // the scope and weapon are already covered by the hands stencil (IgnoreActors), and an ignored near scope housing must not reveal the level behind it. Live is current here: the root's PreCull
        // ran ObserveOpticLive for this camera and frame before PreRender records, and the optic camera renders (and stamps its frame) before the FPS camera. It drops with the optic, not with the exit hold.
        _nearIgnore.BindNearIgnore(cb, _shader, slot, _width, _height, _optic.Live);
        int level0Kernel = _copyKernel;
        int kernel = _queryKernel;
        // The mask is drawn before the level-0 copy and read by it and by the query's full-depth refinements.
        _actorMask.BindActorMask(cb, _shader, _seams.GameplayCamera(), _width, _height, level0Kernel, kernel);
        _seams.Metrics()?.Add(RuntimeMetrics.Counter.SnapshotBuilds);
        cb.BeginSample("FuckThisCulling.HiZ");
        for (int i = 0; i < _levels.Count; i++)
        {
            int k = i == 0 ? level0Kernel : _reduceKernel;
            var dst = _levels[i];
            _sourceSize[0] = i == 0 ? _width : _levels[i - 1].Width;
            _sourceSize[1] = i == 0 ? _height : _levels[i - 1].Height;
            _destSize[0] = dst.Width;
            _destSize[1] = dst.Height;
            cb.SetComputeIntParams(_shader, ShaderIds.SourceSizeId, _sourceSize);
            cb.SetComputeIntParams(_shader, ShaderIds.DestinationSizeId, _destSize);
            cb.SetComputeIntParam(_shader, ShaderIds.RecordSourceId, i == 0 ? 1 : 0);
            cb.SetComputeBufferParam(_shader, k, ShaderIds.DepthInfoId, _info);
            cb.SetComputeTextureParam(_shader, k, ShaderIds.SourceId, i == 0 ? sourceDepth : _levels[i - 1].Id);
            cb.SetComputeTextureParam(_shader, k, ShaderIds.DestinationId, dst.Id);
            cb.DispatchCompute(_shader, k, (dst.Width + 7) / 8, (dst.Height + 7) / 8, 1);
        }
        cb.EndSample("FuckThisCulling.HiZ");
        if (_timing != null)
            cb.IssuePluginEventAndData(_timing.Callback, 1, slot.packet);
        cb.BeginSample("FuckThisCulling.Query");
        // Scratch again: SetComputeIntParams copies the values when it records, as the per-level sizes above rely on.
        _sourceSize[0] = _width;
        _sourceSize[1] = _height;
        cb.SetComputeIntParams(_shader, ShaderIds.FullSizeId, _sourceSize);
        cb.SetComputeIntParam(_shader, ShaderIds.BoxCountId, slot.sourceBoxCount);
        cb.SetComputeIntParam(_shader, ShaderIds.LevelCountId, _levels.Count);
        cb.SetComputeIntParam(_shader, ShaderIds.TopOriginId, slot.flipY ? 1 : 0);
        cb.SetComputeMatrixParam(_shader, ShaderIds.VpId, slot.sourceQueryVP);
        cb.SetComputeVectorParam(_shader, ShaderIds.CameraPositionId, slot.position);
        cb.SetComputeFloatParam(_shader, ShaderIds.NearPlaneId, slot.sourceNear);
        cb.SetComputeFloatParam(_shader, ShaderIds.DepthBiasId, slot.sourceBias);
        var coverage = _boxes.Coverage;
        cb.SetComputeFloatParam(_shader, ShaderIds.DepthBiasMaxMetresId, coverage.DepthBiasMaxMetres);
        cb.SetComputeVectorParam(_shader, ShaderIds.DepthProjectionId, slot.sourceDepthProjection);
        cb.SetComputeMatrixParam(_shader, ShaderIds.RasterVpId, slot.sourceRasterVP);
        cb.SetComputeIntParam(_shader, ShaderIds.DetailModeId, coverage.DetailMode);
        cb.SetComputeVectorParam(_shader, ShaderIds.DetailOutputSizeId, new Vector4(coverage.DetailOutputSize.x, coverage.DetailOutputSize.y, 0, 0));
        cb.SetComputeFloatParam(_shader, ShaderIds.DetailMinDistanceId, coverage.DetailDistance);
        // The thresholds are configured for the reference view (DetailPixelSpace.ThresholdScale); diameter scales linearly, areas with its square.
        float detailScale = slot.detailThresholdScale;
        cb.SetComputeFloatParam(_shader, ShaderIds.DetailMaxDiameterId, coverage.DetailDiameter * detailScale);
        cb.SetComputeFloatParam(_shader, ShaderIds.DetailMaxVisibleAreaId, coverage.DetailVisibleArea * detailScale * detailScale);
        cb.SetComputeFloatParam(_shader, ShaderIds.DetailBoundsScaleId, coverage.BoxScale);
        cb.SetComputeFloatParam(_shader, ShaderIds.DetailBoundsPaddingId, coverage.BoxPadding);
        cb.SetComputeFloatParam(_shader, ShaderIds.DetailStaticBoundsPaddingId, coverage.StaticBoxPadding);
        _decal.BindDecalPolicy(cb, _shader, false);
        _nearZone.BindNearZone(cb, _shader, slot, false);
        BindBehind(cb, slot, false);
        cb.SetComputeTextureParam(_shader, kernel, ShaderIds.FullDepthId, sourceDepth);
        cb.SetComputeFloatParam(_shader, ShaderIds.SmallCullDistanceId, coverage.SmallDistanceEnabled ? coverage.SmallDistance : 0);
        cb.SetComputeBufferParam(_shader, kernel, ShaderIds.BoxesId, _bounds);
        cb.SetComputeBufferParam(_shader, kernel, ShaderIds.DepthInfoId, _info);
        cb.SetComputeBufferParam(_shader, kernel, ShaderIds.CompactId, slot.buffer);
        BindBoxAxes(cb, kernel);
        for (int i = 0; i < 13; i++)
            cb.SetComputeTextureParam(_shader, kernel, ShaderIds.HizIds[i], _levels[Math.Min(i, _levels.Count - 1)].Id);
        FlushHeldMask(cb, detailScale);
        _heldMask.Bind(cb, _shader, kernel);
        // TestCompact runs one box per thread (four adjacent threads build one packed word); MergeOptic keeps one thread per packed word.
        int packedWords = (slot.sourceBoxCount + 3) / 4;
        cb.DispatchCompute(_shader, kernel, (packedWords * 4 + 63) / 64, 1, 1);
        int groups = (packedWords + 63) / 64;
        _optic.RecordOpticMerge(cb, slot, groups, _shader, _bounds);
        cb.SetComputeIntParam(_shader, ShaderIds.PackedWordCountId, _compactWords - 4);
        cb.SetComputeIntParam(_shader, ShaderIds.DirtyMaskOffsetId, _compactWords);
        cb.SetComputeBufferParam(_shader, _changeKernel, ShaderIds.CompactId, slot.buffer);
        cb.SetComputeBufferParam(_shader, _changeKernel, ShaderIds.PreviousVisibilityId, _previousVisibility);
        cb.DispatchCompute(_shader, _changeKernel, _dirtyMaskWords, 1, 1);
        cb.EndSample("FuckThisCulling.Query");
        if (_timing != null)
            cb.IssuePluginEventAndData(_timing.Callback, 2, slot.packet);
        cb.RequestAsyncReadback(slot.buffer, _words * 4, 0, slot.callback);
    }

    // Bound disabled (zero enable flag) for the optic merge, outside mode D, while the setting is off or without a usable cone.
    private void BindBehind(CommandBuffer cb, QuerySlot slot, bool optic)
    {
        if (optic || slot == null || !_seams.ModeD())
            _behind.BindDisabled(cb, _shader);
        else
            _behind.Bind(cb, _shader, slot.rotation, slot.queryProjection);
    }

    /// <summary>Binds the oriented-box axes and the oriented flag for a kernel; the flag is off while the axes buffer is absent.</summary>
    internal void BindBoxAxes(CommandBuffer cb, int kernel)
    {
        cb.SetComputeIntParam(_shader, ShaderIds.OrientedBoxesId, _boxes.Coverage.OrientedBounds && _axesBounds != null ? 1 : 0);
        if (_axesBounds != null)
            cb.SetComputeBufferParam(_shader, kernel, ShaderIds.BoxAxesId, _axesBounds);
    }

    /// <summary>Uploads the held mask's per-dispatch scalars into the command buffer.</summary>
    /// <param name="cb">The command buffer the dispatch is recorded on.</param>
    /// <param name="detailScale">The dispatch's <see cref="QuerySlot.detailThresholdScale"/>; the held-glimpse area scales with its square.</param>
    internal void FlushHeldMask(CommandBuffer cb, float detailScale)
    {
        var coverage = _boxes.Coverage;
        _heldMask.Flush(cb, _shader, _seams.RegistryCapacity(), _seams.RegistryCount(), _seams.ModeD() ? 1 : 0,
            coverage.DetailMode >= 2 ? coverage.HeldGlimpseArea * detailScale * detailScale : 0);
    }

    #endregion

    #region Readback

    private void Read(QuerySlot slot, AsyncGPUReadbackRequest request)
    {
        var start = Stopwatch.GetTimestamp();
        var metrics = _seams.Metrics();
        bool metricMain = metrics?.CallbackThread() ?? false;
        metrics?.Add(RuntimeMetrics.Counter.Completions);
        try
        {
            if (_seams.Stopped() || slot.generation != _guards.Generation)
            {
                metrics?.Add(RuntimeMetrics.Counter.CompletionIgnored);
                return;
            }
            if (request.hasError)
            {
                metrics?.Add(RuntimeMetrics.Counter.CompletionErrors);
                ReadbackErrors++;
                _seams.Reject("GPU readback");
                _optic.ReleaseOpticResources();
                _seams.RestoreAll();
                return;
            }
            var data = request.GetData<uint>();
            int count = _words;
            if (data.Length != count || data[0] != _width || data[1] != _height || data[2] != 0 || data[3] != slot.token)
            {
                metrics?.Add(RuntimeMetrics.Counter.CompletionErrors);
                ReadbackErrors++;
                _seams.Reject("GPU source metadata");
                _optic.ReleaseOpticResources();
                _seams.RestoreAll();
                return;
            }
            long copyStart = metrics?.Begin() ?? 0;
            data.CopyTo(slot.data);
            if (metrics != null)
            {
                metrics.Elapsed(RuntimeMetrics.Counter.CopyMs, copyStart);
                metrics.Add(RuntimeMetrics.Counter.CopyCalls);
                metrics.Add(RuntimeMetrics.Counter.CopyBytes, data.Length * 4L);
                if (metricMain)
                {
                    slot.metricReadSession = metrics.Id;
                    slot.metricReadFrame = Time.frameCount;
                    metrics.Add(RuntimeMetrics.Counter.CompletionSourceAgeFrames, slot.metricReadFrame - slot.frame);
                    metrics.Add(RuntimeMetrics.Counter.CompletionAgeSamples);
                }
                else
                {
                    metrics.Add(RuntimeMetrics.Counter.CompletionAgeUnknown);
                }
            }
            slot.ready = true;
        }
        catch (Exception ex)
        {
            _seams.Fail(ex);
        }
        finally
        {
            slot.busy = false;
            double callbackMs = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            _seams.CallbackTimed(callbackMs);
            metrics?.Duration(RuntimeMetrics.Counter.CallbackMs, callbackMs);
            metrics?.Add(RuntimeMetrics.Counter.CallbackCalls);
        }
    }

    #endregion
}
