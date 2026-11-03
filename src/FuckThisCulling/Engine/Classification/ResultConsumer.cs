using System;
using System.Diagnostics;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

/// <summary>
/// The consumer of the GPU's classification result: it decodes the changed lanes of a retained packet through the delta cache, moves each lane through
/// the proof state (desired, waiting, admitted, queued, owned) and runs the end-of-pump sequence that turns the queue into hides.
/// </summary>
/// <remarks>
/// <para>
/// Owns the per-consume state: the signed apply queue, the last consumed token, the applied and hold-new-occlusion flags, the packet-chain decode token,
/// the age-expiry frame and the phase timings and counters the benchmark and the overlay read. Everything per-slot lives in the L1 tables; this
/// component writes them only through their owners (<see cref="ConfirmationPolicy"/>, <see cref="HideScheduler"/>, <see cref="RendererSuppression"/>,
/// <see cref="BehindHides"/>, <see cref="PcFollowLanes"/>, <see cref="DisabledLodController"/>).
/// </para>
/// <para>
/// The packet slot, the freeze and the failure flags are engine-root state. The engine copies what a consume reads into a <see cref="RetainedSample"/>
/// and a <see cref="ConsumeContext"/> and orchestrates the slot-specific steps between <see cref="BeginRetained"/> and <see cref="DecodeRetained"/>.
/// One operation is still engine-owned and reaches the consumer as a constructor-supplied delegate, the only edge into the engine: <c>restoreAll</c>
/// (it spans the freeze and the packet generation, which stay with the engine root). The slot lifecycle revalidates a dequeued slot's geometry and
/// mirrors the frustum counts; it is a direct reference. Main thread only.
/// </para>
/// </remarks>
internal sealed class ResultConsumer
{
    #region Construction

    private readonly PluginSettings _settings;
    // Null when the engine runs without a PC gate: no uncertain follower exists.
    private readonly PcGeometryGate _gate;
    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    private readonly CandidateTable _candidates;
    private readonly HideQueue _hideQueue;
    private readonly SuppressionLedger _ledger;
    private readonly AuditLanes _auditLanes;
    private readonly TinyHoleStability _tinyHole;
    private readonly DisabledLodController _disabledLods;
    private readonly GateHoldTracker _gateHoldTracker;
    private readonly ShadowProxyController _shadows;
    private readonly PcFollowLanes _pcFollow;
    private readonly RendererSuppression _suppression;
    private readonly BehindHides _behind;
    private readonly HideScheduler _scheduler;
    private readonly ConfirmationPolicy _confirmation;
    // Revalidates a dequeued dynamic slot's geometry (refreshing it, or retiring it when it became a player part) and mirrors the frustum counts.
    private readonly SlotLifecycle _lifecycle;
    // Full restore: it spans the engine root's freeze and packet generation. Replaced when those leave the engine root.
    private readonly Action _restoreAll;
    // Created late by the staged engine; null until AttachDeltaCache.
    private VisibilityDeltaCache _deltaCache;

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

    /// <summary>Creates the consumer with no per-slot storage; <see cref="Allocate"/> sizes the apply queue.</summary>
    /// <param name="settings">The plugin settings; the stale thresholds, the hide budget and the confirmation requirement are read live.</param>
    /// <param name="gate">The Perfect Culling gate; null when the engine has none.</param>
    /// <param name="registry">The slot registry.</param>
    /// <param name="boxes">The query boxes whose validity gates a changed lane.</param>
    /// <param name="candidates">The proof table.</param>
    /// <param name="hideQueue">The pending-hide queue and retry set (read only).</param>
    /// <param name="ledger">The suppression ledger (read only).</param>
    /// <param name="auditLanes">The audit lanes, synced after each lane's classification.</param>
    /// <param name="tinyHoleStability">The view-change detector the delta cache's tiny-hole filter follows.</param>
    /// <param name="disabledLods">The LODGroup disable state machine.</param>
    /// <param name="gateHoldTracker">The gate-hold observer whose catch-up replay ends the pump.</param>
    /// <param name="shadows">The shadow policy a follower transition consults.</param>
    /// <param name="pcFollow">The uncertain-follow lanes.</param>
    /// <param name="suppression">The one writer of renderer flags for Hi-Z hides.</param>
    /// <param name="behind">The off-screen behind hides.</param>
    /// <param name="scheduler">The hide scheduler.</param>
    /// <param name="confirmation">The admission policy.</param>
    /// <param name="lifecycle">The slot lifecycle: it validates a dequeued slot's geometry and mirrors the frustum counts.</param>
    /// <param name="restoreAll">The engine's full restore.</param>
    internal ResultConsumer(PluginSettings settings, PcGeometryGate gate, RendererRegistry registry, QueryBoxes boxes, CandidateTable candidates,
        HideQueue hideQueue, SuppressionLedger ledger, AuditLanes auditLanes, TinyHoleStability tinyHoleStability, DisabledLodController disabledLods,
        GateHoldTracker gateHoldTracker, ShadowProxyController shadows, PcFollowLanes pcFollow, RendererSuppression suppression, BehindHides behind,
        HideScheduler scheduler, ConfirmationPolicy confirmation, SlotLifecycle lifecycle, Action restoreAll)
    {
        _settings = settings;
        _gate = gate;
        _registry = registry;
        _boxes = boxes;
        _candidates = candidates;
        _hideQueue = hideQueue;
        _ledger = ledger;
        _auditLanes = auditLanes;
        _tinyHole = tinyHoleStability;
        _disabledLods = disabledLods;
        _gateHoldTracker = gateHoldTracker;
        _shadows = shadows;
        _pcFollow = pcFollow;
        _suppression = suppression;
        _behind = behind;
        _scheduler = scheduler;
        _confirmation = confirmation;
        _lifecycle = lifecycle;
        _restoreAll = restoreAll;
    }

