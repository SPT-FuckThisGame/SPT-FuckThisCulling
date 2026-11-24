using System;
using System.Diagnostics;
using EFT.Interactive;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The lifecycle of a registered slot: registration, invalidation, retirement, promotion, owner-mutation handling and the box publish. The dynamic geometry
/// refresh, the handoff dirty journal and the eligibility rules live in the parts it owns and forwards to, so its non-private surface stays the one its
/// callers use.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Invalidate"/> is the only place that purges a slot from the structures that hold it for later (the pending-hide queue, the retry set, the
/// confirmation FIFO, the behind queue, the cold-recovery schedule and the packet guards) before the registry's version changes. Every operation that
/// changes what a slot's proof means (a retire, a promotion, an owner or geometry change, a policy change) goes through it.
/// </para>
/// <para>
/// Owns the coverage pass counter and the lifecycle counters. The per-slot handoff flags and the dirty journal belong to its <see cref="HandoffReconciler"/>,
/// the native-glass flag to its <see cref="SlotEligibility"/>. Writes the other tables only through their owners. It sits above every L1/L2 component and
/// never references <see cref="ResultConsumer"/>, which calls it. Main thread only.
/// </para>
/// <para>
/// Four edges still reach into the engine as <see cref="EngineSeams"/>, because the state or operation is engine-root owned: the preparation flag, the
/// coverage-active predicate (preparing, or mode D), the gameplay camera's culling mask and the subtree walk. The packet invalidation goes straight to
/// <see cref="PacketGuards"/>. The audit population study's events go to an <see cref="IAuditStudyObserver"/> the engine root binds (<see cref="BindAuditObserver"/>).
/// </para>
/// <para>
/// Three parts hold the other responsibilities and call back into this lifecycle for every mutation: <see cref="SlotEligibility"/> (the eligibility rules and
/// the native-glass flag, a leaf), <see cref="DynamicGeometryRefresh"/> (the dynamic geometry refresh) and <see cref="HandoffReconciler"/> (the handoff dirty
/// journal and the seed reconcile). <see cref="Invalidate"/> stays here, so the purge order has one home.
/// </para>
/// </remarks>
internal sealed class SlotLifecycle
{
    #region Construction

    /// <summary>The engine-root state and operations the lifecycle needs; transitional until the query pipeline exists.</summary>
    internal readonly struct EngineSeams
    {
        /// <summary>Whether the engine is still preparing (the staged startup or handoff).</summary>
        internal readonly Func<bool> Preparing;

        /// <summary>Whether coverage is active: the engine is preparing, or the mode is D. Dynamic registration and eligibility require it.</summary>
        internal readonly Func<bool> CoverageActive;

        /// <summary>The gameplay camera's culling mask the eligibility layer test reads.</summary>
        internal readonly Func<int> CameraMask;

        /// <summary>Registers every candidate under a subtree synchronously (the owner inspection's discovery). Receives the subtree root.</summary>
        internal readonly Action<Transform> Walk;

        /// <summary>Creates the seam set.</summary>
        /// <param name="preparing">The preparation flag.</param>
        /// <param name="coverageActive">The coverage-active predicate.</param>
        /// <param name="cameraMask">The camera's culling mask.</param>
        /// <param name="walk">The subtree walk.</param>
        internal EngineSeams(Func<bool> preparing, Func<bool> coverageActive, Func<int> cameraMask, Action<Transform> walk)
        {
            Preparing = preparing;
            CoverageActive = coverageActive;
            CameraMask = cameraMask;
            Walk = walk;
        }
    }

    // Null when the engine runs without a PC gate: no retained or follower state exists.
    private readonly PcGeometryGate _gate;
    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    private readonly CandidateTable _candidates;
    private readonly HideQueue _hideQueue;
    private readonly SuppressionLedger _ledger;
    private readonly HeldMask _heldMask;
    private readonly AuditLanes _auditLanes;
    private readonly DisabledLodController _disabledLods;
    private readonly ShadowProxyController _shadows;
    private readonly GateHoldTracker _gateHoldTracker;
    private readonly PcFollowLanes _pcFollow;
    private readonly RendererSuppression _suppression;
    private readonly BehindHides _behind;
    private readonly HideScheduler _scheduler;
    private readonly ConfirmationPolicy _confirmation;
    private readonly PacketGuards _guards;
    private readonly EngineSeams _seams;
    // Created late by the staged engine; null until AttachDeltaCache.
    private VisibilityDeltaCache _deltaCache;
    private readonly SlotEligibility _eligibility;
    private readonly DynamicGeometryRefresh _refresh;
    private readonly HandoffReconciler _reconciler;

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

