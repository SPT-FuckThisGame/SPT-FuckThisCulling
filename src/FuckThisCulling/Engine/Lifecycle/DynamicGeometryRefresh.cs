using System.Diagnostics;
using FuckThisCulling.Diagnostics;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The dynamic geometry refresh of <see cref="SlotLifecycle"/>: re-reads a dynamic slot's native geometry and owner state, rebuilds its box when the
/// proof volume no longer covers it, and validates a dequeued hide's geometry immediately before it is applied.
/// </summary>
/// <remarks>
/// Owns no state. Every mutation goes through the owning lifecycle (invalidate, retire, rebind, box publish) or the table that owns the state; the
/// coverage pass counter, the frame's coverage time, the gate, the delta cache and the audit observer are read from the lifecycle at each use, so a rebound
/// observer or gate is never stale here. Main thread only.
/// </remarks>
internal sealed class DynamicGeometryRefresh
{
    private readonly SlotLifecycle _owner;
    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    private readonly CandidateTable _candidates;
    private readonly HideQueue _hideQueue;
    private readonly SuppressionLedger _ledger;
    private readonly AuditLanes _auditLanes;

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

    /// <summary>Creates the refresh over the lifecycle that owns it.</summary>
    /// <param name="owner">The owning lifecycle.</param>
    /// <param name="registry">The slot registry.</param>
    /// <param name="boxes">The query boxes.</param>
    /// <param name="candidates">The proof table (read only).</param>
    /// <param name="hideQueue">The pending-hide queue and retry set (read only).</param>
    /// <param name="ledger">The suppression ledger (read only).</param>
    /// <param name="auditLanes">The audit lanes.</param>
    internal DynamicGeometryRefresh(SlotLifecycle owner, RendererRegistry registry, QueryBoxes boxes, CandidateTable candidates, HideQueue hideQueue,
        SuppressionLedger ledger, AuditLanes auditLanes)
    {
        _owner = owner;
        _registry = registry;
        _boxes = boxes;
        _candidates = candidates;
        _hideQueue = hideQueue;
        _ledger = ledger;
        _auditLanes = auditLanes;
    }

    #region Pending validation

    /// <summary>
    /// Validates a dequeued dynamic slot's geometry immediately before a hide: a player part is rejected, otherwise the slot is refreshed outside the audit
    /// scope. Static slots are always valid.
    /// </summary>
    /// <param name="index">The slot.</param>
    /// <returns>True when the slot is still registered at the same version and has a valid box.</returns>
    internal bool ValidatePendingGeometry(int index)
    {
        if (!_registry.IsDynamic(index))
            return true;
        long start = Stopwatch.GetTimestamp();
        int version = _registry.Version(index);
        try
        {
            if (RejectPlayerAncestry(index))
                return false;
            // The audit scope and the scheduled-cold flag are set only inside the background audit, which never reaches a hide pump.
            RefreshDynamicEntryCore(index, false, false);
            return !_registry.IsRetired(index) && _registry.Version(index) == version && _boxes.Valid(index) == 1;
        }
        finally
        {
            _owner.RecordCoverageTime(start);
        }
    }

    #endregion

    #region Refresh

