using System.Collections;
using System.Collections.Generic;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The shadow policy: PC shadow LODs and standalone sibling shadow proxies stay drawn only while a linked colour detail still draws. A shadow renderer is
/// suppressed when every group that requires it has no visible linked detail; shadow proxies inherit conservatively from all linked details.
/// </summary>
/// <remarks>
/// <para>
/// Owns the per-slot group memberships and preserved-size flags, the renderer-to-group map, the sibling proxy and group sets, the prepared shadow states
/// and the shadow counters, and is the only writer of the fields of <see cref="ShadowGroupState"/> and of every field of <see cref="ShadowLodState"/> except
/// <see cref="ShadowLodState.lodGroup"/>. It is the only engine writer of shadow renderers' <c>enabled</c> and <c>forceRenderingOff</c>, and records each
/// write next to it. It reads the registry, the suppression ledger and the gate's queries, and tells <see cref="DisabledLodController"/> about every shadow
/// change before the renderer is written. The slot index is its only address; membership is attached and detached by the slot lifecycle and never purged.
/// Main thread only.
/// </para>
/// <para>
/// Writes are inert while the shadow topology is being rebuilt; the topology phase is owned by <see cref="DisabledLodController"/>
/// (<see cref="DisabledLodController.BeginShadowTopology"/> opens it, <see cref="FinalizeSteps"/> closes it).
/// </para>
/// </remarks>
internal sealed class ShadowProxyController
{
    #region Construction

    private readonly PluginSettings _settings;
    private readonly RendererRegistry _registry;
    private readonly SuppressionLedger _ledger;
    private readonly DisabledLodController _lods;
    // Null when the engine runs without a PC gate.
    private readonly PcGeometryGate _gate;
    private ShadowPolicy _policy;
    private List<ShadowGroupState>[] _slotGroups;
    private bool[] _slotPreserved;
    // Null until a topology is prepared, and again after it is reset; only then may a late registration attach to it.
    private Dictionary<MeshRenderer, List<ShadowGroupState>> _rendererGroups;
    private readonly Dictionary<MeshRenderer, ShadowLodState> _siblingProxies = new Dictionary<MeshRenderer, ShadowLodState>();
    private Dictionary<Transform, ShadowGroupState> _siblingGroups;
    private ShadowGroupState _siblingRootGroup;
    private readonly List<ShadowLodState> _preparedStates = new List<ShadowLodState>();

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

    /// <summary>Creates the controller with no per-slot storage; <see cref="Allocate"/> sizes it.</summary>
    /// <param name="settings">The plugin settings; <c>KeepShadows</c> is read live, the preserved-size threshold only through <see cref="CaptureShadowPolicy"/>.</param>
    /// <param name="registry">The slot registry whose bounds, parents and renderers the membership reads.</param>
    /// <param name="ledger">The suppression ledger, read only, for the engine-owned state of a linked detail.</param>
    /// <param name="lods">The disabled-LOD controller told about every shadow change and owning the topology phase.</param>
    /// <param name="gate">The PC gate whose shadow groups and writer queries the policy reads; null when the engine has no gate.</param>
    internal ShadowProxyController(PluginSettings settings, RendererRegistry registry, SuppressionLedger ledger, DisabledLodController lods, PcGeometryGate gate)
    {
        _settings = settings;
        _registry = registry;
        _ledger = ledger;
        _lods = lods;
        _gate = gate;
    }

    /// <summary>Sizes the per-slot membership to the sealed slot capacity. Every slot starts unlinked.</summary>
    /// <param name="capacity">The registry capacity.</param>
    internal void Allocate(int capacity)
    {
        _slotGroups = new List<ShadowGroupState>[capacity];
        _slotPreserved = new bool[capacity];
    }

    /// <summary>
    /// A slot reused by a different renderer starts unlinked. Its old membership was detached when the previous renderer retired.
    /// </summary>
    /// <param name="slot">The reused slot.</param>
    internal void ResetSlot(int slot)
    {
        _slotGroups[slot] = null;
        _slotPreserved[slot] = false;
    }

