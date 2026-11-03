using System;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// Census-only, read-only classification of hidden-LOD disabling: why a member cannot count as non-drawing and why an enabled LODGroup is not disabled right
/// now. It writes nothing. Main thread only.
/// </summary>
internal sealed class LodGroupCensus
{
    private readonly bool _disableLods;
    private readonly RendererRegistry _registry;
    private readonly SuppressionLedger _ledger;
    private readonly GateHoldTable _gateHolds;
    private readonly LodMembership _membership;
    private readonly LodGroupResolver _resolver;

    #region Construction

    /// <summary>
    /// Creates the census view.
    /// </summary>
    /// <param name="registry">Slot identity: renderer and renderer-to-slot lookup.</param>
    /// <param name="ledger">The engine's owned hides.</param>
    /// <param name="gateHolds">The slots the PC gate holds hidden.</param>
    /// <param name="membership">The hidden-member predicates, shadow-state index and gate queries.</param>
    /// <param name="resolver">The tracked groups.</param>
    /// <param name="disableLods">The captured <c>DisableHiddenLodGroups</c> setting; when false every group reports "setting-off".</param>
    internal LodGroupCensus(RendererRegistry registry, SuppressionLedger ledger, GateHoldTable gateHolds, LodMembership membership, LodGroupResolver resolver, bool disableLods)
    {
        _registry = registry;
        _ledger = ledger;
        _gateHolds = gateHolds;
        _membership = membership;
        _resolver = resolver;
        _disableLods = disableLods;
    }

    #endregion

    #region Classification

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
                return _membership.GateHidesDetail(r) ? "ok-gate-held" : "gate-hold-lost";
            if (_membership.GateHidesDetail(r))
                return "gate-held-uncounted";
            if (!r.gameObject.activeInHierarchy)
                return "inactive";
            if (!r.enabled || r.forceRenderingOff)
                return "externally-hidden";
            return "drawn";
        }
        var shadow = _membership.ShadowState(r);
        if (shadow != null && shadow.renderer != null)
            return LodMembership.ShadowMemberHidden(shadow) ? "ok-shadow" : shadow.suppressed ? "shadow-suppressed-but-drawn" : "shadow-not-suppressed";
        bool shadowsOnly = r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
        if (!r.gameObject.activeInHierarchy)
            return shadowsOnly ? "unregistered-inactive-shadowsonly" : "unregistered-inactive";
        if (r is not MeshRenderer)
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
    /// <param name="catchupActive">Whether the catch-up pass still has slots to visit.</param>
    internal string CensusGroup(LODGroup group, bool applyBlocked, bool catchupActive)
    {
        if (!_disableLods)
            return "setting-off";
        if (group == null)
            return "none";
        if (!group.gameObject.activeInHierarchy)
            return "group-inactive";
        if (_membership.IsPcLodGroup(group))
            return "pc-cell";
        if (!_resolver.TryGetGroup(group, out var g))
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
            return catchupActive ? "untracked:all-members-ok(catchup-running)" : "untracked:all-members-ok";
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
            {
                if (!g.shadowMembers[member].suppressed)
                    return "uncounted:shadow-not-suppressed";
            }

            return "count-mismatch";
        }
        for (int member = 0; member < g.members.Length; member++)
        {
            int index = g.members[member];
            if (index >= _registry.Count)
                return "member-index-stale";
            if (!_membership.MemberHidden(index))
                return "not-hidden:" + CensusMember(_registry.Renderer(index));
        }
        for (int member = 0; member < g.shadowMembers.Length; member++)
        {
            if (!LodMembership.ShadowMemberHidden(g.shadowMembers[member]))
                return "not-hidden:" + CensusMember(g.shadowMembers[member].renderer);
        }

        if (applyBlocked)
            return "apply-guard";
        if (!g.queued || g.hiddenSince < 0f)
            return "complete-not-queued";
        return Time.realtimeSinceStartup - g.hiddenSince < DisabledLodController.DwellSeconds ? "dwell-pending" : "apply-pending(budget/queue)";
    }

    #endregion
}
