using System;
using System.Globalization;
using System.IO;
using Unity.Profiling;
using UnityEngine;

namespace FuckThisCulling
{
    // Fixed recording storage. Counters, frame timing capture and disk output are
    // completely inactive unless the user starts frame CSV capture in Controls.
    internal sealed class Benchmark
    {
        struct Row
        {
            internal int frame,mode,modeAge,age,trees,meshes,panes; internal bool debug,overlay,frozen;
            internal double dt,cpuMain,cpuRender,gpuFrame,prep,consume,callback,hiz,query;
            internal long draws,batches,accepted,rejected,busy,errors,writes,gameplayCallbacks,otherCallbacks,otherRestorations,otherRestoredRenderers;
            internal double decode,apply,lastOtherRestore;internal int applyOperations;
            internal int newHides,newRestores;internal long hideTransitions,restoreTransitions;
            internal int changedRenderers,decodedWords,externalRetries,pendingAdmissions;
            internal int nativeJitterCycle,effectiveConfirmation;internal bool flipY;
            internal int pendingHides,disabledChecks,dynamicRenderers,coverageAuditChecks;internal double coverageMs;internal long coverageInvalidations,coverageRestorations,capacityDrops;
            internal int detailPolicy,detailDisplayWidth,detailDisplayHeight;
            internal float detailDistance,detailDiameter,detailVisibleArea;
            internal bool stabilityActive;internal int stabilizedVisible;internal long stabilityLocks,stabilityResets;
            internal string rejection;internal float sourceTranslation,sourceRotation,sourceProjectionDelta;internal long classificationResets;
            internal long incrementalPoseResults,staleExpiryRestores;internal int confirmationVisits,startupSuppressed;
            internal double decodeSetup,packedScan,classification,confirmation,diagnosticDecode,restore,hideApply;
            internal int actionableRenderers,scannedWords,scanRepairWords,tinyHoleHeldVisible;internal long tinyHoleViewResets;
            internal int scanPath,scanForcedWords,scanIgnoredWords,queryInterval,sourceJitterPhase,sourceJitterPhases,changeDetectionMode;
            internal long cadenceSkipped,gpuMaskQueries,gpuMaskFallbacks,phaseCoverageHolds;
            internal bool querySubmitted,phaseCoverageReady;
            internal int snapshotSourceToken,snapshotSliceIndex,snapshotSliceCount,snapshotDepthBytes;internal bool stagedSnapshotPath;
            internal int stagedHideBudget;
            internal int metricRow;
            internal int shadowExperiment;
        }
        readonly Plugin host; readonly Row[] rows=new Row[72000]; readonly FrameTiming[] timing=new FrameTiming[1];
        int count,lastMode=-1,modeStart; ProfilerRecorder draws,batches; string start;
        RuntimeMetrics metrics;string outputFile;
        readonly ShadowRecorders shadows=new ShadowRecorders();
        internal bool Active { get; private set; }
        internal Benchmark(Plugin plugin){host=plugin;}
        internal void Toggle()
        {
            if(Active){Stop();return;}
            count=0;lastMode=-1;start=DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff",CultureInfo.InvariantCulture);
            outputFile=Path.Combine(host.Directory,"captures","runtime-"+start+".csv");
            metrics=Plugin.StartRuntimeMeasurement(outputFile+".metrics.csv","Benchmark; classification="+(Application.isEditor?"editor-actual-plugin":"normal-client")+"; LateUpdate sample; legacy last-call columns retained",host);
            try{draws=ProfilerRecorder.StartNew(ProfilerCategory.Render,"Draw Calls Count",1);batches=ProfilerRecorder.StartNew(ProfilerCategory.Render,"Batches Count",1);}catch{draws.Dispose();batches.Dispose();}
            try{shadows.Start(outputFile);}
            catch{draws.Dispose();batches.Dispose();Plugin.StopRuntimeMeasurement(host);metrics=null;throw;}
            Active=true;host.Report("CSV capture started. Allow at least 5 seconds after mode changes; use Stop and save frame CSV in Controls to save.");
        }
        internal void Sample(TestMode mode,VisibilityEngine engine,bool debug,bool overlay)
        {
            if(!Active)return;
            if(count==rows.Length){Stop();return;}
            if(lastMode!=(int)mode){lastMode=(int)mode;modeStart=Time.frameCount;}
            FrameTimingManager.CaptureFrameTimings();bool frameTiming=FrameTimingManager.GetLatestTimings(1,timing)>0;
            var value=new Row{frame=Time.frameCount,mode=(int)mode,modeAge=Time.frameCount-modeStart,dt=Time.unscaledDeltaTime*1000.0,age=engine?.ResultAge??0,debug=debug,overlay=overlay,frozen=engine?.Frozen??false,
                cpuMain=frameTiming&&timing[0].cpuMainThreadFrameTime>0?timing[0].cpuMainThreadFrameTime:double.NaN,
                cpuRender=frameTiming&&timing[0].cpuRenderThreadFrameTime>0?timing[0].cpuRenderThreadFrameTime:double.NaN,
                gpuFrame=frameTiming&&timing[0].gpuFrameTime>0?timing[0].gpuFrameTime:double.NaN,
                draws=draws.Valid&&draws.Count>0?draws.LastValue:-1,batches=batches.Valid&&batches.Count>0?batches.LastValue:-1,
                prep=engine?.PrepareMs??0,consume=engine?.ConsumeMs??0,callback=engine?.CallbackMs??0,hiz=engine?.HiZMs??double.NaN,query=engine?.QueryMs??double.NaN,
                trees=engine?.Suppressed[1]??0,meshes=engine?.Suppressed[0]??0,panes=engine?.Suppressed[2]??0,accepted=engine?.Accepted??0,rejected=engine?.Rejected??0,busy=engine?.BusyDrops??0,errors=engine?.ReadbackErrors??0,
                decode=engine?.DecodeMs??0,apply=engine?.ApplyMs??0,applyOperations=engine?.ApplyOperations??0,writes=engine?.StateWrites??0,gameplayCallbacks=engine?.GameplayCallbacks??0,otherCallbacks=engine?.OtherCallbacks??0,otherRestorations=engine?.OtherRestorations??0,otherRestoredRenderers=engine?.OtherRestoredRenderers??0,lastOtherRestore=engine?.OtherRestoreMs??0};
            value.newHides=engine?.LastNewHides??0;value.newRestores=engine?.LastNewRestores??0;
            value.hideTransitions=engine?.HideTransitions??0;value.restoreTransitions=engine?.RestoreTransitions??0;
            value.changedRenderers=engine?.ChangedRenderers??0;value.decodedWords=engine?.DecodedWords??0;
            value.externalRetries=engine?.ExternalRetries??0;value.pendingAdmissions=engine?.PendingAdmissions??0;
            value.nativeJitterCycle=engine?.NativeJitterCycleFrames??0;value.effectiveConfirmation=engine?.EffectiveConfirmationQueries??0;
            value.flipY=host.FlipDepthY.Value;
            value.pendingHides=engine?.PendingHides??0;value.disabledChecks=engine?.ExternalDisabledChecks??0;value.dynamicRenderers=engine?.DynamicCount??0;
            value.coverageMs=engine?.CoverageMs??0;value.coverageInvalidations=engine?.CoverageInvalidations??0;value.coverageRestorations=engine?.CoverageRestorations??0;value.capacityDrops=engine?.DynamicCapacityDrops??0;
            value.coverageAuditChecks=engine?.CoverageAuditChecks??0;
            value.detailPolicy=engine?.ActiveDetailPolicy??0;var display=engine?.DetailDisplayPixels??Vector2.zero;
            value.detailDisplayWidth=(int)display.x;value.detailDisplayHeight=(int)display.y;
            value.detailDistance=host.DetailDistance?.Value??0;value.detailDiameter=host.DetailDiameter?.Value??0;value.detailVisibleArea=host.DetailVisibleArea?.Value??0;
            value.stabilityActive=engine?.StationaryStabilityActive??false;value.stabilizedVisible=engine?.StabilizedVisibleCount??0;
            value.stabilityLocks=engine?.StabilityLocks??0;value.stabilityResets=engine?.StabilityResets??0;
            value.rejection=engine?.Rejection??"none";value.sourceTranslation=engine?.SourceTranslation??0;
            value.sourceRotation=engine?.SourceRotation??0;value.sourceProjectionDelta=engine?.SourceProjectionDelta??0;value.classificationResets=engine?.ClassificationResets??0;
            value.incrementalPoseResults=engine?.IncrementalPoseResults??0;value.staleExpiryRestores=engine?.StaleExpiryRestores??0;
            value.confirmationVisits=engine?.ConfirmationVisits??0;value.startupSuppressed=engine?.StartupSuppressed??0;
            value.decodeSetup=engine?.DecodeSetupMs??0;value.packedScan=engine?.PackedScanMs??0;value.classification=engine?.ClassificationMs??0;
            value.confirmation=engine?.ConfirmationMs??0;value.diagnosticDecode=engine?.DiagnosticDecodeMs??0;value.restore=engine?.RestoreMs??0;value.hideApply=engine?.HideApplyMs??0;
            value.actionableRenderers=engine?.ActionableRenderers??0;value.scannedWords=engine?.ScannedWords??0;
            value.scanPath=engine?.ScanPath??-1;value.scanForcedWords=engine?.ScanForcedWords??0;value.scanIgnoredWords=engine?.ScanIgnoredWords??0;
            value.queryInterval=engine?.CurrentQueryInterval??1;value.querySubmitted=engine?.SubmittedThisFrame??false;value.cadenceSkipped=engine?.CadenceSkipped??0;
            value.gpuMaskQueries=engine?.GpuMaskQueries??0;value.gpuMaskFallbacks=engine?.GpuMaskFallbacks??0;
            value.phaseCoverageReady=engine?.PhaseCoverageReady??true;value.phaseCoverageHolds=engine?.PhaseCoverageHolds??0;
            value.sourceJitterPhase=engine?.SourceJitterPhase??-1;value.sourceJitterPhases=engine?.SourceJitterPhases??1;value.changeDetectionMode=engine?.CurrentChangeDetection??0;
            value.scanRepairWords=engine?.ScanRepairWords??0;value.tinyHoleHeldVisible=engine?.TinyHoleHeldVisible??0;value.tinyHoleViewResets=engine?.TinyHoleViewResets??0;
            value.stagedSnapshotPath=engine?.StagedSnapshotPath??false;value.snapshotSourceToken=engine?.SnapshotSourceToken??0;value.snapshotSliceIndex=engine?.SnapshotSliceIndex??0;value.snapshotSliceCount=engine?.SnapshotSliceCount??1;value.snapshotDepthBytes=engine?.SnapshotDepthBytes??0;
            value.stagedHideBudget=engine?.StagedHideBudget??0;
            value.shadowExperiment=host.ShadowExperimentState;shadows.Sample(count);
            value.metricRow=Plugin.SampleRuntimeMeasurement(Time.frameCount,(int)mode,engine);
            rows[count++]=value;
        }
        internal void Stop()
        {
            if(!Active)return;Active=false;draws.Dispose();batches.Dispose();shadows.Dispose();
            Plugin.StopRuntimeMeasurement(host);
            string file=outputFile;
            using(var writer=new StreamWriter(file))
            {
                writer.Write("frame,mode,modeAgeFrames,frameMs,cpuMainMs,cpuRenderMs,gpuFrameMs,drawCalls,batches,prepMs,consumeMs,callbackMs,hizMs,queryMs,readbackAge,treesSuppressed,meshesSuppressed,panesSuppressed,accepted,rejected,busyDrops,readbackErrors,debugVisible,overlay,decodeMs,applyMs,applyOperations,stateWrites,gameplayCallbacks,otherCallbacks,otherRestorations,otherRestoredRenderers,lastOtherRestoreMs,frozen,newHides,newRestores,hideTransitions,restoreTransitions,changedRenderers,decodedWords,externalRetries,pendingAdmissions,nativeJitterCycle,effectiveConfirmation,depthFlipY,pendingHides,externalDisabledChecks,dynamicRenderers,coverageSafetyMs,coverageInvalidations,dynamicCapacityDrops,coverageRestorations,coverageAuditChecks,distantDetailPolicy,distantDetailMinDistance,distantDetailMaxDiameterPixels,distantDetailMaxVisibleAreaPixels,detailDisplayWidth,detailDisplayHeight,stabilityActive,stabilizedVisible,stabilityLocks,stabilityViewResets,rejectionReason,sourceTranslationMetres,sourceRotationDegrees,sourceProjectionDelta,classificationResets,incrementalPoseResults,staleExpiryRestores,confirmationVisits,startupSuppressed,decodeSetupMs,packedScanMs,classificationMs,confirmationMs,diagnosticDecodeMs,restoreMs,hideApplyMs,actionableRenderers,scannedWords,scanPath,scanForcedWords,scanIgnoredWords,queryInterval,sourceJitterPhase,sourceJitterPhases,cadenceSkipped,gpuMaskQueries,gpuMaskFallbacks,phaseCoverageHolds,querySubmitted,phaseCoverageReady,changeDetectionMode,scanRepairWords,tinyHoleHeldVisible,tinyHoleViewResets,"+RuntimeMetrics.CsvHeader+",stagedSnapshotPath,snapshotSourceToken,snapshotSliceIndex,snapshotSliceCount,snapshotDepthBytes,stagedHideBudget");
                writer.Write(",shadowExperiment");shadows.WriteHeader(writer);writer.WriteLine();
                for(int i=0;i<count;i++)
                {
                    var r=rows[i];writer.Write(string.Join(",",r.frame,((TestMode)r.mode).ToString(),r.modeAge,N(r.dt),N(r.cpuMain),N(r.cpuRender),N(r.gpuFrame),r.draws,r.batches,N(r.prep),N(r.consume),N(r.callback),N(r.hiz),N(r.query),r.age,r.trees,r.meshes,r.panes,r.accepted,r.rejected,r.busy,r.errors,r.debug?1:0,r.overlay?1:0,N(r.decode),N(r.apply),r.applyOperations,r.writes,r.gameplayCallbacks,r.otherCallbacks,r.otherRestorations,r.otherRestoredRenderers,N(r.lastOtherRestore),r.frozen?1:0,r.newHides,r.newRestores,r.hideTransitions,r.restoreTransitions,r.changedRenderers,r.decodedWords,r.externalRetries,r.pendingAdmissions,r.nativeJitterCycle,r.effectiveConfirmation,r.flipY?1:0,r.pendingHides,r.disabledChecks,r.dynamicRenderers,N(r.coverageMs),r.coverageInvalidations,r.capacityDrops,r.coverageRestorations,r.coverageAuditChecks,r.detailPolicy,N(r.detailDistance),N(r.detailDiameter),N(r.detailVisibleArea),r.detailDisplayWidth,r.detailDisplayHeight,r.stabilityActive?1:0,r.stabilizedVisible,r.stabilityLocks,r.stabilityResets,r.rejection,N(r.sourceTranslation),N(r.sourceRotation),N(r.sourceProjectionDelta),r.classificationResets,r.incrementalPoseResults,r.staleExpiryRestores,r.confirmationVisits,r.startupSuppressed,N(r.decodeSetup),N(r.packedScan),N(r.classification),N(r.confirmation),N(r.diagnosticDecode),N(r.restore),N(r.hideApply),r.actionableRenderers,r.scannedWords,r.scanPath,r.scanForcedWords,r.scanIgnoredWords,r.queryInterval,r.sourceJitterPhase,r.sourceJitterPhases,r.cadenceSkipped,r.gpuMaskQueries,r.gpuMaskFallbacks,r.phaseCoverageHolds,r.querySubmitted?1:0,r.phaseCoverageReady?1:0,r.changeDetectionMode,r.scanRepairWords,r.tinyHoleHeldVisible,r.tinyHoleViewResets)+","+metrics.CsvRow(r.metricRow)+","+string.Join(",",r.stagedSnapshotPath?1:0,r.snapshotSourceToken,r.snapshotSliceIndex,r.snapshotSliceCount,r.snapshotDepthBytes,r.stagedHideBudget));
                    writer.Write(',');writer.Write(r.shadowExperiment);shadows.WriteRow(writer,i);writer.WriteLine();
                }
            }
            metrics=null;
            host.Report("Saved "+count+" runtime frames to "+file+"; unavailable counters are NaN/-1. Delta-time FPS is not presentation timing.");
        }
        static string N(double n)=>n.ToString("R",CultureInfo.InvariantCulture);
    }
}