    /// <summary>
    /// Captures the preserved-shadow threshold: it applies only while the engine prepares or runs in the D mode.
    /// </summary>
    /// <param name="mode">The current test mode.</param>
    /// <param name="preparing">Whether the engine is preparing.</param>
    internal void CaptureShadowPolicy(TestMode mode, bool preparing)
    {
        _policy = ShadowPolicy.Capture(_settings, mode, preparing);
    }

    #endregion

    #region Reads

    /// <summary>Shadow groups that were built from the gate's PC groups.</summary>
    internal int ShadowLodGroups { get; private set; }

    /// <summary>PC shadow LOD renderers currently suppressed.</summary>
    internal int ShadowLodsSuppressed { get; private set; }

    /// <summary>The native writes of shadow renderers (<c>enabled</c> and <c>forceRenderingOff</c>); counted into the engine's total state writes.</summary>
    internal long ShadowLodWrites { get; private set; }

    /// <summary>Sibling groups: one per parent transform plus the root group.</summary>
    internal int SiblingShadowGroups { get; private set; }

    /// <summary>The standalone proxies of the prepared sibling topology.</summary>
    internal int SiblingShadowProxies { get; private set; }

    /// <summary>Sibling proxies currently suppressed.</summary>
    internal int SiblingShadowSuppressed { get; private set; }

    /// <summary>Sibling proxies this controller disabled with <c>enabled=false</c> and has not restored.</summary>
    internal int SiblingShadowDisabled { get; private set; }

    /// <summary>The number of adopted standalone sibling proxies.</summary>
    internal int SiblingProxyCount => _siblingProxies.Count;

    /// <summary>Whether the renderer was adopted as a standalone sibling shadow proxy.</summary>
    /// <param name="renderer">The renderer.</param>
    internal bool IsSiblingProxy(MeshRenderer renderer) => _siblingProxies.ContainsKey(renderer);

    /// <summary>The number of shadow groups the slot is linked to; zero when unlinked.</summary>
    /// <param name="slot">A slot below the allocated capacity.</param>
    internal int GroupCount(int slot) => _slotGroups[slot]?.Count ?? 0;

    /// <summary>
    /// Whether the slot's hidden shadow must be kept: <c>KeepShadows</c> is on and the detail's size reaches the captured threshold.
    /// </summary>
    /// <param name="slot">A registered slot.</param>
    internal bool PreserveEntryShadows(int slot)
    {
        return _settings.KeepShadows.Value && PreservedShadowSize(slot);
    }

    private bool PreservedShadowSize(int slot)
    {
        return PreservedBoundsSize(_registry.RawBounds(slot));
    }

    private bool PreservedBoundsSize(Bounds bounds)
    {
        // NaN bounds fail open; threshold zero avoids even the magnitude work.
        return _policy.PreservedMinDiameter <= 0f ||
            !(bounds.extents.magnitude * 2f < _policy.PreservedMinDiameter);
    }

    private bool SuppressGroup(ShadowGroupState group)
    {
        return group.linked > 0 && group.visible == 0 &&
            (!_settings.KeepShadows.Value || group.preservedSizes == 0);
    }

    #endregion

    #region Sibling discovery

    /// <summary>
    /// Adopts a standalone shadow proxy found by the initial map walk. The caller only calls this while the engine prepares or runs in the D mode. Never adopts
    /// an inherited hide, a PC renderer whose snapshot belongs to the gate, or anything once a topology exists.
    /// </summary>
    /// <param name="renderer">The walked renderer.</param>
    /// <param name="cameraMask">The gameplay camera's culling mask.</param>
    internal void CollectSibling(MeshRenderer renderer, int cameraMask)
    {
        if (_rendererGroups != null ||
            !renderer.enabled || !renderer.gameObject.activeInHierarchy || renderer.forceRenderingOff ||
            _gate.Owned.Contains(renderer) ||
            _gate.Proxies.Contains(renderer) || _gate.ShadowLods.Contains(renderer))
            return;
        int layer = 1 << renderer.gameObject.layer;
        if ((cameraMask & layer) == 0 || (_registry.ReservedLayerMask & layer) != 0 ||
            renderer.gameObject.scene.path.Replace('\\', '/').IndexOf("/Locations/", System.StringComparison.OrdinalIgnoreCase) < 0)
            return;
        if (!_siblingProxies.ContainsKey(renderer))
            _siblingProxies.Add(renderer, new ShadowLodState { renderer = renderer, sibling = true });
    }

