using System;
using System.Collections.Generic;
using FuckThisCulling.Diagnostics;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The write side of hidden-LOD disabling: the dwell queue, the active (disabled) list, the audit cursors, the counters and every <c>LODGroup.enabled</c>
/// write (each followed by <see cref="NativeWriteTrace.Record"/>). Together with <see cref="DisabledLodController"/> and <see cref="LodGroupResolver"/> it is
/// the only writer of <see cref="DisabledLodGroup"/>. A disabled group draws every level of any drawable member, so every release runs before the member
/// it protects can draw; releases are immediate and unbudgeted, new disables are budgeted. Main thread only.
/// </summary>
internal sealed class LodGroupSwitch
{
    private readonly bool _disableLods;
    private readonly GateHoldTable _gateHolds;
    private readonly LodMembership _membership;
    private readonly List<DisabledLodGroup> _active = [];
    private readonly List<DisabledLodGroup> _queue = [];
    // Groups RestoreAll released while gate-held members may still complete them.
    private readonly List<DisabledLodGroup> _restored = [];
    private int _queueHead, _budgetFrame = -1, _attempts, _validations;
    private int _auditCursor, _membershipCursor;
    // Realtime at which the next membership pass is due; 0 makes the first pass run on the first audit that finds an active group.
    private float _nextMembershipPassAt;

    #region Construction

    /// <summary>
    /// Creates the switch with an empty queue and no active group.
    /// </summary>
    /// <param name="membership">The hidden-member predicates and the gate queries.</param>
    /// <param name="gateHolds">The slots the PC gate holds hidden; read by <see cref="ReleaseAll"/>.</param>
    /// <param name="disableLods">The captured <c>DisableHiddenLodGroups</c> setting. When false every method is inert.</param>
    internal LodGroupSwitch(LodMembership membership, GateHoldTable gateHolds, bool disableLods)
    {
        _membership = membership;
        _gateHolds = gateHolds;
        _disableLods = disableLods;
    }

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

    #endregion

    #region Counters

    /// <summary>The number of groups currently disabled.</summary>
    internal int DisabledGroupCount => _active.Count;

    /// <summary>The number of tracked groups that can never be disabled.</summary>
    internal int IneligibleGroupCount { get; private set; }

    /// <summary>Group disables written.</summary>
    internal long Applies { get; private set; }

    /// <summary>Group releases: a write, a relinquish or a destroyed drop. <see cref="Relinquished"/> is the subset that found the group already enabled.</summary>
    internal long Releases { get; private set; }

    /// <summary>Releases triggered by the audit or membership revalidation.</summary>
    internal long AuditReleases { get; private set; }

    /// <summary>The releases that found the group already enabled and wrote nothing.</summary>
    internal long Relinquished { get; private set; }

    #endregion

    #region Group state machine

    /// <summary>
    /// Releases the group and marks it ineligible for good (first cause wins).
    /// </summary>
    /// <param name="g">The group.</param>
    /// <param name="reason">The ineligibility cause, for census diagnostics.</param>
    internal void Invalidate(DisabledLodGroup g, string reason = "other")
    {
        Release(g);
        if (g.ineligible)
            return;
        g.ineligible = true;
        g.ineligibleReason = reason;
        IneligibleGroupCount++;
    }

    /// <summary>
    /// Starts the dwell of a complete (all colour and shadow members hidden) enabled group; a no-op for a group that is disabled, ineligible or not
    /// completely hidden. A group still holding a queue slot after a cancel keeps it: <see cref="Apply"/> moves it to its real position lazily instead
    /// of scanning the queue.
    /// </summary>
    /// <param name="g">The group.</param>
    internal void QueueGroup(DisabledLodGroup g)
    {
        if (g.disabled || g.ineligible || g.hidden != g.members.Length || g.shadowHidden != g.shadowMembers.Length)
            return;
        if (g.queued && g.hiddenSince >= 0f)
            return;
        float now = Time.realtimeSinceStartup;
        g.hiddenSince = now;
        if (g.queued)
            return;
        g.queued = true;
        g.queuedAt = now;
        _queue.Add(g);
    }

    /// <summary>
    /// Marks a group dropped from tracking: it stops counting as ineligible and any stale queue slot is skipped through the ineligible flag.
    /// </summary>
    /// <param name="g">A group that was already released.</param>
    internal void MarkForgotten(DisabledLodGroup g)
    {
        if (g.ineligible)
            IneligibleGroupCount--;
        // Stale queue slots are skipped through the ineligible flag.
        g.ineligible = true;
        g.ineligibleReason = "forgotten";
    }

