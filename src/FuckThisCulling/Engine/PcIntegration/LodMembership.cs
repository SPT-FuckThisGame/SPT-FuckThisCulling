using System;
using System.Collections.Generic;
using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The read side of hidden-LOD disabling: the per-slot group link and resolution flag, the shadow-state index, the gate queries and the "is this member
/// non-drawing" predicates that decide whether a group may be (or stay) disabled. It reads the registry, the suppression ledger, the gate hold table and the
/// gate; it writes none of them and no <see cref="DisabledLodGroup"/> or <see cref="ShadowLodState"/> field. Slots are registry slot indices. Main thread only.
/// </summary>
internal sealed class LodMembership
{
    private readonly bool _disableLods;
    private readonly RendererRegistry _registry;
    private readonly SuppressionLedger _ledger;
    private readonly GateHoldTable _gateHolds;
    private readonly PcGeometryGate _pc;
    private DisabledLodGroup[] _slotGroups = Array.Empty<DisabledLodGroup>();
    private bool[] _slotResolved = Array.Empty<bool>();
    private readonly Dictionary<Renderer, ShadowLodState> _shadowStates = new Dictionary<Renderer, ShadowLodState>();
    private readonly HashSet<Renderer> _scratchRenderers = new HashSet<Renderer>();

    /// <summary>
    /// Creates the membership view with no per-slot storage. <see cref="Allocate"/> sizes it once the registry capacity is known.
    /// </summary>
    /// <param name="registry">Slot identity: renderer, retirement and renderer-to-slot lookup.</param>
    /// <param name="ledger">The engine's owned hides; read for the hidden-member predicate.</param>
    /// <param name="gateHolds">The slots the PC gate holds hidden; read for the hidden-member predicate.</param>
    /// <param name="pc">The Perfect Culling gate, for its read queries. May be null where no gate exists.</param>
    /// <param name="disableLods">The captured <c>DisableHiddenLodGroups</c> setting. When false the shadow-state index stays empty.</param>
    internal LodMembership(RendererRegistry registry, SuppressionLedger ledger, GateHoldTable gateHolds, PcGeometryGate pc, bool disableLods)
    {
        _registry = registry;
        _ledger = ledger;
        _gateHolds = gateHolds;
        _pc = pc;
        _disableLods = disableLods;
    }

    #region Per-slot links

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

    /// <summary>The slot's linked group, or null when it has none.</summary>
    /// <param name="slot">A slot below the allocated capacity.</param>
    internal DisabledLodGroup Group(int slot) => _slotGroups[slot];

    /// <summary>Links the slot to its group (or clears the link with null). The resolution flag is unchanged.</summary>
    /// <param name="slot">A slot below the allocated capacity.</param>
    /// <param name="group">The group, or null.</param>
    internal void SetGroup(int slot, DisabledLodGroup group) => _slotGroups[slot] = group;

    /// <summary>Whether the slot's group was resolved (it may still have no group, or an ineligible one).</summary>
    /// <param name="slot">A slot below the allocated capacity.</param>
    internal bool IsResolved(int slot) => _slotResolved[slot];

    /// <summary>Sets the slot's resolution flag.</summary>
    /// <param name="slot">A slot below the allocated capacity.</param>
    /// <param name="resolved">The new flag.</param>
    internal void SetResolved(int slot, bool resolved) => _slotResolved[slot] = resolved;

    /// <summary>Drops the slot's link and marks it unresolved.</summary>
    /// <param name="slot">A slot below the allocated capacity.</param>
    internal void ClearSlot(int slot)
    {
        _slotGroups[slot] = null;
        _slotResolved[slot] = false;
    }

    #endregion

    #region Gate queries

    /// <summary>Whether a Perfect Culling gate exists.</summary>
    internal bool HasGate => _pc != null;

    /// <summary>Whether the group is one the gate captured from PC static cells (always false without a gate).</summary>
    /// <param name="group">The LODGroup.</param>
    internal bool IsPcLodGroup(LODGroup group) => _pc != null && _pc.IsPcLodGroup(group);

    /// <summary>Whether the gate's own hide is still in place on the renderer (always false without a gate).</summary>
    /// <param name="renderer">The renderer.</param>
    internal bool GateHidesDetail(Renderer renderer) => _pc != null && _pc.Retained.HidesDetail(renderer);

    #endregion

    #region Shadow-state index

    /// <summary>
    /// Registers a shadow state so group resolution can classify its renderer as a managed shadow member. A later registration of a renderer wins.
    /// </summary>
    /// <param name="state">A shadow state; ignored when it has no renderer or the setting is off.</param>
    internal void IndexShadowState(ShadowLodState state)
    {
        if (!_disableLods || state.renderer == null)
            return;
        _shadowStates[state.renderer] = state;
    }

    /// <summary>The indexed shadow state of the renderer, or null.</summary>
    /// <param name="r">A renderer; may be null.</param>
    internal ShadowLodState ShadowState(Renderer r)
    {
        if (!_disableLods || r == null)
            return null;
        return _shadowStates.TryGetValue(r, out var result) ? result : null;
    }

    /// <summary>Clears the shadow-state index.</summary>
    internal void ClearShadowStates() => _shadowStates.Clear();

    #endregion

    #region Hidden predicates

    /// <summary>
    /// Whether the registry member is non-drawing: engine-owned and disabled or force-off, or held hidden by the gate's own write.
    /// </summary>
    /// <param name="index">The slot.</param>
    internal bool MemberHidden(int index)
    {
        var r = _registry.Renderer(index);
        if (r == null)
            return false;
        // ShadowsOnly-hidden members still cast shadows at every level while the group is disabled.
        if (_ledger.IsOwned(index))
            return !r.enabled || r.forceRenderingOff;
        // Gate-held members count only while the gate's own write is still in place (its O(1) live query).
        return _gateHolds.IsHeld(index) && GateHidesDetail(r);
    }

    /// <summary>Whether the shadow member is suppressed and its renderer is disabled or force-off.</summary>
    /// <param name="state">The shadow state.</param>
    internal static bool ShadowMemberHidden(ShadowLodState state)
    {
        var r = state.renderer;
        return state.suppressed && r != null && (!r.enabled || r.forceRenderingOff);
    }

    /// <summary>Whether every colour and shadow member of the group is non-drawing and still bound to its slot.</summary>
    /// <param name="g">The group.</param>
    internal bool MembersHidden(DisabledLodGroup g)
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
    /// <summary>Whether the group's current LOD renderer set is exactly its tracked membership (GetLODs allocates).</summary>
    /// <param name="g">The group.</param>
    internal bool ValidateMembers(DisabledLodGroup g)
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

    #endregion
}
