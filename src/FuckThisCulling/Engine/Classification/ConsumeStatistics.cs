using System.Diagnostics;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The consume timings and counters the benchmark, the overlay and the metrics read through <see cref="ResultConsumer"/>. The consume's classes
/// (<see cref="ResultConsumer"/>, <see cref="PacketDecoder"/>, <see cref="LaneClassifier"/>, <see cref="SuppressionPump"/>, <see cref="RestoreTriggers"/>)
/// write them only through the event-named methods below; every value is get-only outside this type. Main thread only.
/// </summary>
internal sealed class ConsumeStatistics
{
    #region Clock

    /// <summary>Milliseconds elapsed since a <see cref="Stopwatch.GetTimestamp"/> value.</summary>
    /// <param name="start">The stopwatch timestamp.</param>
    internal static double MillisecondsSince(long start) => (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;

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

    private Camera _otherCamera;

    /// <summary>Name of the last other camera seen, resolved on read (<c>Camera.name</c> allocates a string, so the camera callback only stores the reference); "none" before the first, "destroyed" once it is gone.</summary>
    internal string OtherCameraName => (object)_otherCamera == null ? "none" : _otherCamera == null ? "destroyed" : _otherCamera.name;

    #endregion

    #region Per-consume resets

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
    }

    /// <summary>Clears every consume timing and counter the freeze reports as zero.</summary>
    internal void ResetForFreeze()
    {
        DecodeMs = ApplyMs = 0;
        ApplyOperations = LastNewHides = LastNewRestores = ChangedRenderers = DecodedWords = ExternalRetries = 0;
        ClearPhases();
    }

    /// <summary>Starts a retained-result consume: clears the phases and the decode and apply totals.</summary>
    internal void BeginResult()
    {
        ClearPhases();
        DecodeMs = ApplyMs = 0;
    }

    /// <summary>Closes a consume that only pumped: the decode total is the confirmation drain, the apply total the restores plus the hide pump.</summary>
    internal void CompletePumped()
    {
        DecodeMs = ConfirmationMs;
        ApplyMs = RestoreMs + HideApplyMs;
    }

    #endregion

    #region Decode

    /// <summary>Records the decode set-up phase.</summary>
    /// <param name="milliseconds">The phase duration.</param>
    internal void SetDecodeSetup(double milliseconds) => DecodeSetupMs = milliseconds;

    /// <summary>Records the packed-word scan phase.</summary>
    /// <param name="milliseconds">The phase duration.</param>
    internal void SetPackedScan(double milliseconds) => PackedScanMs = milliseconds;

    /// <summary>Records the trace's lane observation phase.</summary>
    /// <param name="milliseconds">The phase duration.</param>
    internal void SetDiagnosticDecode(double milliseconds) => DiagnosticDecodeMs = milliseconds;

    /// <summary>Records the changed-lane classification phase.</summary>
    /// <param name="milliseconds">The phase duration.</param>
    internal void SetClassification(double milliseconds) => ClassificationMs = milliseconds;

    /// <summary>Records the whole decode.</summary>
    /// <param name="milliseconds">The decode duration.</param>
    internal void SetDecode(double milliseconds) => DecodeMs = milliseconds;

    /// <summary>Records the delta cache's counts after a scan and clears the classification counters.</summary>
    /// <param name="changed">Changed lanes before the action filter.</param>
    /// <param name="scanned">Words the cache scanned.</param>
    /// <param name="decoded">Words the cache examined.</param>
    internal void BeginClassification(int changed, int scanned, int decoded)
    {
        ChangedRenderers = changed;
        ActionableRenderers = 0;
        ScannedWords = scanned;
        DecodedWords = decoded;
        ExternalRetries = 0;
    }

    /// <summary>Records how the last scan ran.</summary>
    /// <param name="path">The scan mode.</param>
    /// <param name="forcedWords">Words examined for a forced revisit.</param>
    /// <param name="repairWords">Words examined to repair CPU-guarded lanes.</param>
    internal void RecordScan(int path, int forcedWords, int repairWords)
    {
        ScanPath = path;
        ScanForcedWords = forcedWords;
        ScanRepairWords = repairWords;
    }