    /// <summary>
    /// Re-enables the group if the controller disabled it, relinquishing without a write when someone else already enabled it. Immediate and unbudgeted.
    /// Never writes <c>enabled=false</c> over (or <c>true</c> onto) a state someone else changed.
    /// </summary>
    /// <param name="g">The group.</param>
    internal void Release(DisabledLodGroup g)
    {
        if (!_disableLods || !g.disabled)
            return;
        g.disabled = false;
        int index = g.activeIndex, last = _active.Count - 1;
        var moved = _active[last];
        _active[index] = moved;
        moved.activeIndex = index;
        _active.RemoveAt(last);
        g.activeIndex = -1;
        if (_auditCursor >= _active.Count)
            _auditCursor = 0;
        Releases++;
        Metrics?.Add(RuntimeMetrics.Counter.DisabledLodReleased);
        var group = g.group;
        try
        {
            if (group == null)
                return; // Destroyed with its scene: nothing left to restore.
            if (group.enabled)
            {
                // Someone else enabled it: relinquish, no write.
                Relinquished++;
                Metrics?.Add(RuntimeMetrics.Counter.DisabledLodRelinquished);
                return;
            }
            group.enabled = true;
            NativeWriteTrace.Record(group, NativeWriteTrace.LodGroupEnabled, 1);
        }
        catch (Exception error)
        {
            if (!g.ineligible)
            {
                g.ineligible = true;
                g.ineligibleReason = "setter-exception:" + error.GetType().Name;
                IneligibleGroupCount++;
            }
            Log.WarningOnce(
                "lodgroup-setter:" + group.GetInstanceID(),
                "Re-enabling LODGroup (instance " + group.GetInstanceID() + ") threw " + error.GetType().Name + ": " + error.Message + "; the group is left ineligible for hidden-LOD disabling.");
        }
    }

    #endregion

    #region Release and requeue

    /// <summary>
    /// Re-enables every disabled group and drops the dwell queue. Idempotent.
    /// </summary>
    /// <param name="requeue">RestoreAll keeps the groups that were disabled or dwelling so gate-held members (which RestoreAll does not reveal) can complete them again after a fresh dwell; see <see cref="RequeueRestored"/>.</param>
    internal void ReleaseAll(bool requeue = false)
    {
        if (!_disableLods)
            return;
        bool keep = requeue && _gateHolds.HeldCount > 0;
        while (_active.Count > 0)
        {
            var active = _active[^1];
            if (keep)
                _restored.Add(active);
            Release(active);
        }
        for (int i = _queueHead; i < _queue.Count; i++)
        {
            var g = _queue[i];
            if (keep && g.hiddenSince >= 0f)
                _restored.Add(g);
            g.queued = false;
            g.hiddenSince = -1f;
        }
        _queue.Clear();
        _queueHead = 0;
    }

    /// <summary>
    /// Re-queues the groups the last <see cref="ReleaseAll"/> kept, for a fresh dwell.
    /// </summary>
    internal void RequeueRestored()
    {
        if (_restored.Count == 0)
            return;
        foreach (var g in _restored)
            QueueGroup(g);
        _restored.Clear();
    }

    #endregion

    #region Apply and audit

    // Round-robin over active groups. Swap removal in Release leaves the next unchecked group at the cursor.
    private void Audit()
    {
        int count = Math.Min(DisabledLodController.AuditGroupsPerFrame, _active.Count);
        for (int visited = 0; visited < count && _active.Count > 0; visited++)
        {
            if (_auditCursor >= _active.Count)
                _auditCursor = 0;
            var g = _active[_auditCursor];
            bool release = false, invalidate = false;
            try
            {
                // Managed counters first; the natives (enabled, activeInHierarchy, per-member flags) only when those agree.
                // group.enabled==true: externally re-enabled, so release relinquishes without a write.
                release = g.ineligible || g.hidden != g.members.Length || g.shadowHidden != g.shadowMembers.Length ||
                    g.group == null || g.group.enabled || !g.go.activeInHierarchy || !_membership.MembersHidden(g);
            }
            catch
            {
                release = invalidate = true;
            }
            if (release)
            {
                if (invalidate)
                    Invalidate(g, "audit-exception");
                else
                    Release(g);
                AuditReleases++;
                Metrics?.Add(RuntimeMetrics.Counter.DisabledLodAuditReleased);
            }
            else if (++_auditCursor >= _active.Count)
            {
                _auditCursor = 0;
            }
        }
        // GetLODs allocates, so membership is revalidated on its own slower cursor covering every active group, paced by realtime instead of by frame
        // (see MembershipCheckIntervalSeconds). The next pass is due one interval from now, so a hitch never causes a catch-up burst.
        if (_active.Count == 0)
            return;
        float now = Time.realtimeSinceStartup;
        if (now < _nextMembershipPassAt)
            return;
        _nextMembershipPassAt = now + DisabledLodController.MembershipCheckIntervalSeconds;
        int checks = Math.Min(DisabledLodController.MembershipChecksPerFrame, _active.Count);
        for (int visited = 0; visited < checks && _active.Count > 0; visited++)
        {
            if (_membershipCursor >= _active.Count)
                _membershipCursor = 0;
            var g = _active[_membershipCursor];
            bool valid;
            string failure = null;
            try
            {
                valid = g.group != null && _membership.ValidateMembers(g);
            }
            catch (Exception error)
            {
                valid = false;
                failure = error.GetType().Name;
            }
            if (valid)
            {
                g.membershipValidatedAt = now;
                if (++_membershipCursor >= _active.Count)
                    _membershipCursor = 0;
                continue;
            }
            if (failure != null)
                Log.InfoOnce("lodgroup-membership:" + failure, "Hidden-LOD membership validation threw " + failure + "; the group is released and left ineligible.");
            Invalidate(g, failure == null ? "membership-changed" : "membership-exception:" + failure);
            AuditReleases++;
            Metrics?.Add(RuntimeMetrics.Counter.DisabledLodAuditReleased);
        }
    }

