using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Comfort.Common;
using EFT;
using Unity.Profiling;
using UnityEngine;
using static FuckThisCulling.DiagnosticFormat;

namespace FuckThisCulling
{
    // Fixed recording storage. Counters, frame timing capture and disk output are
    // completely inactive unless the user starts frame CSV capture in Controls.
    internal sealed class Benchmark
    {
        const int Capacity=72000;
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
            // Held as double so the CSV keeps the widened-float text it has always had.
            internal double detailDistance,detailDiameter,detailVisibleArea;
            internal string rejection;internal double sourceTranslation,sourceRotation,sourceProjectionDelta;internal long classificationResets;
            internal long incrementalPoseResults,staleExpiryRestores;internal int confirmationVisits,startupSuppressed;
            internal double decodeSetup,packedScan,classification,confirmation,diagnosticDecode,restore,hideApply;
            internal int actionableRenderers,scannedWords,scanRepairWords,tinyHoleHeldVisible;internal long tinyHoleViewResets;
            internal int scanPath,scanForcedWords;
            internal long gpuMaskQueries;
            internal bool querySubmitted;
            internal int metricRow;
            internal string armLabel;
            internal bool armWarmup;
            internal long mainThreadKcycles,renderThreadKcycles,jobWorkerKcycles,processKcycles;
            internal bool uiOpen;
            internal int behindHidden,pcGateHidden;internal long behindQueued,behindApplied,behindRevealed;
        }
        // The CSV header and every row are generated from Columns, one ordered table, so they cannot drift apart.
        // Cells never write a leading delimiter; a group (recorder or metrics block) writes its own leading delimiters.
        delegate void CellWriter(TextWriter writer,in Row row);
        delegate void GroupWriter(Benchmark benchmark,TextWriter writer,int index,in Row row,bool header);
        delegate int IntOf(in Row row);
        delegate long LongOf(in Row row);
        delegate double DoubleOf(in Row row);
        delegate bool BoolOf(in Row row);
        delegate string TextOf(in Row row);
        readonly struct Column
        {
            internal readonly string Name;internal readonly CellWriter Cell;internal readonly GroupWriter Group;
            internal Column(string name,CellWriter cell,GroupWriter group){Name=name;Cell=cell;Group=group;}
        }
        static Column Int(string name,IntOf get)=>new Column(name,(TextWriter writer,in Row row)=>writer.Write(get(in row).ToString(CultureInfo.InvariantCulture)),null);
        static Column Long(string name,LongOf get)=>new Column(name,(TextWriter writer,in Row row)=>writer.Write(get(in row).ToString(CultureInfo.InvariantCulture)),null);
        static Column Dbl(string name,DoubleOf get)=>new Column(name,(TextWriter writer,in Row row)=>writer.Write(R(get(in row))),null);
        static Column Flag(string name,BoolOf get)=>new Column(name,(TextWriter writer,in Row row)=>writer.Write(get(in row)?'1':'0'),null);
        static Column Text(string name,TextOf get)=>new Column(name,(TextWriter writer,in Row row)=>writer.Write(get(in row)),null);
        static Column Block(GroupWriter write)=>new Column(null,null,write);
        static readonly Column[] Columns=BuildColumns();
        // Everything from armLabel on: the part a matched run appends after the recorder blocks.
        static readonly int TailStart=Array.FindIndex(Columns,column=>column.Name=="armLabel");
        static Column[] BuildColumns()=>new[]
        {
            Int("frame",(in Row r)=>r.frame),
            Text("mode",(in Row r)=>((TestMode)r.mode).ToString()),
            Int("modeAgeFrames",(in Row r)=>r.modeAge),
            Dbl("frameMs",(in Row r)=>r.dt),
            Dbl("cpuMainMs",(in Row r)=>r.cpuMain),
            Dbl("cpuRenderMs",(in Row r)=>r.cpuRender),
            Dbl("gpuFrameMs",(in Row r)=>r.gpuFrame),
            Long("drawCalls",(in Row r)=>r.draws),
            Long("batches",(in Row r)=>r.batches),
            Dbl("prepMs",(in Row r)=>r.prep),
            Dbl("consumeMs",(in Row r)=>r.consume),
            Dbl("callbackMs",(in Row r)=>r.callback),
            Dbl("hizMs",(in Row r)=>r.hiz),
            Dbl("queryMs",(in Row r)=>r.query),
            Int("readbackAge",(in Row r)=>r.age),
            Int("treesSuppressed",(in Row r)=>r.trees),
            Int("meshesSuppressed",(in Row r)=>r.meshes),
            Int("panesSuppressed",(in Row r)=>r.panes),
            Long("accepted",(in Row r)=>r.accepted),
            Long("rejected",(in Row r)=>r.rejected),
            Long("busyDrops",(in Row r)=>r.busy),
            Long("readbackErrors",(in Row r)=>r.errors),
            Flag("debugVisible",(in Row r)=>r.debug),
            Flag("overlay",(in Row r)=>r.overlay),
            Dbl("decodeMs",(in Row r)=>r.decode),
            Dbl("applyMs",(in Row r)=>r.apply),
            Int("applyOperations",(in Row r)=>r.applyOperations),
            Long("stateWrites",(in Row r)=>r.writes),
            Long("gameplayCallbacks",(in Row r)=>r.gameplayCallbacks),
            Long("otherCallbacks",(in Row r)=>r.otherCallbacks),
            Long("otherRestorations",(in Row r)=>r.otherRestorations),
            Long("otherRestoredRenderers",(in Row r)=>r.otherRestoredRenderers),
            Dbl("lastOtherRestoreMs",(in Row r)=>r.lastOtherRestore),
            Flag("frozen",(in Row r)=>r.frozen),
            Int("newHides",(in Row r)=>r.newHides),
            Int("newRestores",(in Row r)=>r.newRestores),
            Long("hideTransitions",(in Row r)=>r.hideTransitions),
            Long("restoreTransitions",(in Row r)=>r.restoreTransitions),
            Int("changedRenderers",(in Row r)=>r.changedRenderers),
            Int("decodedWords",(in Row r)=>r.decodedWords),
            Int("externalRetries",(in Row r)=>r.externalRetries),
            Int("pendingAdmissions",(in Row r)=>r.pendingAdmissions),
            Int("nativeJitterCycle",(in Row r)=>r.nativeJitterCycle),
            Int("effectiveConfirmation",(in Row r)=>r.effectiveConfirmation),
            Flag("depthFlipY",(in Row r)=>r.flipY),
            Int("pendingHides",(in Row r)=>r.pendingHides),
            Int("externalDisabledChecks",(in Row r)=>r.disabledChecks),
            Int("dynamicRenderers",(in Row r)=>r.dynamicRenderers),
            Dbl("coverageSafetyMs",(in Row r)=>r.coverageMs),
            Long("coverageInvalidations",(in Row r)=>r.coverageInvalidations),
            Long("dynamicCapacityDrops",(in Row r)=>r.capacityDrops),
            Long("coverageRestorations",(in Row r)=>r.coverageRestorations),
            Int("coverageAuditChecks",(in Row r)=>r.coverageAuditChecks),
            Int("distantDetailPolicy",(in Row r)=>r.detailPolicy),
            Dbl("distantDetailMinDistance",(in Row r)=>r.detailDistance),
            Dbl("distantDetailMaxDiameterPixels",(in Row r)=>r.detailDiameter),
            Dbl("distantDetailMaxVisibleAreaPixels",(in Row r)=>r.detailVisibleArea),
            Int("detailDisplayWidth",(in Row r)=>r.detailDisplayWidth),
            Int("detailDisplayHeight",(in Row r)=>r.detailDisplayHeight),
            Text("rejectionReason",(in Row r)=>r.rejection),
            Dbl("sourceTranslationMetres",(in Row r)=>r.sourceTranslation),
            Dbl("sourceRotationDegrees",(in Row r)=>r.sourceRotation),
            Dbl("sourceProjectionDelta",(in Row r)=>r.sourceProjectionDelta),
            Long("classificationResets",(in Row r)=>r.classificationResets),
            Long("incrementalPoseResults",(in Row r)=>r.incrementalPoseResults),
            Long("staleExpiryRestores",(in Row r)=>r.staleExpiryRestores),
            Int("confirmationVisits",(in Row r)=>r.confirmationVisits),
            Int("startupSuppressed",(in Row r)=>r.startupSuppressed),
            Dbl("decodeSetupMs",(in Row r)=>r.decodeSetup),
            Dbl("packedScanMs",(in Row r)=>r.packedScan),
            Dbl("classificationMs",(in Row r)=>r.classification),
            Dbl("confirmationMs",(in Row r)=>r.confirmation),
            Dbl("diagnosticDecodeMs",(in Row r)=>r.diagnosticDecode),
            Dbl("restoreMs",(in Row r)=>r.restore),
            Dbl("hideApplyMs",(in Row r)=>r.hideApply),
            Int("actionableRenderers",(in Row r)=>r.actionableRenderers),
            Int("scannedWords",(in Row r)=>r.scannedWords),
            Int("scanPath",(in Row r)=>r.scanPath),
            Int("scanForcedWords",(in Row r)=>r.scanForcedWords),
            Long("gpuMaskQueries",(in Row r)=>r.gpuMaskQueries),
            Flag("querySubmitted",(in Row r)=>r.querySubmitted),
            Int("scanRepairWords",(in Row r)=>r.scanRepairWords),
            Int("tinyHoleHeldVisible",(in Row r)=>r.tinyHoleHeldVisible),
            Long("tinyHoleViewResets",(in Row r)=>r.tinyHoleViewResets),
            Block((Benchmark b,TextWriter w,int i,in Row r,bool header)=>{w.Write(',');w.Write(header?RuntimeMetrics.CsvHeader:b.metrics.CsvRow(r.metricRow));}),
            Block((Benchmark b,TextWriter w,int i,in Row r,bool header)=>{if(header)b.shadows.WriteHeader(w);else b.shadows.WriteRow(w,i);}),
            Block((Benchmark b,TextWriter w,int i,in Row r,bool header)=>{if(header)b.render.WriteHeader(w);else b.render.WriteRow(w,i);}),
            Text("armLabel",(in Row r)=>r.armLabel),
            Flag("armWarmup",(in Row r)=>r.armWarmup),
            Block((Benchmark b,TextWriter w,int i,in Row r,bool header)=>{if(header)ThreadCpuRecorders.WriteHeader(w);else ThreadCpuRecorders.WriteRow(w,r.mainThreadKcycles,r.renderThreadKcycles,r.jobWorkerKcycles,r.processKcycles);}),
            Flag("uiOpen",(in Row r)=>r.uiOpen),
            Int("behindHidden",(in Row r)=>r.behindHidden),
            Long("behindQueued",(in Row r)=>r.behindQueued),
            Long("behindApplied",(in Row r)=>r.behindApplied),
            Long("behindRevealed",(in Row r)=>r.behindRevealed),
            Int("pcGateHidden",(in Row r)=>r.pcGateHidden)
        };
        readonly Plugin host; readonly FrameTiming[] timing=new FrameTiming[1];
        // Row storage and the recorders exist only for the duration of a capture (Start to the end of Stop).
        Row[] rows;ShadowRecorders shadows;RenderRecorders render;ThreadCpuRecorders cpu;
        int count,lastMode=-1,modeStart; ProfilerRecorder draws,batches; string start;
        RuntimeMetrics metrics;string outputFile;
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
            outputFile=Path.Combine(ModPaths.EnsureCaptures(),"runtime-"+start+".csv");
            metrics=Plugin.StartRuntimeMeasurement(outputFile+".metrics.csv","Benchmark; classification="+(Application.isEditor?"editor-actual-plugin":"normal-client")+"; LateUpdate sample; legacy last-call columns retained",host);
            rows=new Row[Capacity];shadows=new ShadowRecorders();render=new RenderRecorders();cpu=new ThreadCpuRecorders();
            try
            {
                draws=ProfilerRecorders.Open(ProfilerCategory.Render,"Draw Calls Count");batches=ProfilerRecorders.Open(ProfilerCategory.Render,"Batches Count");
                shadows.Start(outputFile);render.Start();cpu.Start();WriteMetadata();
            }
            catch(Exception error)
            {
                cpu.Dispose();draws.Dispose();batches.Dispose();shadows.Dispose();render.Dispose();ReleaseStorage();Plugin.StopRuntimeMeasurement(host);metrics=null;
                progressText="aborted: benchmark start failed: "+error.Message;progressExpires=Time.realtimeSinceStartupAsDouble+10;
                host.ReportBenchmarkProgress(progressText,true);throw;
            }
            Active=true;UpdateProgress(captureStarted,true);
        }
        void ReleaseStorage()
        {rows=null;shadows=null;render=null;cpu=null;}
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
            try{var world=Singleton<GameWorld>.Instantiated?Singleton<GameWorld>.Instance:null;if(world!=null&&!string.IsNullOrEmpty(world.LocationId))map=world.LocationId;}
            catch(Exception error){Log.InfoOnce("benchmark-map","Benchmark metadata: map unavailable ("+error.GetType().Name+": "+error.Message+")");}
            using(var writer=new StreamWriter(outputFile+".benchmark-meta.txt"))
            {
                writer.WriteLine("plugin_version="+PluginInfo.Version);
                writer.WriteLine("assembly_mvid="+typeof(Plugin).Assembly.ManifestModule.ModuleVersionId);
                writer.WriteLine("config_sha256="+VisibilityEngine.CensusConfigSha256(host));
                writer.WriteLine("map="+map);
                writer.WriteLine("camera_position="+(camera==null?"unavailable":R(camera.transform.position.x)+","+R(camera.transform.position.y)+","+R(camera.transform.position.z)));
                writer.WriteLine("camera_rotation="+(camera==null?"unavailable":R(camera.transform.rotation.x)+","+R(camera.transform.rotation.y)+","+R(camera.transform.rotation.z)+","+R(camera.transform.rotation.w)));
                writer.WriteLine("camera_fov="+(camera==null?"unavailable":R(camera.fieldOfView)));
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
            value.querySubmitted=engine?.SubmittedThisFrame??false;value.gpuMaskQueries=engine?.GpuMaskQueries??0;
            value.scanRepairWords=engine?.ScanRepairWords??0;value.tinyHoleHeldVisible=engine?.TinyHoleHeldVisible??0;value.tinyHoleViewResets=engine?.TinyHoleViewResets??0;
            shadows.Sample(count);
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
            if(!Active)return;Active=false;
            try
            {
            double now=Time.realtimeSinceStartupAsDouble;cpu.Dispose();draws.Dispose();batches.Dispose();shadows.Dispose();render.Dispose();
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
                    for(int c=0;c<Columns.Length;c++)WriteColumnHeader(writer,this,c);
                    writer.WriteLine();
                    for(int i=0;i<count;i++)WriteRow(writer,i);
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
            finally{ReleaseStorage();}
        }
        static void WriteColumnHeader(TextWriter writer,Benchmark benchmark,int column)
        {
            var entry=Columns[column];
            if(entry.Group!=null){entry.Group(benchmark,writer,-1,default(Row),true);return;}
            if(column>0)writer.Write(',');
            writer.Write(entry.Name);
        }
        void WriteRow(TextWriter writer,int index)
        {
            ref readonly Row row=ref rows[index];
            for(int c=0;c<Columns.Length;c++)
            {
                var entry=Columns[c];
                if(entry.Group!=null){entry.Group(this,writer,index,in row,false);continue;}
                if(c>0)writer.Write(',');
                entry.Cell(writer,in row);
            }
            writer.WriteLine();
        }
        // The columns a matched run appends after the recorder blocks, with their leading delimiter.
        internal static void WriteTailHeader(TextWriter writer)
        {for(int c=TailStart;c<Columns.Length;c++)WriteColumnHeader(writer,null,c);}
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