    /// <summary>
    /// Re-reads a dynamic slot's native geometry and owner state and rebuilds its box when the proof volume no longer covers it. Cheap exits (retired,
    /// already checked this pass, cold-deferred, ineligible) read no native bounds.
    /// </summary>
    /// <param name="index">The slot.</param>
    /// <param name="auditScope">Whether the background audit is visiting the slot.</param>
    /// <param name="scheduledCold">Whether the visit is a cold-recovery visit.</param>
    /// <returns>True when native bounds were read.</returns>
    internal bool RefreshDynamicEntryCore(int index, bool auditScope, bool scheduledCold)
    {
        var registry = _registry;
        var boxes = _boxes;
        var owner = _owner;
        int pass = owner.CoveragePass;
        bool fullRefresh = false;
        try
        {
            if (registry.IsRetired(index))
            {
                _auditLanes.SetColdRemaining(index, 0);
                Metrics?.Add(RuntimeMetrics.Counter.AuditRetired);
                return false;
            }

            if (_auditLanes.ColdRemaining(index) != 0
                && (!auditScope
                    || !registry.IsDynamic(index)
                    || registry.AttachedToPlayer(index)
                    || boxes.Valid(index) != 0
                    || _ledger.IsOwned(index)
                    || _hideQueue.IsPending(index)
                    || _candidates.IsDesired(index)
                    || _candidates.IsWaiting(index)
                    || _hideQueue.IsRetry(index)
                    || _candidates.IsAdmitted(index)))
            {
                _auditLanes.SetColdRemaining(index, 0);
            }

            if (registry.IsChecked(index, pass))
            {
                Metrics?.Add(RuntimeMetrics.Counter.AuditAlreadyChecked);
                return false;
            }
            var r = registry.Renderer(index);
            if (r == null)
            {
                Metrics?.Add(RuntimeMetrics.Counter.AuditMissingRenderer);
                owner.Retire(index);
                return false;
            }
            bool playerChecked = _ledger.IsOwned(index) || registry.AttachedToPlayer(index);
            if (playerChecked && RejectPlayerAncestry(index))
            {
                Metrics?.Add(RuntimeMetrics.Counter.AuditPlayer);
                registry.MarkChecked(index, pass);
                return false;
            }
            var transform = registry.Transform(index) ?? r.transform;
            var parent = transform.parent;
            var anchor = registry.Anchor(index);
            if (_auditLanes.ColdRemaining(index) != 0)
            {
                // Only anchor-parent/eligibility metadata may wait. Renderer
                // liveness and the actual sibling-group parent retain cadence.
                if (parent == registry.Parent(index) && anchor != null && registry.HasUnsupportedDriver(index))
                {
                    _auditLanes.SetColdRemaining(index, (byte)(_auditLanes.ColdRemaining(index) - 1));
                    Metrics?.Add(RuntimeMetrics.Counter.AuditColdDeferred);
                    owner.AuditObserver?.Deferred(index);
                    // Do not dedupe a later direct/pending validation this pass.
                    return false;
                }
                _auditLanes.SetColdRemaining(index, 0);
            }
            bool ownerChanged = parent != registry.Parent(index) || anchor == null || (ReferenceEquals(anchor, transform) ? parent : anchor.parent) != registry.AnchorParent(index);
            if (ownerChanged)
            {
                if (parent != registry.Parent(index))
                    owner.AuditObserver?.Change(index, 1);
                owner.AuditObserver?.Change(index, 2);
                owner.Gate?.Retained.ReleaseRetainedForMutation(r);
                owner.Invalidate(index);
                if (boxes.Valid(index) == 1)
                    registry.RemoveEligible(registry.Kind(index));
                owner.DetachShadowGroups(index);
                owner.DetachDisabledLod(index);
                boxes.SetValid(index, 0);
                owner.RebindOwners(index);
                registry.SetParent(index, parent);
                registry.SetAttachedToPlayer(index, !playerChecked && r.GetComponentInParent<EFT.Player>(true) != null);
                playerChecked = true;
                owner.MarkBoundsDirty(index);
                owner.AttachShadowGroups(index);
            }
            fullRefresh = true;
            _auditLanes.SetUnsupportedDriver(index, registry.HasUnsupportedDriver(index));
            bool eligible = owner.EligibleNow(index);
            if (!eligible || !_ledger.IsOwned(index) && (!r.enabled || r.forceRenderingOff) && owner.Gate?.Retained.HasRetainedHidden(r) != true)
            {
                Metrics?.Add(RuntimeMetrics.Counter.AuditIneligibleOrDisabled);
                Metrics?.Add(eligible ? RuntimeMetrics.Counter.AuditExternalDisabled : RuntimeMetrics.Counter.AuditIneligible);
                if (boxes.Valid(index) == 1 || _ledger.IsOwned(index) || _hideQueue.IsPending(index) || _candidates.IsDesired(index))
                {
                    owner.Invalidate(index);
                    if (boxes.Valid(index) == 1)
                        registry.RemoveEligible(registry.Kind(index));
                    boxes.SetValid(index, 0);
                    owner.MarkBoundsDirty(index);
                }

                if (auditScope
                    && !scheduledCold
                    && registry.IsDynamic(index)
                    && !registry.AttachedToPlayer(index)
                    && boxes.Valid(index) == 0
                    && !_ledger.IsOwned(index)
                    && !_hideQueue.IsPending(index)
                    && !_candidates.IsDesired(index)
                    && !_candidates.IsWaiting(index)
                    && !_hideQueue.IsRetry(index)
                    && !_candidates.IsAdmitted(index)
                    && registry.Anchor(index) != null
                    && registry.HasUnsupportedDriver(index))
                {
                    _auditLanes.SetColdRemaining(index, 3);
                }

                registry.MarkChecked(index, pass);
                return false;
            }
            // Unity permits custom world bounds independent of matrix, sharedMesh
            // and localBounds. Unchanged cached geometry cannot skip this read.
            var b = r.bounds;
            var matrix = r.localToWorldMatrix;
            var filter = registry.Filter(index);
            var mesh = filter == null ? null : filter.sharedMesh;
            var local = r.localBounds;
            bool staticBatched = r.isPartOfStaticBatch;
            Metrics?.Add(RuntimeMetrics.Counter.AuditBoundsRead);
            Metrics?.Add(RuntimeMetrics.Counter.BoundsReads);
            Metrics?.Add(
                !_ledger.IsOwned(index) && !_hideQueue.IsPending(index) && !_candidates.IsDesired(index) && !_candidates.IsWaiting(index)
                    ? RuntimeMetrics.Counter.AuditColdBoundsRead
                    : RuntimeMetrics.Counter.AuditActiveProofBoundsRead);
            if (ownerChanged || matrix != registry.Matrix(index) || parent != registry.Parent(index))
            {
                if (!playerChecked)
                    registry.SetAttachedToPlayer(index, r.GetComponentInParent<EFT.Player>(true) != null);
                if (registry.AttachedToPlayer(index))
                    eligible = false;
            }
            uint valid = mesh != null && eligible ? 1u : 0u;
            var coverage = boxes.Coverage;
            bool axesChanged = coverage.OrientedBounds && (!local.Equals(registry.LocalBounds(index)) || staticBatched != registry.StaticBatched(index));
            if (ownerChanged || matrix != registry.Matrix(index) || parent != registry.Parent(index) || mesh != registry.Mesh(index) || !b.Equals(registry.RawBounds(index)) || axesChanged || valid != boxes.Valid(index))
            {
                if (matrix != registry.Matrix(index) || parent != registry.Parent(index) || mesh != registry.Mesh(index) || !b.Equals(registry.RawBounds(index)) || axesChanged)
                    owner.Gate?.Retained.ReleaseRetainedForMutation(r);
                var observer = owner.AuditObserver;
                if (observer != null && (matrix != registry.Matrix(index) || mesh != registry.Mesh(index) || !b.Equals(registry.RawBounds(index)) || axesChanged))
                    observer.Change(index, 3);
                var tested = boxes.Get(index);
                var volume = new Bounds(tested.center, tested.extent * 2);
                bool smallTag = coverage.SmallDistanceEnabled && b.extents.magnitude * 2 <= coverage.SmallDiameter;
                // Proof belongs to the tested world-space volume. Ordinary
                // movement inside that volume does not invalidate occlusion of
                // the entire region. Mesh/owner/eligibility changes still do.
                // AABB containment cannot retain a changed oriented proof.
                bool withinProof = !boxes.IsOriented(index)
                    && !axesChanged
                    && !ownerChanged
                    && mesh == registry.Mesh(index)
                    && valid == 1
                    && tested.valid == 1
                    && volume.Contains(b.min)
                    && volume.Contains(b.max)
                    && ((tested.tag & 256u) != 0) == smallTag;
                if (withinProof)
                {
                    Metrics?.Add(RuntimeMetrics.Counter.AuditWithinProof);
                    registry.SetMatrix(index, matrix);
                    registry.SetParent(index, parent);
                    owner.UpdateShadowBounds(index, b, local, staticBatched);
                    registry.MarkChecked(index, pass);
                    return true;
                }
                if (!ownerChanged)
                {
                    owner.Invalidate(index);
                    if (boxes.Valid(index) == 1)
                        registry.RemoveEligible(registry.Kind(index));
                }
                registry.SetMatrix(index, matrix);
                registry.SetParent(index, parent);
                registry.SetMesh(index, mesh);
                owner.UpdateShadowBounds(index, b, local, staticBatched);
                boxes.Set(index, owner.MakeBox(index, b));
                boxes.SetValid(index, valid);
                if (valid == 1)
                {
                    registry.AddEligible(registry.Kind(index));
                    registry.NoteEligibleLayer((registry.GameObject(index) ?? r.gameObject).layer);
                }
                owner.MarkBoundsDirty(index);
                Metrics?.Add(RuntimeMetrics.Counter.AuditRebuilt);
            }
            else
            {
                Metrics?.Add(RuntimeMetrics.Counter.AuditUnchanged);
            }

            registry.SetLocalBounds(index, local, staticBatched);
            owner.AuditObserver?.Query(index, boxes.Valid(index));
            registry.MarkChecked(index, pass);
            return true;
        }
        finally
        {
            if (fullRefresh)
                _auditLanes.ClearWake(index);
            // Never-cold supported entries cannot change lanes; membership events synchronize separately.
            _auditLanes.SyncIfColdCapable(index);
        }
    }