    /// <summary>Sizes the apply queue to the slot capacity.</summary>
    /// <param name="capacity">The registry capacity.</param>
    internal void Allocate(int capacity) => _applyQueue = new int[capacity];

    /// <summary>Binds the delta cache the engine creates when the staged preparation allocates it.</summary>
    /// <param name="cache">The delta cache.</param>
    internal void AttachDeltaCache(VisibilityDeltaCache cache) => _deltaCache = cache;

    /// <summary>Marks the delta cache's lanes as configured: the staged engine configured them while it built the boxes, so the first consume skips the lazy pass.</summary>
    internal void MarkClassificationReady() => _classificationCacheReady = true;

    #endregion

    #region State

    // Signed slot indices (-slot - 1) of the lanes a consume restores after its classification loop.
    private int[] _applyQueue;
    private int _lastConsumed = -1;
    private bool _applied;
    private bool _holdNewOcclusion;
    // The token of the last packet the delta cache decoded; a consecutive token may take the GPU change-mask chain.
    private int _lastDecodedToken = -1;
    private int _expiryFrame = -1;
    private bool _classificationCacheReady;
    private Camera _lastOtherCamera;

    /// <summary>Whether the last consume applied a result: a consume of the same token pumps instead of decoding again.</summary>
    internal bool Applied => _applied;

    /// <summary>Whether new occlusion is held: the current result may reveal geometry but never admit or apply a hide.</summary>
    internal bool HoldNewOcclusion => _holdNewOcclusion;

    /// <summary>The token of the last consumed packet, or -1 when none counts.</summary>
    internal int LastConsumedToken => _lastConsumed;

    /// <summary>Holds new occlusion until a fresh result arrives (the decal policy changed, or no packet has arrived yet).</summary>
    internal void HoldUntilFreshResult() => _holdNewOcclusion = true;

    /// <summary>Forgets that a result was applied. A full restore does so: the next consume must decode again.</summary>
    internal void ClearApplied() => _applied = false;

    /// <summary>Forgets the decoded and consumed tokens and the applied result: the packets they referred to were discarded with their generation.</summary>
    internal void ResetPacketState()
    {
        _lastDecodedToken = -1;
        _lastConsumed = -1;
        _applied = false;
    }

    #endregion

    #region Timings and counters

    /// <summary>Time spent decoding, classifying and confirming in the last consume, in milliseconds.</summary>
    internal double DecodeMs { get; private set; }

    /// <summary>Time spent restoring and hiding in the last consume, in milliseconds.</summary>
    internal double ApplyMs { get; private set; }

    /// <summary>Decode phase: confirmation policy, TinyHole preparation and cache set-up.</summary>
    internal double DecodeSetupMs { get; private set; }

    /// <summary>Decode phase: the packed-word scan.</summary>
    internal double PackedScanMs { get; private set; }

    /// <summary>Decode phase: the changed-lane classification loop.</summary>
    internal double ClassificationMs { get; private set; }

    /// <summary>The confirmation drain.</summary>
    internal double ConfirmationMs { get; private set; }

    /// <summary>The armed trace's lane observation.</summary>
    internal double DiagnosticDecodeMs { get; private set; }

    /// <summary>Restores: the consume's apply queue, the age expiry and full restores.</summary>
    internal double RestoreMs { get; private set; }

    /// <summary>The hide pump, net of restores.</summary>
    internal double HideApplyMs { get; private set; }

    /// <summary>Changed lanes that passed the registry and box filter.</summary>
    internal int ActionableRenderers { get; private set; }

    /// <summary>Packed words the cache scanned.</summary>
    internal int ScannedWords { get; private set; }

    /// <summary>Changed lanes before the action filter.</summary>
    internal int ChangedRenderers { get; private set; }

    /// <summary>Words the cache examined for changes.</summary>
    internal int DecodedWords { get; private set; }

    /// <summary>Retries the consume made (kept for the benchmark's column).</summary>
    internal int ExternalRetries { get; private set; }

    /// <summary>The scan mode of the last decode (-1 when none ran).</summary>
    internal int ScanPath { get; private set; }

    /// <summary>Words the last decode examined only because a forced revisit was pending.</summary>
    internal int ScanForcedWords { get; private set; }

    /// <summary>Words the last decode examined only to repair CPU-guarded lanes.</summary>
    internal int ScanRepairWords { get; private set; }

    /// <summary>Hides plus restores of the last consume.</summary>
    internal int ApplyOperations { get; private set; }

    /// <summary>Hide transitions of the last consume.</summary>
    internal int LastNewHides { get; private set; }

    /// <summary>Restore transitions of the last consume.</summary>
    internal int LastNewRestores { get; private set; }

    /// <summary>Packets consumed as fresh evidence.</summary>
    internal long Accepted { get; private set; }

    /// <summary>Packets consumed while new occlusion was held, or rejected as stale.</summary>
    internal long Rejected { get; private set; }

    /// <summary>Packets held to a stale pose that still revealed geometry.</summary>
    internal long IncrementalPoseResults { get; private set; }

    /// <summary>Owned slots the age expiry restored.</summary>
    internal long StaleExpiryRestores { get; private set; }

    /// <summary>Packets the optic hold made reveal-only.</summary>
    internal long OpticHoldConsumes { get; private set; }

    /// <summary>Chained GPU change-mask decodes.</summary>
    internal long GpuMaskQueries { get; private set; }

    /// <summary>Camera translation, in metres, between the packet's source pose and the current pose.</summary>
    internal float SourceTranslation { get; private set; }

