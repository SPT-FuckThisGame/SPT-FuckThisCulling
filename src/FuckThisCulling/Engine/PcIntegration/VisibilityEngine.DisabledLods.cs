using System;
using System.Collections.Generic;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling.Engine;

// Hidden-LOD disabling (`[Experiments] DisableHiddenLodGroups`, default on, captured when Hi-Z starts). While every renderer of an enabled LODGroup is fully hidden
// (enabled=false or forceRenderingOff; never ShadowsOnly), LODGroup.enabled=false removes the group from Unity's
// LODGroupManager so CalculateLODMasks no longer visits it. A member is hidden when engine-owned-hidden or held hidden by the
// PC gate's own write (retained/follower state; PcGeometryGate.HidesDetail). Disabling clears every member's LOD registration and a
// disabled group draws every level of any drawable member, so the group is re-enabled BEFORE any member can draw (colour or shadow)
// on every exit path, including every PC-gate reveal (PcGeometryGate.DetailDrawable/AllDetailsDrawable hooks). Groups owned by
// Perfect Culling static cells are never touched.
internal sealed partial class VisibilityEngine
{
    private sealed class DisabledLodGroup
    {
        internal LODGroup group;
        // Cached at discovery: skips the native .gameObject getter on every audit/apply visit.
        internal GameObject go;
        // Time.realtimeSinceStartup of the last successful GetLODs membership validation (apply or cursor).
        internal float membershipValidatedAt = float.NegativeInfinity;
        internal int[] members = Array.Empty<int>();
        internal ShadowLodState[] shadowMembers = Array.Empty<ShadowLodState>();
        internal int hidden, shadowHidden, activeIndex = -1;
        // Time.realtimeSinceStartup when the group last became completely hidden; -1 once a member is revealed (queue slot is then dropped).
        // queuedAt is the time its current queue slot represents (hiddenSince differs after a cancel + re-hide).
        internal float hiddenSince = -1f, queuedAt;
        internal bool disabled, ineligible, queued;
        // First cause of ineligibility (census diagnostics only).
        internal string ineligibleReason;
    }
    private sealed partial class Entry
    {
        internal DisabledLodGroup lodGroup;
        internal bool lodResolved;
        // The PC gate (retained/follower state) currently holds this unowned detail hidden with its own write; counted like an owned hide.
        internal bool lodGateHidden;
    }
    private bool _disableLods;
    // Toggles walk cached renderers and may wait on transform jobs, so new disables are budgeted; releases are not.
    // Audit visits and membership checks are deliberately small: both run every frame inside the hide-apply timer, and
    // membership (GetLODs allocates) is additionally re-validated on apply only when the last validation is stale.
    private const int DisabledLodGroupsPerFrame = 128;
    private const int DisabledLodAuditGroupsPerFrame = 32;
    private const int DisabledLodMembershipChecksPerFrame = 2;
    private const float DisabledLodMembershipRevalidateSeconds = 5f;
    // A group is disabled only after every member stayed fully hidden this long (realtime, so it is frame-rate independent and
    // matches the membership stamp). Fast turns flip small distant objects hidden<->visible within a few frames; disabling those
    // groups only to release them on the next reveal costs setter calls and LODGroupManager churn. Any member reveal cancels the
    // dwell with no write; releases stay immediate. Effective dwell is a minimum: a re-hidden group can wait up to one more dwell.
    private const float DisabledLodDwellSeconds = .75f;
    private readonly List<DisabledLodGroup> _disabledLodActive = new List<DisabledLodGroup>();
    private readonly List<DisabledLodGroup> _disabledLodQueue = new List<DisabledLodGroup>();
    private readonly Dictionary<LODGroup, DisabledLodGroup> _lodGroups = new Dictionary<LODGroup, DisabledLodGroup>();
    private readonly HashSet<Renderer> _disabledLodRenderers = new HashSet<Renderer>();
    private readonly List<int> _disabledLodMembers = new List<int>();
    private readonly List<ShadowLodState> _disabledLodShadowMembers = new List<ShadowLodState>();
    private Dictionary<Renderer, ShadowLodState> _disabledLodShadowStates;
    private int _disabledLodQueueHead, _disabledLodBudgetFrame = -1, _disabledLodAttempts;
    private int _disabledLodAuditCursor, _disabledLodMembershipCursor;
    internal int DisabledLodGroups, LodGroupsTracked, LodGroupsIneligible;
    // Registered entries currently held hidden by the PC gate's own writes (retained/follower state); independent of the setting.
    internal int PcGateHidden;
    // Groups RestoreAll released while gate-held members may still complete them; lazily created (reflection-built engines skip initializers).
    private List<DisabledLodGroup> _disabledLodRestored;
    // True while finalize writes run after preparation; together with shadowTopologyPreparing (set at construction) it defers resolution
    // until the shadow topology is final; see StartDisabledLodCatchup.
    private bool _shadowFinalizing;
    private bool DisabledLodResolutionDeferred => _shadowTopologyPreparing || _shadowFinalizing;
    // Releases counts every group release (write, relinquish or destroyed drop); Relinquished is the subset that found the group already enabled.
    internal long DisabledLodApplies, DisabledLodReleases, DisabledLodAuditReleases, DisabledLodRelinquished;
    internal string DisabledLodStatus => _disableLods ? " disabledLods=" + DisabledLodGroups + "/" + LodGroupsTracked + " ineligible=" + LodGroupsIneligible : "";

