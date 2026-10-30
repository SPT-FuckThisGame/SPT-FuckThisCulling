using System;
using System.Collections.Generic;

namespace FuckThisCulling.UnitTests
{
    // Scalar policy model: each lane owns its own state; no packed production helpers.
    internal sealed class DeltaCacheReference
    {
        sealed class Lane
        {
            internal bool Eligible,Owned,Ignored,Forced,Action;
            internal byte Kind,State,Tiny;
            internal int Counted=-1;
        }
        internal readonly record struct Change(int Index,byte Previous,byte Current);
        readonly Lane[] lanes;readonly bool[] initialized;
        readonly bool actionFiltering,tinyFiltering;
        internal readonly List<Change> Changes=new List<Change>();
        internal readonly int[] FrustumCounts=new int[3];
        internal int RawChangedCount;
        internal DeltaCacheReference(int count,bool actions,bool tiny=false)
        {
            lanes=new Lane[count];for(int i=0;i<count;i++)lanes[i]=new Lane();
            initialized=new bool[(count+3)/4];actionFiltering=actions;tinyFiltering=tiny;
        }
        internal void Configure(int index,byte kind,bool eligible)
        {
            if(kind>=3)eligible=false;
            var lane=lanes[index];
            if(lane.Eligible==eligible&&(!eligible||lane.Kind==kind))return;
            lane.Tiny=0;lane.Counted=-1;lane.Eligible=eligible;lane.Kind=kind;lane.Forced=true;
        }
        internal void SetOwned(int index,bool owned)
        {
            var lane=lanes[index];if(lane.Owned==owned)return;
            lane.Owned=owned;if(initialized[index/4]&&lane.State==3)lane.Forced=true;
        }
        internal void SetOcclusionIgnored(int index,bool ignored)
        {
            var lane=lanes[index];if(lane.Ignored==ignored)return;
            lane.Ignored=ignored;lane.Forced=true;
        }
        internal void Invalidate(int index)
        {var lane=lanes[index];lane.Tiny=0;lane.Counted=-1;lane.Forced=true;}
        internal void Reset()
        {
            Array.Clear(initialized);
            foreach(var lane in lanes){lane.Forced=lane.Action=lane.Ignored=false;lane.Counted=-1;lane.Tiny=0;}
        }
        internal void PrimeOutside()
        {
            Array.Fill(initialized,true);
            foreach(var lane in lanes){lane.State=3;lane.Action=lane.Owned;lane.Forced=lane.Ignored=false;lane.Counted=-1;lane.Tiny=0;}
        }
        internal byte GetRawState(int index)=>initialized[index/4]?lanes[index].State:(byte)255;
        internal void Consume(byte[] raw,IReadOnlyList<int> scope)
        {
            Changes.Clear();RawChangedCount=0;
            foreach(int word in scope)
            {
                bool seen=initialized[word];
                for(int i=word*4;i<Math.Min(lanes.Length,word*4+4);i++)
                {
                    var lane=lanes[i];int state=raw[i]%4,reason=raw[i]/4;
                    byte effective=(byte)(lane.Ignored&&state!=3&&state<2?0:state);
                    if(tinyFiltering&&lane.Eligible&&lane.Kind==0)
                    {
                        if(state==1&&reason==33){lane.Tiny|=1;if(lane.Tiny>=2)effective=0;}
                        else if(state==0&&reason==0&&lane.Tiny!=0)lane.Tiny=2;
                        else lane.Tiny=0;
                    }
                    bool action=effective==1||(effective==3&&lane.Owned);
                    bool rawChanged=!seen||effective!=lane.State||lane.Forced;
                    if(rawChanged&&(!actionFiltering||lane.Eligible))RawChangedCount++;
                    bool emit=actionFiltering?lane.Eligible&&(!seen||lane.Forced||action!=lane.Action):rawChanged;
                    if(emit)Changes.Add(new Change(i,seen&&!lane.Forced?lane.State:(byte)255,effective));
                    lane.State=effective;lane.Action=action;lane.Forced=false;
                    lane.Counted=lane.Eligible&&effective!=3?lane.Kind:-1;
                }
                initialized[word]=true;
            }
            Array.Clear(FrustumCounts);
            foreach(var lane in lanes)if(lane.Counted>=0)FrustumCounts[lane.Counted]++;
        }
    }
}