    /// <summary>Camera rotation, in degrees, between the packet's source pose and the current pose.</summary>
    internal float SourceRotation { get; private set; }

    /// <summary>The largest projection-matrix difference between the packet's source and the current camera, excluding the jitter terms.</summary>
    internal float SourceProjectionDelta { get; private set; }

    /// <summary>Gameplay-camera callbacks.</summary>
    internal long GameplayCallbacks { get; private set; }

    /// <summary>Other-camera callbacks.</summary>
    internal long OtherCallbacks { get; private set; }

    /// <summary>Other-camera callbacks that restored the owned set.</summary>
    internal long OtherRestorations { get; private set; }

    /// <summary>Renderers those other-camera restorations returned.</summary>
    internal long OtherRestoredRenderers { get; private set; }

    /// <summary>Duration of the last other-camera restoration.</summary>
    internal double OtherRestoreMs { get; private set; }

    /// <summary>Name of the last other camera seen.</summary>
    internal string OtherCameraName { get; private set; } = "none";

    /// <summary>Zeroes the phase timings and the per-consume decode counters.</summary>
    internal void ClearPhases()
    {
        DecodeSetupMs = PackedScanMs = ClassificationMs = ConfirmationMs = DiagnosticDecodeMs = RestoreMs = HideApplyMs = 0;
        ActionableRenderers = ScannedWords = 0;
        ScanPath = -1;
        ScanForcedWords = ScanRepairWords = 0;
    }

    /// <summary>Starts a gameplay-camera callback: counts it and clears the per-consume timings and counters.</summary>
    internal void BeginGameplayCallback()
    {
        GameplayCallbacks++;
        ClearPhases();
        DecodeMs = ApplyMs = 0;
        ApplyOperations = ChangedRenderers = DecodedWords = ExternalRetries = 0;
        _confirmation.ResetVisits();
        _scheduler.ResetDisabledChecks();
    }

    /// <summary>Clears every consume timing and counter the freeze reports as zero.</summary>
    internal void ResetForFreeze()
    {
        DecodeMs = ApplyMs = 0;
        ApplyOperations = LastNewHides = LastNewRestores = ChangedRenderers = DecodedWords = ExternalRetries = 0;
        ClearPhases();
    }

    /// <summary>Records the hide and restore transitions since the consume began.</summary>
    /// <param name="beforeHides">The hide transition total when the consume began.</param>
    /// <param name="beforeRestores">The restore transition total when the consume began.</param>
    internal void RecordTransitions(long beforeHides, long beforeRestores)
    {
        LastNewHides = (int)(_suppression.HideTransitions - beforeHides);
        LastNewRestores = (int)(_suppression.RestoreTransitions - beforeRestores);
        ApplyOperations = LastNewHides + LastNewRestores;
    }

    #endregion

    #region Retained result

    /// <summary>Where a retained-result consume continues after <see cref="BeginRetained"/>.</summary>
    internal enum Outcome : byte
    {
        /// <summary>The result was stale: the owned set was restored and nothing more runs.</summary>
        Held,

        /// <summary>The same result was already applied: only the suppression pump ran.</summary>
        Pumped,

        /// <summary>A fresh result: the engine validates the packet, then calls <see cref="DecodeRetained"/>.</summary>
        Decode
    }

    /// <summary>
    /// Whether a stale reason is one a moving camera produces: such a result may still reveal geometry, so it is decoded (reveal-only) instead of
    /// rejected.
    /// </summary>
    /// <param name="reason">The stale reason; empty when the result is current.</param>
    internal static bool IncrementalPoseReason(string reason) =>
        reason == "translation/cut" || reason == "rotation/cut" || reason == "projection" || reason == "projection jitter" || reason == "age";

    /// <summary>
    /// Compares the retained packet's source with the current camera. Records the source deltas for the benchmark and returns the first reason the
    /// result is stale, or an empty string.
    /// </summary>
    /// <param name="sample">The retained packet.</param>
    /// <param name="current">The gameplay camera.</param>
    /// <param name="generation">The engine's current packet generation.</param>
    /// <param name="width">The pixel width the engine was prepared for.</param>
    /// <param name="height">The pixel height the engine was prepared for.</param>
    /// <param name="mask">The culling mask the engine was prepared for.</param>
    internal string Stale(in RetainedSample sample, Camera current, int generation, int width, int height, int mask)
    {
        SourceTranslation = Vector3.Distance(sample.Position, current.transform.position);
        SourceRotation = Quaternion.Angle(sample.Rotation, current.transform.rotation);
        SourceProjectionDelta = 0;
        var p = current.projectionMatrix;
        var source = sample.Projection;
        for (int i = 0; i < 16; i++)
            if (i != 8 && i != 9)
                SourceProjectionDelta = Math.Max(SourceProjectionDelta, Math.Abs(p[i] - source[i]));
        if (sample.Generation != generation)
            return "generation";
        if (current.pixelWidth != width || current.pixelHeight != height || current.cullingMask != mask || current.orthographic)
            return "camera layout";
        if (Time.frameCount - sample.Frame > _settings.MaxAge.Value)
            return "age";
        if (SourceTranslation > _settings.MotionDistance.Value)
            return "translation/cut";
        if (SourceRotation > _settings.MotionAngle.Value)
            return "rotation/cut";
        for (int i = 0; i < 16; i++)
            if (i != 8 && i != 9 && Math.Abs(p[i] - source[i]) > 1e-4)
                return "projection";
        if (Math.Abs(p.m02 - source.m02) > 8f / width || Math.Abs(p.m12 - source.m12) > 8f / height)
            return "projection jitter";
        return "";
    }