    /// <summary>Creates the lifecycle with no per-slot storage; <see cref="Allocate"/> sizes the handoff flags.</summary>
    /// <param name="settings">The plugin settings; the pane, window and unowned-refresh policies are read live.</param>
    /// <param name="gate">The Perfect Culling gate; null when the engine has none.</param>
    /// <param name="registry">The slot registry.</param>
    /// <param name="boxes">The query boxes.</param>
    /// <param name="candidates">The proof table.</param>
    /// <param name="hideQueue">The pending-hide queue and retry set (read only).</param>
    /// <param name="ledger">The suppression ledger (read only).</param>
    /// <param name="heldMask">The held/hidden GPU mirror, synced for a new slot.</param>
    /// <param name="auditLanes">The audit lanes.</param>
    /// <param name="disabledLods">The LODGroup disable state machine.</param>
    /// <param name="shadows">The shadow policy.</param>
    /// <param name="gateHoldTracker">The gate-hold observer, released when a slot is retired, rebound or reused.</param>
    /// <param name="pcFollow">The uncertain-follow lanes.</param>
    /// <param name="suppression">The one writer of renderer flags for Hi-Z hides.</param>
    /// <param name="behind">The off-screen behind hides.</param>
    /// <param name="scheduler">The hide scheduler.</param>
    /// <param name="confirmation">The admission policy.</param>
    /// <param name="guards">The packet guards; every invalidation marks the slot invalid in the recorded packets.</param>
    /// <param name="seams">The engine-root state and operations.</param>
    internal SlotLifecycle(PluginSettings settings, PcGeometryGate gate, RendererRegistry registry, QueryBoxes boxes, CandidateTable candidates,
        HideQueue hideQueue, SuppressionLedger ledger, HeldMask heldMask, AuditLanes auditLanes, DisabledLodController disabledLods,
        ShadowProxyController shadows, GateHoldTracker gateHoldTracker, PcFollowLanes pcFollow, RendererSuppression suppression, BehindHides behind,
        HideScheduler scheduler, ConfirmationPolicy confirmation, PacketGuards guards, EngineSeams seams)
    {
        _gate = gate;
        _registry = registry;
        _boxes = boxes;
        _candidates = candidates;
        _hideQueue = hideQueue;
        _ledger = ledger;
        _heldMask = heldMask;
        _auditLanes = auditLanes;
        _disabledLods = disabledLods;
        _shadows = shadows;
        _gateHoldTracker = gateHoldTracker;
        _pcFollow = pcFollow;
        _suppression = suppression;
        _behind = behind;
        _scheduler = scheduler;
        _confirmation = confirmation;
        _guards = guards;
        _seams = seams;
        _eligibility = new SlotEligibility(settings, registry, seams);
        _refresh = new DynamicGeometryRefresh(this, registry, boxes, candidates, hideQueue, ledger, auditLanes);
        _reconciler = new HandoffReconciler(this, registry, boxes, candidates, auditLanes, pcFollow, suppression);
    }

    /// <summary>Sizes the per-slot handoff flags to the slot capacity.</summary>
    /// <param name="capacity">The registry capacity.</param>
    internal void Allocate(int capacity) => _reconciler.Allocate(capacity);

    /// <summary>Binds the delta cache the engine creates when the staged preparation allocates it.</summary>
    /// <param name="cache">The delta cache.</param>
    internal void AttachDeltaCache(VisibilityDeltaCache cache) => _deltaCache = cache;

    /// <summary>Binds (or, with null, unbinds) the audit population study's observer, which receives the slot-keyed audit events.</summary>
    /// <param name="observer">The observer while a study records; null when none does.</param>
    internal void BindAuditObserver(IAuditStudyObserver observer) => _auditObserver = observer;

    #endregion

    #region State

    private IAuditStudyObserver _auditObserver;
    private int _coveragePass;
    private int _ownerInspections;

    /// <summary>The Perfect Culling gate; null when the engine has none. The parts read it here at each use, so a rebound gate is never stale.</summary>
    internal PcGeometryGate Gate => _gate;

    /// <summary>The delta cache; null until the staged engine attaches it.</summary>
    internal VisibilityDeltaCache DeltaCache => _deltaCache;

    /// <summary>The audit population study's observer; null when none records.</summary>
    internal IAuditStudyObserver AuditObserver => _auditObserver;

    /// <summary>The current coverage pass; a slot already checked in the pass is not refreshed again by the audit.</summary>
    internal int CoveragePass => _coveragePass;

    /// <summary>Whether the native window manager owns glass panes; panes are not covered while it does.</summary>
    internal bool NativeGlassActive => _eligibility.NativeGlassActive;

