using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// Hidden-LOD disabling (<c>[Experiments] DisableHiddenLodGroups</c>, default on, captured when Hi-Z starts). While every renderer of an enabled LODGroup is
/// fully hidden (enabled=false or forceRenderingOff; never ShadowsOnly), <c>LODGroup.enabled=false</c> removes the group from Unity's LODGroupManager so
/// CalculateLODMasks no longer visits it. A member is hidden when engine-owned-hidden or held hidden by the PC gate's own write (retained/follower state;
/// <c>PcGeometryGate.HidesDetail</c>).
/// </summary>
/// <remarks>
/// Disabling clears every member's LOD registration and a disabled group draws every level of any drawable member, so the group is re-enabled BEFORE any
/// member can draw (colour or shadow) on every exit path, including every PC-gate reveal. Groups owned by Perfect Culling static cells are never touched.
/// This class is the entry point other components call: it owns the shadow-topology phase, the catch-up cursor and the hidden-member counting of ownership
/// transitions, and builds the parts that hold the rest. <see cref="LodMembership"/> holds the per-slot group link and resolution flag and the hidden
/// predicates, <see cref="LodGroupResolver"/> the tracked groups, <see cref="LodGroupSwitch"/> the dwell queue, the active list, the audit cursors, the counters
/// and every <c>LODGroup.enabled</c> write, and <see cref="LodGroupCensus"/> the census classification. This class, the resolver and the switch are the only
/// writers of <see cref="DisabledLodGroup"/> and of <see cref="ShadowLodState.lodGroup"/>. They read the registry, the suppression ledger, the gate hold table
/// and the gate's queries; they never write them. Slots are registry slot indices. Main thread only.
/// </remarks>
internal sealed class DisabledLodController
{
    #region Budgets

    /// <summary>
    /// New group disables per frame. Toggles walk cached renderers and may wait on transform jobs, so new disables are budgeted; releases are not.
    /// </summary>
    internal const int GroupsPerFrame = 128;

    /// <summary>
    /// Active groups visited by the audit per frame. The audit visits are cheap and allocation-free (managed counters, then a few native flag reads), so they run
    /// every frame inside the hide-apply timer; the allocating membership checks have their own time-based pacing (<see cref="MembershipCheckIntervalSeconds"/>).
    /// </summary>
    internal const int AuditGroupsPerFrame = 32;

    /// <summary>
    /// The most active groups whose membership one membership pass revalidates (<c>GetLODs</c> allocates), and so the per-frame cap: the audit runs at most
    /// once per frame and a pass runs at most once per <see cref="MembershipCheckIntervalSeconds"/>. Membership is additionally re-validated on apply only
    /// when the last validation is stale (<see cref="MembershipRevalidateSeconds"/>).
    /// </summary>
    internal const int MembershipChecksPerFrame = 2;

    /// <summary>
    /// Minimum realtime seconds between membership passes (<c>Time.realtimeSinceStartup</c>, so the allocation rate does not scale with the frame rate).
    /// A pass checks up to <see cref="MembershipChecksPerFrame"/> groups, so the steady rate is at most 40 checks/s: 1,000 active groups complete a cycle in 25 s,
    /// and the 30-40 thousand a spun Customs census reaches (see docs/experiments.md) in 13-17 minutes. Membership only changes through another mod's
    /// <c>SetLODs</c> on a hidden group (every plugin-side mutation releases the group first, and apply re-validates a group older than
    /// <see cref="MembershipRevalidateSeconds"/>), so this cursor is a slow backstop. The old cadence of 2 per frame was 120 checks/s at 60 fps and 288 at 144 fps.
    /// The next pass is due one interval after the last one ran, not one interval after the last one was due, so a hitch costs one pass and never a catch-up burst.
    /// </summary>
    internal const float MembershipCheckIntervalSeconds = 0.05f;

    /// <summary>Age in seconds after which apply re-walks a group's membership.</summary>
    internal const float MembershipRevalidateSeconds = 5f;

    /// <summary>
    /// Apply-time membership walks (<c>GetLODs</c> allocates) per frame. It caps the allocation burst when many never-validated or stale groups come due in one
    /// frame; it never skips a validation. The group that would exceed it stays queued at the head in dwell order (enabled, i.e. vanilla) and the pass ends,
    /// so the next frame resumes where this one stopped. Walks and disables are independent budgets: <see cref="GroupsPerFrame"/> still bounds disables.
    /// 8 per frame still drains up to ~480 groups/s at 60 fps while keeping one frame's walk allocation to a few KB; the audit's separate membership pacing
    /// is <see cref="MembershipCheckIntervalSeconds"/>.
    /// </summary>
    internal const int ApplyValidationsPerFrame = 8;

