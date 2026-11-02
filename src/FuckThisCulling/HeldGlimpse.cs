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

        // Two bits per lane (shader LaneHeld/LaneHidden): word index>>4, shift 2*(index&15). Bit 0 = held (engine-owned non-behind hide or desired: held-glimpse, tiny-hole and decal policies).
        // Bit 1 = hidden (engine-owned hide of any kind, behind hides included, or held hidden by the PC gate's own write, Entry.lodGateHidden; never merely desired): Hi-Z actor pixels never reveal such a lane.
        void EnsureHeldMask()
        {
            int wordCount=Math.Max(1,(boxes.Length+15)/16);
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
            int word=index>>4;
            if(heldBits==null||word>=heldBits.Length)return;
            var e=entries[index];int shift=(index&15)*2;uint previous=heldBits[word];
            // A behind hide has no occlusion proof, so it never counts as held (previously proven); it is still hidden, so actor pixels cannot reveal it either.
            // lodGateHidden is maintained by the gate hooks (DisabledLods.cs) regardless of DisableHiddenLodGroups; every change there calls SyncHeldBit.
            uint pair=(e.owned&&!e.behindHide||e.desired?1u:0u)|(e.owned||e.lodGateHidden?2u:0u);
            uint next=(previous&~(3u<<shift))|(pair<<shift);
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