    /// <summary>Milliseconds spent in coverage work this frame (owner drain, pending geometry validation, audit); reset by <see cref="BeginCoverageFrame"/>.</summary>
    internal double CoverageMs { get; private set; }

    /// <summary>The number of slot invalidations.</summary>
    internal long CoverageInvalidations { get; private set; }

    /// <summary>The number of invalidations that restored an owned slot.</summary>
    internal long CoverageRestorations { get; private set; }

    /// <summary>The number of slots in the handoff dirty journal (including entries a later reuse made stale).</summary>
    internal int HandoffDirtyCount => _reconciler.DirtyCount;

    #endregion

    #region Registration

    /// <summary>
    /// Registers a prepared candidate. Before the registry opens the candidate only joins the staging list; afterwards it takes a free dynamic slot or the
    /// next unused one (honoring the sealed capacity), resets every component's per-slot state on a reused slot and writes its first box.
    /// </summary>
    /// <param name="candidate">The candidate preparation or rediscovery produced.</param>
    /// <param name="geometryFresh">True when the candidate's matrix, bounds and static-batch flag were read from the renderer in this same synchronous step, so the placed slot need not re-read them.</param>
    internal void AddPreparedCandidate(RendererRegistry.Candidate candidate, bool geometryFresh = false)
    {
        var registry = _registry;
        var renderer = candidate.Renderer;
        if (!registry.TryScan(renderer))
            return;
        bool pc = _gate.Owned.Contains(renderer);
        bool proxy = _gate.Proxies.Contains(renderer);
        if (!registry.Admit(candidate, pc, proxy, _seams.CoverageActive()))
            return;
        if (!registry.IsOpen)
        {
            registry.Stage(candidate);
            _auditLanes.Stage(candidate.UnsupportedDriver);
            return;
        }
        int index = registry.Reserve(renderer);
        if (index < 0)
            return;
        if (index < registry.Count)
        {
            DetachDisabledLod(index);
            registry.Place(index, candidate);
            _reconciler.Reset(index);
            _candidates.ResetSlot(index);
            _hideQueue.ResetSlot(index);
            _suppression.ResetSlot(index);
            _gateHoldTracker.ResetSlot(index);
            _auditLanes.ResetSlot(index);
            _pcFollow.ResetSlot(index);
            _behind.ResetSlot(index);
            _disabledLods.ResetSlot(index);
            _shadows.ResetSlot(index);
        }
        else
        {
            registry.Place(index, candidate);
        }

        _auditLanes.SetUnsupportedDriver(index, candidate.UnsupportedDriver);
        _heldMask.Sync(index);
        if (!geometryFresh)
            registry.RefreshBounds(index);
        registry.Index(index);
        if (_seams.Preparing())
        {
            // Late preparation/handoff additions already contributed their initial
            // box count; reconciliation must replace, not double-count, that box.
            _reconciler.MarkSeeded(index);
            MarkHandoffDirty(index);
            if (_gate.IsOff)
                _gate.CaptureRendererBaseline(renderer);
        }
        Metrics?.Add(RuntimeMetrics.Counter.BoundsReads);
        AttachShadowGroups(index);
        // A gate hide that happened before this entry existed (startup retention, proxies, rebuilt engine) is counted now.
        if (_gate.Retained.HidesDetail(renderer))
            _gateHoldTracker.DetailHidden(renderer);
        registry.TrackDynamic(index);

        _boxes.Set(index, MakeBox(index, registry.RawBounds(index)));
        if (_boxes.Valid(index) == 1)
        {
            registry.AddEligible(registry.Kind(index));
            registry.NoteEligibleLayer(renderer.gameObject.layer);
        }
        if (registry.IsDynamic(index))
            SyncCoverageAudit(index);
        _guards.Invalidate(index);
        _deltaCache.Invalidate(index);
        MarkBoundsDirty(index);
    }

    /// <summary>Reads the native window manager's state: panes are covered only while it is inactive. Called where the engine captures its coverage policy.</summary>
    internal void CaptureNativeGlass()
    {
        _eligibility.CaptureNativeGlass();
    }

    /// <summary>Joins the slot to the dynamic audit when it qualifies, leaves it when it no longer does, and otherwise re-syncs its audit lane.</summary>
    /// <param name="index">The slot.</param>
    internal void SyncCoverageAudit(int index)
    {
        var registry = _registry;
        bool audit = registry.IsDynamic(index) && !registry.IsRetired(index) && registry.Loot(index) == null && registry.Interactive(index) == null && registry.Window(index) == null;
        if (audit && !_auditLanes.IsAudited(index))
        {
            _auditLanes.AddAudited(index);
            _auditLanes.Sync(index);
            _auditObserver?.Added(index);
        }
        else if (!audit)
        {
            RemoveCoverageAudit(index);
        }
        else
        {
            _auditLanes.Sync(index);
        }
    }

