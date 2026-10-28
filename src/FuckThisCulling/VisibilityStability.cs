using System;
using System.Collections.Generic;
using UnityEngine;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine
    {
        sealed partial class Entry { internal int stabilityIndex=-1; }
        List<int> stableVisible=new List<int>();
        bool stabilityViewValid,stabilityEnabled;
        int stableViewSamples;
        float stabilityBias;int stabilityConfirmation;
        Vector3 stabilityPosition;Quaternion stabilityRotation;Matrix4x4 stabilityProjection;
        internal int StabilizedVisibleCount=>stableVisible?.Count??0;
        internal long StabilityLocks,StabilityResets;
        internal bool StationaryStabilityActive=>stabilityEnabled&&stableViewSamples>=Math.Max(1,host.RequiredConfirmation);

        void ClearVisibilityStability(int index)
        {
            var e=entries[index];if(e.stabilityIndex<0)return;
            int tail=stableVisible[stableVisible.Count-1];stableVisible[e.stabilityIndex]=tail;entries[tail].stabilityIndex=e.stabilityIndex;
            stableVisible.RemoveAt(stableVisible.Count-1);e.stabilityIndex=-1;
            deltaCache?.SetOcclusionIgnored(index,false);
        }
        void ResetVisibilityStability()
        {
            if(stabilityViewValid||StabilizedVisibleCount>0)StabilityResets++;
            while(StabilizedVisibleCount>0)ClearVisibilityStability(stableVisible[stableVisible.Count-1]);
            stabilityViewValid=stabilityEnabled=false;stableViewSamples=0;
        }
        void PrepareVisibilityStability(bool fresh,bool visibleDebug)
        {PrepareVisibilityStabilityCore(fresh,fresh,visibleDebug);}
        void PrepareVisibilityStabilityCore(bool inspectView,bool countSample,bool visibleDebug)
        {
            if(!(host.StabilizeVisibility?.Value??false)||host.Mode!=TestMode.D||visibleDebug||retained==null)
            {ResetVisibilityStability();return;}
            stabilityEnabled=true;
            if(!inspectView)return;
            if(!Finite(retained.position.x)||!Finite(retained.position.y)||!Finite(retained.position.z)||!Finite(retained.rotation.x)||!Finite(retained.rotation.y)||!Finite(retained.rotation.z)||!Finite(retained.rotation.w))
            {ResetVisibilityStability();return;}
            for(int i=0;i<16;i++)if(float.IsNaN(retained.queryProjection[i])||float.IsInfinity(retained.queryProjection[i]))
            {ResetVisibilityStability();return;}
            float bias=host.DepthBias?.Value??0;int confirmation=host.RequiredConfirmation;
            bool changed=!stabilityViewValid||(retained.position-stabilityPosition).sqrMagnitude>.0025f||Quaternion.Angle(retained.rotation,stabilityRotation)>.25f||bias!=stabilityBias||confirmation!=stabilityConfirmation;
            if(!changed)for(int i=0;i<16;i++)
                if(Math.Abs(retained.queryProjection[i]-stabilityProjection[i])>1e-5f){changed=true;break;}
            if(changed)
            {
                ResetVisibilityStability();stabilityEnabled=stabilityViewValid=true;
                stabilityPosition=retained.position;stabilityRotation=retained.rotation;stabilityProjection=retained.queryProjection;
                stabilityBias=bias;stabilityConfirmation=confirmation;
            }
            if(countSample&&stableViewSamples<int.MaxValue)stableViewSamples++;
        }
        void ObserveVisibilityInstability(int index,byte previous,byte current)
        {
            var e=entries[index];
            if(!StationaryStabilityActive||e.dynamic||e.retired||e.stabilityIndex>=0||previous!=1||current!=0)return;
            // An unchanged view has just disproved a prior occlusion claim.
            // Restore immediately and keep this uncertain boundary visible for
            // this view, rather than repeatedly hide/reveal it through AA phases.
            if(stableVisible==null)stableVisible=new List<int>();
            e.stabilityIndex=stableVisible.Count;stableVisible.Add(index);StabilityLocks++;
            deltaCache.SetOcclusionIgnored(index,true);
        }
    }
}
