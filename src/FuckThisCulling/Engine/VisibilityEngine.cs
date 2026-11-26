using System;
using System.Diagnostics;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.Overlay;
using FuckThisCulling.PerfectCulling;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

/// <summary>
/// The engine root of the Hi-Z visibility engine: it routes the camera callbacks, owns the freeze and the fail-open path, orders the disposal and forwards the
/// figures of its components to the benchmark, the census, the overlay and the metrics under stable names.
/// </summary>
/// <remarks>
/// <para>
/// A non-partial class. The slot state, the proof and the hides live in the components <see cref="EngineCore"/> composes. The consume steps of the camera callback
/// and the staged preparation are the separate classes <see cref="RetainedConsumeEntry"/> and <see cref="PreparedHandoff"/>, built by the constructor; they reach the
/// root only through their <c>RootSeams</c> delegates.
/// </para>
/// <para>
/// Staged lifecycle: the constructor creates a preparing engine without GPU state, <see cref="PrepareRuntime"/> builds it and <see cref="CommitHandoff"/> publishes it by
/// subscribing the <c>Camera.onPreCull</c>, <c>onPreRender</c> and <c>onPostRender</c> callbacks; <see cref="Dispose"/> unsubscribes them. Main thread only: the callbacks
/// are Unity camera callbacks. A failure inside a callback goes through <c>Fail</c>: the engine marks itself invalid, restores every native state it owns and reports
/// once, and the controller then resets it.
/// </para>
/// <para>
/// Editor fixtures and the benchmark tooling reflect on member names, private ones included (the forwarders, <c>_retained</c>, <c>PreCull</c>): never rename them.
/// </para>
/// </remarks>
internal sealed class VisibilityEngine : IDisposable
{
    #region State

    private readonly IEngineHost _host;
    private readonly PluginSettings _settings;
    private readonly OpticView _optic;
    private readonly QueryPipeline _pipeline;
    private Camera _camera;
    private readonly PcGeometryGate _pc;
    private readonly Stopwatch _watch = new();
    private VisibilityDeltaCache _deltaCache;
    // Cached method group for EngineCore.FinishRestoreAll's hand-back callback; RestoreAll can run every frame under debug-visible, so it is created once.
    private Action<int> _behindHandBack;
    private bool _disposed, _invalid;
    // The CPU composition root. Slot identity, the query boxes, the proof state and the slot lifecycle live in its components.
    private readonly EngineCore _core;
    // The cumulative overlay timings and callback counters.
    private readonly EngineStatistics _statistics;
    // The audit population study of the attached capture (null when none is recording).
    private AuditStudy _auditStudy;
    // The consume entry (the camera callback's consume steps and the churn trace) and the staged preparation and handoff steps; the constructor builds both.
    private readonly RetainedConsumeEntry _consume;
    private readonly PreparedHandoff _handoff;
    private CoverageLifecycle _coverageLifecycle;
    private int _coverageFrame = -1;

    #endregion

    #region Component accessors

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

    #endregion

    #region Audit and ownership figures

    /// <summary>The number of slots the engine owns the hide of, per renderer kind (mesh, tree, pane).</summary>
    internal int SuppressedCount(int kind) => Ledger.SuppressedCount(kind);
    /// <summary>
    /// The number of slots in the audit's fast lane. This and the cold-recovery and coverage-audit figures that follow are get-only views of the audit's lane and
    /// cold-recovery state for <c>RuntimeMetrics</c>, <c>Benchmark</c> and the overlay.
    /// </summary>
    internal int FastAuditCount => AuditLanes.FastCount;
    /// <summary>The number of slots in the cold-recovery schedule; 0 before a policy is captured.</summary>
    internal int ColdRecoveryCount => AuditLanes.ColdCount;
    /// <summary>Whether unsupported-driver slots may enter the cold lane.</summary>
    internal bool ColdRecoveryEnabled => AuditLanes.ColdRecoveryEnabled;
    /// <summary>Whether a cold-recovery policy has been captured; before that the policy figures are the shipped defaults.</summary>
    internal bool ColdRecoveryPolicyInitialized => AuditLanes.PolicyCaptured;
    /// <summary>The dynamic audit's time budget in milliseconds: the live <c>MaxDynamicAuditMilliseconds</c> setting.</summary>
    internal double DynamicAuditBudgetMilliseconds => _settings.MaxDynamicAuditMilliseconds.Value;
    /// <summary>The cold-recovery sweep length in seconds (the shipped default before the first capture).</summary>
    internal double ColdRecoverySweepSeconds => AuditLanes.SweepSeconds;
    /// <summary>The pause between cold-recovery sweeps in seconds (the shipped default before the first capture).</summary>
    internal double ColdRecoveryPauseSeconds => AuditLanes.PauseSeconds;
    /// <summary>The cold-recovery phase (idle before the first capture).</summary>
    internal ColdRecoveryPhase ColdRecoveryPhase => AuditLanes.Phase;
    /// <summary>The full dynamic-geometry checks the background audit ran this frame.</summary>
    internal int CoverageAuditChecks => Audit.CoverageAuditChecks;
    /// <summary>How many of this frame's audit checks found nothing to read (no bounds read).</summary>
    internal int CoverageAuditCheapChecks => Audit.CoverageAuditCheapChecks;
    /// <summary>How many of this frame's audit checks read the renderer's bounds.</summary>
    internal int CoverageAuditBoundsReads => Audit.CoverageAuditBoundsReads;

