using System.Collections.Generic;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// Group discovery for hidden-LOD disabling: owns the tracked groups, resolves a slot's LODGroup and its membership on the first hidden member, and drops
/// groups whose resolution depended on a shadow topology that was rebuilt. Together with <see cref="DisabledLodController"/> and <see cref="LodGroupSwitch"/>
/// it is the only writer of <see cref="DisabledLodGroup"/>, and with them the only writer of <see cref="ShadowLodState.lodGroup"/>. Main thread only.
/// </summary>
internal sealed class LodGroupResolver
{
    private readonly RendererRegistry _registry;
    private readonly SuppressionLedger _ledger;
    private readonly GateHoldTable _gateHolds;
    private readonly LodMembership _membership;
    private readonly LodGroupSwitch _switch;
    private readonly Dictionary<LODGroup, DisabledLodGroup> _groups = new Dictionary<LODGroup, DisabledLodGroup>();
    private readonly HashSet<Renderer> _scratchRenderers = new HashSet<Renderer>();
    private readonly List<int> _scratchMembers = new List<int>();
    private readonly List<ShadowLodState> _scratchShadowMembers = new List<ShadowLodState>();
    private readonly List<DisabledLodGroup> _forget = new List<DisabledLodGroup>();

    /// <summary>
    /// Creates a resolver with no tracked group.
    /// </summary>
    /// <param name="registry">Slot identity: renderer and renderer-to-slot lookup.</param>
    /// <param name="ledger">The engine's owned hides; read to count already hidden members.</param>
    /// <param name="gateHolds">The slots the PC gate holds hidden; read to count already hidden members.</param>
    /// <param name="membership">The per-slot links and the shadow-state index.</param>
    /// <param name="groupSwitch">Releases and invalidates the groups the resolver drops or rejects.</param>
    internal LodGroupResolver(RendererRegistry registry, SuppressionLedger ledger, GateHoldTable gateHolds, LodMembership membership, LodGroupSwitch groupSwitch)
    {
        _registry = registry;
        _ledger = ledger;
        _gateHolds = gateHolds;
        _membership = membership;
        _switch = groupSwitch;
    }

    /// <summary>The number of groups tracked (resolved and not forgotten).</summary>
    internal int TrackedGroupCount { get; private set; }

    /// <summary>The tracked group of the native LODGroup, if any.</summary>
    /// <param name="group">The native group.</param>
    /// <param name="tracked">The tracked state.</param>
    internal bool TryGetGroup(LODGroup group, out DisabledLodGroup tracked) => _groups.TryGetValue(group, out tracked);

    /// <summary>Empties the resolution scratch buffers.</summary>
    internal void ClearScratch()
    {
        _scratchRenderers.Clear();
        _scratchMembers.Clear();
        _scratchShadowMembers.Clear();
    }

    #region Resolution

    // First hidden member of a group (engine hide or gate hide): resolves the group and its membership. Callers treat a null or
    // ineligible slot group afterwards as "nothing to count" (no LODGroup, PC static-cell group, unregistered or duplicate member).
    /// <summary>
    /// Resolves the slot's group and, for a group not yet tracked, its membership and already hidden member counts.
    /// </summary>
    /// <param name="index">The slot; marked resolved.</param>
    internal void Resolve(int index)
    {
        _membership.SetResolved(index, true);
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
            _membership.SetGroup(index, g);
            // A Perfect Culling cell group is a separate ownership boundary. Ordering contract: IsPcLodGroup answers from the groups the
            // gate captured in the handoff Snapshot phase (PcGeometryGate.CaptureLodGroupsSteps); it cannot tell "not captured yet" from
            // "no cell groups", so it is not asserted. Resolution is deferred while the shadow topology is preparing or finalizing
            // (ResolutionDeferred), which spans the whole handoff, so no group resolves before that capture.
            if (_membership.IsPcLodGroup(group))
            {
                _switch.Invalidate(g, "pc-cell");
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
                        var shadow = _membership.ShadowState(renderer);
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
                            _switch.Invalidate(shadow.lodGroup, "shared-shadow-owner");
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
                    var owner = _membership.Group(memberIndex);
                    if (owner != null && owner != g)
                    {
                        _switch.Invalidate(owner, "shared-entry-owner");
                        eligible = false;
                        why ??= "shared-entry-owner";
                        continue;
                    }
                    _membership.SetGroup(memberIndex, g);
                    _membership.SetResolved(memberIndex, true);
                    if ((_ledger.IsOwned(memberIndex) || _gateHolds.IsHeld(memberIndex)) && memberIndex != index)
                        g.hidden++;
                }
            }
            g.members = _scratchMembers.ToArray();
            g.shadowMembers = _scratchShadowMembers.ToArray();
            if (!eligible || !containsSelf)
                _switch.Invalidate(g, !eligible ? why : "self-missing");
            return;
        }
        _membership.SetGroup(index, g);
        if (g.ineligible)
            return;
        for (int member = 0; member < g.members.Length; member++)
            if (g.members[member] == index)
                return;
        _switch.Invalidate(g, "self-missing");
    }

    #endregion

    #region Topology reset and requeue

    /// <summary>
    /// Forgets every group whose membership depended on the shadow topology (shadow members, or members that were unmanaged); the catch-up pass re-resolves
    /// them lazily instead of leaving them ineligible forever.
    /// </summary>
    internal void ForgetTopologyDependent()
    {
        _forget.Clear();
        foreach (var g in _groups.Values)
            if (g.shadowMembers.Length != 0 || g.ineligibleReason == "unmanaged-member")
                _forget.Add(g);
        foreach (var g in _forget)
            Forget(g);
        _forget.Clear();
    }

    // Drops a group completely (its membership is re-derived lazily) instead of leaving it ineligible forever: used when the shadow
    // topology its resolution depended on is rebuilt. Releases first; counted members are re-resolved by the catch-up pass.
    private void Forget(DisabledLodGroup g)
    {
        _switch.Release(g);
        g.hiddenSince = -1f;
        for (int member = 0; member < g.members.Length; member++)
        {
            int index = g.members[member];
            if (index >= _registry.Count)
                continue;
            if (_membership.Group(index) == g)
                _membership.ClearSlot(index);
        }
        for (int member = 0; member < g.shadowMembers.Length; member++)
            if (g.shadowMembers[member].lodGroup == g)
                g.shadowMembers[member].lodGroup = null;
        _groups.Remove(g.group);
        TrackedGroupCount--;
        _switch.MarkForgotten(g);
    }

    /// <summary>
    /// Starts the dwell of every tracked group that is already completely hidden.
    /// </summary>
    internal void RequeueAll()
    {
        foreach (var g in _groups.Values)
            _switch.QueueGroup(g);
    }

    #endregion
}