    /// <summary>
    /// First half of a retained-result consume: decides what the result may do. A stale result restores the owned set; an age-stale one first expires
    /// held visibility; a result already applied only pumps. The engine continues with <see cref="DecodeRetained"/> for <see cref="Outcome.Decode"/>.
    /// </summary>
    /// <param name="reason">The stale reason from <see cref="Stale"/>; empty when the result is current.</param>
    /// <param name="token">The packet's token.</param>
    /// <param name="opticHold">Whether the optic hold makes this packet reveal-only (it is unmerged and the optic is live or just exited).</param>
    /// <param name="ctx">The engine-root values.</param>
    /// <param name="rejection">The engine's rejection text; written at the positions the engine wrote it.</param>
    internal Outcome BeginRetained(string reason, int token, bool opticHold, in ConsumeContext ctx, ref string rejection)
    {
        ClearPhases();
        DecodeMs = ApplyMs = 0;
        _holdNewOcclusion = reason != "";
        if (_holdNewOcclusion && !IncrementalPoseReason(reason))
        {
            if (_lastConsumed != token)
            {
                Rejected++;
                _lastConsumed = token;
                ObserveFullQueryConsume(false);
            }
            rejection = reason;
            RestoreAllApplied();
            _confirmation.RequestReconfirm();
            return Outcome.Held;
        }
        if (reason == "age")
            ExpireHeldVisibility(in ctx);
        rejection = reason == "" ? "none" : reason;
        _holdNewOcclusion |= opticHold;
        if (opticHold)
        {
            OpticHoldConsumes++;
            Metrics?.Add(RuntimeMetrics.Counter.OpticHoldConsumes);
        }
        if (_lastConsumed == token && _applied)
        {
            PumpSuppression(in ctx);
            DecodeMs = ConfirmationMs;
            ApplyMs = RestoreMs + HideApplyMs;
            return Outcome.Pumped;
        }
        if (_lastConsumed != token)
        {
            if (_holdNewOcclusion)
            {
                Rejected++;
                if (reason != "")
                    IncrementalPoseResults++;
            }
            else
                Accepted++;
            _lastConsumed = token;
        }
        return Outcome.Decode;
    }

    /// <summary>Second half of a retained-result consume, after the engine validated the packet: decodes it and applies the result.</summary>
    /// <param name="data">The packet's words.</param>
    /// <param name="sample">The retained packet.</param>
    /// <param name="ctx">The engine-root values.</param>
    /// <param name="traceLane">Observes a lane's raw packet state during an armed trace; null otherwise.</param>
    internal void DecodeRetained(uint[] data, in RetainedSample sample, in ConsumeContext ctx, Action<int> traceLane)
    {
        // An older moving-camera sample may reveal geometry, but cannot
        // admit or apply a new hide. Existing suppression, packed states,
        // queues and proof history survive normal walking and turning.
        double priorRestore = RestoreMs;
        ConsumeData(data, in sample, in ctx, traceLane);
        RestoreMs += priorRestore;
        ApplyMs += priorRestore;
        _applied = true;
    }

    private bool ObserveFullQueryConsume(bool valid)
    {
        Metrics?.Add(RuntimeMetrics.Counter.FullQueryConsumes);
        return valid;
    }

    // Restores the owned slots the age expiry may release this frame (bounded by the hide budget), newest first, and remembers them for the pump's re-queue.
    private void ExpireHeldVisibility(in ConsumeContext ctx)
    {
        if (_expiryFrame == Time.frameCount)
            return;
        _expiryFrame = Time.frameCount;
        long start = Stopwatch.GetTimestamp();
        int count = Math.Min(_ledger.OwnedCount, _settings.HideBudget.Value);
        _confirmation.BeginExpiry(count);
        for (int i = 0; i < count; i++)
        {
            int index = _ledger.OwnedAt(_ledger.OwnedCount - 1);
            bool behind = _ledger.IsBehindHide(index);
            _suppression.Restore(index);
            _confirmation.RecordExpired(index);
            StaleExpiryRestores++;
            if (behind)
                BehindRequeueOrHandBack(index, in ctx);
        }
        double elapsed = MillisecondsSince(start);
        RestoreMs += elapsed;
        Metrics?.Duration(RuntimeMetrics.Counter.RestoreMs, elapsed);
        Metrics?.Add(RuntimeMetrics.Counter.RestoreCalls);
    }

    #endregion

    #region Decode