    #endregion

    #region GPU figures

    /// <summary>
    /// Queries submitted to the GPU. The GPU counters belong to the <see cref="QueryPipeline"/>; the benchmark, the overlay and the metrics read them here under
    /// their old names.
    /// </summary>
    internal long Submitted => _pipeline.Submitted;
    /// <summary>Frames that found every ring slot busy or unconsumed and submitted nothing.</summary>
    internal long BusyDrops => _pipeline.BusyDrops;
    /// <summary>Readbacks that failed or returned unexpected metadata.</summary>
    internal long ReadbackErrors => _pipeline.ReadbackErrors;
    /// <summary>Whether a query was submitted this frame.</summary>
    internal bool SubmittedThisFrame => _pipeline.SubmittedThisFrame;

    #endregion

    #region Hide, admission and confirmation figures

    /// <summary>
    /// Native writes of the engine's own hides, restores and startup claims (counted by <c>RendererSuppression</c>) plus the shadow policy's own.
    /// </summary>
    internal long StateWrites => Suppression.StateWrites + Shadows.ShadowLodWrites;
    /// <summary>Hide transitions applied, including startup claims.</summary>
    internal long HideTransitions => Suppression.HideTransitions;
    /// <summary>Restore transitions applied.</summary>
    internal long RestoreTransitions => Suppression.RestoreTransitions;
    /// <summary>The number of slots waiting in the confirmation queue for admission.</summary>
    internal int PendingAdmissions => Candidates.WaitingCount;
    /// <summary>Lanes whose tiny-hole reason-33 claim was contradicted (held visible); 0 before the delta cache exists.</summary>
    internal int TinyHoleHeldVisible => _deltaCache?.tinyHeld ?? 0;
    /// <summary>The number of times a changed view discarded a previously valid view's tiny-hole history.</summary>
    internal long TinyHoleViewResets => TinyHoleStability.ViewResets;
    /// <summary>The number of hides queued and not yet applied.</summary>
    internal int PendingHides => HideQueue.PendingCount;
    /// <summary>The status checks the retry pass made on slots whose hide did not take; reset at the start of every consume.</summary>
    internal int ExternalDisabledChecks => Scheduler.ExternalDisabledChecks;
    /// <summary>The accepted samples a new waiting slot needs before admission; zero before the first consume.</summary>
    internal int EffectiveConfirmationQueries => Confirmation.EffectiveConfirmationQueries;
    /// <summary>The native jitter cycle length, in frames, last observed.</summary>
    internal int NativeJitterCycleFrames => Confirmation.NativeJitterCycleFrames;
    /// <summary>Confirmation-queue visits (admissions) in the current consume.</summary>
    internal int ConfirmationVisits => Confirmation.ConfirmationVisits;

    #endregion

    #region Consume timings and counters

