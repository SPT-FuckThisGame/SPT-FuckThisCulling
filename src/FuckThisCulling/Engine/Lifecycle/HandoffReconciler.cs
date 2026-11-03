using System.Collections.Generic;

namespace FuckThisCulling.Engine;

/// <summary>
/// The handoff dirty journal of <see cref="SlotLifecycle"/>: the per-slot <c>seeded</c> and <c>dirty</c> flags, the journal of slots the handoff must
/// re-reconcile, and the reconciliation of one slot with the Perfect Culling gate's seed.
/// </summary>
/// <remarks>
/// Deferred slot reference (plan §2.6, "Handoff dirty journal"): Revalidate, not purged. <see cref="SlotLifecycle.AddPreparedCandidate"/> calls
/// <see cref="Reset"/> on a reused slot (a fresh flag), <see cref="ReconcileNext"/> skips an entry whose flag is clear and <see cref="ReconcileSeedEntry"/>
/// returns when the registry reports the slot retired. Every mutation goes through the owning lifecycle or the table that owns the state; the gate and
/// the delta cache are read from the lifecycle at each use. Main thread only.
/// </remarks>
internal sealed class HandoffReconciler
{
    /// <summary>The per-slot handoff flags.</summary>
    private struct Handoff
    {
        /// <summary>True once a late preparation or handoff addition contributed the slot's initial box count; reconciliation then replaces that contribution.</summary>
        internal bool seeded;

        /// <summary>True while the slot sits in the dirty journal and has not been reconciled since.</summary>
        internal bool dirty;
    }

    private readonly SlotLifecycle _owner;
    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    private readonly CandidateTable _candidates;
    private readonly AuditLanes _auditLanes;
    private readonly PcFollowLanes _pcFollow;
    private readonly RendererSuppression _suppression;
    private Handoff[] _handoff;
    // Slots the handoff must re-reconcile, in journal order. A slot reused after queuing is skipped by its fresh dirty flag.
    private readonly Queue<int> _handoffDirty = new();

    /// <summary>Creates the reconciler over the lifecycle that owns it, with no per-slot storage; <see cref="Allocate"/> sizes the flags.</summary>
    /// <param name="owner">The owning lifecycle.</param>
    /// <param name="registry">The slot registry.</param>
    /// <param name="boxes">The query boxes.</param>
    /// <param name="candidates">The proof table.</param>
    /// <param name="auditLanes">The audit lanes.</param>
    /// <param name="pcFollow">The uncertain-follow lanes.</param>
    /// <param name="suppression">The one writer of renderer flags for Hi-Z hides (seeds a retained hide).</param>
    internal HandoffReconciler(SlotLifecycle owner, RendererRegistry registry, QueryBoxes boxes, CandidateTable candidates, AuditLanes auditLanes,
        PcFollowLanes pcFollow, RendererSuppression suppression)
    {
        _owner = owner;
        _registry = registry;
        _boxes = boxes;
        _candidates = candidates;
        _auditLanes = auditLanes;
        _pcFollow = pcFollow;
        _suppression = suppression;
    }

    #region Dirty journal

    /// <summary>The number of slots in the dirty journal (including entries a later reuse made stale).</summary>
    internal int DirtyCount => _handoffDirty.Count;

    /// <summary>Sizes the per-slot handoff flags to the slot capacity.</summary>
    /// <param name="capacity">The registry capacity.</param>
    internal void Allocate(int capacity) => _handoff = new Handoff[capacity];

    /// <summary>Clears the slot's flags: a slot reused by a different renderer starts with a fresh, clean record.</summary>
    /// <param name="index">The slot.</param>
    internal void Reset(int index) => _handoff[index] = default;

    /// <summary>Marks the slot as already seeded: a late preparation or handoff addition contributed its initial box count, so reconciliation must replace it.</summary>
    /// <param name="index">The slot.</param>
    internal void MarkSeeded(int index) => _handoff[index].seeded = true;