    /// <summary>
    /// Seconds (realtime, so it is frame-rate independent and matches the membership stamp) a group must stay completely hidden before it is disabled.
    /// Fast turns flip small distant objects hidden&lt;-&gt;visible within a few frames; disabling those groups only to release them on the next reveal costs
    /// setter calls and LODGroupManager churn. Any member reveal cancels the dwell with no write; releases stay immediate. The effective dwell is a minimum:
    /// a re-hidden group can wait up to one more dwell.
    /// </summary>
    internal const float DwellSeconds = .75f;

    /// <summary>
    /// Slots the catch-up pass scans per frame. Group resolution and counting are deferred while the shadow topology is being built: a member that is neither
    /// a registry entry nor a known <see cref="ShadowLodState"/> would otherwise make the group permanently ineligible only because its proxy state does not
    /// exist yet. After the topology is final the catch-up pass resolves every owned or gate-held member that was not resolved or counted, and replays gate
    /// hides that happened before the hooks were bound or before the entry was registered. Bounded per frame, idle otherwise.
    /// </summary>
    internal const int CatchupScanPerFrame = 4096;

    /// <summary>Slots the catch-up pass resolves per frame.</summary>
    internal const int CatchupResolvePerFrame = 96;

    #endregion

    private readonly bool _disableLods;
    private readonly RendererRegistry _registry;
    private readonly LodMembership _membership;
    private readonly LodGroupSwitch _switch;
    private readonly LodGroupResolver _resolver;
    private readonly LodGroupCensus _census;
    private bool _catchupActive;
    private int _catchupCursor;
    // True from construction until the shadow topology is final; _finalizing is true while finalize writes run after preparation. Together they defer
    // group resolution until the shadow topology is final; see the catch-up pass.
    private bool _topologyPreparing = true, _finalizing;

    #region Construction

    /// <summary>
    /// Creates a controller with no per-slot storage. <see cref="Allocate"/> sizes it once the registry capacity is known.
    /// </summary>
    /// <param name="registry">Slot identity: renderer, retirement and renderer-to-slot lookup.</param>
    /// <param name="ledger">The engine's owned hides; read for the hidden-member predicate.</param>
    /// <param name="gateHolds">The slots the PC gate holds hidden; read for the hidden-member predicate.</param>
    /// <param name="pc">The Perfect Culling gate, for its read queries. May be null where no gate exists.</param>
    /// <param name="disableLods">The captured <c>DisableHiddenLodGroups</c> setting. When false every method is inert and no group is ever tracked.</param>
    internal DisabledLodController(RendererRegistry registry, SuppressionLedger ledger, GateHoldTable gateHolds, PcGeometryGate pc, bool disableLods)
    {
        _registry = registry;
        _disableLods = disableLods;
        _membership = new LodMembership(registry, ledger, gateHolds, pc, disableLods);
        _switch = new LodGroupSwitch(_membership, gateHolds, disableLods);
        _resolver = new LodGroupResolver(registry, ledger, gateHolds, _membership, _switch);
        _census = new LodGroupCensus(registry, ledger, gateHolds, _membership, _resolver, disableLods);
    }

    #endregion

    #region Sizing

    /// <summary>
    /// Grows the per-slot storage to the registry's slot capacity. Capacity only grows; existing links are kept.
    /// </summary>
    /// <param name="capacity">The sealed slot capacity.</param>
    internal void Allocate(int capacity) => _membership.Allocate(capacity);

    /// <summary>
    /// A slot reused by a different renderer starts unresolved and unlinked. <see cref="Detach"/> already clears an enabled controller's link before reuse.
    /// </summary>
    /// <param name="slot">The reused slot.</param>
    internal void ResetSlot(int slot) => _membership.ClearSlot(slot);

    #endregion

    #region State and counters

    /// <summary>Whether the setting is on. When false every other method is inert.</summary>
    internal bool Enabled => _disableLods;

    /// <summary>The number of groups currently disabled.</summary>
    internal int DisabledGroupCount => _switch.DisabledGroupCount;

    /// <summary>The number of groups tracked (resolved and not forgotten).</summary>
    internal int TrackedGroupCount => _resolver.TrackedGroupCount;

