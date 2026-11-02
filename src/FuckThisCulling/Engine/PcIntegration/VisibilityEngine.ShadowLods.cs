using System.Collections.Generic;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private sealed partial class Entry
    {
        internal List<ShadowGroupState> shadowGroups;
        internal bool shadowPreservedSize;
    }

    private sealed class ShadowGroupState
    {
        internal PcGeometryGate.ShadowLodGroup source;
        internal Transform parent;
        internal bool sibling;
        internal bool suppressed;
        internal int linked;
        internal int visible;
        internal int preservedSizes;
        internal ShadowLodState[] shadows;
    }

    private sealed class ShadowLodState
    {
        internal Renderer renderer;
        internal DisabledLodGroup lodGroup;
        internal int drawGroups;
        internal bool suppressed;
        internal bool sibling;
        // We wrote enabled=false (no external enabled writer); undone only while it is still false.
        internal bool disabledByUs;
        internal bool handoffBaselineCaptured;
        internal bool handoffEligible;
    }

    private float _preservedShadowMinDiameter;
    private Dictionary<MeshRenderer, List<ShadowGroupState>> _shadowRendererGroups;
    private Dictionary<MeshRenderer, ShadowLodState> _siblingShadowProxies;
    private Dictionary<Transform, ShadowGroupState> _siblingShadowGroups;
    private ShadowGroupState _siblingRootShadowGroup;
    internal int SiblingShadowGroups;
    internal int SiblingShadowProxies;
    internal int SiblingShadowSuppressed;
    internal int SiblingShadowDisabled;
    internal int ShadowLodGroups;
    internal int ShadowLodsSuppressed;
    internal long ShadowLodWrites;
    private bool _shadowTopologyPreparing;
    private List<ShadowLodState> _preparedShadowStates;

    private void CaptureShadowPolicy()
    {
        _preservedShadowMinDiameter = (_preparing || _host.Mode == TestMode.D) ? _settings.PreservedShadowMinDiameter.Value : 0f;
    }

    private bool PreserveEntryShadows(Entry entry)
    {
        return _settings.KeepShadows.Value && PreservedShadowSize(entry);
    }

    private bool PreservedShadowSize(Entry entry)
    {
        return PreservedBoundsSize(entry.rawBounds);
    }

    private bool PreservedBoundsSize(Bounds bounds)
    {
        // NaN bounds fail open; threshold zero avoids even the magnitude work.
        return _preservedShadowMinDiameter <= 0f ||
            !(bounds.extents.magnitude * 2f < _preservedShadowMinDiameter);
    }

    private void CollectSiblingShadowProxy(MeshRenderer renderer)
    {
        // Only the initial map walk adopts standalone proxies. Never adopt an
        // inherited hide or a PC renderer whose snapshot belongs to the gate.
        if ((!_preparing && _host.Mode != TestMode.D) || _shadowRendererGroups != null ||
            !renderer.enabled || !renderer.gameObject.activeInHierarchy || renderer.forceRenderingOff ||
            _pc.Owned.Contains(renderer) ||
            _pc.Proxies.Contains(renderer) || _pc.ShadowLods.Contains(renderer))
            return;
        int layer = 1 << renderer.gameObject.layer;
        if ((_mask & layer) == 0 || (_reservedLayerMask & layer) != 0 ||
            renderer.gameObject.scene.path.Replace('\\', '/').IndexOf("/Locations/", System.StringComparison.OrdinalIgnoreCase) < 0)
            return;
        if (_siblingShadowProxies == null)
            _siblingShadowProxies = new Dictionary<MeshRenderer, ShadowLodState>();
        if (!_siblingShadowProxies.ContainsKey(renderer))
            _siblingShadowProxies.Add(renderer, new ShadowLodState { renderer = renderer, sibling = true });
    }

    // Register after all raw bounds and inherited startup hides have been seeded.
    // Membership allocations occur only at registration; transitions touch linked
    // groups, never scan the registry or read native bounds.
    private void InitializeShadowLods()
    {
        var work = PrepareShadowLods();
        while (work.MoveNext())
        { }
    }
    private System.Collections.IEnumerator PrepareShadowLods()
    {
        if (!_preparing && _host.Mode != TestMode.D)
            yield break;
        ResetDisabledLodShadowStates();
        if (_preparedShadowStates == null)
            _preparedShadowStates = new List<ShadowLodState>();
        var shadows = new Dictionary<Renderer, ShadowLodState>();
        _shadowRendererGroups = new Dictionary<MeshRenderer, List<ShadowGroupState>>();
        foreach (var source in _pc.ShadowGroups)
        {
            if (source.Shadows.Count == 0)
                continue;
            var group = new ShadowGroupState { source = source };
            foreach (var renderer in source.Details)
            {
                yield return null;
                if (!(renderer is MeshRenderer mesh) || mesh == null)
                    continue;
                if (!_shadowRendererGroups.TryGetValue(mesh, out var groups))
                    _shadowRendererGroups.Add(mesh, groups = new List<ShadowGroupState>());
                groups.Add(group);
                if (!_rendererIndex.TryGetValue(mesh, out int index))
                    continue;
                var entry = _entries[index];
                if (entry.retired)
                    continue;
                entry.shadowGroups = groups;
                group.linked++;
                if (!entry.owned)
                    group.visible++;
                entry.shadowPreservedSize = PreservedShadowSize(entry);
                if (entry.shadowPreservedSize)
                    group.preservedSizes++;
            }
            group.shadows = new ShadowLodState[source.Shadows.Count];
            int shadowIndex = 0;
            bool sourceSuppressed = SuppressShadowGroup(group);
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
        var siblingWork = PrepareSiblingShadowGroups();
        while (siblingWork.MoveNext())
            yield return null;
        // Resolve all memberships before writing, so a shared LOD never receives
        // a transient hide while another group still requires it to draw.
        foreach (var state in shadows.Values)
        {
            state.suppressed = state.drawGroups == 0;
            _preparedShadowStates.Add(state);
            if (state.suppressed)
                ShadowLodsSuppressed++;
            WriteShadowLod(state);
            yield return null;
        }
    }

    private bool SuppressShadowGroup(ShadowGroupState group)
    {
        return group.linked > 0 && group.visible == 0 &&
            (!_settings.KeepShadows.Value || group.preservedSizes == 0);
    }

    private System.Collections.IEnumerator PrepareSiblingShadowGroups()
    {
        if (_siblingShadowProxies == null)
            yield break;
        _siblingShadowGroups = new Dictionary<Transform, ShadowGroupState>();
        var members = new Dictionary<Transform, List<ShadowLodState>>();
        List<ShadowLodState> roots = null;
        foreach (var pair in _siblingShadowProxies)
        {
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
            _siblingShadowGroups.Add(pair.Key, group);
            foreach (var state in group.shadows)
                state.drawGroups = 1;
            yield return null;
        }
        if (roots != null)
        {
            _siblingRootShadowGroup = new ShadowGroupState { sibling = true, shadows = roots.ToArray() };
            foreach (var state in _siblingRootShadowGroup.shadows)
                state.drawGroups = 1;
        }
        // One registration-only pass; later/replacement entries join through
        // AttachShadowGroups and the same persistent renderer membership map.
        foreach (var entry in _entries)
        {
            yield return null;
            if (entry.retired)
                continue;
            var group = SiblingShadowGroup(entry.parent);
            if (group == null)
                continue;
            var groups = ShadowMembership(entry.renderer);
            groups.Add(group);
            entry.shadowGroups = groups;
            entry.shadowPreservedSize = PreservedShadowSize(entry);
            group.linked++;
            if (!entry.owned)
                group.visible++;
            if (entry.shadowPreservedSize)
                group.preservedSizes++;
        }
        SiblingShadowGroups = _siblingShadowGroups.Count + (_siblingRootShadowGroup == null ? 0 : 1);
        SiblingShadowProxies = _siblingShadowProxies.Count;
        foreach (var group in _siblingShadowGroups.Values)
            RefreshShadowGroup(group);
        if (_siblingRootShadowGroup != null)
            RefreshShadowGroup(_siblingRootShadowGroup);
        if (_preparedShadowStates == null)
            _preparedShadowStates = new List<ShadowLodState>();
        foreach (var state in _siblingShadowProxies.Values)
            _preparedShadowStates.Add(state);
    }

    private List<ShadowGroupState> ShadowMembership(MeshRenderer renderer)
    {
        if (!_shadowRendererGroups.TryGetValue(renderer, out var groups))
            _shadowRendererGroups.Add(renderer, groups = new List<ShadowGroupState>());
        return groups;
    }

    private ShadowGroupState SiblingShadowGroup(Transform parent)
    {
        if (parent == null)
            return _siblingRootShadowGroup;
        return _siblingShadowGroups != null && _siblingShadowGroups.TryGetValue(parent, out var group) ? group : null;
    }

    private void AttachShadowGroups(Entry entry)
    {
        if (_shadowRendererGroups == null)
            return;
        _shadowRendererGroups.TryGetValue(entry.renderer, out var groups);
        // A renderer may return under a different parent after retirement.
        if (groups != null)
            for (int i = groups.Count - 1; i >= 0; i--)
                if (groups[i].sibling && groups[i].parent != entry.parent)
                    groups.RemoveAt(i);
        var sibling = SiblingShadowGroup(entry.parent);
        if (sibling != null)
        {
            if (groups == null)
                groups = ShadowMembership(entry.renderer);
            if (!groups.Contains(sibling))
                groups.Add(sibling);
        }
        if (groups == null)
            return;
        entry.shadowGroups = groups;
        entry.shadowPreservedSize = PreservedShadowSize(entry);
        for (int i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            group.linked++;
            if (!entry.owned)
                group.visible++;
            if (entry.shadowPreservedSize)
                group.preservedSizes++;
            RefreshShadowGroup(group);
        }
        SyncAuditLane(entry);
    }

    private void DetachShadowGroups(Entry entry)
    {
        var groups = entry.shadowGroups;
        if (groups == null)
            return;
        entry.shadowGroups = null;
        for (int i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            group.linked--;
            if (!entry.owned)
                group.visible--;
            if (entry.shadowPreservedSize)
                group.preservedSizes--;
            RefreshShadowGroup(group);
        }
        SyncAuditLane(entry);
    }

    private void UpdateShadowBounds(int index, Bounds value, Bounds local, bool staticBatched)
    {
        var entry = _entries[index];
        bool changed = _preservedShadowMinDiameter > 0f &&
            PreservedShadowSize(entry) != PreservedBoundsSize(value);
        entry.rawBounds = value;
        entry.localBounds = local;
        entry.staticBatched = staticBatched;
        if (!changed)
            return;
        // A changed shadow policy cannot inherit proof from the previous
        // hide mode. Restore and revoke confirmation before any re-hide.
        if (entry.owned)
            InvalidateEntry(index);
        var groups = entry.shadowGroups;
        if (groups == null)
            return;
        bool preservedSize = PreservedShadowSize(entry);
        int delta = preservedSize == entry.shadowPreservedSize ? 0 : preservedSize ? 1 : -1;
        entry.shadowPreservedSize = preservedSize;
        if (delta == 0)
            return; // Restore may already have updated the counts.
        for (int i = 0; i < groups.Count; i++)
        {
            groups[i].preservedSizes += delta;
            RefreshShadowGroup(groups[i]);
        }
    }

    private void ShadowOwnershipChanged(Entry entry, bool suppressed)
    {
        var groups = entry.shadowGroups;
        if (groups == null)
            return;
        Metrics?.Add(RuntimeMetrics.Counter.ShadowOwnershipTransitions);
        Metrics?.Add(RuntimeMetrics.Counter.ShadowOwnershipFanout, groups.Count);
        bool preservedSize = PreservedShadowSize(entry);
        int sizeDelta = preservedSize == entry.shadowPreservedSize ? 0 : preservedSize ? 1 : -1;
        entry.shadowPreservedSize = preservedSize;
        for (int i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            group.visible += suppressed ? -1 : 1;
            // Threshold counts are equivalent to testing the group's largest
            // diameter, without rescanning details after a dynamic resize.
            group.preservedSizes += sizeDelta;
            RefreshShadowGroup(group);
        }
    }

    private void RefreshShadowGroup(ShadowGroupState group)
    {
        bool hide = SuppressShadowGroup(group);
        SetShadowGroupSuppressed(group, hide);
    }

    private void SetShadowGroupSuppressed(ShadowGroupState group, bool hide)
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
            DisabledLodShadowChanged(state, hideShadow);
            WriteShadowLod(state);
        }
    }

    private void RestoreSiblingShadowProxies()
    {
        // Normally entry restoration already flips every linked group.
        // Explicitly cover partial initialization/failure as these renderers
        // are deliberately absent from the PC gate's restoration snapshot.
        if (SiblingShadowSuppressed != 0 && _siblingShadowGroups != null)
        {
            foreach (var group in _siblingShadowGroups.Values)
                SetShadowGroupSuppressed(group, false);
            if (_siblingRootShadowGroup != null)
                SetShadowGroupSuppressed(_siblingRootShadowGroup, false);
        }
        // Group counters are reset by a membership rebuild and WriteShadowLod is inert while the topology
        // is preparing, so sweep our own disables directly: exactly once, and only if still disabled.
        if (SiblingShadowDisabled == 0 || _siblingShadowProxies == null)
            return;
        foreach (var state in _siblingShadowProxies.Values)
        {
            if (!state.disabledByUs)
                continue;
            if (state.lodGroup != null)
                ReleaseDisabledLod(state.lodGroup);
            SetShadowDisabledByUs(state, false);
            var renderer = state.renderer;
            if (renderer != null && !renderer.enabled)
            {
                renderer.enabled = true;
                NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, 1);
                CountShadowWrite();
            }
        }
    }

    private void SetShadowDisabledByUs(ShadowLodState state, bool value)
    {
        if (state.disabledByUs == value)
            return;
        state.disabledByUs = value;
        if (state.sibling)
            SiblingShadowDisabled += value ? 1 : -1;
    }

    private void CountShadowWrite()
    {
        ShadowLodWrites++;
        StateWrites++;
        Metrics?.Add(RuntimeMetrics.Counter.ShadowWrites);
    }

    private void WriteShadowLod(ShadowLodState state)
    {
        if (_shadowTopologyPreparing)
            return;
        var renderer = state.renderer;
        if (renderer == null)
            return;
        if (state.suppressed)
        {
            // Shadow-only renderers without another enabled writer leave Unity's cull scene via enabled=false
            // (forceRenderingOff keeps them registered and walked by every shadow cull); others keep force-off.
            if (_pc != null && !_pc.HasExternalEnabledWriter(renderer))
            {
                if (state.disabledByUs)
                {
                    // Someone else re-enabled it while suppressed: relinquish, never rewrite enabled=false.
                    if (renderer.enabled)
                    {
                        SetShadowDisabledByUs(state, false);
                        if (state.lodGroup != null)
                            ReleaseDisabledLod(state.lodGroup);
                        if (state.sibling)
                        {
                            InvalidateDisabledLodShadow(state);
                            state.renderer = null;
                        }
                    }
                }
                else if (renderer.enabled)
                {
                    renderer.enabled = false;
                    NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, 0);
                    SetShadowDisabledByUs(state, true);
                    CountShadowWrite();
                }
                return;
            }
            if (!renderer.forceRenderingOff)
            {
                renderer.forceRenderingOff = true;
                NativeWriteTrace.Record(renderer, NativeWriteTrace.ForceRenderingOff, 1);
                CountShadowWrite();
            }
            // An external writer now exists for a renderer we disabled: hand enabled back, keep the force-off path.
            if (state.disabledByUs)
            {
                SetShadowDisabledByUs(state, false);
                if (!renderer.enabled)
                {
                    renderer.enabled = true;
                    NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, 1);
                    CountShadowWrite();
                }
            }
            return;
        }
        // Draw requests remove force-off before enabling (our own enabled=false, or an inherited PC-disabled
        // shadow LOD). No colour geometry is involved.
        // The group must be enabled again before this member can draw.
        if (state.lodGroup != null)
            ReleaseDisabledLod(state.lodGroup);
        if (renderer.forceRenderingOff)
        {
            renderer.forceRenderingOff = false;
            NativeWriteTrace.Record(renderer, NativeWriteTrace.ForceRenderingOff, 0);
            CountShadowWrite();
        }
        bool wasDisabledByUs = state.disabledByUs;
        if (wasDisabledByUs)
            SetShadowDisabledByUs(state, false);
        if ((wasDisabledByUs || !state.sibling) && !renderer.enabled)
        {
            renderer.enabled = true;
            NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, 1);
            CountShadowWrite();
        }
    }

    private void FinalizePreparedShadows()
    {
        var work = FinalizePreparedShadowSteps();
        while (work.MoveNext())
        { }
    }
    private System.Collections.IEnumerator FinalizePreparedShadowSteps()
    {
        // All membership/count changes precede this write cursor, including
        // dirty-owner reconciliation after a mutation during an earlier cursor.
        _shadowTopologyPreparing = false;
        _shadowFinalizing = true;
        if (_preparedShadowStates == null)
        {
            RequeueDisabledLods();
            _shadowFinalizing = false;
            StartDisabledLodCatchup();
            yield break;
        }
        foreach (var state in _preparedShadowStates)
        {
            // A sibling we disabled is known-eligible; never classify our own enabled=false as an external hide.
            if (state.sibling && state.renderer != null && !state.disabledByUs &&
                (state.handoffBaselineCaptured ? !state.handoffEligible : !state.renderer.enabled || state.renderer.forceRenderingOff))
            {
                InvalidateDisabledLodShadow(state);
                state.renderer = null;
            }
            WriteShadowLod(state);
            yield return null;
        }
        RequeueDisabledLods();
        _shadowFinalizing = false;
        StartDisabledLodCatchup();
    }
}