    private void RemoveCoverageAudit(int index)
    {
        _auditLanes.SetColdRemaining(index, 0);
        if (!_auditLanes.IsAudited(index))
            return;
        _auditObserver?.Removed(index);
        _auditLanes.RemoveAudited(index);
        _auditLanes.Sync(index);
    }

    /// <summary>Re-binds the slot's owner membership (its owners changed or it stopped being a player part) and re-evaluates its audit membership.</summary>
    /// <param name="index">The slot.</param>
    internal void RebindOwners(int index)
    {
        _auditLanes.SetColdRemaining(index, 0);
        DetachDisabledLod(index);
        _registry.Rebind(index);
        _auditLanes.SetUnsupportedDriver(index, _registry.HasUnsupportedDriver(index));
        SyncCoverageAudit(index);
    }

    /// <summary>The slot is retired, rebound or reused: a gate hold it still carries is released, then its LOD group is released and invalidated.</summary>
    /// <param name="index">The slot.</param>
    internal void DetachDisabledLod(int index)
    {
        _gateHoldTracker.ReleaseIfHeld(index);
        _disabledLods.Detach(index);
    }

    /// <summary>Links the slot to its shadow groups; re-syncs its audit lane when the link changed its membership.</summary>
    /// <param name="index">The slot.</param>
    internal void AttachShadowGroups(int index)
    {
        if (_shadows.Attach(index))
            _auditLanes.SyncIfAudited(index);
    }

    /// <summary>Unlinks the slot from its shadow groups; re-syncs its audit lane when the unlink changed its membership.</summary>
    /// <param name="index">The slot.</param>
    internal void DetachShadowGroups(int index)
    {
        if (_shadows.Detach(index))
            _auditLanes.SyncIfAudited(index);
    }

    /// <summary>
    /// Stores the slot's current raw bounds. A change across the shadow policy's preserved size restores an owned slot and revokes its proof first.
    /// </summary>
    /// <param name="index">The slot.</param>
    /// <param name="value">The renderer's world bounds.</param>
    /// <param name="local">The renderer's local bounds.</param>
    /// <param name="staticBatched">Whether the renderer is part of a static batch.</param>
    internal void UpdateShadowBounds(int index, Bounds value, Bounds local, bool staticBatched)
    {
        bool changed = _shadows.CrossesPreservedSize(index, value);
        _registry.SetBounds(index, value, local, staticBatched);
        if (!changed)
            return;
        // A changed shadow policy cannot inherit proof from the previous
        // hide mode. Restore and revoke confirmation before any re-hide.
        if (_ledger.IsOwned(index))
            Invalidate(index);
        _shadows.RefreshPreservedSize(index);
    }

    #endregion

    #region Eligibility and boxes

    /// <summary>Evaluates the slot's eligibility, reporting it to the audit study.</summary>
    /// <param name="index">The slot.</param>
    /// <returns>Whether the slot is a query candidate.</returns>
    internal bool EligibleNow(int index)
    {
        var reason = EligibilityReason(index, true);
        _auditObserver?.Policy(index, reason);
        return reason == AuditReason.Eligible;
    }

    /// <summary>The slot's eligibility reason.</summary>
    /// <param name="index">The slot.</param>
    /// <param name="count">Whether the evaluation is counted in the runtime metrics.</param>
    /// <returns>The reason; <see cref="AuditReason.Eligible"/> when the slot qualifies.</returns>
    internal AuditReason EligibilityReason(int index, bool count) => _eligibility.EligibilityReason(_registry.CoverageFacts(index), count);

    /// <summary>The eligibility reason of a renderer's facts (the census evaluates unregistered renderers).</summary>
    /// <param name="f">The renderer's facts.</param>
    /// <param name="count">Whether the evaluation is counted in the runtime metrics.</param>
    /// <returns>The reason; <see cref="AuditReason.Eligible"/> when the renderer qualifies.</returns>
    internal AuditReason EligibilityReason(in CoverageClassifier.Facts f, bool count) => _eligibility.EligibilityReason(in f, count);

    /// <summary>Whether a renderer's facts pass the coverage rules (the census explains an unregistered renderer with it).</summary>
    /// <param name="f">The renderer's facts.</param>
    /// <returns>True when only the coverage rules are checked and they pass.</returns>
    internal bool CoverageEligible(in CoverageClassifier.Facts f) => _eligibility.CoverageEligible(in f);