    /// <summary>
    /// Runs the once-per-frame audit and disables due groups within the per-frame budget, in dwell-start order. The caller guards the engine states in
    /// which nothing may be disabled (debug visible, held occlusion, frozen, disposed, invalid).
    /// </summary>
    internal void Apply()
    {
        if (!_disableLods)
            return;
        int frame = Time.frameCount;
        if (_budgetFrame != frame)
        {
            _budgetFrame = frame;
            _attempts = 0;
            _validations = 0;
            Audit();
        }
        float now = _queueHead < _queue.Count ? Time.realtimeSinceStartup : 0f;
        while (_queueHead < _queue.Count && _attempts < DisabledLodController.GroupsPerFrame)
        {
            var g = _queue[_queueHead];
            // Revealed during its dwell: dropped without any setter call (a later complete hide re-queues it).
            if (g.hiddenSince < 0f)
            {
                _queueHead++;
                g.queued = false;
                continue;
            }
            if (now - g.hiddenSince < DisabledLodController.DwellSeconds)
            {
                // Slots are ordered by dwell start, so a still-dwelling head holds back everything behind it (O(1) per frame).
                if (g.hiddenSince == g.queuedAt)
                    break;
                // Re-hidden after a cancel while keeping its old slot: move it to its real position once; no budget used.
                _queueHead++;
                g.queuedAt = g.hiddenSince;
                _queue.Add(g);
                continue;
            }
            _queueHead++;
            g.queued = false;
            _attempts++;
            try
            {
                if (g.ineligible || g.disabled || g.hidden != g.members.Length || g.shadowHidden != g.shadowMembers.Length ||
                    g.group == null || !g.group.enabled || !g.go.activeInHierarchy)
                {
                    continue;
                }

                if (_membership.IsPcLodGroup(g.group))
                {
                    Invalidate(g, "pc-cell");
                    continue;
                }
                if (!_membership.MembersHidden(g))
                    continue;
                // GetLODs allocates: a group validated within the last few seconds (apply or cursor) is not re-walked.
                if (now - g.membershipValidatedAt > DisabledLodController.MembershipRevalidateSeconds)
                {
                    if (_validations >= DisabledLodController.ApplyValidationsPerFrame)
                    {
                        // Over the walk cap: put the group back at the head exactly as it was (still queued, same dwell stamps, no attempt used) and end
                        // the pass. It stays enabled (vanilla) and the next frame resumes in dwell order; the cap is per frame, so no catch-up burst.
                        _queueHead--;
                        g.queued = true;
                        _attempts--;
                        break;
                    }
                    _validations++;
                    if (!_membership.ValidateMembers(g))
                    {
                        Invalidate(g, "membership-changed");
                        continue;
                    }
                    g.membershipValidatedAt = now;
                }
                // Journal before entering Unity so even a partially failing setter is released.
                g.disabled = true;
                g.activeIndex = _active.Count;
                _active.Add(g);
                g.group.enabled = false;
                NativeWriteTrace.Record(g.group, NativeWriteTrace.LodGroupEnabled, 0);
                Applies++;
                Metrics?.Add(RuntimeMetrics.Counter.DisabledLodApplied);
            }
            catch
            {
                Invalidate(g, "apply-exception");
            }
        }
        if (_queueHead == _queue.Count)
        {
            _queue.Clear();
            _queueHead = 0;
        }
        else if (_queueHead >= 1024 && _queueHead * 2 >= _queue.Count)
        {
            _queue.RemoveRange(0, _queueHead);
            _queueHead = 0;
        }
    }

    #endregion
}