    /// <summary>
    /// Packets consumed as fresh evidence. The consume timings and counters belong to the <see cref="ResultConsumer"/>; the benchmark, the overlay and the metrics
    /// read them here under their old names.
    /// </summary>
    internal long Accepted => Consumer.Accepted;
    /// <summary>Packets consumed while new occlusion was held, or rejected as stale.</summary>
    internal long Rejected => Consumer.Rejected;
    /// <summary>Packets held to a stale pose that still revealed geometry.</summary>
    internal long IncrementalPoseResults => Consumer.IncrementalPoseResults;
    /// <summary>Hide transitions of the last consume.</summary>
    internal int LastNewHides => Consumer.LastNewHides;
    /// <summary>Restore transitions of the last consume.</summary>
    internal int LastNewRestores => Consumer.LastNewRestores;
    /// <summary>Gameplay-camera callbacks.</summary>
    internal long GameplayCallbacks => Consumer.GameplayCallbacks;
    /// <summary>Other-camera callbacks.</summary>
    internal long OtherCallbacks => Consumer.OtherCallbacks;
    /// <summary>Other-camera callbacks that restored the owned set.</summary>
    internal long OtherRestorations => Consumer.OtherRestorations;
    /// <summary>Renderers those other-camera restorations returned.</summary>
    internal long OtherRestoredRenderers => Consumer.OtherRestoredRenderers;
    /// <summary>Hides plus restores of the last consume.</summary>
    internal int ApplyOperations => Consumer.ApplyOperations;
    /// <summary>Changed lanes before the action filter.</summary>
    internal int ChangedRenderers => Consumer.ChangedRenderers;
    /// <summary>Words the delta cache examined for changes.</summary>
    internal int DecodedWords => Consumer.DecodedWords;
    /// <summary>Retries the consume made (kept for the benchmark's column).</summary>
    internal int ExternalRetries => Consumer.ExternalRetries;
    /// <summary>Time spent decoding, classifying and confirming in the last consume, in milliseconds.</summary>
    internal double DecodeMs => Consumer.DecodeMs;
    /// <summary>Time spent restoring and hiding in the last consume, in milliseconds.</summary>
    internal double ApplyMs => Consumer.ApplyMs;
    /// <summary>Duration of the last other-camera restoration, in milliseconds.</summary>
    internal double OtherRestoreMs => Consumer.OtherRestoreMs;
    /// <summary>Name of the last other camera seen.</summary>
    internal string OtherCameraName => Consumer.OtherCameraName;
    /// <summary>Camera translation, in metres, between the packet's source pose and the current pose.</summary>
    internal float SourceTranslation => Consumer.SourceTranslation;
    /// <summary>Camera rotation, in degrees, between the packet's source pose and the current pose.</summary>
    internal float SourceRotation => Consumer.SourceRotation;
    /// <summary>The largest projection-matrix difference between the packet's source and the current camera, excluding the jitter terms.</summary>
    internal float SourceProjectionDelta => Consumer.SourceProjectionDelta;
    /// <summary>Owned slots the age expiry restored.</summary>
    internal long StaleExpiryRestores => Consumer.StaleExpiryRestores;
    /// <summary>Packets the optic hold made reveal-only.</summary>
    internal long OpticHoldConsumes => Consumer.OpticHoldConsumes;
    /// <summary>Chained GPU change-mask decodes.</summary>
    internal long GpuMaskQueries => Consumer.GpuMaskQueries;
    /// <summary>The scan mode of the last decode (-1 when none ran).</summary>
    internal int ScanPath => Consumer.ScanPath;
    /// <summary>Words the last decode examined only because a forced revisit was pending.</summary>
    internal int ScanForcedWords => Consumer.ScanForcedWords;
    /// <summary>Words the last decode examined only to repair CPU-guarded lanes.</summary>
    internal int ScanRepairWords => Consumer.ScanRepairWords;
    /// <summary>Changed lanes that passed the registry and box filter.</summary>
    internal int ActionableRenderers => Consumer.ActionableRenderers;
    /// <summary>Packed words the delta cache scanned.</summary>
    internal int ScannedWords => Consumer.ScannedWords;
    /// <summary>Decode phase: confirmation policy, TinyHole preparation and cache set-up, in milliseconds.</summary>
    internal double DecodeSetupMs => Consumer.DecodeSetupMs;
    /// <summary>Decode phase: the packed-word scan, in milliseconds.</summary>
    internal double PackedScanMs => Consumer.PackedScanMs;
    /// <summary>Decode phase: the changed-lane classification loop, in milliseconds.</summary>
    internal double ClassificationMs => Consumer.ClassificationMs;
    /// <summary>The confirmation drain, in milliseconds.</summary>
    internal double ConfirmationMs => Consumer.ConfirmationMs;
    /// <summary>The armed trace's lane observation, in milliseconds.</summary>
    internal double DiagnosticDecodeMs => Consumer.DiagnosticDecodeMs;
    /// <summary>Restores: the consume's apply queue, the age expiry and full restores, in milliseconds.</summary>
    internal double RestoreMs => Consumer.RestoreMs;
    /// <summary>The hide pump, net of restores, in milliseconds.</summary>
    internal double HideApplyMs => Consumer.HideApplyMs;

    #endregion

    #region Startup and behind-hide figures

