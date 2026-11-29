using System;
using System.Collections.Generic;
using FuckThisCulling.Diagnostics;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The admission policy of the occlusion proof: which proven-occluded lanes wait for how many accepted samples before they may be hidden, when the
/// waiting FIFO drains into the hide queue, and the state that decides whether the whole proof is valid (the token of the last accepted sample, the
/// pending reconfirmation, the invalidation flag and the native jitter requirement the proof was gathered under).
/// </summary>
/// <remarks>
/// <para>
/// The per-slot proof state itself lives in <see cref="CandidateTable"/>; this component writes it at the statement positions the engine wrote the former
/// entry fields at, and keeps the <see cref="HeldMask"/> and the <see cref="AuditLanes"/> in step after every desired or waiting change (the changed-lane
/// loop of a consume uses the <c>…Unsynced</c> variants and syncs the audit lane once per lane). It enqueues
/// admitted slots through <see cref="HideScheduler"/> and never applies a hide itself. The caller owns the frame budget and the hold flag: it begins the
/// shared frame budget, skips <see cref="Drain"/> while new occlusion is held and decides what a policy change restores.
/// </para>
/// <para>
/// The deadline of a waiting slot is fixed at enqueue as the clock plus <see cref="EffectiveConfirmationQueries"/>; the FIFO head order assumes that
/// requirement is constant while a slot waits, which is not enforced (kata <c>t1we</c>). The age-expiry re-queue list is revalidated, not purged: a slot
/// retired and reused after it was recorded is re-checked by <see cref="HideScheduler.QueueHide"/> and the registered-slot bound of
/// <see cref="RequeueDesired"/>. Main thread only.
/// </para>
/// </remarks>
internal sealed class ConfirmationPolicy
{
    #region Construction

    private readonly CandidateTable _candidates;
    private readonly HideScheduler _scheduler;
    private readonly HeldMask _heldMask;
    private readonly AuditLanes _auditLanes;
    private readonly BehindHides _behind;
    // Bound by the engine when the staged allocation creates the delta cache; null before, which leaves a reset's cache step out.
    private VisibilityDeltaCache _deltaCache;
    // Slots the age expiry restored this pass; re-queued (not purged) so a still-desired admitted slot is hidden again within the hide budget.
    private readonly List<int> _expiredRequeue = [];
    private int _admissionToken = -1;
    private bool _reapplyDesired = true;
    private bool _reconfirmDesired;
    private bool _classificationInvalid;
    private int _confirmationAdmissions;
    private bool _validConfirmationSample;
    private int _confirmationVisits;
    private bool _confirmationObserved;
    private int _nativeJitterPhases;
    private int _nativeJitterCycleFrames;
    private int _effectiveConfirmationQueries;
    private long _classificationResets;

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

    /// <summary>Creates the policy. It owns no per-slot storage: every flag lives in <paramref name="candidates"/>.</summary>
    /// <param name="candidates">The proof table the admission state is written to.</param>
    /// <param name="scheduler">The hide scheduler an admitted slot is queued through, and whose pending and retry state a classification reset clears.</param>
    /// <param name="heldMask">The held/hidden GPU mirror synced after every desired change.</param>
    /// <param name="auditLanes">The audit lanes synced after every proof-state change.</param>
    /// <param name="behind">The off-screen behind hides, whose queues a classification reset clears.</param>
    internal ConfirmationPolicy(CandidateTable candidates, HideScheduler scheduler, HeldMask heldMask, AuditLanes auditLanes, BehindHides behind)
    {
        _candidates = candidates;
        _scheduler = scheduler;
        _heldMask = heldMask;
        _auditLanes = auditLanes;
        _behind = behind;
    }

    #endregion

    #region Proof state

    /// <summary>The token of the last accepted sample, or -1 when none counts. A sample with the same token never advances a proof.</summary>
    internal int AdmissionToken => _admissionToken;

    /// <summary>Records the token of the sample the proof was just advanced with.</summary>
    /// <param name="token">The sample's token, or -1 when there is no retained sample.</param>
    internal void SetAdmissionToken(int token) => _admissionToken = token;

    /// <summary>
    /// Records whether the sample being consumed counts as evidence. A slot that starts waiting under a valid sample begins with one occluded sample
    /// instead of none.
    /// </summary>
    /// <param name="valid">True for a fresh sample while new occlusion is not held.</param>
    internal void SetValidSample(bool valid) => _validConfirmationSample = valid;

    /// <summary>The accepted samples a new waiting slot needs before admission; at least 1 where it is used. Zero before the first consume.</summary>
    internal int EffectiveConfirmationQueries => _effectiveConfirmationQueries;

