using System;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityDeltaCache
    {
        // Two bits per lane: approximate-hole claim seen, then contradicted by
        // visibility. Bit31 is unused by lanes and marks sparse reset membership.
        const uint TinyTouched=0x80000000u;
        int[] tinyTouchedWords;
        // Lanes whose reason-33 claim was contradicted; the engine publishes this as TinyHoleHeldVisible.
        internal int tinyHeld;
        int tinyTouchedCount;
        bool tinyHoleFiltering;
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
                else if(state==0&&VisibleReason.IsVisible(reason)&&history!=0)history=2;
                else history=0; // Definite depth occlusion, guards and outside reset this policy.
                next=(next&~(bit*3u))|(history<<shift);
            }
            tinyHeld+=CountLanes((next>>1)&LaneMask)-CountLanes((old>>1)&LaneMask);
            if(next!=0&&(old&TinyTouched)==0){tinyTouchedWords[tinyTouchedCount++]=word;old|=TinyTouched;}
            metadata.Tiny=next|(old&TinyTouched);
            return current;
        }
    }
}