    /// <summary>The number of tracked groups that can never be disabled.</summary>
    internal int IneligibleGroupCount => _switch.IneligibleGroupCount;

    /// <summary>Group disables written.</summary>
    internal long Applies => _switch.Applies;

    /// <summary>Group releases: a write, a relinquish or a destroyed drop.</summary>
    internal long Releases => _switch.Releases;

    /// <summary>Releases triggered by the audit or membership revalidation.</summary>
    internal long AuditReleases => _switch.AuditReleases;

    /// <summary>The releases that found the group already enabled and wrote nothing.</summary>
    internal long Relinquished => _switch.Relinquished;

    /// <summary>Whether the catch-up pass still has slots to visit.</summary>
    internal bool CatchupActive => _catchupActive;

    /// <summary>The status suffix for the activation line and diagnostics; empty when the setting is off.</summary>
    internal string Status => _disableLods ? " disabledLods=" + _switch.DisabledGroupCount + "/" + _resolver.TrackedGroupCount + " ineligible=" + _switch.IneligibleGroupCount : "";

    /// <summary>Whether group resolution waits for the shadow topology to become final.</summary>
    internal bool ResolutionDeferred => _topologyPreparing || _finalizing;

    /// <summary>
    /// Whether the shadow topology is being rebuilt (from construction, or <see cref="BeginShadowTopology"/>, until <see cref="BeginShadowFinalize"/>). The shadow
    /// policy writes no shadow renderer meanwhile; this controller is the single owner of the phase.
    /// </summary>
    internal bool ShadowTopologyPreparing => _topologyPreparing;

    /// <summary>Whether the slot's group was resolved (it may still have no group, or an ineligible one).</summary>
    /// <param name="slot">A slot below the allocated capacity.</param>
    internal bool IsResolved(int slot) => _membership.IsResolved(slot);

    #endregion

    #region Shadow topology

    /// <summary>
    /// The shadow topology is being rebuilt: group resolution is deferred until <see cref="BeginShadowFinalize"/>.
    /// </summary>
    internal void BeginShadowTopology() => _topologyPreparing = true;

    /// <summary>
    /// The shadow topology is final and finalize writes begin; resolution stays deferred until <see cref="EndShadowFinalize"/>.
    /// </summary>
    internal void BeginShadowFinalize()
    {
        _topologyPreparing = false;
        _finalizing = true;
    }

    /// <summary>
    /// Finalize writes are done: complete groups are re-queued, resolution is allowed, and the catch-up pass starts.
    /// </summary>
    internal void EndShadowFinalize()
    {
        RequeueAll();
        _finalizing = false;
        StartCatchup();
    }

    /// <summary>
    /// Registers a shadow state so group resolution can classify its renderer as a managed shadow member. Called for every state of the final topology
    /// after <see cref="ResetShadowStates"/>, in the order siblings, prepared states, group shadows (a later registration of a renderer wins).
    /// </summary>
    /// <param name="state">A shadow state; ignored when it has no renderer or the setting is off.</param>
    internal void IndexShadowState(ShadowLodState state) => _membership.IndexShadowState(state);

    /// <summary>
    /// The topology is rebuilt: groups whose membership depended on it (shadow members, or members that were unmanaged) are dropped and re-resolved lazily
    /// by the catch-up pass instead of staying ineligible forever, and the shadow-state index is cleared.
    /// </summary>
    internal void ResetShadowStates()
    {
        if (!_disableLods)
            return;
        _resolver.ForgetTopologyDependent();
        _membership.ClearShadowStates();
    }

    /// <summary>
    /// The state is being retired/replaced: its group draw-releases before the proxy can change, and the back-link is cleared.
    /// </summary>
    /// <param name="state">The shadow state being retired.</param>
    internal void InvalidateShadow(ShadowLodState state)
    {
        if (!_disableLods)
            return;
        if (state.lodGroup != null)
            _switch.Invalidate(state.lodGroup, "shadow-state-replaced");
        state.lodGroup = null;
    }

    /// <summary>
    /// A shadow member's suppression changed. Must run before the shadow policy writes the renderer: an un-suppressed member may draw immediately.
    /// </summary>
    /// <param name="state">The shadow state.</param>
    /// <param name="suppressed">The new suppression.</param>
    internal void ShadowChanged(ShadowLodState state, bool suppressed)
    {
        if (!_disableLods)
            return;
        var g = state.lodGroup;
        if (g == null || g.ineligible)
            return;
        g.shadowHidden += suppressed ? 1 : -1;
        if (!suppressed)
        {
            g.hiddenSince = -1f;
            _switch.Release(g);
            return;
        }
        _switch.QueueGroup(g);
    }

