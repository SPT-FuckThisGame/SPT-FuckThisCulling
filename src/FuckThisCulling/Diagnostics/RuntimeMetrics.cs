using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Comfort.Common;
using EFT;
using FuckThisCulling.Engine;
using UnityEngine;
using UnityEngine.SceneManagement;
using static FuckThisCulling.Diagnostics.DiagnosticFormat;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// One explicit measurement capture: interval counters, phase timings, provenance, audit lane, reason and outcome conservation and camera attribution.
/// All storage and profiler recorders belong to the capture. No renderer metadata lookup in hooks.
/// </summary>
/// <remarks>
/// The capture is the one owner of its parts, each in this folder: <see cref="CounterLedger"/>, <see cref="SampleRows"/>, <see cref="ProfilerRecorderSet"/>,
/// <see cref="CallbackThreadTracker"/>, <see cref="CameraEventLog"/> and <see cref="AuditCapture"/>. Counter updates (<see cref="Add"/>, <see cref="Duration"/>,
/// <see cref="Elapsed"/>) are atomic; sampling, boundary calls and <see cref="Stop"/> belong to the capture's main thread. A callback on any other thread is
/// counted as <see cref="Counter.ThreadMismatch"/>, which invalidates aggregation for the whole capture. Output is never overwritten: the constructor refuses existing files.
/// </remarks>
internal sealed class RuntimeMetrics : IDisposable
{
    #region Counter catalogue