    #endregion

    #region Topology

    /// <summary>
    /// Drops the prepared topology: the group maps, the prepared states, the shadow-state index and the group counters. Per-slot links are cleared by
    /// <see cref="ClearSlot"/>. The caller opens the topology phase with <see cref="DisabledLodController.BeginShadowTopology"/> first.
    /// </summary>
    internal void ResetTopology()
    {
        _lods.ResetShadowStates();
        _preparedStates.Clear();
        _rendererGroups = null;
        _siblingGroups = null;
        _siblingRootGroup = null;
        ShadowLodGroups = ShadowLodsSuppressed = SiblingShadowGroups = SiblingShadowSuppressed = 0;
    }

    /// <summary>Drops the slot's membership and preserved-size flag without touching the group counters (they were reset with the topology).</summary>
    /// <param name="slot">A slot below the allocated capacity.</param>
    internal void ClearSlot(int slot)
    {
        _slotGroups[slot] = null;
        _slotPreserved[slot] = false;
    }

    /// <summary>
    /// Builds the topology after all raw bounds and inherited startup hides were seeded: PC groups with their details and shadow renderers, then the sibling
    /// groups, then the first suppression writes. Membership allocations occur only here; transitions touch linked groups, never scan the registry or read
    /// native bounds. Yields between bounded steps.
    /// </summary>
    /// <remarks>
    /// The sibling pass enumerates <see cref="RendererRegistry.Slots"/>: it throws when a slot is registered or swapped during preparation, exactly as the
    /// engine's former entry-list loop did.
    /// </remarks>
    internal IEnumerator Prepare()
    {
        _lods.ResetShadowStates();
        var shadows = new Dictionary<Renderer, ShadowLodState>();
        _rendererGroups = new Dictionary<MeshRenderer, List<ShadowGroupState>>();
        foreach (var source in _gate.ShadowGroups)
        {
            if (source.Shadows.Count == 0)
                continue;
            var group = new ShadowGroupState { source = source };
            foreach (var renderer in source.Details)
            {
                yield return null;
                if (!(renderer is MeshRenderer mesh) || mesh == null)
                    continue;
                if (!_rendererGroups.TryGetValue(mesh, out var groups))
                    _rendererGroups.Add(mesh, groups = new List<ShadowGroupState>());
                groups.Add(group);
                if (!_registry.TryGetSlot(mesh, out int index))
                    continue;
                if (_registry.IsRetired(index))
                    continue;
                _slotGroups[index] = groups;
                group.linked++;
                if (!_ledger.IsOwned(index))
                    group.visible++;
                _slotPreserved[index] = PreservedShadowSize(index);
                if (_slotPreserved[index])
                    group.preservedSizes++;
            }
            group.shadows = new ShadowLodState[source.Shadows.Count];
            int shadowIndex = 0;
            bool sourceSuppressed = SuppressGroup(group);
            group.suppressed = sourceSuppressed;
            source.SetSuppressed(sourceSuppressed);
            foreach (var renderer in source.Shadows)
            {
                if (!shadows.TryGetValue(renderer, out var state))
                {
                    state = new ShadowLodState { renderer = renderer };
                    shadows.Add(renderer, state);
                }
                group.shadows[shadowIndex++] = state;
                if (!group.suppressed)
                    state.drawGroups++;
                yield return null;
            }
            ShadowLodGroups++;
        }
        var siblingWork = PrepareSiblingGroups();
        while (siblingWork.MoveNext())
            yield return null;
        // Resolve all memberships before writing, so a shared LOD never receives
        // a transient hide while another group still requires it to draw.
        foreach (var state in shadows.Values)
        {
            state.suppressed = state.drawGroups == 0;
            _preparedStates.Add(state);
            if (state.suppressed)
                ShadowLodsSuppressed++;
            WriteShadowLod(state);
            yield return null;
        }
    }

