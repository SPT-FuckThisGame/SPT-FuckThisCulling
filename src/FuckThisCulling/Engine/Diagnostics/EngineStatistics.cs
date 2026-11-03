using FuckThisCulling.Overlay;

namespace FuckThisCulling.Engine;

/// <summary>
/// The engine's cumulative CPU timing accumulators and the builder of the overlay's per-frame <see cref="OverlayHistory.Input"/>.
/// </summary>
/// <remarks>
/// The root adds the already-measured spans of the prepare, consume, callback and other-camera paths; no new stopwatch, readback or state inspection runs in
/// a renderer loop. The overlay reads cumulative values and takes deltas. The components the counters come from are handed to <see cref="OverlayInput"/> per
/// call, so this object holds no reference to any of them. Main thread only.
/// </remarks>
internal sealed class EngineStatistics
{
    #region Accumulators

    /// <summary>Cumulative milliseconds spent in the query submit path.</summary>
    internal double OverlayPrepareMs { get; private set; }

    /// <summary>Cumulative milliseconds spent consuming results on the gameplay camera.</summary>
    internal double OverlayConsumeMs { get; private set; }

    /// <summary>Cumulative milliseconds spent in readback completion callbacks.</summary>
    internal double OverlayCallbackMs { get; private set; }

    /// <summary>Cumulative milliseconds spent restoring for other cameras.</summary>
    internal double OverlayOtherMs { get; private set; }

    /// <summary>Adds one submit path span.</summary>
    /// <param name="milliseconds">The measured span.</param>
    internal void AddPrepare(double milliseconds) => OverlayPrepareMs += milliseconds;

    /// <summary>Adds one gameplay-camera consume span.</summary>
    /// <param name="milliseconds">The measured span.</param>
    internal void AddConsume(double milliseconds) => OverlayConsumeMs += milliseconds;

    /// <summary>Adds one readback callback span.</summary>
    /// <param name="milliseconds">The measured span.</param>
    internal void AddCallback(double milliseconds) => OverlayCallbackMs += milliseconds;

    /// <summary>Adds one other-camera restore span.</summary>
    /// <param name="milliseconds">The measured span.</param>
    internal void AddOther(double milliseconds) => OverlayOtherMs += milliseconds;

    #endregion

    /// <summary>Builds the overlay's sample of the engine's cumulative counters and current hidden/eligible figures. Reads only.</summary>
    /// <param name="registry">The eligible counts per renderer kind.</param>
    /// <param name="ledger">The engine-owned hide counts per renderer kind.</param>
    /// <param name="gateHolds">The tracker whose held count is the PC gate's own hides.</param>
    /// <param name="suppression">The hide, restore and native-write counters.</param>
    /// <param name="shadows">The shadow policy's own native-write counter.</param>
    /// <param name="consumer">The accepted and held result counters.</param>
    /// <param name="pipeline">The GPU timing and the submit, busy and readback-error counters.</param>
    /// <param name="resultAge">The age in frames of the retained result.</param>
    /// <param name="hasResult">Whether a retained result exists, which gives <paramref name="resultAge"/> meaning.</param>
    internal OverlayHistory.Input OverlayInput(RendererRegistry registry, SuppressionLedger ledger, GateHoldTracker gateHolds, RendererSuppression suppression,
        ShadowProxyController shadows, ResultConsumer consumer, QueryPipeline pipeline, int resultAge, bool hasResult)
    {
        int engineHidden = ledger.SuppressedCount(0) + ledger.SuppressedCount(1) + ledger.SuppressedCount(2);
        int eligible = registry.EligibleCount(0) + registry.EligibleCount(1) + registry.EligibleCount(2);
        // Details the PC gate holds hidden are not drawn either. Clamped: a held detail can be an ineligible entry that is not in Eligible.
        int gateHidden = System.Math.Max(0, System.Math.Min(gateHolds.HeldCount, eligible - engineHidden));
        return new OverlayHistory.Input
        {
            Active = true,
            Prepare = OverlayPrepareMs,
            Consume = OverlayConsumeMs + OverlayOtherMs,
            Callback = OverlayCallbackMs,
            Gpu = pipeline.GpuTotalMs,
            GpuSamples = pipeline.GpuSamples,
            GpuEnabled = pipeline.GpuEnabled,
            Hides = suppression.HideTransitions,
            Reveals = suppression.RestoreTransitions,
            Writes = suppression.StateWrites + shadows.ShadowLodWrites,
            Accepted = consumer.Accepted,
            Held = consumer.Rejected,
            Submitted = pipeline.Submitted,
            Busy = pipeline.BusyDrops,
            Errors = pipeline.ReadbackErrors,
            Hidden = engineHidden + gateHidden,
            PcHidden = gateHidden,
            Eligible = eligible,
            Age = resultAge,
            HasResult = hasResult
        };
    }
}
