using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine
    {
        sealed partial class Slot
        {
            internal int sourceCycleToken,sliceIndex,sliceCount,firstWord,wordCount,sourceBoxCount,payloadWords;
            internal int groupStride=1;
            internal Matrix4x4 sourceView,sourceQueryVP,sourceRasterVP;
            internal Vector4 sourceDepthProjection;
            internal float sourceNear,sourceBias;
            internal bool ranged,opticMerged;
        }
        static readonly int snapshotDepthId=Shader.PropertyToID("SnapshotDepth"),rangeFirstId=Shader.PropertyToID("RangeFirstWord"),rangeCountId=Shader.PropertyToID("RangeWordCount"),resultTokenId=Shader.PropertyToID("ResultToken");
        static readonly int rangeStrideId=Shader.PropertyToID("RangeGroupStride");
        readonly Slot snapshot=new Slot();
        RenderTexture snapshotDepth;
        int snapshotCopyKernel,rangeQueryKernel,rangeChangeKernel;
        bool stagedPath,snapshotActive,snapshotKernelsReady;
        int nextSlice,snapshotSlices,lastRangeConsumeFrame=-1;
        int consumedCycle=-1,consumedSliceMask,consumedSliceCount;
        bool consumedCycleValid;
        bool[] rangeNeedsScan;

        bool WholePacketDiagnostic=>trace!=null;
        internal bool StagedSnapshotPath=>stagedPath;
        internal int SnapshotSourceToken=>retained?.sourceCycleToken??0;
        internal int SnapshotSliceIndex=>retained?.sliceIndex??0;
        internal int SnapshotSliceCount=>retained?.sliceCount??1;
        internal int SnapshotDepthBytes=>snapshotDepth==null?0:width*height*4;
        internal int StagedHideBudget
        {
            get
            {
                int budget=host.HideBudget?.Value??256;
                if(HideWarmupActive)budget=Math.Max(budget,host.StartupMaxNewHidesPerFrame?.Value??2048);
                if(!stagedPath)return budget;
                int slices=retained!=null&&retained.ranged?Math.Max(1,retained.sliceCount):Math.Min(queryInterval,Math.Max(1,(compactWords-4+31)/32));
                return budget/slices+(budget%slices==0?0:1);
            }
        }
        // Queue entries examined per frame; never below the effective hide budget so a hide-budget increase is never throttled by visits.
        internal int StagedQueueVisitBudget
        {
            get
            {
                int budget=host.HideQueueVisitBudget?.Value??1024;
                if(stagedPath)
                {
                    int slices=retained!=null&&retained.ranged?Math.Max(1,retained.sliceCount):Math.Min(queryInterval,Math.Max(1,(compactWords-4+31)/32));
                    budget=budget/slices+(budget%slices==0?0:1);
                }
                return Math.Max(budget,StagedHideBudget);
            }
        }

        // Interleave complete 32-word groups across slices, distributing registry-order churn.
        internal static void SnapshotRange(int capacity,int interval,int slice,out int first,out int count,out int slices)
        {
            int groups=(capacity+31)/32;slices=Math.Min(Math.Max(1,interval),Math.Max(1,groups));
            first=slice*32;int ownedGroups=groups<=slice?0:(groups-1-slice)/slices+1;count=ownedGroups*32;
            if(groups>0&&(groups-1)%slices==slice)count-=groups*32-capacity;
        }
        void ResetStagedQueries()
        {
            if(snapshotActive||consumedCycle>=0&&consumedSliceMask!=((1<<consumedSliceCount)-1))Metrics?.Add(RuntimeMetrics.Counter.SnapshotCycleAborts);
            snapshotActive=false;nextSlice=0;snapshot?.invalidatedEntries.Clear();
            consumedCycle=-1;consumedSliceMask=consumedSliceCount=0;consumedCycleValid=false;lastRangeConsumeFrame=-1;
            RequireAllRangeScans();
        }
        void RequireAllRangeScans()
        {
            int groups=Math.Max(1,(compactWords-4+31)/32);
            if(rangeNeedsScan==null||rangeNeedsScan.Length!=groups)rangeNeedsScan=new bool[groups];
            for(int i=0;i<rangeNeedsScan.Length;i++)rangeNeedsScan[i]=true;
        }
        bool RangeNeedsScan(Slot slot)
        {
            if(rangeNeedsScan==null)return true;
            for(int local=0;local<slot.wordCount;local+=32)if(rangeNeedsScan[slot.firstWord/32+local/32*slot.groupStride])return true;
            return false;
        }
        void RangeScanned(Slot slot)
        {
            for(int local=0;local<slot.wordCount;local+=32)rangeNeedsScan[slot.firstWord/32+local/32*slot.groupStride]=false;
        }
        void EnsureSnapshotResources()
        {
            if(!snapshotKernelsReady){snapshotCopyKernel=shader.FindKernel("CopyDepthSnapshot");rangeQueryKernel=shader.FindKernel("TestCompactRange");rangeChangeKernel=shader.FindKernel("MarkChangedWordsRange");snapshotKernelsReady=true;}
            if(detailMode<2||snapshotDepth!=null)return;
            snapshotDepth=new RenderTexture(width,height,0,RenderTextureFormat.RFloat,RenderTextureReadWrite.Linear){name="FuckThisCulling source depth snapshot",enableRandomWrite=true,filterMode=FilterMode.Point};
            if(!snapshotDepth.Create())throw new InvalidOperationException("Full-resolution staged depth snapshot allocation failed");
        }
        void CaptureSource(Slot slot)
        {
            var transform=camera.transform;slot.frame=Time.frameCount;slot.position=transform.position;slot.rotation=transform.rotation;
            slot.projection=camera.projectionMatrix;slot.flipY=depthMapping;
            slot.queryProjection=StableQueryProjection(slot.projection,camera.nonJitteredProjectionMatrix,width,height);
            slot.sourceView=camera.worldToCameraMatrix;slot.sourceQueryVP=CensusQueryMatrix(slot,slot.sourceView);
            slot.sourceRasterVP=GL.GetGPUProjectionMatrix(slot.projection,false)*slot.sourceView;
            slot.sourceNear=camera.nearClipPlane;slot.sourceBias=host.DepthBias.Value;slot.sourceBoxCount=entries.Count;
            RecordJitterPhase(slot);SnapshotCoverage(slot);
        }
        void PrepareQuerySlot(Slot slot)
        {
            slot.token=++serial;slot.generation=generation;slot.ranged=stagedPath;
            if(!stagedPath)
            {
                CaptureSource(slot);slot.sourceCycleToken=slot.token;slot.sliceIndex=0;slot.sliceCount=1;slot.groupStride=1;slot.firstWord=0;slot.wordCount=compactWords-4;slot.payloadWords=words;
                return;
            }
            if(!snapshotActive)
            {
                EnsureSnapshotResources();CaptureSource(snapshot);snapshot.sourceCycleToken=slot.token;
                SnapshotRange(compactWords-4,queryInterval,0,out _,out _,out snapshotSlices);nextSlice=0;snapshotActive=true;
            }
            slot.frame=snapshot.frame;slot.position=snapshot.position;slot.rotation=snapshot.rotation;slot.projection=snapshot.projection;slot.queryProjection=snapshot.queryProjection;slot.flipY=snapshot.flipY;
            slot.sourceView=snapshot.sourceView;slot.sourceQueryVP=snapshot.sourceQueryVP;slot.sourceRasterVP=snapshot.sourceRasterVP;slot.sourceNear=snapshot.sourceNear;slot.sourceBias=snapshot.sourceBias;slot.sourceBoxCount=snapshot.sourceBoxCount;
            slot.sourceDepthProjection=snapshot.sourceDepthProjection;
            slot.censusQueryVP=snapshot.censusQueryVP;slot.censusBoxCount=snapshot.sourceBoxCount;
            slot.jitterPhase=snapshot.jitterPhase;slot.jitterPhases=snapshot.jitterPhases;
            slot.sourceCycleToken=snapshot.sourceCycleToken;slot.sliceIndex=nextSlice;slot.sliceCount=snapshotSlices;slot.groupStride=snapshotSlices;
            SnapshotRange(compactWords-4,queryInterval,nextSlice,out slot.firstWord,out slot.wordCount,out _);
            slot.payloadWords=4+slot.wordCount+(gpuChanges?1+(slot.wordCount+31)/32:0);
            slot.coverageRecorded=true;slot.versionSnapshotValid=false;slot.invalidatedEntries.Clear();
            foreach(int index in snapshot.invalidatedEntries)if(PacketLocalWord(slot,index/4)>=0)slot.invalidatedEntries.Add(index);
        }
        void SubmittedSnapshot(Slot slot)
        {
            lastSubmissionFrame=Time.frameCount;
            if(!slot.ranged){Metrics?.Add(RuntimeMetrics.Counter.FullQuerySubmissions);if(WholePacketDiagnostic)Metrics?.Add(RuntimeMetrics.Counter.DiagnosticFullQuerySubmissions);SubmittedCadence(slot);return;}
            Metrics?.Add(RuntimeMetrics.Counter.SnapshotSliceSubmissions);Metrics?.Add(RuntimeMetrics.Counter.SnapshotSubmittedWords,slot.wordCount);
            if(slot.sliceIndex==0){Metrics?.Add(RuntimeMetrics.Counter.SnapshotCyclesStarted);SubmittedCadence(slot);}
            nextSlice++;
            if(nextSlice==snapshotSlices){snapshotActive=false;snapshot.invalidatedEntries.Clear();}
        }
        bool SelectRangePacket()
        {
            if(lastRangeConsumeFrame==Time.frameCount)return false;
            Slot first=null;
            foreach(var slot in slots)
            {
                if(slot==null||slot==retained||!slot.ready&&!slot.busy)continue;
                if(slot.generation!=generation||slot.token<=lastConsumed){if(slot.ready){slot.ready=false;Metrics?.Add(RuntimeMetrics.Counter.ReadyRejected);}continue;}
                if(first==null||slot.token<first.token)first=slot;
            }
            // Do not overtake a busy predecessor and lose a slice's proof or delta chain.
            if(first==null||!first.ready)return false;
            if(retained!=null)retained.ready=false;
            retained=first;lastRangeConsumeFrame=Time.frameCount;return true;
        }
        bool ObserveSnapshotSlice(bool valid)
        {
            if(retained==null||!retained.ranged){Metrics?.Add(RuntimeMetrics.Counter.FullQueryConsumes);return valid;}
            var slot=retained;
            if(slot.sourceCycleToken<consumedCycle)return false;
            if(slot.sourceCycleToken!=consumedCycle)
            {
                if(consumedCycle>=0&&consumedSliceMask!=((1<<consumedSliceCount)-1))Metrics?.Add(RuntimeMetrics.Counter.SnapshotCycleAborts);
                consumedCycle=slot.sourceCycleToken;consumedSliceMask=0;consumedSliceCount=slot.sliceCount;consumedCycleValid=true;
            }
            int bit=1<<slot.sliceIndex;
            if(slot.sliceCount!=consumedSliceCount||(consumedSliceMask&bit)!=0){consumedCycleValid=false;return false;}
            consumedSliceMask|=bit;consumedCycleValid&=valid;
            Metrics?.Add(RuntimeMetrics.Counter.SnapshotSliceConsumes);Metrics?.Add(RuntimeMetrics.Counter.SnapshotConsumedWords,slot.wordCount);
            Metrics?.Add(RuntimeMetrics.Counter.SnapshotSourceAgeFrames,Time.frameCount-slot.frame);
            if(consumedSliceMask!=((1<<consumedSliceCount)-1))return false;
            Metrics?.Add(consumedCycleValid?RuntimeMetrics.Counter.SnapshotCompletedCycles:RuntimeMetrics.Counter.SnapshotCycleAborts);
            return consumedCycleValid;
        }
        static int PacketLocalWord(Slot slot,int globalWord)
        {
            if(!slot.ranged)return globalWord;
            int relative=globalWord-slot.firstWord,stride=slot.groupStride;
            if(relative<0||relative/32%stride!=0)return -1;
            int local=relative/32/stride*32+(relative&31);
            return local<slot.wordCount?local:-1;
        }
        static bool TryPacketRaw(Slot slot,int index,out int raw)
        {
            raw=-1;if(slot==null||index<0||slot.data==null)return false;
            if(slot.ranged&&index>=slot.sourceBoxCount)return false;
            int word=PacketLocalWord(slot,index/4);if(word<0)return false;
            int local=4+word;if(local>=slot.data.Length)return false;
            raw=(byte)(slot.data[local]>>((index&3)*8));return true;
        }
    }
}