    /// <summary>The number of renderers the startup seed has claimed since the engine was created.</summary>
    internal int StartupSuppressed => Ledger.StartupSuppressed;
    /// <summary>
    /// Behind-hide enqueues counted; re-enqueueing a queued slot into the bucket it already sits in is not counted again. The off-screen behind hides' counters
    /// belong to <c>BehindHides</c>, the ledger and the suppression; the benchmark, the census and the metrics read them here under their old names.
    /// </summary>
    internal long BehindQueuedTotal => Behind.QueuedTotal;
    /// <summary>Behind hides applied.</summary>
    internal long BehindAppliedTotal => Behind.AppliedTotal;
    /// <summary>Behind hides ended by a restore since the engine was created.</summary>
    internal long BehindRevealedTotal => Suppression.BehindRevealedTotal;
    /// <summary>Drawn uncertain followers released to the engine by a behind hide.</summary>
    internal long BehindFollowerTakeovers => Behind.FollowerTakeovers;
    /// <summary>The number of owned slots held by a behind hide.</summary>
    internal int BehindHiddenCount => Ledger.BehindHiddenCount;
    /// <summary>The number of slots queued for a behind hide.</summary>
    internal int BehindQueuedCount => Behind.QueuedCount;
    /// <summary>Whether off-screen behind hides are on (the setting as last synchronized).</summary>
    internal bool BehindActive => Behind.Active;

    #endregion

    #region Gate hold, disabled LOD and coverage figures

    /// <summary>The registered entries currently held hidden by the PC gate's own writes (retained/follower state); independent of the setting.</summary>
    internal int PcGateHidden => GateHoldTracker.HeldCount;
    /// <summary>The disabled-LOD status suffix for the activation line and diagnostics; empty when the setting is off.</summary>
    internal string DisabledLodStatus => DisabledLods.Status;
    // Apply never disables in these states; the census reports them as "apply-guard".
    private bool DisabledLodApplyBlocked => Consumer.DisabledLodApplyBlocked(Context());
    /// <summary>Milliseconds spent in coverage work this frame (owner drain, pending geometry validation, audit).</summary>
    internal double CoverageMs => Lifecycle.CoverageMs;
    /// <summary>The number of slot invalidations.</summary>
    internal long CoverageInvalidations => Lifecycle.CoverageInvalidations;
    /// <summary>The number of invalidations that restored an owned slot.</summary>
    internal long CoverageRestorations => Lifecycle.CoverageRestorations;
    /// <summary>Dynamic registrations dropped because the registry was at capacity.</summary>
    internal long DynamicCapacityDrops => Registry.DynamicCapacityDrops;
    /// <summary>The subtree scans the registry ran to find an owner's renderers that no slot of the owner already covered.</summary>
    internal int OwnerLookupScans => Registry.OwnerLookupScans;
    /// <summary>The number of dynamic slots in the registry.</summary>
    internal int DynamicCount => Registry.DynamicCount;
    /// <summary>The number of audited slots.</summary>
    internal int AuditedDynamicCount => AuditLanes.AuditCount;
    /// <summary>Whether the native window manager owns glass panes; panes are not covered while it does.</summary>
    internal bool NativeGlassActive => Lifecycle.NativeGlassActive;
    /// <summary>The detail-hole policy the coverage capture holds: 0 (off, also while the engine is neither preparing nor in mode D or without a usable output size) up to 2.</summary>
    internal int ActiveDetailPolicy => Boxes.Coverage.DetailMode;
    /// <summary>The detail output size in pixels the coverage capture holds; a non-positive size turns the detail policy off.</summary>
    internal Vector2 DetailDisplayPixels => Boxes.Coverage.DetailOutputSize;
    /// <summary>The anti-aliasing component policy text of the gameplay camera, recorded as measurement provenance; <c>camera unavailable</c> without a camera.</summary>
    internal string MeasurementAaPolicy => CullingCensus.CensusAaPolicy(_camera);

    #endregion

    #region Diagnostic channel

    private int _diagnosticLines;
    private bool DiagnosticAvailable => _diagnosticLines < 64;
    private void ReportOwnedDiagnostic(string message) => ReportDiagnostic(message + " owned=" + Ledger.OwnedCount);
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

    #endregion

    #region Engine state