    /// <summary>Adopts the jitter requirement of the FPS camera for the proofs that start from now on.</summary>
    /// <param name="required">The accepted samples a new proof needs.</param>
    internal void SetEffectiveConfirmationQueries(int required) => _effectiveConfirmationQueries = required;

    /// <summary>Confirmation-queue visits (admissions) since the last <see cref="ResetVisits"/>.</summary>
    internal int ConfirmationVisits => _confirmationVisits;

    /// <summary>Zeroes <see cref="ConfirmationVisits"/>; the consumer does so at the start of every consume.</summary>
    internal void ResetVisits() => _confirmationVisits = 0;

    /// <summary>The number of classification resets since the engine was created.</summary>
    internal long ClassificationResets => _classificationResets;

    /// <summary>True once a packet-generation discard asked for the next consume to reset the classification.</summary>
    internal bool ClassificationInvalid => _classificationInvalid;

    /// <summary>Asks the next consume to reset the classification: the proof history no longer matches the packets in flight.</summary>
    internal void InvalidateClassification() => _classificationInvalid = true;

    #endregion

    #region Native jitter policy

    /// <summary>The number of distinct native jitter positions the proof was gathered under.</summary>
    internal int NativeJitterPhases => _nativeJitterPhases;

    /// <summary>The native jitter cycle length, in frames, last observed.</summary>
    internal int NativeJitterCycleFrames => _nativeJitterCycleFrames;

    /// <summary>True once <see cref="AcceptPolicy"/> stored a native jitter policy; until then <see cref="EffectiveConfirmationQueries"/> is zero.</summary>
    internal bool PolicyObserved => _confirmationObserved;

    /// <summary>
    /// Compares an observation of the native jitter policy with the stored one. Nothing counts as changed before the first <see cref="AcceptPolicy"/>.
    /// </summary>
    /// <param name="phases">The observed number of jitter positions.</param>
    /// <param name="cycle">The observed cycle length in frames.</param>
    /// <param name="required">The observed accepted-sample requirement.</param>
    /// <param name="positions">True when the set of jitter positions differs, which invalidates every proof; a longer cycle over the same positions only raises the
    /// requirement of new admissions.</param>
    /// <returns>True when any of the three values differs.</returns>
    internal bool PolicyChanged(int phases, int cycle, int required, out bool positions)
    {
        positions = _confirmationObserved && phases != _nativeJitterPhases;
        return positions || _confirmationObserved && (cycle != _nativeJitterCycleFrames || required != _effectiveConfirmationQueries);
    }

    /// <summary>Stores an observation of the native jitter policy as the current one.</summary>
    /// <param name="phases">The observed number of jitter positions.</param>
    /// <param name="cycle">The observed cycle length in frames.</param>
    /// <param name="required">The observed accepted-sample requirement.</param>
    internal void AcceptPolicy(int phases, int cycle, int required)
    {
        _nativeJitterPhases = phases;
        _nativeJitterCycleFrames = cycle;
        _effectiveConfirmationQueries = required;
        _confirmationObserved = true;
    }

    #endregion

    #region Desired and waiting

    /// <summary>Marks a slot as proven occluded at least once and syncs the held mask and the audit lane. No-op when it already is.</summary>
    /// <param name="slot">The slot.</param>
    internal void AddDesired(int slot)
    {
        if (AddDesiredUnsynced(slot))
            _auditLanes.Sync(slot);
    }

    /// <summary><see cref="AddDesired"/> without the audit-lane sync, which the caller owes after the slot's last change (<see cref="AuditLanes.SyncQueried"/>). The held mask is synced.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>False (and no change) when the slot was already desired.</returns>
    internal bool AddDesiredUnsynced(int slot)
    {
        if (!_candidates.AddDesired(slot))
            return false;
        _heldMask.Sync(slot);
        return true;
    }

    /// <summary>Withdraws the desired mark of a slot and syncs the held mask and the audit lane. No-op when it is not desired.</summary>
    /// <param name="slot">The slot.</param>
    internal void RemoveDesired(int slot)
    {
        if (RemoveDesiredUnsynced(slot))
            _auditLanes.Sync(slot);
    }

    /// <summary><see cref="RemoveDesired"/> without the audit-lane sync, which the caller owes after the slot's last change. The held mask is synced.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>False (and no change) when the slot was not desired.</returns>
    internal bool RemoveDesiredUnsynced(int slot)
    {
        if (!_candidates.RemoveDesired(slot))
            return false;
        _heldMask.Sync(slot);
        return true;
    }

    /// <summary>
    /// Starts the confirmation of a slot: it waits at the FIFO tail for <see cref="EffectiveConfirmationQueries"/> accepted samples. No-op when it already
    /// waits or is admitted.
    /// </summary>
    /// <param name="slot">The slot.</param>
    internal void AddWaiting(int slot)
    {
        if (!CanStartWaiting(slot))
            return;
        StartWaiting(slot, Time.frameCount, Metrics);
        _auditLanes.Sync(slot);
    }

