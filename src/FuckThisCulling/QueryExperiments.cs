using UnityEngine;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine
    {
        int compactWords,dirtyMaskWords,changeKernel,lastDecodedToken=-1;
        UnityEngine.ComputeBuffer previousVisibility;
        int lastSubmissionFrame=-1;
        bool decalPolicyObserved;
        float decalVisibleSharePercent,decalMinimumDistanceMetres;
        static readonly int decalVisibleSharePercentId=Shader.PropertyToID("DecalVisibleSharePercent"),decalMinimumDistanceMetresId=Shader.PropertyToID("DecalMinimumDistanceMetres");
        static readonly int nearZoneDistanceId=Shader.PropertyToID("NearZoneDistance"),nearZoneVPId=Shader.PropertyToID("NearZoneVP"),nearZoneBandId=Shader.PropertyToID("NearZoneBand");
        internal long GpuMaskQueries;
        internal bool SubmittedThisFrame=>lastSubmissionFrame==Time.frameCount;
        internal int ScanPath,ScanForcedWords;
        internal int ScanRepairWords;
        void SyncDecalPolicy()
        {
            float percent=host.DecalVisibleSharePercent?.Value??0f,distance=host.DecalMinimumDistanceMetres?.Value??SettingDefaults.DecalMinimumDistanceMetres;
            if(decalPolicyObserved&&percent.Equals(decalVisibleSharePercent)&&distance.Equals(decalMinimumDistanceMetres))return;
            bool changed=decalPolicyObserved;
            decalPolicyObserved=true;decalVisibleSharePercent=percent;decalMinimumDistanceMetres=distance;
            if(!changed)return;
            // Keep actual ownership until a fresh classification reveals it. Retire old
            // packets/proof once, rather than restoring geometry or rebuilding preparation.
            DiscardPacketGeneration(true);
            ClearPendingHides();
            deltaCache?.ResetTinyHoleHistory(false);tinyViewValid=false;
            holdNewOcclusion=true;
            Rejection="decal visible-share policy changed; awaiting fresh result";
        }
        void BindDecalPolicy(UnityEngine.Rendering.CommandBuffer cb,bool optic)
        {
            cb.SetComputeFloatParam(shader,decalVisibleSharePercentId,!optic&&host.Mode==TestMode.D?host.DecalVisibleSharePercent?.Value??0f:0f);
            cb.SetComputeFloatParam(shader,decalMinimumDistanceMetresId,host.DecalMinimumDistanceMetres?.Value??SettingDefaults.DecalMinimumDistanceMetres);
        }
        static float ClampSetting(float value,float min,float max,float fallback)=>float.IsNaN(value)?fallback:Mathf.Clamp(value,min,max);
        // Zone is bound disabled (distance 0, identity matrix) for optic evaluation, outside mode D, without settings or with a non-finite/degenerate matrix.
        void BindNearZone(UnityEngine.Rendering.CommandBuffer cb,Slot slot,bool optic)
        {
            float distance=0,below=0,above=0;var vp=Matrix4x4.identity;
            if(!optic&&host.Mode==TestMode.D&&host.NearZoneDistance!=null)
            {
                distance=ClampSetting(host.NearZoneDistance.Value,0f,15f,0f);
                if(distance>0)
                {
                    var p=slot.queryProjection;float focal=Mathf.Abs(p.m00);
                    if(!(focal>1e-6f)||float.IsInfinity(focal))distance=0;
                    else
                    {
                        float pad=ClampSetting(host.NearZoneSidePadding?.Value??15f,5f,25f,15f)*Mathf.Deg2Rad;
                        float width=Mathf.Min(Mathf.Atan(1f/focal)+pad,89f*Mathf.Deg2Rad),scale=1f/Mathf.Tan(width)/focal;
                        p.m00*=scale;p.m02*=scale;vp=p*slot.sourceView;
                    }
                    for(int i=0;i<16;i++)if(float.IsNaN(vp[i])||float.IsInfinity(vp[i])){distance=0;break;}
                    if(distance>0)
                    {
                        below=ClampSetting(host.NearZoneBandBelow?.Value??2f,0f,5f,2f);above=ClampSetting(host.NearZoneBandAbove?.Value??1f,0f,5f,1f);
                    }
                    else vp=Matrix4x4.identity;
                }
            }
            cb.SetComputeFloatParam(shader,nearZoneDistanceId,distance);cb.SetComputeMatrixParam(shader,nearZoneVPId,vp);cb.SetComputeVectorParam(shader,nearZoneBandId,new Vector4(below,above,0,0));
        }
        // The GPU word mask is the only change detection. Update(data) is its internal resync step, taken for the first packet, a token gap
        // (the mask was built against a packet the CPU never consumed) and a dense mask (UpdateGpuMask falls back itself).
        void UpdateVisibilityCache(uint[] data)
        {
            if(retained!=null)foreach(int index in retained.invalidatedEntries)deltaCache.MarkGpuRepair(index);
            // A packet that does not carry this engine's mask layout (Read validates the length) is scanned in full.
            bool chain=retained!=null&&lastDecodedToken>=0&&data.Length==words&&data[compactWords]==(uint)lastDecodedToken;
            bool used=false;
            if(chain)used=deltaCache.UpdateGpuMask(data,compactWords+1);
            else deltaCache.Update(data);
            if(used)GpuMaskQueries++;
            var metrics=Metrics;
            if(metrics!=null&&retained!=null&&lastDecodedToken>=0&&retained.token-lastDecodedToken>1){metrics.Add(RuntimeMetrics.Counter.DecoderTokenGapEvents);metrics.Add(RuntimeMetrics.Counter.DecoderSkippedTokens,retained.token-lastDecodedToken-1);}
            if(metrics!=null)metrics.Add(!chain?(lastDecodedToken<0?RuntimeMetrics.Counter.ScanInitialFallback:RuntimeMetrics.Counter.ScanTokenGapFallback):used?RuntimeMetrics.Counter.ScanGpuSparse:deltaCache.LastScanMode==3?RuntimeMetrics.Counter.ScanDenseFallback:RuntimeMetrics.Counter.ScanInitialFallback);
            ScanPath=deltaCache.LastScanMode;ScanForcedWords=deltaCache.LastForcedWords;
            ScanRepairWords=deltaCache.LastRepairWords;
            deltaCache.AdvanceGpuRepairs();
            if(retained!=null)lastDecodedToken=retained.token;
        }
        bool ObserveFullQueryConsume(bool valid)
        {
            Metrics?.Add(RuntimeMetrics.Counter.FullQueryConsumes);
            return valid;
        }
    }
}