    /// <summary>
    /// The shadow member is about to draw: its group is re-enabled first.
    /// </summary>
    /// <param name="state">The shadow state.</param>
    internal void ReleaseShadow(ShadowLodState state)
    {
        if (state.lodGroup != null)
            _switch.Release(state.lodGroup);
    }

    private void RequeueAll()
    {
        if (!_disableLods)
            return;
        _resolver.RequeueAll();
    }

    #endregion

    #region Ownership transitions

    /// <summary>
    /// An engine ownership change of the slot (every owned transition). With <paramref name="owned"/> false this precedes any renderer flag write of the
    /// Restore path: the group is re-enabled before the member can draw.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="owned">The new ownership.</param>
    /// <param name="gateTransfer">The slot was held by the PC gate and the engine just claimed it (ClaimRetainedHidden): the member stays counted hidden exactly once, only its owner changes.</param>
    internal void OwnerChanged(int slot, bool owned, bool gateTransfer)
    {
        if (!_disableLods)
            return;
        bool transfer = gateTransfer && _membership.IsResolved(slot);
        try
        {
            if (owned && !_membership.IsResolved(slot))
            {
                // Deferred until the shadow topology is final; the catch-up pass resolves and counts this member.
                if (ResolutionDeferred)
                    return;
                _resolver.Resolve(slot);
            }
            var state = _membership.Group(slot);
            if (state == null)
                return;
            if (!owned)
            {
                _switch.Release(state);
                state.hiddenSince = -1f;
                if (!state.ineligible)
                    state.hidden--;
                return;
            }
            if (state.ineligible)
                return;
            if (!transfer)
                state.hidden++;
            _switch.QueueGroup(state);
        }
        catch
        {
            var g = _membership.Group(slot);
            if (g != null)
                _switch.Invalidate(g, "exception");
        }
        finally
        {
            _resolver.ClearScratch();
        }
    }

    /// <summary>
    /// First half of a gate hide of the slot: resolves the group and its membership when needed. Returns false when resolution threw (the group is then
    /// invalidated and the gate hold must not be recorded). The caller records the gate hold and then calls <see cref="CountHeld"/>.
    /// </summary>
    /// <param name="slot">The slot the gate just hid.</param>
    internal bool ResolveForHold(int slot)
    {
        try
        {
            if (!_membership.IsResolved(slot))
                _resolver.Resolve(slot);
            return true;
        }
        catch
        {
            var g = _membership.Group(slot);
            if (g != null)
                _switch.Invalidate(g, "exception");
            return false;
        }
        finally
        {
            _resolver.ClearScratch();
        }
    }

    /// <summary>
    /// Counts a gate-held (or catch-up replayed) member as hidden for its group and starts the dwell exactly like an engine-owned hide. A null or ineligible
    /// group counts nothing (no LODGroup, PC static-cell group, unregistered or duplicate member).
    /// </summary>
    /// <param name="slot">The held slot; resolved here when not yet resolved.</param>
    internal void CountHeld(int slot)
    {
        try
        {
            if (!_membership.IsResolved(slot))
                _resolver.Resolve(slot);
            var state = _membership.Group(slot);
            if (state == null || state.ineligible)
                return;
            state.hidden++;
            _switch.QueueGroup(state);
        }
        catch
        {
            var g = _membership.Group(slot);
            if (g != null)
                _switch.Invalidate(g, "exception");
        }
        finally
        {
            _resolver.ClearScratch();
        }
    }

    /// <summary>
    /// The slot's gate hold was released (the caller already cleared the hold): the member no longer counts as hidden and its group's dwell is cancelled.
    /// </summary>
    /// <param name="slot">The slot.</param>
    internal void GateHoldReleased(int slot)
    {
        var state = _membership.Group(slot);
        if (!_disableLods || state == null || state.ineligible)
            return;
        state.hidden--;
        state.hiddenSince = -1f;
    }

    /// <summary>
    /// Re-enables the slot's group, if it has one, before the member can draw.
    /// </summary>
    /// <param name="slot">The slot.</param>
    internal void ReleaseSlot(int slot)
    {
        var state = _membership.Group(slot);
        if (_disableLods && state != null)
            _switch.Release(state);
    }