    /// <summary>
    /// Decodes a packet: synchronizes the delta cache, walks the changed lanes through the proof state, drains the confirmations, restores the lanes
    /// that left proof and runs the suppression pump.
    /// </summary>
    /// <param name="data">The packet's words.</param>
    /// <param name="sample">The retained packet; default when there is none.</param>
    /// <param name="ctx">The engine-root values.</param>
    /// <param name="traceLane">Observes a lane's raw packet state during an armed trace; null otherwise.</param>
    internal void ConsumeData(uint[] data, in RetainedSample sample, in ConsumeContext ctx, Action<int> traceLane)
    {
        bool debugVisible = ctx.DebugVisible;
        Metrics?.ObserveFrame(Time.frameCount);
        long beforeHides = _suppression.HideTransitions;
        long beforeRestores = _suppression.RestoreTransitions;
        long start = Stopwatch.GetTimestamp();
        ClearPhases();
        if (_confirmation.ClassificationInvalid)
            _confirmation.ResetClassification();
        SyncBehindSetting(debugVisible);
        EnsureClassificationCache();
        bool freshSample = !sample.Present || _confirmation.AdmissionToken != sample.Token;
        bool validSample = freshSample && !_holdNewOcclusion;
        _confirmation.SetValidSample(validSample);
        bool completedObservation = freshSample && ObserveFullQueryConsume(validSample);
        // The optic renders with its own TAA through the same postprocessing statics; keep the
        // FPS camera's confirmation policy while it is live instead of adopting optic values.
        if (!ctx.OpticLive)
            _confirmation.SetEffectiveConfirmationQueries(Math.Max(1, JitterConfirmation.RequiredFor(_settings)));
        _confirmation.ResetVisits();
        var candidates = _candidates;
        var hideQueue = _hideQueue;
        _confirmation.ReconfirmDesired();
        // Tokens identify accepted samples; gaps never count as additional evidence.
        if (freshSample)
            _confirmation.SetAdmissionToken(sample.Present ? sample.Token : -1);
        if (!sample.Present)
            _tinyHole.Prepare(_deltaCache, ctx.Mode, debugVisible);
        else
            _tinyHole.Prepare(_deltaCache, ctx.Mode, debugVisible, sample.Position, sample.Rotation, in sample.QueryProjection);
        DecodeSetupMs = MillisecondsSince(start);
        long phaseStart = Stopwatch.GetTimestamp();
        UpdateVisibilityCache(data, in sample);
        _lifecycle.CopyFrustumCounts();
        PackedScanMs = MillisecondsSince(phaseStart);
        ChangedRenderers = _deltaCache.RawChangedCount;
        ActionableRenderers = 0;
        ScannedWords = _deltaCache.ScannedWords;
        DecodedWords = _deltaCache.ExaminedWords;
        ExternalRetries = 0;
        int count = 0;
        phaseStart = Stopwatch.GetTimestamp();
        // Detailed reasons are observed only during an explicitly armed trace.
        if (traceLane != null)
            for (int i = 0; i < _registry.Count; i++)
                if (_boxes.Valid(i) == 1)
                    traceLane(i);
        DiagnosticDecodeMs = MillisecondsSince(phaseStart);
        phaseStart = Stopwatch.GetTimestamp();
        PcFollowBeginConsume(debugVisible);
        var boxes = _boxes;
        var ledger = _ledger;
        for (int change = 0; change < _deltaCache.ChangedCount; change++)
        {
            int i = _deltaCache.ChangedIndices[change];
            if (i >= _registry.Count || boxes.Valid(i) != 1)
                continue;
            ActionableRenderers++;
            byte state = _deltaCache.CurrentStates[change];
            candidates.SetLastState(i, state);
            if (_pcFollow.IsFollow(i) && !debugVisible)
                PcFollowTransition(i, state);
            bool behindFar = false;
            bool revealBehind = false;
            if (_behind.Active)
            {
                bool behindHold = state == 3 && _deltaCache.IsBehindHold(i);
                behindFar = behindHold && _deltaCache.IsBehindFar(i);
                if (ledger.IsBehindHide(i))
                {
                    if (state == 1)
                        _suppression.ConvertBehindToProven(i);
                    else
                        revealBehind = !behindHold;
                }
            }
            if (state == 1)
            {
                _confirmation.AddDesired(i);
                if (ledger.IsOwned(i))
                {
                    candidates.SetAdmitted(i, true);
                    _confirmation.RemoveWaiting(i);
                }
                else if (!candidates.IsAdmitted(i))
                    _confirmation.AddWaiting(i);
                else
                    _scheduler.QueueHide(i);
            }
            else if (state == 3 && ledger.IsOwned(i) && !revealBehind)
            {
                // A forced metadata revisit must preserve the same held
                // ownership invariant as a filtered outside transition.
                // A behind hide stays out of desired/admitted/held state: it has no occlusion proof.
                if (!ledger.IsBehindHide(i))
                {
                    _confirmation.AddDesired(i);
                    candidates.SetAdmitted(i, true);
                    _confirmation.RemoveWaiting(i);
                    _scheduler.CancelHide(i);
                    _scheduler.RemoveRetry(i);
                }
            }
            else
            {
                if (hideQueue.IsPending(i))
                    _scheduler.CancelHide(i);
                if (candidates.IsDesired(i))
                    _confirmation.RemoveDesired(i);
                if (hideQueue.IsRetry(i))
                    _scheduler.RemoveRetry(i);
                if (candidates.IsWaiting(i))
                    _confirmation.RemoveWaiting(i);
                candidates.SetOccludedSamples(i, 0);
                candidates.SetAdmitted(i, false);
                // Leaving the query frustum is not evidence of visibility.
                // Keep an existing hide until a visible/uncertain result;
                // cancel future hides and admission for offscreen candidates.
                // A behind hide is the exception: it reveals as soon as its lane is no longer behind.
                if (ledger.IsOwned(i) && (state != 3 || revealBehind))
                    _applyQueue[count++] = -i - 1;
            }
            if (_behind.Active)
                _behind.Observe(i, state, behindFar, data, ctx.Generation);
            _auditLanes.Sync(i);
        }
        ClassificationMs = MillisecondsSince(phaseStart);
        var metrics = Metrics;
        if (metrics != null)
        {
            metrics.Duration(RuntimeMetrics.Counter.SetupMs, DecodeSetupMs);
            metrics.Duration(RuntimeMetrics.Counter.ScanMs, PackedScanMs);
            metrics.Duration(RuntimeMetrics.Counter.ClassificationMs, ClassificationMs);
            metrics.Duration(RuntimeMetrics.Counter.DiagnosticDecodeMs, DiagnosticDecodeMs);
            metrics.Add(RuntimeMetrics.Counter.ActionableChanges, ActionableRenderers);
        }
        metrics?.Add(RuntimeMetrics.Counter.SetupCalls);
        metrics?.Add(RuntimeMetrics.Counter.ScanCalls);
        metrics?.Add(RuntimeMetrics.Counter.ClassificationCalls);
        metrics?.Add(RuntimeMetrics.Counter.DiagnosticDecodeCalls);
        if (completedObservation)
            candidates.AdvanceConfirmationClock();
        DrainTimedConfirmations();
        DecodeMs = MillisecondsSince(start);
        start = Stopwatch.GetTimestamp();
        metrics?.Duration(RuntimeMetrics.Counter.DecodeMs, DecodeMs);
        metrics?.Add(RuntimeMetrics.Counter.DecodeCalls);
        for (int i = 0; i < count; i++)
        {
            int restored = -_applyQueue[i] - 1;
            _suppression.Restore(restored);
            if (!debugVisible)
                PcFollowAfterRestore(restored);
        }
        RestoreMs = MillisecondsSince(start);
        Metrics?.Duration(RuntimeMetrics.Counter.RestoreMs, RestoreMs);
        Metrics?.Add(RuntimeMetrics.Counter.RestoreCalls);
        ApplyTimedSuppression(in ctx);
        ApplyMs = MillisecondsSince(start);
        RecordTransitions(beforeHides, beforeRestores);
    }

