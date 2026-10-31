using System;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;

namespace FuckThisCulling
{
    public enum ChangeDetectionMode { CpuPackedScan, ExperimentalGpuWordMask }
    public enum QueryCadence { EveryFrame=1, ApproximatelyEverySecondFrame=2, ApproximatelyEveryThirdFrame=3, ApproximatelyEveryFourthFrame=4 }
    internal sealed partial class VisibilityEngine
    {
        sealed partial class Slot { internal int jitterPhase=-1,jitterPhases=1; }
        bool gpuChanges;
        int compactWords,dirtyMaskWords,changeKernel,lastDecodedToken=-1;
        UnityEngine.ComputeBuffer previousVisibility;
        PostProcessLayer cadenceLayer;
        bool cadenceLayerResolved;
        int queryInterval=1,nextQueryFrame,cadenceQueries,lastSubmissionFrame=-1;
        long[] phaseLastSeen;
        long phaseCoverageFloor;
        bool decalPolicyObserved;
        float decalVisibleSharePercent,decalMinimumDistanceMetres;
        static readonly int decalVisibleSharePercentId=Shader.PropertyToID("DecalVisibleSharePercent"),decalMinimumDistanceMetresId=Shader.PropertyToID("DecalMinimumDistanceMetres");
        static readonly int nearZoneDistanceId=Shader.PropertyToID("NearZoneDistance"),nearZoneVPId=Shader.PropertyToID("NearZoneVP"),nearZoneBandId=Shader.PropertyToID("NearZoneBand");
        internal long CadenceSkipped,GpuMaskQueries,GpuMaskFallbacks,PhaseCoverageHolds;
        internal int CurrentQueryInterval=>queryInterval;
        internal int CurrentChangeDetection=>gpuChanges?1:0;
        internal int SourceJitterPhase=>retained?.jitterPhase??-1;
        internal int SourceJitterPhases=>retained?.jitterPhases??1;
        internal bool SubmittedThisFrame=>lastSubmissionFrame==Time.frameCount;
        internal int ScanPath,ScanForcedWords,ScanIgnoredWords;
        internal int ScanRepairWords;
        bool NeedsPhaseCoverage=>queryInterval>1&&(host.CoverJitterCycle?.Value??false);
        internal bool PhaseCoverageReady=>!NeedsPhaseCoverage||phaseCoverageFloor>0;