    /// <summary>The age in frames of the retained packet at its last consume (the frame count minus the packet's frame). Fixtures and the benchmark read the field by name.</summary>
    internal int ResultAge;
    /// <summary>The readback payload size of one query in bytes.</summary>
    internal int PayloadBytes => _pipeline.PayloadBytes;
    /// <summary>
    /// Why the engine last withheld, discarded or failed a result (<c>none</c> until then). <see cref="Reject"/> and <see cref="Fail"/> set it when they invalidate the
    /// engine; a camera layout failure sets <c>camera layout</c>, which <see cref="CameraLayoutInvalid"/> tests.
    /// </summary>
    internal string Rejection = "none";
    /// <summary>The number of classification resets since the engine was created.</summary>
    internal long ClassificationResets => Confirmation.ClassificationResets;
    /// <summary>The last prepare, consume and callback durations in milliseconds; a freeze zeroes all three.</summary>
    internal double PrepareMs, ConsumeMs, CallbackMs;
    private bool _preparing, _committed;
    /// <summary>The last GPU Hi-Z pass time in milliseconds; 0 while frozen, NaN without GPU timing.</summary>
    internal double HiZMs => Frozen ? 0 : _pipeline.HiZMs;
    /// <summary>The last GPU query pass time in milliseconds; 0 while frozen, NaN without GPU timing.</summary>
    internal double QueryMs => Frozen ? 0 : _pipeline.QueryMs;
    /// <summary>Timestamp records the native helper dropped; 0 without timing.</summary>
    internal int TimingDrops => _pipeline.TimingDrops;
    /// <summary>Timestamp records the native helper reported invalid; 0 without timing.</summary>
    internal int TimingInvalid => _pipeline.TimingInvalid;
    /// <summary>Whether the engine failed open (<see cref="Fail"/>, a layout rejection or a readback error): its callbacks do nothing until the controller resets it.</summary>
    internal bool Invalid => _invalid;
    /// <summary>Whether the engine is invalid only because the prepared camera's layout changed; the controller then rebuilds the camera state instead of resetting.</summary>
    internal bool CameraLayoutInvalid => _invalid && Rejection == "camera layout";
    /// <summary>Whether the engine holds a frozen snapshot: no new result is consumed or submitted. Entered by <see cref="ToggleFreeze"/>, left by it or by <see cref="RestoreAll"/>.</summary>
    internal bool Frozen { get; private set; }
    /// <summary>The frame of the packet the freeze holds; meaningful only while <see cref="Frozen"/>.</summary>
    internal int FrozenFrame { get; private set; }
    /// <summary>The token of the packet whose pose the freeze holds; the census exports it as the applied query while <see cref="Frozen"/>.</summary>
    internal int FrozenToken { get; private set; }
    /// <summary>The number of slots in the registry.</summary>
    internal int Count => Registry.Count;
    private bool EffectiveDebugVisible => _host.DebugVisible;

    #endregion

    #region Construction

