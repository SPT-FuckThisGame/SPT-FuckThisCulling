using System;
using System.Diagnostics;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.Interop;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The consume entry of the engine root's <c>Camera.onPreCull</c> callback, from the point where the root has routed the camera: the gameplay camera's retained-result
/// consume (the policy syncs, the ring pick, the stale check, the packet validation, then the decode and apply through <see cref="ResultConsumer"/>) and the restore for any
/// other camera. It also owns the churn trace armed against the consumed queries, because the trace is fed from the same consume step.
/// </summary>
/// <remarks>
/// The root keeps the routing (disposed, failed and frozen early-outs, the coverage refresh, the capability gate, <c>Fail</c>) and every piece of state it shares with the
/// other root parts (the retained slot, the rejection text, the result age, the prepared camera): the root passes them by value or by <c>ref</c> at each call, so this class
/// owns no root flag and holds no reference to the root. Its seams are called only on a restore, a failure or a diagnostic line, never in the steady consume.
/// </remarks>
internal sealed class RetainedConsumeEntry
{
    #region Seams

    /// <summary>The engine-root operations the entry needs. Built once by the root constructor; no member allocates per call.</summary>
    internal readonly struct RootSeams
    {
        /// <summary>The gameplay camera the engine prepared; read to describe a stale restore and to recognize cameras that share its view.</summary>
        internal readonly Func<Camera> GameplayCamera;
        /// <summary>Whether the engine's diagnostic channel still has lines left.</summary>
        internal readonly Func<bool> DiagnosticAvailable;
        /// <summary>Writes one diagnostic line to the plugin log.</summary>
        internal readonly Action<string> Diagnostic;
        /// <summary>The engine's full restore.</summary>
        internal readonly Action RestoreAll;
        /// <summary>The engine's fail-open handler.</summary>
        internal readonly Action<Exception> Fail;

        /// <summary>Creates the seams; the parameters follow the field order.</summary>
        internal RootSeams(Func<Camera> camera, Func<bool> diagnosticAvailable, Action<string> diagnostic, Action restoreAll, Action<Exception> fail)
        {
            GameplayCamera = camera;
            DiagnosticAvailable = diagnosticAvailable;
            Diagnostic = diagnostic;
            RestoreAll = restoreAll;
            Fail = fail;
        }
    }

    #endregion

    #region State

    private readonly IEngineHost _host;
    private readonly QueryPipeline _pipeline;
    private readonly OpticView _optic;
    private readonly ResultConsumer _consumer;
    private readonly PacketGuards _guards;
    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    private readonly SuppressionLedger _ledger;
    private readonly ConfirmationPolicy _confirmation;
    private readonly EngineStatistics _statistics;
    private readonly RootSeams _seams;
    private readonly CotiThermalViews _cotiViews = new();
    // The armed churn trace (null when none is armed) and the slot it classifies lanes of while a retained result decodes.
    private ChurnTrace _trace;
    private QuerySlot _traceSlot;
    private Action<int> _traceLane;
    private string _diagnosticStaleReason;
    private Camera _diagnosticRestoringCamera;
    private bool _diagnosticInactive;

    #endregion

    /// <summary>Creates the entry over the engine's components.</summary>
    /// <param name="host">The plugin layer: raid liveness, the A/D mode and the overlay state.</param>
    /// <param name="pipeline">The GPU producer: the ring pick, the policy sync and the prepared layout.</param>
    /// <param name="optic">The optic view whose live and hold state the consume reads.</param>
    /// <param name="consumer">The consumer that decodes and applies a retained result.</param>
    /// <param name="guards">The packet guards: the packet generation and the per-slot validity of a recorded packet.</param>
    /// <param name="registry">The renderer registry the trace reads.</param>
    /// <param name="boxes">The query boxes; their capacity sizes a trace.</param>
    /// <param name="ledger">The engine's owned hides, counted in the diagnostic lines.</param>
    /// <param name="confirmation">The admission policy whose jitter figures the trace records.</param>
    /// <param name="statistics">The overlay timings the other-camera restore is added to.</param>
    /// <param name="seams">The engine-root operations the entry needs.</param>
    internal RetainedConsumeEntry(IEngineHost host, QueryPipeline pipeline, OpticView optic, ResultConsumer consumer, PacketGuards guards, RendererRegistry registry,
        QueryBoxes boxes, SuppressionLedger ledger, ConfirmationPolicy confirmation, EngineStatistics statistics, RootSeams seams)
    {
        _host = host;
        _pipeline = pipeline;
        _optic = optic;
        _consumer = consumer;
        _guards = guards;
        _registry = registry;
        _boxes = boxes;
        _ledger = ledger;
        _confirmation = confirmation;
        _statistics = statistics;
        _seams = seams;
    }

    #region Gameplay camera

