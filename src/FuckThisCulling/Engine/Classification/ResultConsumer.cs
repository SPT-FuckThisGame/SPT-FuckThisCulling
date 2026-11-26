using System;
using System.Diagnostics;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The consumer of the GPU's classification result: it decodes the changed lanes of a retained packet through the delta cache, moves each lane through
/// the proof state (desired, waiting, admitted, queued, owned) and runs the end-of-pump sequence that turns the queue into hides.
/// </summary>
/// <remarks>
/// <para>
/// Owns the consume's flow state: the last consumed token, the applied and hold-new-occlusion flags and the order of a consume. The work is split by
/// responsibility into <see cref="PacketDecoder"/> (the delta-cache scan and the packet-chain token), <see cref="LaneClassifier"/> (the changed-lane loop and
/// the apply queue), <see cref="BehindFollowLanes"/> (follow lanes and the behind queue), <see cref="SuppressionPump"/> (the end-of-pump sequence) and
/// <see cref="RestoreTriggers"/> (stale results, the age expiry and other cameras); the phase timings and counters live in <see cref="ConsumeStatistics"/>.
/// Everything per-slot lives in the L1 tables; this component writes them only through their owners (<see cref="ConfirmationPolicy"/>,
/// <see cref="HideScheduler"/>, <see cref="RendererSuppression"/>, <see cref="BehindHides"/>, <see cref="PcFollowLanes"/>, <see cref="DisabledLodController"/>).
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
    private readonly CandidateTable _candidates;
    private readonly TinyHoleStability _tinyHole;
    private readonly RendererSuppression _suppression;
    private readonly HideScheduler _scheduler;
    private readonly ConfirmationPolicy _confirmation;
    private readonly ConsumeStatistics _stats;
    private readonly PacketDecoder _decoder;
    private readonly LaneClassifier _lanes;
    private readonly BehindFollowLanes _follow;
    private readonly SuppressionPump _pump;
    private readonly RestoreTriggers _triggers;
    // Created late by the staged engine; null until AttachDeltaCache.
    private VisibilityDeltaCache _deltaCache;

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

    /// <summary>Creates the consumer and its parts with no per-slot storage; <see cref="Allocate"/> sizes the apply queue.</summary>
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
    /// <param name="shadowSweep">The preserved-shadow sweep the end-of-pump sequence steps.</param>
    /// <param name="behind">The off-screen behind hides.</param>
    /// <param name="scheduler">The hide scheduler.</param>
    /// <param name="confirmation">The admission policy.</param>
    /// <param name="lifecycle">The slot lifecycle: it validates a dequeued slot's geometry and mirrors the frustum counts.</param>
    /// <param name="restoreAll">The engine's full restore.</param>
    internal ResultConsumer(PluginSettings settings, PcGeometryGate gate, RendererRegistry registry, QueryBoxes boxes, CandidateTable candidates,
        HideQueue hideQueue, SuppressionLedger ledger, AuditLanes auditLanes, TinyHoleStability tinyHoleStability, DisabledLodController disabledLods,
        GateHoldTracker gateHoldTracker, ShadowProxyController shadows, PcFollowLanes pcFollow, RendererSuppression suppression, PreservedShadowSweep shadowSweep, BehindHides behind,
        HideScheduler scheduler, ConfirmationPolicy confirmation, SlotLifecycle lifecycle, Action restoreAll)
    {
        _settings = settings;
        _candidates = candidates;
        _tinyHole = tinyHoleStability;
        _suppression = suppression;
        _scheduler = scheduler;
        _confirmation = confirmation;
        _stats = new ConsumeStatistics();
        _follow = new BehindFollowLanes(gate, registry, boxes, ledger, hideQueue, lifecycle, suppression, pcFollow, shadows, behind);
        _decoder = new PacketDecoder(registry, boxes, ledger, pcFollow, behind, suppression, lifecycle, _follow, _stats);
        _lanes = new LaneClassifier(registry, boxes, candidates, hideQueue, ledger, auditLanes, pcFollow, suppression, behind, scheduler, confirmation, _follow, _stats);
        _pump = new SuppressionPump(registry, scheduler, confirmation, behind, lifecycle, disabledLods, gateHoldTracker, _follow, shadowSweep, _stats, restoreAll);
        _triggers = new RestoreTriggers(settings, registry, ledger, suppression, confirmation, _follow, _stats);
    }

    /// <summary>Sizes the apply queue to the slot capacity.</summary>
    /// <param name="capacity">The registry capacity.</param>
    internal void Allocate(int capacity) => _lanes.Allocate(capacity);

    /// <summary>Binds the delta cache the engine creates when the staged preparation allocates it.</summary>
    /// <param name="cache">The delta cache.</param>
    internal void AttachDeltaCache(VisibilityDeltaCache cache)
    {
        _deltaCache = cache;
        _follow.AttachDeltaCache(cache);
        _decoder.AttachDeltaCache(cache);
        _lanes.AttachDeltaCache(cache);
    }

    /// <summary>Marks the delta cache's lanes as configured: the staged engine configured them while it built the boxes, so the first consume skips the lazy pass.</summary>
    internal void MarkClassificationReady() => _decoder.MarkClassificationReady();

    #endregion

    #region State

    private int _lastConsumed = -1;
    private bool _applied;
    private bool _holdNewOcclusion;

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
        _decoder.ForgetDecodedToken();
        _lastConsumed = -1;
        _applied = false;
    }

    #endregion

    #region Timings and counters

    // The timings and counters live in ConsumeStatistics; the engine root, the benchmark and the overlay read them here under their names.

    /// <summary>Time spent decoding, classifying and confirming in the last consume, in milliseconds.</summary>
    internal double DecodeMs => _stats.DecodeMs;

    /// <summary>Time spent restoring and hiding in the last consume, in milliseconds.</summary>
    internal double ApplyMs => _stats.ApplyMs;

    /// <summary>Decode phase: confirmation policy, TinyHole preparation and cache set-up.</summary>
    internal double DecodeSetupMs => _stats.DecodeSetupMs;

    /// <summary>Decode phase: the packed-word scan.</summary>
    internal double PackedScanMs => _stats.PackedScanMs;

    /// <summary>Decode phase: the changed-lane classification loop.</summary>
    internal double ClassificationMs => _stats.ClassificationMs;

    /// <summary>The confirmation drain.</summary>
    internal double ConfirmationMs => _stats.ConfirmationMs;

    /// <summary>The armed trace's lane observation.</summary>
    internal double DiagnosticDecodeMs => _stats.DiagnosticDecodeMs;

    /// <summary>Restores: the consume's apply queue, the age expiry and full restores.</summary>
    internal double RestoreMs => _stats.RestoreMs;

    /// <summary>The hide pump, net of restores.</summary>
    internal double HideApplyMs => _stats.HideApplyMs;

    /// <summary>Changed lanes that passed the registry and box filter.</summary>
    internal int ActionableRenderers => _stats.ActionableRenderers;

    /// <summary>Packed words the cache scanned.</summary>
    internal int ScannedWords => _stats.ScannedWords;

    /// <summary>Changed lanes before the action filter.</summary>
    internal int ChangedRenderers => _stats.ChangedRenderers;

    /// <summary>Words the cache examined for changes.</summary>
    internal int DecodedWords => _stats.DecodedWords;

    /// <summary>Retries the consume made (kept for the benchmark's column).</summary>
    internal int ExternalRetries => _stats.ExternalRetries;

    /// <summary>The scan mode of the last decode (-1 when none ran).</summary>
    internal int ScanPath => _stats.ScanPath;

    /// <summary>Words the last decode examined only because a forced revisit was pending.</summary>
    internal int ScanForcedWords => _stats.ScanForcedWords;

    /// <summary>Words the last decode examined only to repair CPU-guarded lanes.</summary>
    internal int ScanRepairWords => _stats.ScanRepairWords;

    /// <summary>Hides plus restores of the last consume.</summary>
    internal int ApplyOperations => _stats.ApplyOperations;

    /// <summary>Hide transitions of the last consume.</summary>
    internal int LastNewHides => _stats.LastNewHides;

    /// <summary>Restore transitions of the last consume.</summary>
    internal int LastNewRestores => _stats.LastNewRestores;

    /// <summary>Packets consumed as fresh evidence.</summary>
    internal long Accepted => _stats.Accepted;

    /// <summary>Packets consumed while new occlusion was held, or rejected as stale.</summary>
    internal long Rejected => _stats.Rejected;

    /// <summary>Packets held to a stale pose that still revealed geometry.</summary>
    internal long IncrementalPoseResults => _stats.IncrementalPoseResults;

    /// <summary>Owned slots the age expiry restored.</summary>
    internal long StaleExpiryRestores => _stats.StaleExpiryRestores;

    /// <summary>Packets the optic hold made reveal-only.</summary>
    internal long OpticHoldConsumes => _stats.OpticHoldConsumes;

    /// <summary>Chained GPU change-mask decodes.</summary>
    internal long GpuMaskQueries => _stats.GpuMaskQueries;

    /// <summary>Camera translation, in metres, between the packet's source pose and the current pose.</summary>
    internal float SourceTranslation => _stats.SourceTranslation;

    /// <summary>Camera rotation, in degrees, between the packet's source pose and the current pose.</summary>
    internal float SourceRotation => _stats.SourceRotation;

    /// <summary>The largest projection-matrix difference between the packet's source and the current camera, excluding the jitter terms.</summary>
    internal float SourceProjectionDelta => _stats.SourceProjectionDelta;

    /// <summary>Gameplay-camera callbacks.</summary>
    internal long GameplayCallbacks => _stats.GameplayCallbacks;

    /// <summary>Other-camera callbacks.</summary>
    internal long OtherCallbacks => _stats.OtherCallbacks;

    /// <summary>Other-camera callbacks that restored the owned set.</summary>
    internal long OtherRestorations => _stats.OtherRestorations;

    /// <summary>Renderers those other-camera restorations returned.</summary>
    internal long OtherRestoredRenderers => _stats.OtherRestoredRenderers;

    /// <summary>Duration of the last other-camera restoration.</summary>
    internal double OtherRestoreMs => _stats.OtherRestoreMs;

    /// <summary>Name of the last other camera seen.</summary>
    internal string OtherCameraName => _stats.OtherCameraName;

    /// <summary>Zeroes the phase timings and the per-consume decode counters.</summary>
    internal void ClearPhases() => _stats.ClearPhases();

    /// <summary>Starts a gameplay-camera callback: counts it and clears the per-consume timings and counters.</summary>
    internal void BeginGameplayCallback()
    {
        _stats.BeginGameplayCallback();
        _confirmation.ResetVisits();
        _scheduler.ResetDisabledChecks();
    }

    /// <summary>Clears every consume timing and counter the freeze reports as zero.</summary>
    internal void ResetForFreeze() => _stats.ResetForFreeze();

    /// <summary>Records the hide and restore transitions since the consume began.</summary>
    /// <param name="beforeHides">The hide transition total when the consume began.</param>
    /// <param name="beforeRestores">The restore transition total when the consume began.</param>
    internal void RecordTransitions(long beforeHides, long beforeRestores) =>
        _stats.RecordTransitions((int)(_suppression.HideTransitions - beforeHides), (int)(_suppression.RestoreTransitions - beforeRestores));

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
        reason is "translation/cut" or "rotation/cut" or "projection" or "projection jitter" or "age";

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
    internal string Stale(in RetainedSample sample, Camera current, int generation, int width, int height, int mask) =>
        _triggers.Stale(in sample, current, generation, width, height, mask);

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
        _stats.BeginResult();
        _holdNewOcclusion = reason != "";
        if (_holdNewOcclusion && !IncrementalPoseReason(reason))
        {
            if (_lastConsumed != token)
            {
                _stats.CountRejected();
                _lastConsumed = token;
                ObserveFullQueryConsume(false);
            }
            rejection = reason;
            RestoreAllApplied();
            _confirmation.RequestReconfirm();
            return Outcome.Held;
        }
        if (reason == "age")
            _triggers.ExpireHeldVisibility(in ctx);
        rejection = reason == "" ? "none" : reason;
        _holdNewOcclusion |= opticHold;
        if (opticHold)
        {
            _stats.CountOpticHold();
            Metrics?.Add(RuntimeMetrics.Counter.OpticHoldConsumes);
        }
        if (_lastConsumed == token && _applied)
        {
            PumpSuppression(in ctx);
            _stats.CompletePumped();
            return Outcome.Pumped;
        }
        if (_lastConsumed != token)
        {
            if (_holdNewOcclusion)
            {
                _stats.CountRejected();
                if (reason != "")
                    _stats.CountIncrementalPose();
            }
            else
            {
                _stats.CountAccepted();
            }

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
        double priorRestore = _stats.RestoreMs;
        ConsumeData(data, in sample, in ctx, traceLane);
        _stats.AddRestore(priorRestore);
        _stats.AddApply(priorRestore);
        _applied = true;
    }

    private bool ObserveFullQueryConsume(bool valid)
    {
        Metrics?.Add(RuntimeMetrics.Counter.FullQueryConsumes);
        return valid;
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
        _stats.ClearPhases();
        if (_confirmation.ClassificationInvalid)
            _confirmation.ResetClassification();
        _decoder.SyncBehindSetting(debugVisible);
        _decoder.EnsureClassificationCache();
        bool freshSample = !sample.Present || _confirmation.AdmissionToken != sample.Token;
        bool validSample = freshSample && !_holdNewOcclusion;
        _confirmation.SetValidSample(validSample);
        bool completedObservation = freshSample && ObserveFullQueryConsume(validSample);
        // The optic renders with its own TAA through the same postprocessing statics; keep the
        // FPS camera's confirmation policy while it is live instead of adopting optic values.
        if (!ctx.OpticLive)
            _confirmation.SetEffectiveConfirmationQueries(Math.Max(1, JitterConfirmation.RequiredFor(_settings)));
        _confirmation.ResetVisits();
        _confirmation.ReconfirmDesired();
        // Tokens identify accepted samples; gaps never count as additional evidence.
        if (freshSample)
            _confirmation.SetAdmissionToken(sample.Present ? sample.Token : -1);
        if (!sample.Present)
            _tinyHole.Prepare(_deltaCache, ctx.Mode, debugVisible);
        else
            _tinyHole.Prepare(_deltaCache, ctx.Mode, debugVisible, sample.Position, sample.Rotation, in sample.QueryProjection);
        _stats.SetDecodeSetup(ConsumeStatistics.MillisecondsSince(start));
        long phaseStart = Stopwatch.GetTimestamp();
        _decoder.Scan(data, in sample);
        _stats.SetPackedScan(ConsumeStatistics.MillisecondsSince(phaseStart));
        _decoder.PublishCounts();
        phaseStart = Stopwatch.GetTimestamp();
        _decoder.ObserveLanes(traceLane);
        _stats.SetDiagnosticDecode(ConsumeStatistics.MillisecondsSince(phaseStart));
        phaseStart = Stopwatch.GetTimestamp();
        _follow.BeginConsume(debugVisible);
        int count = _lanes.Classify(data, debugVisible, ctx.Generation);
        _stats.SetClassification(ConsumeStatistics.MillisecondsSince(phaseStart));
        var metrics = Metrics;
        if (metrics != null)
        {
            metrics.Duration(RuntimeMetrics.Counter.SetupMs, _stats.DecodeSetupMs);
            metrics.Duration(RuntimeMetrics.Counter.ScanMs, _stats.PackedScanMs);
            metrics.Duration(RuntimeMetrics.Counter.ClassificationMs, _stats.ClassificationMs);
            metrics.Duration(RuntimeMetrics.Counter.DiagnosticDecodeMs, _stats.DiagnosticDecodeMs);
            metrics.Add(RuntimeMetrics.Counter.ActionableChanges, _stats.ActionableRenderers);
        }
        metrics?.Add(RuntimeMetrics.Counter.SetupCalls);
        metrics?.Add(RuntimeMetrics.Counter.ScanCalls);
        metrics?.Add(RuntimeMetrics.Counter.ClassificationCalls);
        metrics?.Add(RuntimeMetrics.Counter.DiagnosticDecodeCalls);
        if (completedObservation)
            _candidates.AdvanceConfirmationClock();
        _pump.DrainTimedConfirmations(_holdNewOcclusion);
        _stats.SetDecode(ConsumeStatistics.MillisecondsSince(start));
        start = Stopwatch.GetTimestamp();
        metrics?.Duration(RuntimeMetrics.Counter.DecodeMs, _stats.DecodeMs);
        metrics?.Add(RuntimeMetrics.Counter.DecodeCalls);
        _lanes.RestoreQueued(count, debugVisible);
        _stats.SetRestore(ConsumeStatistics.MillisecondsSince(start));
        Metrics?.Duration(RuntimeMetrics.Counter.RestoreMs, _stats.RestoreMs);
        Metrics?.Add(RuntimeMetrics.Counter.RestoreCalls);
        _pump.ApplyTimedSuppression(in ctx, _holdNewOcclusion);
        _stats.SetApply(ConsumeStatistics.MillisecondsSince(start));
        RecordTransitions(beforeHides, beforeRestores);
    }

    #endregion

    #region Pump, behind and cameras

    /// <summary>Runs the suppression pump for a result that was already decoded: the confirmation drain (unless held) and the hide pump.</summary>
    /// <param name="ctx">The engine-root values.</param>
    internal void PumpSuppression(in ConsumeContext ctx) => _pump.PumpSuppression(in ctx, _holdNewOcclusion);

    /// <summary>Restores everything the engine owns, timed into <see cref="RestoreMs"/>, and reports that time as the whole apply phase.</summary>
    internal void RestoreAllApplied() => _pump.RestoreAllApplied();

    /// <summary>Whether a LOD disable must not run now: debug-visible, new occlusion held, frozen, disposed or failed. The census reports it as "apply-guard".</summary>
    /// <param name="ctx">The engine-root values.</param>
    internal bool DisabledLodApplyBlocked(in ConsumeContext ctx) => _pump.DisabledLodApplyBlocked(in ctx, _holdNewOcclusion);

    /// <summary>
    /// Called every consume. Turning the setting off reveals every behind hide immediately; turning it on flags and revisits every eligible lane.
    /// </summary>
    /// <param name="debugVisible">Whether the visible-debug overlay is on (no follower hand-back then).</param>
    internal void SyncBehindSetting(bool debugVisible) => _decoder.SyncBehindSetting(debugVisible);

    /// <summary>
    /// After a restore (not a reveal through the consume loop) the renderer is drawn and unowned: PC follow lanes go back to the follower.
    /// </summary>
    /// <param name="index">The restored slot.</param>
    /// <param name="disposed">Whether the engine was disposed.</param>
    /// <param name="debugVisible">Whether the visible-debug overlay is on.</param>
    internal void BehindHandBack(int index, bool disposed, bool debugVisible) => _follow.HandBack(index, disposed, debugVisible);

    /// <summary>
    /// Starts an other-camera callback: counts it and decides whether the owned set must be restored for it. The engine continues with its own restore
    /// and <see cref="RecordOtherRestoration"/>/<see cref="EndOtherCamera"/> when this returns a count.
    /// </summary>
    /// <param name="c">The camera about to render.</param>
    /// <param name="inclusiveStart">The metrics timestamp of the callback's start.</param>
    /// <returns>The number of owned slots to restore, or -1 when the camera needs no restoration (not a game camera, nothing owned, or its mask excludes the eligible layers).</returns>
    internal int BeginOtherCamera(Camera c, long inclusiveStart) => _triggers.BeginOtherCamera(c, inclusiveStart);

    /// <summary>Counts an other-camera restoration the engine performed.</summary>
    /// <param name="count">The owned slots that were restored.</param>
    internal void RecordOtherRestoration(int count) => _triggers.RecordOtherRestoration(count);

    /// <summary>Ends an other-camera restoration, whether it succeeded or failed: records its duration and closes the callback's metrics.</summary>
    /// <param name="start">The stopwatch timestamp taken before the restoration.</param>
    /// <param name="inclusiveStart">The metrics timestamp of the callback's start.</param>
    /// <returns>The restoration's duration in milliseconds.</returns>
    internal double EndOtherCamera(long start, long inclusiveStart) => _triggers.EndOtherCamera(start, inclusiveStart);

    #endregion
}