    /// <summary>
    /// <see cref="AddWaiting"/> for the changed-lane loop: no audit-lane sync (the caller owes it after the slot's last change) and the consume's frame
    /// number and capture handed in, so a lane does not read <c>Time.frameCount</c> and the active capture itself.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="frame">The current <c>Time.frameCount</c>, stamped as the proof's start frame.</param>
    /// <param name="metrics">The active capture, or null; it must be <see cref="RuntimeMeasurement.Active"/>.</param>
    internal void AddWaitingUnsynced(int slot, int frame, RuntimeMetrics metrics)
    {
        if (CanStartWaiting(slot))
            StartWaiting(slot, frame, metrics);
    }

    private bool CanStartWaiting(int slot) => !_candidates.IsWaiting(slot) && !_candidates.IsAdmitted(slot);

    private void StartWaiting(int slot, int frame, RuntimeMetrics metrics)
    {
        var candidates = _candidates;
        int required = Math.Max(1, _effectiveConfirmationQueries);
        candidates.EnqueueWaiting(slot, required);
        candidates.SetCensusProofStartFrame(slot, frame);
        if (metrics != null)
            candidates.SetMetricProof(slot, metrics.Id, metrics.CurrentFrame);
        candidates.SetOccludedSamples(slot, _validConfirmationSample ? 1 : 0);
    }

    /// <summary>Cancels the confirmation of a slot, wherever it stands in the FIFO, and syncs the audit lane. No-op when it is not waiting.</summary>
    /// <param name="slot">The slot.</param>
    internal void RemoveWaiting(int slot)
    {
        if (_candidates.DequeueWaiting(slot))
            _auditLanes.Sync(slot);
    }

    /// <summary><see cref="RemoveWaiting"/> without the audit-lane sync, which the caller owes after the slot's last change.</summary>
    /// <param name="slot">The slot.</param>
    internal void RemoveWaitingUnsynced(int slot) => _candidates.DequeueWaiting(slot);

    /// <summary>Restarts the proof of every desired slot: a rejected pose breaks the temporal proof, not registry membership. Clears the pending request.</summary>
    internal void ReconfirmDesired()
    {
        if (!_reconfirmDesired)
            return;
        var candidates = _candidates;
        // A rejected pose breaks the temporal proof, not registry
        // membership. Reconfirm only previously occluded candidates;
        // leave packed state/frustum counts and visible lanes intact.
        for (int position = 0; position < candidates.DesiredCount; position++)
        {
            int index = candidates.DesiredAt(position);
            RemoveWaiting(index);
            candidates.SetAdmitted(index, false);
            candidates.SetOccludedSamples(index, 0);
            AddWaiting(index);
        }
        _reconfirmDesired = false;
    }

    /// <summary>Asks the next consume to restart the proof of every desired slot (<see cref="ReconfirmDesired"/>).</summary>
    internal void RequestReconfirm() => _reconfirmDesired = true;

    #endregion

    #region Drain

    /// <summary>Starts a new frame's budget. Called from the engine's once-per-frame suppression budget reset.</summary>
    internal void BeginFrame() => _confirmationAdmissions = 0;

    /// <summary>
    /// Admits the waiting slots whose deadline the confirmation clock has reached and queues them for hiding. Admission shares the hide budget with the
    /// pump, so a mature cohort never admits more than one frame's hides.
    /// </summary>
    /// <param name="budget">The effective hide budget of this frame.</param>
    internal void Drain(int budget)
    {
        var candidates = _candidates;
        // Deadlines are FIFO: each accepted sample shares one clock and
        // the confirmation policy is fixed within a proof generation.
        // Only mature candidates are visited; admission shares the hide
        // budget instead of walking every waiting renderer every query.
        while (candidates.WaitingCount > 0 && _confirmationAdmissions < budget)
        {
            int index = candidates.ConfirmationHead;
            if (candidates.ConfirmationDeadline(index) > candidates.ConfirmationClock)
                break;
            _confirmationAdmissions++;
            _confirmationVisits++;
            Metrics?.Add(RuntimeMetrics.Counter.ConfirmationAdmissions);
            var metrics = Metrics;
            if (metrics != null)
            {
                if (candidates.MetricProofSession(index) == metrics.Id)
                {
                    metrics.Add(RuntimeMetrics.Counter.ProofAdmissionAgeFrames, metrics.CurrentFrame - candidates.MetricProofFrame(index));
                    metrics.Add(RuntimeMetrics.Counter.ProofAdmissionAgeSamples);
                }
                else
                {
                    metrics.Add(RuntimeMetrics.Counter.ProofAdmissionAgeUnknown);
                }
            }
            candidates.SetOccludedSamples(index, Math.Max(1, _effectiveConfirmationQueries));
            candidates.SetAdmitted(index, true);
            RemoveWaiting(index);
            _scheduler.QueueHide(index);
        }
    }