    /// <summary>Queues the slot for the handoff's next dirty reconciliation (a no-op while it is already dirty).</summary>
    /// <param name="index">The slot.</param>
    internal void MarkDirty(int index)
    {
        if (_handoff[index].dirty)
            return;
        _handoff[index].dirty = true;
        _handoffDirty.Enqueue(index);
    }

    /// <summary>Takes the oldest journal entry and reconciles its slot when it is still dirty; a slot reused after queuing reads a fresh, clean flag and is skipped.</summary>
    internal void ReconcileNext()
    {
        int index = _handoffDirty.Dequeue();
        if (_handoff[index].dirty)
            ReconcileSeedEntry(index);
    }

    #endregion

    #region Seed reconcile

    /// <summary>
    /// Reconciles the slot with the PC gate's seed at the handoff: revokes a previous seeding, re-reads its geometry and owners, rebuilds its box and
    /// lets the startup seed adopt a retained hide. Retires a slot whose renderer or mesh is gone.
    /// </summary>
    /// <param name="i">The slot.</param>
    internal void ReconcileSeedEntry(int i)
    {
        var registry = _registry;
        var owner = _owner;
        var gate = owner.Gate;
        bool changed = _handoff[i].dirty;
        _handoff[i].dirty = false;
        if (registry.IsRetired(i))
            return;
        var renderer = registry.Renderer(i);
        var filter = registry.Filter(i);
        if (renderer == null || filter == null || filter.sharedMesh == null)
        {
            owner.Retire(i);
            return;
        }
        if (_handoff[i].seeded)
        {
            owner.Invalidate(i);
            if (_boxes.Valid(i) == 1)
                registry.RemoveEligible(registry.Kind(i));
        }
        registry.SetPcMembership(i, gate.Owned.Contains(renderer), gate.Proxies.Contains(renderer));
        var matrix = renderer.localToWorldMatrix;
        var parent = registry.Transform(i).parent;
        var mesh = filter.sharedMesh;
        var local = renderer.localBounds;
        bool staticBatched = renderer.isPartOfStaticBatch;
        bool ownersChanged = changed || registry.NeedsOwnerRevalidation(i);
        if (ownersChanged)
        {
            owner.DetachShadowGroups(i);
            owner.RebindOwners(i);
            registry.Reclassify(i);
            _auditLanes.SetUnsupportedDriver(i, registry.HasUnsupportedDriver(i));
            registry.SetParent(i, parent);
            registry.SetAttachedToPlayer(i, renderer.GetComponentInParent<EFT.Player>(true) != null);
            owner.AttachShadowGroups(i);
            owner.SyncCoverageAudit(i);
        }
        if (registry.IsDynamic(i) || ownersChanged || parent != registry.Parent(i) || matrix != registry.Matrix(i) || mesh != registry.Mesh(i)
            || _boxes.Coverage.OrientedBounds && (!local.Equals(registry.LocalBounds(i)) || staticBatched != registry.StaticBatched(i)))
        {
            owner.UpdateShadowBounds(i, renderer.bounds, local, staticBatched);
            registry.SetMatrix(i, matrix);
            registry.SetParent(i, parent);
            registry.SetMesh(i, mesh);
        }
        registry.SetStartupCandidate(i, gate.HasStartupHidden(renderer) || gate.Retained.HasRetainedHidden(renderer));
        _boxes.Set(i, owner.MakeBox(i, registry.RawBounds(i)));
        _candidates.SetLastState(i, 3);
        if (mesh == null)
            _boxes.SetValid(i, 0);
        var deltaCache = owner.DeltaCache;
        deltaCache.Configure(i, registry.Kind(i), _boxes.Valid(i) == 1);
        _pcFollow.Sync(i, deltaCache);
        if (_boxes.Valid(i) == 1)
        {
            registry.AddEligible(registry.Kind(i));
            registry.NoteEligibleLayer(registry.GameObject(i).layer);
        }
        _suppression.SeedStartupVisibility(i);
        _auditLanes.Sync(i);
        _handoff[i].seeded = true;
    }

    #endregion
}