    /// <summary>
    /// The cumulative counters of a capture. Declaration order is the persisted CSV column order (one <c>delta&lt;Name&gt;</c> column each, <see cref="Counter.Count"/> excluded)
    /// and the totals sidecar order: never reorder or renumber. Names ending <c>Ms</c> accumulate nanoseconds and export milliseconds; every other counter is an
    /// event, frame, byte or sample sum. Nested spans are not additive.
    /// </summary>
    /// <remarks>
    /// <see cref="CounterLedger"/> relies on the contiguous run <c>EligibilityRetired</c> through <c>CoverageMovable</c> having the same order and length as the
    /// <c>BackgroundAuditEligibilityRetired</c> through <c>BackgroundAuditCoverageMovable</c> run: the background-audit counters are the growth of those reason totals over one audit batch.
    /// </remarks>
    internal enum Counter
    {
        /// <summary>Time of the PreRender prepare step that builds and submits the next query.</summary>
        PrepareMs,
        /// <summary>Prepare steps that passed every entry guard; the Prepare* rejection counters cover the rest.</summary>
        PrepareCalls,
        /// <summary>Time of the gameplay camera's PreCull result consume, including coverage, decode and apply.</summary>
        ConsumeMs,
        /// <summary>Gameplay-camera consume steps, including early returns (frozen, coverage invalid).</summary>
        ConsumeCalls,
        /// <summary>Time spent in GPU readback completion callbacks.</summary>
        CallbackMs,
        /// <summary>GPU readback completion callbacks.</summary>
        CallbackCalls,
        /// <summary>Time copying completed readback data into its query slot.</summary>
        CopyMs,
        /// <summary>Readback copies into a query slot.</summary>
        CopyCalls,
        /// <summary>Bytes copied by readback copies (four bytes per element).</summary>
        CopyBytes,
        /// <summary>Inclusive time of other-camera PreCull handling; includes <see cref="OtherRestoreMs"/>.</summary>
        OtherCameraMs,
        /// <summary>Other-camera PreCull handlings begun.</summary>
        OtherCameraCalls,
        /// <summary>Time of restores performed for other cameras.</summary>
        OtherRestoreMs,
        /// <summary>Restores performed for other cameras.</summary>
        OtherRestoreCalls,
        /// <summary>Time of packet decode; includes setup, scan, classification, confirmation and diagnostic decode.</summary>
        DecodeMs,
        /// <summary>Packet decodes.</summary>
        DecodeCalls,
        /// <summary>Time of the decode setup phase.</summary>
        SetupMs,
        /// <summary>Decode setup phases run.</summary>
        SetupCalls,
        /// <summary>Time of the decode scan phase.</summary>
        ScanMs,
        /// <summary>Decode scan phases run.</summary>
        ScanCalls,
        /// <summary>Time of the classification phase.</summary>
        ClassificationMs,
        /// <summary>Classification phases run.</summary>
        ClassificationCalls,
        /// <summary>Time of the confirmation phase.</summary>
        ConfirmationMs,
        /// <summary>Confirmation phases run.</summary>
        ConfirmationCalls,
        /// <summary>Time of the diagnostic decode phase.</summary>
        DiagnosticDecodeMs,
        /// <summary>Diagnostic decode phases run.</summary>
        DiagnosticDecodeCalls,
        /// <summary>Time of restores of owned renderers (restore triggers, consume-time restores and the suppression pump).</summary>
        RestoreMs,
        /// <summary>Restores of owned renderers.</summary>
        RestoreCalls,
        /// <summary>Time applying hides; includes <see cref="RetryMs"/> and queued geometry validation.</summary>
        HideApplyMs,
        /// <summary>Hide application passes.</summary>
        HideApplyCalls,
        /// <summary>Time of hide retry passes.</summary>
        RetryMs,
        /// <summary>Hide retry passes.</summary>
        RetryPasses,
        /// <summary>Time of the coverage batch the slot lifecycle runs; part of consume.</summary>
        CoverageMs,
        /// <summary>Coverage batches run by the slot lifecycle.</summary>
        CoverageCalls,
        /// <summary>Kept column that nothing increments; always 0.</summary>
        CoverageNoRegistry,
        /// <summary>Shared inclusive time of the fallback audit, fast and cold-recovery visits together.</summary>
        AuditMs,
        /// <summary>Fallback audit invocations.</summary>
        AuditCalls,
        /// <summary>Actual fallback audit visits; equals <see cref="FastAuditVisits"/> plus <see cref="ColdRecoveryVisits"/>.</summary>
        AuditVisits,
        /// <summary>Visits to entries with no active proof state (not owned, queued, desired or waiting); describes proof state, not scheduler lane.</summary>
        AuditColdVisits,
        /// <summary>Visits to entries that were owned, queued, desired or waiting.</summary>
        AuditActiveProofVisits,
        /// <summary>Audit visit loops stopped because the shared audit time budget ran out.</summary>
        AuditBudgetExhausted,
        /// <summary>Dynamic-entry refreshes that returned early on a retired slot. The Audit early-return counters cover every refresh invocation, audit or direct validation.</summary>
        AuditRetired,
        /// <summary>Refreshes that returned early because the slot was already checked in this pass.</summary>
        AuditAlreadyChecked,
        /// <summary>Refreshes that returned early because the renderer was gone; the slot is retired.</summary>
        AuditMissingRenderer,
        /// <summary>Refreshes that returned early on a player renderer.</summary>
        AuditPlayer,
        /// <summary>Refreshes that found the renderer ineligible or externally disabled; split into <see cref="AuditIneligible"/> and <see cref="AuditExternalDisabled"/>.</summary>
        AuditIneligibleOrDisabled,
        /// <summary>Refreshes that found the renderer ineligible.</summary>
        AuditIneligible,
        /// <summary>Refreshes that found an eligible renderer disabled by another owner.</summary>
        AuditExternalDisabled,
        /// <summary>Refreshes that read renderer bounds.</summary>
        AuditBoundsRead,
        /// <summary>Bounds reads of entries with no active proof state.</summary>
        AuditColdBoundsRead,
        /// <summary>Bounds reads of entries that were owned, queued, desired or waiting.</summary>
        AuditActiveProofBoundsRead,
        /// <summary>Refreshes whose transform change stayed within the existing proof.</summary>
        AuditWithinProof,
        /// <summary>Refreshes that rebuilt the entry's bounds and marked them dirty.</summary>
        AuditRebuilt,
        /// <summary>Refreshes that found the entry unchanged.</summary>
        AuditUnchanged,
        /// <summary>All renderer bounds reads by the dynamic refresh and the slot lifecycle, including reads outside fallback audits.</summary>
        BoundsReads,
        /// <summary>Eligibility checks that ended on a retired slot. Eligibility counts are check occurrences, not one per renderer.</summary>
        EligibilityRetired,
        /// <summary>Eligibility checks that ended on a missing renderer.</summary>
        EligibilityMissingRenderer,
        /// <summary>Eligibility checks that ended on a proxy renderer.</summary>
        EligibilityProxy,
        /// <summary>Eligibility checks that ended on a sky renderer.</summary>
        EligibilitySky,
        /// <summary>Eligibility checks rejected by a coverage family; the Coverage* counters split them by family.</summary>
        EligibilityCoverage,
        /// <summary>Eligibility checks that ended on an inactive game object.</summary>
        EligibilityInactive,
        /// <summary>Eligibility checks rejected by layer.</summary>
        EligibilityLayer,
        /// <summary>Eligibility checks rejected by policy (coverage not active, or panes excluded).</summary>
        EligibilityPolicy,
        /// <summary>Eligibility checks that accepted the renderer.</summary>
        EligibilityAccepted,
        /// <summary>Coverage rejections of player renderers.</summary>
        CoveragePlayer,
        /// <summary>Coverage rejections of unknown-driver renderers.</summary>
        CoverageUnknownDriver,
        /// <summary>Coverage rejections of native-glass renderers.</summary>
        CoverageNativeGlass,
        /// <summary>Coverage rejections of window renderers.</summary>
        CoverageWindow,
        /// <summary>Coverage rejections of loot renderers.</summary>
        CoverageLoot,
        /// <summary>Coverage rejections of movable renderers.</summary>
        CoverageMovable,
        /// <summary>Owner inspections dequeued by the slot lifecycle.</summary>
        OwnerInspections,
        /// <summary>Owner inspections requeued instead of processed.</summary>
        OwnerDeferred,
        /// <summary>Dirty bounds entries uploaded to the GPU.</summary>
        DirtyBoundsEntries,
        /// <summary>Bounds upload ranges.</summary>
        BoundsUploadRanges,
        /// <summary>Bounds upload elements.</summary>
        BoundsUploadElements,
        /// <summary>Shadow ownership transitions of renderers.</summary>
        ShadowOwnershipTransitions,
        /// <summary>Shadow groups reached by shadow ownership transitions.</summary>
        ShadowOwnershipFanout,
        /// <summary>Shadow group suppression transitions.</summary>
        ShadowGroupTransitions,
        /// <summary>Shadow renderers in the groups that transitioned.</summary>
        ShadowGroupFanout,
        /// <summary>Shadow renderer suppression transitions.</summary>
        ShadowRendererTransitions,
        /// <summary>Native renderer writes of the shadow policy.</summary>
        ShadowWrites,
        /// <summary>Desired-hide requeue passes.</summary>
        DesiredRequeuePasses,
        /// <summary>Entries requeued by desired-hide requeue passes.</summary>
        DesiredRequeueVisits,
        /// <summary>Hides queued during this capture.</summary>
        HideQueued,
        /// <summary>Queued hides cancelled before they were dequeued.</summary>
        HideCancelled,
        /// <summary>Queued hides dequeued.</summary>
        HideDequeued,
        /// <summary>Dequeued hides skipped because they were stale, invalid, externally disabled or failed pending-geometry validation; they cost a visit, not apply budget.</summary>
        HideInvalidDequeued,
        /// <summary>Hides applied to native renderer state.</summary>
        HideApplied,
        /// <summary>Sum of frames between a queued hide's enqueue and its dequeue, sampled at dequeue; divide by <see cref="QueueAdmissionAgeSamples"/>.</summary>
        QueueAdmissionAgeFrames,
        /// <summary>Denominator of <see cref="QueueAdmissionAgeFrames"/>.</summary>
        QueueAdmissionAgeSamples,
        /// <summary>Sum of frames between enqueue and a successful application; divide by <see cref="QueueApplicationAgeSamples"/>.</summary>
        QueueApplicationAgeFrames,
        /// <summary>Denominator of <see cref="QueueApplicationAgeFrames"/>.</summary>
        QueueApplicationAgeSamples,
        /// <summary>Dequeued or applied hides whose enqueue was not observed during this capture.</summary>
        QueueAgeUnknown,
        /// <summary>Sum of frames between a candidate waiting for proof and its confirmation admission; divide by <see cref="ProofAdmissionAgeSamples"/>.</summary>
        ProofAdmissionAgeFrames,
        /// <summary>Denominator of <see cref="ProofAdmissionAgeFrames"/>.</summary>
        ProofAdmissionAgeSamples,
        /// <summary>Confirmation admissions whose waiting start was not observed during this capture.</summary>
        ProofAdmissionAgeUnknown,
        /// <summary>Candidates admitted by the confirmation policy.</summary>
        ConfirmationAdmissions,
        /// <summary>Per-lane canonical state transitions after filtering; excludes forced metadata revisits and is not a raw packet flip count.</summary>
        CanonicalStateTransitions,
        /// <summary>Actionable renderer changes found by decodes.</summary>
        ActionableChanges,
        /// <summary>Full scans taken because the packet did not chain from the previously decoded token (a token gap, or a packet without this engine's mask layout).</summary>
        ScanTokenGapFallback,
        /// <summary>Full scans with no earlier decoded packet; also counted when a chained scan used neither the GPU sparse list nor the dense mode.</summary>
        ScanInitialFallback,
        /// <summary>Chained scans that used the dense scan mode.</summary>
        ScanDenseFallback,
        /// <summary>Chained scans served by the GPU sparse change list.</summary>
        ScanGpuSparse,
        /// <summary>Gaps detected in the decoded packet token sequence.</summary>
        DecoderTokenGapEvents,
        /// <summary>Packet tokens skipped across those gaps.</summary>
        DecoderSkippedTokens,
        /// <summary>Ready readback packets superseded by a newer one before consumption.</summary>
        ReadySuperseded,
        /// <summary>Ready readback packets rejected.</summary>
        ReadyRejected,
        /// <summary>Physical query packet submissions.</summary>
        Submissions,
        /// <summary>Physical readback completions.</summary>
        Completions,
        /// <summary>Completions ignored because the pipeline stopped or the slot's generation was stale.</summary>
        CompletionIgnored,
        /// <summary>Completions that failed (readback error or invalid source metadata).</summary>
        CompletionErrors,
        /// <summary>Sum of frames between a packet's source frame and its readback completion; divide by <see cref="CompletionAgeSamples"/>.</summary>
        CompletionSourceAgeFrames,
        /// <summary>Denominator of <see cref="CompletionSourceAgeFrames"/>.</summary>
        CompletionAgeSamples,
        /// <summary>Completions delivered off the capture's main thread, whose age is unknown.</summary>
        CompletionAgeUnknown,
        /// <summary>Sum of frames between a consumed packet's source frame and its consume; divide by <see cref="ConsumedAgeSamples"/>.</summary>
        ConsumedSourceAgeFrames,
        /// <summary>Denominator of <see cref="ConsumedSourceAgeFrames"/>.</summary>
        ConsumedAgeSamples,
        /// <summary>Sum of frames between a consumed packet's completion and its consume; divide by <see cref="ConsumedCompletionAgeSamples"/>.</summary>
        ConsumedCompletionAgeFrames,
        /// <summary>Denominator of <see cref="ConsumedCompletionAgeFrames"/>.</summary>
        ConsumedCompletionAgeSamples,
        /// <summary>Consumed packets whose completion was not observed by this capture.</summary>
        ConsumedCompletionAgeUnknown,
        /// <summary>Time of the overlay's metric observation.</summary>
        OverlayObserveMs,
        /// <summary>Overlay metric observations.</summary>
        OverlayObserveCalls,
        /// <summary>Time of overlay panel refreshes.</summary>
        OverlayRefreshMs,
        /// <summary>Overlay panel refreshes.</summary>
        OverlayRefreshCalls,
        /// <summary>Time of overlay repaints.</summary>
        OverlayRepaintMs,
        /// <summary>Overlay repaints.</summary>
        OverlayRepaintCalls,
        /// <summary>Camera events dropped because the event log was full.</summary>
        CameraEventDrops,
        /// <summary>Camera identities dropped because the identity table was full.</summary>
        CameraIdentityDrops,
        /// <summary>Callback thread identities not retained because the tracker's table was full.</summary>
        CallbackThreadIdentityDrops,
        /// <summary>Callbacks or batch boundaries seen off the capture's main thread; any nonzero value invalidates aggregation for the whole capture.</summary>
        ThreadMismatch,
        /// <summary>Gameplay-camera consumes skipped because the engine was frozen.</summary>
        ConsumeFrozen,
        /// <summary>Gameplay-camera consumes skipped because coverage was invalid.</summary>
        ConsumeCoverageInvalid,
        /// <summary>Consumes skipped because the diagnostic state was inactive.</summary>
        ConsumeInactive,
        /// <summary>Consumes skipped while waiting for a fresh result, with visibility retained.</summary>
        ConsumeAwaitingResult,
        /// <summary>Other-camera callbacks skipped because the camera is not a game camera.</summary>
        OtherNonGame,
        /// <summary>Other-camera callbacks skipped because no renderer was owned.</summary>
        OtherNoOwned,
        /// <summary>Other-camera callbacks skipped because the camera's culling mask excluded the owned renderers.</summary>
        OtherMaskExcluded,
        /// <summary>Other-camera callbacks skipped because the camera is an orthographic capture into a render texture.</summary>
        OtherCaptureCamera,
        /// <summary>Prepare calls rejected because the camera was not the gameplay camera.</summary>
        PrepareWrongCamera,
        /// <summary>Prepare calls rejected because the engine was disposed.</summary>
        PrepareDisposed,
        /// <summary>Prepare calls rejected because the engine was invalid.</summary>
        PrepareInvalid,
        /// <summary>Prepare calls rejected because the engine was frozen.</summary>
        PrepareFrozen,
        /// <summary>Prepare calls rejected because the raid was not live.</summary>
        PrepareRaidInactive,
        /// <summary>Prepare calls rejected because mode D was not active.</summary>
        PrepareModeInactive,
        /// <summary>Prepare calls rejected because a query was already built this frame.</summary>
        PrepareDuplicateFrame,
        /// <summary>Growth of <see cref="EligibilityRetired"/> over fallback audit batches only. The BackgroundAudit run mirrors <c>EligibilityRetired</c> through <c>CoverageMovable</c> one for one.</summary>
        BackgroundAuditEligibilityRetired,
        /// <summary>Growth of <see cref="EligibilityMissingRenderer"/> over fallback audit batches.</summary>
        BackgroundAuditEligibilityMissingRenderer,
        /// <summary>Growth of <see cref="EligibilityProxy"/> over fallback audit batches.</summary>
        BackgroundAuditEligibilityProxy,
        /// <summary>Growth of <see cref="EligibilitySky"/> over fallback audit batches.</summary>
        BackgroundAuditEligibilitySky,
        /// <summary>Growth of <see cref="EligibilityCoverage"/> over fallback audit batches.</summary>
        BackgroundAuditEligibilityCoverage,
        /// <summary>Growth of <see cref="EligibilityInactive"/> over fallback audit batches.</summary>
        BackgroundAuditEligibilityInactive,
        /// <summary>Growth of <see cref="EligibilityLayer"/> over fallback audit batches.</summary>
        BackgroundAuditEligibilityLayer,
        /// <summary>Growth of <see cref="EligibilityPolicy"/> over fallback audit batches.</summary>
        BackgroundAuditEligibilityPolicy,
        /// <summary>Growth of <see cref="EligibilityAccepted"/> over fallback audit batches.</summary>
        BackgroundAuditEligibilityAccepted,
        /// <summary>Growth of <see cref="CoveragePlayer"/> over fallback audit batches.</summary>
        BackgroundAuditCoveragePlayer,
        /// <summary>Growth of <see cref="CoverageUnknownDriver"/> over fallback audit batches.</summary>
        BackgroundAuditCoverageUnknownDriver,
        /// <summary>Growth of <see cref="CoverageNativeGlass"/> over fallback audit batches.</summary>
        BackgroundAuditCoverageNativeGlass,
        /// <summary>Growth of <see cref="CoverageWindow"/> over fallback audit batches.</summary>
        BackgroundAuditCoverageWindow,
        /// <summary>Growth of <see cref="CoverageLoot"/> over fallback audit batches.</summary>
        BackgroundAuditCoverageLoot,
        /// <summary>Growth of <see cref="CoverageMovable"/> over fallback audit batches.</summary>
        BackgroundAuditCoverageMovable,
        /// <summary>Legacy fast-lane backoff: audit visits that deferred the full eligibility refresh under the existing safety guards.</summary>
        AuditColdDeferred,
        /// <summary>Actual hierarchy snapshot builds.</summary>
        SnapshotBuilds,
        /// <summary>Whole-packet query submissions.</summary>
        FullQuerySubmissions,
        /// <summary>Whole-packet query consumes.</summary>
        FullQueryConsumes,
        /// <summary>Audit visits made by the fast lane.</summary>
        FastAuditVisits,
        /// <summary>Audit visits made by the cold-recovery lane; they request a full refresh instead of the legacy deferral.</summary>
        ColdRecoveryVisits,
        /// <summary>Cold-recovery sweeps started.</summary>
        ColdRecoverySweepsStarted,
        /// <summary>Cold-recovery sweeps completed.</summary>
        ColdRecoverySweepsCompleted,
        /// <summary>Frames spent in the cold-recovery pause phase.</summary>
        ColdRecoveryPauseFrames,
        /// <summary>Frames in which a cold-recovery sweep overran its limits.</summary>
        ColdRecoveryOverrunFrames,
        /// <summary>Audited slots promoted into the cold-recovery lane.</summary>
        ColdRecoveryPromotions,
        /// <summary>Optic camera callbacks handled.</summary>
        OpticCameraCalls,
        /// <summary>Optic depth pyramid command attachments.</summary>
        OpticPyramidAttach,
        /// <summary>Queries merged into the combined FPS and optic packet.</summary>
        OpticMergedQueries,
        /// <summary>Consumes that held the retained result for the optic.</summary>
        OpticHoldConsumes,
        /// <summary>Optic state transitions.</summary>
        OpticTransitions,
        /// <summary>Optic callbacks whose resources could not be created, leaving the optic unsupported.</summary>
        OpticUnsupported,
        /// <summary>LOD groups disabled because every member was non-drawing.</summary>
        DisabledLodApplied,
        /// <summary>Disabled LOD groups re-enabled.</summary>
        DisabledLodReleased,
        /// <summary>Disabled LOD groups re-enabled by the disabled-group audit.</summary>
        DisabledLodAuditReleased,
        /// <summary>Disabled LOD groups released without a write because another owner had already changed them.</summary>
        DisabledLodRelinquished,
        /// <summary>Off-screen behind hides queued.</summary>
        BehindQueued,
        /// <summary>Off-screen behind hides applied.</summary>
        BehindApplied,
        /// <summary>Off-screen behind hides revealed.</summary>
        BehindRevealed,
        /// <summary>Owner inspections that ran (retired the owner's slots and re-walked its subtree) for a door or other world interactive object that is not a container.</summary>
        OwnerInspectionDoor,
        /// <summary>Owner inspections that ran for a lootable container.</summary>
        OwnerInspectionContainer,
        /// <summary>Owner inspections that ran for a loot item, including observed (network) loot.</summary>
        OwnerInspectionLoot,
        /// <summary>Owner inspections that ran for a window breaker.</summary>
        OwnerInspectionWindow,
        /// <summary>Owner inspections that ran for any other owner type.</summary>
        OwnerInspectionOther,
        /// <summary>Owner mutation hooks that queued no new inspection because the owner was already queued or waiting out its quiet period (coalesced).</summary>
        OwnerHooksAbsorbed,
        /// <summary>Owners released from their quiet period into the inspection queue, by going hook-free or by the maximum-wait cap.</summary>
        OwnerQuietReleased,
        /// <summary>Other-camera callbacks skipped because the camera is a COTI thermal clone whose view the current hidden set already serves; appended last to keep the CSV column order.</summary>
        OtherSharedView,
        /// <summary>Number of counters; not a counter itself and never written as a column.</summary>
        Count
    }