    /// <summary>
    /// Creates the staged engine: validates the camera and the D3D11 capability, then binds the gate's hold observer. Registration and the GPU build run in
    /// <see cref="PrepareRuntime"/>, the publication in <see cref="CommitHandoff"/>; <see cref="StartupPreparation"/> drives both.
    /// </summary>
    /// <param name="host">The plugin layer: raid liveness, the A/D mode and the notice and log sinks.</param>
    /// <param name="settings">The plugin settings every component reads.</param>
    /// <param name="resolveActorMaskShader">Resolves the actor-mask shader lazily, so the engine never holds a bundle reference.</param>
    /// <param name="gameplay">The gameplay camera the GPU layout is built for; must be a perspective deferred camera.</param>
    /// <param name="compute">The Visibility compute shader the query pipeline resolves its kernels in.</param>
    /// <param name="gate">The Perfect Culling gate; the engine binds its hold observer to it and unbinds it on <see cref="Dispose"/>.</param>
    /// <exception cref="InvalidOperationException">The device is not D3D11 with compute shaders and async GPU readback, or <paramref name="gameplay"/> is not a perspective deferred camera.</exception>
    internal VisibilityEngine(IEngineHost host, PluginSettings settings, Func<Shader> resolveActorMaskShader, Camera gameplay, ComputeShader compute, PcGeometryGate gate)
    {
        _host = host;
        _settings = settings;
        _statistics = new EngineStatistics();
        // The captured DisableHiddenLodGroups value is a constructor argument of the disabled-LOD controller, which EngineCore builds.
        _core = new EngineCore(settings, gate, settings.DisableHiddenLodGroups.Value, () => _camera, RestoreAll,
            new SlotLifecycle.EngineSeams(() => _preparing, () => _preparing || _host.Mode == TestMode.D, () => _pipeline.Mask, root => Walk(root, false)));
        var decal = new DecalPolicy(settings, host, RetireForDecalPolicy);
        var nearIgnore = new NearOccluderIgnore(settings, host);
        var nearZone = new NearZone(settings, host);
        // The pipeline is built after the optic view (it records the optic merge), so the optic's two recording seams reach it through the field.
        _optic = new OpticView(host, Boxes, Scheduler, HeldMask, Behind, decal, nearZone, nearIgnore,
            new OpticView.RootSeams(() => _camera, () => _disposed || _invalid, () => Frozen, () => DiagnosticAvailable, ReportDiagnostic,
                cb => _pipeline.FlushHeldMask(cb, 0), (cb, kernel) => _pipeline.BindBoxAxes(cb, kernel)));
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

    #endregion

    #region Staged preparation and handoff

    /// <summary>Whether <paramref name="gameplay"/> is the prepared camera and its pixel size and culling mask are still the ones the GPU layout was built for.</summary>
    internal bool PreparedCameraMatches(Camera gameplay) => gameplay != null && gameplay == _camera &&
        gameplay.pixelWidth == _pipeline.Width && gameplay.pixelHeight == _pipeline.Height && gameplay.cullingMask == _pipeline.Mask;
    /// <summary>Whether <paramref name="gameplay"/> is the prepared camera object, whatever its layout; tells a layout change from a camera replacement.</summary>
    internal bool PreparedCameraObjectMatches(Camera gameplay) => gameplay != null && gameplay == _camera;
    /// <summary>Whether the prepared camera still exists (a Unity null check).</summary>
    internal bool PreparationCameraAvailable => _camera != null;
    /// <summary>
    /// Builds the staged engine's runtime (ambient layers, candidates, coverage initialization, storage, shadow topology, audit lanes and GPU resources), one slice per
    /// resume. See <see cref="PreparedHandoff.PrepareRuntime"/>.
    /// </summary>
    /// <param name="preparation">The preparation that discovered the candidates and records the phase.</param>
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
    /// <summary>
    /// Replaces the prepared gameplay camera while keeping the registry, the bounds buffers and the ownership; see <see cref="PreparedHandoff.RefreshPreparedCameraSteps"/>.
    /// </summary>
    /// <param name="gameplay">The new gameplay camera.</param>
    /// <exception cref="InvalidOperationException">The camera is not a perspective deferred camera.</exception>
    internal System.Collections.IEnumerator RefreshPreparedCameraSteps(Camera gameplay) => _handoff.RefreshPreparedCameraSteps(gameplay);
    /// <summary>Absorbs the owner mutations journaled during the handoff; see <see cref="PreparedHandoff.AbsorbPreparedMutationsSteps"/>.</summary>
    /// <param name="hooks">The handoff journal.</param>
    internal System.Collections.IEnumerator AbsorbPreparedMutationsSteps(CoverageLifecycle hooks) => _handoff.AbsorbPreparedMutationsSteps(hooks, this);
    /// <summary>Rebuilds the Perfect Culling membership and the shadow topology after a gate topology change; see <see cref="PreparedHandoff.RefreshPcMembershipSteps"/>.</summary>
    internal System.Collections.IEnumerator RefreshPcMembershipSteps() => _handoff.RefreshPcMembershipSteps();
    /// <summary>
    /// Marks the handoff as begun: partial seeding owns native flags from now on, so the engine must be synchronously disposable. A non-null journal gets this engine's
    /// handoff mutation hooks and <c>Fail</c>.
    /// </summary>
    /// <param name="hooks">The owner journal the preparation recorded, or null.</param>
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
    /// <summary>Captures every registered renderer's native baseline in the gate; see <see cref="PreparedHandoff.SnapshotRendererSteps"/>.</summary>
    internal System.Collections.IEnumerator SnapshotRendererSteps() => _handoff.SnapshotRendererSteps();
    /// <summary>Reconciles the registered slots with the seed the gate captured; see <see cref="PreparedHandoff.ReconcileSeedSteps"/>.</summary>
    /// <param name="dirtyOnly">True to reconcile only the slots marked dirty during the handoff.</param>
    internal System.Collections.IEnumerator ReconcileSeedSteps(bool dirtyOnly) => _handoff.ReconcileSeedSteps(dirtyOnly);
    /// <summary>The shadow policy's finalize steps; closes the shadow-topology phase.</summary>
    internal System.Collections.IEnumerator ShadowFinalizeSteps() => _handoff.ShadowFinalizeSteps();
    /// <summary>Hands a discovered shadows-only renderer to the shadow policy as a sibling proxy candidate; see <see cref="PreparedHandoff.CollectSiblingShadowProxy"/>.</summary>
    /// <param name="renderer">The shadows-only renderer.</param>
    internal void CollectSiblingShadowProxy(MeshRenderer renderer) => _handoff.CollectSiblingShadowProxy(renderer);
    /// <summary>
    /// Publishes the staged engine: discards any pending results (a fresh query and camera generation), commits it (attaches the camera commands and the three camera
    /// callbacks, ends the preparing phase, starts the hide warm-up) and reports the registration summary.
    /// </summary>
    /// <param name="hooks">The owner journal the preparation recorded, or null to create the coverage lifecycle here.</param>
    /// <param name="registrationMs">The prepared registration time in milliseconds, for the summary line.</param>
    /// <exception cref="InvalidOperationException">The prepared camera's layout changed, or the camera is no longer a perspective deferred camera.</exception>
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
        {
            CreateCoverageLifecycle();
        }

        _pipeline.AttachCameraCommands();
        Camera.onPreCull += PreCull;
        Camera.onPreRender += PreRender;
        Camera.onPostRender += PostRender;
        _preparing = false;
        AttachAuditPopulation(Metrics);
        Scheduler.StartWarmup(Time.realtimeSinceStartupAsDouble);
    }
    // The walker of the synchronous late walks; null while a walk runs (a nested walk allocates its own) and until the first walk.
    private PreparationWalker _lateWalker;
    private void Walk(Transform t, bool blocked)
    {
        // The walk is synchronous and its candidates are copied into the registry before it ends, so one walker (and the candidates it recycles) serves every
        // owner inspection; a full StartupPreparation per walk allocated its walker, timings and histograms for a result that needs none of them.
        var walker = _lateWalker ?? new PreparationWalker();
        _lateWalker = null;
        try
        {
            walker.AddRoot(t, blocked);
            while (!walker.Complete)
                walker.Step();
            StartupPreparation.Register(walker, this);
        }
        finally
        {
            walker.Recycle();
            _lateWalker = walker;
        }
    }
    /// <summary>Registers a completed map-only preparation's candidates and ends it. Not used by the late walk; the staged-preparation fixtures compare against it.</summary>
    private void ConsumePrepared(StartupPreparation preparation) => preparation.Consume(this);

