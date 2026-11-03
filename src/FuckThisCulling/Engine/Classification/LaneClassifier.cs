namespace FuckThisCulling.Engine;

/// <summary>
/// The per-lane half of a consume: it walks the lanes the <see cref="VisibilityDeltaCache"/> reports as changed through the proof state (desired, waiting,
/// admitted, queued, owned) and restores the lanes that left proof. It owns the signed apply queue; every table is written through its owner
/// (<see cref="ConfirmationPolicy"/>, <see cref="HideScheduler"/>, <see cref="CandidateTable"/>, <see cref="RendererSuppression"/>, <see cref="BehindHides"/>,
/// <see cref="AuditLanes"/>). Main thread only; the lane loop allocates nothing.
/// </summary>
internal sealed class LaneClassifier
{
    #region Construction

    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    private readonly CandidateTable _candidates;
    private readonly HideQueue _hideQueue;
    private readonly SuppressionLedger _ledger;
    private readonly AuditLanes _auditLanes;
    private readonly PcFollowLanes _pcFollow;
    private readonly RendererSuppression _suppression;
    private readonly BehindHides _behind;
    private readonly HideScheduler _scheduler;
    private readonly ConfirmationPolicy _confirmation;
    private readonly BehindFollowLanes _follow;
    private readonly ConsumeStatistics _stats;
    // Created late by the staged engine; null until AttachDeltaCache.
    private VisibilityDeltaCache _deltaCache;
    // Signed slot indices (-slot - 1) of the lanes a consume restores after its classification loop.
    private int[] _applyQueue;

    /// <summary>Creates the classifier with no per-slot storage; <see cref="Allocate"/> sizes the apply queue.</summary>
    /// <param name="registry">The slot registry.</param>
    /// <param name="boxes">The query boxes whose validity gates a changed lane.</param>
    /// <param name="candidates">The proof table.</param>
    /// <param name="hideQueue">The pending-hide queue and retry set (read only).</param>
    /// <param name="ledger">The suppression ledger (read only).</param>
    /// <param name="auditLanes">The audit lanes, synced after each lane's classification.</param>
    /// <param name="pcFollow">The uncertain-follow lanes.</param>
    /// <param name="suppression">The one writer of renderer flags for Hi-Z hides.</param>
    /// <param name="behind">The off-screen behind hides.</param>
    /// <param name="scheduler">The hide scheduler.</param>
    /// <param name="confirmation">The admission policy.</param>
    /// <param name="follow">The follow-lane handler a follow lane's transition and a restore's hand-back run through.</param>
    /// <param name="stats">The consume timings and counters.</param>
    internal LaneClassifier(RendererRegistry registry, QueryBoxes boxes, CandidateTable candidates, HideQueue hideQueue, SuppressionLedger ledger, AuditLanes auditLanes,
        PcFollowLanes pcFollow, RendererSuppression suppression, BehindHides behind, HideScheduler scheduler, ConfirmationPolicy confirmation, BehindFollowLanes follow,
        ConsumeStatistics stats)
    {
        _registry = registry;
        _boxes = boxes;
        _candidates = candidates;
        _hideQueue = hideQueue;
        _ledger = ledger;
        _auditLanes = auditLanes;
        _pcFollow = pcFollow;
        _suppression = suppression;
        _behind = behind;
        _scheduler = scheduler;
        _confirmation = confirmation;
        _follow = follow;
        _stats = stats;
    }

    /// <summary>Sizes the apply queue to the slot capacity.</summary>
    /// <param name="capacity">The registry capacity.</param>
    internal void Allocate(int capacity) => _applyQueue = new int[capacity];

    /// <summary>Binds the delta cache the engine creates when the staged preparation allocates it.</summary>
    /// <param name="cache">The delta cache.</param>
    internal void AttachDeltaCache(VisibilityDeltaCache cache) => _deltaCache = cache;

    #endregion

    #region Classification

    /// <summary>
    /// Walks the changed lanes of the last scan through the proof state and queues the lanes that must be restored.
    /// </summary>
    /// <param name="data">The packet's words.</param>
    /// <param name="debugVisible">Whether the visible-debug overlay is on.</param>
    /// <param name="generation">The packet generation.</param>
    /// <returns>The number of lanes queued for <see cref="RestoreQueued"/>.</returns>
    internal int Classify(uint[] data, bool debugVisible, int generation)
    {
        var candidates = _candidates;
        var hideQueue = _hideQueue;
        var boxes = _boxes;
        var ledger = _ledger;
        int count = 0;
        int actionable = 0;
        for (int change = 0; change < _deltaCache.ChangedCount; change++)
        {
            int i = _deltaCache.ChangedIndices[change];
            if (i >= _registry.Count || boxes.Valid(i) != 1)
                continue;
            actionable++;
            byte state = _deltaCache.CurrentStates[change];
            candidates.SetLastState(i, state);
            // Transition does nothing for an owned uncertain/outside lane (the hide holds); skip the call so these lanes, most of a turn's
            // changes, never touch the renderer record.
            if (_pcFollow.IsFollow(i) && !debugVisible && (state <= 1 || !ledger.IsOwned(i)))
                _follow.Transition(i, state);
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
                {
                    _confirmation.AddWaiting(i);
                }
                else
                {
                    _scheduler.QueueHide(i);
                }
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
                _behind.Observe(i, state, behindFar, data, generation);
            _auditLanes.Sync(i);
        }
        _stats.SetActionable(actionable);
        return count;
    }

    /// <summary>Restores the lanes <see cref="Classify"/> queued, and hands each follow lane back to the follower.</summary>
    /// <param name="count">The queued lane count <see cref="Classify"/> returned.</param>
    /// <param name="debugVisible">Whether the visible-debug overlay is on.</param>
    internal void RestoreQueued(int count, bool debugVisible)
    {
        for (int i = 0; i < count; i++)
        {
            int restored = -_applyQueue[i] - 1;
            _suppression.Restore(restored);
            if (!debugVisible)
                _follow.AfterRestore(restored);
        }
    }

    #endregion
}