    // The GPU word mask is the only change detection. Update(data) is its internal resync step, taken for the first packet, a token gap
    // (the mask was built against a packet the CPU never consumed) and a dense mask (UpdateGpuMask falls back itself).
    private void UpdateVisibilityCache(uint[] data, in RetainedSample sample)
    {
        if (sample.Present)
            foreach (int index in sample.InvalidatedEntries)
                _deltaCache.MarkGpuRepair(index);
        // A packet that does not carry this engine's mask layout (Read validates the length) is scanned in full.
        bool chain = sample.Present && _lastDecodedToken >= 0 && data.Length == sample.Words && data[sample.CompactWords] == (uint)_lastDecodedToken;
        bool used = false;
        if (chain)
            used = _deltaCache.UpdateGpuMask(data, sample.CompactWords + 1);
        else
            _deltaCache.Update(data);
        if (used)
            GpuMaskQueries++;
        var metrics = Metrics;
        if (metrics != null && sample.Present && _lastDecodedToken >= 0 && sample.Token - _lastDecodedToken > 1)
        {
            metrics.Add(RuntimeMetrics.Counter.DecoderTokenGapEvents);
            metrics.Add(RuntimeMetrics.Counter.DecoderSkippedTokens, sample.Token - _lastDecodedToken - 1);
        }
        if (metrics != null)
            metrics.Add(!chain
                ? (_lastDecodedToken < 0 ? RuntimeMetrics.Counter.ScanInitialFallback : RuntimeMetrics.Counter.ScanTokenGapFallback)
                : used ? RuntimeMetrics.Counter.ScanGpuSparse
                : _deltaCache.LastScanMode == 3 ? RuntimeMetrics.Counter.ScanDenseFallback
                : RuntimeMetrics.Counter.ScanInitialFallback);
        ScanPath = _deltaCache.LastScanMode;
        ScanForcedWords = _deltaCache.LastForcedWords;
        ScanRepairWords = _deltaCache.LastRepairWords;
        _deltaCache.AdvanceGpuRepairs();
        if (sample.Present)
            _lastDecodedToken = sample.Token;
    }

    private void EnsureClassificationCache()
    {
        if (_classificationCacheReady)
            return;
        // Constructor configures this during its existing bounds walk.
        // Uninitialized isolated fixtures initialize once on first consume.
        for (int i = 0; i < _registry.Count; i++)
        {
            _deltaCache.Configure(i, _registry.Kind(i), _boxes.Valid(i) == 1);
            _pcFollow.Sync(i, _deltaCache);
            _behind.SyncLane(i, _deltaCache);
            _deltaCache.SetOwned(i, _ledger.IsOwned(i));
        }
        _deltaCache.EnableActionFiltering();
        _classificationCacheReady = true;
        _lifecycle.CopyFrustumCounts();
    }

    #endregion

    #region Pump

    /// <summary>Runs the suppression pump for a result that was already decoded: the confirmation drain (unless held) and the hide pump.</summary>
    private void PumpSuppression(in ConsumeContext ctx)
    {
        if (!ctx.DebugVisible && !_holdNewOcclusion)
            DrainTimedConfirmations();
        ApplyTimedSuppression(in ctx);
    }

    // The end-of-pump sequence: the pending-hide queue, the behind queue, the gate-hold catch-up and the LOD disables.
    private void PumpSuppressionOnly(in ConsumeContext ctx)
    {
        if (ctx.DebugVisible)
        {
            RestoreAllMeasured();
            return;
        }
        if (_holdNewOcclusion)
            return;
        _confirmation.RequeueDesired(_registry.Count);
        BeginSuppressionBudget();
        _scheduler.BeginPump();
        _scheduler.RunRetryPass();
        // Stale, invalid or externally disabled entries cost a visit but not the apply budget, so the queue drains fast to real hides.
        while (_scheduler.TryDequeue(out int index, out bool valid))
        {
            if (valid && _lifecycle.ValidatePendingGeometry(index))
                _scheduler.ApplyHide(index);
            else
                Metrics?.Add(RuntimeMetrics.Counter.HideInvalidDequeued);
        }
        if (_behind.QueuedCount > 0 && !ctx.OpticLive)
            ApplyBehindHides(in ctx);
        StepDisabledLodCatchup(in ctx);
        ApplyDisabledLods(in ctx);
    }

    private void BeginSuppressionBudget()
    {
        if (!_scheduler.BeginFrame())
            return;
        _confirmation.BeginFrame();
        _behind.BeginFrame();
    }

