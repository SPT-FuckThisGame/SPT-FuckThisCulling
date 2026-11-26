using System;
using System.Diagnostics;
using FuckThisCulling.Diagnostics;

namespace FuckThisCulling.Engine;

/// <summary>
/// The end-of-pump sequence of a consume: the confirmation drain, the pending-hide queue, the behind queue, the gate-hold catch-up and the LOD disables, and
/// the full restore the engine hands in. It times each step into the <see cref="ConsumeStatistics"/>. Whether new occlusion is held is the consumer's
/// state, so every entry point takes it as an argument. Main thread only.
/// </summary>
internal sealed class SuppressionPump
{
    #region Construction

    private readonly RendererRegistry _registry;
    private readonly HideScheduler _scheduler;
    private readonly ConfirmationPolicy _confirmation;
    private readonly BehindHides _behind;
    // Validates a dequeued hide's geometry.
    private readonly SlotLifecycle _lifecycle;
    private readonly DisabledLodController _disabledLods;
    private readonly GateHoldTracker _gateHoldTracker;
    private readonly BehindFollowLanes _follow;
    private readonly PreservedShadowSweep _shadowSweep;
    private readonly ConsumeStatistics _stats;
    // Full restore: it spans the engine root's freeze and packet generation. Replaced when those leave the engine root.
    private readonly Action _restoreAll;

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

    /// <summary>Creates the pump.</summary>
    /// <param name="registry">The slot registry.</param>
    /// <param name="scheduler">The hide scheduler.</param>
    /// <param name="confirmation">The admission policy whose drain the pump runs.</param>
    /// <param name="behind">The off-screen behind hides.</param>
    /// <param name="lifecycle">The slot lifecycle: it validates a dequeued hide's geometry.</param>
    /// <param name="disabledLods">The LODGroup disable state machine.</param>
    /// <param name="gateHoldTracker">The gate-hold observer whose catch-up replay ends the pump.</param>
    /// <param name="follow">The follow-lane handler that drains the behind queue.</param>
    /// <param name="shadowSweep">The preserved-shadow sweep stepped once per pump.</param>
    /// <param name="stats">The consume timings and counters.</param>
    /// <param name="restoreAll">The engine's full restore.</param>
    internal SuppressionPump(RendererRegistry registry, HideScheduler scheduler, ConfirmationPolicy confirmation, BehindHides behind, SlotLifecycle lifecycle,
        DisabledLodController disabledLods, GateHoldTracker gateHoldTracker, BehindFollowLanes follow, PreservedShadowSweep shadowSweep, ConsumeStatistics stats, Action restoreAll)
    {
        _registry = registry;
        _scheduler = scheduler;
        _confirmation = confirmation;
        _behind = behind;
        _lifecycle = lifecycle;
        _disabledLods = disabledLods;
        _gateHoldTracker = gateHoldTracker;
        _follow = follow;
        _shadowSweep = shadowSweep;
        _stats = stats;
        _restoreAll = restoreAll;
    }

    #endregion

    #region Pump

    /// <summary>Runs the suppression pump for a result that was already decoded: the confirmation drain (unless held) and the hide pump.</summary>
    /// <param name="ctx">The engine-root values.</param>
    /// <param name="holdNewOcclusion">Whether new occlusion is held.</param>
    internal void PumpSuppression(in ConsumeContext ctx, bool holdNewOcclusion)
    {
        if (!ctx.DebugVisible && !holdNewOcclusion)
            DrainTimedConfirmations(holdNewOcclusion);
        ApplyTimedSuppression(in ctx, holdNewOcclusion);
    }

    /// <summary>Runs the hide pump and records its time, net of the restores it made, into <see cref="ConsumeStatistics.HideApplyMs"/>.</summary>
    /// <param name="ctx">The engine-root values.</param>
    /// <param name="holdNewOcclusion">Whether new occlusion is held.</param>
    internal void ApplyTimedSuppression(in ConsumeContext ctx, bool holdNewOcclusion)
    {
        double before = _stats.RestoreMs;
        long start = Stopwatch.GetTimestamp();
        PumpSuppressionOnly(in ctx, holdNewOcclusion);
        double elapsed = Math.Max(0, ConsumeStatistics.MillisecondsSince(start) - (_stats.RestoreMs - before));
        _stats.AddHideApply(elapsed);
        Metrics?.Duration(RuntimeMetrics.Counter.HideApplyMs, elapsed);
        Metrics?.Add(RuntimeMetrics.Counter.HideApplyCalls);
    }

