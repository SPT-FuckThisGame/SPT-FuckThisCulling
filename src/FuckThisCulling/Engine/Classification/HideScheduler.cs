using System;
using FuckThisCulling.Diagnostics;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The hide scheduler: it queues admitted slots for a hide, applies them under the per-frame budgets, and keeps the retry set of slots whose hide did
/// not take because something else holds the renderer disabled.
/// </summary>
/// <remarks>
/// <para>
/// Owns the per-frame budget counters, the retry cursor and the startup warm-up stamp; the enqueue stamp's generation is read from <see cref="PacketGuards"/>. The queue and the retry set
/// themselves live in <see cref="HideQueue"/>; the renderer writes go through <see cref="RendererSuppression"/>. It never references the slot
/// lifecycle: the pump loop is split so the consumer can validate dynamic geometry between <see cref="TryDequeue"/> and <see cref="ApplyHide"/>
/// (<c>while (TryDequeue(out slot, out valid)) { if (valid &amp;&amp; geometryStillValid(slot)) ApplyHide(slot); }</c>).
/// </para>
/// <para>
/// Deferred slot references (rule 3a): a queued slot carries the generation and registry version it was admitted under (stamp) and is purged by
/// <see cref="CancelHide"/> and <see cref="RemoveRetry"/> before its version changes; <see cref="TryDequeue"/> compares the stamp, and re-validates
/// desire, admission, ownership and box validity, before the caller mutates anything. Main thread only.
/// </para>
/// </remarks>
internal sealed class HideScheduler
{
    #region Construction

    // How long a retried slot waits between checks for an external re-enable, in unscaled seconds.
    private const float StatusCheckInterval = .25f;

    private readonly PluginSettings _settings;
    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    private readonly CandidateTable _candidates;
    private readonly HideQueue _queue;
    private readonly SuppressionLedger _ledger;
    private readonly AuditLanes _auditLanes;
    private readonly RendererSuppression _suppression;
    private readonly PacketGuards _guards;
    // Created late by the staged engine, like the suppression's; null until AttachDeltaCache.
    private VisibilityDeltaCache _deltaCache;

    /// <summary>Creates the scheduler with no per-slot storage: the queue and the retry set are <paramref name="queue"/>'s.</summary>
    /// <param name="settings">The plugin settings; every budget and the warm-up duration are read live.</param>
    /// <param name="registry">The slot registry the enqueue stamp and the retry pass read.</param>
    /// <param name="boxes">The query boxes whose validity gates a dequeued slot.</param>
    /// <param name="candidates">The classification table; a slot is queued, kept retrying and applied only while it is desired and admitted.</param>
    /// <param name="queue">The pending-hide FIFO and the retry set.</param>
    /// <param name="ledger">The suppression ledger; read only.</param>
    /// <param name="auditLanes">The audit lanes, re-synced after every queue or retry membership change.</param>
    /// <param name="suppression">The one writer of renderer flags for Hi-Z hides.</param>
    /// <param name="guards">The packet guards whose generation queued slots are stamped with and compared against.</param>
    internal HideScheduler(PluginSettings settings, RendererRegistry registry, QueryBoxes boxes, CandidateTable candidates, HideQueue queue, SuppressionLedger ledger, AuditLanes auditLanes, RendererSuppression suppression, PacketGuards guards)
    {
        _settings = settings;
        _registry = registry;
        _boxes = boxes;
        _candidates = candidates;
        _queue = queue;
        _ledger = ledger;
        _auditLanes = auditLanes;
        _suppression = suppression;
        _guards = guards;
    }

    /// <summary>
    /// Binds the delta cache the engine creates when the staged preparation allocates it. A slot whose raw state is already 3 (visible, proof void)
    /// is never queued.
    /// </summary>
    /// <param name="cache">The delta cache.</param>
    internal void AttachDeltaCache(VisibilityDeltaCache cache) => _deltaCache = cache;

    #endregion

    #region Frame state