    #endregion

    #region Player ancestry

    private bool RejectPlayerAncestry(int index)
    {
        var registry = _registry;
        var owner = _owner;
        var renderer = registry.Renderer(index);
        if (renderer == null)
            return true;
        bool player = renderer.GetComponentInParent<EFT.Player>(true) != null;
        if (player)
        {
            owner.Gate?.Retained.ReleaseRetainedForMutation(renderer);
            owner.DetachDisabledLod(index);
            if (!registry.AttachedToPlayer(index) || _ledger.IsOwned(index) || _hideQueue.IsPending(index) || _candidates.IsDesired(index) || _boxes.Valid(index) == 1)
            {
                owner.Invalidate(index);
                if (_boxes.Valid(index) == 1)
                    registry.RemoveEligible(registry.Kind(index));
                _boxes.SetValid(index, 0);
                owner.MarkBoundsDirty(index);
            }
            registry.SetAttachedToPlayer(index, true);
            return true;
        }
        if (registry.AttachedToPlayer(index))
        {
            owner.Invalidate(index);
            if (_boxes.Valid(index) == 1)
                registry.RemoveEligible(registry.Kind(index));
            _boxes.SetValid(index, 0);
            registry.SetAttachedToPlayer(index, false);
            owner.RebindOwners(index);
            owner.MarkBoundsDirty(index);
        }
        return false;
    }

    #endregion
}
