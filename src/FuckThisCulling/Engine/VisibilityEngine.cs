using System;
using System.Collections.Generic;
using System.Diagnostics;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine : IDisposable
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
                ReportOwnedDiagnostic, () => TraceActive, () => Count, () => Registry.Capacity, () => _host.Mode == TestMode.D, CensusQueryMatrix));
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
        _pipeline.AllocateBounds(capacity);
        yield return null;
        _pipeline.AllocateAxes(capacity);
        yield return null;
        _pipeline.AllocateHeldMask();
        yield return null;
        _pipeline.AllocateInfo();
        yield return null;
        _pipeline.AllocateChangeScan(capacity);
        yield return null;
        var ring = _pipeline.AllocateRingSteps();
        while (ring.MoveNext())
            yield return null;
        var hierarchy = _pipeline.PrepareCameraHierarchySteps();
        while (hierarchy.MoveNext())
            yield return null;
        _pipeline.CheckHierarchyCapacity();
        _pipeline.ResolveKernels();
        yield return null;
        _pipeline.CreateTiming();
        _pipeline.CreateCommands();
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
            _pipeline.WaitBusyReadbacks();
            _pipeline.DetachCameraCommands();
        }
        // Loading/handoff has never dispatched queries or attached camera commands.
        _camera = gameplay;
        _pipeline.SetLayout(gameplay.pixelWidth, gameplay.pixelHeight, gameplay.cullingMask);
        _pipeline.ResetActorMaskForCamera();
        Boxes.RefreshDetailOutputSize(_pipeline.DetailDisplaySize());
        _pipeline.ResetHierarchy();
        var work = _pipeline.PrepareCameraHierarchySteps();
        while (work.MoveNext())
            yield return null;
        _pipeline.CheckHierarchyCapacity();
        _pipeline.CreateTiming();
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
            _pipeline.AttachCameraCommands();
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
            _coverageLifecycle = new CoverageLifecycle(BeforeOwnerMutation, AfterOwnerMutation, Fail);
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
    private string Stale(QuerySlot slot, Camera current)
    {
        var sample = SampleOf(slot);
        return Consumer.Stale(in sample, current, Guards.Generation, _pipeline.Width, _pipeline.Height, _pipeline.Mask);
    }
    private QuerySlot _retained;
    // The consumer gets a copy of the values it reads, never the pipeline's ring slot.
    private RetainedSample SampleOf(QuerySlot slot) =>
        new RetainedSample(slot.token, slot.frame, slot.generation, slot.position, slot.rotation, slot.projection, slot.queryProjection, Guards.Invalidated(slot.index), _pipeline.Words, _pipeline.CompactWords);
    private ConsumeContext Context() => new ConsumeContext(EffectiveDebugVisible, _optic.Live, Frozen, _disposed, _invalid, _host.Mode, Guards.Generation);
    private Action<int> _traceLane;
    private void TraceRetainedLane(int index)
    {
        if (QuerySlot.TryPacketRaw(_retained, index, out int raw))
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
        if (_disposed || _settings.FlipDepthY.Value == _pipeline.DepthMapping)
            return;
        if (_host.EngineLive && DiagnosticAvailable)
            ReportDiagnostic("SyncDepthMapping restore: flipY=" + _pipeline.DepthMapping + "->" + _settings.FlipDepthY.Value + " owned=" + Ledger.OwnedCount);
        _pipeline.DepthMapping = _settings.FlipDepthY.Value;
        RestoreAll();
        DiscardPendingResults();
        Rejection = "depth Y mapping changed; awaiting fresh result";
    }
    private void OtherCamera(Camera c)
    {
        if (_pipeline.PrepareOpticCamera(c))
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
            _optic.ReportOtherCameraRestore(c, count);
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
                    " generation=" + Guards.Generation + "/" + _retained.generation + " owned=" + Ledger.OwnedCount);
        }
        var consumer = Consumer;
        var ctx = Context();
        bool opticHold = _optic.OpticHoldActive && !_retained.opticMerged;
        if (consumer.BeginRetained(reason, _retained.token, opticHold, in ctx, ref Rejection) != ResultConsumer.Outcome.Decode)
            return;
        Guards.Validate(_retained.index, _retained.data);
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
        _optic.ObserveOpticLive();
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
            _pipeline.SyncDecalPolicy();
            Consumer.SyncBehindSetting(EffectiveDebugVisible);
            // SSAA changes the shared native cycle for TAA/DLSS/FSR and render scale.
            // A new jitter position set restarts proof; a repeat-count change does not.
            // While the optic (own TAA, shared statics) is live the FPS policy is held.
            if (!_optic.Live && !RefreshConfirmationPolicy(JitterConfirmation.NativePhases(), JitterConfirmation.NativeCycleFrames(), JitterConfirmation.RequiredFor(_settings)))
                return;
            _retained = _pipeline.TakeNewest(_retained, Consumer.LastConsumedToken, metrics);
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
            OverlayPrepareMs += PrepareMs;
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
        OverlayCallbackMs += CallbackMs;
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