    private IEnumerator PrepareSiblingGroups()
    {
        if (_siblingProxies.Count == 0)
            yield break;
        _siblingGroups = new Dictionary<Transform, ShadowGroupState>();
        var members = new Dictionary<Transform, List<ShadowLodState>>();
        List<ShadowLodState> roots = null;
        foreach (var pair in _siblingProxies)
        {
            // The walk adopted the proxy frames ago and this loop yields: a renderer destroyed since then is skipped; its state keeps the destroyed
            // renderer, which every later reader null-checks.
            if (pair.Key == null)
                continue;
            var parent = pair.Key.transform.parent;
            if (parent == null)
            {
                if (roots == null)
                    roots = new List<ShadowLodState>();
                roots.Add(pair.Value);
                continue;
            }
            if (!members.TryGetValue(parent, out var list))
                members.Add(parent, list = new List<ShadowLodState>());
            list.Add(pair.Value);
            yield return null;
        }
        foreach (var pair in members)
        {
            var group = new ShadowGroupState { sibling = true, parent = pair.Key, shadows = pair.Value.ToArray() };
            _siblingGroups.Add(pair.Key, group);
            foreach (var state in group.shadows)
                state.drawGroups = 1;
            yield return null;
        }
        if (roots != null)
        {
            _siblingRootGroup = new ShadowGroupState { sibling = true, shadows = roots.ToArray() };
            foreach (var state in _siblingRootGroup.shadows)
                state.drawGroups = 1;
        }
        // One registration-only pass; later/replacement entries join through
        // Attach and the same persistent renderer membership map.
        foreach (int index in _registry.Slots())
        {
            yield return null;
            if (_registry.IsRetired(index))
                continue;
            var group = SiblingGroup(_registry.Parent(index));
            if (group == null)
                continue;
            var groups = Membership(_registry.Renderer(index));
            groups.Add(group);
            _slotGroups[index] = groups;
            _slotPreserved[index] = PreservedShadowSize(index);
            group.linked++;
            if (!_ledger.IsOwned(index))
                group.visible++;
            if (_slotPreserved[index])
                group.preservedSizes++;
        }
        SiblingShadowGroups = _siblingGroups.Count + (_siblingRootGroup == null ? 0 : 1);
        SiblingShadowProxies = _siblingProxies.Count;
        foreach (var group in _siblingGroups.Values)
            RefreshGroup(group);
        if (_siblingRootGroup != null)
            RefreshGroup(_siblingRootGroup);
        foreach (var state in _siblingProxies.Values)
            _preparedStates.Add(state);
    }

    /// <summary>
    /// Opens the finalize phase and writes every prepared state once. All membership and count changes precede this write cursor, including dirty-owner
    /// reconciliation after a mutation during an earlier cursor. A sibling that was not drawing when the handoff baseline was captured (or is not drawing
    /// now) is retired instead of written. Closes the phase with <see cref="DisabledLodController.EndShadowFinalize"/>.
    /// </summary>
    internal IEnumerator FinalizeSteps()
    {
        IndexStates();
        _lods.BeginShadowFinalize();
        foreach (var state in _preparedStates)
        {
            // A sibling we disabled is known-eligible; never classify our own enabled=false as an external hide.
            if (state.sibling && state.renderer != null && !state.disabledByUs &&
                (state.handoffBaselineCaptured ? !state.handoffEligible : !state.renderer.enabled || state.renderer.forceRenderingOff))
            {
                _lods.InvalidateShadow(state);
                state.renderer = null;
            }
            WriteShadowLod(state);
            yield return null;
        }
        _lods.EndShadowFinalize();
    }