    // hideAttempts counts hides actually applied this frame (MaxNewHidesPerFrame); queueVisits counts every dequeued entry (MaxHideQueueVisitsPerFrame).
    private int _budgetFrame = -1;
    private int _hideAttempts;
    private int _queueVisits;
    private int _statusChecks;
    private int _retryCursor;
    // The effective budgets of the current pump, captured by BeginPump before the retry pass.
    private int _pumpHideBudget;
    private int _pumpVisitBudget;
    private double _hideWarmupStartedAt = double.NaN;

    /// <summary>The number of status checks the retry pass made on slots whose hide did not take, since the engine last reset the counter.</summary>
    internal int ExternalDisabledChecks { get; private set; }

    /// <summary>Zeroes <see cref="ExternalDisabledChecks"/>; the engine does it at the start of every consume.</summary>
    internal void ResetDisabledChecks() => ExternalDisabledChecks = 0;

    /// <summary>
    /// Starts the frame's budgets. Returns false, and changes nothing, when the frame has already begun (the confirmation drain, the hide pump and
    /// the behind pump all call it, and only the first one of a frame resets the counters).
    /// </summary>
    /// <returns>True when a new frame began and the caller must reset its own per-frame counters too.</returns>
    internal bool BeginFrame()
    {
        int frame = Time.frameCount;
        if (_budgetFrame == frame)
            return false;
        _budgetFrame = frame;
        _hideAttempts = _queueVisits = _statusChecks = 0;
        return true;
    }

    #endregion

    #region Budgets

    /// <summary>The time the startup warm-up began, or NaN when it has not begun.</summary>
    internal double HideWarmupStartedAt => _hideWarmupStartedAt;

    /// <summary>Begins the startup hide warm-up at <paramref name="startedAt"/> (<c>Time.realtimeSinceStartupAsDouble</c>).</summary>
    /// <param name="startedAt">The warm-up's start on the real-time clock.</param>
    internal void StartWarmup(double startedAt) => _hideWarmupStartedAt = startedAt;

    /// <summary>Whether the startup warm-up is running: it began, and the live warm-up duration has not elapsed. A live duration of zero disables it.</summary>
    internal bool HideWarmupActive
    {
        get
        {
            double elapsed = Time.realtimeSinceStartupAsDouble - _hideWarmupStartedAt;
            return elapsed >= 0 && elapsed < _settings.StartupHideWarmupSeconds.Value;
        }
    }

    /// <summary>The hides a frame may apply: the base budget, raised to the startup budget while the warm-up is active.</summary>
    internal int EffectiveHideBudget
    {
        get
        {
            int budget = _settings.HideBudget.Value;
            if (HideWarmupActive)
                budget = Math.Max(budget, _settings.StartupMaxNewHidesPerFrame.Value);
            return budget;
        }
    }

    /// <summary>The queue entries a frame may examine; never below <see cref="EffectiveHideBudget"/>, so a hide-budget increase is never throttled by visits.</summary>
    internal int EffectiveQueueVisitBudget => Math.Max(_settings.HideQueueVisitBudget.Value, EffectiveHideBudget);

    #endregion

    #region Queue

    /// <summary>
    /// Queues an admitted slot for a hide. Does nothing when the slot is already queued, owned, retrying, no longer desired or admitted, or when the
    /// delta cache reports it visible (raw state 3). The slot is stamped with the current generation and registry version.
    /// </summary>
    /// <param name="slot">A registry slot.</param>
    internal void QueueHide(int slot)
    {
        if (QueueHideUnsynced(slot, RuntimeMeasurement.Active))
            _auditLanes.Sync(slot);
    }

    /// <summary>
    /// <see cref="QueueHide"/> without the audit-lane sync, which the caller owes after the slot's last change (<see cref="AuditLanes.SyncQueried"/>), and with
    /// the active capture handed in, so the changed-lane loop reads it once per consume.
    /// </summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="metrics">The active capture, or null; it must be <see cref="RuntimeMeasurement.Active"/>.</param>
    /// <returns>True when the slot was queued.</returns>
    internal bool QueueHideUnsynced(int slot, RuntimeMetrics metrics)
    {
        if (_queue.IsPending(slot) || _ledger.IsOwned(slot) || _queue.IsRetry(slot) || !_candidates.IsDesired(slot) || !_candidates.IsAdmitted(slot))
            return false;
        if (_deltaCache != null && _deltaCache.GetRawState(slot) == 3)
            return false;
        _queue.EnqueuePending(slot, _guards.Generation, _registry.Version(slot));
        if (metrics != null)
        {
            _queue.SetMetricEnqueue(slot, metrics.Id, metrics.CurrentFrame);
            metrics.Add(RuntimeMetrics.Counter.HideQueued);
        }
        return true;
    }