    #endregion

    #region Requeue

    /// <summary>Asks the next pump to queue every desired slot again (<see cref="RequeueDesired"/>), without clearing the expired list.</summary>
    internal void RequestReapply() => _reapplyDesired = true;

    /// <summary>Asks the next pump to queue every desired slot again and forgets the expired list, which that full pass covers.</summary>
    internal void ResetRequeue()
    {
        _reapplyDesired = true;
        _expiredRequeue.Clear();
    }

    /// <summary>
    /// Reserves room for one expiry pass. A hide budget larger than the list's capacity grows it once, so recording the restored slots allocates nothing
    /// in steady state.
    /// </summary>
    /// <param name="count">The number of slots the pass is about to restore.</param>
    internal void BeginExpiry(int count)
    {
        if (_expiredRequeue.Capacity < count)
            _expiredRequeue.Capacity = count;
    }

    /// <summary>Records a slot the age expiry just restored so a still-desired admitted slot is hidden again by the next <see cref="RequeueDesired"/>.</summary>
    /// <param name="slot">The restored slot.</param>
    internal void RecordExpired(int slot) => _expiredRequeue.Add(slot);

    /// <summary>
    /// The desired re-queue of the pump: after a full request every desired slot is queued, otherwise only the slots the age expiry restored. Queueing
    /// revalidates desire and admission, so a stale entry costs nothing.
    /// </summary>
    /// <param name="registered">The number of registered slots; a recorded slot at or beyond it is skipped.</param>
    internal void RequeueDesired(int registered)
    {
        var candidates = _candidates;
        if (_reapplyDesired)
        {
            Metrics?.Add(RuntimeMetrics.Counter.DesiredRequeuePasses);
            Metrics?.Add(RuntimeMetrics.Counter.DesiredRequeueVisits, candidates.DesiredCount);
            for (int position = 0; position < candidates.DesiredCount; position++)
                _scheduler.QueueHide(candidates.DesiredAt(position));
            _reapplyDesired = false;
            _expiredRequeue.Clear();
        }
        else if (_expiredRequeue.Count > 0)
        {
            // Age expiry re-queues only what it restored; QueueHide revalidates desire/admission.
            Metrics?.Add(RuntimeMetrics.Counter.DesiredRequeuePasses);
            Metrics?.Add(RuntimeMetrics.Counter.DesiredRequeueVisits, _expiredRequeue.Count);
            foreach (int index in _expiredRequeue)
            {
                if (index < registered)
                    _scheduler.QueueHide(index);
            }

            _expiredRequeue.Clear();
        }
    }

    #endregion

    #region Reset

    /// <summary>Binds the engine's delta cache, whose classification a reset drops. Called where the cache is created; null before, which a reset skips.</summary>
    /// <param name="cache">The delta cache.</param>
    internal void AttachDeltaCache(VisibilityDeltaCache cache) => _deltaCache = cache;

    /// <summary>
    /// Drops the whole proof: every desired, waiting and retrying slot, the pending hides and behind queues, the confirmation FIFO and clock, the frustum
    /// counters and the last states, and the delta cache's classification. Ownership is untouched. The next pump re-queues every desired slot.
    /// </summary>
    internal void ResetClassification()
    {
        _classificationResets++;
        _classificationInvalid = false;
        _reconfirmDesired = false;
        _deltaCache?.Reset();
        _scheduler.ClearPending();
        _behind.Clear();
        _admissionToken = -1;
        var candidates = _candidates;
        for (int position = 0; position < candidates.DesiredCount; position++)
        {
            int index = candidates.DesiredAt(position);
            candidates.RevokeDesired(index);
            candidates.SetAdmitted(index, false);
            _heldMask.Sync(index);
            candidates.SetOccludedSamples(index, 0);
            _auditLanes.Sync(index);
        }
        _scheduler.RevokeRetries();
        for (int position = 0; position < candidates.WaitingCount; position++)
        {
            int index = candidates.WaitingAt(position);
            candidates.RevokeWaiting(index);
            _auditLanes.Sync(index);
        }
        candidates.ClearDesired();
        _scheduler.ClearRetries();
        candidates.ClearWaiting();
        candidates.ResetConfirmation();
        _confirmationAdmissions = 0;
        _validConfirmationSample = false;
        candidates.ClearInFrustum();
        candidates.ResetLastStates();
        _reapplyDesired = true;
        _expiredRequeue.Clear();
    }

    #endregion
}