    /// <summary>Builds the slot's query box over the given world bounds, evaluating the slot's eligibility.</summary>
    /// <param name="index">The slot.</param>
    /// <param name="b">The renderer's world bounds.</param>
    /// <returns>The box; the caller stores it with <see cref="QueryBoxes.Set"/>.</returns>
    internal QueryBoxes.Box MakeBox(int index, Bounds b)
    {
        var registry = _registry;
        var renderer = registry.Renderer(index);
        // An owned entry stays a candidate whatever its flags: our own hide may be enabled=false.
        bool visibleCandidate = EligibleNow(index)
            && (!registry.IsDynamic(index) || registry.IsStartupCandidate(index) || _ledger.IsOwned(index) || _gate?.Retained.HasRetainedHidden(renderer) == true || renderer.enabled && !renderer.forceRenderingOff);
        return _boxes.MakeBox(index, b, visibleCandidate, registry.Kind(index), registry.IsDecal(index), registry.IsDynamic(index),
            registry.LocalBounds(index), registry.Matrix(index), registry.StaticBatched(index));
    }

    /// <summary>
    /// Publishes the slot's box change: configures its delta-cache lane, adopts a retained PC hide (outside preparation) before either owner can write
    /// another hide, reports the query validity to the audit study, re-syncs its audit lane and marks the box dirty.
    /// </summary>
    /// <param name="index">The slot.</param>
    internal void MarkBoundsDirty(int index)
    {
        ConfigureClassification(index);
        // All runtime validity transitions (including cold recovery) pass here.
        // Adopt retained PC flags before either owner can write another hide.
        if (!_seams.Preparing())
            _suppression.SeedStartupVisibility(index);
        _auditObserver?.Query(index, _boxes.Valid(index));
        _auditLanes.Sync(index);
        _boxes.MarkDirty(index);
    }

    // The registration side of the delta cache's lane configuration; the consume-side bookkeeping lives in ResultConsumer.
    private void ConfigureClassification(int index)
    {
        if (_deltaCache == null || !_boxes.IsAllocated)
            return;
        _deltaCache.Configure(index, _registry.Kind(index), _boxes.Valid(index) == 1);
        _pcFollow.Sync(index, _deltaCache);
        _behind.SyncLane(index, _deltaCache);
        CopyFrustumCounts();
    }

    /// <summary>
    /// Mirrors the delta cache's frustum counts into the proof table. The only caller of <see cref="CandidateTable.SetInFrustum"/>: the consumer calls it
    /// after each decode, and every registration or invalidation that reconfigures a lane calls it.
    /// </summary>
    internal void CopyFrustumCounts()
    {
        if (_deltaCache == null)
            return;
        var counts = _deltaCache.FrustumCounts;
        var candidates = _candidates;
        for (int i = 0; i < 3; i++)
            candidates.SetInFrustum(i, counts[i]);
    }

    #endregion

    #region Invalidate, promote, retire

    /// <summary>
    /// Revokes everything the slot's current proof and packet membership mean. Keeps the order of the former <c>InvalidateEntry</c> (§2.5): wake the cold
    /// recovery, restore an owned slot, then purge the behind queue, the pending hide, desired, waiting and retry; reset the proof state, bump the
    /// registry version, mark the recorded packets and the delta-cache lane invalid, count it and re-mirror the frustum counts.
    /// </summary>
    /// <param name="index">The slot.</param>
    internal void Invalidate(int index)
    {
        _auditLanes.Wake(index);
        bool wasOwned = _ledger.IsOwned(index);
        _suppression.Restore(index);
        if (wasOwned)
            CoverageRestorations++;
        _behind.Dequeue(index);
        _scheduler.CancelHide(index);
        _confirmation.RemoveDesired(index);
        _confirmation.RemoveWaiting(index);
        _scheduler.RemoveRetry(index);
        _auditObserver?.Change(index, 0);
        _candidates.SetLastState(index, CandidateTable.NoState);
        _auditLanes.SetColdRemaining(index, 0);
        _candidates.SetAdmitted(index, false);
        _candidates.SetOccludedSamples(index, 0);
        _registry.BumpVersion(index);
        _guards.Invalidate(index);
        _deltaCache.Invalidate(index);
        CoverageInvalidations++;
        CopyFrustumCounts();
    }