    /// <summary>
    /// The first half of a gameplay-camera consume: an inactive engine (raid not live, or not in mode D) restores everything it applied, otherwise the decal and
    /// behind-hide settings are synced.
    /// </summary>
    /// <param name="metrics">The active capture, or null.</param>
    /// <returns>False when the engine is inactive and the consume ends here.</returns>
    internal bool BeginGameplay(RuntimeMetrics metrics)
    {
        // Unrelated cameras see restored geometry; supported optics use
        // the merged query and never trigger this restore/reapply path.
        if (!_host.EngineLive || _host.Mode != TestMode.D)
        {
            if (!_diagnosticInactive && _host.EngineLive && _seams.DiagnosticAvailable())
                _seams.Diagnostic("ConsumeInactive restore: EngineLive=" + _host.EngineLive + " SuppressionMode=" + (_host.Mode == TestMode.D) + " owned=" + _ledger.OwnedCount);
            _diagnosticInactive = true;
            metrics?.Add(RuntimeMetrics.Counter.ConsumeInactive);
            _consumer.RestoreAllApplied();
            return false;
        }
        _diagnosticInactive = false;
        _pipeline.SyncDecalPolicy();
        _consumer.SyncBehindSetting(_host.DebugVisible);
        return true;
    }

    /// <summary>
    /// The second half of a gameplay-camera consume, up to the slot-specific step: picks the newest eligible ring packet, stamps its age and finds its stale reason.
    /// </summary>
    /// <param name="c">The gameplay camera.</param>
    /// <param name="retained">The engine's retained packet; replaced by the newest eligible packet, or left (null) when none arrived.</param>
    /// <param name="rejection">The engine's rejection text; written when no packet is available.</param>
    /// <param name="resultAge">The engine's result age in frames; written when a packet is retained.</param>
    /// <param name="metrics">The active capture, or null.</param>
    /// <param name="reason">The stale reason of the retained packet; empty when it is current.</param>
    /// <returns>False when no packet is available and the consume ends here.</returns>
    internal bool TakeRetained(Camera c, ref QuerySlot retained, ref string rejection, ref int resultAge, RuntimeMetrics metrics, out string reason)
    {
        reason = null;
        retained = _pipeline.TakeNewest(retained, _consumer.LastConsumedToken, metrics);
        if (retained == null)
        {
            metrics?.Add(RuntimeMetrics.Counter.ConsumeAwaitingResult);
            _consumer.HoldUntilFreshResult();
            rejection = "awaiting result; visibility retained";
            return false;
        }
        int frame = Time.frameCount;
        resultAge = frame - retained.frame;
        reason = Stale(retained, c);
        metrics?.Add(RuntimeMetrics.Counter.ConsumedSourceAgeFrames, resultAge);
        metrics?.Add(RuntimeMetrics.Counter.ConsumedAgeSamples);
        if (metrics != null)
        {
            if (retained.metricReadSession == metrics.Id)
            {
                metrics.Add(RuntimeMetrics.Counter.ConsumedCompletionAgeFrames, frame - retained.metricReadFrame);
                metrics.Add(RuntimeMetrics.Counter.ConsumedCompletionAgeSamples);
            }
            else
            {
                metrics.Add(RuntimeMetrics.Counter.ConsumedCompletionAgeUnknown);
            }
        }
        return true;
    }

    /// <summary>The slot-specific step of a retained-result consume: the stale diagnostic, then the consumer's begin, the packet validation, the trace begin and the decode.</summary>
    /// <param name="reason">The stale reason of <paramref name="retained"/>; empty when it is current.</param>
    /// <param name="retained">The retained packet.</param>
    /// <param name="ctx">The engine-root values.</param>
    /// <param name="rejection">The engine's rejection text.</param>
    internal void ConsumeRetained(string reason, QuerySlot retained, in ConsumeContext ctx, ref string rejection)
    {
        if (_diagnosticStaleReason != reason)
        {
            _diagnosticStaleReason = reason;
            if (reason != "" && !ResultConsumer.IncrementalPoseReason(reason) && _host.EngineLive && _seams.DiagnosticAvailable())
            {
                var camera = _seams.GameplayCamera();
                _seams.Diagnostic("Stale restore: reason=" + reason + " SourceTranslation=" + _consumer.SourceTranslation + " SourceRotation=" + _consumer.SourceRotation + " SourceProjectionDelta=" + _consumer.SourceProjectionDelta +
                    " pixels current=" + camera.pixelWidth + "x" + camera.pixelHeight + " slot=" + retained.diagnosticWidth + "x" + retained.diagnosticHeight +
                    " mask current=0x" + camera.cullingMask.ToString("X8") + " slot=0x" + retained.diagnosticMask.ToString("X8") +
                    " generation=" + _guards.Generation + "/" + retained.generation + " owned=" + _ledger.OwnedCount);
            }
        }
        bool opticHold = _optic.OpticHoldActive && !retained.opticMerged;
        if (_consumer.BeginRetained(reason, retained.token, opticHold, in ctx, ref rejection) != ResultConsumer.Outcome.Decode)
            return;
        _guards.Validate(retained.index, retained.data);
        TraceFrameBegin(retained);
        var sample = SampleOf(retained);
        _consumer.DecodeRetained(retained.data, in sample, in ctx, _trace == null ? null : _traceLane ??= TraceRetainedLane);
    }