    #endregion

    private readonly CounterLedger _ledger = new();
    private readonly SampleRows _rows = new();
    private readonly ProfilerRecorderSet _profilers = new();
    private readonly CallbackThreadTracker _callbacks = new();
    private readonly CameraEventLog _cameraLog = new();
    private readonly AuditCapture _audit = new();
    private readonly string _output;
    private readonly string _provenance;
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly int _mainThread = Thread.CurrentThread.ManagedThreadId;
    private int _epoch;
    private int _lastMode = int.MinValue;
    private object _lastEngine;
    private bool _sampled;
    private bool _disposed;
    private double _stoppedSeconds = -1;
    /// <summary>Process-unique id of this capture; retained results carry it to attribute their completion age to the capture that observed it.</summary>
    internal readonly int Id = Interlocked.Increment(ref _nextId);
    private static int _nextId;

    #region Capture state and construction

    /// <summary>Number of rows sampled so far.</summary>
    internal int Count => _rows.Count;
    /// <summary>Frame number of the latest sample, camera visit or <see cref="ObserveFrame"/>; the reference for the queue, proof and completion age counters.</summary>
    internal int CurrentFrame { get; private set; }
    /// <summary>Records the current frame without sampling.</summary>
    /// <param name="frame">The frame number.</param>
    internal void ObserveFrame(int frame)
    {
        CurrentFrame = frame;
    }
    /// <summary>Path of the metrics CSV; the sidecar files derive from it.</summary>
    internal string OutputPath => _output;
    /// <summary>Stopwatch seconds since the capture started; the origin of the default <c>captureSeconds</c> of a row.</summary>
    internal double AuditSeconds => (Stopwatch.GetTimestamp() - _started) / (double)Stopwatch.Frequency;
    /// <summary>Next capture-unique audit subject id.</summary>
    internal long NextAuditSubject() => _audit.NextSubject();
    /// <summary>Starts an audit study for <paramref name="engine"/> and ends the previous engine's study at the cutover; no-op once the capture is disposed.</summary>
    /// <param name="engine">The engine to attach; null only ends the current study.</param>
    internal void AttachAuditEngine(VisibilityEngine engine)
    {
        if (_disposed)
            return;
        _audit.Attach(this, engine);
    }
    /// <summary>Snapshots the audit policy and releases <paramref name="engine"/> when it is the attached engine.</summary>
    /// <param name="engine">The engine that is going away.</param>
    internal void DetachAuditEngine(VisibilityEngine engine)
    {
        _audit.Detach(engine);
    }
    /// <summary>
    /// Starts the capture: opens the profiler recorders and writes the start provenance. <paramref name="settings"/> and <paramref name="host"/> are both null for harness captures;
    /// <paramref name="host"/> stays the controller for the raid/camera/AA-policy probes that <c>IEngineHost</c> does not carry.
    /// Throws <see cref="IOException"/> when the output or any sidecar already exists; a failure after the recorders opened disposes them and rethrows.
    /// </summary>
    /// <param name="path">Metrics CSV path; the output directory is created.</param>
    /// <param name="source">Caller provenance text; <c>unspecified caller source</c> when null.</param>
    /// <param name="settings">Plugin settings for the config provenance, or null for harness captures.</param>
    /// <param name="host">The plugin controller, or null for harness captures.</param>
    internal RuntimeMetrics(string path, string source, PluginSettings settings, HiZController host)
    {
        _output = path;
        _provenance = source ?? "unspecified caller source";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        if (File.Exists(_output) || File.Exists(_output + ".provenance.txt") || File.Exists(_output + ".cameras.csv") ||
            File.Exists(_output + ".totals.csv") || File.Exists(_output + ".audit-population.csv") || File.Exists(_output + ".audit-summary.csv"))
        {
            throw new IOException("Measurement output already exists: " + _output);
        }

        _rows.CaptureGcBaseline();
        CurrentFrame = Time.frameCount;
        _profilers.OpenThreads();
        try
        {
            _profilers.OpenMemoryAndUnits();
            File.WriteAllText(_output + ".provenance.txt", Metadata(settings, host, "start"));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    #endregion

    #region Counters and callbacks

    /// <summary>Atomically adds <paramref name="value"/> to <paramref name="counter"/>.</summary>
    /// <param name="counter">The counter to add to.</param>
    /// <param name="value">The amount to add.</param>
    internal void Add(Counter counter, long value = 1)
    {
        _ledger.Add(counter, value);
    }
    /// <summary>Adds a duration to a time counter, stored as nanoseconds.</summary>
    /// <param name="counter">A counter whose name ends in <c>Ms</c>.</param>
    /// <param name="ms">The duration in milliseconds.</param>
    internal void Duration(Counter counter, double ms)
    {
        Add(counter, (long)(ms * 1000000.0));
    }
    /// <summary>Adds the time since <paramref name="start"/> to a time counter, stored as nanoseconds.</summary>
    /// <param name="counter">A counter whose name ends in <c>Ms</c>.</param>
    /// <param name="start">A timestamp from <see cref="Begin"/>.</param>
    internal void Elapsed(Counter counter, long start)
    {
        Add(counter, (long)((Stopwatch.GetTimestamp() - start) * (1000000000.0 / Stopwatch.Frequency)));
    }
    /// <summary>Starts a timed span for <see cref="Elapsed"/>; the current stopwatch timestamp.</summary>
    internal long Begin() => Stopwatch.GetTimestamp();
    /// <summary>
    /// Takes the batch-start snapshot of the eligibility and coverage reason totals. Capture-only batch snapshots; serial main-thread eligibility checks, not a renderer partition.
    /// Called off the capture's main thread it counts <see cref="Counter.ThreadMismatch"/> and does nothing.
    /// </summary>
    internal void BeginBackgroundAudit()
    {
        if (Thread.CurrentThread.ManagedThreadId != _mainThread)
        {
            Add(Counter.ThreadMismatch);
            return;
        }
        _ledger.SnapshotBackgroundAuditReasons();
    }
    /// <summary>Closes the batch started by <see cref="BeginBackgroundAudit"/> and adds the reason growth to the BackgroundAudit counters; off the main thread it counts <see cref="Counter.ThreadMismatch"/> and does nothing.</summary>
    internal void EndBackgroundAudit()
    {
        if (Thread.CurrentThread.ManagedThreadId != _mainThread)
        {
            Add(Counter.ThreadMismatch);
            return;
        }
        _ledger.CommitBackgroundAuditReasons();
    }
    /// <summary>Notes a callback on the current thread; any thread other than the capture's counts <see cref="Counter.ThreadMismatch"/>.</summary>
    /// <returns>True when the callback is on the capture's main thread.</returns>
    internal bool CallbackThread()
    {
        return _callbacks.Observe(_ledger, _mainThread);
    }
    /// <summary>Records one camera callback and refreshes <see cref="CurrentFrame"/>.</summary>
    /// <param name="camera">The camera the callback is for.</param>
    /// <param name="stage">0 gameplay preCull, 1 other preCull, 2 gameplay preRender, 3 gameplay postRender.</param>
    /// <param name="owned">Number of renderers the engine owns at the callback.</param>
    internal void CameraVisit(Camera camera, int stage, int owned)
    {
        int frame = Time.frameCount;
        CurrentFrame = frame;
        _cameraLog.Visit(_ledger, camera, frame, stage, owned);
    }

    #endregion

    #region Sampling and CSV

    /// <summary>
    /// Opens a row and stores the counter deltas, GC deltas, callback thread and profiler values since the previous sample. The first sample includes work since Start;
    /// later samples are intervals since the preceding sample, not last-call values. The engine epoch advances when the engine instance or the mode changes.
    /// </summary>
    /// <param name="frame">Frame number recorded in the row.</param>
    /// <param name="mode">Metric mode value recorded in the row.</param>
    /// <param name="engine">The sampled engine; attached for the audit study.</param>
    /// <param name="captureSeconds">Capture time of the row, or NaN to use the capture's own stopwatch.</param>
    /// <returns>The row index, or -1 when the capture is disposed or full.</returns>
    internal int Sample(int frame, int mode, VisibilityEngine engine, double captureSeconds = double.NaN)
    {
        if (_disposed || _rows.Full)
            return -1;
        if (!_sampled || !ReferenceEquals(_lastEngine, engine) || _lastMode != mode)
        {
            _epoch++;
            _lastEngine = engine;
            _lastMode = mode;
            _sampled = true;
        }
        int row = _rows.Open(frame, mode, _epoch,
            double.IsNaN(captureSeconds) ? (Stopwatch.GetTimestamp() - _started) / (double)Stopwatch.Frequency : captureSeconds);
        _ledger.Reserve(row);
        CurrentFrame = frame;
        AttachAuditEngine(engine);
        _ledger.Capture(row);
        _rows.Record(row, _callbacks.TakeLast(), _profilers);
        return row;
    }
    /// <summary>Header of the metrics CSV: the fixed leading columns, then one <c>delta</c> column per <see cref="Counter"/> in declaration order. Persisted output.</summary>
    internal static string CsvHeader
    {
        get
        {
            var b = new StringBuilder("captureSeconds,engineEpoch,metricFrame,metricMode,gc0Delta,gc1Delta,gc2Delta," +
                "profilerMainMs,profilerRenderMs,profilerGcMs,profilerAllocatedBytes,threadAllocatedBytes,rawPacketLaneChanges," +
                "callbackThreadId,captureMainThreadId,aggregationValid");
            foreach (string name in Enum.GetNames(typeof(Counter)))
            {
                if (name != "Count")
                    b.Append(',').Append("delta").Append(name);
            }

            return b.ToString();
        }
    }
    /// <summary>The CSV row of <paramref name="row"/>; empty text when the row does not exist.</summary>
    /// <param name="row">Row index returned by <see cref="Sample"/>.</param>
    internal string CsvRow(int row)
    {
        if (row < 0 || row >= _rows.Count)
            return "";
        var b = new StringBuilder();
        _rows.AppendLeading(b, row, _mainThread, _ledger.Read(Counter.ThreadMismatch) == 0);
        _ledger.AppendRow(b, row);
        return b.ToString();
    }

    #endregion

    #region Provenance

    private string Metadata(PluginSettings settings, HiZController host, string boundary)
    {
        var b = new StringBuilder();
        var assembly = typeof(Plugin).Assembly;
        b.AppendLine("schema=runtime-metrics-1").AppendLine("boundary=" + boundary).AppendLine("utc=" + DateTime.UtcNow.ToString("O"))
            .AppendLine("caller=" + _provenance).AppendLine("dll=" + assembly.Location)
            .AppendLine("mvid=" + assembly.ManifestModule.ModuleVersionId);
        b.AppendLine("application.isEditor=" + Application.isEditor + "; source=UnityEngine.Application.isEditor");
        try
        {
            using (var process = Process.GetCurrentProcess())
            {
                b.AppendLine("process.name=" + process.ProcessName + ";process.id=" + process.Id.ToString(CultureInfo.InvariantCulture) +
                    ";source=System.Diagnostics.Process.GetCurrentProcess");
            }
        }
        catch (Exception ex)
        {
            b.AppendLine("process=unavailable;source=System.Diagnostics.Process.GetCurrentProcess;reason=" + ex.GetType().Name);
        }
        b.AppendLine("clock.source=System.Diagnostics.Stopwatch.GetTimestamp; on Windows high-resolution Stopwatch uses QueryPerformanceCounter");
        b.AppendLine("clock.startedTicks=" + _started.ToString(CultureInfo.InvariantCulture))
            .AppendLine("clock.frequency=" + Stopwatch.Frequency.ToString(CultureInfo.InvariantCulture))
            .AppendLine("clock.highResolution=" + Stopwatch.IsHighResolution);
        b.AppendLine("clock.startedQpcMilliseconds=" + R(_started * (1000.0 / Stopwatch.Frequency)))
            .AppendLine("clock.alignment=default captureSeconds + startedTicks/frequency is absolute stopwatch seconds; " +
                "explicit captureSeconds supplied by a harness must use that same origin for PresentMon --qpc_time_ms alignment");
        try
        {
            using (var sha = SHA256.Create())
            using (var file = File.OpenRead(assembly.Location))
                b.AppendLine("sha256=" + BitConverter.ToString(sha.ComputeHash(file)).Replace("-", ""));
        }
        catch (Exception ex)
        {
            b.AppendLine("sha256=unavailable: " + ex.GetType().Name);
        }
        b.AppendLine("unity=" + Application.unityVersion).AppendLine("graphics=" + SystemInfo.graphicsDeviceType)
            .AppendLine("display=Screen.width/height:" + Screen.width + "x" + Screen.height + ";currentResolution:" + Screen.currentResolution);
        b.AppendLine("aa.qualityAntiAliasing=" + QualitySettings.antiAliasing + "; source=Unity QualitySettings; native AA policy only available with host/engine");
        b.AppendLine("config.source=live Plugin ConfigEntry.Value via reflection at capture boundaries; " +
            "aa.native.source=VisibilityEngine.MeasurementAaPolicy; map.source=GameWorld.LocationId when available; " +
            "scene paths/names are separate observations");
        try
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            b.AppendLine("raid.locationId=" + (world == null ? "unavailable" : string.IsNullOrEmpty(world.LocationId) ? "unavailable (empty)" : world.LocationId) +
                ";source=Comfort.Common.Singleton<EFT.GameWorld>.Instance.LocationId");
        }
        catch (Exception ex)
        {
            b.AppendLine("raid.locationId=unavailable;source=Comfort.Common.Singleton<EFT.GameWorld>.Instance.LocationId;reason=" + ex.GetType().Name);
        }
        try
        {
            var game = Singleton<AbstractGame>.Instantiated ? Singleton<AbstractGame>.Instance : null;
            b.AppendLine("raid.gameStatus=" + (game == null ? "unavailable" : game.Status.ToString()) + ";source=Comfort.Common.Singleton<EFT.AbstractGame>.Instance.Status");
        }
        catch (Exception ex)
        {
            b.AppendLine("raid.gameStatus=unavailable;source=Comfort.Common.Singleton<EFT.AbstractGame>.Instance.Status;reason=" + ex.GetType().Name);
        }
        try
        {
            b.AppendLine("raid.ready=" + (host == null ? "unavailable" : host.RaidReady.ToString()) +
                ";source=Plugin.RaidReady (GameWorld.MainPlayer.HealthController.IsAlive and AbstractGame.Status Started; requires Plugin)");
        }
        catch (Exception ex)
        {
            b.AppendLine("raid.ready=unavailable;source=Plugin.RaidReady;reason=" + ex.GetType().Name);
        }
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            var scene = SceneManager.GetSceneAt(i);
            b.AppendLine("scene.source=SceneManager;path=" + scene.path + ";name=" + scene.name + ";loaded=" + scene.isLoaded);
        }
        var camera = host == null ? Camera.main : host.MeasurementCamera;
        b.AppendLine(camera == null
            ? "camera=unavailable"
            : "camera.source=" + (host == null ? "Camera.main" : "Plugin.camera") + ";id=" + camera.GetInstanceID() + ";name=" + camera.name +
                ";pixels=" + camera.pixelWidth + "x" + camera.pixelHeight + ";targetDisplay=" + camera.targetDisplay);
        if (host != null)
        {
            foreach (var entry in ConfigDump.Entries)
                b.AppendLine("config." + entry.Name + "=" + entry.Read(settings));
            try
            {
                b.AppendLine("aa.native=" + host.MeasurementAaPolicy);
            }
            catch (Exception ex)
            {
                b.AppendLine("aa.native=unavailable:" + ex.GetType().Name);
            }
        }
        else
        {
            b.AppendLine("config=unavailable without Plugin; harness must supply exact fixture policy in caller provenance; " +
                "raid identity is only the directly observed GameWorld.LocationId above, never inferred from scene paths");
        }

        b.AppendLine("coldRecovery.policySource=last attached VisibilityEngine boundary snapshot; " +
            "enabled/sweep/pause known only after recovery-policy initialization and fixed per engine; " +
            "shared audit budget is live host config at this boundary or last attached engine boundary when host absent");
        _audit.Policy.AppendProvenance(b);
        b.AppendLine("coldRecovery.captureSeconds=" + R(_stoppedSeconds < 0 ? AuditSeconds : _stoppedSeconds));
        b.AppendLine("coldRecovery.captureClock=System.Diagnostics.Stopwatch capture duration; not controlled/synthetic scheduler time");
        b.AppendLine("coldRecovery.captureContext=" + (host == null ? "harness/no-plugin" : "plugin"));
        b.AppendLine("coldRecovery.phase=" + _audit.Policy.Phase);
        double budgetMs = host == null ? _audit.Policy.BudgetMilliseconds : settings.MaxDynamicAuditMilliseconds.Value;
        b.AppendLine("coldRecovery.perFrameCap=" + ColdRecoverySchedule.PerFrameCap);
        b.AppendLine("coldRecovery.sharedAuditBudgetMs=" + (double.IsNaN(budgetMs) || double.IsInfinity(budgetMs) ? "unavailable" : R(budgetMs)));
        b.AppendLine("coldRecovery.sharedAuditBudgetSource=" + (host == null
            ? "last attached engine boundary snapshot; unavailable without engine host"
            : "live Plugin.MaxDynamicAuditMilliseconds at provenance boundary (engine fallback .15f when ConfigEntry absent)"));
        b.AppendLine("coldRecovery.schedule=unscaled wallclock; paced sweep then pause from actual completion; " +
            "start-cohort only, additions wait next sweep; count/time limits can extend sweep, no catchup burst; " +
            "empty/no-fast pause skips timed audit and reason snapshots");
        b.AppendLine("coldRecovery.safety=query-invalid unsupported-driver dynamic entries without ownership/proof/retry state only; " +
            "unowned shadow-group members are admitted because they pin linked groups drawing; fast lane has priority; " +
            "explicit invalidations/native owner hooks/direct geometry validation bypass slow timing; " +
            "each scheduled cold visit requests full refresh, not legacy three-visit deferral");
        b.AppendLine("semantics=delta counters; nested spans are NOT additive. Consume includes coverage/decode/apply; " +
            "Decode includes setup/scan/classify/confirm/diagnostic; HideApply includes retry and queued geometry; " +
            "OtherCamera includes OtherRestore. First delta starts at capture start. Engine epoch changes on mode or engine identity. " +
            "Frame interval is LateUpdate-to-LateUpdate; render callbacks later in a frame appear in next interval.");
        b.AppendLine("rawPacketLaneChanges=-1: reason/raw-lane flips not observed by existing packed algorithm; " +
            "CanonicalStateTransitions excludes forced metadata revisits and is post-filter, not raw packet flips.");
        b.AppendLine("staging=Submissions/Completions/Accepted/Rejected are physical packets, not temporal observations. " +
            "SnapshotBuilds counts actual hierarchy builds. FullQuerySubmissions/Consumes count whole-packet queries; " +
            "every frame is the only query cadence.");
        b.AppendLine("threadAllocatedBytes=-1: allocation API failed positive control; profilerAllocatedBytes is independently validity/unit checked. " +
            "Profiler values are latest Unity samples, not callback-span deltas; NaN/-1 means unsupported/no sample. " +
            "ThreadMismatch invalidates aggregation for the entire capture; counter updates are atomic but cross-thread snapshots are not transactional.");
        b.AppendLine("queueAge=frames since actual QueueHide during this capture; preexisting or replaced entries unknown. " +
            "QueueAdmissionAge sampled at dequeue, application age only successful hide; " +
            "ProofAdmissionAge measures AddWaiting to actual confirmation admission. No always-on enqueue metadata.");
        b.AppendLine("callbackThreadId=last callback thread since preceding sample, -1 means no callback; " +
            "aggregationValid is capture-wide and invalidates every row after ANY non-capture-thread callback. " +
            "Audit early-return counters describe all RefreshDynamicEntryCore invocations (audit plus pending geometry checks), " +
            "while AuditVisits/Cold/ActiveProof are fallback-audit-only.");
        b.AppendLine("BackgroundAuditEligibility*/BackgroundAuditCoverage*=global eligibility/coverage reason-counter differences scoped to " +
            "the serial main-thread fallback audit batch only, including partial work on failure; excludes outside pending-geometry/static checks. " +
            "Counts are eligibility CHECK occurrences, not necessarily one per renderer or an exhaustive AuditVisits partition; " +
            "Coverage reasons overlap EligibilityCoverage. Capture-session snapshots only; no per-item snapshots or new native queries.");
        b.AppendLine("AuditColdDeferred=legacy fast-lane backoff only: actual audit visits that defer full eligibility refresh under existing safety guards. " +
            "ColdRecoveryVisits bypass that old three-visit deferral and request a full refresh. " +
            "AuditColdVisits describes no-active-proof state, not scheduler lane; it can overlap either FastAuditVisits or ColdRecoveryVisits.");
        b.AppendLine("AuditVisits=FastAuditVisits+ColdRecoveryVisits for actual fallback audit visits. " +
            "AuditMs is their shared inclusive audit envelope; cold work skipped during pacing/pause is neither visited nor deferred. " +
            "Sweep/pause/overrun counters describe scheduler activity, not time attributed to subjects; " +
            "fullChecks can also include existing direct validation outside audits.");
        b.AppendLine("storage=up to 72000 samples (counter deltas allocated in 1024-row chunks as the capture grows),32768 camera events," +
            "64 camera identities; event/identity overflow explicitly counted; Sample returns -1 at sample capacity. " +
            "Totals sidecar includes unsampled final interval. Counter names ending Ms are milliseconds, others event/count/frame sums; " +
            "age means require matching Samples denominator.");
        b.AppendLine("auditPopulation.schema=1; capture-only actual coverageAuditEntries census at start/engine attach and end plus membership events; " +
            "not all renderers, retry entries, visits, or lifetime statistics. " +
            "EngineEpoch here is a separate monotonic per-engine attachment identity. " +
            "Subject id is capture-unique Entry object incarnation; slots/renderer IDs can be reused.");
        b.AppendLine("auditPopulation.exposure=first/last visits use frame/clock cached at coverage batch; " +
            "fullChecks counts actual shared eligibility evaluations, including ordinary validations outside fallback audits. " +
            "Unvisited/only-deferred entries cannot be neverObservedChange; observed-only does not prove physical immutability. " +
            "Boundary recoveries are separate, never attributed to audits. " +
            "Normal-runtime recoveries include audit and existing direct validation paths. " +
            "ever flags apply only initial cold ineligible/query-invalid cohorts, never already eligible at start; " +
            "suppression is actual subsequent Hide ownership.");
        b.AppendLine("auditPopulation.cost=nonzero capture-only dictionaries/counters at existing hooks, " +
            "boundary shared non-counting eligibility/native flags/path queries and retained rows; " +
            "boundaryMs measures census cost, auditTicks=-1 (per-subject timing unavailable; do not apportion global audit time). " +
            "No per-visit strings/disk I/O; native flags and identity paths are boundary-only. " +
            "Sidecars include status/error and __capture__ sentinel even empty. " +
            "Census membership is total fast+cold fallback union, independent of scheduler policy. " +
            "Exit engine-cutover/engine-disposed/retired/removed are censored exposure, not unchanged evidence.");
        _audit.AppendExportStatus(b);
        b.AppendLine("auditPopulation.storage=capture-grown one row per actual unique Entry; no intentional population/transition drops or per-visit rows; " +
            "any census error marks its epoch incomplete (unknown missing population is not a zero census). " +
            "auditRemovalSeconds is the first cached-batch audit exit time; " +
            "observations may continue outside the audit until observationEndSeconds. Retired subjects end at retirement. " +
            "Metadata/path/native-flag snapshots are initial and final only, not per-visit samples.");
        b.AppendLine("auditPopulation.lanes=optional trailing initialAuditLane,currentAuditLane,fastVisits,coldRecoveryVisits; " +
            "lane snapshots are boundary observations, not residence time. fastVisits+coldRecoveryVisits=visits. " +
            "InitialCold/coldVisits retain no-active-proof meaning and are not ColdRecovery lane identity. " +
            "Missing lane fields in older captures are unavailable, never assumed zero.");
        _audit.AppendStudies(b);
        return b.ToString();
    }