    /// <summary>Makes a static slot dynamic (late owner discovery: its transform moved), invalidating its proof first.</summary>
    /// <param name="index">The slot.</param>
    internal void Promote(int index)
    {
        var registry = _registry;
        if (registry.IsDynamic(index))
            return;
        _gate?.Retained.ReleaseRetainedForMutation(registry.Renderer(index));
        Invalidate(index);
        registry.Promote(index);
        _pcFollow.Sync(index, _deltaCache);
        _behind.SyncLane(index, _deltaCache);
        SyncCoverageAudit(index);
        if ((_boxes.Tag(index) & 512u) != 0)
        {
            // A promoted static mesh must use the dynamic proof volume,
            // not retain a static-only padding override.
            uint valid = _boxes.Valid(index);
            _boxes.Set(index, MakeBox(index, registry.RawBounds(index)));
            _boxes.SetValid(index, valid);
            MarkBoundsDirty(index);
        }
    }

    /// <summary>
    /// Retires a slot: invalidates it, drops its eligible count, group links and audit membership, marks its box invalid and frees a dynamic slot for
    /// reuse. A slot already retired is left alone.
    /// </summary>
    /// <param name="index">The slot.</param>
    internal void Retire(int index)
    {
        var registry = _registry;
        if (registry.IsRetired(index))
            return;
        _gate?.Retained.ReleaseRetainedForMutation(registry.Renderer(index));
        Invalidate(index);
        if (_boxes.Valid(index) == 1)
            registry.RemoveEligible(registry.Kind(index));
        DetachDisabledLod(index);
        DetachShadowGroups(index);
        _boxes.SetValid(index, 20);
        MarkBoundsDirty(index);
        registry.MarkRetired(index);
        _auditObserver?.Change(index, 4);
        RemoveCoverageAudit(index);
        registry.Unregister(index);
    }

    #endregion

    #region Owner mutations

    // Snapshots the slots bound to the owner into the registry's gather buffer; callers finish reading them (Registry.GatheredSlot) before another lookup.
    private int GatherOwners(Component owner, bool descendants)
    {
        if (owner == null)
            return 0;
        bool blocked = CoverageLifecycle.PlayerOwner(owner) || owner is LootItem && !owner.gameObject.activeInHierarchy;
        return _registry.GatherOwnerSlots(owner, blocked, descendants);
    }

    /// <summary>
    /// A native lifecycle hook is about to mutate the owner (pickup, pooling, door, window, destruction, reparenting): its slots are invalidated, or
    /// retired when the owner is leaving, before the mutation lands. Held player equipment retires without ever having been registered.
    /// </summary>
    /// <param name="owner">The owner component.</param>
    /// <param name="retire">Whether the owner is leaving the world.</param>
    internal void BeforeOwnerMutation(Component owner, bool retire)
    {
        if (ReferenceEquals(owner, null))
            return;
        using var scope = CoverageLifecycle.EnterOwnerScope(owner);
        if (CoverageLifecycle.PlayerOwner(owner))
        {
            // Held equipment that was never world loot has no membership. In
            // particular, do not add every bot weapon/ammo owner to retiredOwners.
            while (_registry.TryLastOwnerSlot(owner, out int held))
                Retire(held);
            _registry.ClearActivationDeadline(owner);
            return;
        }
        _gate?.Retained.ReleaseRetainedOwner(owner);
        if (retire)
            _registry.MarkOwnerRetired(owner);
        if (retire)
            _registry.ClearActivationDeadline(owner);
        int bound = GatherOwners(owner, false);
        // Retiring modifies the binding list. Mutations retain the existing
        // incarnation but immediately revoke every queued/applied proof.
        if (retire)
        {
            for (int n = 0; n < bound; n++)
                Retire(_registry.GatheredSlot(n));
        }
        else
        {
            for (int n = 0; n < bound; n++)
                Invalidate(_registry.GatheredSlot(n));
        }
    }

    /// <summary>A native lifecycle hook finished mutating the owner: queues it for inspection (with an activation grace period for a new or inactive one).</summary>
    /// <param name="owner">The owner component.</param>
    /// <param name="initialized">Whether the owner was just initialized.</param>
    internal void AfterOwnerMutation(Component owner, bool initialized)
    {
        if (owner == null)
            return;
        using var scope = CoverageLifecycle.EnterOwnerScope(owner);
        if (CoverageLifecycle.PlayerOwner(owner))
        {
            BeforeOwnerMutation(owner, true);
            return;
        }
        if (initialized)
            _registry.ClearOwnerRetired(owner);
        if (_registry.IsOwnerRetired(owner))
            return;
        float now = Time.unscaledTime;
        if (initialized || !owner.gameObject.activeInHierarchy)
            _registry.SetActivationDeadline(owner, now + 5);
        // The prefix already invalidated every bound slot, so a hook that only joins a burst loses nothing by not queuing another walk: the queue coalesces it.
        if (!_registry.EnqueueOwner(owner, now, initialized))
            Metrics?.Add(RuntimeMetrics.Counter.OwnerHooksAbsorbed);
    }

