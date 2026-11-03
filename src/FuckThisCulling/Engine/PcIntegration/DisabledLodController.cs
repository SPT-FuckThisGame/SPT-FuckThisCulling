using System;
using System.Collections.Generic;
using FuckThisCulling.Diagnostics;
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
/// The controller owns the per-slot group link and resolution flag, the tracked groups, the dwell queue, the active list, the audit and catch-up cursors and
/// the counters, and is the only writer of <see cref="DisabledLodGroup"/> and of <see cref="ShadowLodState.lodGroup"/>. It reads the registry, the
/// suppression ledger, the gate hold table and the gate's queries; it never writes them. Slots are registry slot indices. Main thread only.
/// </remarks>
internal sealed class DisabledLodController
{
    #region Budgets

    // Toggles walk cached renderers and may wait on transform jobs, so new disables are budgeted; releases are not.
    // Audit visits and membership checks are deliberately small: both run every frame inside the hide-apply timer, and
    // membership (GetLODs allocates) is additionally re-validated on apply only when the last validation is stale.
    /// <summary>New group disables per frame.</summary>
    internal const int GroupsPerFrame = 128;

    /// <summary>Active groups visited by the audit per frame.</summary>
    internal const int AuditGroupsPerFrame = 32;

    /// <summary>Active groups whose membership the slower cursor revalidates per audit.</summary>
    internal const int MembershipChecksPerFrame = 2;

    /// <summary>Age in seconds after which apply re-walks a group's membership.</summary>
    internal const float MembershipRevalidateSeconds = 5f;

    // A group is disabled only after every member stayed fully hidden this long (realtime, so it is frame-rate independent and
    // matches the membership stamp). Fast turns flip small distant objects hidden<->visible within a few frames; disabling those
    // groups only to release them on the next reveal costs setter calls and LODGroupManager churn. Any member reveal cancels the
    // dwell with no write; releases stay immediate. Effective dwell is a minimum: a re-hidden group can wait up to one more dwell.
    /// <summary>Seconds a group must stay completely hidden before it is disabled.</summary>
    internal const float DwellSeconds = .75f;

    // Group resolution and counting are deferred while the shadow topology is being built: a member that is neither a registry entry nor
    // a known ShadowLodState would otherwise make the group permanently ineligible only because its proxy state does not exist yet.
    // After the topology is final the catch-up pass resolves every owned or gate-held member that was not resolved or counted, and replays gate
    // hides that happened before the hooks were bound or before the entry was registered. Bounded per frame, idle otherwise.
    /// <summary>Slots the catch-up pass scans per frame.</summary>
    internal const int CatchupScanPerFrame = 4096;

    /// <summary>Slots the catch-up pass resolves per frame.</summary>
    internal const int CatchupResolvePerFrame = 96;

    #endregion