    #endregion

    #region Stop and disposal

    /// <summary>
    /// Ends the capture: freezes the capture time, closes the audit study and writes the metrics CSV, the totals, cameras and audit sidecars and the stop provenance,
    /// then disposes the recorders. Returns the output path without writing when already disposed.
    /// </summary>
    /// <param name="settings">Plugin settings for the closing provenance, or null for harness captures.</param>
    /// <param name="host">The plugin controller, or null for harness captures.</param>
    /// <returns>The metrics CSV path.</returns>
    internal string Stop(PluginSettings settings, HiZController host)
    {
        if (_disposed)
            return _output;
        _stoppedSeconds = AuditSeconds; // Freeze before boundary/export I/O; totals include the unsampled runtime tail.
        _audit.Close("capture-stop");
        try
        {
            _audit.Write(_output, this);
        }
        catch (Exception ex)
        {
            _audit.Fail(ex);
        }
        Dispose();
        using (var writer = new StreamWriter(_output))
        {
            writer.WriteLine(CsvHeader);
            for (int i = 0; i < _rows.Count; i++)
                writer.WriteLine(CsvRow(i));
        }
        using (var writer = new StreamWriter(_output + ".totals.csv"))
            _ledger.WriteTotals(writer);
        _cameraLog.WriteCsv(_output + ".cameras.csv");
        var text = new StringBuilder(Metadata(settings, host, "stop"));
        text.AppendLine("camera stages=0 gameplay preCull;1 other preCull;2 gameplay preRender;3 gameplay postRender");
        _callbacks.AppendSeen(text);
        _cameraLog.AppendIdentities(text);
        File.AppendAllText(_output + ".provenance.txt", text.ToString());
        return _output;
    }
    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
            return;
        _audit.Close("capture-disposed");
        _disposed = true;
        _profilers.Dispose();
    }

    #endregion
}