    // The end-of-pump sequence: the pending-hide queue, the behind queue, the gate-hold catch-up and the LOD disables.
    private void PumpSuppressionOnly(in ConsumeContext ctx, bool holdNewOcclusion)
    {
        if (ctx.DebugVisible)
        {
            RestoreAllMeasured();
            return;
        }
        StepPreservedShadows(in ctx);
        if (holdNewOcclusion)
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
        ApplyDisabledLods(in ctx, holdNewOcclusion);
    }

    private void BeginSuppressionBudget()
    {
        if (!_scheduler.BeginFrame())
            return;
        _confirmation.BeginFrame();
        _behind.BeginFrame();
    }

    private void DrainConfirmations(bool holdNewOcclusion)
    {
        if (holdNewOcclusion)
            return;
        BeginSuppressionBudget();
        _confirmation.Drain(_scheduler.EffectiveHideBudget);
    }

    /// <summary>Drains the confirmations (unless new occlusion is held) and records the drain's time.</summary>
    /// <param name="holdNewOcclusion">Whether new occlusion is held.</param>
    internal void DrainTimedConfirmations(bool holdNewOcclusion)
    {
        long start = Stopwatch.GetTimestamp();
        DrainConfirmations(holdNewOcclusion);
        double elapsed = ConsumeStatistics.MillisecondsSince(start);
        _stats.AddConfirmation(elapsed);
        Metrics?.Duration(RuntimeMetrics.Counter.ConfirmationMs, elapsed);
        Metrics?.Add(RuntimeMetrics.Counter.ConfirmationCalls);
    }

    private void RestoreAllMeasured()
    {
        long start = Stopwatch.GetTimestamp();
        _restoreAll();
        double elapsed = ConsumeStatistics.MillisecondsSince(start);
        _stats.AddRestore(elapsed);
        Metrics?.Duration(RuntimeMetrics.Counter.RestoreMs, elapsed);
        Metrics?.Add(RuntimeMetrics.Counter.RestoreCalls);
    }

    /// <summary>Restores everything the engine owns, timed into <see cref="ConsumeStatistics.RestoreMs"/>, and reports that time as the whole apply phase.</summary>
    internal void RestoreAllApplied()
    {
        RestoreAllMeasured();
        _stats.SetApplyToRestore();
    }

    // Slow queue pump, after the normal hide pump. The caller has already excluded debug-visible and hold-new-occlusion consumes.
    private void ApplyBehindHides(in ConsumeContext ctx)
    {
        if (!_behind.Active || _behind.QueuedCount == 0 || ctx.Frozen || ctx.Disposed || ctx.Invalid)
            return;
        BeginSuppressionBudget();
        _follow.DrainBehindQueue(in ctx);
    }

    #endregion

    #region Preserved shadows

    // The sweep converts existing hides only, so it neither needs new occlusion proof nor waits for it: it runs before the hold-new-occlusion exit, which a
    // walking camera hits constantly. A frozen, disposed or failed engine writes nothing.
    private void StepPreservedShadows(in ConsumeContext ctx)
    {
        if (ctx.Frozen || ctx.Disposed || ctx.Invalid)
            return;
        _shadowSweep.Step();
    }

    #endregion

    #region Gate hold and LOD disables

    // The catch-up replay of gate hides lives in GateHoldTracker; a disposed engine never runs it.
    private void StepDisabledLodCatchup(in ConsumeContext ctx)
    {
        if (ctx.Disposed)
            return;
        _gateHoldTracker.StepCatchup();
    }

    private void ApplyDisabledLods(in ConsumeContext ctx, bool holdNewOcclusion)
    {
        if (DisabledLodApplyBlocked(in ctx, holdNewOcclusion))
            return;
        _disabledLods.Apply();
    }

    /// <summary>Whether a LOD disable must not run now: debug-visible, new occlusion held, frozen, disposed or failed. The census reports it as "apply-guard".</summary>
    /// <param name="ctx">The engine-root values.</param>
    /// <param name="holdNewOcclusion">Whether new occlusion is held.</param>
    internal bool DisabledLodApplyBlocked(in ConsumeContext ctx, bool holdNewOcclusion) =>
        ctx.DebugVisible || holdNewOcclusion || ctx.Frozen || ctx.Disposed || ctx.Invalid;

    #endregion
}
