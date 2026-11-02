using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Comfort.Common;
using EFT;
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
            internal string rejection;internal float sourceTranslation,sourceRotation,sourceProjectionDelta;internal long classificationResets;
            internal long incrementalPoseResults,staleExpiryRestores;internal int confirmationVisits,startupSuppressed;
            internal double decodeSetup,packedScan,classification,confirmation,diagnosticDecode,restore,hideApply;
            internal int actionableRenderers,scannedWords,scanRepairWords,tinyHoleHeldVisible;internal long tinyHoleViewResets;
            internal int scanPath,scanForcedWords,queryInterval,sourceJitterPhase,sourceJitterPhases,changeDetectionMode;
            internal long cadenceSkipped,gpuMaskQueries,gpuMaskFallbacks,phaseCoverageHolds;
            internal bool querySubmitted,phaseCoverageReady;
            internal int snapshotSourceToken,snapshotSliceIndex,snapshotSliceCount,snapshotDepthBytes;internal bool stagedSnapshotPath;
            internal int stagedHideBudget;
            internal int metricRow;
            internal int shadowExperiment;
            internal string armLabel;
            internal bool armWarmup;
            internal long mainThreadKcycles,renderThreadKcycles,jobWorkerKcycles,processKcycles;
            internal bool uiOpen;
            internal int behindHidden,pcGateHidden;internal long behindQueued,behindApplied,behindRevealed;
        }
        readonly Plugin host; readonly Row[] rows=new Row[72000]; readonly FrameTiming[] timing=new FrameTiming[1];
        int count,lastMode=-1,modeStart; ProfilerRecorder draws,batches; string start;
        RuntimeMetrics metrics;string outputFile;
        readonly ShadowRecorders shadows=new ShadowRecorders();
        readonly RenderRecorders render=new RenderRecorders();
        readonly ThreadCpuRecorders cpu=new ThreadCpuRecorders();
        BenchmarkCaptureClock captureClock;
        double captureStarted,anchorRealtime,nextProgress,progressExpires;
        DateTime anchorUtc;
        string progressText="",progressPhase="";
        GUIStyle progressStyle;
        MatchedArmSchedule matched;
        bool originalHiZ;
        internal bool MatchedActive=>matched!=null;
        internal bool Active { get; private set; }
        internal Benchmark(Plugin plugin){host=plugin;}
        internal void Toggle()
        {
            if(Active){Stop("user stop");return;}
            Start();
        }
        internal void ToggleMatched()
        {
            if(MatchedActive){Stop("user stop");return;}
            if(Active){host.Report("Stop the current frame CSV capture before starting a matched benchmark.");return;}
            if(!host.RaidReady){host.Report("Matched A/D benchmark requires a started, live raid.");return;}
            if(host.ShadowExperimentState!=0){host.Report("Stop the shadow experiment before starting a matched benchmark.");return;}
            originalHiZ=host.BenchmarkRequestedHiZ;
            matched=new MatchedArmSchedule(host.MatchedArmSeconds.Value,host.MatchedWarmupSeconds.Value,host.MatchedRepeats.Value);
            try
            {
                Start();
                UpdateProgress(Time.realtimeSinceStartupAsDouble,true);
            }
            catch
            {
                if(Active)Stop("start failed");
                else{matched=null;host.RequestBenchmarkMode(originalHiZ);}
                throw;
            }
        }
        void Start()
        {
            count=0;lastMode=-1;anchorRealtime=Time.realtimeSinceStartupAsDouble;anchorUtc=DateTime.UtcNow;start=anchorUtc.ToString("yyyyMMdd-HHmmss-fffffff",CultureInfo.InvariantCulture);
            captureStarted=anchorRealtime;captureClock=new BenchmarkCaptureClock();nextProgress=0;progressPhase="";progressExpires=0;
            outputFile=Path.Combine(host.Directory,"captures","runtime-"+start+".csv");
            metrics=Plugin.StartRuntimeMeasurement(outputFile+".metrics.csv","Benchmark; classification="+(Application.isEditor?"editor-actual-plugin":"normal-client")+"; LateUpdate sample; legacy last-call columns retained",host);
            try
            {
                try{draws=ProfilerRecorder.StartNew(ProfilerCategory.Render,"Draw Calls Count",1);batches=ProfilerRecorder.StartNew(ProfilerCategory.Render,"Batches Count",1);}catch{draws.Dispose();batches.Dispose();}
                shadows.Start(outputFile);render.Start();cpu.Start();WriteMetadata();
            }
            catch(Exception error)
            {
                cpu.Dispose();draws.Dispose();batches.Dispose();shadows.Dispose();render.Dispose();Plugin.StopRuntimeMeasurement(host);metrics=null;
                progressText="aborted: benchmark start failed: "+error.Message;progressExpires=Time.realtimeSinceStartupAsDouble+10;
                host.ReportBenchmarkProgress(progressText,true);throw;
            }
            Active=true;UpdateProgress(captureStarted,true);
        }
        bool AdvanceMatched(double now)
        {
            if(matched==null)return true;
            if(!host.RaidReady){Stop("raid ended");return false;}
            if(host.BenchmarkRequestedHiZ!=(matched.Target==TestMode.D)){Stop("mode switch failed or Enable HiZ was changed");return false;}
            bool active=host.BenchmarkModeActive(matched.Target),running=matched.Running;
            if(running&&!active){Stop("active arm lost its target mode");return false;}
            if(matched.Tick(now,active,captureClock.Paused))
            {
                host.Diagnostic("Benchmark arm "+matched.PreviousLabel+" ended.");
                if(matched.Complete){Stop("matched schedule complete");return false;}
                host.RequestBenchmarkMode(matched.Target==TestMode.D);
                UpdateProgress(now,true);
                return false;
            }
            if(!running&&matched.Running)host.Diagnostic("Benchmark arm "+matched.Label+" started ("+matched.Ordinal+"/"+matched.Count+").");
            // Transition/preparation frames are not attributed to either stable arm.
            return matched.Running;
        }
        void WriteMetadata()
        {
            var camera=host.MeasurementCamera;
            if(camera==null)camera=Camera.main;
            string map="unavailable";
            try{var world=Singleton<GameWorld>.Instantiated?Singleton<GameWorld>.Instance:null;if(world!=null&&!string.IsNullOrEmpty(world.LocationId))map=world.LocationId;}catch{}
            using(var writer=new StreamWriter(outputFile+".benchmark-meta.txt"))
            {
                writer.WriteLine("plugin_version="+PluginInfo.Version);
                writer.WriteLine("assembly_mvid="+typeof(Plugin).Assembly.ManifestModule.ModuleVersionId);
                writer.WriteLine("config_sha256="+VisibilityEngine.CensusConfigSha256(host));
                writer.WriteLine("map="+map);
                writer.WriteLine("camera_position="+(camera==null?"unavailable":N(camera.transform.position.x)+","+N(camera.transform.position.y)+","+N(camera.transform.position.z)));
                writer.WriteLine("camera_rotation="+(camera==null?"unavailable":N(camera.transform.rotation.x)+","+N(camera.transform.rotation.y)+","+N(camera.transform.rotation.z)+","+N(camera.transform.rotation.w)));
                writer.WriteLine("camera_fov="+(camera==null?"unavailable":N(camera.fieldOfView)));
                writer.WriteLine("screen="+Screen.width+"x"+Screen.height);
                writer.WriteLine("matched_arm_seconds="+(matched==null?"0":matched.ArmSeconds.ToString(CultureInfo.InvariantCulture)));
                writer.WriteLine("matched_warmup_seconds="+(matched==null?"0":matched.WarmupSeconds.ToString(CultureInfo.InvariantCulture)));
                writer.WriteLine("matched_repeats="+(matched==null?"0":matched.Repeats.ToString(CultureInfo.InvariantCulture)));
                writer.WriteLine("arm_schedule="+(matched?.Schedule??""));
                writer.WriteLine("arms_sidecar="+(matched==null?"":Path.GetFileName(outputFile+".arms.csv")));
                writer.WriteLine("wait_for_present_marker="+render.WaitForPresentMarker);
                cpu.WriteMetadata(writer);
                writer.WriteLine("arm_clock=unscaled realtime; starts only when target mode is active; transition/preparation frames omitted");
                writer.WriteLine("target_frame_rate="+Application.targetFrameRate+"; vsync_count="+QualitySettings.vSyncCount+"; refresh_rate="+Screen.currentResolution.refreshRateRatio.value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                writer.WriteLine("config_policy="+VisibilityEngine.CensusPolicy(host));
            }
        }
        internal void Sample(TestMode mode,VisibilityEngine engine,bool debug,bool overlay)
        {
            if(!Active)return;
            cpu.Sample(out long mainThreadKcycles,out long renderThreadKcycles,out long jobWorkerKcycles,out long processKcycles);
            double now=Time.realtimeSinceStartupAsDouble;
            if(matched!=null&&!host.RaidReady){Stop("raid ended");return;}
            bool wasReady=captureClock.Ready,wasPaused=captureClock.Paused;
            captureClock.Tick(now,host.BenchmarkUiOpen);
            if(wasPaused!=captureClock.Paused)host.Diagnostic("Benchmark "+(captureClock.Paused?"paused: ConfigurationManager opened.":"resumed: ConfigurationManager closed; next 2 s flagged uiOpen."));
            if(!captureClock.Ready){UpdateProgress(now,false);return;}
            if(!wasReady&&matched!=null)host.RequestBenchmarkMode(matched.Target==TestMode.D);
            if(!AdvanceMatched(now)){if(Active)UpdateProgress(now,false);return;}
            UpdateProgress(now,false);
            if(count==rows.Length){Stop("capture storage full");return;}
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
            value.rejection=engine?.Rejection??"none";value.sourceTranslation=engine?.SourceTranslation??0;
            value.sourceRotation=engine?.SourceRotation??0;value.sourceProjectionDelta=engine?.SourceProjectionDelta??0;value.classificationResets=engine?.ClassificationResets??0;
            value.incrementalPoseResults=engine?.IncrementalPoseResults??0;value.staleExpiryRestores=engine?.StaleExpiryRestores??0;
            value.confirmationVisits=engine?.ConfirmationVisits??0;value.startupSuppressed=engine?.StartupSuppressed??0;
            value.decodeSetup=engine?.DecodeSetupMs??0;value.packedScan=engine?.PackedScanMs??0;value.classification=engine?.ClassificationMs??0;
            value.confirmation=engine?.ConfirmationMs??0;value.diagnosticDecode=engine?.DiagnosticDecodeMs??0;value.restore=engine?.RestoreMs??0;value.hideApply=engine?.HideApplyMs??0;
            value.actionableRenderers=engine?.ActionableRenderers??0;value.scannedWords=engine?.ScannedWords??0;
            value.scanPath=engine?.ScanPath??-1;value.scanForcedWords=engine?.ScanForcedWords??0;
            value.queryInterval=engine?.CurrentQueryInterval??1;value.querySubmitted=engine?.SubmittedThisFrame??false;value.cadenceSkipped=engine?.CadenceSkipped??0;
            value.gpuMaskQueries=engine?.GpuMaskQueries??0;value.gpuMaskFallbacks=engine?.GpuMaskFallbacks??0;
            value.phaseCoverageReady=engine?.PhaseCoverageReady??true;value.phaseCoverageHolds=engine?.PhaseCoverageHolds??0;
            value.sourceJitterPhase=engine?.SourceJitterPhase??-1;value.sourceJitterPhases=engine?.SourceJitterPhases??1;value.changeDetectionMode=engine?.CurrentChangeDetection??0;
            value.scanRepairWords=engine?.ScanRepairWords??0;value.tinyHoleHeldVisible=engine?.TinyHoleHeldVisible??0;value.tinyHoleViewResets=engine?.TinyHoleViewResets??0;
            value.stagedSnapshotPath=engine?.StagedSnapshotPath??false;value.snapshotSourceToken=engine?.SnapshotSourceToken??0;value.snapshotSliceIndex=engine?.SnapshotSliceIndex??0;value.snapshotSliceCount=engine?.SnapshotSliceCount??1;value.snapshotDepthBytes=engine?.SnapshotDepthBytes??0;
            value.stagedHideBudget=engine?.StagedHideBudget??0;
            value.shadowExperiment=host.ShadowExperimentState;shadows.Sample(count);
            render.Sample(count);value.armLabel=matched?.Label??"";value.armWarmup=matched?.Warmup(now)??false;
            value.mainThreadKcycles=mainThreadKcycles;value.renderThreadKcycles=renderThreadKcycles;value.jobWorkerKcycles=jobWorkerKcycles;value.processKcycles=processKcycles;value.uiOpen=captureClock.UiOpen;
            value.behindHidden=engine?.BehindHiddenCount??0;value.behindQueued=engine?.BehindQueuedTotal??0;value.behindApplied=engine?.BehindAppliedTotal??0;value.behindRevealed=engine?.BehindRevealedTotal??0;value.pcGateHidden=engine?.PcGateHidden??0;
            value.metricRow=Plugin.SampleRuntimeMeasurement(Time.frameCount,(int)mode,engine);
            rows[count++]=value;
        }
        internal void AbortMatched(string reason)
        {
            if(matched!=null)Stop(reason);
        }
        internal void Stop(string reason="user stop")
        {
            if(!Active)return;Active=false;double now=Time.realtimeSinceStartupAsDouble;cpu.Dispose();draws.Dispose();batches.Dispose();shadows.Dispose();render.Dispose();
            bool restore=matched!=null,complete=reason=="matched schedule complete"||(!restore&&reason=="user stop");
            if(matched?.Running==true)host.Diagnostic("Benchmark arm "+matched.Label+" ended: "+reason+".");
            matched?.Close(now);var arms=matched;matched=null;
            if(restore)host.RequestBenchmarkMode(originalHiZ);
            Plugin.StopRuntimeMeasurement(host);
            string file=outputFile;
            try
            {
            using(var writer=new StreamWriter(file+".benchmark-meta.txt",true))cpu.WriteNotes(writer);
            if(arms!=null)
            {
                using(var writer=new StreamWriter(file+".arms.csv"))
                {
                    writer.WriteLine("label,completed,paused,startUtc,warmupEndUtc,endUtc");
                    foreach(var window in arms.Windows)writer.WriteLine(string.Join(",",window.Label,window.Completed?1:0,window.Paused?1:0,ArmUtc(window.Start),ArmUtc(window.WarmupEnd),ArmUtc(window.End)));
                }
            }
            using(var writer=new StreamWriter(file))
            {
                writer.Write("frame,mode,modeAgeFrames,frameMs,cpuMainMs,cpuRenderMs,gpuFrameMs,drawCalls,batches,prepMs,consumeMs,callbackMs,hizMs,queryMs,readbackAge,treesSuppressed,meshesSuppressed,panesSuppressed,accepted,rejected,busyDrops,readbackErrors,debugVisible,overlay,decodeMs,applyMs,applyOperations,stateWrites,gameplayCallbacks,otherCallbacks,otherRestorations,otherRestoredRenderers,lastOtherRestoreMs,frozen,newHides,newRestores,hideTransitions,restoreTransitions,changedRenderers,decodedWords,externalRetries,pendingAdmissions,nativeJitterCycle,effectiveConfirmation,depthFlipY,pendingHides,externalDisabledChecks,dynamicRenderers,coverageSafetyMs,coverageInvalidations,dynamicCapacityDrops,coverageRestorations,coverageAuditChecks,distantDetailPolicy,distantDetailMinDistance,distantDetailMaxDiameterPixels,distantDetailMaxVisibleAreaPixels,detailDisplayWidth,detailDisplayHeight,rejectionReason,sourceTranslationMetres,sourceRotationDegrees,sourceProjectionDelta,classificationResets,incrementalPoseResults,staleExpiryRestores,confirmationVisits,startupSuppressed,decodeSetupMs,packedScanMs,classificationMs,confirmationMs,diagnosticDecodeMs,restoreMs,hideApplyMs,actionableRenderers,scannedWords,scanPath,scanForcedWords,queryInterval,sourceJitterPhase,sourceJitterPhases,cadenceSkipped,gpuMaskQueries,gpuMaskFallbacks,phaseCoverageHolds,querySubmitted,phaseCoverageReady,changeDetectionMode,scanRepairWords,tinyHoleHeldVisible,tinyHoleViewResets,"+RuntimeMetrics.CsvHeader+",stagedSnapshotPath,snapshotSourceToken,snapshotSliceIndex,snapshotSliceCount,snapshotDepthBytes,stagedHideBudget");
                writer.Write(",shadowExperiment");shadows.WriteHeader(writer);render.WriteHeader(writer);WriteTailHeader(writer);writer.WriteLine();
                for(int i=0;i<count;i++)
                {
                    var r=rows[i];writer.Write(string.Join(",",r.frame,((TestMode)r.mode).ToString(),r.modeAge,N(r.dt),N(r.cpuMain),N(r.cpuRender),N(r.gpuFrame),r.draws,r.batches,N(r.prep),N(r.consume),N(r.callback),N(r.hiz),N(r.query),r.age,r.trees,r.meshes,r.panes,r.accepted,r.rejected,r.busy,r.errors,r.debug?1:0,r.overlay?1:0,N(r.decode),N(r.apply),r.applyOperations,r.writes,r.gameplayCallbacks,r.otherCallbacks,r.otherRestorations,r.otherRestoredRenderers,N(r.lastOtherRestore),r.frozen?1:0,r.newHides,r.newRestores,r.hideTransitions,r.restoreTransitions,r.changedRenderers,r.decodedWords,r.externalRetries,r.pendingAdmissions,r.nativeJitterCycle,r.effectiveConfirmation,r.flipY?1:0,r.pendingHides,r.disabledChecks,r.dynamicRenderers,N(r.coverageMs),r.coverageInvalidations,r.capacityDrops,r.coverageRestorations,r.coverageAuditChecks,r.detailPolicy,N(r.detailDistance),N(r.detailDiameter),N(r.detailVisibleArea),r.detailDisplayWidth,r.detailDisplayHeight,r.rejection,N(r.sourceTranslation),N(r.sourceRotation),N(r.sourceProjectionDelta),r.classificationResets,r.incrementalPoseResults,r.staleExpiryRestores,r.confirmationVisits,r.startupSuppressed,N(r.decodeSetup),N(r.packedScan),N(r.classification),N(r.confirmation),N(r.diagnosticDecode),N(r.restore),N(r.hideApply),r.actionableRenderers,r.scannedWords,r.scanPath,r.scanForcedWords,r.queryInterval,r.sourceJitterPhase,r.sourceJitterPhases,r.cadenceSkipped,r.gpuMaskQueries,r.gpuMaskFallbacks,r.phaseCoverageHolds,r.querySubmitted?1:0,r.phaseCoverageReady?1:0,r.changeDetectionMode,r.scanRepairWords,r.tinyHoleHeldVisible,r.tinyHoleViewResets)+","+metrics.CsvRow(r.metricRow)+","+string.Join(",",r.stagedSnapshotPath?1:0,r.snapshotSourceToken,r.snapshotSliceIndex,r.snapshotSliceCount,r.snapshotDepthBytes,r.stagedHideBudget));
                    writer.Write(',');writer.Write(r.shadowExperiment);shadows.WriteRow(writer,i);render.WriteRow(writer,i);writer.Write(',');writer.Write(r.armLabel);writer.Write(',');writer.Write(r.armWarmup?1:0);
                    ThreadCpuRecorders.WriteRow(writer,r.mainThreadKcycles,r.renderThreadKcycles,r.jobWorkerKcycles,r.processKcycles);writer.Write(',');writer.Write(r.uiOpen?1:0);
                    writer.Write(',');writer.Write(r.behindHidden);writer.Write(',');writer.Write(r.behindQueued);writer.Write(',');writer.Write(r.behindApplied);writer.Write(',');writer.Write(r.behindRevealed);writer.Write(',');writer.WriteLine(r.pcGateHidden);
                }
            }
            }
            catch(Exception error)
            {
                metrics=null;progressText="aborted: saving benchmark failed: "+error.Message+"; output "+file+" may be incomplete";progressExpires=Time.realtimeSinceStartupAsDouble+10;
                host.ReportBenchmarkProgress(progressText,true);throw;
            }
            metrics=null;
            progressText=BenchmarkProgress.Finished(Time.realtimeSinceStartupAsDouble-captureStarted,file,reason,complete);progressExpires=Time.realtimeSinceStartupAsDouble+10;
            host.ReportBenchmarkProgress(progressText,true);
        }
        internal static void WriteTailHeader(TextWriter writer)
        {writer.Write(",armLabel,armWarmup");ThreadCpuRecorders.WriteHeader(writer);writer.Write(",uiOpen,behindHidden,behindQueued,behindApplied,behindRevealed,pcGateHidden");}
        void UpdateProgress(double now,bool force)
        {
            string phase=!captureClock.Ready?(captureClock.CountdownSeconds>0?"countdown":"menu"):captureClock.Paused?"paused":matched==null?"plain":!matched.Running?"waiting":matched.Warmup(now)?"warmup":"arm";
            bool changed=force||phase!=progressPhase;
            if(!changed&&now<nextProgress)return;
            string text;
            if(!captureClock.Ready)text=captureClock.CountdownSeconds>0?BenchmarkProgress.Countdown(captureClock.CountdownSeconds):"Close ConfigurationManager to start benchmark";
            else if(captureClock.Paused)text="Benchmark paused: ConfigurationManager open"+(matched==null?"":"; arm "+matched.Label);
            else if(matched==null)text=BenchmarkProgress.Plain(captureClock.Elapsed(now),count);
            else if(!matched.Running)text=BenchmarkProgress.Waiting(matched.Label);
            else text=BenchmarkProgress.Matched(matched.Label,matched.Ordinal,matched.Count,matched.Elapsed(now),matched.ArmSeconds,matched.WarmupSeconds);
            host.ReportBenchmarkProgress(text,false);
            // Phase notifications are immediate; the IMGUI string refresh stays at most once a second.
            if(now>=nextProgress){progressText=text;nextProgress=now+1;}
            progressPhase=phase;
        }
        internal void DrawProgress()
        {
            if(Event.current.type!=EventType.Repaint||progressText.Length==0||(!Active&&Time.realtimeSinceStartupAsDouble>=progressExpires))return;
            if(progressStyle==null)progressStyle=new GUIStyle(GUI.skin.box){alignment=TextAnchor.MiddleCenter,fontSize=16,wordWrap=true};
            float width=Math.Min(900,Screen.width-24);
            int depth=GUI.depth;GUI.depth=-10000;
            try{GUI.Box(new Rect((Screen.width-width)*.5f,12,width,52),progressText,progressStyle);}
            finally{GUI.depth=depth;}
        }
        string ArmUtc(double time)=>double.IsNaN(time)?"":anchorUtc.AddSeconds(time-anchorRealtime).ToString("O",CultureInfo.InvariantCulture);
        static string N(double n)=>n.ToString("R",CultureInfo.InvariantCulture);
    }
    // Pure clock/state model: labels are allocated once, never by the frame sampler.
    internal sealed class MatchedArmSchedule
    {
        internal readonly struct ArmWindow
        {
            internal readonly string Label;
            internal readonly double Start,WarmupEnd,End;
            internal readonly bool Completed,Paused;
            internal ArmWindow(string label,double start,double warmupEnd,double end,bool completed,bool paused)
            {Label=label;Start=start;WarmupEnd=warmupEnd;End=end;Completed=completed;Paused=paused;}
        }
        internal readonly List<ArmWindow> Windows;
        readonly string[] labels;
        int index;
        double startedAt,pausedAt=double.NaN;
        double openStart,openWarmupEnd=double.NaN;
        bool openPaused;
        internal int ArmSeconds { get; }
        internal int WarmupSeconds { get; }
        internal int Repeats { get; }
        internal string Schedule { get; }
        internal bool Running { get; private set; }
        internal bool Complete=>index==labels.Length;
        internal TestMode Target=>Complete||index%4==0||index%4==3?TestMode.A:TestMode.D;
        internal string Label=>Complete?"":labels[index];
        internal string PreviousLabel=>index==0?"":labels[index-1];
        internal int Ordinal=>index+1;
        internal int Count=>labels.Length;
        internal MatchedArmSchedule(int armSeconds,int warmupSeconds,int repeats)
        {
            ArmSeconds=Math.Max(10,Math.Min(600,armSeconds));WarmupSeconds=Math.Max(0,Math.Min(ArmSeconds,Math.Min(120,warmupSeconds)));Repeats=Math.Max(1,Math.Min(10,repeats));
            labels=new string[Repeats*4];
            Windows=new List<ArmWindow>(labels.Length*2);
            for(int i=0;i<labels.Length;i++)labels[i]=(i%4==0||i%4==3?"A":"D")+(i/4*2+(i%4==0||i%4==1?1:2)).ToString(CultureInfo.InvariantCulture);
            Schedule=string.Join(",",labels);
        }
        internal double Elapsed(double now)=>Running?Math.Max(0,(double.IsNaN(pausedAt)?now:pausedAt)-startedAt):0;
        internal bool Warmup(double now)=>Running&&Elapsed(now)<WarmupSeconds;
        internal bool Tick(double now,bool targetActive)=>Tick(now,targetActive,false);
        internal bool Tick(double now,bool targetActive,bool paused)
        {
            if(Complete)return false;
            if(!targetActive){Close(now);return false;}
            if(!Running)
            {
                if(paused)return false;
                startedAt=now;Running=true;pausedAt=double.NaN;openStart=now;openWarmupEnd=double.NaN;openPaused=false;
            }
            if(paused){openPaused=true;if(double.IsNaN(pausedAt))pausedAt=now;return false;}
            if(!double.IsNaN(pausedAt)){startedAt+=now-pausedAt;pausedAt=double.NaN;}
            if(double.IsNaN(openWarmupEnd)&&Elapsed(now)>=WarmupSeconds)openWarmupEnd=now;
            if(Elapsed(now)<ArmSeconds)return false;
            EndWindow(now,true);index++;return true;
        }
        internal void Close(double now)
        {
            if(Running)EndWindow(now,false);
        }
        void EndWindow(double now,bool completed)
        {
            Windows.Add(new ArmWindow(Label,openStart,openWarmupEnd,now,completed,openPaused));
            Running=false;pausedAt=double.NaN;
        }
    }
    // Menu and capture clocks deliberately use unscaled realtime rather than frame count.
    internal sealed class BenchmarkCaptureClock
    {
        double countdownAt=double.NaN,startedAt,pausedAt=double.NaN,pausedSeconds,uiUntil;
        internal bool Ready { get; private set; }
        internal bool Paused { get; private set; }
        internal bool UiOpen { get; private set; }
        internal int CountdownSeconds { get; private set; }
        internal double Elapsed(double now)=>Ready?Math.Max(0,(Paused?pausedAt:now)-startedAt-pausedSeconds):0;
        internal void Tick(double now,bool menuOpen)
        {
            if(!Ready)
            {
                if(menuOpen){countdownAt=double.NaN;CountdownSeconds=0;return;}
                if(double.IsNaN(countdownAt))countdownAt=now;
                CountdownSeconds=(int)Math.Max(0,Math.Ceiling(5-(now-countdownAt)));
                if(CountdownSeconds>0)return;
                Ready=true;startedAt=now;
            }
            if(menuOpen&&!Paused){pausedAt=now;Paused=true;}
            else if(!menuOpen&&Paused){pausedSeconds+=now-pausedAt;Paused=false;uiUntil=now+2;}
            UiOpen=menuOpen||now<uiUntil;
        }
    }
    internal static class BenchmarkProgress
    {
        static string Seconds(double seconds)=>Math.Max(0,(int)Math.Floor(seconds)).ToString(CultureInfo.InvariantCulture);
        internal static string Matched(string label,int ordinal,int total,double elapsed,int duration,int warmup)
        {
            bool warming=elapsed<warmup;
            return "arm "+label+" ("+ordinal.ToString(CultureInfo.InvariantCulture)+"/"+total.ToString(CultureInfo.InvariantCulture)+") "+(warming?"warm-up ":"")+Seconds(Math.Min(elapsed,warming?warmup:duration))+"/"+(warming?warmup:duration).ToString(CultureInfo.InvariantCulture)+" s";
        }
        internal static string Plain(double elapsed,int rows)=>"Capturing: "+Seconds(elapsed)+" s, "+rows.ToString(CultureInfo.InvariantCulture)+" rows";
        internal static string Waiting(string label)=>"waiting for "+(label.StartsWith("D",StringComparison.Ordinal)?"Hi-Z":"vanilla")+" activation for "+label;
        internal static string Countdown(int seconds)=>"closing menu detected, starting in "+seconds.ToString(CultureInfo.InvariantCulture)+"…";
        internal static string Finished(double elapsed,string file,string reason,bool complete)
        {
            int seconds=Math.Max(0,(int)Math.Floor(elapsed));
            return (complete?"done in "+(seconds/60).ToString(CultureInfo.InvariantCulture)+"m"+(seconds%60).ToString("D2",CultureInfo.InvariantCulture)+"s":"aborted: "+reason)+"; saved "+file;
        }
    }
}