    /// <summary>Removes a queued slot, counting it as cancelled or, when the pump popped it, as dequeued. Does nothing for a slot that is not queued.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="dequeued">True when the pump is dequeuing the slot rather than a purge cancelling it.</param>
    internal void CancelHide(int slot, bool dequeued = false)
    {
        if (CancelHideUnsynced(slot, dequeued))
            _auditLanes.Sync(slot);
    }

    /// <summary><see cref="CancelHide"/> without the audit-lane sync, which the caller owes after the slot's last change.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="dequeued">True when the pump is dequeuing the slot rather than a purge cancelling it.</param>
    /// <returns>True when the slot was queued and has been removed.</returns>
    internal bool CancelHideUnsynced(int slot, bool dequeued = false)
    {
        if (!_queue.IsPending(slot))
            return false;
        RuntimeMeasurement.Active?.Add(dequeued ? RuntimeMetrics.Counter.HideDequeued : RuntimeMetrics.Counter.HideCancelled);
        _queue.RemovePending(slot);
        return true;
    }

    /// <summary>Cancels every queued hide, oldest first.</summary>
    internal void ClearPending()
    {
        while (_queue.PendingCount > 0)
            CancelHide(_queue.PendingHead);
    }

    #endregion

    #region Pump

    /// <summary>
    /// Begins a pump: captures the frame's effective hide and visit budgets. The caller has begun the frame (<see cref="BeginFrame"/>); the budgets
    /// are read here, before the retry pass, and held for the pump's loop.
    /// </summary>
    internal void BeginPump()
    {
        _pumpHideBudget = EffectiveHideBudget;
        _pumpVisitBudget = EffectiveQueueVisitBudget;
    }

    /// <summary>
    /// Observes a bounded set of retrying slots for an external re-enable. A still-disabled renderer never calls <see cref="RendererSuppression.Hide"/>
    /// and never counts as an apply operation; a renderer that is drawn again returns to the queue.
    /// </summary>
    internal void RunRetryPass()
    {
        int checkBudget = _settings.MaxExternalStatusChecksPerFrame.Value;
        int inspect = Math.Min(_queue.RetryCount, Math.Max(0, checkBudget - _statusChecks));
        var retryMetrics = RuntimeMeasurement.Active;
        // Constant within the frame; read on the first slot that reaches the status check, as before.
        float now = float.NaN;
        long retryStart = retryMetrics?.Begin() ?? 0;
        for (int checkedEntry = 0; checkedEntry < inspect && _queue.RetryCount > 0; checkedEntry++)
        {
            if (_retryCursor >= _queue.RetryCount)
                _retryCursor = 0;
            int index = _queue.RetryAt(_retryCursor);
            _statusChecks++;
            if (!_candidates.IsDesired(index) || !_candidates.IsAdmitted(index))
            {
                RemoveRetry(index);
                continue;
            }
            if (float.IsNaN(now))
                now = Time.unscaledTime;
            if (now < _queue.NextStatusCheck(index))
            {
                _retryCursor++;
                continue;
            }
            _queue.SetNextStatusCheck(index, now + StatusCheckInterval);
            ExternalDisabledChecks++;
            var r = _registry.Renderer(index);
            if (r != null && r.enabled && !r.forceRenderingOff && (_registry.GameObject(index) ?? r.gameObject).activeInHierarchy)
            {
                RemoveRetry(index);
                QueueHide(index);
            }
            else
            {
                _retryCursor++;
            }
        }
        if (retryMetrics != null)
        {
            retryMetrics.Elapsed(RuntimeMetrics.Counter.RetryMs, retryStart);
            retryMetrics.Add(RuntimeMetrics.Counter.RetryPasses);
        }
    }