    /// <summary>The stale reason of a packet against the camera now; empty when the packet is current.</summary>
    /// <param name="slot">The packet.</param>
    /// <param name="current">The camera the packet is consumed for.</param>
    internal string Stale(QuerySlot slot, Camera current)
    {
        var sample = SampleOf(slot);
        return _consumer.Stale(in sample, current, _guards.Generation, _pipeline.Width, _pipeline.Height, _pipeline.Mask);
    }

    /// <summary>Copies the values the consumer reads from a packet; never the ring slot itself.</summary>
    /// <param name="slot">The packet.</param>
    internal RetainedSample SampleOf(QuerySlot slot) =>
        new(slot.token, slot.frame, slot.generation, slot.position, slot.rotation, slot.projection, slot.queryProjection, _guards.Invalidated(slot.index), _pipeline.Words, _pipeline.CompactWords);

    #endregion

    #region Other cameras

    /// <summary>
    /// A camera that is not the gameplay camera renders: the engine's ownership is restored for it unless it is a supported optic, a non-game camera, one whose
    /// culling mask excludes the eligible layers, or a COTI thermal clone whose view the current hidden set already serves (<see cref="CotiThermalViews"/>).
    /// </summary>
    /// <param name="c">The rendering camera.</param>
    internal void OtherCamera(Camera c)
    {
        if (_pipeline.PrepareOpticCamera(c))
            return;
        var metrics = RuntimeMeasurement.Active;
        long inclusiveStart = metrics?.Begin() ?? 0;
        metrics?.Add(RuntimeMetrics.Counter.OtherCameraCalls);
        int count = _consumer.BeginOtherCamera(c, inclusiveStart);
        if (count < 0)
            return;
        if (_cotiViews.SharesView(c, _seams.GameplayCamera(), _optic.Served))
        {
            metrics?.Add(RuntimeMetrics.Counter.OtherSharedView);
            metrics?.Elapsed(RuntimeMetrics.Counter.OtherCameraMs, inclusiveStart);
            return;
        }
        long start = Stopwatch.GetTimestamp();
        if (!ReferenceEquals(_diagnosticRestoringCamera, c) && _seams.DiagnosticAvailable())
        {
            _diagnosticRestoringCamera = c;
            _optic.ReportOtherCameraRestore(c, count);
        }
        try
        {
            _seams.RestoreAll();
            _consumer.RecordOtherRestoration(count);
        }
        catch (Exception ex)
        {
            _seams.Fail(ex);
        }
        finally
        {
            _statistics.AddOther(_consumer.EndOtherCamera(start, inclusiveStart));
        }
    }

    #endregion

    #region Churn trace

    /// <summary>Whether a churn trace is armed.</summary>
    internal bool TraceActive => _trace != null;

    /// <summary>Whether the armed trace has recorded all its consumed queries.</summary>
    internal bool TraceComplete => _trace != null && _trace.Complete;

    /// <summary>Arms a churn trace for a number of consumed queries.</summary>
    /// <param name="label">The trace's label.</param>
    /// <param name="frames">The number of consumed queries to record.</param>
    /// <returns>The status line.</returns>
    /// <exception cref="InvalidOperationException">A trace is already armed.</exception>
    internal string StartTrace(string label, int frames)
    {
        if (_trace != null)
            throw new InvalidOperationException("Export existing trace first");
        _trace = new ChurnTrace(label, frames, _boxes.Capacity);
        return "Churn trace armed for " + _trace.Target + " consumed queries";
    }

    /// <summary>Opens the armed trace's frame for a consumed packet; the slot is the one its lanes are then classified against.</summary>
    /// <param name="slot">The consumed packet.</param>
    internal void TraceFrameBegin(QuerySlot slot)
    {
        var trace = _trace;
        if (trace == null)
            return;
        _traceSlot = slot;
        if (trace.Complete)
            return;
        trace.FrameBegin(slot, _host.DebugVisible, _confirmation.NativeJitterCycleFrames, _confirmation.EffectiveConfirmationQueries);
    }

    /// <summary>Records a lane's raw packet state in the armed trace, against the packet of the last <see cref="TraceFrameBegin"/>.</summary>
    /// <param name="index">The slot.</param>
    /// <param name="value">The lane's raw state.</param>
    internal void TraceClassification(int index, byte value) => _trace?.Classify(index, value, _traceSlot, _registry, _guards);

    private void TraceRetainedLane(int index)
    {
        if (QuerySlot.TryPacketRaw(_traceSlot, index, out int raw))
            TraceClassification(index, (byte)raw);
    }

    /// <summary>Exports and disarms the churn trace.</summary>
    /// <returns>The trace's summary, or "No trace" when none is armed.</returns>
    internal string ExportTrace()
    {
        var trace = _trace;
        if (trace == null)
            return "No trace";
        string summary = trace.Export(_registry, _boxes);
        _trace = null;
        return summary;
    }

    #endregion
}