    /// <summary>The handoff variant of <see cref="BeforeOwnerMutation"/>: every slot bound to the owner joins the dirty journal first.</summary>
    /// <param name="owner">The owner component.</param>
    /// <param name="retire">Whether the owner is leaving the world.</param>
    internal void BeforeHandoffMutation(Component owner, bool retire)
    {
        if (ReferenceEquals(owner, null))
            return;
        using var scope = CoverageLifecycle.EnterOwnerScope(owner);
        int owned = GatherOwners(owner, false);
        for (int n = 0; n < owned; n++)
            MarkHandoffDirty(_registry.GatheredSlot(n));
        BeforeOwnerMutation(owner, retire);
    }

    /// <summary>The handoff variant of <see cref="AfterOwnerMutation"/>: init or reparent can adopt already tracked renderers after the prefix.</summary>
    /// <param name="owner">The owner component.</param>
    /// <param name="initialized">Whether the owner was just initialized.</param>
    internal void AfterHandoffMutation(Component owner, bool initialized)
    {
        if (owner == null)
            return;
        using var scope = CoverageLifecycle.EnterOwnerScope(owner);
        // Init/reparent can adopt already tracked renderers after its prefix.
        int owned = GatherOwners(owner, false);
        for (int n = 0; n < owned; n++)
        {
            int index = _registry.GatheredSlot(n);
            MarkHandoffDirty(index);
            Invalidate(index);
        }
        AfterOwnerMutation(owner, initialized);
    }

    private void InspectOwner(Component owner)
    {
        if (owner == null || _registry.IsOwnerRetired(owner) || !PcGeometryGate.SceneObject(owner))
            return;
        using var scope = CoverageLifecycle.EnterOwnerScope(owner);
        if (CoverageLifecycle.PlayerOwner(owner))
        {
            BeforeOwnerMutation(owner, true);
            return;
        }
        Metrics?.Add(OwnerInspectionCounter(owner));
        // Inactive pooled equipment cannot contribute candidates. Its bound
        // membership still retires, without descendant discovery.
        int bound = GatherOwners(owner, true);
        for (int n = 0; n < bound; n++)
            Retire(_registry.GatheredSlot(n));
        if (!owner.gameObject.activeInHierarchy)
            return;
        if (owner is WindowBreaker window && (window.IsDamaged || window.BrakeByDefault))
            return;
        _seams.Walk(owner.transform);
    }

    // Splits the inspections by owner kind, most specific type first (a container is also an interactive object).
    private static RuntimeMetrics.Counter OwnerInspectionCounter(Component owner) => owner switch
    {
        WindowBreaker => RuntimeMetrics.Counter.OwnerInspectionWindow,
        LootableContainer => RuntimeMetrics.Counter.OwnerInspectionContainer,
        WorldInteractiveObject => RuntimeMetrics.Counter.OwnerInspectionDoor,
        LootItem => RuntimeMetrics.Counter.OwnerInspectionLoot,
        _ => RuntimeMetrics.Counter.OwnerInspectionOther,
    };

    #endregion

    #region Coverage refresh

    /// <summary>Starts a coverage frame: the per-frame coverage time and the owner inspection count reset.</summary>
    internal void BeginCoverageFrame()
    {
        CoverageMs = 0;
        _ownerInspections = 0;
    }

    /// <summary>Starts a coverage pass; a slot already checked in the pass is not refreshed again by the audit.</summary>
    internal void BeginCoveragePass() => _coveragePass++;

    /// <summary>
    /// Adds the time since <paramref name="start"/> to the frame's coverage time and the coverage metrics.
    /// </summary>
    /// <param name="start">A <see cref="Stopwatch.GetTimestamp"/> value.</param>
    internal void RecordCoverageTime(long start)
    {
        double elapsed = MillisecondsSince(start);
        CoverageMs += elapsed;
        Metrics?.Duration(RuntimeMetrics.Counter.CoverageMs, elapsed);
        Metrics?.Add(RuntimeMetrics.Counter.CoverageCalls);
    }