    #endregion

    #region Coverage glue

    /// <summary>Registers a candidate the preparation discovered.</summary>
    /// <param name="candidate">The discovered candidate.</param>
    /// <param name="geometryFresh">True when the candidate's geometry was read from the renderer in the same synchronous step (see <see cref="SlotLifecycle.AddPreparedCandidate"/>).</param>
    internal void AddPreparedCandidate(RendererRegistry.Candidate candidate, bool geometryFresh = false) => Lifecycle.AddPreparedCandidate(candidate, geometryFresh);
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
        int frame = Time.frameCount;
        if (_coverageFrame != frame)
        {
            _coverageFrame = frame;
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

    #endregion

    #region Diagnostics

    /// <summary>Attaches the capture's audit population study to this engine, unless the engine is disposed.</summary>
    /// <remarks>
    /// The audit population study, the churn trace, the census and the overlay figures are extracted components; the members of this region are the engine's external
    /// names for them.
    /// </remarks>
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
    /// <summary>Whether a churn trace is armed.</summary>
    internal bool TraceActive => _consume.TraceActive;
    /// <summary>Whether the armed trace has recorded all its consumed queries.</summary>
    internal bool TraceComplete => _consume.TraceComplete;
    /// <summary>Arms a churn trace for a number of consumed queries.</summary>
    /// <param name="label">The trace's label.</param>
    /// <param name="frames">The number of consumed queries to record.</param>
    /// <returns>The status line.</returns>
    /// <exception cref="InvalidOperationException">A trace is already armed.</exception>
    internal string StartTrace(string label, int frames = 64) => _consume.StartTrace(label, frames);
    /// <summary>Exports and disarms the churn trace.</summary>
    /// <returns>The trace's summary, or "No trace" when none is armed.</returns>
    internal string ExportTrace() => _consume.ExportTrace();
    /// <summary>The overlay's per-frame input: the engine's counters, timings and ownership totals, with the result age and whether a packet is retained.</summary>
    internal OverlayHistory.Input OverlayMetrics() =>
        _statistics.OverlayInput(Registry, Ledger, GateHoldTracker, Suppression, Shadows, Consumer, _pipeline, ResultAge, _retained != null);
    /// <summary>
    /// Exports the culling census of the applied query: the frozen packet's token while frozen, otherwise the confirmation policy's admission token, so no future or
    /// in-flight query stands in for the applied pose.
    /// </summary>
    /// <returns>The census, or a message when the engine is disposed or invalid, or when no consumed query matches the token.</returns>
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
    /// <summary>Exports the mode-A census, which needs no engine.</summary>
    /// <param name="settings">The plugin settings the policy text reads.</param>
    /// <param name="host">The plugin layer; not read by the mode-A export.</param>
    /// <param name="pc">The Perfect Culling gate.</param>
    /// <param name="camera">The active FPS camera; null yields a message instead of a census.</param>
    /// <returns>The census, or a message when there is no active FPS camera.</returns>
    internal static string ExportCullingCensus(PluginSettings settings, IEngineHost host, PcGeometryGate pc, Camera camera) =>
        CullingCensus.ExportModeA(settings, pc, camera);

    #endregion

    #region Freeze and restore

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
    /// <summary>
    /// Toggles the frozen snapshot. Entering needs an applied result and a retained packet: it holds the current native flags, records the packet's frame and token,
    /// discards the packet generation and the pending hides and zeroes the prepare, consume and callback times. Leaving discards the packet generation and the pending
    /// hides, requests a reapply and holds visibility until a fresh result arrives.
    /// </summary>
    /// <returns>The status line for the overlay notice: the new state, or why the freeze was refused.</returns>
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
    // After a restore (not a reveal through the consume loop) the renderer is drawn and unowned: PC follow lanes go back to the follower.
    private void BehindHandBack(int index) => Consumer.BehindHandBack(index, _disposed, EffectiveDebugVisible);
    /// <summary>
    /// Restores every native state the engine applied; runs on every exit, failure and cancellation path. The order is fixed: it releases the disabled LOD groups
    /// (<see cref="EngineCore.BeginRestoreAll"/>), unfreezes (discarding the pending results), forgets the applied result, then restores the owned slots through
    /// <see cref="EngineCore.FinishRestoreAll"/>.
    /// </summary>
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
    private ConsumeContext Context() => new(EffectiveDebugVisible, _optic.Live, Frozen, _disposed, _invalid, _host.Mode, Guards.Generation);
    private static double MillisecondsSince(long start) => (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;

    #endregion

    #region Live setting sync

    private bool RefreshConfirmationPolicy(int phases, int cycle, int required)
    {
        // Only a different set of native jitter positions invalidates proof. EFT doubles the
        // per-position repeat count while an optic is live: same positions, longer cycle, so the
        // stricter requirement applies to new admissions without restoring existing ownership.
        bool changed = Confirmation.PolicyChanged(phases, cycle, required, out bool positions);
        if (changed && _host.EngineLive && DiagnosticAvailable)
        {
            ReportDiagnostic("RefreshConfirmationPolicy " + (positions ? "restore" : "retain") + ": phases=" + Confirmation.NativeJitterPhases + "->" + phases +
                " cycle=" + Confirmation.NativeJitterCycleFrames + "->" + cycle + " required=" + Confirmation.EffectiveConfirmationQueries + "->" + required + " owned=" + Ledger.OwnedCount);
        }

        Confirmation.AcceptPolicy(phases, cycle, required);
        if (!positions)
            return true;
        Consumer.RestoreAllApplied();
        DiscardPendingResults();
        Rejection = "jitter confirmation changed";
        return false;
    }
    /// <summary>
    /// The controller's per-update sync. Unless disposed it refreshes the retained-detail and light state against the prepared camera; when the <c>FlipDepthY</c> setting
    /// changed it restores everything, discards the pending results and waits for a fresh one.
    /// </summary>
    internal void SyncDepthMapping()
    {
        if (!_disposed)
        {
            double now = Time.realtimeSinceStartupAsDouble;
            _pc.Retained.CheckRetainedCamera(_camera);
            _pc.Retained.UpdateRetainedDetails(now);
            _pc.Lights.CheckLightCamera(_camera);
            _pc.Lights.UpdateLightEligibility(now);
            _pc.Analytics.CheckAnalyticCamera(_camera);
            _pc.Analytics.UpdateAnalyticEligibility(now);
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

    #endregion

    #region Camera callback routing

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
            // While the optic (own TAA, shared statics) is live the FPS policy is held. A policy is still adopted once if none was ever observed: an optic
            // live from activation otherwise left the requirement at zero (one-sample admission, jitter cycle uncovered) and lanes churned every frame.
            // The optic only lengthens the cycle over the same positions, so the seed is at least as strict as the FPS policy.
            if ((!_optic.Live || !Confirmation.PolicyObserved) &&
                !RefreshConfirmationPolicy(JitterConfirmation.NativePhases(), JitterConfirmation.NativeCycleFrames(), JitterConfirmation.RequiredFor(_settings)))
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

    #endregion

    #region Failure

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

    #endregion

    #region Disposal

    /// <summary>
    /// Disposes the engine, idempotently, in a fixed order: ends the audit population study, marks it disposed, releases the disabled LOD groups, restores every owned
    /// slot (when the handoff began or the engine is no longer preparing), unbinds the gate's hold observer, disposes the coverage lifecycle, unsubscribes the camera
    /// callbacks and detaches the camera commands (same condition), clears the commands, detaches the optic commands, waits for busy readbacks and releases the optic
    /// and the pipeline. Only mode and scene teardown blocks: no steady-state waits or image readbacks.
    /// </summary>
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
        CoverageClassifier.ResetCaches();
    }

    #endregion
}
