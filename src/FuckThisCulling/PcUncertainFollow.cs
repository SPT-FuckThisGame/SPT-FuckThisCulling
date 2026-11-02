using System.Collections.Generic;
using UnityEngine.Rendering;

namespace FuckThisCulling
{
    // Hi-Z-uncertain PC details follow PC live desired visibility instead of staying drawn until the next proof.
    // visible -> immediate reveal (unchanged); occluded -> ordinary confirmed hide, adopting an existing follower hide;
    // uncertain/outside while unowned -> PcGeometryGate follower (hidden only while completed desired decode is ready and
    // any bake group's completed desired decode hides it). The cache's follow lanes only add these unowned transitions
    // to ChangedIndices.
    internal sealed partial class VisibilityEngine
    {
        sealed partial class Entry { internal bool pcFollow,pcFollowQueued; }

        // New follows registered per consume; overflow lanes stay drawn until a later consume registers them from the
        // overflow queue below. The queue holds each follow lane at most once, so it is bounded by the lane population
        // and no lane is ever dropped while it remains uncertain/outside.
        const int PcFollowPerConsume=256;
        // Fixture-injectable per-consume limit; 0 keeps PcFollowPerConsume (reflection-built engines skip field initializers).
        internal int pcFollowPerConsumeOverride=0;
        int pcFollowBudget;
        // Lazily created: reflection-built engines skip field initializers.
        List<int> pcFollowOverflow;

        void SyncPcFollow(int index)
        {
            if(deltaCache==null)return;
            var e=entries[index];
            // Dynamic/late registrations, proxies, shadow-only casters and externally enabled renderers keep the old behaviour.
            bool follow=pc!=null&&PcFollowEligible(e);
            e.pcFollow=follow;deltaCache.SetFollow(index,follow);
            if(follow)pc.FollowRequested=true;
        }

        bool PcFollowEligible(Entry e)=>e.pc&&!e.proxy&&!e.dynamic&&!e.retired&&e.renderer!=null&&pc.CanDisable(e.renderer);

        void PcFollowBeginConsume(bool debugVisible)
        {
            pcFollowBudget=pcFollowPerConsumeOverride>0?pcFollowPerConsumeOverride:PcFollowPerConsume;
            var queue=pcFollowOverflow;
            if(queue==null||queue.Count==0)return;
            while(queue.Count>0&&pcFollowBudget>0)
            {
                int index=queue[queue.Count-1];queue.RemoveAt(queue.Count-1);
                if(index>=entries.Count)continue;
                var e=entries[index];e.pcFollowQueued=false;
                byte state=deltaCache.GetRawState(index);
                if(debugVisible||!e.pcFollow||boxes[index].valid!=1||(state!=2&&state!=3))continue;
                PcFollowTransition(index,e,state);
            }
        }

        void PcFollowTransition(int index,Entry e,byte state)
        {
            var r=e.renderer;
            if(r==null||pc==null)return;
            if(state==1)
            {
                // A follower-hidden detail is already hidden: adopt that hide (no new hide, no reveal-rehide);
                // a drawn one leaves the follow and takes the ordinary confirmed-hide path.
                if(!e.owned)
                {
                    pc.ClaimFollowers=true;
                    try{SeedStartupVisibility(index);}
                    finally{pc.ClaimFollowers=false;}
                }
                pc.EndUncertain(r);
                return;
            }
            if(state==0){pc.EndUncertain(r);return;}
            // Held outside (state 3) stays held; an owned state-2 entry is restored first and followed right after.
            if(e.owned)return;
            // Promotion/retirement/proxy changes since the lane was configured end eligibility immediately.
            if(!PcFollowEligible(e))return;
            // PreserveShadows keeps hidden casters' shadows; the follower's enabled=false would drop them.
            if(PreserveEntryShadows(e)&&r.shadowCastingMode!=ShadowCastingMode.Off)return;
            if(pcFollowBudget<=0)
            {
                if(!e.pcFollowQueued)
                {
                    e.pcFollowQueued=true;
                    if(pcFollowOverflow==null)pcFollowOverflow=new List<int>();
                    pcFollowOverflow.Add(index);pc.FollowDeferred++;
                }
                return;
            }
            pcFollowBudget--;
            pc.FollowUncertain(r);
        }

        void PcFollowAfterRestore(int index)
        {
            if(pc==null||index<0||index>=entries.Count)return;
            var e=entries[index];
            if(!e.pcFollow||e.owned)return;
            // Raw 3 is reachable only after a behind-hide reveal (ordinary restores never leave a lane in state 3).
            byte state=deltaCache.GetRawState(index);
            if(state==2||state==3)PcFollowTransition(index,e,state);
        }
    }
}