        static int Gcd(int a,int b){while(b!=0){int r=a%b;a=b;b=r;}return Math.Max(1,a);}
        void SyncDecalPolicy()
        {
            float percent=host.DecalVisibleSharePercent?.Value??0f,distance=host.DecalMinimumDistanceMetres?.Value??100f;
            if(decalPolicyObserved&&percent.Equals(decalVisibleSharePercent)&&distance.Equals(decalMinimumDistanceMetres))return;
            bool changed=decalPolicyObserved;
            decalPolicyObserved=true;decalVisibleSharePercent=percent;decalMinimumDistanceMetres=distance;
            if(!changed)return;
            // Keep actual ownership until a fresh classification reveals it. Retire old
            // packets/proof once, rather than restoring geometry or rebuilding preparation.
            DiscardPacketGeneration(true);
            ClearPendingHides();ResetPhaseCoverage();
            deltaCache?.ResetTinyHoleHistory(false);tinyViewValid=false;
            holdNewOcclusion=true;nextQueryFrame=Time.frameCount;
            Rejection="decal visible-share policy changed; awaiting fresh result";
        }
        void BindDecalPolicy(UnityEngine.Rendering.CommandBuffer cb,bool optic)
        {
            cb.SetComputeFloatParam(shader,decalVisibleSharePercentId,!optic&&host.Mode==TestMode.D?host.DecalVisibleSharePercent?.Value??0f:0f);
            cb.SetComputeFloatParam(shader,decalMinimumDistanceMetresId,host.DecalMinimumDistanceMetres?.Value??100f);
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
        void SyncQueryCadence()
        {
            int interval=Math.Max(1,Math.Min(4,(int)(host.Cadence?.Value??QueryCadence.EveryFrame)));
            bool staged=interval>1&&!WholePacketDiagnostic;
            if(interval==queryInterval&&staged==stagedPath)return;
            if(host.EngineLive&&DiagnosticAvailable)ReportDiagnostic("SyncQueryCadence discard: interval="+queryInterval+"->"+interval+" staged="+stagedPath+"->"+staged+" owned="+owned.Count);
            queryInterval=interval;stagedPath=staged;nextQueryFrame=Time.frameCount;cadenceQueries=0;
            DiscardPacketGeneration(true);
            ClearPendingHides();
            ResetPhaseCoverage();
        }
        void ResetPhaseCoverage(){if(phaseLastSeen!=null)Array.Clear(phaseLastSeen,0,phaseLastSeen.Length);phaseCoverageFloor=0;}
        bool QueryDue()=>lastSubmissionFrame<0||Time.frameCount>=nextQueryFrame;
        void SubmittedCadence(Slot slot)
        {
            lastSubmissionFrame=Time.frameCount;cadenceQueries++;
            int phases=Math.Max(1,slot.jitterPhases),period=phases/Gcd(queryInterval,phases);
            int rotate=queryInterval>1&&cadenceQueries%period==0?1:0;
            nextQueryFrame=Time.frameCount+queryInterval+rotate;
        }
        void RecordJitterPhase(Slot slot)
        {
            if(!cadenceLayerResolved&&camera!=null){cadenceLayer=camera.GetComponent<PostProcessLayer>();cadenceLayerResolved=true;}
            slot.jitterPhases=Math.Max(1,TemporalAntialiasing.k_SampleCount);
            if(cadenceLayer!=null&&cadenceLayer.antialiasingMode!=PostProcessLayer.Antialiasing.TemporalAntialiasing){slot.jitterPhases=1;slot.jitterPhase=0;return;}
            int phase=cadenceLayer?.temporalAntialiasing?.sampleIndex??-1;
            slot.jitterPhase=phase<0?-1:phase%slot.jitterPhases;
        }
        void ObserveConfirmationPhase()
        {
            if(!NeedsPhaseCoverage)return;
            int phases=retained?.jitterPhases??0,phase=retained?.jitterPhase??-1;
            if(phases<1||phases>1024||phase<0||phase>=phases){phaseCoverageFloor=0;return;}
            if(phaseLastSeen==null||phaseLastSeen.Length!=phases)phaseLastSeen=new long[phases];
            phaseLastSeen[phase]=confirmationClock;long oldest=long.MaxValue;
            for(int i=0;i<phases;i++)oldest=Math.Min(oldest,phaseLastSeen[i]);
            phaseCoverageFloor=oldest;
        }
        bool CandidatePhaseCovered(Entry e)=>!NeedsPhaseCoverage||phaseCoverageFloor>e.confirmationDeadline-Math.Max(1,EffectiveConfirmationQueries);
        void UpdateVisibilityCache(uint[] data)
        {
            if(retained!=null&&retained.ranged)
            {
                UpdateRangeVisibilityCache(data);
                return;
            }
            if(gpuChanges&&retained!=null)foreach(int index in retained.invalidatedEntries)deltaCache.MarkGpuRepair(index);
            bool diagnostics=trace!=null;
            bool chain=gpuChanges&&retained!=null&&lastDecodedToken>=0&&data[compactWords]==(uint)lastDecodedToken;
            bool used=false;
            if(chain&&!diagnostics)used=deltaCache.UpdateGpuMask(data,compactWords+1);
            else deltaCache.Update(data);
            if(gpuChanges){if(used)GpuMaskQueries++;else GpuMaskFallbacks++;}
            var metrics=Metrics;
            if(metrics!=null&&retained!=null&&lastDecodedToken>=0&&retained.token-lastDecodedToken>1){metrics.Add(RuntimeMetrics.Counter.DecoderTokenGapEvents);metrics.Add(RuntimeMetrics.Counter.DecoderSkippedTokens,retained.token-lastDecodedToken-1);}
            if(metrics!=null)metrics.Add(!gpuChanges?RuntimeMetrics.Counter.ScanCpuPolicy:diagnostics?RuntimeMetrics.Counter.ScanDiagnosticFallback:!chain?(lastDecodedToken<0?RuntimeMetrics.Counter.ScanInitialFallback:RuntimeMetrics.Counter.ScanTokenGapFallback):used?RuntimeMetrics.Counter.ScanGpuSparse:deltaCache.LastScanMode==3?RuntimeMetrics.Counter.ScanDenseFallback:RuntimeMetrics.Counter.ScanInitialFallback);
            ScanPath=deltaCache.LastScanMode;ScanForcedWords=deltaCache.LastForcedWords;ScanIgnoredWords=deltaCache.LastIgnoredWords;
            ScanRepairWords=deltaCache.LastRepairWords;
            if(gpuChanges)deltaCache.AdvanceGpuRepairs();
            if(retained!=null)lastDecodedToken=retained.token;
        }
        void UpdateRangeVisibilityCache(uint[] data)
        {
            var slot=retained;
            if(gpuChanges)foreach(int index in slot.invalidatedEntries)deltaCache.MarkGpuRepair(index);
            int predecessor=4+slot.wordCount;
            bool chain=gpuChanges&&lastDecodedToken>=0&&data[predecessor]==(uint)lastDecodedToken&&slot.token==lastDecodedToken+1;
            if(gpuChanges&&!chain)RequireAllRangeScans();
            bool force=!gpuChanges||RangeNeedsScan(slot);
            bool used=deltaCache.UpdateRange(data,slot.firstWord,slot.wordCount,chain&&!force?predecessor+1:-1,slot.groupStride);
            if(gpuChanges&&!used)RangeScanned(slot);
            if(gpuChanges){if(used)GpuMaskQueries++;else GpuMaskFallbacks++;}
            var metrics=Metrics;
            if(metrics!=null&&lastDecodedToken>=0&&slot.token-lastDecodedToken>1){metrics.Add(RuntimeMetrics.Counter.DecoderTokenGapEvents);metrics.Add(RuntimeMetrics.Counter.DecoderSkippedTokens,slot.token-lastDecodedToken-1);}
            metrics?.Add(!gpuChanges?RuntimeMetrics.Counter.ScanCpuPolicy:!chain?(lastDecodedToken<0?RuntimeMetrics.Counter.ScanInitialFallback:RuntimeMetrics.Counter.ScanTokenGapFallback):used?RuntimeMetrics.Counter.ScanGpuSparse:force?RuntimeMetrics.Counter.ScanInitialFallback:RuntimeMetrics.Counter.ScanDenseFallback);
            ScanPath=deltaCache.LastScanMode;ScanForcedWords=deltaCache.LastForcedWords;ScanIgnoredWords=deltaCache.LastIgnoredWords;ScanRepairWords=deltaCache.LastRepairWords;
            if(gpuChanges)deltaCache.AdvanceGpuRepairsRange(slot.firstWord,slot.wordCount,slot.groupStride);
            lastDecodedToken=slot.token;
        }
    }
}
