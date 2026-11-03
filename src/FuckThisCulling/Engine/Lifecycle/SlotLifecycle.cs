using System;
using System.Collections.Generic;
using System.Diagnostics;
using EFT.Interactive;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The lifecycle of a registered slot: registration, invalidation, retirement, promotion, owner-mutation handling, the dynamic geometry refresh, the
/// handoff dirty journal and the eligibility rules that decide whether a slot is a query candidate.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Invalidate"/> is the only place that purges a slot from the structures that hold it for later (the pending-hide queue, the retry set, the
/// confirmation FIFO, the behind queue, the cold-recovery schedule and the packet guards) before the registry's version changes. Every operation that
/// changes what a slot's proof means (a retire, a promotion, an owner or geometry change, a policy change) goes through it.
/// </para>
/// <para>
/// Owns the per-slot handoff flags (<c>seeded</c>, <c>dirty</c>) and the dirty journal, the coverage pass counter, the native-glass flag and the
/// lifecycle counters. Writes the other tables only through their owners. It sits above every L1/L2 component and never references
/// <see cref="ResultConsumer"/>, which calls it. Main thread only.
/// </para>
/// <para>
/// Four edges still reach into the engine as <see cref="EngineSeams"/>, because the state or operation is engine-root owned: the preparation flag, the
/// coverage-active predicate (preparing, or mode D), the gameplay camera's culling mask and the subtree walk, plus the packet invalidation until the
/// packet guards are extracted. The audit population study is engine-private, so its events arrive as delegates (<see cref="BindAuditStudy"/>).
/// </para>
/// </remarks>
internal sealed class SlotLifecycle
{
    #region Construction

    /// <summary>The engine-root state and operations the lifecycle needs; transitional until the query pipeline and the packet guards exist.</summary>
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

        /// <summary>Marks the slot invalid in every recorded packet. Replaced by the packet guards.</summary>
        internal readonly Action<int> InvalidatePackets;