    private static double MillisecondsSince(long start) => (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;

    /// <summary>
    /// Follows the native window manager's activation: when it flips, every pane (including static ones) is invalidated and re-evaluated before the
    /// native path can take over. Ownership transitions are rare.
    /// </summary>
    internal void SyncNativeGlass()
    {
        if (!_eligibility.SyncNativeGlass())
            return;
        // Ownership transitions are rare; invalidate every pane,
        // including static panes, before the native path can take over.
        for (int i = 0; i < _registry.Count; i++)
        {
            if (!_registry.IsRetired(i) && _registry.Kind(i) == 2)
            {
                _gate?.Retained.ReleaseRetainedForMutation(_registry.Renderer(i));
                Invalidate(i);
                uint valid = EligibleNow(i) ? 1u : 0u;
                if (_boxes.Valid(i) == 1)
                    _registry.RemoveEligible(2);
                _boxes.SetValid(i, valid);
                if (valid == 1)
                    _registry.AddEligible(2);
                MarkBoundsDirty(i);
            }
        }
    }

    /// <summary>
    /// Inspects the queued owners within the frame's budget (at most four per frame): a still-inactive owner inside its activation grace period is requeued,
    /// the others retire their stale slots and re-discover their subtree. Owners whose hooks keep arriving are not in the queue: the registry releases them
    /// once they have been hook-free for <see cref="RendererRegistry.OwnerQuietSeconds"/> (or inspected nothing for <see cref="RendererRegistry.OwnerMaxDeferSeconds"/>),
    /// and only into the same queue, so a release adds no budget and a hitch cannot start a catch-up burst.
    /// </summary>
    internal void DrainOwnerQueue()
    {
        float now = Time.unscaledTime;
        int released = _registry.PromoteSettledOwners(now);
        if (released > 0)
            Metrics?.Add(RuntimeMetrics.Counter.OwnerQuietReleased, released);
        for (int n = 0, limit = Math.Min(Math.Max(0, 4 - _ownerInspections), _registry.OwnerQueueCount); n < limit; n++)
        {
            _ownerInspections++;
            Metrics?.Add(RuntimeMetrics.Counter.OwnerInspections);
            var owner = _registry.DequeueOwner();
            if (owner != null
                && !_registry.IsOwnerRetired(owner)
                && !owner.gameObject.activeInHierarchy
                && _registry.TryGetActivationDeadline(owner, out float deadline)
                && now < deadline)
            {
                Metrics?.Add(RuntimeMetrics.Counter.OwnerDeferred);
                _registry.RequeueOwner(owner);
                continue;
            }
            if (!ReferenceEquals(owner, null))
            {
                _registry.ClearActivationDeadline(owner);
                _registry.NoteOwnerInspected(owner, now);
            }
            InspectOwner(owner);
        }
    }

    #endregion

    #region Dynamic geometry refresh

    /// <summary>
    /// Validates a dequeued dynamic slot's geometry immediately before a hide: a player part is rejected, otherwise the slot is refreshed outside the audit
    /// scope. Static slots are always valid.
    /// </summary>
    /// <param name="index">The slot.</param>
    /// <returns>True when the slot is still registered at the same version and has a valid box.</returns>
    internal bool ValidatePendingGeometry(int index) => _refresh.ValidatePendingGeometry(index);

    /// <summary>
    /// Re-reads a dynamic slot's native geometry and owner state and rebuilds its box when the proof volume no longer covers it. Cheap exits (retired,
    /// already checked this pass, cold-deferred, ineligible) read no native bounds.
    /// </summary>
    /// <param name="index">The slot.</param>
    /// <param name="auditScope">Whether the background audit is visiting the slot.</param>
    /// <param name="scheduledCold">Whether the visit is a cold-recovery visit.</param>
    /// <returns>True when native bounds were read.</returns>
    internal bool RefreshDynamicEntryCore(int index, bool auditScope, bool scheduledCold) => _refresh.RefreshDynamicEntryCore(index, auditScope, scheduledCold);

    #endregion

    #region Handoff journal

    /// <summary>Queues the slot for the handoff's next dirty reconciliation (a no-op while it is already dirty).</summary>
    /// <param name="index">The slot.</param>
    internal void MarkHandoffDirty(int index) => _reconciler.MarkDirty(index);

    /// <summary>Takes the oldest journal entry and reconciles its slot when it is still dirty; a slot reused after queuing reads a fresh, clean flag and is skipped.</summary>
    internal void ReconcileNextDirty() => _reconciler.ReconcileNext();

    /// <summary>
    /// Reconciles the slot with the PC gate's seed at the handoff: revokes a previous seeding, re-reads its geometry and owners, rebuilds its box and
    /// lets the startup seed adopt a retained hide. Retires a slot whose renderer or mesh is gone.
    /// </summary>
    /// <param name="i">The slot.</param>
    internal void ReconcileSeedEntry(int i) => _reconciler.ReconcileSeedEntry(i);

    #endregion
}