    private void DrainConfirmations()
    {
        if (_holdNewOcclusion)
            return;
        BeginSuppressionBudget();
        _confirmation.Drain(_scheduler.EffectiveHideBudget);
    }

    private void DrainTimedConfirmations()
    {
        long start = Stopwatch.GetTimestamp();
        DrainConfirmations();
        double elapsed = MillisecondsSince(start);
        ConfirmationMs += elapsed;
        Metrics?.Duration(RuntimeMetrics.Counter.ConfirmationMs, elapsed);
        Metrics?.Add(RuntimeMetrics.Counter.ConfirmationCalls);
    }

    private void ApplyTimedSuppression(in ConsumeContext ctx)
    {
        double before = RestoreMs;
        long start = Stopwatch.GetTimestamp();
        PumpSuppressionOnly(in ctx);
        double elapsed = Math.Max(0, MillisecondsSince(start) - (RestoreMs - before));
        HideApplyMs += elapsed;
        Metrics?.Duration(RuntimeMetrics.Counter.HideApplyMs, elapsed);
        Metrics?.Add(RuntimeMetrics.Counter.HideApplyCalls);
    }

    private void RestoreAllMeasured()
    {
        long start = Stopwatch.GetTimestamp();
        _restoreAll();
        double elapsed = MillisecondsSince(start);
        RestoreMs += elapsed;
        Metrics?.Duration(RuntimeMetrics.Counter.RestoreMs, elapsed);
        Metrics?.Add(RuntimeMetrics.Counter.RestoreCalls);
    }

    /// <summary>Restores everything the engine owns, timed into <see cref="RestoreMs"/>, and reports that time as the whole apply phase.</summary>
    internal void RestoreAllApplied()
    {
        RestoreAllMeasured();
        ApplyMs = RestoreMs;
    }

    // Slow queue pump, after the normal hide pump. The caller has already excluded debug-visible and hold-new-occlusion consumes.
    private void ApplyBehindHides(in ConsumeContext ctx)
    {
        if (!_behind.Active || _behind.QueuedCount == 0 || ctx.Frozen || ctx.Disposed || ctx.Invalid)
            return;
        BeginSuppressionBudget();
        _behind.BeginPump();
        while (_behind.TryDequeue(_deltaCache, ctx.Generation, out int index, out bool valid))
        {
            if (!valid || !_lifecycle.ValidatePendingGeometry(index))
                continue;
            // A drawn uncertain follower is released first (single owner); Hide then uses the ordinary PC-detail flavour.
            // Hide's own preconditions are checked beforehand so a release is never followed by a refusal.
            var r = _registry.Renderer(index);
            bool released = false;
            if (_gate != null && _pcFollow.IsFollow(index) && r.enabled && !r.forceRenderingOff && (_registry.GameObject(index) ?? r.gameObject).activeInHierarchy)
            {
                released = _gate.Retained.TryReleaseDrawnFollower(r);
                if (released)
                    _behind.RecordFollowerTakeover();
            }
            // Hide with the behind flavour sets it before the held mask syncs, so the held-glimpse bit never covers a hide without occlusion proof;
            // a stale metric session reports "age unknown" instead of a bogus queue age.
            _hideQueue.ClearMetricSession(index);
            if (!_suppression.Hide(index, HideKind.Behind))
            {
                if (released)
                    BehindHandBack(index, ctx.Disposed, ctx.DebugVisible);
                continue;
            }
            _behind.RecordApplied();
        }
    }

    // The catch-up replay of gate hides lives in GateHoldTracker; a disposed engine never runs it.
    private void StepDisabledLodCatchup(in ConsumeContext ctx)
    {
        if (ctx.Disposed)
            return;
        _gateHoldTracker.StepCatchup();
    }

    private void ApplyDisabledLods(in ConsumeContext ctx)
    {
        if (DisabledLodApplyBlocked(in ctx))
            return;
        _disabledLods.Apply();
    }

    /// <summary>Whether a LOD disable must not run now: debug-visible, new occlusion held, frozen, disposed or failed. The census reports it as "apply-guard".</summary>
    /// <param name="ctx">The engine-root values.</param>
    internal bool DisabledLodApplyBlocked(in ConsumeContext ctx) => ctx.DebugVisible || _holdNewOcclusion || ctx.Frozen || ctx.Disposed || ctx.Invalid;

    #endregion

    #region Behind and follow lanes

    /// <summary>
    /// Called every consume. Turning the setting off reveals every behind hide immediately; turning it on flags and revisits every eligible lane.
    /// </summary>
    /// <param name="debugVisible">Whether the visible-debug overlay is on (no follower hand-back then).</param>
    internal void SyncBehindSetting(bool debugVisible)
    {
        if (!_behind.SyncSetting())
            return;
        bool want = _behind.Active;
        _deltaCache?.SetBehindTracking(want);
        if (!want)
        {
            bool follow = !debugVisible;
            while (_suppression.RevealNextBehind(out int index))
                if (follow)
                    PcFollowAfterRestore(index);
            _behind.Clear();
        }
        if (_deltaCache != null && _classificationCacheReady)
            for (int i = 0; i < _registry.Count; i++)
                _behind.SyncLane(i, _deltaCache);
    }

    // An entry that was a behind hide and has just been restored without proof loss (age expiry) goes back to its queue while its
    // lane still reports far-behind; otherwise the renderer is drawn and unowned and PC follow lanes go back to the follower.
    private void BehindRequeueOrHandBack(int index, in ConsumeContext ctx)
    {
        _behind.Requeue(index, _deltaCache, ctx.Generation);
        if (!_behind.IsQueued(index))
            BehindHandBack(index, ctx.Disposed, ctx.DebugVisible);
    }

