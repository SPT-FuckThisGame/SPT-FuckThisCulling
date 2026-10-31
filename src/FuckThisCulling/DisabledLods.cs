using System;
using System.Collections.Generic;
using UnityEngine;

namespace FuckThisCulling
{
    // Experimental (opt-in, captured when Hi-Z starts). While every renderer of an enabled LODGroup is fully hidden
    // (enabled=false or forceRenderingOff; never ShadowsOnly), LODGroup.enabled=false removes the group from Unity's
    // LODGroupManager so CalculateLODMasks no longer visits it. Disabling clears every member's LOD registration and a
    // disabled group draws every level of any drawable member, so the group is re-enabled BEFORE any member can draw
    // (colour or shadow) on every exit path. Groups owned by Perfect Culling static cells are never touched.
    internal sealed partial class VisibilityEngine
    {
        sealed class DisabledLodGroup
        {
            internal LODGroup group;
            // Cached at discovery: skips the native .gameObject getter on every audit/apply visit.
            internal GameObject go;
            // Time.realtimeSinceStartup of the last successful GetLODs membership validation (apply or cursor).
            internal float membershipValidatedAt=float.NegativeInfinity;
            internal int[] members=Array.Empty<int>();
            internal ShadowLodState[] shadowMembers=Array.Empty<ShadowLodState>();
            internal int hidden,shadowHidden,activeIndex=-1;
            internal bool disabled,ineligible,queued;
        }
        sealed partial class Entry
        {
            internal DisabledLodGroup lodGroup;
            internal bool lodResolved;
        }
        bool disableLods;
        // Toggles walk cached renderers and may wait on transform jobs, so new disables are budgeted; releases are not.
        // Audit visits and membership checks are deliberately small: both run every frame inside the hide-apply timer, and
        // membership (GetLODs allocates) is additionally re-validated on apply only when the last validation is stale.
        const int DisabledLodGroupsPerFrame=128,DisabledLodAuditGroupsPerFrame=32,DisabledLodMembershipChecksPerFrame=2;
        const float DisabledLodMembershipRevalidateSeconds=5f;
        readonly List<DisabledLodGroup> disabledLodActive=new List<DisabledLodGroup>();
        readonly List<DisabledLodGroup> disabledLodQueue=new List<DisabledLodGroup>();
        readonly Dictionary<LODGroup,DisabledLodGroup> lodGroups=new Dictionary<LODGroup,DisabledLodGroup>();
        readonly HashSet<Renderer> disabledLodRenderers=new HashSet<Renderer>();
        readonly List<int> disabledLodMembers=new List<int>();
        readonly List<ShadowLodState> disabledLodShadowMembers=new List<ShadowLodState>();
        Dictionary<Renderer,ShadowLodState> disabledLodShadowStates;
        int disabledLodQueueHead,disabledLodBudgetFrame=-1,disabledLodAttempts;
        int disabledLodAuditCursor,disabledLodMembershipCursor;
        internal int DisabledLodGroups,LodGroupsTracked,LodGroupsIneligible;
        // Releases counts every group release (write, relinquish or destroyed drop); Relinquished is the subset that found the group already enabled.
        internal long DisabledLodApplies,DisabledLodReleases,DisabledLodAuditReleases,DisabledLodRelinquished;
        internal string DisabledLodStatus=>disableLods?" disabledLods="+DisabledLodGroups+"/"+LodGroupsTracked+" ineligible="+LodGroupsIneligible:"";