    private readonly bool _disableLods;
    private readonly RendererRegistry _registry;
    private readonly SuppressionLedger _ledger;
    private readonly GateHoldTable _gateHolds;
    private readonly PcGeometryGate _pc;
    private DisabledLodGroup[] _slotGroups = Array.Empty<DisabledLodGroup>();
    private bool[] _slotResolved = Array.Empty<bool>();
    private readonly List<DisabledLodGroup> _active = new List<DisabledLodGroup>();
    private readonly List<DisabledLodGroup> _queue = new List<DisabledLodGroup>();
    private readonly Dictionary<LODGroup, DisabledLodGroup> _groups = new Dictionary<LODGroup, DisabledLodGroup>();
    private readonly HashSet<Renderer> _scratchRenderers = new HashSet<Renderer>();
    private readonly List<int> _scratchMembers = new List<int>();
    private readonly List<ShadowLodState> _scratchShadowMembers = new List<ShadowLodState>();
    private readonly Dictionary<Renderer, ShadowLodState> _shadowStates = new Dictionary<Renderer, ShadowLodState>();
    // Groups RestoreAll released while gate-held members may still complete them.
    private readonly List<DisabledLodGroup> _restored = new List<DisabledLodGroup>();
    private readonly List<DisabledLodGroup> _forget = new List<DisabledLodGroup>();
    private int _queueHead, _budgetFrame = -1, _attempts;
    private int _auditCursor, _membershipCursor;
    private bool _catchupActive;
    private int _catchupCursor;
    // True from construction until the shadow topology is final; _finalizing is true while finalize writes run after preparation. Together they defer
    // group resolution until the shadow topology is final; see the catch-up pass.
    private bool _topologyPreparing = true, _finalizing;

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
        _ledger = ledger;
        _gateHolds = gateHolds;
        _pc = pc;
        _disableLods = disableLods;
    }

    #region Sizing

    /// <summary>
    /// Grows the per-slot storage to the registry's slot capacity. Capacity only grows; existing links are kept.
    /// </summary>
    /// <param name="capacity">The sealed slot capacity.</param>
    internal void Allocate(int capacity)
    {
        if (capacity <= _slotGroups.Length)
            return;
        Array.Resize(ref _slotGroups, capacity);
        Array.Resize(ref _slotResolved, capacity);
    }

    /// <summary>
    /// A slot reused by a different renderer starts unresolved and unlinked. <see cref="Detach"/> already clears an enabled controller's link before reuse.
    /// </summary>
    /// <param name="slot">The reused slot.</param>
    internal void ResetSlot(int slot)
    {
        _slotGroups[slot] = null;
        _slotResolved[slot] = false;
    }

    #endregion

    #region State and counters

    /// <summary>Whether the setting is on. When false every other method is inert.</summary>
    internal bool Enabled => _disableLods;

    /// <summary>The number of groups currently disabled.</summary>
    internal int DisabledGroupCount => _active.Count;

    /// <summary>The number of groups tracked (resolved and not forgotten).</summary>
    internal int TrackedGroupCount { get; private set; }

    /// <summary>The number of tracked groups that can never be disabled.</summary>
    internal int IneligibleGroupCount { get; private set; }

    /// <summary>Group disables written.</summary>
    internal long Applies { get; private set; }

    // Releases counts every group release (write, relinquish or destroyed drop); Relinquished is the subset that found the group already enabled.
    /// <summary>Group releases: a write, a relinquish or a destroyed drop.</summary>
    internal long Releases { get; private set; }

    /// <summary>Releases triggered by the audit or membership revalidation.</summary>
    internal long AuditReleases { get; private set; }

    /// <summary>The releases that found the group already enabled and wrote nothing.</summary>
    internal long Relinquished { get; private set; }

    /// <summary>Whether the catch-up pass still has slots to visit.</summary>
    internal bool CatchupActive => _catchupActive;

    /// <summary>The status suffix for the activation line and diagnostics; empty when the setting is off.</summary>
    internal string Status => _disableLods ? " disabledLods=" + _active.Count + "/" + TrackedGroupCount + " ineligible=" + IneligibleGroupCount : "";

    /// <summary>Whether group resolution waits for the shadow topology to become final.</summary>
    internal bool ResolutionDeferred => _topologyPreparing || _finalizing;

    /// <summary>
    /// Whether the shadow topology is being rebuilt (from construction, or <see cref="BeginShadowTopology"/>, until <see cref="BeginShadowFinalize"/>). The shadow
    /// policy writes no shadow renderer meanwhile; this controller is the single owner of the phase.
    /// </summary>
    internal bool ShadowTopologyPreparing => _topologyPreparing;

    /// <summary>Whether the slot's group was resolved (it may still have no group, or an ineligible one).</summary>
    /// <param name="slot">A slot below the allocated capacity.</param>
    internal bool IsResolved(int slot) => _slotResolved[slot];

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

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
    internal void IndexShadowState(ShadowLodState state)
    {
        if (!_disableLods || state.renderer == null)
            return;
        _shadowStates[state.renderer] = state;
    }

    private ShadowLodState ShadowState(Renderer r)
    {
        if (!_disableLods || r == null)
            return null;
        return _shadowStates.TryGetValue(r, out var result) ? result : null;
    }

    /// <summary>
    /// The topology is rebuilt: groups whose membership depended on it (shadow members, or members that were unmanaged) are dropped and re-resolved lazily
    /// by the catch-up pass instead of staying ineligible forever, and the shadow-state index is cleared.
    /// </summary>
    internal void ResetShadowStates()
    {
        if (!_disableLods)
            return;
        _forget.Clear();
        foreach (var g in _groups.Values)
            if (g.shadowMembers.Length != 0 || g.ineligibleReason == "unmanaged-member")
                _forget.Add(g);
        foreach (var g in _forget)
            Forget(g);
        _forget.Clear();
        _shadowStates.Clear();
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
            Invalidate(state.lodGroup, "shadow-state-replaced");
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
            Release(g);
            return;
        }
        QueueGroup(g);
    }

    /// <summary>
    /// The shadow member is about to draw: its group is re-enabled first.
    /// </summary>
    /// <param name="state">The shadow state.</param>
    internal void ReleaseShadow(ShadowLodState state)
    {
        if (state.lodGroup != null)
            Release(state.lodGroup);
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
        bool transfer = gateTransfer && _slotResolved[slot];
        try
        {
            if (owned && !_slotResolved[slot])
            {
                // Deferred until the shadow topology is final; the catch-up pass resolves and counts this member.
                if (ResolutionDeferred)
                    return;
                Resolve(slot);
            }
            var state = _slotGroups[slot];
            if (state == null)
                return;
            if (!owned)
            {
                Release(state);
                state.hiddenSince = -1f;
                if (!state.ineligible)
                    state.hidden--;
                return;
            }
            if (state.ineligible)
                return;
            if (!transfer)
                state.hidden++;
            QueueGroup(state);
        }
        catch
        {
            var g = _slotGroups[slot];
            if (g != null)
                Invalidate(g, "exception");
        }
        finally
        {
            ClearScratch();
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
            if (!_slotResolved[slot])
                Resolve(slot);
            return true;
        }
        catch
        {
            var g = _slotGroups[slot];
            if (g != null)
                Invalidate(g, "exception");
            return false;
        }
        finally
        {
            ClearScratch();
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
            if (!_slotResolved[slot])
                Resolve(slot);
            var state = _slotGroups[slot];
            if (state == null || state.ineligible)
                return;
            state.hidden++;
            QueueGroup(state);
        }
        catch
        {
            var g = _slotGroups[slot];
            if (g != null)
                Invalidate(g, "exception");
        }
        finally
        {
            ClearScratch();
        }
    }

    /// <summary>
    /// The slot's gate hold was released (the caller already cleared the hold): the member no longer counts as hidden and its group's dwell is cancelled.
    /// </summary>
    /// <param name="slot">The slot.</param>
    internal void GateHoldReleased(int slot)
    {
        var state = _slotGroups[slot];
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
        var state = _slotGroups[slot];
        if (_disableLods && state != null)
            Release(state);
    }

    /// <summary>
    /// The slot is retired, rebound or reused: its group is released and invalidated and the link and resolution are dropped.
    /// </summary>
    /// <param name="slot">The slot.</param>
    internal void Detach(int slot)
    {
        if (!_disableLods)
            return;
        var g = _slotGroups[slot];
        if (g != null)
            Invalidate(g);
        _slotGroups[slot] = null;
        _slotResolved[slot] = false;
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
    internal bool CatchupRunnable => _catchupActive && _disableLods && !ResolutionDeferred && _pc != null;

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

    #region Group state machine

    private void Invalidate(DisabledLodGroup g, string reason = "other")
    {
        Release(g);
        if (g.ineligible)
            return;
        g.ineligible = true;
        g.ineligibleReason = reason;
        IneligibleGroupCount++;
    }

    // Starts the dwell of a complete (all colour and shadow members hidden) enabled group. A group still holding a queue slot
    // after a cancel keeps it: Apply moves it to its real position lazily instead of scanning the queue.
    private void QueueGroup(DisabledLodGroup g)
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

    private void RequeueAll()
    {
        if (!_disableLods)
            return;
        foreach (var g in _groups.Values)
            QueueGroup(g);
    }

    private void ClearScratch()
    {
        _scratchRenderers.Clear();
        _scratchMembers.Clear();
        _scratchShadowMembers.Clear();
    }

    // First hidden member of a group (engine hide or gate hide): resolves the group and its membership. Callers treat a null or
    // ineligible slot group afterwards as "nothing to count" (no LODGroup, PC static-cell group, unregistered or duplicate member).
    private void Resolve(int index)
    {
        _slotResolved[index] = true;
        var r = _registry.Renderer(index);
        if (r == null)
            return;
        var group = r.GetComponentInParent<LODGroup>(true);
        if (group == null)
            return;
        if (!_groups.TryGetValue(group, out var g))
        {
            g = new DisabledLodGroup { group = group, go = group.gameObject };
            _groups.Add(group, g);
            TrackedGroupCount++;
            _slotGroups[index] = g;
            // A Perfect Culling cell group is a separate ownership boundary. Ordering contract: IsPcLodGroup answers from the groups the
            // gate captured in the handoff Snapshot phase (PcGeometryGate.CaptureLodGroupsSteps); it cannot tell "not captured yet" from
            // "no cell groups", so it is not asserted. Resolution is deferred while the shadow topology is preparing or finalizing
            // (ResolutionDeferred), which spans the whole handoff, so no group resolves before that capture.
            if (_pc != null && _pc.IsPcLodGroup(group))
            {
                Invalidate(g, "pc-cell");
                return;
            }
            ClearScratch();
            var levels = group.GetLODs();
            bool eligible = true, containsSelf = false;
            string why = null;
            for (int level = 0; level < levels.Length; level++)
            {
                var renderers = levels[level].renderers;
                if (renderers == null)
                    continue;
                for (int member = 0; member < renderers.Length; member++)
                {
                    var renderer = renderers[member];
                    if (renderer == null || !_scratchRenderers.Add(renderer))
                        continue;
                    if (renderer == r)
                        containsSelf = true;
                    if (!(renderer is MeshRenderer mesh) || !_registry.TryGetSlot(mesh, out int memberIndex))
                    {
                        var shadow = ShadowState(renderer);
                        if (shadow == null || shadow.renderer == null)
                        {
                            eligible = false;
                            why ??= "unmanaged-member";
                            continue;
                        }
                        _scratchShadowMembers.Add(shadow);
                        // A proxy must release its only group before it can draw.
                        if (shadow.lodGroup != null && shadow.lodGroup != g)
                        {
                            Invalidate(shadow.lodGroup, "shared-shadow-owner");
                            eligible = false;
                            why ??= "shared-shadow-owner";
                            continue;
                        }
                        shadow.lodGroup = g;
                        if (shadow.suppressed)
                            g.shadowHidden++;
                        continue;
                    }
                    _scratchMembers.Add(memberIndex);
                    // One entry cannot safely release two independently disabled groups.
                    var owner = _slotGroups[memberIndex];
                    if (owner != null && owner != g)
                    {
                        Invalidate(owner, "shared-entry-owner");
                        eligible = false;
                        why ??= "shared-entry-owner";
                        continue;
                    }
                    _slotGroups[memberIndex] = g;
                    _slotResolved[memberIndex] = true;
                    if ((_ledger.IsOwned(memberIndex) || _gateHolds.IsHeld(memberIndex)) && memberIndex != index)
                        g.hidden++;
                }
            }
            g.members = _scratchMembers.ToArray();
            g.shadowMembers = _scratchShadowMembers.ToArray();
            if (!eligible || !containsSelf)
                Invalidate(g, !eligible ? why : "self-missing");
            return;
        }
        _slotGroups[index] = g;
        if (g.ineligible)
            return;
        for (int member = 0; member < g.members.Length; member++)
            if (g.members[member] == index)
                return;
        Invalidate(g, "self-missing");
    }

    // Drops a group completely (its membership is re-derived lazily) instead of leaving it ineligible forever: used when the shadow
    // topology its resolution depended on is rebuilt. Releases first; counted members are re-resolved by the catch-up pass.
    private void Forget(DisabledLodGroup g)
    {
        Release(g);
        g.hiddenSince = -1f;
        for (int member = 0; member < g.members.Length; member++)
        {
            int index = g.members[member];
            if (index >= _registry.Count)
                continue;
            if (_slotGroups[index] == g)
            {
                _slotGroups[index] = null;
                _slotResolved[index] = false;
            }
        }
        for (int member = 0; member < g.shadowMembers.Length; member++)
            if (g.shadowMembers[member].lodGroup == g)
                g.shadowMembers[member].lodGroup = null;
        _groups.Remove(g.group);
        TrackedGroupCount--;
        if (g.ineligible)
            IneligibleGroupCount--;
        // Stale queue slots are skipped through the ineligible flag.
        g.ineligible = true;
        g.ineligibleReason = "forgotten";
    }

    // Immediate and unbudgeted. Never writes enabled=false over (or true onto) a state someone else changed.
    private void Release(DisabledLodGroup g)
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
            var active = _active[_active.Count - 1];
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

    private bool MemberHidden(int index)
    {
        var r = _registry.Renderer(index);
        if (r == null)
            return false;
        // ShadowsOnly-hidden members still cast shadows at every level while the group is disabled.
        if (_ledger.IsOwned(index))
            return !r.enabled || r.forceRenderingOff;
        // Gate-held members count only while the gate's own write is still in place (its O(1) live query).
        return _gateHolds.IsHeld(index) && _pc != null && _pc.Retained.HidesDetail(r);
    }

    private static bool ShadowMemberHidden(ShadowLodState state)
    {
        var r = state.renderer;
        return state.suppressed && r != null && (!r.enabled || r.forceRenderingOff);
    }

    private bool MembersHidden(DisabledLodGroup g)
    {
        for (int member = 0; member < g.members.Length; member++)
        {
            int index = g.members[member];
            if (index >= _registry.Count)
                return false;
            if (!MemberHidden(index) || !_registry.TryGetSlot(_registry.Renderer(index), out int current) || current != index)
                return false;
        }
        for (int member = 0; member < g.shadowMembers.Length; member++)
            if (!ShadowMemberHidden(g.shadowMembers[member]))
                return false;
        return true;
    }

    // The group's current LOD renderer set must be exactly the tracked membership.
    private bool ValidateMembers(DisabledLodGroup g)
    {
        _scratchRenderers.Clear();
        try
        {
            int total = g.members.Length + g.shadowMembers.Length;
            var levels = g.group.GetLODs();
            for (int level = 0; level < levels.Length; level++)
            {
                var renderers = levels[level].renderers;
                if (renderers == null)
                    continue;
                for (int member = 0; member < renderers.Length; member++)
                {
                    var renderer = renderers[member];
                    if (renderer == null || _scratchRenderers.Contains(renderer))
                        continue;
                    if (_scratchRenderers.Count == total)
                        return false;
                    _scratchRenderers.Add(renderer);
                }
            }
            if (_scratchRenderers.Count != total)
                return false;
            for (int member = 0; member < g.members.Length; member++)
            {
                int index = g.members[member];
                if (index >= _registry.Count)
                    return false;
                var r = _registry.Renderer(index);
                if (r == null || _slotGroups[index] != g || !_scratchRenderers.Contains(r) || !_registry.TryGetSlot(r, out int current) || current != index)
                    return false;
            }
            for (int member = 0; member < g.shadowMembers.Length; member++)
            {
                var state = g.shadowMembers[member];
                var r = state.renderer;
                if (r == null || state.lodGroup != g || !_scratchRenderers.Contains(r) || ShadowState(r) != state)
                    return false;
            }
            return true;
        }
        finally
        {
            _scratchRenderers.Clear();
        }
    }

    // Round-robin over active groups. Swap removal in Release leaves the next unchecked group at the cursor.
    private void Audit()
    {
        int count = Math.Min(AuditGroupsPerFrame, _active.Count);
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
                    g.group == null || g.group.enabled || !g.go.activeInHierarchy || !MembersHidden(g);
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
                _auditCursor = 0;
        }
        // GetLODs allocates, so membership is revalidated on its own slower cursor covering every active group.
        int checks = Math.Min(MembershipChecksPerFrame, _active.Count);
        float now = checks > 0 ? Time.realtimeSinceStartup : 0f;
        for (int visited = 0; visited < checks && _active.Count > 0; visited++)
        {
            if (_membershipCursor >= _active.Count)
                _membershipCursor = 0;
            var g = _active[_membershipCursor];
            bool valid;
            string failure = null;
            try
            {
                valid = g.group != null && ValidateMembers(g);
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
        if (_budgetFrame != Time.frameCount)
        {
            _budgetFrame = Time.frameCount;
            _attempts = 0;
            Audit();
        }
        float now = _queueHead < _queue.Count ? Time.realtimeSinceStartup : 0f;
        while (_queueHead < _queue.Count && _attempts < GroupsPerFrame)
        {
            var g = _queue[_queueHead];
            // Revealed during its dwell: dropped without any setter call (a later complete hide re-queues it).
            if (g.hiddenSince < 0f)
            {
                _queueHead++;
                g.queued = false;
                continue;
            }
            if (now - g.hiddenSince < DwellSeconds)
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
                    continue;
                if (_pc != null && _pc.IsPcLodGroup(g.group))
                {
                    Invalidate(g, "pc-cell");
                    continue;
                }
                if (!MembersHidden(g))
                    continue;
                // GetLODs allocates: a group validated within the last few seconds (apply or cursor) is not re-walked.
                if (now - g.membershipValidatedAt > MembershipRevalidateSeconds)
                {
                    if (!ValidateMembers(g))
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

    #region Census

    /// <summary>
    /// Census only (read-only): why this member cannot count as non-drawing. "ok-*" members qualify.
    /// </summary>
    /// <param name="r">A renderer of an LOD level.</param>
    internal string CensusMember(Renderer r)
    {
        if (r == null)
            return "null";
        if (r is MeshRenderer mesh && _registry.TryGetSlot(mesh, out int index))
        {
            if (_ledger.IsOwned(index))
                return !r.enabled || r.forceRenderingOff ? "ok-owned" : "owned-still-drawing(shadowsonly)";
            if (_gateHolds.IsHeld(index))
                return _pc != null && _pc.Retained.HidesDetail(r) ? "ok-gate-held" : "gate-hold-lost";
            if (_pc != null && _pc.Retained.HidesDetail(r))
                return "gate-held-uncounted";
            if (!r.gameObject.activeInHierarchy)
                return "inactive";
            if (!r.enabled || r.forceRenderingOff)
                return "externally-hidden";
            return "drawn";
        }
        var shadow = ShadowState(r);
        if (shadow != null && shadow.renderer != null)
            return ShadowMemberHidden(shadow) ? "ok-shadow" : shadow.suppressed ? "shadow-suppressed-but-drawn" : "shadow-not-suppressed";
        bool shadowsOnly = r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
        if (!r.gameObject.activeInHierarchy)
            return shadowsOnly ? "unregistered-inactive-shadowsonly" : "unregistered-inactive";
        if (!(r is MeshRenderer))
            return "unregistered-unsupported-type";
        if (shadowsOnly)
            return "unregistered-shadowsonly";
        if (!r.enabled || r.forceRenderingOff)
            return "unregistered-externally-hidden";
        return "unregistered-drawn";
    }

    /// <summary>
    /// Census only (read-only): first reason an enabled LODGroup is not disabled right now.
    /// </summary>
    /// <param name="group">The LODGroup.</param>
    /// <param name="applyBlocked">Whether the engine is in a state in which nothing may be disabled (debug visible, held occlusion, frozen, disposed, invalid).</param>
    internal string CensusGroup(LODGroup group, bool applyBlocked)
    {
        if (!_disableLods)
            return "setting-off";
        if (group == null)
            return "none";
        if (!group.gameObject.activeInHierarchy)
            return "group-inactive";
        if (_pc != null && _pc.IsPcLodGroup(group))
            return "pc-cell";
        if (!_groups.TryGetValue(group, out var g))
        {
            // Never resolved: no engine or gate hide reached a member. Name the first member that cannot qualify.
            var levels = group.GetLODs();
            for (int level = 0; level < levels.Length; level++)
            {
                var renderers = levels[level].renderers;
                if (renderers == null)
                    continue;
                for (int member = 0; member < renderers.Length; member++)
                {
                    if (renderers[member] == null)
                        continue;
                    string why = CensusMember(renderers[member]);
                    if (!why.StartsWith("ok", StringComparison.Ordinal))
                        return "untracked:" + why;
                }
            }
            return _catchupActive ? "untracked:all-members-ok(catchup-running)" : "untracked:all-members-ok";
        }
        if (g.ineligible)
            return "ineligible:" + (g.ineligibleReason ?? "unknown");
        if (g.disabled)
            return "relinquished-external-enable";
        if (g.hidden != g.members.Length || g.shadowHidden != g.shadowMembers.Length)
        {
            for (int member = 0; member < g.members.Length; member++)
            {
                int index = g.members[member];
                if (index >= _registry.Count)
                    continue;
                if (!_ledger.IsOwned(index) && !_gateHolds.IsHeld(index))
                    return "uncounted:" + CensusMember(_registry.Renderer(index));
            }
            for (int member = 0; member < g.shadowMembers.Length; member++)
                if (!g.shadowMembers[member].suppressed)
                    return "uncounted:shadow-not-suppressed";
            return "count-mismatch";
        }
        for (int member = 0; member < g.members.Length; member++)
        {
            int index = g.members[member];
            if (index >= _registry.Count)
                return "member-index-stale";
            if (!MemberHidden(index))
                return "not-hidden:" + CensusMember(_registry.Renderer(index));
        }
        for (int member = 0; member < g.shadowMembers.Length; member++)
            if (!ShadowMemberHidden(g.shadowMembers[member]))
                return "not-hidden:" + CensusMember(g.shadowMembers[member].renderer);
        if (applyBlocked)
            return "apply-guard";
        if (!g.queued || g.hiddenSince < 0f)
            return "complete-not-queued";
        return Time.realtimeSinceStartup - g.hiddenSince < DwellSeconds ? "dwell-pending" : "apply-pending(budget/queue)";
    }

    #endregion
}