    private void InvalidateDisabledLod(DisabledLodGroup g, string reason = "other")
    {
        ReleaseDisabledLod(g);
        if (g.ineligible)
            return;
        g.ineligible = true;
        g.ineligibleReason = reason;
        LodGroupsIneligible++;
    }
    private ShadowLodState DisabledLodShadowState(Renderer r)
    {
        if (!_disableLods || r == null)
            return null;
        if (_disabledLodShadowStates == null)
        {
            if (_shadowRendererGroups == null && _siblingShadowProxies == null && _preparedShadowStates == null)
                return null;
            _disabledLodShadowStates = new Dictionary<Renderer, ShadowLodState>();
            if (_siblingShadowProxies != null)
                foreach (var state in _siblingShadowProxies.Values)
                    if (state.renderer != null)
                        _disabledLodShadowStates[state.renderer] = state;
            if (_preparedShadowStates != null)
                foreach (var state in _preparedShadowStates)
                    if (state.renderer != null)
                        _disabledLodShadowStates[state.renderer] = state;
            if (_shadowRendererGroups != null)
                foreach (var groups in _shadowRendererGroups.Values)
                    foreach (var group in groups)
                        if (group.shadows != null)
                            foreach (var state in group.shadows)
                                if (state.renderer != null)
                                    _disabledLodShadowStates[state.renderer] = state;
        }
        return _disabledLodShadowStates.TryGetValue(r, out var result) ? result : null;
    }
    // The state is being retired/replaced: its group must draw-release before the proxy can change.
    private void InvalidateDisabledLodShadow(ShadowLodState state)
    {
        if (!_disableLods)
            return;
        if (state.lodGroup != null)
            InvalidateDisabledLod(state.lodGroup, "shadow-state-replaced");
        state.lodGroup = null;
    }
    private void ResetDisabledLodShadowStates()
    {
        if (!_disableLods)
            return;
        // The topology is rebuilt: groups whose membership depended on it (shadow members, or members that were unmanaged) are dropped and
        // re-resolved lazily by the catch-up pass instead of staying ineligible forever.
        var forget = _disabledLodForget;
        if (forget == null)
            _disabledLodForget = forget = new List<DisabledLodGroup>();
        forget.Clear();
        foreach (var g in _lodGroups.Values)
            if (g.shadowMembers.Length != 0 || g.ineligibleReason == "unmanaged-member")
                forget.Add(g);
        foreach (var g in forget)
            ForgetDisabledLod(g);
        forget.Clear();
        _disabledLodShadowStates = null;
    }
    // Must run before WriteShadowLod: an un-suppressed member may draw immediately.
    private void DisabledLodShadowChanged(ShadowLodState state, bool suppressed)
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
            ReleaseDisabledLod(g);
            return;
        }
        QueueDisabledLod(g);
    }
    // Starts the dwell of a complete (all colour and shadow members hidden) enabled group. A group still holding a queue slot
    // after a cancel keeps it: Apply moves it to its real position lazily instead of scanning the queue.
    private void QueueDisabledLod(DisabledLodGroup g)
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
        _disabledLodQueue.Add(g);
    }
    private void RequeueDisabledLods()
    {
        if (!_disableLods)
            return;
        foreach (var g in _lodGroups.Values)
            QueueDisabledLod(g);
    }
    // Called on every owned transition. owned=false precedes any renderer flag write of the Restore path.
    private void DisabledLodOwned(int index, bool owned)
    {
        var e = _entries[index];
        // Gate -> engine transfer (ClaimRetainedHidden): the member stays counted hidden exactly once, only its owner changes.
        bool flagged = owned && e.lodGateHidden;
        if (flagged)
        {
            e.lodGateHidden = false;
            PcGateHidden--;
            SyncHeldBit(index);
        }
        if (!_disableLods)
            return;
        bool transfer = flagged && e.lodResolved;
        try
        {
            if (owned && !e.lodResolved)
            {
                // Deferred until the shadow topology is final; the catch-up pass resolves and counts this member.
                if (DisabledLodResolutionDeferred)
                    return;
                ResolveDisabledLod(index, e);
            }
            var state = e.lodGroup;
            if (state == null)
                return;
            if (!owned)
            {
                ReleaseDisabledLod(state);
                state.hiddenSince = -1f;
                if (!state.ineligible)
                    state.hidden--;
                return;
            }
            if (state.ineligible)
                return;
            if (!transfer)
                state.hidden++;
            QueueDisabledLod(state);
        }
        catch
        {
            if (e.lodGroup != null)
                InvalidateDisabledLod(e.lodGroup, "exception");
        }
        finally
        {
            _disabledLodRenderers.Clear();
            _disabledLodMembers.Clear();
            _disabledLodShadowMembers.Clear();
        }
    }
    // First hidden member of a group (engine hide or gate hide): resolves the group and its membership. Callers treat a null or
    // ineligible e.lodGroup afterwards as "nothing to count" (no LODGroup, PC static-cell group, unregistered or duplicate member).
    private void ResolveDisabledLod(int index, Entry e)
    {
        e.lodResolved = true;
        var r = e.renderer;
        if (r == null)
            return;
        var group = r.GetComponentInParent<LODGroup>(true);
        if (group == null)
            return;
        if (!_lodGroups.TryGetValue(group, out var g))
        {
            g = new DisabledLodGroup { group = group, go = group.gameObject };
            _lodGroups.Add(group, g);
            LodGroupsTracked++;
            e.lodGroup = g;
            // A Perfect Culling cell group is a separate ownership boundary. Ordering contract: IsPcLodGroup answers from the groups the
            // gate captured in the handoff Snapshot phase (PcGeometryGate.CaptureLodGroupsSteps); it cannot tell "not captured yet" from
            // "no cell groups", so it is not asserted. Resolution is deferred while shadowTopologyPreparing/shadowFinalizing
            // (DisabledLodResolutionDeferred), which spans the whole handoff, so no group resolves before that capture.
            if (_pc != null && _pc.IsPcLodGroup(group))
            {
                InvalidateDisabledLod(g, "pc-cell");
                return;
            }
            if (_disabledLodShadowStates == null)
                DisabledLodShadowState(r);
            _disabledLodRenderers.Clear();
            _disabledLodMembers.Clear();
            _disabledLodShadowMembers.Clear();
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
                    if (renderer == null || !_disabledLodRenderers.Add(renderer))
                        continue;
                    if (renderer == r)
                        containsSelf = true;
                    if (!(renderer is MeshRenderer mesh) || !_rendererIndex.TryGetValue(mesh, out int memberIndex))
                    {
                        var shadow = DisabledLodShadowState(renderer);
                        if (shadow == null || shadow.renderer == null)
                        {
                            eligible = false;
                            why ??= "unmanaged-member";
                            continue;
                        }
                        _disabledLodShadowMembers.Add(shadow);
                        // A proxy must release its only group before it can draw.
                        if (shadow.lodGroup != null && shadow.lodGroup != g)
                        {
                            InvalidateDisabledLod(shadow.lodGroup, "shared-shadow-owner");
                            eligible = false;
                            why ??= "shared-shadow-owner";
                            continue;
                        }
                        shadow.lodGroup = g;
                        if (shadow.suppressed)
                            g.shadowHidden++;
                        continue;
                    }
                    _disabledLodMembers.Add(memberIndex);
                    var entry = _entries[memberIndex];
                    // One entry cannot safely release two independently disabled groups.
                    if (entry.lodGroup != null && entry.lodGroup != g)
                    {
                        InvalidateDisabledLod(entry.lodGroup, "shared-entry-owner");
                        eligible = false;
                        why ??= "shared-entry-owner";
                        continue;
                    }
                    entry.lodGroup = g;
                    entry.lodResolved = true;
                    if ((entry.owned || entry.lodGateHidden) && memberIndex != index)
                        g.hidden++;
                }
            }
            g.members = _disabledLodMembers.ToArray();
            g.shadowMembers = _disabledLodShadowMembers.ToArray();
            if (!eligible || !containsSelf)
                InvalidateDisabledLod(g, !eligible ? why : "self-missing");
            return;
        }
        e.lodGroup = g;
        if (g.ineligible)
            return;
        for (int member = 0; member < g.members.Length; member++)
            if (g.members[member] == index)
                return;
        InvalidateDisabledLod(g, "self-missing");
    }
    // Gate hook, AFTER the PC gate hid an unowned detail (startup-retained or uncertain follower): the member now counts as hidden for its
    // LODGroup and starts the dwell exactly like an engine-owned hide. Unregistered renderers are ignored; their group stays ineligible
    // because ResolveDisabledLod requires every non-proxy member to be a registered entry.
    private void PcDetailHidden(Renderer renderer)
    {
        if (!(renderer is MeshRenderer mesh) || !_rendererIndex.TryGetValue(mesh, out int index))
            return;
        var e = _entries[index];
        if (e.owned || e.lodGateHidden || e.retired)
            return;
        if (!_disableLods || !e.lodResolved && DisabledLodResolutionDeferred)
        {
            e.lodGateHidden = true;
            PcGateHidden++;
            SyncHeldBit(index);
            return;
        }
        try
        {
            if (!e.lodResolved)
                ResolveDisabledLod(index, e);
            e.lodGateHidden = true;
            PcGateHidden++;
            SyncHeldBit(index);
            var state = e.lodGroup;
            if (state == null || state.ineligible)
                return;
            state.hidden++;
            QueueDisabledLod(state);
        }
        catch
        {
            if (e.lodGroup != null)
                InvalidateDisabledLod(e.lodGroup, "exception");
        }
        finally
        {
            _disabledLodRenderers.Clear();
            _disabledLodMembers.Clear();
            _disabledLodShadowMembers.Clear();
        }
    }
    // Gate hook, BEFORE the PC gate stops holding a detail hidden or makes it drawable (reveal, fail-open, relinquish, lifecycle release):
    // a disabled group draws every level of a drawable member, so the group is re-enabled first, exactly like Restore. Idempotent and
    // safe for details the gate never reported hidden.
    private void PcDetailDrawable(Renderer renderer)
    {
        if (!(renderer is MeshRenderer mesh) || !_rendererIndex.TryGetValue(mesh, out int index))
            return;
        var e = _entries[index];
        var state = e.lodGroup;
        if (_disableLods && state != null)
            ReleaseDisabledLod(state);
        if (!e.lodGateHidden)
            return;
        e.lodGateHidden = false;
        PcGateHidden--;
        SyncHeldBit(index);
        if (!_disableLods || state == null || state.ineligible)
            return;
        state.hidden--;
        state.hiddenSince = -1f;
    }
    // Gate hook, BEFORE gate Restore/teardown writes every baseline: every disabled group is re-enabled and the gate no longer counts.
    private void PcDetailsDrawable()
    {
        ReleaseAllDisabledLods();
        if (PcGateHidden == 0)
            return;
        for (int i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            if (!e.lodGateHidden)
                continue;
            e.lodGateHidden = false;
            PcGateHidden--;
            SyncHeldBit(i);
            var state = e.lodGroup;
            if (!_disableLods || state == null || state.ineligible)
                continue;
            state.hidden--;
            state.hiddenSince = -1f;
        }
    }
    void IPcGateHoldObserver.DetailHidden(Renderer renderer) => PcDetailHidden(renderer);
    void IPcGateHoldObserver.DetailDrawable(Renderer renderer) => PcDetailDrawable(renderer);
    void IPcGateHoldObserver.AllDetailsDrawable() => PcDetailsDrawable();
    private void BindPcDetailHooks()
    {
        _pc.BindHoldObserver(this, _host.Report);
    }
    private void UnbindPcDetailHooks()
    {
        _pc?.UnbindHoldObserver(this);
    }
    // Immediate and unbudgeted. Never writes enabled=false over (or true onto) a state someone else changed.
    private void ReleaseDisabledLod(DisabledLodGroup g)
    {
        if (!_disableLods || !g.disabled)
            return;
        g.disabled = false;
        int index = g.activeIndex, last = _disabledLodActive.Count - 1;
        var moved = _disabledLodActive[last];
        _disabledLodActive[index] = moved;
        moved.activeIndex = index;
        _disabledLodActive.RemoveAt(last);
        g.activeIndex = -1;
        if (_disabledLodAuditCursor >= _disabledLodActive.Count)
            _disabledLodAuditCursor = 0;
        DisabledLodGroups = _disabledLodActive.Count;
        DisabledLodReleases++;
        Metrics?.Add(RuntimeMetrics.Counter.DisabledLodReleased);
        var group = g.group;
        try
        {
            if (group == null)
                return; // Destroyed with its scene: nothing left to restore.
            if (group.enabled)
            {
                // Someone else enabled it: relinquish, no write.
                DisabledLodRelinquished++;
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
                LodGroupsIneligible++;
            }
            Log.WarningOnce(
                "lodgroup-setter:" + group.GetInstanceID(),
                "Re-enabling LODGroup (instance " + group.GetInstanceID() + ") threw " + error.GetType().Name + ": " + error.Message + "; the group is left ineligible for hidden-LOD disabling.");
        }
    }
    private bool DisabledLodMemberHidden(Entry e)
    {
        var r = e.renderer;
        if (r == null)
            return false;
        // ShadowsOnly-hidden members still cast shadows at every level while the group is disabled.
        if (e.owned)
            return !r.enabled || r.forceRenderingOff;
        // Gate-held members count only while the gate's own write is still in place (its O(1) live query).
        return e.lodGateHidden && _pc != null && _pc.Retained.HidesDetail(r);
    }
    private bool DisabledLodShadowMemberHidden(ShadowLodState state)
    {
        var r = state.renderer;
        return state.suppressed && r != null && (!r.enabled || r.forceRenderingOff);
    }
    private bool DisabledLodMembersHidden(DisabledLodGroup g)
    {
        for (int member = 0; member < g.members.Length; member++)
        {
            int index = g.members[member];
            if (index >= _entries.Count)
                return false;
            var e = _entries[index];
            if (!DisabledLodMemberHidden(e) || !_rendererIndex.TryGetValue(e.renderer, out int current) || current != index)
                return false;
        }
        for (int member = 0; member < g.shadowMembers.Length; member++)
            if (!DisabledLodShadowMemberHidden(g.shadowMembers[member]))
                return false;
        return true;
    }
    // The group's current LOD renderer set must be exactly the tracked membership.
    private bool ValidateDisabledLodMembers(DisabledLodGroup g)
    {
        _disabledLodRenderers.Clear();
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
                    if (renderer == null || _disabledLodRenderers.Contains(renderer))
                        continue;
                    if (_disabledLodRenderers.Count == total)
                        return false;
                    _disabledLodRenderers.Add(renderer);
                }
            }
            if (_disabledLodRenderers.Count != total)
                return false;
            for (int member = 0; member < g.members.Length; member++)
            {
                int index = g.members[member];
                if (index >= _entries.Count)
                    return false;
                var e = _entries[index];
                var r = e.renderer;
                if (r == null || e.lodGroup != g || !_disabledLodRenderers.Contains(r) || !_rendererIndex.TryGetValue(r, out int current) || current != index)
                    return false;
            }
            for (int member = 0; member < g.shadowMembers.Length; member++)
            {
                var state = g.shadowMembers[member];
                var r = state.renderer;
                if (r == null || state.lodGroup != g || !_disabledLodRenderers.Contains(r) || DisabledLodShadowState(r) != state)
                    return false;
            }
            return true;
        }
        finally
        {
            _disabledLodRenderers.Clear();
        }
    }
    // Round-robin over active groups. Swap removal in Release leaves the next unchecked group at the cursor.
    private void AuditDisabledLods()
    {
        int count = Math.Min(DisabledLodAuditGroupsPerFrame, _disabledLodActive.Count);
        for (int visited = 0; visited < count && _disabledLodActive.Count > 0; visited++)
        {
            if (_disabledLodAuditCursor >= _disabledLodActive.Count)
                _disabledLodAuditCursor = 0;
            var g = _disabledLodActive[_disabledLodAuditCursor];
            bool release = false, invalidate = false;
            try
            {
                // Managed counters first; the natives (enabled, activeInHierarchy, per-member flags) only when those agree.
                // group.enabled==true: externally re-enabled, so release relinquishes without a write.
                release = g.ineligible || g.hidden != g.members.Length || g.shadowHidden != g.shadowMembers.Length ||
                    g.group == null || g.group.enabled || !g.go.activeInHierarchy || !DisabledLodMembersHidden(g);
            }
            catch
            {
                release = invalidate = true;
            }
            if (release)
            {
                if (invalidate)
                    InvalidateDisabledLod(g, "audit-exception");
                else
                    ReleaseDisabledLod(g);
                DisabledLodAuditReleases++;
                Metrics?.Add(RuntimeMetrics.Counter.DisabledLodAuditReleased);
            }
            else if (++_disabledLodAuditCursor >= _disabledLodActive.Count)
                _disabledLodAuditCursor = 0;
        }
        // GetLODs allocates, so membership is revalidated on its own slower cursor covering every active group.
        int checks = Math.Min(DisabledLodMembershipChecksPerFrame, _disabledLodActive.Count);
        float now = checks > 0 ? Time.realtimeSinceStartup : 0f;
        for (int visited = 0; visited < checks && _disabledLodActive.Count > 0; visited++)
        {
            if (_disabledLodMembershipCursor >= _disabledLodActive.Count)
                _disabledLodMembershipCursor = 0;
            var g = _disabledLodActive[_disabledLodMembershipCursor];
            bool valid;
            string failure = null;
            try
            {
                valid = g.group != null && ValidateDisabledLodMembers(g);
            }
            catch (Exception error)
            {
                valid = false;
                failure = error.GetType().Name;
            }
            if (valid)
            {
                g.membershipValidatedAt = now;
                if (++_disabledLodMembershipCursor >= _disabledLodActive.Count)
                    _disabledLodMembershipCursor = 0;
                continue;
            }
            if (failure != null)
                Log.InfoOnce("lodgroup-membership:" + failure, "Hidden-LOD membership validation threw " + failure + "; the group is released and left ineligible.");
            InvalidateDisabledLod(g, failure == null ? "membership-changed" : "membership-exception:" + failure);
            DisabledLodAuditReleases++;
            Metrics?.Add(RuntimeMetrics.Counter.DisabledLodAuditReleased);
        }
    }
    private void ApplyDisabledLods()
    {
        if (!_disableLods || EffectiveDebugVisible || _holdNewOcclusion || Frozen || _disposed || _invalid)
            return;
        if (_disabledLodBudgetFrame != Time.frameCount)
        {
            _disabledLodBudgetFrame = Time.frameCount;
            _disabledLodAttempts = 0;
            AuditDisabledLods();
        }
        float now = _disabledLodQueueHead < _disabledLodQueue.Count ? Time.realtimeSinceStartup : 0f;
        while (_disabledLodQueueHead < _disabledLodQueue.Count && _disabledLodAttempts < DisabledLodGroupsPerFrame)
        {
            var g = _disabledLodQueue[_disabledLodQueueHead];
            // Revealed during its dwell: dropped without any setter call (a later complete hide re-queues it).
            if (g.hiddenSince < 0f)
            {
                _disabledLodQueueHead++;
                g.queued = false;
                continue;
            }
            if (now - g.hiddenSince < DisabledLodDwellSeconds)
            {
                // Slots are ordered by dwell start, so a still-dwelling head holds back everything behind it (O(1) per frame).
                if (g.hiddenSince == g.queuedAt)
                    break;
                // Re-hidden after a cancel while keeping its old slot: move it to its real position once; no budget used.
                _disabledLodQueueHead++;
                g.queuedAt = g.hiddenSince;
                _disabledLodQueue.Add(g);
                continue;
            }
            _disabledLodQueueHead++;
            g.queued = false;
            _disabledLodAttempts++;
            try
            {
                if (g.ineligible || g.disabled || g.hidden != g.members.Length || g.shadowHidden != g.shadowMembers.Length ||
                    g.group == null || !g.group.enabled || !g.go.activeInHierarchy)
                    continue;
                if (_pc != null && _pc.IsPcLodGroup(g.group))
                {
                    InvalidateDisabledLod(g, "pc-cell");
                    continue;
                }
                if (!DisabledLodMembersHidden(g))
                    continue;
                // GetLODs allocates: a group validated within the last few seconds (apply or cursor) is not re-walked.
                if (now - g.membershipValidatedAt > DisabledLodMembershipRevalidateSeconds)
                {
                    if (!ValidateDisabledLodMembers(g))
                    {
                        InvalidateDisabledLod(g, "membership-changed");
                        continue;
                    }
                    g.membershipValidatedAt = now;
                }
                // Journal before entering Unity so even a partially failing setter is released.
                g.disabled = true;
                g.activeIndex = _disabledLodActive.Count;
                _disabledLodActive.Add(g);
                DisabledLodGroups = _disabledLodActive.Count;
                g.group.enabled = false;
                NativeWriteTrace.Record(g.group, NativeWriteTrace.LodGroupEnabled, 0);
                DisabledLodApplies++;
                Metrics?.Add(RuntimeMetrics.Counter.DisabledLodApplied);
            }
            catch
            {
                InvalidateDisabledLod(g, "apply-exception");
            }
        }
        if (_disabledLodQueueHead == _disabledLodQueue.Count)
        {
            _disabledLodQueue.Clear();
            _disabledLodQueueHead = 0;
        }
        else if (_disabledLodQueueHead >= 1024 && _disabledLodQueueHead * 2 >= _disabledLodQueue.Count)
        {
            _disabledLodQueue.RemoveRange(0, _disabledLodQueueHead);
            _disabledLodQueueHead = 0;
        }
    }
    // requeue: RestoreAll keeps the groups that were disabled or dwelling so gate-held members (which RestoreAll does not reveal)
    // can complete them again after a fresh dwell.
    private void ReleaseAllDisabledLods(bool requeue = false)
    {
        if (!_disableLods)
            return;
        bool keep = requeue && PcGateHidden > 0;
        if (keep && _disabledLodRestored == null)
            _disabledLodRestored = new List<DisabledLodGroup>();
        while (_disabledLodActive.Count > 0)
        {
            var active = _disabledLodActive[_disabledLodActive.Count - 1];
            if (keep)
                _disabledLodRestored.Add(active);
            ReleaseDisabledLod(active);
        }
        for (int i = _disabledLodQueueHead; i < _disabledLodQueue.Count; i++)
        {
            var g = _disabledLodQueue[i];
            if (keep && g.hiddenSince >= 0f)
                _disabledLodRestored.Add(g);
            g.queued = false;
            g.hiddenSince = -1f;
        }
        _disabledLodQueue.Clear();
        _disabledLodQueueHead = 0;
    }
    private void RequeueRestoredDisabledLods()
    {
        var restored = _disabledLodRestored;
        if (restored == null || restored.Count == 0)
            return;
        foreach (var g in restored)
            QueueDisabledLod(g);
        restored.Clear();
    }
    private void DetachDisabledLod(int index, Entry e)
    {
        if (e.lodGateHidden)
        {
            e.lodGateHidden = false;
            PcGateHidden--;
            SyncHeldBit(index);
        }
        if (!_disableLods)
            return;
        if (e.lodGroup != null)
            InvalidateDisabledLod(e.lodGroup);
        e.lodGroup = null;
        e.lodResolved = false;
    }
    // Drops a group completely (its membership is re-derived lazily) instead of leaving it ineligible forever: used when the shadow
    // topology its resolution depended on is rebuilt. Releases first; counted members are re-resolved by the catch-up pass.
    private void ForgetDisabledLod(DisabledLodGroup g)
    {
        ReleaseDisabledLod(g);
        g.hiddenSince = -1f;
        for (int member = 0; member < g.members.Length; member++)
        {
            int index = g.members[member];
            if (index >= _entries.Count)
                continue;
            var e = _entries[index];
            if (e.lodGroup == g)
            {
                e.lodGroup = null;
                e.lodResolved = false;
            }
        }
        for (int member = 0; member < g.shadowMembers.Length; member++)
            if (g.shadowMembers[member].lodGroup == g)
                g.shadowMembers[member].lodGroup = null;
        _lodGroups.Remove(g.group);
        LodGroupsTracked--;
        if (g.ineligible)
            LodGroupsIneligible--;
        // Stale queue slots are skipped through the ineligible flag.
        g.ineligible = true;
        g.ineligibleReason = "forgotten";
    }
    // Group resolution and counting are deferred while the shadow topology is being built: a member that is neither a registry entry nor
    // a known ShadowLodState would otherwise make the group permanently ineligible only because its proxy state does not exist yet.
    // After the topology is final this pass resolves every owned or gate-held member that was not resolved or counted, and replays gate
    // hides that happened before the hooks were bound or before the entry was registered. Bounded per frame, idle otherwise.
    private const int DisabledLodCatchupScanPerFrame = 4096, DisabledLodCatchupResolvePerFrame = 96;
    private bool _disabledLodCatchupActive;
    private int _disabledLodCatchupCursor;
    private List<DisabledLodGroup> _disabledLodForget;
    internal bool DisabledLodCatchupActive => _disabledLodCatchupActive;
    private void StartDisabledLodCatchup()
    {
        if (!_disableLods)
            return;
        _disabledLodCatchupActive = true;
        _disabledLodCatchupCursor = 0;
    }
    private void StepDisabledLodCatchup()
    {
        if (!_disabledLodCatchupActive || !_disableLods || DisabledLodResolutionDeferred || _disposed || _pc == null)
            return;
        int scanned = 0, resolved = 0;
        while (_disabledLodCatchupCursor < _entries.Count && scanned < DisabledLodCatchupScanPerFrame && resolved < DisabledLodCatchupResolvePerFrame)
        {
            int index = _disabledLodCatchupCursor++;
            scanned++;
            var e = _entries[index];
            var r = e.renderer;
            if (e.retired || r == null)
                continue;
            if (e.owned || e.lodGateHidden)
            {
                // Resolved owned/held members were counted by their transition event or by their group's creation.
                if (e.lodResolved)
                    continue;
            }
            else
            {
                if (!_pc.Retained.HidesDetail(r))
                    continue;
                e.lodGateHidden = true;
                PcGateHidden++;
                SyncHeldBit(index);
            }
            if (!e.lodResolved)
                resolved++;
            CountHeldDisabledLod(index, e);
        }
        if (_disabledLodCatchupCursor >= _entries.Count)
            _disabledLodCatchupActive = false;
    }
    private void CountHeldDisabledLod(int index, Entry e)
    {
        try
        {
            if (!e.lodResolved)
                ResolveDisabledLod(index, e);
            var state = e.lodGroup;
            if (state == null || state.ineligible)
                return;
            state.hidden++;
            QueueDisabledLod(state);
        }
        catch
        {
            if (e.lodGroup != null)
                InvalidateDisabledLod(e.lodGroup, "exception");
        }
        finally
        {
            _disabledLodRenderers.Clear();
            _disabledLodMembers.Clear();
            _disabledLodShadowMembers.Clear();
        }
    }
    // Census only (read-only): why this member cannot count as non-drawing. "ok-*" members qualify.
    internal string CensusLodMember(Renderer r)
    {
        if (r == null)
            return "null";
        if (r is MeshRenderer mesh && _rendererIndex.TryGetValue(mesh, out int index))
        {
            var e = _entries[index];
            if (e.owned)
                return !r.enabled || r.forceRenderingOff ? "ok-owned" : "owned-still-drawing(shadowsonly)";
            if (e.lodGateHidden)
                return _pc != null && _pc.Retained.HidesDetail(r) ? "ok-gate-held" : "gate-hold-lost";
            if (_pc != null && _pc.Retained.HidesDetail(r))
                return "gate-held-uncounted";
            if (!r.gameObject.activeInHierarchy)
                return "inactive";
            if (!r.enabled || r.forceRenderingOff)
                return "externally-hidden";
            return "drawn";
        }
        var shadow = DisabledLodShadowState(r);
        if (shadow != null && shadow.renderer != null)
            return DisabledLodShadowMemberHidden(shadow) ? "ok-shadow" : shadow.suppressed ? "shadow-suppressed-but-drawn" : "shadow-not-suppressed";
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
    // Census only (read-only): first reason an enabled LODGroup is not disabled right now.
    internal string CensusLodGroup(LODGroup group)
    {
        if (!_disableLods)
            return "setting-off";
        if (group == null)
            return "none";
        if (!group.gameObject.activeInHierarchy)
            return "group-inactive";
        if (_pc != null && _pc.IsPcLodGroup(group))
            return "pc-cell";
        if (!_lodGroups.TryGetValue(group, out var g))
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
                    string why = CensusLodMember(renderers[member]);
                    if (!why.StartsWith("ok", StringComparison.Ordinal))
                        return "untracked:" + why;
                }
            }
            return _disabledLodCatchupActive ? "untracked:all-members-ok(catchup-running)" : "untracked:all-members-ok";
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
                if (index >= _entries.Count)
                    continue;
                var e = _entries[index];
                if (!e.owned && !e.lodGateHidden)
                    return "uncounted:" + CensusLodMember(e.renderer);
            }
            for (int member = 0; member < g.shadowMembers.Length; member++)
                if (!g.shadowMembers[member].suppressed)
                    return "uncounted:shadow-not-suppressed";
            return "count-mismatch";
        }
        for (int member = 0; member < g.members.Length; member++)
        {
            int index = g.members[member];
            if (index >= _entries.Count)
                return "member-index-stale";
            var e = _entries[index];
            if (!DisabledLodMemberHidden(e))
                return "not-hidden:" + CensusLodMember(e.renderer);
        }
        for (int member = 0; member < g.shadowMembers.Length; member++)
            if (!DisabledLodShadowMemberHidden(g.shadowMembers[member]))
                return "not-hidden:" + CensusLodMember(g.shadowMembers[member].renderer);
        if (EffectiveDebugVisible || _holdNewOcclusion || Frozen || _disposed || _invalid)
            return "apply-guard";
        if (!g.queued || g.hiddenSince < 0f)
            return "complete-not-queued";
        return Time.realtimeSinceStartup - g.hiddenSince < DisabledLodDwellSeconds ? "dwell-pending" : "apply-pending(budget/queue)";
    }
}