    // Hands the final topology's states to the disabled-LOD controller, so its group resolution can classify a proxy renderer as a managed shadow member.
    // Order: siblings, prepared states, group shadows; a later registration of a renderer wins.
    private void IndexStates()
    {
        if (!_lods.Enabled)
            return;
        foreach (var state in _siblingProxies.Values)
            _lods.IndexShadowState(state);
        foreach (var state in _preparedStates)
            _lods.IndexShadowState(state);
        if (_rendererGroups == null)
            return;
        foreach (var groups in _rendererGroups.Values)
            foreach (var group in groups)
                if (group.shadows != null)
                    foreach (var state in group.shadows)
                        _lods.IndexShadowState(state);
    }

    /// <summary>
    /// Records, for every prepared state, the gate baseline of its renderer and whether the renderer was eligible for suppression when the handoff
    /// baseline was captured. Yields once per state.
    /// </summary>
    internal IEnumerator CaptureHandoffBaselines()
    {
        foreach (var state in _preparedStates)
        {
            _gate.CaptureRendererBaseline(state.renderer);
            state.handoffBaselineCaptured = true;
            state.handoffEligible = state.renderer != null && state.renderer.enabled && !state.renderer.forceRenderingOff;
            yield return null;
        }
    }

    #endregion

    #region Membership

    private List<ShadowGroupState> Membership(MeshRenderer renderer)
    {
        if (!_rendererGroups.TryGetValue(renderer, out var groups))
            _rendererGroups.Add(renderer, groups = new List<ShadowGroupState>());
        return groups;
    }

    private ShadowGroupState SiblingGroup(Transform parent)
    {
        if (parent == null)
            return _siblingRootGroup;
        return _siblingGroups != null && _siblingGroups.TryGetValue(parent, out var group) ? group : null;
    }

    /// <summary>
    /// Links a registered slot to the groups its renderer belongs to, through the persistent renderer membership map and its parent's sibling group.
    /// </summary>
    /// <param name="slot">The slot, after its renderer, parent and bounds were registered.</param>
    /// <returns>True when the slot is linked to at least one group; the caller then syncs the slot's audit lane.</returns>
    internal bool Attach(int slot)
    {
        if (_rendererGroups == null)
            return false;
        var parent = _registry.Parent(slot);
        _rendererGroups.TryGetValue(_registry.Renderer(slot), out var groups);
        // A renderer may return under a different parent after retirement.
        if (groups != null)
            for (int i = groups.Count - 1; i >= 0; i--)
                if (groups[i].sibling && groups[i].parent != parent)
                    groups.RemoveAt(i);
        var sibling = SiblingGroup(parent);
        if (sibling != null)
        {
            if (groups == null)
                groups = Membership(_registry.Renderer(slot));
            if (!groups.Contains(sibling))
                groups.Add(sibling);
        }
        if (groups == null)
            return false;
        _slotGroups[slot] = groups;
        _slotPreserved[slot] = PreservedShadowSize(slot);
        for (int i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            group.linked++;
            if (!_ledger.IsOwned(slot))
                group.visible++;
            if (_slotPreserved[slot])
                group.preservedSizes++;
            RefreshGroup(group);
        }
        return true;
    }

    /// <summary>
    /// Unlinks the slot from its groups, removing its visible and preserved-size counts. The groups keep the renderer in the persistent membership map so a
    /// replacement re-attaches.
    /// </summary>
    /// <param name="slot">The slot, before its ownership state or size changes.</param>
    /// <returns>True when the slot was linked; the caller then syncs the slot's audit lane.</returns>
    internal bool Detach(int slot)
    {
        var groups = _slotGroups[slot];
        if (groups == null)
            return false;
        _slotGroups[slot] = null;
        for (int i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            group.linked--;
            if (!_ledger.IsOwned(slot))
                group.visible--;
            if (_slotPreserved[slot])
                group.preservedSizes--;
            RefreshGroup(group);
        }
        return true;
    }