        /// <summary>Creates the seam set.</summary>
        /// <param name="preparing">The preparation flag.</param>
        /// <param name="coverageActive">The coverage-active predicate.</param>
        /// <param name="cameraMask">The camera's culling mask.</param>
        /// <param name="walk">The subtree walk.</param>
        /// <param name="invalidatePackets">The packet invalidation.</param>
        internal EngineSeams(Func<bool> preparing, Func<bool> coverageActive, Func<int> cameraMask, Action<Transform> walk, Action<int> invalidatePackets)
        {
            Preparing = preparing;
            CoverageActive = coverageActive;
            CameraMask = cameraMask;
            Walk = walk;
            InvalidatePackets = invalidatePackets;
        }
    }

    private struct Handoff
    {
        internal bool seeded;
        internal bool dirty;
    }

    private readonly PluginSettings _settings;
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
    private readonly EngineSeams _seams;
    // Created late by the staged engine; null until AttachDeltaCache.
    private VisibilityDeltaCache _deltaCache;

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
    /// <param name="seams">The engine-root state and operations.</param>
    internal SlotLifecycle(PluginSettings settings, PcGeometryGate gate, RendererRegistry registry, QueryBoxes boxes, CandidateTable candidates,
        HideQueue hideQueue, SuppressionLedger ledger, HeldMask heldMask, AuditLanes auditLanes, DisabledLodController disabledLods,
        ShadowProxyController shadows, GateHoldTracker gateHoldTracker, PcFollowLanes pcFollow, RendererSuppression suppression, BehindHides behind,
        HideScheduler scheduler, ConfirmationPolicy confirmation, EngineSeams seams)
    {
        _settings = settings;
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
        _seams = seams;
    }

    /// <summary>Sizes the per-slot handoff flags to the slot capacity.</summary>
    /// <param name="capacity">The registry capacity.</param>
    internal void Allocate(int capacity) => _handoff = new Handoff[capacity];

    /// <summary>Binds the delta cache the engine creates when the staged preparation allocates it.</summary>
    /// <param name="cache">The delta cache.</param>
    internal void AttachDeltaCache(VisibilityDeltaCache cache) => _deltaCache = cache;

    /// <summary>
    /// Binds (or, with nulls, unbinds) the audit population study's slot-keyed events. Transitional: the study is engine-private until it is extracted.
    /// </summary>
    /// <param name="added">A dynamic slot joined the audit.</param>
    /// <param name="removed">A slot left the audit.</param>
    /// <param name="query">The slot's query validity was observed.</param>
    /// <param name="deferred">A cold-recovery refresh was deferred.</param>
    /// <param name="policy">The slot's eligibility was evaluated.</param>
    /// <param name="change">The slot changed (kind 0 invalidation, 1 parent, 2 owners, 3 geometry, 4 retirement).</param>
    internal void BindAuditStudy(Action<int> added, Action<int> removed, Action<int, uint> query, Action<int> deferred, Action<int, AuditReason> policy, Action<int, int> change)
    {
        _auditAdded = added;
        _auditRemoved = removed;
        _auditQuery = query;
        _auditDeferred = deferred;
        _auditPolicy = policy;
        _auditChange = change;
    }

    #endregion

    #region State

    private Handoff[] _handoff;
    // Slots the handoff must re-reconcile, in journal order. A slot reused after queuing is skipped by its fresh dirty flag.
    private readonly Queue<int> _handoffDirty = new Queue<int>();
    private Action<int> _auditAdded;
    private Action<int> _auditRemoved;
    private Action<int, uint> _auditQuery;
    private Action<int> _auditDeferred;
    private Action<int, AuditReason> _auditPolicy;
    private Action<int, int> _auditChange;
    private bool _nativeGlassActive;
    private int _coveragePass;
    private int _ownerInspections;

    /// <summary>Whether the native window manager owns glass panes; panes are not covered while it does.</summary>
    internal bool NativeGlassActive => _nativeGlassActive;

    /// <summary>Milliseconds spent in coverage work this frame (owner drain, pending geometry validation, audit); reset by <see cref="BeginCoverageFrame"/>.</summary>
    internal double CoverageMs { get; private set; }

    /// <summary>The number of slot invalidations.</summary>
    internal long CoverageInvalidations { get; private set; }

    /// <summary>The number of invalidations that restored an owned slot.</summary>
    internal long CoverageRestorations { get; private set; }

    /// <summary>The number of slots in the handoff dirty journal (including entries a later reuse made stale).</summary>
    internal int HandoffDirtyCount => _handoffDirty.Count;

    #endregion

    #region Registration

    /// <summary>
    /// Registers a prepared candidate. Before the registry opens the candidate only joins the staging list; afterwards it takes a free dynamic slot or the
    /// next unused one (honoring the sealed capacity), resets every component's per-slot state on a reused slot and writes its first box.
    /// </summary>
    /// <param name="candidate">The candidate preparation or rediscovery produced.</param>
    internal void AddPreparedCandidate(RendererRegistry.Candidate candidate)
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
            _handoff[index] = default;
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
            registry.Place(index, candidate);
        _auditLanes.SetUnsupportedDriver(index, candidate.UnsupportedDriver);
        _heldMask.Sync(index);
        registry.RefreshBounds(index);
        registry.Index(index);
        if (_seams.Preparing())
        {
            // Late preparation/handoff additions already contributed their initial
            // box count; reconciliation must replace, not double-count, that box.
            _handoff[index].seeded = true;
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
        _seams.InvalidatePackets(index);
        _deltaCache.Invalidate(index);
        MarkBoundsDirty(index);
    }

    /// <summary>Reads the native window manager's state: panes are covered only while it is inactive. Called where the engine captures its coverage policy.</summary>
    internal void CaptureNativeGlass()
    {
        _nativeGlassActive = WindowsManager.Instance != null && WindowsManager.Instance.isActiveAndEnabled;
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
            _auditAdded?.Invoke(index);
        }
        else if (!audit)
            RemoveCoverageAudit(index);
        else
            _auditLanes.Sync(index);
    }

    private void RemoveCoverageAudit(int index)
    {
        _auditLanes.SetColdRemaining(index, 0);
        if (!_auditLanes.IsAudited(index))
            return;
        _auditRemoved?.Invoke(index);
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

    // The slot is retired, rebound or reused: a gate hold it still carries is released, then its LOD group is released and invalidated.
    private void DetachDisabledLod(int index)
    {
        _gateHoldTracker.ReleaseIfHeld(index);
        _disabledLods.Detach(index);
    }

    private void AttachShadowGroups(int index)
    {
        if (_shadows.Attach(index))
            _auditLanes.SyncIfAudited(index);
    }

    private void DetachShadowGroups(int index)
    {
        if (_shadows.Detach(index))
            _auditLanes.SyncIfAudited(index);
    }

    private void UpdateShadowBounds(int index, Bounds value, Bounds local, bool staticBatched)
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
        _auditPolicy?.Invoke(index, reason);
        return reason == AuditReason.Eligible;
    }

    /// <summary>The slot's eligibility reason.</summary>
    /// <param name="index">The slot.</param>
    /// <param name="count">Whether the evaluation is counted in the runtime metrics.</param>
    /// <returns>The reason; <see cref="AuditReason.Eligible"/> when the slot qualifies.</returns>
    internal AuditReason EligibilityReason(int index, bool count) => EligibilityReason(_registry.CoverageFacts(index), count);

    /// <summary>The eligibility reason of a renderer's facts (the census evaluates unregistered renderers).</summary>
    /// <param name="f">The renderer's facts.</param>
    /// <param name="count">Whether the evaluation is counted in the runtime metrics.</param>
    /// <returns>The reason; <see cref="AuditReason.Eligible"/> when the renderer qualifies.</returns>
    internal AuditReason EligibilityReason(in CoverageClassifier.Facts f, bool count)
    {
        var metrics = count ? Metrics : null;
        if (f.Retired)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityRetired);
            return AuditReason.Retired;
        }
        if (f.Renderer == null)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityMissingRenderer);
            return AuditReason.MissingRenderer;
        }
        if (f.Proxy)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityProxy);
            return AuditReason.Proxy;
        }
        if (f.Sky)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilitySky);
            return AuditReason.Sky;
        }
        var coverage = CoverageReason(f, count);
        if (coverage != AuditReason.Eligible)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityCoverage);
            return coverage;
        }
        var gameObject = f.GameObject ?? f.Renderer.gameObject;
        if (!gameObject.activeInHierarchy)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityInactive);
            return AuditReason.Inactive;
        }
        int layer = 1 << gameObject.layer;
        if ((_seams.CameraMask() & layer) == 0 || (_registry.ReservedLayerMask & layer) != 0)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityLayer);
            return AuditReason.Layer;
        }
        bool eligible = _seams.CoverageActive() && (f.Kind != 2 || _settings.IncludePanes.Value);
        metrics?.Add(eligible ? RuntimeMetrics.Counter.EligibilityAccepted : RuntimeMetrics.Counter.EligibilityPolicy);
        return eligible ? AuditReason.Eligible : AuditReason.Policy;
    }

    /// <summary>Whether a renderer's facts pass the coverage rules (the census explains an unregistered renderer with it).</summary>
    /// <param name="f">The renderer's facts.</param>
    /// <returns>True when only the coverage rules are checked and they pass.</returns>
    internal bool CoverageEligible(in CoverageClassifier.Facts f) => CoverageReason(f, true) == AuditReason.Eligible;

    private AuditReason CoverageReason(in CoverageClassifier.Facts f, bool count)
    {
        var reason = CoverageClassifier.Coverage(f, _nativeGlassActive, _settings);
        if (count)
            RecordCoverageReason(reason);
        return reason;
    }

    private static void RecordCoverageReason(AuditReason reason)
    {
        var metrics = Metrics;
        switch (reason)
        {
            case AuditReason.Player:
                metrics?.Add(RuntimeMetrics.Counter.CoveragePlayer);
                break;
            case AuditReason.UnknownDriver:
                metrics?.Add(RuntimeMetrics.Counter.CoverageUnknownDriver);
                break;
            case AuditReason.NativeGlass:
                metrics?.Add(RuntimeMetrics.Counter.CoverageNativeGlass);
                break;
            case AuditReason.Window:
                metrics?.Add(RuntimeMetrics.Counter.CoverageWindow);
                break;
            case AuditReason.Loot:
                metrics?.Add(RuntimeMetrics.Counter.CoverageLoot);
                break;
            case AuditReason.Movable:
                metrics?.Add(RuntimeMetrics.Counter.CoverageMovable);
                break;
        }
    }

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
        _auditQuery?.Invoke(index, _boxes.Valid(index));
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
        _auditChange?.Invoke(index, 0);
        _candidates.SetLastState(index, CandidateTable.NoState);
        _auditLanes.SetColdRemaining(index, 0);
        _candidates.SetAdmitted(index, false);
        _candidates.SetOccludedSamples(index, 0);
        _registry.BumpVersion(index);
        _seams.InvalidatePackets(index);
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
        _auditChange?.Invoke(index, 4);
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
            for (int n = 0; n < bound; n++)
                Invalidate(_registry.GatheredSlot(n));
    }

    /// <summary>A native lifecycle hook finished mutating the owner: queues it for inspection (with an activation grace period for a new or inactive one).</summary>
    /// <param name="owner">The owner component.</param>
    /// <param name="initialized">Whether the owner was just initialized.</param>
    internal void AfterOwnerMutation(Component owner, bool initialized)
    {
        if (owner == null)
            return;
        if (CoverageLifecycle.PlayerOwner(owner))
        {
            BeforeOwnerMutation(owner, true);
            return;
        }
        if (initialized)
            _registry.ClearOwnerRetired(owner);
        if (_registry.IsOwnerRetired(owner))
            return;
        if (initialized || !owner.gameObject.activeInHierarchy)
            _registry.SetActivationDeadline(owner, Time.unscaledTime + 5);
        _registry.EnqueueOwner(owner);
    }

    /// <summary>The handoff variant of <see cref="BeforeOwnerMutation"/>: every slot bound to the owner joins the dirty journal first.</summary>
    /// <param name="owner">The owner component.</param>
    /// <param name="retire">Whether the owner is leaving the world.</param>
    internal void BeforeHandoffMutation(Component owner, bool retire)
    {
        if (ReferenceEquals(owner, null))
            return;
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
        if (CoverageLifecycle.PlayerOwner(owner))
        {
            BeforeOwnerMutation(owner, true);
            return;
        }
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

    /// <summary>
    /// Follows the native window manager's activation: when it flips, every pane (including static ones) is invalidated and re-evaluated before the
    /// native path can take over. Ownership transitions are rare.
    /// </summary>
    internal void SyncNativeGlass()
    {
        bool manager = WindowsManager.Instance != null && WindowsManager.Instance.isActiveAndEnabled;
        if (manager == _nativeGlassActive)
            return;
        _nativeGlassActive = manager;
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
    /// the others retire their stale slots and re-discover their subtree.
    /// </summary>
    internal void DrainOwnerQueue()
    {
        for (int n = 0, limit = Math.Min(Math.Max(0, 4 - _ownerInspections), _registry.OwnerQueueCount); n < limit; n++)
        {
            _ownerInspections++;
            Metrics?.Add(RuntimeMetrics.Counter.OwnerInspections);
            var owner = _registry.DequeueOwner();
            if (owner != null
                && !_registry.IsOwnerRetired(owner)
                && !owner.gameObject.activeInHierarchy
                && _registry.TryGetActivationDeadline(owner, out float deadline)
                && Time.unscaledTime < deadline)
            {
                Metrics?.Add(RuntimeMetrics.Counter.OwnerDeferred);
                _registry.RequeueOwner(owner);
                continue;
            }
            if (!ReferenceEquals(owner, null))
                _registry.ClearActivationDeadline(owner);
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
            RecordCoverageTime(start);
        }
    }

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
                _auditLanes.SetColdRemaining(index, 0);
            if (registry.IsChecked(index, _coveragePass))
            {
                Metrics?.Add(RuntimeMetrics.Counter.AuditAlreadyChecked);
                return false;
            }
            var r = registry.Renderer(index);
            if (r == null)
            {
                Metrics?.Add(RuntimeMetrics.Counter.AuditMissingRenderer);
                Retire(index);
                return false;
            }
            bool playerChecked = _ledger.IsOwned(index) || registry.AttachedToPlayer(index);
            if (playerChecked && RejectPlayerAncestry(index))
            {
                Metrics?.Add(RuntimeMetrics.Counter.AuditPlayer);
                registry.MarkChecked(index, _coveragePass);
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
                    _auditDeferred?.Invoke(index);
                    // Do not dedupe a later direct/pending validation this pass.
                    return false;
                }
                _auditLanes.SetColdRemaining(index, 0);
            }
            bool ownerChanged = parent != registry.Parent(index) || anchor == null || (ReferenceEquals(anchor, transform) ? parent : anchor.parent) != registry.AnchorParent(index);
            if (ownerChanged)
            {
                if (parent != registry.Parent(index))
                    _auditChange?.Invoke(index, 1);
                _auditChange?.Invoke(index, 2);
                _gate?.Retained.ReleaseRetainedForMutation(r);
                Invalidate(index);
                if (boxes.Valid(index) == 1)
                    registry.RemoveEligible(registry.Kind(index));
                DetachShadowGroups(index);
                DetachDisabledLod(index);
                boxes.SetValid(index, 0);
                RebindOwners(index);
                registry.SetParent(index, parent);
                registry.SetAttachedToPlayer(index, !playerChecked && r.GetComponentInParent<EFT.Player>(true) != null);
                playerChecked = true;
                MarkBoundsDirty(index);
                AttachShadowGroups(index);
            }
            fullRefresh = true;
            _auditLanes.SetUnsupportedDriver(index, registry.HasUnsupportedDriver(index));
            bool eligible = EligibleNow(index);
            if (!eligible || !_ledger.IsOwned(index) && (!r.enabled || r.forceRenderingOff) && _gate?.Retained.HasRetainedHidden(r) != true)
            {
                Metrics?.Add(RuntimeMetrics.Counter.AuditIneligibleOrDisabled);
                Metrics?.Add(eligible ? RuntimeMetrics.Counter.AuditExternalDisabled : RuntimeMetrics.Counter.AuditIneligible);
                if (boxes.Valid(index) == 1 || _ledger.IsOwned(index) || _hideQueue.IsPending(index) || _candidates.IsDesired(index))
                {
                    Invalidate(index);
                    if (boxes.Valid(index) == 1)
                        registry.RemoveEligible(registry.Kind(index));
                    boxes.SetValid(index, 0);
                    MarkBoundsDirty(index);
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
                    _auditLanes.SetColdRemaining(index, 3);
                registry.MarkChecked(index, _coveragePass);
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
                    _gate?.Retained.ReleaseRetainedForMutation(r);
                if (_auditChange != null && (matrix != registry.Matrix(index) || mesh != registry.Mesh(index) || !b.Equals(registry.RawBounds(index)) || axesChanged))
                    _auditChange(index, 3);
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
                    UpdateShadowBounds(index, b, local, staticBatched);
                    registry.MarkChecked(index, _coveragePass);
                    return true;
                }
                if (!ownerChanged)
                {
                    Invalidate(index);
                    if (boxes.Valid(index) == 1)
                        registry.RemoveEligible(registry.Kind(index));
                }
                registry.SetMatrix(index, matrix);
                registry.SetParent(index, parent);
                registry.SetMesh(index, mesh);
                UpdateShadowBounds(index, b, local, staticBatched);
                boxes.Set(index, MakeBox(index, b));
                boxes.SetValid(index, valid);
                if (valid == 1)
                {
                    registry.AddEligible(registry.Kind(index));
                    registry.NoteEligibleLayer((registry.GameObject(index) ?? r.gameObject).layer);
                }
                MarkBoundsDirty(index);
                Metrics?.Add(RuntimeMetrics.Counter.AuditRebuilt);
            }
            else
                Metrics?.Add(RuntimeMetrics.Counter.AuditUnchanged);
            registry.SetLocalBounds(index, local, staticBatched);
            _auditQuery?.Invoke(index, boxes.Valid(index));
            registry.MarkChecked(index, _coveragePass);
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

    private bool RejectPlayerAncestry(int index)
    {
        var registry = _registry;
        var renderer = registry.Renderer(index);
        if (renderer == null)
            return true;
        bool player = renderer.GetComponentInParent<EFT.Player>(true) != null;
        if (player)
        {
            _gate?.Retained.ReleaseRetainedForMutation(renderer);
            DetachDisabledLod(index);
            if (!registry.AttachedToPlayer(index) || _ledger.IsOwned(index) || _hideQueue.IsPending(index) || _candidates.IsDesired(index) || _boxes.Valid(index) == 1)
            {
                Invalidate(index);
                if (_boxes.Valid(index) == 1)
                    registry.RemoveEligible(registry.Kind(index));
                _boxes.SetValid(index, 0);
                MarkBoundsDirty(index);
            }
            registry.SetAttachedToPlayer(index, true);
            return true;
        }
        if (registry.AttachedToPlayer(index))
        {
            Invalidate(index);
            if (_boxes.Valid(index) == 1)
                registry.RemoveEligible(registry.Kind(index));
            _boxes.SetValid(index, 0);
            registry.SetAttachedToPlayer(index, false);
            RebindOwners(index);
            MarkBoundsDirty(index);
        }
        return false;
    }

    private static double MillisecondsSince(long start) => (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;

    #endregion

    #region Handoff journal

    /// <summary>Queues the slot for the handoff's next dirty reconciliation (a no-op while it is already dirty).</summary>
    /// <param name="index">The slot.</param>
    internal void MarkHandoffDirty(int index)
    {
        if (_handoff[index].dirty)
            return;
        _handoff[index].dirty = true;
        _handoffDirty.Enqueue(index);
    }

    /// <summary>Takes the oldest journal entry and reconciles its slot when it is still dirty; a slot reused after queuing reads a fresh, clean flag and is skipped.</summary>
    internal void ReconcileNextDirty()
    {
        int index = _handoffDirty.Dequeue();
        if (_handoff[index].dirty)
            ReconcileSeedEntry(index);
    }

    /// <summary>
    /// Reconciles the slot with the PC gate's seed at the handoff: revokes a previous seeding, re-reads its geometry and owners, rebuilds its box and
    /// lets the startup seed adopt a retained hide. Retires a slot whose renderer or mesh is gone.
    /// </summary>
    /// <param name="i">The slot.</param>
    internal void ReconcileSeedEntry(int i)
    {
        var registry = _registry;
        bool changed = _handoff[i].dirty;
        _handoff[i].dirty = false;
        if (registry.IsRetired(i))
            return;
        var renderer = registry.Renderer(i);
        var filter = registry.Filter(i);
        if (renderer == null || filter == null || filter.sharedMesh == null)
        {
            Retire(i);
            return;
        }
        if (_handoff[i].seeded)
        {
            Invalidate(i);
            if (_boxes.Valid(i) == 1)
                registry.RemoveEligible(registry.Kind(i));
        }
        registry.SetPcMembership(i, _gate.Owned.Contains(renderer), _gate.Proxies.Contains(renderer));
        var matrix = renderer.localToWorldMatrix;
        var parent = registry.Transform(i).parent;
        var mesh = filter.sharedMesh;
        var local = renderer.localBounds;
        bool staticBatched = renderer.isPartOfStaticBatch;
        bool ownersChanged = changed || registry.NeedsOwnerRevalidation(i);
        if (ownersChanged)
        {
            DetachShadowGroups(i);
            RebindOwners(i);
            registry.Reclassify(i);
            _auditLanes.SetUnsupportedDriver(i, registry.HasUnsupportedDriver(i));
            registry.SetParent(i, parent);
            registry.SetAttachedToPlayer(i, renderer.GetComponentInParent<EFT.Player>(true) != null);
            AttachShadowGroups(i);
            SyncCoverageAudit(i);
        }
        if (registry.IsDynamic(i) || ownersChanged || parent != registry.Parent(i) || matrix != registry.Matrix(i) || mesh != registry.Mesh(i)
            || _boxes.Coverage.OrientedBounds && (!local.Equals(registry.LocalBounds(i)) || staticBatched != registry.StaticBatched(i)))
        {
            UpdateShadowBounds(i, renderer.bounds, local, staticBatched);
            registry.SetMatrix(i, matrix);
            registry.SetParent(i, parent);
            registry.SetMesh(i, mesh);
        }
        registry.SetStartupCandidate(i, _gate.HasStartupHidden(renderer) || _gate.Retained.HasRetainedHidden(renderer));
        _boxes.Set(i, MakeBox(i, registry.RawBounds(i)));
        _candidates.SetLastState(i, 3);
        if (mesh == null)
            _boxes.SetValid(i, 0);
        _deltaCache.Configure(i, registry.Kind(i), _boxes.Valid(i) == 1);
        _pcFollow.Sync(i, _deltaCache);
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