    /// <summary>Records the lanes that passed the registry and box filter.</summary>
    /// <param name="count">The actionable lanes.</param>
    internal void SetActionable(int count) => ActionableRenderers = count;

    /// <summary>Counts a chained GPU change-mask decode.</summary>
    internal void CountGpuMaskQuery() => GpuMaskQueries++;

    #endregion

    #region Apply

    /// <summary>Adds to the confirmation drain time.</summary>
    /// <param name="milliseconds">The drain duration.</param>
    internal void AddConfirmation(double milliseconds) => ConfirmationMs += milliseconds;

    /// <summary>Adds to the hide pump time.</summary>
    /// <param name="milliseconds">The pump duration, net of restores.</param>
    internal void AddHideApply(double milliseconds) => HideApplyMs += milliseconds;

    /// <summary>Adds to the restore time.</summary>
    /// <param name="milliseconds">The restore duration.</param>
    internal void AddRestore(double milliseconds) => RestoreMs += milliseconds;

    /// <summary>Sets the restore time.</summary>
    /// <param name="milliseconds">The restore duration.</param>
    internal void SetRestore(double milliseconds) => RestoreMs = milliseconds;

    /// <summary>Adds to the apply total.</summary>
    /// <param name="milliseconds">The duration to add.</param>
    internal void AddApply(double milliseconds) => ApplyMs += milliseconds;

    /// <summary>Sets the apply total.</summary>
    /// <param name="milliseconds">The apply duration.</param>
    internal void SetApply(double milliseconds) => ApplyMs = milliseconds;

    /// <summary>Reports the restore time as the whole apply phase.</summary>
    internal void SetApplyToRestore() => ApplyMs = RestoreMs;

    /// <summary>Records the hide and restore transitions of a consume.</summary>
    /// <param name="newHides">The hide transitions since the consume began.</param>
    /// <param name="newRestores">The restore transitions since the consume began.</param>
    internal void RecordTransitions(int newHides, int newRestores)
    {
        LastNewHides = newHides;
        LastNewRestores = newRestores;
        ApplyOperations = newHides + newRestores;
    }

    #endregion

    #region Retained result

    /// <summary>Counts a packet consumed as fresh evidence.</summary>
    internal void CountAccepted() => Accepted++;

    /// <summary>Counts a packet consumed while new occlusion was held, or rejected as stale.</summary>
    internal void CountRejected() => Rejected++;

    /// <summary>Counts a packet held to a stale pose that still revealed geometry.</summary>
    internal void CountIncrementalPose() => IncrementalPoseResults++;

    /// <summary>Counts a packet the optic hold made reveal-only.</summary>
    internal void CountOpticHold() => OpticHoldConsumes++;

    /// <summary>Counts an owned slot the age expiry restored.</summary>
    internal void CountStaleExpiryRestore() => StaleExpiryRestores++;

    /// <summary>Records the packet source's distance from the current camera.</summary>
    /// <param name="translation">The translation in metres.</param>
    /// <param name="rotation">The rotation in degrees.</param>
    /// <param name="projectionDelta">The largest projection difference, excluding the jitter terms.</param>
    internal void RecordSourceDelta(float translation, float rotation, float projectionDelta)
    {
        SourceTranslation = translation;
        SourceRotation = rotation;
        SourceProjectionDelta = projectionDelta;
    }

    #endregion

    #region Other cameras

    /// <summary>Counts an other-camera callback.</summary>
    internal void CountOtherCallback() => OtherCallbacks++;

    /// <summary>Records the last other camera; its name is only resolved when <see cref="OtherCameraName"/> is read.</summary>
    /// <param name="camera">The camera.</param>
    internal void SetOtherCamera(Camera camera) => _otherCamera = camera;

    /// <summary>Counts an other-camera restoration.</summary>
    /// <param name="count">The owned slots that were restored.</param>
    internal void CountOtherRestoration(int count)
    {
        OtherRestorations++;
        OtherRestoredRenderers += count;
    }

    /// <summary>Records the duration of the last other-camera restoration.</summary>
    /// <param name="milliseconds">The restoration duration.</param>
    internal void SetOtherRestore(double milliseconds) => OtherRestoreMs = milliseconds;

    #endregion
}