    /// <summary>
    /// After a restore (not a reveal through the consume loop) the renderer is drawn and unowned: PC follow lanes go back to the follower.
    /// </summary>
    /// <param name="index">The restored slot.</param>
    /// <param name="disposed">Whether the engine was disposed.</param>
    /// <param name="debugVisible">Whether the visible-debug overlay is on.</param>
    internal void BehindHandBack(int index, bool disposed, bool debugVisible)
    {
        if (_gate != null && !disposed && !debugVisible)
            PcFollowAfterRestore(index);
    }

    private void PcFollowBeginConsume(bool debugVisible)
    {
        _pcFollow.BeginConsume();
        while (_pcFollow.TryTakeOverflow(_deltaCache, debugVisible, out int index, out byte state))
        {
            if (_boxes.Valid(index) != 1)
                continue;
            PcFollowTransition(index, state);
        }
    }

    private void PcFollowTransition(int index, byte state)
    {
        var r = _registry.Renderer(index);
        if (r == null || _gate == null)
            return;
        if (state == 1)
        {
            // A follower-hidden detail is already hidden: adopt that hide (no new hide, no reveal-rehide);
            // a drawn one leaves the follow and takes the ordinary confirmed-hide path.
            if (!_ledger.IsOwned(index))
            {
                _pcFollow.BeginFollowerClaim();
                try
                {
                    _suppression.SeedStartupVisibility(index);
                }
                finally
                {
                    _pcFollow.EndFollowerClaim();
                }
            }
            _pcFollow.EndUncertain(r);
            return;
        }
        if (state == 0)
        {
            _pcFollow.EndUncertain(r);
            return;
        }
        // Held outside (state 3) stays held; an owned state-2 entry is restored first and followed right after.
        if (_ledger.IsOwned(index))
            return;
        // Promotion/retirement/proxy changes since the lane was configured end eligibility immediately.
        if (!_pcFollow.IsEligible(index))
            return;
        // PreserveShadows keeps hidden casters' shadows; the follower's enabled=false would drop them.
        if (_shadows.PreserveEntryShadows(index) && r.shadowCastingMode != ShadowCastingMode.Off)
            return;
        _pcFollow.Follow(index, r);
    }

    private void PcFollowAfterRestore(int index)
    {
        if (_gate == null || index < 0 || index >= _registry.Count)
            return;
        if (!_pcFollow.IsFollow(index) || _ledger.IsOwned(index))
            return;
        // Raw 3 is reachable only after a behind-hide reveal (ordinary restores never leave a lane in state 3).
        byte state = _deltaCache.GetRawState(index);
        if (state == 2 || state == 3)
            PcFollowTransition(index, state);
    }

    #endregion

    #region Other cameras

    /// <summary>
    /// Starts an other-camera callback: counts it and decides whether the owned set must be restored for it. The engine continues with its own restore
    /// and <see cref="RecordOtherRestoration"/>/<see cref="EndOtherCamera"/> when this returns a count.
    /// </summary>
    /// <param name="c">The camera about to render.</param>
    /// <param name="inclusiveStart">The metrics timestamp of the callback's start.</param>
    /// <returns>The number of owned slots to restore, or -1 when the camera needs no restoration (not a game camera, nothing owned, or its mask excludes the eligible layers).</returns>
    internal int BeginOtherCamera(Camera c, long inclusiveStart)
    {
        var metrics = Metrics;
        OtherCallbacks++;
        if (_lastOtherCamera != c)
        {
            _lastOtherCamera = c;
            OtherCameraName = c.name;
        }
        // Record other-camera restoration separately. An unrelated callback
        // must never overwrite the gameplay consumer's measured duration.
        if (c.cameraType != CameraType.Game)
        {
            metrics?.Add(RuntimeMetrics.Counter.OtherNonGame);
            if (metrics != null)
                metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs, inclusiveStart);
            return -1;
        }
        if (_ledger.OwnedCount == 0)
        {
            metrics?.Add(RuntimeMetrics.Counter.OtherNoOwned);
            if (metrics != null)
                metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs, inclusiveStart);
            return -1;
        }
        if ((c.cullingMask & _registry.EligibleLayerMask) == 0)
        {
            metrics?.Add(RuntimeMetrics.Counter.OtherMaskExcluded);
            if (metrics != null)
                metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs, inclusiveStart);
            return -1;
        }
        return _ledger.OwnedCount;
    }

    /// <summary>Counts an other-camera restoration the engine performed.</summary>
    /// <param name="count">The owned slots that were restored.</param>
    internal void RecordOtherRestoration(int count)
    {
        OtherRestorations++;
        OtherRestoredRenderers += count;
    }

    /// <summary>Ends an other-camera restoration, whether it succeeded or failed: records its duration and closes the callback's metrics.</summary>
    /// <param name="start">The stopwatch timestamp taken before the restoration.</param>
    /// <param name="inclusiveStart">The metrics timestamp of the callback's start.</param>
    /// <returns>The restoration's duration in milliseconds.</returns>
    internal double EndOtherCamera(long start, long inclusiveStart)
    {
        OtherRestoreMs = MillisecondsSince(start);
        var metrics = Metrics;
        if (metrics != null)
        {
            metrics.Duration(RuntimeMetrics.Counter.OtherRestoreMs, OtherRestoreMs);
            metrics.Add(RuntimeMetrics.Counter.OtherRestoreCalls);
            metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs, inclusiveStart);
        }
        return OtherRestoreMs;
    }

    #endregion

    private static double MillisecondsSince(long start) => (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
}
