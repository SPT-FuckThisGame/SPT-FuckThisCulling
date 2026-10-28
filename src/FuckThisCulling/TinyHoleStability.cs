using System;
using UnityEngine;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityDeltaCache
    {
        // Two bits per lane: approximate-hole claim seen, then contradicted by
        // visibility. Bit31 is unused by lanes and marks sparse reset membership.
        const uint TinyTouched=0x80000000u;
        int[] tinyTouchedWords;
        int tinyTouchedCount,tinyHeld;
        bool tinyHoleFiltering;
        internal int TinyHoleHeldVisible=>tinyHeld;
        internal void SetTinyHoleFiltering(bool enabled)
        {
            if(enabled==tinyHoleFiltering)return;
            ResetTinyHoleHistory(true);tinyHoleFiltering=enabled;
            if(enabled&&tinyTouchedWords==null)tinyTouchedWords=new int[previousWords.Length];
        }
        void ClearTinyHoleLane(int word,uint bit)
        {
            if(tinyTouchedWords==null)return;
            ref var metadata=ref wordMetadata[word];
            if((metadata.Tiny&(bit<<1))!=0)tinyHeld--;
            metadata.Tiny&=~(bit*3u);
        }
        internal void ResetTinyHoleHistory(bool revisit=true)
        {
            for(int n=0;n<tinyTouchedCount;n++)
            {
                int word=tinyTouchedWords[n];ref var metadata=ref wordMetadata[word];uint held=(metadata.Tiny>>1)&LaneMask;
                if(revisit&&held!=0)Force(word,held*3u);
                metadata.Tiny=0;
            }
            tinyTouchedCount=tinyHeld=0;
        }
        uint FilterTinyHoleWord(int word,uint current,uint raw)
        {
            ref var metadata=ref wordMetadata[word];
            uint eligible=metadata.Eligible&metadata.Kinds&LaneMask;
            if(eligible==0)return current;
            uint old=metadata.Tiny,next=old&StateMask;
            // Exact byte equality without cross-byte borrows: no history and no
            // eligible reason33/state1 byte means neither state nor history changes.
            uint diff=raw^0x85858585u;
            uint equal=~(((diff&0x7F7F7F7Fu)+0x7F7F7F7Fu)|diff|0x7F7F7F7Fu);
            if(next==0&&((equal>>7)&eligible)==0)return current;
            for(int lane=0;lane<4;lane++)
            {
                int shift=lane*8;uint bit=1u<<shift;if((eligible&bit)==0)continue;
                byte value=(byte)(raw>>shift);int state=value&3,reason=value>>2;
                uint history=(old>>shift)&3u;
                if(state==1&&reason==33)
                {
                    history|=1;
                    if((history&2)!=0)current&=~(bit*3u);
                }
                else if(state==0&&reason==0&&history!=0)history=2;
                else history=0; // Definite depth occlusion, guards and outside reset this policy.
                next=(next&~(bit*3u))|(history<<shift);
            }
            tinyHeld+=CountLanes((next>>1)&LaneMask)-CountLanes((old>>1)&LaneMask);
            if(next!=0&&(old&TinyTouched)==0){tinyTouchedWords[tinyTouchedCount++]=word;old|=TinyTouched;}
            metadata.Tiny=next|(old&TinyTouched);
            return current;
        }
    }

    internal sealed partial class VisibilityEngine
    {
        bool tinyViewValid;
        Vector3 tinyPosition;Quaternion tinyRotation;Matrix4x4 tinyProjection;
        internal long TinyHoleViewResets;
        internal int TinyHoleHeldVisible=>deltaCache?.TinyHoleHeldVisible??0;
        void PrepareTinyHoleStability(bool visibleDebug)
        {
            bool enabled=host.Mode==TestMode.D&&detailMode>=2&&!visibleDebug&&(host.StabilizeTinyHoles?.Value??true);
            deltaCache.SetTinyHoleFiltering(enabled);
            if(!enabled||retained==null){tinyViewValid=false;return;}
            bool valid=true;
            for(int i=0;i<16;i++)valid&=Finite(retained.queryProjection[i]);
            valid&=Finite(retained.position.x)&&Finite(retained.position.y)&&Finite(retained.position.z)
                &&Finite(retained.rotation.x)&&Finite(retained.rotation.y)&&Finite(retained.rotation.z)&&Finite(retained.rotation.w);
            if(!valid){deltaCache.ResetTinyHoleHistory();tinyViewValid=false;return;}
            bool changed=!tinyViewValid||(retained.position-tinyPosition).sqrMagnitude>.000025f||Quaternion.Angle(retained.rotation,tinyRotation)>.03f;
            if(!changed)for(int i=0;i<16;i++)if(Math.Abs(retained.queryProjection[i]-tinyProjection[i])>1e-5f){changed=true;break;}
            if(changed)
            {
                deltaCache.ResetTinyHoleHistory();if(tinyViewValid)TinyHoleViewResets++;
                tinyViewValid=true;tinyPosition=retained.position;tinyRotation=retained.rotation;tinyProjection=retained.queryProjection;
            }
        }
    }
}
