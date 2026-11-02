using UnityEngine;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine
    {
        sealed partial class Slot
        {
            internal int sourceBoxCount;
            internal Matrix4x4 sourceView,sourceQueryVP,sourceRasterVP;
            internal Vector4 sourceDepthProjection;
            internal float sourceNear,sourceBias;
            internal bool opticMerged;
        }

        void CaptureSource(Slot slot)
        {
            var transform=camera.transform;slot.frame=Time.frameCount;slot.position=transform.position;slot.rotation=transform.rotation;
            slot.projection=camera.projectionMatrix;slot.flipY=depthMapping;
            slot.queryProjection=StableQueryProjection(slot.projection,camera.nonJitteredProjectionMatrix,width,height);
            slot.sourceView=camera.worldToCameraMatrix;slot.sourceQueryVP=CensusQueryMatrix(slot,slot.sourceView);
            slot.sourceRasterVP=GL.GetGPUProjectionMatrix(slot.projection,false)*slot.sourceView;
            slot.sourceNear=camera.nearClipPlane;slot.sourceBias=host.DepthBias.Value;slot.sourceBoxCount=entries.Count;
            SnapshotCoverage(slot);
        }
        void PrepareQuerySlot(Slot slot)
        {
            slot.token=++serial;slot.generation=generation;
            CaptureSource(slot);
        }
        // The packet carries four one-byte lanes per word after the four-word header; false when the lane lies outside the retained data.
        static bool TryPacketRaw(Slot slot,int index,out int raw)
        {
            raw=-1;if(slot==null||index<0||slot.data==null)return false;
            int local=4+index/4;if(local>=slot.data.Length)return false;
            raw=(byte)(slot.data[local]>>((index&3)*8));return true;
        }
    }
}