    /// <summary>
    /// Pops the oldest queued slot while the pump's hide and visit budgets last, and charges a visit for it. Stale, invalid or externally disabled
    /// entries cost a visit but not the apply budget, so the queue drains fast to real hides.
    /// </summary>
    /// <param name="slot">The popped slot; -1 when it returns false.</param>
    /// <param name="valid">
    /// True when the slot's enqueue stamp (generation, registry version) still matches and it is still desired, admitted, unowned and has a valid box.
    /// The caller must still validate a dynamic slot's geometry before <see cref="ApplyHide"/>; an invalid pop is counted by the caller.
    /// </param>
    /// <returns>False when the queue is empty or a budget is spent; nothing was popped.</returns>
    internal bool TryDequeue(out int slot, out bool valid)
    {
        slot = _queue.PendingHead;
        valid = false;
        if (slot < 0 || _hideAttempts >= _pumpHideBudget || _queueVisits >= _pumpVisitBudget)
        {
            slot = -1;
            return false;
        }
        valid = _queue.PendingGeneration(slot) == _guards.Generation && _queue.PendingVersion(slot) == _registry.Version(slot) && _candidates.IsDesired(slot) && _candidates.IsAdmitted(slot) && !_ledger.IsOwned(slot) && _boxes.Valid(slot) == 1;
        _queue.RecordQueueAge(slot, false);
        CancelHide(slot, true);
        _queueVisits++;
        return true;
    }

    /// <summary>
    /// Hides a validated slot. An applied hide leaves the retry set and charges the hide budget; a hide that did not take (something else holds the
    /// renderer disabled) joins the retry set, which costs no budget.
    /// </summary>
    /// <param name="slot">A slot returned valid by <see cref="TryDequeue"/>, with its geometry validated.</param>
    internal void ApplyHide(int slot)
    {
        _suppression.Hide(slot, HideKind.Proven);
        if (_ledger.IsOwned(slot))
        {
            RemoveRetry(slot);
            _hideAttempts++;
        }
        else
        {
            AddRetry(slot);
        }
    }

    #endregion

    #region Retry set

    /// <summary>Removes the slot from the retry set. Does nothing when it is not retrying.</summary>
    /// <param name="slot">A registry slot.</param>
    internal void RemoveRetry(int slot)
    {
        if (RemoveRetryUnsynced(slot))
            _auditLanes.Sync(slot);
    }

    /// <summary>
    /// <see cref="RemoveRetry"/> without the audit-lane sync, which the caller owes after the slot's last change. The retry flag is tested before the slot's
    /// kind is read, so a slot that is not retrying never touches its registry record.
    /// </summary>
    /// <param name="slot">A registry slot.</param>
    /// <returns>True when the slot was retrying and has been removed.</returns>
    internal bool RemoveRetryUnsynced(int slot) => _queue.IsRetry(slot) && _queue.RemoveRetry(slot, _registry.Kind(slot));

    private void AddRetry(int slot)
    {
        if (!_queue.AddRetry(slot, _registry.Kind(slot)))
            return;
        _queue.SetNextStatusCheck(slot, Time.unscaledTime + StatusCheckInterval);
        _auditLanes.Sync(slot);
    }

    /// <summary>
    /// First step of the classification reset: clears every retry flag while each slot still holds its position in the retry set (the audit-lane sync
    /// that follows reads the flag, and the reset visits slots in list order). <see cref="ClearRetries"/> completes it.
    /// </summary>
    internal void RevokeRetries()
    {
        for (int position = 0; position < _queue.RetryCount; position++)
        {
            int index = _queue.RetryAt(position);
            _queue.RevokeRetry(index);
            _auditLanes.Sync(index);
        }
    }

    /// <summary>Second step of the classification reset: drops the retry set, its per-kind counters and the retry cursor.</summary>
    internal void ClearRetries()
    {
        _queue.ClearRetry();
        _retryCursor = 0;
    }

    #endregion
}
