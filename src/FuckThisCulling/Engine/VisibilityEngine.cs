using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine : IDisposable
{
    private sealed partial class Slot
    {
        internal ComputeBuffer buffer;
        internal uint[] data;
        internal Action<AsyncGPUReadbackRequest> callback;
        internal bool busy;
        internal bool ready;
        internal int frame;
        internal int token;
        internal int generation;
        internal Vector3 position;
        internal Quaternion rotation;
        internal Matrix4x4 projection;
        internal Matrix4x4 queryProjection;
        internal bool flipY;
        internal IntPtr packet;
        internal int[] entryVersions;
        internal readonly HashSet<int> invalidatedEntries = new HashSet<int>();
        internal bool coverageRecorded;
        internal bool versionSnapshotValid;
        internal int diagnosticWidth;
        internal int diagnosticHeight;
        internal int diagnosticMask;
    }
    private readonly IEngineHost _host;
    private readonly PluginSettings _settings;
    private readonly Func<Shader> _resolveActorMaskShader;
    private Camera _camera;
    private readonly ComputeShader _shader;
    private readonly PcGeometryGate _pc;
    private readonly List<RenderTexture> _levels = new List<RenderTexture>();
    private readonly Slot[] _slots = new Slot[3];
    private readonly Stopwatch _watch = new Stopwatch();
    private readonly int[] _sourceSize = new int[2];
    private readonly int[] _destSize = new int[2];
    private readonly int[] _fullSize = new int[2];
    private static readonly int[] HizIds = Enumerable.Range(0, 13).Select(i => Shader.PropertyToID("H" + i)).ToArray();
    private static readonly int ReversedId = Shader.PropertyToID("Reversed");
    private static readonly int SourceTokenId = Shader.PropertyToID("SourceToken");
    private static readonly int SourceSizeId = Shader.PropertyToID("SourceSize");
    private static readonly int DestinationSizeId = Shader.PropertyToID("DestinationSize");
    private static readonly int RecordSourceId = Shader.PropertyToID("RecordSource");
    private static readonly int DepthInfoId = Shader.PropertyToID("DepthInfo");
    private static readonly int SourceId = Shader.PropertyToID("Source");
    private static readonly int DestinationId = Shader.PropertyToID("Destination");
    private static readonly int FullSizeId = Shader.PropertyToID("FullSize");
    private static readonly int BoxCountId = Shader.PropertyToID("BoxCount");
    private static readonly int LevelCountId = Shader.PropertyToID("LevelCount");
    private static readonly int TopOriginId = Shader.PropertyToID("TopOrigin");
    private static readonly int VpId = Shader.PropertyToID("VP");
    private static readonly int CameraPositionId = Shader.PropertyToID("CameraPosition");
    private static readonly int NearPlaneId = Shader.PropertyToID("NearPlane");
    private static readonly int DepthBiasId = Shader.PropertyToID("DepthBias");
    private static readonly int RasterVpId = Shader.PropertyToID("RasterVP");
    private static readonly int DepthBiasMaxMetresId = Shader.PropertyToID("DepthBiasMaxMetres");
    private static readonly int DepthProjectionId = Shader.PropertyToID("DepthProjection");
    private static readonly int DetailModeId = Shader.PropertyToID("DetailMode");
    private static readonly int DetailOutputSizeId = Shader.PropertyToID("DetailOutputSize");
    private static readonly int DetailMinDistanceId = Shader.PropertyToID("DetailMinDistance");
    private static readonly int DetailMaxDiameterId = Shader.PropertyToID("DetailMaxDiameter");
    private static readonly int DetailMaxVisibleAreaId = Shader.PropertyToID("DetailMaxVisibleArea");
    private static readonly int DetailBoundsScaleId = Shader.PropertyToID("DetailBoundsScale");
    private static readonly int DetailBoundsPaddingId = Shader.PropertyToID("DetailBoundsPadding");
    private static readonly int FullDepthId = Shader.PropertyToID("FullDepth");
    private static readonly int SmallCullDistanceId = Shader.PropertyToID("SmallCullDistance");
    private static readonly int BoxesId = Shader.PropertyToID("Boxes");
    private static readonly int CompactId = Shader.PropertyToID("Compact");
    private static readonly int PackedWordCountId = Shader.PropertyToID("PackedWordCount");
    private static readonly int DirtyMaskOffsetId = Shader.PropertyToID("DirtyMaskOffset");
    private static readonly int PreviousVisibilityId = Shader.PropertyToID("PreviousVisibility");
    private ComputeBuffer _bounds;
    private ComputeBuffer _info;
    private GpuTiming _timing;
    private CommandBuffer _renderCommands;
    private VisibilityDeltaCache _deltaCache;
    // Cached method group for EngineCore.FinishRestoreAll's hand-back callback; RestoreAll can run every frame under debug-visible, so it is created once.
    private Action<int> _behindHandBack;
    private int _width, _height, _words, _mask, _generation = 1, _serial, _lastQuery = -1;
    private int _copyKernel, _reduceKernel, _queryKernel;
    private bool _disposed, _invalid;
    /// <summary>The number of slots the engine owns the hide of, per renderer kind (mesh, tree, pane).</summary>
    internal int SuppressedCount(int kind) => Ledger.SuppressedCount(kind);
    // Get-only views of the audit's lane and cold-recovery state for RuntimeMetrics, Benchmark and the overlay.
    internal int FastAuditCount => AuditLanes.FastCount;
    internal int ColdRecoveryCount => AuditLanes.ColdCount;
    internal bool ColdRecoveryEnabled => AuditLanes.ColdRecoveryEnabled;
    internal bool ColdRecoveryPolicyInitialized => AuditLanes.PolicyCaptured;
    internal double DynamicAuditBudgetMilliseconds => _settings.MaxDynamicAuditMilliseconds.Value;
    internal double ColdRecoverySweepSeconds => AuditLanes.SweepSeconds;
    internal double ColdRecoveryPauseSeconds => AuditLanes.PauseSeconds;
    internal ColdRecoveryPhase ColdRecoveryPhase => AuditLanes.Phase;
    internal int CoverageAuditChecks => Audit.CoverageAuditChecks;
    internal int CoverageAuditCheapChecks => Audit.CoverageAuditCheapChecks;
    internal int CoverageAuditBoundsReads => Audit.CoverageAuditBoundsReads;
    internal long Submitted, BusyDrops, ReadbackErrors;
    // Native writes of the engine's own hides, restores and startup claims (counted by RendererSuppression) plus the shadow policy's own.
    internal long StateWrites => Suppression.StateWrites + Shadows.ShadowLodWrites;
    internal long HideTransitions => Suppression.HideTransitions;
    internal long RestoreTransitions => Suppression.RestoreTransitions;
    internal int PendingAdmissions => Candidates.WaitingCount;
    internal int TinyHoleHeldVisible => _deltaCache?.tinyHeld ?? 0;
    internal long TinyHoleViewResets => TinyHoleStability.ViewResets;
    internal int PendingHides => HideQueue.PendingCount;
    internal int ExternalDisabledChecks => Scheduler.ExternalDisabledChecks;
    internal int EffectiveConfirmationQueries => Confirmation.EffectiveConfirmationQueries;
    internal int NativeJitterCycleFrames => Confirmation.NativeJitterCycleFrames;
    internal int ConfirmationVisits => Confirmation.ConfirmationVisits;
    // The consume timings and counters belong to the ResultConsumer; the benchmark, the overlay and the metrics read them under their old names.
    internal long Accepted => Consumer.Accepted;
    internal long Rejected => Consumer.Rejected;
    internal long IncrementalPoseResults => Consumer.IncrementalPoseResults;
    internal int LastNewHides => Consumer.LastNewHides;
    internal int LastNewRestores => Consumer.LastNewRestores;
    internal long GameplayCallbacks => Consumer.GameplayCallbacks;
    internal long OtherCallbacks => Consumer.OtherCallbacks;
    internal long OtherRestorations => Consumer.OtherRestorations;
    internal long OtherRestoredRenderers => Consumer.OtherRestoredRenderers;
    internal int ApplyOperations => Consumer.ApplyOperations;
    internal int ChangedRenderers => Consumer.ChangedRenderers;
    internal int DecodedWords => Consumer.DecodedWords;
    internal int ExternalRetries => Consumer.ExternalRetries;
    internal double DecodeMs => Consumer.DecodeMs;
    internal double ApplyMs => Consumer.ApplyMs;
    internal double OtherRestoreMs => Consumer.OtherRestoreMs;
    internal string OtherCameraName => Consumer.OtherCameraName;
    internal float SourceTranslation => Consumer.SourceTranslation;
    internal float SourceRotation => Consumer.SourceRotation;
    internal float SourceProjectionDelta => Consumer.SourceProjectionDelta;
    internal long StaleExpiryRestores => Consumer.StaleExpiryRestores;
    internal long OpticHoldConsumes => Consumer.OpticHoldConsumes;
    internal long GpuMaskQueries => Consumer.GpuMaskQueries;
    internal int ScanPath => Consumer.ScanPath;
    internal int ScanForcedWords => Consumer.ScanForcedWords;
    internal int ScanRepairWords => Consumer.ScanRepairWords;
    internal int ActionableRenderers => Consumer.ActionableRenderers;
    internal int ScannedWords => Consumer.ScannedWords;
    internal double DecodeSetupMs => Consumer.DecodeSetupMs;
    internal double PackedScanMs => Consumer.PackedScanMs;
    internal double ClassificationMs => Consumer.ClassificationMs;
    internal double ConfirmationMs => Consumer.ConfirmationMs;
    internal double DiagnosticDecodeMs => Consumer.DiagnosticDecodeMs;
    internal double RestoreMs => Consumer.RestoreMs;
    internal double HideApplyMs => Consumer.HideApplyMs;
    private bool _depthMapping;
    private Camera _diagnosticRestoringCamera;
    private int _diagnosticLines;
    private bool _diagnosticInactive;
    private string _diagnosticStaleReason;
    private bool DiagnosticAvailable => _diagnosticLines < 64;
    private void ReportDiagnostic(string message)
    {
        if (!DiagnosticAvailable)
            return;
        _diagnosticLines++;
        // Diagnostics bypass the overlay notice and must never break a restore path. EFT disables
        // UnityEngine.Debug logging, so write through the plugin's BepInEx log source.
        try
        {
            _host.Diagnostic("Hi-Z diag: " + message + " opticLive=" + _opticLive + " frame=" + Time.frameCount + DisabledLodStatus);
        }
        catch
        {
        }
    }
    internal int ResultAge;
    internal int PayloadBytes;
    internal string Rejection = "none";
    internal long ClassificationResets => Confirmation.ClassificationResets;
    internal double PrepareMs, ConsumeMs, CallbackMs;
    private bool _preparing, _committed;
    internal double HiZMs => Frozen ? 0 : _timing == null ? double.NaN : _timing.HiZ;
    internal double QueryMs => Frozen ? 0 : _timing == null ? double.NaN : _timing.Query;
    internal int TimingDrops => _timing == null ? 0 : _timing.Drops;
    internal int TimingInvalid => _timing == null ? 0 : _timing.Invalid;
    internal bool Invalid => _invalid;
    internal bool CameraLayoutInvalid => _invalid && Rejection == "camera layout";
    internal bool Frozen { get; private set; }
    internal int FrozenFrame { get; private set; }
    internal int FrozenToken { get; private set; }
    internal int Count => Registry.Count;
    private bool EffectiveDebugVisible => _host.DebugVisible;
    internal bool PreparedCameraMatches(Camera gameplay) => gameplay != null && gameplay == _camera &&
        gameplay.pixelWidth == _width && gameplay.pixelHeight == _height && gameplay.cullingMask == _mask;
    internal bool PreparedCameraObjectMatches(Camera gameplay) => gameplay != null && gameplay == _camera;
    internal bool PreparationCameraAvailable => _camera != null;
    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    /// <summary>
    /// Creates the staged engine: validates the camera and the D3D11 capability, then binds the gate's hold observer. Registration and the GPU build run in
    /// <see cref="PrepareRuntime"/>, the publication in <see cref="CommitHandoff"/>; <see cref="StartupPreparation"/> drives both.
    /// </summary>
    /// <param name="resolveActorMaskShader">Resolves the actor-mask shader lazily, so the engine never holds a bundle reference.</param>
    internal VisibilityEngine(IEngineHost host, PluginSettings settings, Func<Shader> resolveActorMaskShader, Camera gameplay, ComputeShader compute, PcGeometryGate gate)
    {
        _host = host;
        _settings = settings;
        // The captured DisableHiddenLodGroups value is a constructor argument of the disabled-LOD controller, which EngineCore builds.
        _core = new EngineCore(settings, gate, settings.DisableHiddenLodGroups.Value, RestoreAll,
            new SlotLifecycle.EngineSeams(() => _preparing, () => _preparing || _host.Mode == TestMode.D, () => _mask, root => Walk(root, false), InvalidateCoveragePackets));
        _resolveActorMaskShader = resolveActorMaskShader;
        _camera = gameplay;
        _shader = compute;
        _pc = gate;
        _depthMapping = _settings.FlipDepthY.Value;
        _preparing = true;
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || !SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            throw new InvalidOperationException("D3D11 compute and async GPU readback required");
        if (_camera == null || _camera.orthographic || _camera.actualRenderingPath != RenderingPath.DeferredShading)
            throw new InvalidOperationException("Perspective deferred FPS camera required");
        // Bind only after validation: a throwing constructor leaves no instance to Dispose, so hooks bound earlier would dangle.
        _pc.BindHoldObserver(GateHoldTracker, _host.Report);
        _width = _camera.pixelWidth;
        _height = _camera.pixelHeight;
        _mask = _camera.cullingMask;
    }
    internal System.Collections.IEnumerator PrepareRuntime(StartupPreparation preparation)
    {
        preparation.SetPhase("Ambient");
        var ambients = Resources.FindObjectsOfTypeAll<AmbientLight>();
        yield return null;
        foreach (var ambient in ambients)
        {
            if (PcGeometryGate.SceneObject(ambient))
                Registry.ReserveLayers(ambient.CullingMask);
            yield return null;
        }
        preparation.SetPhase("Candidates");
        var consume = preparation.ConsumeSteps(this);
        while (consume.MoveNext())
            yield return null;
        preparation.SetPhase("Coverage");
        var coverage = InitializeCoverageSteps(true);
        while (coverage.MoveNext())
            yield return null;
        Shadows.CaptureShadowPolicy(_host.Mode, _preparing);
        if (Registry.Count == 0)
            throw new InvalidOperationException("No loaded map renderer registry; wait for raid start");
        preparation.SetPhase("Storage");
        int capacity = Registry.Count + _settings.DynamicReserve.Value;
        Registry.Seal(capacity);
        Boxes.AllocateBoxes(capacity);
        yield return null;
        Boxes.AllocateAxes(capacity);
        yield return null;
        Consumer.Allocate(capacity);
        yield return null;
        _deltaCache = new VisibilityDeltaCache(capacity);
        Suppression.AttachDeltaCache(_deltaCache);
        Scheduler.AttachDeltaCache(_deltaCache);
        Confirmation.AttachDeltaCache(_deltaCache);
        Consumer.AttachDeltaCache(_deltaCache);
        Lifecycle.AttachDeltaCache(_deltaCache);
        PcFollow.Allocate(capacity);
        Behind.Allocate(capacity);
        yield return null;
        Ledger.Allocate(capacity);
        GateHolds.Allocate(capacity);
        DisabledLods.Allocate(capacity);
        Shadows.Allocate(capacity);
        HideQueue.Allocate(capacity);
        Candidates.Allocate(capacity);
        AuditLanes.Allocate(capacity);
        Lifecycle.Allocate(capacity);
        _pc.ReserveHandoffRenderers(Registry.Count, Shadows.SiblingProxyCount);
        yield return null;
        preparation.SetPhase("ShadowTopology");
        yield return null; // Publish even an empty shadow topology as a cancellable phase.
        var shadows = PrepareShadowLods();
        while (shadows.MoveNext())
            yield return null;
        preparation.SetPhase("Audit");
        Audit.InitializeLanes();
        yield return null;
        preparation.SetPhase("GPU");
        _bounds = new ComputeBuffer(capacity, 32);
        yield return null;
        _axesBounds = new ComputeBuffer(capacity, 48);
        yield return null;
        HeldMask.Ensure(Registry.Capacity, Registry.Count);
        yield return null;
        _info = new ComputeBuffer(4, 4);
        yield return null;
        _compactWords = 4 + (capacity + 3) / 4;
        _dirtyMaskWords = ((_compactWords - 4) + 31) / 32;
        _words = _compactWords + 1 + _dirtyMaskWords;
        PayloadBytes = _words * 4;
        _changeKernel = _shader.FindKernel("MarkChangedWords");
        _previousVisibility = new ComputeBuffer(_compactWords - 3, 4);
        _previousVisibility.SetData(new uint[_compactWords - 3]);
        yield return null;
        for (int i = 0; i < _slots.Length; i++)
        {
            var slot = new Slot();
            _slots[i] = slot;
            slot.buffer = new ComputeBuffer(_words, 4);
            slot.data = new uint[_words];
            slot.buffer.SetData(slot.data);
            slot.packet = Marshal.AllocHGlobal(8);
            slot.callback = r => Read(slot, r);
            yield return null;
        }
        var hierarchy = PrepareCameraHierarchySteps();
        while (hierarchy.MoveNext())
            yield return null;
        if (_levels.Count > 13)
            throw new InvalidOperationException("Viewport exceeds hierarchy capacity");
        _copyKernel = _shader.FindKernel("CopyDepth");
        _reduceKernel = _shader.FindKernel("ReduceDepth");
        _queryKernel = _shader.FindKernel("TestCompact");
        yield return null;
        if (_settings.GpuTimers.Value)
            try
            {
                _timing = new GpuTiming(ModPaths.PluginDir, _levels[0]);
            }
            catch (Exception ex)
            {
                Log.WarningOnce("GpuTiming", "GPU timing unavailable: " + ex.Message);
            }
        _renderCommands = new CommandBuffer { name = "Tarkov HiZ compact" };
    }
    private System.Collections.IEnumerator PrepareCameraHierarchySteps()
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
            _levels.Add(rt);
            if (!rt.Create())
                throw new InvalidOperationException("HiZ allocation failed");
            yield return null;
        } while (w > 1 || h > 1);
    }
    internal System.Collections.IEnumerator RefreshPreparedCameraSteps(Camera gameplay)
    {
        if (gameplay == null || gameplay.orthographic || gameplay.actualRenderingPath != RenderingPath.DeferredShading)
            throw new InvalidOperationException("Perspective deferred FPS camera required");
        // Registry, bounds buffers and ownership survive a camera replacement.
        bool active = !_preparing;
        if (active)
        {
            RestoreAll();
            DiscardPendingResults();
            if (_slots.Any(slot => slot != null && slot.busy))
                AsyncGPUReadback.WaitAllRequests();
            if (_camera != null && _renderCommands != null)
                _camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, _renderCommands);
        }
        // Loading/handoff has never dispatched queries or attached camera commands.
        _camera = gameplay;
        _width = gameplay.pixelWidth;
        _height = gameplay.pixelHeight;
        _mask = gameplay.cullingMask;
        ResetActorMaskForCamera();
        Boxes.RefreshDetailOutputSize(DetailDisplaySize());
        foreach (var rt in _levels)
        {
            rt.Release();
            UnityEngine.Object.Destroy(rt);
        }
        _levels.Clear();
        _timing?.Dispose();
        _timing = null;
        _renderCommands?.Clear();
        var work = PrepareCameraHierarchySteps();
        while (work.MoveNext())
            yield return null;
        if (_levels.Count > 13)
            throw new InvalidOperationException("Viewport exceeds hierarchy capacity");
        if (_settings.GpuTimers.Value)
            try
            {
                _timing = new GpuTiming(ModPaths.PluginDir, _levels[0]);
            }
            catch (Exception ex)
            {
                Log.WarningOnce("GpuTiming", "GPU timing unavailable: " + ex.Message);
            }
        if (active)
        {
            _invalid = false;
            Confirmation.ResetClassification();
            for (int i = 0; i < Registry.Count; i++)
            {
                if (Registry.IsRetired(i))
                    continue;
                if (Boxes.Valid(i) == 1)
                    Registry.RemoveEligible(Registry.Kind(i));
                Boxes.Set(i, Lifecycle.MakeBox(i, Registry.RawBounds(i)));
                if (Boxes.Valid(i) == 1)
                    Registry.AddEligible(Registry.Kind(i));
                Lifecycle.MarkBoundsDirty(i);
                yield return null;
            }
            AttachCameraCommands();
        }
    }
    internal System.Collections.IEnumerator AbsorbPreparedMutationsSteps(CoverageLifecycle hooks)
    {
        var owners = new List<Component>(hooks.ChangedOwners);
        var renderers = new List<MeshRenderer>(hooks.ChangedRenderers);
        hooks.ChangedOwners.Clear();
        hooks.ChangedRenderers.Clear();
        foreach (var renderer in renderers)
        {
            if (!ReferenceEquals(renderer, null) && Registry.TryGetSlot(renderer, out int index))
            {
                Lifecycle.MarkHandoffDirty(index);
                hooks.RevalidatedEntries++;
            }
            yield return null;
        }
        foreach (var owner in owners)
        {
            if (owner == null)
            {
                yield return null;
                continue;
            }
            if (hooks.Retiring(owner))
            {
                BeforeOwnerMutation(owner, true);
                yield return null;
                continue;
            }
            // Keep a resumable local walk: newly spawned loot need not have existed
            // in the original map/loot snapshot. Never traverse player equipment.
            if (PcGeometryGate.SceneObject(owner) && owner.GetComponentInParent<EFT.Player>(true) == null)
            {
                var additions = new StartupPreparation();
                try
                {
                    additions.AddRoot(owner.transform, false);
                    while (!additions.Complete)
                    {
                        additions.Advance(0);
                        yield return null;
                    }
                    var consume = additions.ConsumeSteps(this);
                    while (consume.MoveNext())
                        yield return null;
                }
                finally
                {
                    additions.Cancel();
                }
            }
            // Mutations arriving after this finite snapshot are serviced by the
            // existing active owner queue, not a startup quiescence requirement.
            AfterOwnerMutation(owner, true);
            yield return null;
        }
    }
    internal System.Collections.IEnumerator RefreshPcMembershipSteps()
    {
        DisabledLods.BeginShadowTopology();
        if (_committed)
            RestoreAll();
        Shadows.ResetTopology();
        foreach (int clearSlot in Registry.Slots())
        {
            Shadows.ClearSlot(clearSlot);
            yield return null;
        }
        foreach (var renderer in _pc.Owned)
        {
            if (renderer is MeshRenderer mesh && mesh != null && !Registry.IsScanned(mesh) && mesh.GetComponentInParent<EFT.Player>(true) == null)
            {
                var filter = mesh.GetComponent<MeshFilter>();
                var materials = mesh.sharedMaterials;
                if (filter != null && filter.sharedMesh != null && PreparationWalker.ValidMaterials(materials) && mesh.shadowCastingMode != ShadowCastingMode.ShadowsOnly)
                    AddCandidate(mesh, filter, materials);
            }
            yield return null;
        }
        for (int i = 0; i < Registry.Count; i++)
        {
            var entryRenderer = Registry.Renderer(i);
            bool ownedNow = _pc.Owned.Contains(entryRenderer);
            bool proxyNow = _pc.Proxies.Contains(entryRenderer);
            if (Registry.IsPc(i) != ownedNow || Registry.IsProxy(i) != proxyNow)
            {
                Registry.SetPcMembership(i, ownedNow, proxyNow);
                Lifecycle.MarkHandoffDirty(i);
                if (_committed)
                {
                    Lifecycle.Invalidate(i);
                    if (Boxes.Valid(i) == 1)
                        Registry.RemoveEligible(Registry.Kind(i));
                    Boxes.Set(i, Lifecycle.MakeBox(i, Registry.RawBounds(i)));
                    if (Boxes.Valid(i) == 1)
                        Registry.AddEligible(Registry.Kind(i));
                    Lifecycle.MarkBoundsDirty(i);
                }
            }
            yield return null;
        }
        var work = PrepareShadowLods();
        while (work.MoveNext())
            yield return null;
    }
    internal void BeginPreparedHandoff(CoverageLifecycle hooks)
    {
        _committed = true; // Partial seeding owns flags and must be synchronously disposable.
        if (hooks != null)
        {
            _coverageLifecycle = hooks;
            hooks.AttachHandoff(BeforeHandoffMutation, AfterHandoffMutation, Fail);
        }
    }
    private void BeforeHandoffMutation(Component owner, bool retire)
    {
        if (_disposed)
            return;
        Lifecycle.BeforeHandoffMutation(owner, retire);
    }
    private void AfterHandoffMutation(Component owner, bool initialized)
    {
        if (_disposed)
            return;
        Lifecycle.AfterHandoffMutation(owner, initialized);
    }
    internal System.Collections.IEnumerator SnapshotRendererSteps()
    {
        for (int i = 0; i < Registry.Count; i++)
        {
            _pc.CaptureRendererBaseline(Registry.Renderer(i));
            yield return null;
        }
        var baselines = Shadows.CaptureHandoffBaselines();
        while (baselines.MoveNext())
            yield return null;
    }
    internal System.Collections.IEnumerator ReconcileSeedSteps(bool dirtyOnly)
    {
        DisabledLods.BeginShadowTopology();
        Lifecycle.CaptureNativeGlass();
        Shadows.CaptureShadowPolicy(_host.Mode, _preparing);
        if (dirtyOnly)
        {
            int remaining = Lifecycle.HandoffDirtyCount;
            while (remaining-- > 0)
            {
                Lifecycle.ReconcileNextDirty();
                yield return null;
            }
        }
        else
            for (int i = 0; i < Registry.Count; i++)
            {
                Lifecycle.ReconcileSeedEntry(i);
                yield return null;
            }
    }
    private void ShadowFinalize()
    {
        var work = Shadows.FinalizeSteps();
        while (work.MoveNext())
        { }
    }
    internal System.Collections.IEnumerator ShadowFinalizeSteps() => Shadows.FinalizeSteps();
    internal void CommitHandoff(CoverageLifecycle hooks, double registrationMs)
    {
        if (!PreparedCameraMatches(_camera) || _camera.orthographic || _camera.actualRenderingPath != RenderingPath.DeferredShading)
            throw new InvalidOperationException("Prepared gameplay camera layout changed");
        DiscardPendingResults(); // Fresh query/camera generation; loading depth has never been attached.
        Commit(hooks);
        _host.Report($"Registered {Registry.Count} candidates; eligible mesh/tree/pane={Registry.EligibleCount(0)}/{Registry.EligibleCount(1)}/{Registry.EligibleCount(2)}; prepared registration {registrationMs:F1} ms, payload {PayloadBytes} B");
    }
    private void Commit(CoverageLifecycle hooks)
    {
        _depthMapping = _settings.FlipDepthY.Value;
        _deltaCache.EnableActionFiltering();
        Consumer.MarkClassificationReady();
        _deltaCache.PrimeOutside();
        Boxes.UploadAll(_bounds, _axesBounds);
        if (hooks != null)
        {
            _coverageLifecycle = hooks;
            hooks.Attach(BeforeOwnerMutation, AfterOwnerMutation, Fail);
        }
        else if (_coverageLifecycle == null)
            _coverageLifecycle = new CoverageLifecycle(BeforeOwnerMutation, AfterOwnerMutation, Fail);
        AttachCameraCommands();
        Camera.onPreCull += PreCull;
        Camera.onPreRender += PreRender;
        Camera.onPostRender += PostRender;
        _preparing = false;
        AttachAuditPopulation(Metrics);
        Scheduler.StartWarmup(Time.realtimeSinceStartupAsDouble);
    }
    private void AttachCameraCommands()
    {
        var original = _camera.GetCommandBuffers(CameraEvent.BeforeReflections);
        bool attached = false;
        try
        {
            foreach (var cb in original)
                _camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, cb);
            _camera.AddCommandBuffer(CameraEvent.BeforeReflections, _renderCommands);
            foreach (var cb in original)
                _camera.AddCommandBuffer(CameraEvent.BeforeReflections, cb);
            attached = true;
        }
        finally
        {
            if (!attached && _camera != null)
            {
                _camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, _renderCommands);
                foreach (var cb in original)
                    _camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, cb);
                foreach (var cb in original)
                    _camera.AddCommandBuffer(CameraEvent.BeforeReflections, cb);
            }
        }
    }
    private void Walk(Transform t, bool blocked)
    {
        var preparation = new StartupPreparation();
        preparation.AddRoot(t, blocked);
        while (!preparation.Complete)
            preparation.Advance(double.MaxValue);
        ConsumePrepared(preparation);
    }
    private void ConsumePrepared(StartupPreparation preparation) => preparation.Consume(this);
    private void DiscardPendingResults()
    {
        DiscardPacketGeneration(true);
    }
    private void DiscardPacketGeneration(bool resetClassification)
    {
        Consumer.ResetPacketState();
        _generation++;
        Scheduler.SetGeneration(_generation);
        if (resetClassification)
            Confirmation.InvalidateClassification();
        foreach (var slot in _slots)
            if (slot != null)
                slot.ready = false;
        _retained = null;
        _renderCommands?.Clear();
    }
    internal string ToggleFreeze()
    {
        if (Frozen)
        {
            Frozen = false;
            DiscardPacketGeneration(false);
            Scheduler.ClearPending();
            Confirmation.RequestReapply();
            Rejection = "awaiting fresh result";
            return "Hi-Z resumed; holding visibility while waiting for a fresh result";
        }
        if (_disposed || _invalid || !Consumer.Applied || _retained == null)
            return "Freeze needs an applied Hi-Z result; enable Hi-Z culling and let it run at a stable view first";
        // Hold actual current flags, not a future in-flight GPU result. Packets
        // and buffers remain alive until their existing readbacks retire.
        FrozenFrame = _retained.frame;
        FrozenToken = _retained.token;
        Frozen = true;
        DiscardPacketGeneration(false);
        Scheduler.ClearPending();
        PrepareMs = ConsumeMs = CallbackMs = 0;
        Consumer.ResetForFreeze();
        Rejection = "frozen snapshot";
        return $"Hi-Z FROZEN at query {FrozenToken}, frame {FrozenFrame}; move freely to inspect. Use the Controls freeze button to resume, or turn off Enable HiZ culling to restore vanilla";
    }
    internal void RestoreAll()
    {
        _core.BeginRestoreAll();
        if (Frozen)
        {
            Frozen = false;
            DiscardPendingResults();
        }
        Consumer.ClearApplied();
        _behindHandBack ??= BehindHandBack;
        _core.FinishRestoreAll(_deltaCache, _generation, _behindHandBack);
    }
    private string Stale(Slot slot, Camera current)
    {
        var sample = SampleOf(slot);
        return Consumer.Stale(in sample, current, _generation, _width, _height, _mask);
    }
    private Slot _retained;
    // The packet slot is engine-owned until the query pipeline is extracted: the consumer gets a copy of the values it reads.
    private RetainedSample SampleOf(Slot slot) =>
        new RetainedSample(slot.token, slot.frame, slot.generation, slot.position, slot.rotation, slot.projection, slot.queryProjection, slot.invalidatedEntries, _words, _compactWords);
    private ConsumeContext Context() => new ConsumeContext(EffectiveDebugVisible, _opticLive, Frozen, _disposed, _invalid, _host.Mode, _generation);
    private Action<int> _traceLane;
    private void TraceRetainedLane(int index)
    {
        if (TryPacketRaw(_retained, index, out int raw))
            TraceClassification(index, (byte)raw);
    }
    private static double MillisecondsSince(long start) => (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
    private bool RefreshConfirmationPolicy(int phases, int cycle, int required)
    {
        // Only a different set of native jitter positions invalidates proof. EFT doubles the
        // per-position repeat count while an optic is live: same positions, longer cycle, so the
        // stricter requirement applies to new admissions without restoring existing ownership.
        bool changed = Confirmation.PolicyChanged(phases, cycle, required, out bool positions);
        if (changed && _host.EngineLive && DiagnosticAvailable)
            ReportDiagnostic("RefreshConfirmationPolicy " + (positions ? "restore" : "retain") + ": phases=" + Confirmation.NativeJitterPhases + "->" + phases +
                " cycle=" + Confirmation.NativeJitterCycleFrames + "->" + cycle + " required=" + Confirmation.EffectiveConfirmationQueries + "->" + required + " owned=" + Ledger.OwnedCount);
        Confirmation.AcceptPolicy(phases, cycle, required);
        if (!positions)
            return true;
        Consumer.RestoreAllApplied();
        DiscardPendingResults();
        Rejection = "jitter confirmation changed";
        return false;
    }
    internal void SyncDepthMapping()
    {
        if (!_disposed)
        {
            double now = Time.realtimeSinceStartupAsDouble;
            _pc.Retained.CheckRetainedCamera(_camera);
            _pc.Retained.UpdateRetainedDetails(now);
            _pc.Lights.CheckLightCamera(_camera);
            _pc.Lights.UpdateLightEligibility(now);
        }
        if (_disposed || _settings.FlipDepthY.Value == _depthMapping)
            return;
        if (_host.EngineLive && DiagnosticAvailable)
            ReportDiagnostic("SyncDepthMapping restore: flipY=" + _depthMapping + "->" + _settings.FlipDepthY.Value + " owned=" + Ledger.OwnedCount);
        _depthMapping = _settings.FlipDepthY.Value;
        RestoreAll();
        DiscardPendingResults();
        Rejection = "depth Y mapping changed; awaiting fresh result";
    }
    private void OtherCamera(Camera c)
    {
        if (PrepareOpticCamera(c))
            return;
        var metrics = Metrics;
        long inclusiveStart = metrics?.Begin() ?? 0;
        metrics?.Add(RuntimeMetrics.Counter.OtherCameraCalls);
        int count = Consumer.BeginOtherCamera(c, inclusiveStart);
        if (count < 0)
            return;
        long start = Stopwatch.GetTimestamp();
        if (!ReferenceEquals(_diagnosticRestoringCamera, c) && DiagnosticAvailable)
        {
            _diagnosticRestoringCamera = c;
            ReportOtherCameraRestore(c, count);
        }
        try
        {
            RestoreAll();
            Consumer.RecordOtherRestoration(count);
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally
        {
            OverlayOtherMs += Consumer.EndOtherCamera(start, inclusiveStart);
        }
    }
    // The slot-specific half of a retained-result consume: the stale diagnostic, the packet validation and the trace begin sit between the consumer's two steps.
    private void ConsumeRetained(string reason)
    {
        if (_diagnosticStaleReason != reason)
        {
            _diagnosticStaleReason = reason;
            if (reason != "" && !ResultConsumer.IncrementalPoseReason(reason) && _host.EngineLive && DiagnosticAvailable)
                ReportDiagnostic("Stale restore: reason=" + reason + " SourceTranslation=" + SourceTranslation + " SourceRotation=" + SourceRotation + " SourceProjectionDelta=" + SourceProjectionDelta +
                    " pixels current=" + _camera.pixelWidth + "x" + _camera.pixelHeight + " slot=" + _retained.diagnosticWidth + "x" + _retained.diagnosticHeight +
                    " mask current=0x" + _camera.cullingMask.ToString("X8") + " slot=0x" + _retained.diagnosticMask.ToString("X8") +
                    " generation=" + _generation + "/" + _retained.generation + " owned=" + Ledger.OwnedCount);
        }
        var consumer = Consumer;
        var ctx = Context();
        bool opticHold = OpticHoldActive && !_retained.opticMerged;
        if (consumer.BeginRetained(reason, _retained.token, opticHold, in ctx, ref Rejection) != ResultConsumer.Outcome.Decode)
            return;
        ValidateCoverageResult(_retained);
        TraceFrameBegin(_retained);
        var sample = SampleOf(_retained);
        consumer.DecodeRetained(_retained.data, in sample, in ctx, _trace == null ? null : _traceLane ??= TraceRetainedLane);
    }
    private void PreCull(Camera c)
    {
        if (_disposed || _invalid)
            return;
        long start = Stopwatch.GetTimestamp();
        var metrics = Metrics;
        metrics?.CameraVisit(c, c == _camera ? 0 : 1, Ledger.OwnedCount);
        long beforeHides = HideTransitions;
        long beforeRestores = RestoreTransitions;
        if (c == _camera)
            RefreshCoverage();
        if (_invalid)
        {
            if (c == _camera && metrics != null)
            {
                metrics.Add(RuntimeMetrics.Counter.ConsumeCoverageInvalid);
                metrics.Elapsed(RuntimeMetrics.Counter.ConsumeMs, start);
                metrics.Add(RuntimeMetrics.Counter.ConsumeCalls);
            }
            return;
        }
        if (Frozen)
        {
            if (c == _camera)
                metrics?.Add(RuntimeMetrics.Counter.ConsumeFrozen);
            if (c == _camera)
                Consumer.ClearPhases();
            if (c == _camera)
            {
                Consumer.RecordTransitions(beforeHides, beforeRestores);
                ConsumeMs = Registry.DynamicCount > 0 ? MillisecondsSince(start) : 0;
                OverlayConsumeMs += ConsumeMs;
                if (metrics != null)
                {
                    metrics.Elapsed(RuntimeMetrics.Counter.ConsumeMs, start);
                    metrics.Add(RuntimeMetrics.Counter.ConsumeCalls);
                }
            }
            return;
        }
        // Early exit before starting the gameplay timer. The previous code
        // reached its finally block with a stale shared preparation stopwatch.
        if (c != _camera)
        {
            OtherCamera(c);
            return;
        }
        ObserveOpticLive();
        Consumer.BeginGameplayCallback();
        try
        {
            // Unrelated cameras see restored geometry; supported optics use
            // the merged query and never trigger this restore/reapply path.
            if (!_host.EngineLive || _host.Mode != TestMode.D)
            {
                if (!_diagnosticInactive && _host.EngineLive && DiagnosticAvailable)
                    ReportDiagnostic("ConsumeInactive restore: EngineLive=" + _host.EngineLive + " SuppressionMode=" + (_host.Mode == TestMode.D) + " owned=" + Ledger.OwnedCount);
                _diagnosticInactive = true;
                metrics?.Add(RuntimeMetrics.Counter.ConsumeInactive);
                Consumer.RestoreAllApplied();
                return;
            }
            _diagnosticInactive = false;
            SyncDecalPolicy();
            Consumer.SyncBehindSetting(EffectiveDebugVisible);
            // SSAA changes the shared native cycle for TAA/DLSS/FSR and render scale.
            // A new jitter position set restarts proof; a repeat-count change does not.
            // While the optic (own TAA, shared statics) is live the FPS policy is held.
            if (!_opticLive && !RefreshConfirmationPolicy(JitterConfirmation.NativePhases(), JitterConfirmation.NativeCycleFrames(), JitterConfirmation.RequiredFor(_settings)))
                return;
            Slot newest = null;
            int floor = Math.Max(Consumer.LastConsumedToken, _retained == null ? -1 : _retained.token);
            foreach (var s in _slots)
                if (s != _retained && s.ready)
                {
                    if (s.generation != _generation || s.token <= floor)
                    {
                        metrics?.Add(RuntimeMetrics.Counter.ReadyRejected);
                        s.ready = false;
                        continue;
                    }
                    if (newest == null || s.token > newest.token)
                        newest = s;
                }
            if (newest != null)
            {
                if (_retained != null)
                    _retained.ready = false;
                _retained = newest;
                foreach (var s in _slots)
                    if (s != _retained && s.ready)
                    {
                        metrics?.Add(RuntimeMetrics.Counter.ReadySuperseded);
                        s.ready = false;
                    }
            }
            if (_retained == null)
            {
                metrics?.Add(RuntimeMetrics.Counter.ConsumeAwaitingResult);
                Consumer.HoldUntilFreshResult();
                Rejection = "awaiting result; visibility retained";
                return;
            }
            ResultAge = Time.frameCount - _retained.frame;
            string reason = Stale(_retained, c);
            metrics?.Add(RuntimeMetrics.Counter.ConsumedSourceAgeFrames, ResultAge);
            metrics?.Add(RuntimeMetrics.Counter.ConsumedAgeSamples);
            if (metrics != null)
            {
                if (_retained.metricReadSession == metrics.Id)
                {
                    metrics.Add(RuntimeMetrics.Counter.ConsumedCompletionAgeFrames, Time.frameCount - _retained.metricReadFrame);
                    metrics.Add(RuntimeMetrics.Counter.ConsumedCompletionAgeSamples);
                }
                else
                    metrics.Add(RuntimeMetrics.Counter.ConsumedCompletionAgeUnknown);
            }
            ConsumeRetained(reason);
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally
        {
            ConsumeMs = MillisecondsSince(start);
            OverlayConsumeMs += ConsumeMs;
            metrics?.Duration(RuntimeMetrics.Counter.ConsumeMs, ConsumeMs);
            metrics?.Add(RuntimeMetrics.Counter.ConsumeCalls);
            Consumer.RecordTransitions(beforeHides, beforeRestores);
        }
    }
    private void Read(Slot slot, AsyncGPUReadbackRequest request)
    {
        var start = Stopwatch.GetTimestamp();
        var metrics = Metrics;
        bool metricMain = metrics?.CallbackThread() ?? false;
        metrics?.Add(RuntimeMetrics.Counter.Completions);
        try
        {
            if (_disposed || Frozen || slot.generation != _generation)
            {
                metrics?.Add(RuntimeMetrics.Counter.CompletionIgnored);
                return;
            }
            if (request.hasError)
            {
                metrics?.Add(RuntimeMetrics.Counter.CompletionErrors);
                ReadbackErrors++;
                Rejection = "GPU readback";
                _invalid = true;
                ReleaseOpticResources();
                RestoreAll();
                return;
            }
            var data = request.GetData<uint>();
            int count = _words;
            if (data.Length != count || data[0] != _width || data[1] != _height || data[2] != 0 || data[3] != slot.token)
            {
                metrics?.Add(RuntimeMetrics.Counter.CompletionErrors);
                ReadbackErrors++;
                Rejection = "GPU source metadata";
                _invalid = true;
                ReleaseOpticResources();
                RestoreAll();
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
                    metrics.Add(RuntimeMetrics.Counter.CompletionAgeUnknown);
            }
            slot.ready = true;
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally
        {
            slot.busy = false;
            CallbackMs = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            OverlayCallbackMs += CallbackMs;
            metrics?.Duration(RuntimeMetrics.Counter.CallbackMs, CallbackMs);
            metrics?.Add(RuntimeMetrics.Counter.CallbackCalls);
        }
    }
    private void PreRender(Camera c)
    {
        var metrics = Metrics;
        if (c != null && c == _opticCamera)
        {
            try
            {
                CaptureOpticView();
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
            return;
        }
        if (c != _camera)
        {
            metrics?.Add(RuntimeMetrics.Counter.PrepareWrongCamera);
            return;
        }
        if (_disposed)
        {
            metrics?.Add(RuntimeMetrics.Counter.PrepareDisposed);
            return;
        }
        if (_invalid)
        {
            metrics?.Add(RuntimeMetrics.Counter.PrepareInvalid);
            return;
        }
        if (Frozen)
        {
            metrics?.Add(RuntimeMetrics.Counter.PrepareFrozen);
            return;
        }
        if (!_host.EngineLive)
        {
            metrics?.Add(RuntimeMetrics.Counter.PrepareRaidInactive);
            return;
        }
        if (_host.Mode != TestMode.D)
        {
            metrics?.Add(RuntimeMetrics.Counter.PrepareModeInactive);
            return;
        }
        if (_lastQuery == Time.frameCount)
        {
            metrics?.Add(RuntimeMetrics.Counter.PrepareDuplicateFrame);
            return;
        }
        _watch.Restart();
        Slot slot = null;
        metrics?.CameraVisit(c, 2, Ledger.OwnedCount);
        try
        {
            var coverage = Boxes.Coverage;
            if (c.pixelWidth != _width || c.pixelHeight != _height || c.cullingMask != _mask || coverage.DetailMode > 0 && DetailDisplaySize() != coverage.DetailOutputSize)
            {
                if (DiagnosticAvailable)
                {
                    var display = coverage.DetailMode > 0 ? DetailDisplaySize() : coverage.DetailOutputSize;
                    ReportDiagnostic("PreRender camera layout restore:" +
                        (c.pixelWidth != _width ? " pixelWidth=" + _width + "->" + c.pixelWidth : "") +
                        (c.pixelHeight != _height ? " pixelHeight=" + _height + "->" + c.pixelHeight : "") +
                        (c.cullingMask != _mask ? " cullingMask=0x" + _mask.ToString("X8") + "->0x" + c.cullingMask.ToString("X8") : "") +
                        (coverage.DetailMode > 0 && display != coverage.DetailOutputSize ? " DetailDisplaySize=" + coverage.DetailOutputSize + "->" + display : "") + " owned=" + Ledger.OwnedCount);
                }
                _invalid = true;
                Rejection = "camera layout";
                ReleaseOpticResources();
                RestoreAll();
                return;
            }
            SyncDecalPolicy();
            _lastQuery = Time.frameCount;
            Audit.Audit();
            FlushBounds();
            _timing?.Drain();
            foreach (var s in _slots)
                if (!s.busy && !s.ready)
                {
                    slot = s;
                    break;
                }
            if (slot == null)
            {
                BusyDrops++;
                _renderCommands?.Clear();
                return;
            }
            PrepareQuerySlot(slot);
            slot.diagnosticWidth = _width;
            slot.diagnosticHeight = _height;
            slot.diagnosticMask = _mask;
            Record(slot);
            slot.busy = true;
            Submitted++;
            metrics?.Add(RuntimeMetrics.Counter.Submissions);
            _lastSubmissionFrame = Time.frameCount;
            Metrics?.Add(RuntimeMetrics.Counter.FullQuerySubmissions);
        }
        catch (Exception ex)
        {
            _renderCommands?.Clear();
            if (slot != null)
            {
                slot.busy = false;
                slot.ready = false;
            }
            Fail(ex);
        }
        finally
        {
            PrepareMs = _watch.Elapsed.TotalMilliseconds;
            OverlayPrepareMs += PrepareMs;
            metrics?.Duration(RuntimeMetrics.Counter.PrepareMs, PrepareMs);
            metrics?.Add(RuntimeMetrics.Counter.PrepareCalls);
        }
    }
    private void Record(Slot slot)
    {
        RecordQueryCommands(slot, new RenderTargetIdentifier(BuiltinRenderTextureType.ResolvedDepth));
    }
    private void RecordQueryCommands(Slot slot, RenderTargetIdentifier sourceDepth)
    {
        var cb = _renderCommands;
        cb.Clear();
        if (_timing != null)
        {
            Marshal.WriteInt32(slot.packet, slot.token);
            cb.IssuePluginEventAndData(_timing.Callback, 0, slot.packet);
        }
        cb.SetComputeIntParam(_shader, ReversedId, SystemInfo.usesReversedZBuffer ? 1 : 0);
        cb.SetComputeIntParam(_shader, SourceTokenId, slot.token);
        // One bind covers the level-0 copy and the query kernel's FullDepth reads.
        BindNearIgnore(cb, slot, false);
        int level0Kernel = _copyKernel;
        int kernel = _queryKernel;
        // The mask is drawn before the level-0 copy and read by it and by the query's full-depth refinements.
        BindActorMask(cb, level0Kernel, kernel);
        Metrics?.Add(RuntimeMetrics.Counter.SnapshotBuilds);
        cb.BeginSample("FuckThisCulling.HiZ");
        for (int i = 0; i < _levels.Count; i++)
        {
            int k = i == 0 ? level0Kernel : _reduceKernel;
            var dst = _levels[i];
            _sourceSize[0] = i == 0 ? _width : _levels[i - 1].width;
            _sourceSize[1] = i == 0 ? _height : _levels[i - 1].height;
            _destSize[0] = dst.width;
            _destSize[1] = dst.height;
            cb.SetComputeIntParams(_shader, SourceSizeId, _sourceSize);
            cb.SetComputeIntParams(_shader, DestinationSizeId, _destSize);
            cb.SetComputeIntParam(_shader, RecordSourceId, i == 0 ? 1 : 0);
            cb.SetComputeBufferParam(_shader, k, DepthInfoId, _info);
            cb.SetComputeTextureParam(_shader, k, SourceId, i == 0 ? sourceDepth : new RenderTargetIdentifier(_levels[i - 1]));
            cb.SetComputeTextureParam(_shader, k, DestinationId, dst);
            cb.DispatchCompute(_shader, k, (dst.width + 7) / 8, (dst.height + 7) / 8, 1);
        }
        cb.EndSample("FuckThisCulling.HiZ");
        if (_timing != null)
            cb.IssuePluginEventAndData(_timing.Callback, 1, slot.packet);
        cb.BeginSample("FuckThisCulling.Query");
        _fullSize[0] = _width;
        _fullSize[1] = _height;
        cb.SetComputeIntParams(_shader, FullSizeId, _fullSize);
        cb.SetComputeIntParam(_shader, BoxCountId, slot.sourceBoxCount);
        cb.SetComputeIntParam(_shader, LevelCountId, _levels.Count);
        cb.SetComputeIntParam(_shader, TopOriginId, slot.flipY ? 1 : 0);
        cb.SetComputeMatrixParam(_shader, VpId, slot.sourceQueryVP);
        cb.SetComputeVectorParam(_shader, CameraPositionId, slot.position);
        cb.SetComputeFloatParam(_shader, NearPlaneId, slot.sourceNear);
        cb.SetComputeFloatParam(_shader, DepthBiasId, slot.sourceBias);
        var coverage = Boxes.Coverage;
        cb.SetComputeFloatParam(_shader, DepthBiasMaxMetresId, coverage.DepthBiasMaxMetres);
        cb.SetComputeVectorParam(_shader, DepthProjectionId, slot.sourceDepthProjection);
        cb.SetComputeMatrixParam(_shader, RasterVpId, slot.sourceRasterVP);
        cb.SetComputeIntParam(_shader, DetailModeId, coverage.DetailMode);
        cb.SetComputeVectorParam(_shader, DetailOutputSizeId, new Vector4(coverage.DetailOutputSize.x, coverage.DetailOutputSize.y, 0, 0));
        cb.SetComputeFloatParam(_shader, DetailMinDistanceId, coverage.DetailDistance);
        cb.SetComputeFloatParam(_shader, DetailMaxDiameterId, coverage.DetailDiameter);
        cb.SetComputeFloatParam(_shader, DetailMaxVisibleAreaId, coverage.DetailVisibleArea);
        cb.SetComputeFloatParam(_shader, DetailBoundsScaleId, coverage.BoxScale);
        cb.SetComputeFloatParam(_shader, DetailBoundsPaddingId, coverage.BoxPadding);
        cb.SetComputeFloatParam(_shader, DetailStaticBoundsPaddingId, coverage.StaticBoxPadding);
        BindDecalPolicy(cb, false);
        BindNearZone(cb, slot, false);
        BindBehind(cb, slot, false);
        cb.SetComputeTextureParam(_shader, kernel, FullDepthId, sourceDepth);
        cb.SetComputeFloatParam(_shader, SmallCullDistanceId, coverage.SmallDistanceEnabled ? coverage.SmallDistance : 0);
        cb.SetComputeBufferParam(_shader, kernel, BoxesId, _bounds);
        cb.SetComputeBufferParam(_shader, kernel, DepthInfoId, _info);
        cb.SetComputeBufferParam(_shader, kernel, CompactId, slot.buffer);
        BindBoxAxes(cb, kernel);
        for (int i = 0; i < 13; i++)
            cb.SetComputeTextureParam(_shader, kernel, HizIds[i], _levels[Math.Min(i, _levels.Count - 1)]);
        FlushHeldMask(cb);
        HeldMask.Bind(cb, _shader, kernel);
        // TestCompact runs one box per thread (four adjacent threads build one packed word); MergeOptic keeps one thread per packed word.
        int packedWords = (slot.sourceBoxCount + 3) / 4;
        cb.DispatchCompute(_shader, kernel, (packedWords * 4 + 63) / 64, 1, 1);
        int groups = (packedWords + 63) / 64;
        RecordOpticMerge(slot, groups);
        cb.SetComputeIntParam(_shader, PackedWordCountId, _compactWords - 4);
        cb.SetComputeIntParam(_shader, DirtyMaskOffsetId, _compactWords);
        cb.SetComputeBufferParam(_shader, _changeKernel, CompactId, slot.buffer);
        cb.SetComputeBufferParam(_shader, _changeKernel, PreviousVisibilityId, _previousVisibility);
        cb.DispatchCompute(_shader, _changeKernel, _dirtyMaskWords, 1, 1);
        cb.EndSample("FuckThisCulling.Query");
        if (_timing != null)
            cb.IssuePluginEventAndData(_timing.Callback, 2, slot.packet);
        cb.RequestAsyncReadback(slot.buffer, _words * 4, 0, slot.callback);
    }
    private void PostRender(Camera c)
    {
        if (!_disposed && !_invalid && c == _camera && !Frozen)
        {
            Metrics?.CameraVisit(c, 3, Ledger.OwnedCount);
            _renderCommands?.Clear();
        }
    }
    private void Fail(Exception ex)
    {
        _invalid = true;
        Rejection = "failure";
        ReleaseOpticResources();
        RestoreAll();
        Log.Error("HiZ failed open: " + ex);
        _host.ReportFailure("HiZ failed open: " + ex.Message);
    }
    public void Dispose()
    {
        EndAuditPopulation("engine-disposed");
        if (_disposed)
            return;
        _disposed = true;
        DisabledLods.ReleaseAll();
        if (_committed || !_preparing)
            RestoreAll();
        _pc?.UnbindHoldObserver(GateHoldTracker);
        _coverageLifecycle?.Dispose();
        _coverageLifecycle = null;
        if (_committed || !_preparing)
        {
            Camera.onPreCull -= PreCull;
            Camera.onPreRender -= PreRender;
            Camera.onPostRender -= PostRender;
            if (_renderCommands != null && _camera != null)
                _camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, _renderCommands);
        }
        _renderCommands?.Clear();
        if (_opticCommands != null && _opticCamera != null)
            _opticCamera.RemoveCommandBuffer(CameraEvent.BeforeReflections, _opticCommands);
        // Only mode/scene teardown blocks; no steady-state waits or readbacks of images.
        if (_slots.Any(s => s != null && s.busy))
            AsyncGPUReadback.WaitAllRequests();
        ReleaseOpticResources();
        _opticCamera = null;
        _opticManager = null;
        _renderCommands?.Release();
        _renderCommands = null;
        _timing?.Dispose();
        _timing = null;
        foreach (var slot in _slots)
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
        _bounds?.Release();
        _bounds = null;
        _info?.Release();
        _info = null;
        _axesBounds?.Release();
        _axesBounds = null;
        HeldMask.Release();
        _previousVisibility?.Release();
        _previousVisibility = null;
        ReleaseActorMask();
        foreach (var rt in _levels)
        {
            rt.Release();
            UnityEngine.Object.Destroy(rt);
        }
        _levels.Clear();
    }
}
