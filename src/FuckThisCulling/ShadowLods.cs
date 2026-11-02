using System.Collections.Generic;
using UnityEngine;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine
    {
        sealed partial class Entry
        {
            internal List<ShadowGroupState> shadowGroups;
            internal bool shadowPreservedSize;
        }

        sealed class ShadowGroupState
        {
            internal PcGeometryGate.ShadowLodGroup source;
            internal Transform parent;
            internal bool sibling, suppressed;
            internal int linked, visible, preservedSizes;
            internal ShadowLodState[] shadows;
        }

        sealed class ShadowLodState
        {
            internal Renderer renderer;
            internal DisabledLodGroup lodGroup;
            internal int drawGroups;
            internal bool suppressed, sibling;
            // We wrote enabled=false (no external enabled writer); undone only while it is still false.
            internal bool disabledByUs;
            internal bool handoffBaselineCaptured,handoffEligible;
        }

        float preservedShadowMinDiameter;
        Dictionary<MeshRenderer, List<ShadowGroupState>> shadowRendererGroups;
        Dictionary<MeshRenderer, ShadowLodState> siblingShadowProxies;
        Dictionary<Transform, ShadowGroupState> siblingShadowGroups;
        ShadowGroupState siblingRootShadowGroup;
        internal int SiblingShadowGroups, SiblingShadowProxies, SiblingShadowSuppressed, SiblingShadowDisabled;
        internal int ShadowLodGroups, ShadowLodsSuppressed;
        internal long ShadowLodWrites;
        bool shadowTopologyPreparing;
        List<ShadowLodState> preparedShadowStates;

        void CaptureShadowPolicy()
        {
            preservedShadowMinDiameter = (preparing||host.Mode == TestMode.D) ? host.PreservedShadowMinDiameter?.Value ?? 0f : 0f;
        }

        bool PreserveEntryShadows(Entry entry)
        {
            return host.KeepShadows.Value && PreservedShadowSize(entry);
        }

        bool PreservedShadowSize(Entry entry)
        {
            return PreservedBoundsSize(entry.rawBounds);
        }

        bool PreservedBoundsSize(Bounds bounds)
        {
            // NaN bounds fail open; threshold zero avoids even the magnitude work.
            return preservedShadowMinDiameter <= 0f ||
                !(bounds.extents.magnitude * 2f < preservedShadowMinDiameter);
        }

        void CollectSiblingShadowProxy(MeshRenderer renderer)
        {
            // Only the initial map walk adopts standalone proxies. Never adopt an
            // inherited hide or a PC renderer whose snapshot belongs to the gate.
            if ((!preparing&&host.Mode != TestMode.D) || shadowRendererGroups != null ||
                !renderer.enabled || !renderer.gameObject.activeInHierarchy || renderer.forceRenderingOff ||
                pc.Owned.Contains(renderer) ||
                pc.Proxies.Contains(renderer) || pc.ShadowLods.Contains(renderer)) return;
            int layer = 1 << renderer.gameObject.layer;
            if ((mask & layer) == 0 || (reservedLayerMask & layer) != 0 ||
                renderer.gameObject.scene.path.Replace('\\', '/').IndexOf("/Locations/", System.StringComparison.OrdinalIgnoreCase) < 0) return;
            if (siblingShadowProxies == null) siblingShadowProxies = new Dictionary<MeshRenderer, ShadowLodState>();
            if (!siblingShadowProxies.ContainsKey(renderer))
                siblingShadowProxies.Add(renderer, new ShadowLodState { renderer = renderer, sibling = true });
        }

        // Register after all raw bounds and inherited startup hides have been seeded.
        // Membership allocations occur only at registration; transitions touch linked
        // groups, never scan the registry or read native bounds.
        void InitializeShadowLods()
        {
            var work=PrepareShadowLods();while(work.MoveNext()) { }
        }
        System.Collections.IEnumerator PrepareShadowLods()
        {
            if (!preparing&&host.Mode != TestMode.D) yield break;
            ResetDisabledLodShadowStates();
            if(preparedShadowStates==null)preparedShadowStates=new List<ShadowLodState>();
            var shadows = new Dictionary<Renderer, ShadowLodState>();
            shadowRendererGroups = new Dictionary<MeshRenderer, List<ShadowGroupState>>();
            foreach (var source in pc.ShadowGroups)
            {
                if (source.Shadows.Count == 0) continue;
                var group = new ShadowGroupState { source = source };
                foreach (var renderer in source.Details)
                {
                    yield return null;
                    if (!(renderer is MeshRenderer mesh) || mesh == null) continue;
                    if (!shadowRendererGroups.TryGetValue(mesh, out var groups))
                        shadowRendererGroups.Add(mesh, groups = new List<ShadowGroupState>());
                    groups.Add(group);
                    if (!rendererIndex.TryGetValue(mesh, out int index)) continue;
                    var entry = entries[index];
                    if (entry.retired) continue;
                    entry.shadowGroups = groups;
                    group.linked++;
                    if (!entry.owned) group.visible++;
                    entry.shadowPreservedSize = PreservedShadowSize(entry);
                    if (entry.shadowPreservedSize) group.preservedSizes++;
                }
                group.shadows = new ShadowLodState[source.Shadows.Count];
                int shadowIndex = 0;
                group.suppressed = source.Suppressed = SuppressShadowGroup(group);
                foreach (var renderer in source.Shadows)
                {
                    if (!shadows.TryGetValue(renderer, out var state))
                    {
                        state = new ShadowLodState { renderer = renderer };
                        shadows.Add(renderer, state);
                    }
                    group.shadows[shadowIndex++] = state;
                    if (!group.suppressed) state.drawGroups++;
                    yield return null;
                }
                ShadowLodGroups++;
            }
            var siblingWork=PrepareSiblingShadowGroups();
            while(siblingWork.MoveNext())yield return null;
            // Resolve all memberships before writing, so a shared LOD never receives
            // a transient hide while another group still requires it to draw.
            foreach (var state in shadows.Values)
            {
                state.suppressed = state.drawGroups == 0;
                preparedShadowStates.Add(state);
                if (state.suppressed) ShadowLodsSuppressed++;
                WriteShadowLod(state);
                yield return null;
            }
        }

        bool SuppressShadowGroup(ShadowGroupState group)
        {
            return group.linked > 0 && group.visible == 0 &&
                (!host.KeepShadows.Value || group.preservedSizes == 0);
        }

        System.Collections.IEnumerator PrepareSiblingShadowGroups()
        {
            if (siblingShadowProxies == null) yield break;
            siblingShadowGroups = new Dictionary<Transform, ShadowGroupState>();
            var members = new Dictionary<Transform, List<ShadowLodState>>();
            List<ShadowLodState> roots = null;
            foreach (var pair in siblingShadowProxies)
            {
                var parent = pair.Key.transform.parent;
                if (parent == null)
                {
                    if (roots == null) roots = new List<ShadowLodState>();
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
                siblingShadowGroups.Add(pair.Key, group);
                foreach (var state in group.shadows) state.drawGroups = 1;
                yield return null;
            }
            if (roots != null)
            {
                siblingRootShadowGroup = new ShadowGroupState { sibling = true, shadows = roots.ToArray() };
                foreach (var state in siblingRootShadowGroup.shadows) state.drawGroups = 1;
            }
            // One registration-only pass; later/replacement entries join through
            // AttachShadowGroups and the same persistent renderer membership map.
            foreach (var entry in entries)
            {
                yield return null;
                if (entry.retired) continue;
                var group = SiblingShadowGroup(entry.parent);
                if (group == null) continue;
                var groups = ShadowMembership(entry.renderer);
                groups.Add(group);
                entry.shadowGroups = groups;
                entry.shadowPreservedSize = PreservedShadowSize(entry);
                group.linked++;
                if (!entry.owned) group.visible++;
                if (entry.shadowPreservedSize) group.preservedSizes++;
            }
            SiblingShadowGroups = siblingShadowGroups.Count + (siblingRootShadowGroup == null ? 0 : 1);
            SiblingShadowProxies = siblingShadowProxies.Count;
            foreach (var group in siblingShadowGroups.Values) RefreshShadowGroup(group);
            if (siblingRootShadowGroup != null) RefreshShadowGroup(siblingRootShadowGroup);
            if(preparedShadowStates==null)preparedShadowStates=new List<ShadowLodState>();
            foreach(var state in siblingShadowProxies.Values)preparedShadowStates.Add(state);
        }

        List<ShadowGroupState> ShadowMembership(MeshRenderer renderer)
        {
            if (!shadowRendererGroups.TryGetValue(renderer, out var groups))
                shadowRendererGroups.Add(renderer, groups = new List<ShadowGroupState>());
            return groups;
        }

        ShadowGroupState SiblingShadowGroup(Transform parent)
        {
            if (parent == null) return siblingRootShadowGroup;
            return siblingShadowGroups != null && siblingShadowGroups.TryGetValue(parent, out var group) ? group : null;
        }

        void AttachShadowGroups(Entry entry)
        {
            if (shadowRendererGroups == null) return;
            shadowRendererGroups.TryGetValue(entry.renderer, out var groups);
            // A renderer may return under a different parent after retirement.
            if (groups != null)
                for (int i = groups.Count - 1; i >= 0; i--)
                    if (groups[i].sibling && groups[i].parent != entry.parent) groups.RemoveAt(i);
            var sibling = SiblingShadowGroup(entry.parent);
            if (sibling != null)
            {
                if (groups == null) groups = ShadowMembership(entry.renderer);
                if (!groups.Contains(sibling)) groups.Add(sibling);
            }
            if (groups == null) return;
            entry.shadowGroups = groups;
            entry.shadowPreservedSize = PreservedShadowSize(entry);
            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                group.linked++;
                if (!entry.owned) group.visible++;
                if (entry.shadowPreservedSize) group.preservedSizes++;
                RefreshShadowGroup(group);
            }
            SyncAuditLane(entry);
        }

        void DetachShadowGroups(Entry entry)
        {
            var groups = entry.shadowGroups;
            if (groups == null) return;
            entry.shadowGroups = null;
            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                group.linked--;
                if (!entry.owned) group.visible--;
                if (entry.shadowPreservedSize) group.preservedSizes--;
                RefreshShadowGroup(group);
            }
            SyncAuditLane(entry);
        }

        void UpdateShadowBounds(int index, Bounds value, Bounds local, bool staticBatched)
        {
            var entry = entries[index];
            bool changed = preservedShadowMinDiameter > 0f &&
                PreservedShadowSize(entry) != PreservedBoundsSize(value);
            entry.rawBounds = value;
            entry.localBounds=local;entry.staticBatched=staticBatched;
            if (!changed) return;
            // A changed shadow policy cannot inherit proof from the previous
            // hide mode. Restore and revoke confirmation before any re-hide.
            if (entry.owned) InvalidateEntry(index);
            var groups = entry.shadowGroups;
            if (groups == null) return;
            bool preservedSize = PreservedShadowSize(entry);
            int delta = preservedSize == entry.shadowPreservedSize ? 0 : preservedSize ? 1 : -1;
            entry.shadowPreservedSize = preservedSize;
            if (delta == 0) return; // Restore may already have updated the counts.
            for (int i = 0; i < groups.Count; i++)
            {
                groups[i].preservedSizes += delta;
                RefreshShadowGroup(groups[i]);
            }
        }

        void ShadowOwnershipChanged(Entry entry, bool suppressed)
        {
            var groups = entry.shadowGroups;
            if (groups == null) return;
            Metrics?.Add(RuntimeMetrics.Counter.ShadowOwnershipTransitions);Metrics?.Add(RuntimeMetrics.Counter.ShadowOwnershipFanout,groups.Count);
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

        void RefreshShadowGroup(ShadowGroupState group)
        {
            bool hide = SuppressShadowGroup(group);
            SetShadowGroupSuppressed(group, hide);
        }

        void SetShadowGroupSuppressed(ShadowGroupState group, bool hide)
        {
            if (hide == group.suppressed) return;
            Metrics?.Add(RuntimeMetrics.Counter.ShadowGroupTransitions);Metrics?.Add(RuntimeMetrics.Counter.ShadowGroupFanout,group.shadows.Length);
            group.suppressed = hide;
            if (group.source != null) group.source.Suppressed = hide;
            for (int j = 0; j < group.shadows.Length; j++)
            {
                var state = group.shadows[j];
                state.drawGroups += hide ? -1 : 1;
                bool hideShadow = state.drawGroups == 0;
                if (hideShadow == state.suppressed) continue;
                Metrics?.Add(RuntimeMetrics.Counter.ShadowRendererTransitions);
                state.suppressed = hideShadow;
                if (state.sibling) SiblingShadowSuppressed += hideShadow ? 1 : -1;
                else ShadowLodsSuppressed += hideShadow ? 1 : -1;
                DisabledLodShadowChanged(state, hideShadow);
                WriteShadowLod(state);
            }
        }

        void RestoreSiblingShadowProxies()
        {
            // Normally entry restoration already flips every linked group.
            // Explicitly cover partial initialization/failure as these renderers
            // are deliberately absent from the PC gate's restoration snapshot.
            if (SiblingShadowSuppressed != 0 && siblingShadowGroups != null)
            {
                foreach (var group in siblingShadowGroups.Values) SetShadowGroupSuppressed(group, false);
                if (siblingRootShadowGroup != null) SetShadowGroupSuppressed(siblingRootShadowGroup, false);
            }
            // Group counters are reset by a membership rebuild and WriteShadowLod is inert while the topology
            // is preparing, so sweep our own disables directly: exactly once, and only if still disabled.
            if (SiblingShadowDisabled == 0 || siblingShadowProxies == null) return;
            foreach (var state in siblingShadowProxies.Values)
            {
                if (!state.disabledByUs) continue;
                if (state.lodGroup != null) ReleaseDisabledLod(state.lodGroup);
                SetShadowDisabledByUs(state, false);
                var renderer = state.renderer;
                if (renderer != null && !renderer.enabled)
                {
                    renderer.enabled = true;
                    CountShadowWrite();
                }
            }
        }

        void SetShadowDisabledByUs(ShadowLodState state, bool value)
        {
            if (state.disabledByUs == value) return;
            state.disabledByUs = value;
            if (state.sibling) SiblingShadowDisabled += value ? 1 : -1;
        }

        void CountShadowWrite()
        {
            ShadowLodWrites++; StateWrites++;
            Metrics?.Add(RuntimeMetrics.Counter.ShadowWrites);
        }

        void WriteShadowLod(ShadowLodState state)
        {
            if(shadowTopologyPreparing)return;
            var renderer = state.renderer;
            if (renderer == null) return;
            if (state.suppressed)
            {
                // Shadow-only renderers without another enabled writer leave Unity's cull scene via enabled=false
                // (forceRenderingOff keeps them registered and walked by every shadow cull); others keep force-off.
                if (pc != null && !pc.HasExternalEnabledWriter(renderer))
                {
                    if (state.disabledByUs)
                    {
                        // Someone else re-enabled it while suppressed: relinquish, never rewrite enabled=false.
                        if (renderer.enabled)
                        {
                            SetShadowDisabledByUs(state, false);
                            if (state.lodGroup != null) ReleaseDisabledLod(state.lodGroup);
                            if (state.sibling) { InvalidateDisabledLodShadow(state); state.renderer = null; }
                        }
                    }
                    else if (renderer.enabled)
                    {
                        renderer.enabled = false;
                        SetShadowDisabledByUs(state, true);
                        CountShadowWrite();
                    }
                    return;
                }
                if (!renderer.forceRenderingOff)
                {
                    renderer.forceRenderingOff = true;
                    CountShadowWrite();
                }
                // An external writer now exists for a renderer we disabled: hand enabled back, keep the force-off path.
                if (state.disabledByUs)
                {
                    SetShadowDisabledByUs(state, false);
                    if (!renderer.enabled) { renderer.enabled = true; CountShadowWrite(); }
                }
                return;
            }
            // Draw requests remove force-off before enabling (our own enabled=false, or an inherited PC-disabled
            // shadow LOD). No colour geometry is involved.
            // The group must be enabled again before this member can draw.
            if (state.lodGroup != null) ReleaseDisabledLod(state.lodGroup);
            if (renderer.forceRenderingOff)
            {
                renderer.forceRenderingOff = false;
                CountShadowWrite();
            }
            bool wasDisabledByUs = state.disabledByUs;
            if (wasDisabledByUs) SetShadowDisabledByUs(state, false);
            if ((wasDisabledByUs || !state.sibling) && !renderer.enabled)
            {
                renderer.enabled = true;
                CountShadowWrite();
            }
        }

        void FinalizePreparedShadows()
        {
            var work=FinalizePreparedShadowSteps();while(work.MoveNext()) { }
        }
        System.Collections.IEnumerator FinalizePreparedShadowSteps()
        {
            // All membership/count changes precede this write cursor, including
            // dirty-owner reconciliation after a mutation during an earlier cursor.
            shadowTopologyPreparing=false;shadowFinalizing=true;
            if(preparedShadowStates==null){RequeueDisabledLods();shadowFinalizing=false;StartDisabledLodCatchup();yield break;}
            foreach(var state in preparedShadowStates)
            {
                // A sibling we disabled is known-eligible; never classify our own enabled=false as an external hide.
                if(state.sibling&&state.renderer!=null&&!state.disabledByUs&&
                    (state.handoffBaselineCaptured?!state.handoffEligible:!state.renderer.enabled||state.renderer.forceRenderingOff))
                {
                    InvalidateDisabledLodShadow(state);
                    state.renderer=null;
                }
                WriteShadowLod(state);
                yield return null;
            }
            RequeueDisabledLods();
            shadowFinalizing=false;StartDisabledLodCatchup();
        }
    }
}