    /// <summary>
    /// An owned member's own shadow is about to draw (<paramref name="drawing"/> true: a <c>ShadowsOnly</c> member counts as drawing for the group predicate, so
    /// the group is re-enabled and its dwell cancelled before the renderer is written), or has just stopped drawing (the member is fully hidden again and the group
    /// may start its dwell). The member stays counted hidden by <see cref="OwnerChanged"/> throughout; only its native state changes.
    /// </summary>
    /// <param name="slot">The owned slot.</param>
    /// <param name="drawing">Whether the member draws (its shadow) now.</param>
    internal void MemberShadowChanged(int slot, bool drawing)
    {
        var state = _membership.Group(slot);
        if (!_disableLods || state == null)
            return;
        if (drawing)
        {
            state.hiddenSince = -1f;
            _switch.Release(state);
            return;
        }
        if (!state.ineligible)
            _switch.QueueGroup(state);
    }

    /// <summary>
    /// The slot is retired, rebound or reused: its group is released and invalidated and the link and resolution are dropped.
    /// </summary>
    /// <param name="slot">The slot.</param>
    internal void Detach(int slot)
    {
        if (!_disableLods)
            return;
        var g = _membership.Group(slot);
        if (g != null)
            _switch.Invalidate(g);
        _membership.ClearSlot(slot);
    }

    #endregion

    #region Catch-up

    private void StartCatchup()
    {
        if (!_disableLods)
            return;
        _catchupActive = true;
        _catchupCursor = 0;
    }

    /// <summary>
    /// Whether a catch-up step may run now: the pass is active, the setting is on, the shadow topology is final and a gate exists.
    /// </summary>
    internal bool CatchupRunnable => _catchupActive && _disableLods && !ResolutionDeferred && _membership.HasGate;

    /// <summary>
    /// Takes the next slot of the current catch-up step, bounded by the per-frame scan and resolve budgets.
    /// </summary>
    /// <param name="scanned">Slots already taken this step.</param>
    /// <param name="resolved">Slots already resolved this step.</param>
    /// <param name="slot">The slot to visit.</param>
    /// <returns>False when the step is over.</returns>
    internal bool NextCatchupSlot(int scanned, int resolved, out int slot)
    {
        if (_catchupCursor < _registry.Count && scanned < CatchupScanPerFrame && resolved < CatchupResolvePerFrame)
        {
            slot = _catchupCursor++;
            return true;
        }
        slot = -1;
        return false;
    }

    /// <summary>Ends a catch-up step; the pass goes idle once it has visited every slot.</summary>
    internal void EndCatchupStep()
    {
        if (_catchupCursor >= _registry.Count)
            _catchupActive = false;
    }

    #endregion

    #region Release, apply and census

    /// <summary>
    /// Re-enables every disabled group and drops the dwell queue. Idempotent.
    /// </summary>
    /// <param name="requeue">RestoreAll keeps the groups that were disabled or dwelling so gate-held members (which RestoreAll does not reveal) can complete them again after a fresh dwell; see <see cref="RequeueRestored"/>.</param>
    internal void ReleaseAll(bool requeue = false) => _switch.ReleaseAll(requeue);

    /// <summary>
    /// Re-queues the groups the last <see cref="ReleaseAll"/> kept, for a fresh dwell.
    /// </summary>
    internal void RequeueRestored() => _switch.RequeueRestored();

    /// <summary>
    /// Runs the once-per-frame audit and disables due groups within the per-frame budget, in dwell-start order. The caller guards the engine states in
    /// which nothing may be disabled (debug visible, held occlusion, frozen, disposed, invalid).
    /// </summary>
    internal void Apply() => _switch.Apply();

    /// <summary>
    /// Census only (read-only): why this member cannot count as non-drawing. "ok-*" members qualify.
    /// </summary>
    /// <param name="r">A renderer of an LOD level.</param>
    internal string CensusMember(Renderer r) => _census.CensusMember(r);

    /// <summary>
    /// Census only (read-only): first reason an enabled LODGroup is not disabled right now.
    /// </summary>
    /// <param name="group">The LODGroup.</param>
    /// <param name="applyBlocked">Whether the engine is in a state in which nothing may be disabled (debug visible, held occlusion, frozen, disposed, invalid).</param>
    internal string CensusGroup(LODGroup group, bool applyBlocked) => _census.CensusGroup(group, applyBlocked, _catchupActive);

    #endregion
}
