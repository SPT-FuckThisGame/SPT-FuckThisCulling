using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine
    {
        static readonly int heldMaskId=Shader.PropertyToID("HeldMask"),heldMaskValidId=Shader.PropertyToID("HeldMaskValid"),heldGlimpseMaxAreaId=Shader.PropertyToID("HeldGlimpseMaxArea");
        uint[] heldBits;ComputeBuffer heldMask;
        int heldDirtyMin=int.MaxValue,heldDirtyMax=-1;
        float heldGlimpseArea;

        void EnsureHeldMask()
        {
            int wordCount=Math.Max(1,(boxes.Length+31)/32);
            if(heldBits==null||heldBits.Length<wordCount)
            {
                heldBits=new uint[wordCount];
                for(int i=0;i<entries.Count;i++)SyncHeldBit(i);
                heldDirtyMin=0;heldDirtyMax=heldBits.Length-1;
            }
            if(heldMask==null||heldMask.count<heldBits.Length)
            {
                var replacement=new ComputeBuffer(heldBits.Length,4);
                heldMask?.Release();heldMask=replacement;
                heldDirtyMin=0;heldDirtyMax=heldBits.Length-1;
            }
        }
        void SyncHeldBit(int index)
        {
            int word=index>>5;
            if(heldBits==null||word>=heldBits.Length)return;
            var e=entries[index];uint bit=1u<<(index&31),previous=heldBits[word];
            uint next=e.owned||e.desired?previous|bit:previous&~bit;
            if(previous==next)return;
            heldBits[word]=next;heldDirtyMin=Math.Min(heldDirtyMin,word);heldDirtyMax=Math.Max(heldDirtyMax,word);
        }
        void FlushHeldMask(CommandBuffer cb)
        {
            EnsureHeldMask();
            if(heldDirtyMax>=heldDirtyMin)
            {
                heldMask.SetData(heldBits,heldDirtyMin,heldDirtyMin,heldDirtyMax-heldDirtyMin+1);
                heldDirtyMin=int.MaxValue;heldDirtyMax=-1;
            }
            cb.SetComputeIntParam(shader,heldMaskValidId,host.Mode==TestMode.D?1:0);
            cb.SetComputeFloatParam(shader,heldGlimpseMaxAreaId,detailMode>=2?heldGlimpseArea:0);
        }
    }
}