    /// <summary>
    /// Whether replacing the slot's bounds with <paramref name="value"/> would cross the preserved-size threshold. Must be asked before the registry
    /// stores the new bounds.
    /// </summary>
    /// <param name="slot">A registered slot.</param>
    /// <param name="value">The new world bounds.</param>
    internal bool CrossesPreservedSize(int slot, Bounds value)
    {
        return _policy.PreservedMinDiameter > 0f && PreservedShadowSize(slot) != PreservedBoundsSize(value);
    }

    /// <summary>
    /// Re-derives the slot's preserved-size flag from its stored bounds and updates its linked groups. A restore of the slot may already have updated the
    /// counts, in which case nothing changes.
    /// </summary>
    /// <param name="slot">A registered slot whose bounds were stored.</param>
    internal void RefreshPreservedSize(int slot)
    {
        var groups = _slotGroups[slot];
        if (groups == null)
            return;
        bool preservedSize = PreservedShadowSize(slot);
        int delta = preservedSize == _slotPreserved[slot] ? 0 : preservedSize ? 1 : -1;
        _slotPreserved[slot] = preservedSize;
        if (delta == 0)
            return; // Restore may already have updated the counts.
        for (int i = 0; i < groups.Count; i++)
        {
            groups[i].preservedSizes += delta;
            RefreshGroup(groups[i]);
        }
    }

    /// <summary>
    /// The engine's ownership of the slot changed (hide or startup claim: <paramref name="suppressed"/> true; restore: false). Updates the visible and
    /// preserved-size counts of every linked group and suppresses or reveals their shadow renderers.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="suppressed">Whether the engine now owns the slot's hide.</param>
    internal void OwnershipChanged(int slot, bool suppressed)
    {
        var groups = _slotGroups[slot];
        if (groups == null)
            return;
        Metrics?.Add(RuntimeMetrics.Counter.ShadowOwnershipTransitions);
        Metrics?.Add(RuntimeMetrics.Counter.ShadowOwnershipFanout, groups.Count);
        bool preservedSize = PreservedShadowSize(slot);
        int sizeDelta = preservedSize == _slotPreserved[slot] ? 0 : preservedSize ? 1 : -1;
        _slotPreserved[slot] = preservedSize;
        for (int i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            group.visible += suppressed ? -1 : 1;
            // Threshold counts are equivalent to testing the group's largest
            // diameter, without rescanning details after a dynamic resize.
            group.preservedSizes += sizeDelta;
            RefreshGroup(group);
        }
    }

    private void RefreshGroup(ShadowGroupState group)
    {
        bool hide = SuppressGroup(group);
        SetGroupSuppressed(group, hide);
    }

    private void SetGroupSuppressed(ShadowGroupState group, bool hide)
    {
        if (hide == group.suppressed)
            return;
        Metrics?.Add(RuntimeMetrics.Counter.ShadowGroupTransitions);
        Metrics?.Add(RuntimeMetrics.Counter.ShadowGroupFanout, group.shadows.Length);
        group.suppressed = hide;
        if (group.source != null)
            group.source.SetSuppressed(hide);
        for (int j = 0; j < group.shadows.Length; j++)
        {
            var state = group.shadows[j];
            state.drawGroups += hide ? -1 : 1;
            bool hideShadow = state.drawGroups == 0;
            if (hideShadow == state.suppressed)
                continue;
            Metrics?.Add(RuntimeMetrics.Counter.ShadowRendererTransitions);
            state.suppressed = hideShadow;
            if (state.sibling)
                SiblingShadowSuppressed += hideShadow ? 1 : -1;
            else
                ShadowLodsSuppressed += hideShadow ? 1 : -1;
            _lods.ShadowChanged(state, hideShadow);
            WriteShadowLod(state);
        }
    }

    #endregion

    #region Restore