        void InvalidateDisabledLod(DisabledLodGroup g)
        {
            ReleaseDisabledLod(g);
            if(g.ineligible)return;
            g.ineligible=true;LodGroupsIneligible++;
        }
        ShadowLodState DisabledLodShadowState(Renderer r)
        {
            if(!disableLods||r==null)return null;
            if(disabledLodShadowStates==null)
            {
                if(shadowRendererGroups==null&&siblingShadowProxies==null&&preparedShadowStates==null)return null;
                disabledLodShadowStates=new Dictionary<Renderer,ShadowLodState>();
                if(siblingShadowProxies!=null)
                    foreach(var state in siblingShadowProxies.Values)
                        if(state.renderer!=null)disabledLodShadowStates[state.renderer]=state;
                if(preparedShadowStates!=null)
                    foreach(var state in preparedShadowStates)
                        if(state.renderer!=null)disabledLodShadowStates[state.renderer]=state;
                if(shadowRendererGroups!=null)
                    foreach(var groups in shadowRendererGroups.Values)
                        foreach(var group in groups)
                            if(group.shadows!=null)
                                foreach(var state in group.shadows)
                                    if(state.renderer!=null)disabledLodShadowStates[state.renderer]=state;
            }
            return disabledLodShadowStates.TryGetValue(r,out var result)?result:null;
        }
        // The state is being retired/replaced: its group must draw-release before the proxy can change.
        void InvalidateDisabledLodShadow(ShadowLodState state)
        {
            if(!disableLods)return;
            if(state.lodGroup!=null)InvalidateDisabledLod(state.lodGroup);
            state.lodGroup=null;
        }
        void ResetDisabledLodShadowStates()
        {
            if(!disableLods)return;
            foreach(var g in lodGroups.Values)
            {
                if(g.shadowMembers.Length==0)continue;
                InvalidateDisabledLod(g);
                foreach(var state in g.shadowMembers)
                    if(state.lodGroup==g)state.lodGroup=null;
            }
            disabledLodShadowStates=null;
        }
        // Must run before WriteShadowLod: an un-suppressed member may draw immediately.
        void DisabledLodShadowChanged(ShadowLodState state,bool suppressed)
        {
            if(!disableLods)return;
            var g=state.lodGroup;
            if(g==null||g.ineligible)return;
            g.shadowHidden+=suppressed?1:-1;
            if(!suppressed){ReleaseDisabledLod(g);return;}
            if(g.hidden==g.members.Length&&g.shadowHidden==g.shadowMembers.Length&&!g.disabled&&!g.queued)
            {g.queued=true;disabledLodQueue.Add(g);}
        }
        void RequeueDisabledLods()
        {
            if(!disableLods)return;
            foreach(var g in lodGroups.Values)
                if(!g.ineligible&&!g.disabled&&!g.queued&&g.hidden==g.members.Length&&g.shadowHidden==g.shadowMembers.Length)
                {g.queued=true;disabledLodQueue.Add(g);}
        }
        // Called on every owned transition. owned=false precedes any renderer flag write of the Restore path.
        void DisabledLodOwned(int index,bool owned)
        {
            if(!disableLods)return;
            var e=entries[index];
            try
            {
                if(owned&&!e.lodResolved)
                {
                    e.lodResolved=true;
                    var r=e.renderer;if(r==null)return;
                    var group=r.GetComponentInParent<LODGroup>(true);if(group==null)return;
                    if(!lodGroups.TryGetValue(group,out var g))
                    {
                        g=new DisabledLodGroup{group=group,go=group.gameObject};
                        lodGroups.Add(group,g);LodGroupsTracked++;
                        e.lodGroup=g;
                        // A Perfect Culling cell group is a separate ownership boundary.
                        if(pc!=null&&pc.IsPcLodGroup(group)){InvalidateDisabledLod(g);return;}
                        if(disabledLodShadowStates==null)DisabledLodShadowState(r);
                        disabledLodRenderers.Clear();disabledLodMembers.Clear();disabledLodShadowMembers.Clear();
                        var levels=group.GetLODs();
                        bool eligible=true,containsSelf=false;
                        for(int level=0;level<levels.Length;level++)
                        {
                            var renderers=levels[level].renderers;
                            if(renderers==null)continue;
                            for(int member=0;member<renderers.Length;member++)
                            {
                                var renderer=renderers[member];
                                if(renderer==null||!disabledLodRenderers.Add(renderer))continue;
                                if(renderer==r)containsSelf=true;
                                if(!(renderer is MeshRenderer mesh)||!rendererIndex.TryGetValue(mesh,out int memberIndex))
                                {
                                    var shadow=DisabledLodShadowState(renderer);
                                    if(shadow==null||shadow.renderer==null){eligible=false;continue;}
                                    disabledLodShadowMembers.Add(shadow);
                                    // A proxy must release its only group before it can draw.
                                    if(shadow.lodGroup!=null&&shadow.lodGroup!=g)
                                    {InvalidateDisabledLod(shadow.lodGroup);eligible=false;continue;}
                                    shadow.lodGroup=g;
                                    if(shadow.suppressed)g.shadowHidden++;
                                    continue;
                                }
                                disabledLodMembers.Add(memberIndex);
                                var entry=entries[memberIndex];
                                // One entry cannot safely release two independently disabled groups.
                                if(entry.lodGroup!=null&&entry.lodGroup!=g)
                                {InvalidateDisabledLod(entry.lodGroup);eligible=false;continue;}
                                entry.lodGroup=g;entry.lodResolved=true;
                                if(entry.owned&&memberIndex!=index)g.hidden++;
                            }
                        }
                        g.members=disabledLodMembers.ToArray();
                        g.shadowMembers=disabledLodShadowMembers.ToArray();
                        if(!eligible||!containsSelf)InvalidateDisabledLod(g);
                    }
                    else
                    {
                        e.lodGroup=g;
                        if(!g.ineligible)
                        {
                            bool containsSelf=false;
                            for(int member=0;member<g.members.Length;member++)if(g.members[member]==index){containsSelf=true;break;}
                            if(!containsSelf)InvalidateDisabledLod(g);
                        }
                    }
                }
                var state=e.lodGroup;if(state==null)return;
                if(!owned)
                {
                    ReleaseDisabledLod(state);
                    if(!state.ineligible)state.hidden--;
                    return;
                }
                if(state.ineligible)return;
                state.hidden++;
                if(state.hidden==state.members.Length&&state.shadowHidden==state.shadowMembers.Length&&!state.disabled&&!state.queued)
                {state.queued=true;disabledLodQueue.Add(state);}
            }
            catch
            {
                if(e.lodGroup!=null)InvalidateDisabledLod(e.lodGroup);
            }
            finally{disabledLodRenderers.Clear();disabledLodMembers.Clear();disabledLodShadowMembers.Clear();}
        }
        // Immediate and unbudgeted. Never writes enabled=false over (or true onto) a state someone else changed.
        void ReleaseDisabledLod(DisabledLodGroup g)
        {
            if(!disableLods||!g.disabled)return;
            g.disabled=false;
            int index=g.activeIndex,last=disabledLodActive.Count-1;
            var moved=disabledLodActive[last];disabledLodActive[index]=moved;moved.activeIndex=index;
            disabledLodActive.RemoveAt(last);g.activeIndex=-1;
            if(disabledLodAuditCursor>=disabledLodActive.Count)disabledLodAuditCursor=0;
            DisabledLodGroups=disabledLodActive.Count;
            DisabledLodReleases++;Metrics?.Add(RuntimeMetrics.Counter.DisabledLodReleased);
            var group=g.group;
            try
            {
                if(group==null)return; // Destroyed with its scene: nothing left to restore.
                if(group.enabled)
                {
                    // Someone else enabled it: relinquish, no write.
                    DisabledLodRelinquished++;Metrics?.Add(RuntimeMetrics.Counter.DisabledLodRelinquished);
                    return;
                }
                group.enabled=true;
            }
            catch{if(!g.ineligible){g.ineligible=true;LodGroupsIneligible++;}}
        }
        bool DisabledLodMemberHidden(Entry e)
        {
            var r=e.renderer;
            // ShadowsOnly-hidden members still cast shadows at every level while the group is disabled.
            return e.owned&&r!=null&&(!r.enabled||r.forceRenderingOff);
        }
        bool DisabledLodShadowMemberHidden(ShadowLodState state)
        {
            var r=state.renderer;
            return state.suppressed&&r!=null&&(!r.enabled||r.forceRenderingOff);
        }
        bool DisabledLodMembersHidden(DisabledLodGroup g)
        {
            for(int member=0;member<g.members.Length;member++)
            {
                int index=g.members[member];
                if(index>=entries.Count)return false;
                var e=entries[index];
                if(!DisabledLodMemberHidden(e)||!rendererIndex.TryGetValue(e.renderer,out int current)||current!=index)return false;
            }
            for(int member=0;member<g.shadowMembers.Length;member++)
                if(!DisabledLodShadowMemberHidden(g.shadowMembers[member]))return false;
            return true;
        }
        // The group's current LOD renderer set must be exactly the tracked membership.
        bool ValidateDisabledLodMembers(DisabledLodGroup g)
        {
            disabledLodRenderers.Clear();
            try
            {
                int total=g.members.Length+g.shadowMembers.Length;
                var levels=g.group.GetLODs();
                for(int level=0;level<levels.Length;level++)
                {
                    var renderers=levels[level].renderers;if(renderers==null)continue;
                    for(int member=0;member<renderers.Length;member++)
                    {
                        var renderer=renderers[member];if(renderer==null||disabledLodRenderers.Contains(renderer))continue;
                        if(disabledLodRenderers.Count==total)return false;
                        disabledLodRenderers.Add(renderer);
                    }
                }
                if(disabledLodRenderers.Count!=total)return false;
                for(int member=0;member<g.members.Length;member++)
                {
                    int index=g.members[member];
                    if(index>=entries.Count)return false;
                    var e=entries[index];var r=e.renderer;
                    if(r==null||e.lodGroup!=g||!disabledLodRenderers.Contains(r)||!rendererIndex.TryGetValue(r,out int current)||current!=index)return false;
                }
                for(int member=0;member<g.shadowMembers.Length;member++)
                {
                    var state=g.shadowMembers[member];var r=state.renderer;
                    if(r==null||state.lodGroup!=g||!disabledLodRenderers.Contains(r)||DisabledLodShadowState(r)!=state)return false;
                }
                return true;
            }
            finally{disabledLodRenderers.Clear();}
        }
        // Round-robin over active groups. Swap removal in Release leaves the next unchecked group at the cursor.
        void AuditDisabledLods()
        {
            int count=Math.Min(DisabledLodAuditGroupsPerFrame,disabledLodActive.Count);
            for(int visited=0;visited<count&&disabledLodActive.Count>0;visited++)
            {
                if(disabledLodAuditCursor>=disabledLodActive.Count)disabledLodAuditCursor=0;
                var g=disabledLodActive[disabledLodAuditCursor];
                bool release=false,invalidate=false;
                try
                {
                    // Managed counters first; the natives (enabled, activeInHierarchy, per-member flags) only when those agree.
                    // group.enabled==true: externally re-enabled, so release relinquishes without a write.
                    release=g.ineligible||g.hidden!=g.members.Length||g.shadowHidden!=g.shadowMembers.Length||
                        g.group==null||g.group.enabled||!g.go.activeInHierarchy||!DisabledLodMembersHidden(g);
                }
                catch{release=invalidate=true;}
                if(release)
                {
                    if(invalidate)InvalidateDisabledLod(g);else ReleaseDisabledLod(g);
                    DisabledLodAuditReleases++;
                    Metrics?.Add(RuntimeMetrics.Counter.DisabledLodAuditReleased);
                }
                else if(++disabledLodAuditCursor>=disabledLodActive.Count)disabledLodAuditCursor=0;
            }
            // GetLODs allocates, so membership is revalidated on its own slower cursor covering every active group.
            int checks=Math.Min(DisabledLodMembershipChecksPerFrame,disabledLodActive.Count);
            float now=checks>0?Time.realtimeSinceStartup:0f;
            for(int visited=0;visited<checks&&disabledLodActive.Count>0;visited++)
            {
                if(disabledLodMembershipCursor>=disabledLodActive.Count)disabledLodMembershipCursor=0;
                var g=disabledLodActive[disabledLodMembershipCursor];
                bool valid;
                try{valid=g.group!=null&&ValidateDisabledLodMembers(g);}catch{valid=false;}
                if(valid){g.membershipValidatedAt=now;if(++disabledLodMembershipCursor>=disabledLodActive.Count)disabledLodMembershipCursor=0;continue;}
                InvalidateDisabledLod(g);
                DisabledLodAuditReleases++;
                Metrics?.Add(RuntimeMetrics.Counter.DisabledLodAuditReleased);
            }
        }
        void ApplyDisabledLods()
        {
            if(!disableLods||EffectiveDebugVisible||holdNewOcclusion||Frozen||disposed||invalid)return;
            if(disabledLodBudgetFrame!=Time.frameCount)
            {disabledLodBudgetFrame=Time.frameCount;disabledLodAttempts=0;AuditDisabledLods();}
            float now=disabledLodQueueHead<disabledLodQueue.Count?Time.realtimeSinceStartup:0f;
            while(disabledLodQueueHead<disabledLodQueue.Count&&disabledLodAttempts<DisabledLodGroupsPerFrame)
            {
                var g=disabledLodQueue[disabledLodQueueHead++];g.queued=false;disabledLodAttempts++;
                try
                {
                    if(g.ineligible||g.disabled||g.hidden!=g.members.Length||g.shadowHidden!=g.shadowMembers.Length||
                        g.group==null||!g.group.enabled||!g.go.activeInHierarchy)continue;
                    if(pc!=null&&pc.IsPcLodGroup(g.group)){InvalidateDisabledLod(g);continue;}
                    if(!DisabledLodMembersHidden(g))continue;
                    // GetLODs allocates: a group validated within the last few seconds (apply or cursor) is not re-walked.
                    if(now-g.membershipValidatedAt>DisabledLodMembershipRevalidateSeconds)
                    {
                        if(!ValidateDisabledLodMembers(g)){InvalidateDisabledLod(g);continue;}
                        g.membershipValidatedAt=now;
                    }
                    // Journal before entering Unity so even a partially failing setter is released.
                    g.disabled=true;g.activeIndex=disabledLodActive.Count;disabledLodActive.Add(g);DisabledLodGroups=disabledLodActive.Count;
                    g.group.enabled=false;
                    DisabledLodApplies++;Metrics?.Add(RuntimeMetrics.Counter.DisabledLodApplied);
                }
                catch{InvalidateDisabledLod(g);}
            }
            if(disabledLodQueueHead==disabledLodQueue.Count){disabledLodQueue.Clear();disabledLodQueueHead=0;}
            else if(disabledLodQueueHead>=1024&&disabledLodQueueHead*2>=disabledLodQueue.Count)
            {disabledLodQueue.RemoveRange(0,disabledLodQueueHead);disabledLodQueueHead=0;}
        }
        void ReleaseAllDisabledLods()
        {
            if(!disableLods)return;
            while(disabledLodActive.Count>0)ReleaseDisabledLod(disabledLodActive[disabledLodActive.Count-1]);
            for(int i=disabledLodQueueHead;i<disabledLodQueue.Count;i++)disabledLodQueue[i].queued=false;
            disabledLodQueue.Clear();disabledLodQueueHead=0;
        }
        void DetachDisabledLod(Entry e)
        {
            if(!disableLods)return;
            if(e.lodGroup!=null)InvalidateDisabledLod(e.lodGroup);
            e.lodGroup=null;e.lodResolved=false;
        }
    }
}
