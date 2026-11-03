using System;
using System.Diagnostics;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.Overlay;
using FuckThisCulling.PerfectCulling;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

internal sealed class VisibilityEngine : IDisposable
{
    private readonly IEngineHost _host;
    private readonly PluginSettings _settings;
    private readonly OpticView _optic;
    private readonly QueryPipeline _pipeline;
    private Camera _camera;
    private readonly PcGeometryGate _pc;
    private readonly Stopwatch _watch = new Stopwatch();
    private VisibilityDeltaCache _deltaCache;
    // Cached method group for EngineCore.FinishRestoreAll's hand-back callback; RestoreAll can run every frame under debug-visible, so it is created once.
    private Action<int> _behindHandBack;
    private bool _disposed, _invalid;
    // The CPU composition root. Slot identity, the query boxes, the proof state and the slot lifecycle live in its components.
    private readonly EngineCore _core;
    // The cumulative overlay timings and callback counters.
    private EngineStatistics _statistics;
    // The audit population study of the attached capture (null when none is recording).
    private AuditStudy _auditStudy;
    // The consume entry (the camera callback's consume steps and the churn trace) and the staged preparation and handoff steps; the constructor builds both.
    private readonly RetainedConsumeEntry _consume;
    private readonly PreparedHandoff _handoff;
    private CoverageLifecycle _coverageLifecycle;
    private int _coverageFrame = -1;
    private RendererRegistry Registry => _core.Registry;
    private QueryBoxes Boxes => _core.Boxes;
    private PacketGuards Guards => _core.Guards;
    private CandidateTable Candidates => _core.Candidates;
    private HideQueue HideQueue => _core.HideQueue;
    private SuppressionLedger Ledger => _core.Ledger;
    private GateHoldTable GateHolds => _core.GateHolds;
    private HeldMask HeldMask => _core.HeldMask;
    private AuditLanes AuditLanes => _core.AuditLanes;
    private DisabledLodController DisabledLods => _core.DisabledLods;
    private ShadowProxyController Shadows => _core.Shadows;
    private TinyHoleStability TinyHoleStability => _core.TinyHoleStability;
    private PcFollowLanes PcFollow => _core.PcFollow;
    private BehindHides Behind => _core.Behind;
    private GateHoldTracker GateHoldTracker => _core.GateHoldTracker;
    private RendererSuppression Suppression => _core.Suppression;
    private HideScheduler Scheduler => _core.Scheduler;
    private ConfirmationPolicy Confirmation => _core.Confirmation;
    private ResultConsumer Consumer => _core.Consumer;
    private SlotLifecycle Lifecycle => _core.Lifecycle;
    private CoverageAudit Audit => _core.Audit;
    private RuntimeMetrics Metrics => RuntimeMeasurement.Active;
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
    // The GPU counters belong to the QueryPipeline; the benchmark, the overlay and the metrics read them under their old names.
    internal long Submitted => _pipeline.Submitted;
    internal long BusyDrops => _pipeline.BusyDrops;
    internal long ReadbackErrors => _pipeline.ReadbackErrors;
    internal bool SubmittedThisFrame => _pipeline.SubmittedThisFrame;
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
    /// <summary>The number of renderers the startup seed has claimed since the engine was created.</summary>
    internal int StartupSuppressed => Ledger.StartupSuppressed;
    // The off-screen behind hides' counters belong to BehindHides, the ledger and the suppression; the benchmark, the census and the metrics read them under their old names.
    internal long BehindQueuedTotal => Behind.QueuedTotal;
    internal long BehindAppliedTotal => Behind.AppliedTotal;
    internal long BehindRevealedTotal => Suppression.BehindRevealedTotal;
    internal long BehindFollowerTakeovers => Behind.FollowerTakeovers;
    internal int BehindHiddenCount => Ledger.BehindHiddenCount;
    internal int BehindQueuedCount => Behind.QueuedCount;
    internal bool BehindActive => Behind.Active;
    // Registered entries currently held hidden by the PC gate's own writes (retained/follower state); independent of the setting.
    internal int PcGateHidden => GateHoldTracker.HeldCount;
    internal string DisabledLodStatus => DisabledLods.Status;
    // Apply never disables in these states; the census reports them as "apply-guard".
    private bool DisabledLodApplyBlocked => Consumer.DisabledLodApplyBlocked(Context());
    internal double CoverageMs => Lifecycle.CoverageMs;
    internal long CoverageInvalidations => Lifecycle.CoverageInvalidations;
    internal long CoverageRestorations => Lifecycle.CoverageRestorations;
    internal long DynamicCapacityDrops => Registry.DynamicCapacityDrops;
    internal int OwnerLookupScans => Registry.OwnerLookupScans;
    internal int DynamicCount => Registry.DynamicCount;
    internal int AuditedDynamicCount => AuditLanes.AuditCount;
    internal bool NativeGlassActive => Lifecycle.NativeGlassActive;
    internal int ActiveDetailPolicy => Boxes.Coverage.DetailMode;
    internal Vector2 DetailDisplayPixels => Boxes.Coverage.DetailOutputSize;
    internal string MeasurementAaPolicy => CullingCensus.CensusAaPolicy(_camera);
    private int _diagnosticLines;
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
            _host.Diagnostic("Hi-Z diag: " + message + " opticLive=" + _optic.Live + " frame=" + Time.frameCount + DisabledLodStatus);
        }
        catch
        {
        }
    }
    internal int ResultAge;
    internal int PayloadBytes => _pipeline.PayloadBytes;
    internal string Rejection = "none";
    internal long ClassificationResets => Confirmation.ClassificationResets;
    internal double PrepareMs, ConsumeMs, CallbackMs;
    private bool _preparing, _committed;
    internal double HiZMs => Frozen ? 0 : _pipeline.HiZMs;
    internal double QueryMs => Frozen ? 0 : _pipeline.QueryMs;
    internal int TimingDrops => _pipeline.TimingDrops;
    internal int TimingInvalid => _pipeline.TimingInvalid;
    internal bool Invalid => _invalid;
    internal bool CameraLayoutInvalid => _invalid && Rejection == "camera layout";
    internal bool Frozen { get; private set; }
    internal int FrozenFrame { get; private set; }
    internal int FrozenToken { get; private set; }
    internal int Count => Registry.Count;
    private bool EffectiveDebugVisible => _host.DebugVisible;
    internal bool PreparedCameraMatches(Camera gameplay) => gameplay != null && gameplay == _camera &&
        gameplay.pixelWidth == _pipeline.Width && gameplay.pixelHeight == _pipeline.Height && gameplay.cullingMask == _pipeline.Mask;
    internal bool PreparedCameraObjectMatches(Camera gameplay) => gameplay != null && gameplay == _camera;
    internal bool PreparationCameraAvailable => _camera != null;
    /// <summary>
    /// Creates the staged engine: validates the camera and the D3D11 capability, then binds the gate's hold observer. Registration and the GPU build run in
    /// <see cref="PrepareRuntime"/>, the publication in <see cref="CommitHandoff"/>; <see cref="StartupPreparation"/> drives both.
    /// </summary>
    /// <param name="resolveActorMaskShader">Resolves the actor-mask shader lazily, so the engine never holds a bundle reference.</param>
    internal VisibilityEngine(IEngineHost host, PluginSettings settings, Func<Shader> resolveActorMaskShader, Camera gameplay, ComputeShader compute, PcGeometryGate gate)
    {
        _host = host;
        _settings = settings;
        _statistics = new EngineStatistics();
        // The captured DisableHiddenLodGroups value is a constructor argument of the disabled-LOD controller, which EngineCore builds.
        _core = new EngineCore(settings, gate, settings.DisableHiddenLodGroups.Value, RestoreAll,
            new SlotLifecycle.EngineSeams(() => _preparing, () => _preparing || _host.Mode == TestMode.D, () => _pipeline.Mask, root => Walk(root, false)));
        var decal = new DecalPolicy(settings, host, RetireForDecalPolicy);
        var nearIgnore = new NearOccluderIgnore(settings, host);
        var nearZone = new NearZone(settings, host);
        // The pipeline is built after the optic view (it records the optic merge), so the optic's two recording seams reach it through the field.
        _optic = new OpticView(settings, host, Boxes, Scheduler, HeldMask, Behind, decal, nearZone, nearIgnore,
            new OpticView.RootSeams(() => _camera, () => _disposed || _invalid, () => Frozen, () => DiagnosticAvailable, ReportDiagnostic,
                cb => _pipeline.FlushHeldMask(cb), (cb, kernel) => _pipeline.BindBoxAxes(cb, kernel)));
        _pipeline = new QueryPipeline(settings, Boxes, HeldMask, Behind, Guards, new ActorMask(settings, host, resolveActorMaskShader), decal, nearIgnore, nearZone,
            new DetailPixelSpace(() => _camera), _optic, compute,
            new QueryPipeline.RootSeams(() => _camera, () => Metrics, () => _disposed || Frozen, Reject, RestoreAll, Fail, RecordCallback, () => DiagnosticAvailable,
                ReportOwnedDiagnostic, () => TraceActive, () => Count, () => Registry.Capacity, () => _host.Mode == TestMode.D));
        _consume = new RetainedConsumeEntry(host, _pipeline, _optic, Consumer, Guards, Registry, Boxes, Ledger, Confirmation, _statistics,
            new RetainedConsumeEntry.RootSeams(() => _camera, () => DiagnosticAvailable, ReportDiagnostic, RestoreAll, Fail));
        _handoff = new PreparedHandoff(host, settings, gate, _pipeline, Registry, Boxes, Lifecycle, Shadows, DisabledLods, Audit, AuditLanes, Confirmation,
            new PreparedHandoff.RootSeams(() => _preparing, () => _committed, RestoreAll, DiscardPendingResults, camera => _camera = camera, () => _invalid = false,
                BeforeOwnerMutation, AfterOwnerMutation, Walk, CreateCoverageLifecycle, AllocateStorageSteps));
        _camera = gameplay;
        _pc = gate;
        _pipeline.DepthMapping = _settings.FlipDepthY.Value;
        _preparing = true;
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || !SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            throw new InvalidOperationException("D3D11 compute and async GPU readback required");
        if (_camera == null || _camera.orthographic || _camera.actualRenderingPath != RenderingPath.DeferredShading)
            throw new InvalidOperationException("Perspective deferred FPS camera required");
        // Bind only after validation: a throwing constructor leaves no instance to Dispose, so hooks bound earlier would dangle.
        _pc.BindHoldObserver(GateHoldTracker, _host.Report);
        _pipeline.SetLayout(_camera.pixelWidth, _camera.pixelHeight, _camera.cullingMask);
    }
    internal System.Collections.IEnumerator PrepareRuntime(StartupPreparation preparation) => _handoff.PrepareRuntime(preparation, this);
    // The staged build's per-slot storage, one slice per resume: the registry seal, every component's arrays and the delta cache. The root creates and publishes the
    // cache here, so each component that reads it is bound at the step the cache appears.
    private System.Collections.IEnumerator AllocateStorageSteps(int capacity)
    {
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
    }
    internal System.Collections.IEnumerator RefreshPreparedCameraSteps(Camera gameplay) => _handoff.RefreshPreparedCameraSteps(gameplay);
    internal System.Collections.IEnumerator AbsorbPreparedMutationsSteps(CoverageLifecycle hooks) => _handoff.AbsorbPreparedMutationsSteps(hooks, this);
    internal System.Collections.IEnumerator RefreshPcMembershipSteps() => _handoff.RefreshPcMembershipSteps();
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
    internal System.Collections.IEnumerator SnapshotRendererSteps() => _handoff.SnapshotRendererSteps();
    internal System.Collections.IEnumerator ReconcileSeedSteps(bool dirtyOnly) => _handoff.ReconcileSeedSteps(dirtyOnly);
    internal System.Collections.IEnumerator ShadowFinalizeSteps() => _handoff.ShadowFinalizeSteps();
    internal void CollectSiblingShadowProxy(MeshRenderer renderer) => _handoff.CollectSiblingShadowProxy(renderer);

    #region Coverage glue

    internal void AddPreparedCandidate(RendererRegistry.Candidate candidate) => Lifecycle.AddPreparedCandidate(candidate);
    private void CreateCoverageLifecycle() => _coverageLifecycle = new CoverageLifecycle(BeforeOwnerMutation, AfterOwnerMutation, Fail);
    private void BeforeOwnerMutation(Component owner, bool retire)
    {
        if (_disposed)
            return;
        Lifecycle.BeforeOwnerMutation(owner, retire);
    }
    private void AfterOwnerMutation(Component owner, bool initialized)
    {
        if (_disposed)
            return;
        Lifecycle.AfterOwnerMutation(owner, initialized);
    }
    private void RefreshCoverage()
    {
        AttachAuditPopulation(Metrics);
        _auditStudy?.Batch();
        _coverageLifecycle?.ReportMutations(_host);
        long start = Stopwatch.GetTimestamp();
        if (_coverageFrame != Time.frameCount)
        {
            _coverageFrame = Time.frameCount;
            Lifecycle.BeginCoverageFrame();
            Audit.BeginFrame();
        }
        Lifecycle.BeginCoveragePass();
        try
        {
            Lifecycle.SyncNativeGlass();
            if (!Frozen)
                Lifecycle.DrainOwnerQueue();
            // Hook-covered loot/doors/windows never enter this audit list:
            // they retain cached bounds until a native lifecycle mutation.
            // Only unrecognized entries have a bounded fallback audit.
            // A queued hide still checks its actual geometry before writing.
            Audit.Refresh();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally
        {
            Lifecycle.RecordCoverageTime(start);
        }
    }
    // After a restore (not a reveal through the consume loop) the renderer is drawn and unowned: PC follow lanes go back to the follower.
    private void BehindHandBack(int index) => Consumer.BehindHandBack(index, _disposed, EffectiveDebugVisible);

    #endregion

    #region Diagnostics

    // The audit population study, the churn trace, the census and the overlay figures are extracted components; these are the engine's external names for them.

    /// <summary>Attaches the capture's audit population study to this engine, unless the engine is disposed.</summary>
    /// <param name="metrics">The active capture, or null.</param>
    internal void AttachAuditPopulation(RuntimeMetrics metrics)
    {
        if (metrics != null && !_disposed)
            metrics.AttachAuditEngine(this);
    }
    /// <summary>Starts the audit population study of a capture and binds it as the observer of the lifecycle, the audit and the suppression.</summary>
    /// <param name="metrics">The capture the study belongs to.</param>
    /// <param name="epoch">The study's engine epoch within the capture.</param>
    internal AuditStudy BeginAuditPopulation(RuntimeMetrics metrics, int epoch)
    {
        _auditStudy = new AuditStudy(metrics, epoch, Registry, Boxes, Candidates, HideQueue, Ledger, AuditLanes, Lifecycle, Shadows);
        Suppression.BindAuditObserver(_auditStudy);
        Lifecycle.BindAuditObserver(_auditStudy);
        Audit.BindAuditObserver(_auditStudy);
        _auditStudy.Boundary(true);
        return _auditStudy;
    }
    /// <summary>Closes the audit population study, detaches it from its capture and unbinds the observers. Does nothing when no study records.</summary>
    /// <param name="status">The exit status the study stamps on its still-observing subjects.</param>
    internal void EndAuditPopulation(string status)
    {
        var study = _auditStudy;
        if (study == null)
            return;
        study.Close(status);
        study.Metrics.DetachAuditEngine(this);
        _auditStudy = null;
        Suppression.BindAuditObserver(null);
        Lifecycle.BindAuditObserver(null);
        Audit.BindAuditObserver(null);
    }
    internal bool TraceActive => _consume.TraceActive;
    internal bool TraceComplete => _consume.TraceComplete;
    internal string StartTrace(string label, int frames = 64) => _consume.StartTrace(label, frames);
    internal string ExportTrace() => _consume.ExportTrace();
    internal OverlayHistory.Input OverlayMetrics() =>
        _statistics.OverlayInput(Registry, Ledger, GateHoldTracker, Suppression, Shadows, Consumer, _pipeline, ResultAge, _retained != null);
    internal string ExportCullingCensus()
    {
        if (_disposed || _invalid)
            return "Culling census needs an active Hi-Z engine";
        // No future/in-flight query may stand in for the applied frozen pose.
        int token = Frozen ? FrozenToken : Confirmation.AdmissionToken;
        QuerySlot query = _pipeline.FindSlot(token);
        if (query == null)
            return "Culling census needs a consumed Hi-Z query; enable Hi-Z culling and let it evaluate first";
        return new CullingCensus(_settings, _host, _pc, _camera, Registry, Boxes, Guards, Candidates, HideQueue, Ledger, Behind, DisabledLods, Shadows, GateHoldTracker,
            Lifecycle, _deltaCache, _pipeline.Mask, Frozen, () => DisabledLodApplyBlocked).Export(query);
    }
    internal static string ExportCullingCensus(PluginSettings settings, IEngineHost host, PcGeometryGate pc, Camera camera) =>
        CullingCensus.ExportModeA(settings, pc, camera);

    #endregion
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
        _pipeline.DepthMapping = _settings.FlipDepthY.Value;
        _deltaCache.EnableActionFiltering();
        Consumer.MarkClassificationReady();
        _deltaCache.PrimeOutside();
        _pipeline.UploadAll();
        if (hooks != null)
        {
            _coverageLifecycle = hooks;
            hooks.Attach(BeforeOwnerMutation, AfterOwnerMutation, Fail);
        }
        else if (_coverageLifecycle == null)
            CreateCoverageLifecycle();
        _pipeline.AttachCameraCommands();
        Camera.onPreCull += PreCull;
        Camera.onPreRender += PreRender;
        Camera.onPostRender += PostRender;
        _preparing = false;
        AttachAuditPopulation(Metrics);
        Scheduler.StartWarmup(Time.realtimeSinceStartupAsDouble);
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
        Guards.Advance();
        if (resetClassification)
            Confirmation.InvalidateClassification();
        _pipeline.ClearRing();
        _retained = null;
        _pipeline.ClearCommands();
    }
    // The invalidation DecalPolicy runs once when the observed decal settings change (see DecalPolicy.SyncDecalPolicy).
    private void RetireForDecalPolicy()
    {
        // Keep actual ownership until a fresh classification reveals it. Retire old
        // packets/proof once, rather than restoring geometry or rebuilding preparation.
        DiscardPacketGeneration(true);
        Scheduler.ClearPending();
        _deltaCache?.ResetTinyHoleHistory(false);
        TinyHoleStability.InvalidateView();
        Consumer.HoldUntilFreshResult();
        Rejection = "decal visible-share policy changed; awaiting fresh result";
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
        _core.FinishRestoreAll(_deltaCache, Guards.Generation, _behindHandBack);
    }
    private QuerySlot _retained;
    private ConsumeContext Context() => new ConsumeContext(EffectiveDebugVisible, _optic.Live, Frozen, _disposed, _invalid, _host.Mode, Guards.Generation);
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
        if (_disposed || _settings.FlipDepthY.Value == _pipeline.DepthMapping)
            return;
        if (_host.EngineLive && DiagnosticAvailable)
            ReportDiagnostic("SyncDepthMapping restore: flipY=" + _pipeline.DepthMapping + "->" + _settings.FlipDepthY.Value + " owned=" + Ledger.OwnedCount);
        _pipeline.DepthMapping = _settings.FlipDepthY.Value;
        RestoreAll();
        DiscardPendingResults();
        Rejection = "depth Y mapping changed; awaiting fresh result";
    }
    private void OtherCamera(Camera c) => _consume.OtherCamera(c);
    private void ConsumeRetained(string reason) => _consume.ConsumeRetained(reason, _retained, Context(), ref Rejection);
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
                _statistics.AddConsume(ConsumeMs);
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
        _optic.ObserveOpticLive();
        Consumer.BeginGameplayCallback();
        try
        {
            if (!_consume.BeginGameplay(metrics))
                return;
            // SSAA changes the shared native cycle for TAA/DLSS/FSR and render scale.
            // A new jitter position set restarts proof; a repeat-count change does not.
            // While the optic (own TAA, shared statics) is live the FPS policy is held.
            if (!_optic.Live && !RefreshConfirmationPolicy(JitterConfirmation.NativePhases(), JitterConfirmation.NativeCycleFrames(), JitterConfirmation.RequiredFor(_settings)))
                return;
            if (_consume.TakeRetained(c, ref _retained, ref Rejection, ref ResultAge, metrics, out string reason))
                ConsumeRetained(reason);
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally
        {
            ConsumeMs = MillisecondsSince(start);
            _statistics.AddConsume(ConsumeMs);
            metrics?.Duration(RuntimeMetrics.Counter.ConsumeMs, ConsumeMs);
            metrics?.Add(RuntimeMetrics.Counter.ConsumeCalls);
            Consumer.RecordTransitions(beforeHides, beforeRestores);
        }
    }
    private void PreRender(Camera c)
    {
        var metrics = Metrics;
        if (c != null && c == _optic.OpticCamera)
        {
            try
            {
                _pipeline.CaptureOpticView();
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
        if (_pipeline.QueriedThisFrame)
        {
            metrics?.Add(RuntimeMetrics.Counter.PrepareDuplicateFrame);
            return;
        }
        _watch.Restart();
        metrics?.CameraVisit(c, 2, Ledger.OwnedCount);
        try
        {
            if (!_pipeline.BeginSubmit(c))
                return;
            Audit.Audit();
            _pipeline.CompleteSubmit();
        }
        catch (Exception ex)
        {
            _pipeline.ClearCommands();
            Fail(ex);
        }
        finally
        {
            PrepareMs = _watch.Elapsed.TotalMilliseconds;
            _statistics.AddPrepare(PrepareMs);
            metrics?.Duration(RuntimeMetrics.Counter.PrepareMs, PrepareMs);
            metrics?.Add(RuntimeMetrics.Counter.PrepareCalls);
        }
    }
    private void PostRender(Camera c)
    {
        if (!_disposed && !_invalid && c == _camera && !Frozen)
        {
            Metrics?.CameraVisit(c, 3, Ledger.OwnedCount);
            _pipeline.ClearCommands();
        }
    }
    private void Fail(Exception ex)
    {
        _invalid = true;
        Rejection = "failure";
        _optic.ReleaseOpticResources();
        RestoreAll();
        Log.Error("HiZ failed open: " + ex);
        _host.ReportFailure("HiZ failed open: " + ex.Message);
    }
    // The failed-open marker the query pipeline's layout check and readback errors set; Fail adds the restore and the report.
    private void Reject(string reason)
    {
        _invalid = true;
        Rejection = reason;
    }
    private void RecordCallback(double milliseconds)
    {
        CallbackMs = milliseconds;
        _statistics.AddCallback(CallbackMs);
    }
    private void ReportOwnedDiagnostic(string message) => ReportDiagnostic(message + " owned=" + Ledger.OwnedCount);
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
            _pipeline.DetachCameraCommands();
        }
        _pipeline.ClearCommands();
        _optic.DetachOpticCommands();
        // Only mode/scene teardown blocks; no steady-state waits or readbacks of images.
        _pipeline.WaitBusyReadbacks();
        _optic.Dispose();
        _pipeline.Release();
    }
}