    /// <summary>
    /// Re-enables every sibling proxy this controller suppressed or disabled. Normally entry restoration already flips every linked group; this explicitly
    /// covers partial initialization and failure, because these renderers are deliberately absent from the PC gate's restoration snapshot.
    /// </summary>
    internal void RestoreSiblings()
    {
        if (SiblingShadowSuppressed != 0 && _siblingGroups != null)
        {
            foreach (var group in _siblingGroups.Values)
                SetGroupSuppressed(group, false);
            if (_siblingRootGroup != null)
                SetGroupSuppressed(_siblingRootGroup, false);
        }
        // Group counters are reset by a membership rebuild and WriteShadowLod is inert while the topology
        // is preparing, so sweep our own disables directly: exactly once, and only if still disabled.
        if (SiblingShadowDisabled == 0)
            return;
        foreach (var state in _siblingProxies.Values)
        {
            if (!state.disabledByUs)
                continue;
            _lods.ReleaseShadow(state);
            SetDisabledByUs(state, false);
            var renderer = state.renderer;
            if (renderer != null && !renderer.enabled)
            {
                renderer.enabled = true;
                NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, 1);
                CountWrite();
            }
        }
    }

    #endregion

    #region Native writes

    private void SetDisabledByUs(ShadowLodState state, bool value)
    {
        if (state.disabledByUs == value)
            return;
        state.disabledByUs = value;
        if (state.sibling)
            SiblingShadowDisabled += value ? 1 : -1;
    }

    private void CountWrite()
    {
        ShadowLodWrites++;
        Metrics?.Add(RuntimeMetrics.Counter.ShadowWrites);
    }

    private void WriteShadowLod(ShadowLodState state)
    {
        if (_lods.ShadowTopologyPreparing)
            return;
        var renderer = state.renderer;
        if (renderer == null)
            return;
        if (state.suppressed)
        {
            // Shadow-only renderers without another enabled writer leave Unity's cull scene via enabled=false
            // (forceRenderingOff keeps them registered and walked by every shadow cull); others keep force-off.
            if (_gate != null && !_gate.HasExternalEnabledWriter(renderer))
            {
                if (state.disabledByUs)
                {
                    // Someone else re-enabled it while suppressed: relinquish, never rewrite enabled=false.
                    if (renderer.enabled)
                    {
                        SetDisabledByUs(state, false);
                        _lods.ReleaseShadow(state);
                        if (state.sibling)
                        {
                            _lods.InvalidateShadow(state);
                            state.renderer = null;
                        }
                    }
                }
                else if (renderer.enabled)
                {
                    renderer.enabled = false;
                    NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, 0);
                    SetDisabledByUs(state, true);
                    CountWrite();
                }
                return;
            }
            if (!renderer.forceRenderingOff)
            {
                renderer.forceRenderingOff = true;
                NativeWriteTrace.Record(renderer, NativeWriteTrace.ForceRenderingOff, 1);
                CountWrite();
            }
            // An external writer now exists for a renderer we disabled: hand enabled back, keep the force-off path.
            if (state.disabledByUs)
            {
                SetDisabledByUs(state, false);
                if (!renderer.enabled)
                {
                    renderer.enabled = true;
                    NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, 1);
                    CountWrite();
                }
            }
            return;
        }
        // Draw requests remove force-off before enabling (our own enabled=false, or an inherited PC-disabled
        // shadow LOD). No colour geometry is involved.
        // The group must be enabled again before this member can draw.
        _lods.ReleaseShadow(state);
        if (renderer.forceRenderingOff)
        {
            renderer.forceRenderingOff = false;
            NativeWriteTrace.Record(renderer, NativeWriteTrace.ForceRenderingOff, 0);
            CountWrite();
        }
        bool wasDisabledByUs = state.disabledByUs;
        if (wasDisabledByUs)
            SetDisabledByUs(state, false);
        if ((wasDisabledByUs || !state.sibling) && !renderer.enabled)
        {
            renderer.enabled = true;
            NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, 1);
            CountWrite();
        }
    }

    #endregion
}
