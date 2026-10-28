// Method-body snippet; execute only on explicit request through Invoke-Bridge.ps1 -Snippet <this path>.
// SetData("FuckThisCulling.MeasurementOverheadNext", new Dictionary<string,object> {
// {"label","customs-overhead-off-01"},{"detailed",false},{"durationSeconds",25.0},{"warmupSeconds",5.0}}).
// One bounded stationary Editor CPU arm. Benchmark stays OFF in BOTH arms. No extra Camera.Render.
// State: FuckThisCulling.MeasurementOverhead; statusReader Func<string>, requestStop Action, restore Action.
const string root="@@OUT@@/measurement";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
const int capacity=60000;
foreach(string key in new[]{"FuckThisCulling.MeasurementCapture","FuckThisCulling.MeasurementOverhead"}){
    var existing=AppDomain.CurrentDomain.GetData(key) as Dictionary<string,object>;
    if(existing!=null&&existing.ContainsKey("active")&&(bool)existing["active"])throw new InvalidOperationException("Active capture/control: "+key);
}
if(!EditorApplication.isPlaying||!EditorApplication.isPaused||EditorApplication.isCompiling||EditorApplication.isUpdating)throw new InvalidOperationException("Paused, idle Play Mode required");
var loader=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementPlugin") as Dictionary<string,object>;
if(loader==null||!loader.ContainsKey("plugin")||!loader.ContainsKey("go")||!loader.ContainsKey("assembly"))throw new InvalidOperationException("Full owned actual-plugin loader state required");
var plugin=loader["plugin"] as MonoBehaviour;var go=loader["go"] as GameObject;var assembly=loader["assembly"] as Assembly;
if(plugin==null||go==null||plugin.gameObject!=go||plugin.GetType().Assembly!=assembly||!plugin.isActiveAndEnabled)throw new InvalidOperationException("Owned actual plugin is not active");
if(Resources.FindObjectsOfTypeAll<MonoBehaviour>().Any(x=>x!=null&&x!=plugin&&x.GetType().FullName=="FuckThisCulling.Plugin"))throw new InvalidOperationException("Another research plugin exists");
var world=Comfort.Common.Singleton<EFT.GameWorld>.Instantiated?Comfort.Common.Singleton<EFT.GameWorld>.Instance:null;
var game=Comfort.Common.Singleton<EFT.AbstractGame>.Instantiated?Comfort.Common.Singleton<EFT.AbstractGame>.Instance:null;
var camera=Camera.main;
if(world==null||game==null||game.Status.ToString()!="Started"||world.MainPlayer==null||world.MainPlayer.HealthController==null||!world.MainPlayer.HealthController.IsAlive||camera==null||camera.name!="FPS Camera")throw new InvalidOperationException("Started alive FPS-camera raid required");
var player=world.MainPlayer;var startedStatus=game.Status;
var args=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementOverheadNext") as Dictionary<string,object>;
if(args==null||!args.ContainsKey("label")||!args.ContainsKey("detailed"))throw new ArgumentException("Set MeasurementOverheadNext label and detailed first");
foreach(string key in args.Keys)if(!new[]{"label","detailed","durationSeconds","warmupSeconds"}.Contains(key))throw new ArgumentException("Unknown overhead argument: "+key);
string label=(string)args["label"];bool detailed=(bool)args["detailed"];
if(string.IsNullOrWhiteSpace(label)||label=="."||label==".."||label.Length>100||label.Trim()!=label||label.IndexOfAny(System.IO.Path.GetInvalidFileNameChars())>=0||label.Contains("/")||label.Contains("\\"))throw new ArgumentException("Invalid unique local label");
var invariant=System.Globalization.CultureInfo.InvariantCulture;
double duration=args.ContainsKey("durationSeconds")?Convert.ToDouble(args["durationSeconds"],invariant):25;
double warmup=args.ContainsKey("warmupSeconds")?Convert.ToDouble(args["warmupSeconds"],invariant):5;
if(double.IsNaN(duration)||double.IsInfinity(duration)||duration<=0||duration>120||double.IsNaN(warmup)||double.IsInfinity(warmup)||warmup<0||warmup>30)throw new ArgumentException("durationSeconds: (0,120]; warmupSeconds: [0,30]");
// All reflection/expression compilation happens before running frames (or during the paused capture boundary).
Delegate Bind(MethodInfo method,Type delegateType){
    if(method==null)throw new MissingMethodException("Required actual-plugin measurement API absent");
    var ps=delegateType.GetMethod("Invoke").GetParameters().Select(p=>System.Linq.Expressions.Expression.Parameter(p.ParameterType,p.Name)).ToArray();
    int offset=method.IsStatic?0:1;
    var call=System.Linq.Expressions.Expression.Call(method.IsStatic?null:System.Linq.Expressions.Expression.Convert(ps[0],method.DeclaringType),method,method.GetParameters().Select((p,i)=>System.Linq.Expressions.Expression.Convert(ps[i+offset],p.ParameterType)));
    var result=delegateType.GetMethod("Invoke").ReturnType;
    return System.Linq.Expressions.Expression.Lambda(delegateType,result==typeof(void)?(System.Linq.Expressions.Expression)call:System.Linq.Expressions.Expression.Convert(call,result),ps).Compile();
}
Func<T> FieldReader<T>(FieldInfo field,object owner){
    if(field==null)throw new MissingFieldException("Required actual-plugin field absent");
    var access=System.Linq.Expressions.Expression.Field(field.IsStatic?null:System.Linq.Expressions.Expression.Constant(owner,field.DeclaringType),field);
    return System.Linq.Expressions.Expression.Lambda<Func<T>>(System.Linq.Expressions.Expression.Convert(access,typeof(T))).Compile();
}
var type=plugin.GetType();var host=System.Linq.Expressions.Expression.Constant(plugin,type);
var benchmark=type.GetField("benchmark",flags).GetValue(plugin);
if(benchmark==null)throw new InvalidOperationException("Actual Plugin Awake incomplete");
var benchmarkActive=(Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>),benchmark,benchmark.GetType().GetProperty("Active",flags).GetGetMethod(true));
var readMetrics=FieldReader<object>(type.GetField("ActiveRuntimeMeasurement",statics),null);
if(benchmarkActive()||readMetrics()!=null)throw new InvalidOperationException("Benchmark/runtime measurement already active");
foreach(var a in AppDomain.CurrentDomain.GetAssemblies()){
    var other=a.GetType("FuckThisCulling.Plugin");var field=other==null?null:other.GetField("ActiveRuntimeMeasurement",statics);
    if(field!=null&&field.GetValue(null)!=null)throw new InvalidOperationException("Runtime measurement active in loaded assembly: "+a.FullName);
}
var setModeMethod=type.GetMethod("SetMode",flags);var modeArg=System.Linq.Expressions.Expression.Parameter(typeof(int),"mode");
var setMode=System.Linq.Expressions.Expression.Lambda<Action<int>>(System.Linq.Expressions.Expression.Call(host,setModeMethod,System.Linq.Expressions.Expression.Convert(modeArg,setModeMethod.GetParameters()[0].ParameterType)),modeArg).Compile();
var readMode=System.Linq.Expressions.Expression.Lambda<Func<int>>(System.Linq.Expressions.Expression.Convert(System.Linq.Expressions.Expression.Property(host,type.GetProperty("Mode",flags)),typeof(int))).Compile();
var engineField=type.GetField("engine",flags);var readEngine=FieldReader<object>(engineField,plugin);
var engineType=engineField.FieldType;
var startMetrics=(Func<string,string,object,object>)Bind(type.GetMethod("StartRuntimeMeasurement",statics),typeof(Func<string,string,object,object>));
var sampleMetrics=(Func<int,int,object,double,int>)Bind(type.GetMethod("SampleRuntimeMeasurement",statics),typeof(Func<int,int,object,double,int>));
var stopMetrics=(Func<object,string>)Bind(type.GetMethod("StopRuntimeMeasurement",statics),typeof(Func<object,string>));
var metricsType=type.GetField("ActiveRuntimeMeasurement",statics).FieldType;
var metricsCount=(Func<object,int>)Bind(metricsType.GetProperty("Count",flags).GetGetMethod(true),typeof(Func<object,int>));
var stopOwnedSession=(Func<object,object,string>)Bind(metricsType.GetMethod("Stop",flags),typeof(Func<object,object,string>));
var metricsIdField=metricsType.GetField("Id",flags);var metricsStartedField=metricsType.GetField("started",flags);
var config=type.BaseType.GetProperty("Config",flags).GetValue(plugin,null);
var saveProperty=config.GetType().GetProperty("SaveOnConfigSet");
if((bool)saveProperty.GetValue(config,null))throw new InvalidOperationException("Loader Config.SaveOnConfigSet must already be false");
var readSave=System.Linq.Expressions.Expression.Lambda<Func<bool>>(System.Linq.Expressions.Expression.Property(System.Linq.Expressions.Expression.Constant(config),saveProperty)).Compile();
var names=new[]{"overlaySetting","debugSetting","ChangeDetection","Cadence","GpuTimers"};
var entries=new object[names.Length];var properties=new PropertyInfo[names.Length];var originals=new object[names.Length];
for(int i=0;i<names.Length;i++){entries[i]=type.GetField(names[i],flags).GetValue(plugin);properties[i]=entries[i].GetType().GetProperty("Value");originals[i]=properties[i].GetValue(entries[i],null);}
if((bool)originals[1])throw new InvalidOperationException("Installed policy must disable geometry-visibility debug");
var position=camera.transform.position;var rotation=camera.transform.rotation;bool wasEnabled=plugin.enabled;int originalMode=readMode();
string directory=root+"/"+label;
if(System.IO.Directory.Exists(directory)||System.IO.File.Exists(directory))throw new InvalidOperationException("Label already exists: "+directory);
System.IO.Directory.CreateDirectory(directory);
string metadataPath=directory+"/overhead.metadata.txt",observerPath=directory+"/observer.csv",metricsPath=directory+"/detailed.metrics.csv";
var metadata=new System.Text.StringBuilder(20000);
Func<string,string> hash=path=>{if(!System.IO.File.Exists(path))return "unavailable";using(var sha=System.Security.Cryptography.SHA256.Create())using(var stream=System.IO.File.OpenRead(path))return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();};
Func<double,string> number=value=>value.ToString("R",invariant);
metadata.AppendLine("schema=measurement-overhead-1").AppendLine("classification=editor-real-map-no-bots-cpu-control").AppendLine("claims=Editor CPU observations only; not client/presentation timing or a client performance win");
metadata.AppendLine("label="+label).AppendLine("detailed="+detailed).AppendLine("scenario=stationary; original camera world pose locked; no player locomotion").AppendLine("mode=D via actual Plugin.SetMode; actual PC geometry gate, no manual suppression");
metadata.AppendLine("policy=installed except overlay=false,GpuTimers=false,ChangeDetection=ExperimentalGpuWordMask,Cadence=EveryFrame; Benchmark OFF in BOTH arms");
metadata.AppendLine("durationSeconds="+number(duration)).AppendLine("warmupSeconds="+number(warmup)).AppendLine("limits=60000 total distinct FPS pose frames; 60000 observer rows; duration<=120s; warmup<=30s; wall watchdog=warmup+duration+30s; stalled Editor can only be handled on its next callback");
metadata.AppendLine("observer=identical bounded FPS onPostRender observer in both arms, registered after engine; four bound cumulative getters, no per-frame reflection/allocated rows");
metadata.AppendLine("detailedOff=no RuntimeMetrics session, no profiler recorder or detailed CSV created by this control; no inferred detailed data");
metadata.AppendLine("costInterpretation=observer/pose/watchdog overhead shared; detailed-on adds actual RuntimeMetrics counters, profiler recorders and one Sample per observed FPS frame; measured arm differences include these costs, not assumed zero");
metadata.AppendLine("coreEnvelope=delta OverlayPrepareMs+OverlayConsumeMs+OverlayCallbackMs+OverlayOtherMs; existing measured spans only, NOT full plugin/frame CPU or nested detailed timing sums; no last-call values reused");
metadata.AppendLine("boundary=first delta from paused baseline; later delta from previous observer snapshot, includes all completions/bursts/other cameras between snapshots; no callback gives zero callback delta, not stale last-call time");
metadata.AppendLine("snapshotCaveat=engine cumulative doubles are existing non-transactional counters; cross-thread callbacks cannot establish atomic interval snapshots; detailed aggregationValid/thread metadata must be honored; off does not invent equivalent thread diagnostics");
metadata.AppendLine("frameMs=Time.unscaledDeltaTime*1000 from Unity; not CPU processing/presentation duration; postRenderIntervalMs=QPC distance from previous observed boundary (first from paused baseline)");
metadata.AppendLine("sampleOrdering=observer QPC/cumulative snapshot then optional SampleRuntimeMeasurement(frame,3,engine,captureSeconds); metric row is mapped explicitly, counters may advance between snapshot and sample; final unsampled interval only in metrics totals sidecar");
metadata.AppendLine("clock.source=Stopwatch.GetTimestamp; Windows high-resolution Stopwatch uses QPC").AppendLine("qpc.frequency="+System.Diagnostics.Stopwatch.Frequency).AppendLine("qpc.highResolution="+System.Diagnostics.Stopwatch.IsHighResolution);
metadata.AppendLine("assembly.path="+assembly.Location).AppendLine("assembly.fullName="+assembly.FullName).AppendLine("assembly.mvid="+assembly.ManifestModule.ModuleVersionId).AppendLine("assembly.sha256="+hash(assembly.Location));
metadata.AppendLine("runtime.fuckthisculling.sha256="+hash("@@ASSETS@@/fuckthisculling")).AppendLine("runtime.FuckThisCullingTiming.dll.sha256="+hash("@@BIN@@/FuckThisCullingTiming.dll"));
metadata.AppendLine("snapshot.path="+root+"/installed-config-before.cfg").AppendLine("snapshot.sha256="+hash(root+"/installed-config-before.cfg"));
string configPath=(string)config.GetType().GetProperty("ConfigFilePath").GetValue(config,null);
metadata.AppendLine("loadedConfig.path="+configPath).AppendLine("loadedConfig.sha256="+hash(configPath)).AppendLine("loadedConfig.SaveOnConfigSet=false; never Save/Reload").AppendLine("installedConfig.sha256="+hash("@@SPT@@/BepInEx/config/"+assembly.GetType("FuckThisCulling.PluginInfo",true).GetField("Guid").GetRawConstantValue()+".cfg"));
metadata.AppendLine("unity="+Application.unityVersion).AppendLine("graphics="+SystemInfo.graphicsDeviceType+";"+SystemInfo.graphicsDeviceName).AppendLine("location="+world.LocationId).AppendLine("game="+game.Status).AppendLine("playerAlive="+player.HealthController.IsAlive);
metadata.AppendLine("camera="+camera.name+";id="+camera.GetInstanceID()+";pixels="+camera.pixelWidth+"x"+camera.pixelHeight).AppendLine("originalPosition="+position.ToString("R")).AppendLine("originalRotation="+rotation.ToString("R")).AppendLine("originalMode="+originalMode).AppendLine("originalPluginEnabled="+wasEnabled);
metadata.AppendLine("SPT_DIR="+Environment.GetEnvironmentVariable("SPT_DIR")).AppendLine("extraBundle="+Environment.GetEnvironmentVariable("TARKOVREBUILD_EXTRA_SHADER_BUNDLE")).AppendLine("sceneViewCulling="+SessionState.GetBool("TarkovRebuild.CullingFollowsSceneView",false));
metadata.AppendLine("arm.utc="+DateTime.UtcNow.ToString("O")).AppendLine("arm.qpc="+System.Diagnostics.Stopwatch.GetTimestamp());
var configFields=type.GetFields(flags).Where(f=>f.FieldType.IsGenericType&&f.FieldType.GetGenericTypeDefinition().FullName=="BepInEx.Configuration.ConfigEntry`1").ToArray();
foreach(var field in configFields){var entry=field.GetValue(plugin);metadata.AppendLine("installedPolicy."+field.Name+"="+field.FieldType.GetProperty("Value").GetValue(entry,null));}
// Preallocated struct-of-arrays storage is exactly the same for both arms; serialization occurs paused.
var frames=new int[capacity];var qpcs=new long[capacity];var frameMs=new double[capacity];var seconds=new double[capacity];var intervals=new double[capacity];
var cumulative=new double[capacity*4];var delta=new double[capacity*4];var metricRows=new int[capacity];
var baseline=new double[4];var previous=new double[4];var readers=new Func<double>[4];
var cumulativeNames=new[]{"OverlayPrepareMs","OverlayConsumeMs","OverlayCallbackMs","OverlayOtherMs"};
var state=new Dictionary<string,object>{{"active",true},{"status","arming"},{"owner","MeasurementOverhead"},{"label",label},{"detailed",detailed},{"scenario","stationary"},{"classification","editor-real-map-no-bots-cpu-control"},{"directory",directory},{"metadataPath",metadataPath},{"observerPath",observerPath},{"metricsPath",detailed?metricsPath:"none"},{"error",""},{"reason",""}};
var priorCapture=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementCapture");
object expectedEngine=null,ownedMetrics=null;int sessionId=-1,count=0,poseFrames=0,lastPoseFrame=-1,lastPostFrame=-1,firstPoseFrame=-1,phase=0;
long warmupStart=0,originQpc=0,baselineQpc=0,resumeQpc=0,endQpc=0,previousQpc=0;double frequency=System.Diagnostics.Stopwatch.Frequency;
long watchdogStart=System.Diagnostics.Stopwatch.GetTimestamp();bool stopRequested=false;string finishReason="",failure="";
Func<bool> engineInvalid=null,gateOff=null;Func<bool>[] policyGuards=null;
Camera.CameraCallback pre=null,post=null;EditorApplication.CallbackFunction tick=null;
Action restore=()=>{
    var errors=new List<Exception>();
    if(plugin!=null){
        try{setMode(0);}catch(Exception ex){errors.Add(ex);}
        // Mode deliberately remains A; never recreate the old suppression engine.
        for(int i=0;i<entries.Length;i++)try{properties[i].SetValue(entries[i],originals[i],null);}catch(Exception ex){errors.Add(ex);}
        try{plugin.enabled=wasEnabled;}catch(Exception ex){errors.Add(ex);}
    }
    try{if(camera!=null)camera.transform.SetPositionAndRotation(position,rotation);}catch(Exception ex){errors.Add(ex);}
    if(errors.Count!=0)throw new AggregateException("Overhead control restoration failed",errors);
};
Action<string> request=reason=>{if(phase>=2)return;finishReason=reason;endQpc=System.Diagnostics.Stopwatch.GetTimestamp();phase=2;state["status"]="pause pending";EditorApplication.isPaused=true;};
Action cleanup=()=>{
    if(phase==3)return;
    EditorApplication.isPaused=true;Camera.onPreCull-=pre;Camera.onPostRender-=post;EditorApplication.update-=tick;
    // Do not stop Benchmark or someone else's recorder, even on an ownership-loss failure.
    int detailedCount=-1;
    if(ownedMetrics!=null){
        try{
            detailedCount=metricsCount(ownedMetrics);
            if(ReferenceEquals(readMetrics(),ownedMetrics))stopMetrics(plugin);
            else{stopOwnedSession(ownedMetrics,plugin);failure+="\nOwned metrics pointer lost; only retained owned session stopped, foreign session untouched";}
        }catch(Exception ex){failure+="\nOwned recorder stop/export: "+ex;}
    }
    try{restore();}catch(Exception ex){failure+="\nRestore: "+ex;}
    try{
        using(var writer=new System.IO.StreamWriter(observerPath)){
            writer.WriteLine("row,captureSeconds,frame,frameMs,boundaryQpc,previousBoundaryQpc,postRenderIntervalMs,prepareCumulativeMs,consumeCumulativeMs,callbackCumulativeMs,otherCumulativeMs,deltaPrepareMs,deltaConsumeMs,deltaCallbackMs,deltaOtherMs,coreEnvelopeMs,metricSessionId,metricRow");
            for(int row=0;row<count;row++){
                int i=row*4;
                writer.WriteLine(string.Join(",",row.ToString(invariant),number(seconds[row]),frames[row].ToString(invariant),number(frameMs[row]),qpcs[row].ToString(invariant),(row==0?baselineQpc:qpcs[row-1]).ToString(invariant),number(intervals[row]),number(cumulative[i]),number(cumulative[i+1]),number(cumulative[i+2]),number(cumulative[i+3]),number(delta[i]),number(delta[i+1]),number(delta[i+2]),number(delta[i+3]),number(delta[i]+delta[i+1]+delta[i+2]+delta[i+3]),sessionId.ToString(invariant),metricRows[row].ToString(invariant)));
            }
        }
    }catch(Exception ex){failure+="\nObserver export: "+ex;}
    try{
        metadata.AppendLine("finish.utc="+DateTime.UtcNow.ToString("O")).AppendLine("finish.reason="+finishReason).AppendLine("finish.qpc="+endQpc).AppendLine("warmup.start.qpc="+warmupStart);
        metadata.AppendLine("captureSeconds.origin.qpc="+originQpc).AppendLine("clock.alignment=captureSeconds + captureSeconds.origin.qpc/qpc.frequency gives absolute Stopwatch seconds; detailed origin equals RuntimeMetrics.started");
        metadata.AppendLine("baseline.qpc="+baselineQpc).AppendLine("capture.resume.qpc="+resumeQpc).AppendLine("capture.first.frame="+(count==0?-1:frames[0])).AppendLine("capture.last.frame="+(count==0?-1:frames[count-1]));
        metadata.AppendLine("observer.rows="+count).AppendLine("metric.session.id="+sessionId).AppendLine("metric.rows="+detailedCount).AppendLine("metric.sample.range="+(detailedCount<1?"none":"0.."+(detailedCount-1))).AppendLine("metric.rowMapping=observer metricSessionId/metricRow; -1 means no detailed session, -2 means sample failed before returning a row");
        metadata.AppendLine("pose.first.frame="+firstPoseFrame).AppendLine("pose.frames="+poseFrames).AppendLine("observer.last.qpc="+(count==0?0:qpcs[count-1])).AppendLine("capture.elapsed.resumeToRequestSeconds="+(resumeQpc==0?"unavailable":number((endQpc-resumeQpc)/frequency)));
        for(int i=0;i<4;i++)metadata.AppendLine("baseline."+cumulativeNames[i]+"="+number(baseline[i])).AppendLine("sampled."+cumulativeNames[i]+"="+number(count==0?0:previous[i]-baseline[i]));
        metadata.AppendLine("postcondition=paused; own callbacks detached; only owned recorder stopped if still active; A requested; original settings/component toggle/pose restored; raid/Play/profile/save untouched").AppendLine("errors="+failure);
        System.IO.File.WriteAllText(metadataPath,metadata.ToString());
    }catch(Exception ex){failure+="\nMetadata export: "+ex;}
    phase=3;state["active"]=false;state["reason"]=finishReason;state["error"]=failure;state["status"]=failure.Length==0?"complete":"error";
    if(ReferenceEquals(AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementCapture"),state))AppDomain.CurrentDomain.SetData("FuckThisCulling.MeasurementCapture",priorCapture);
    if(ReferenceEquals(AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementPlugin"),loader))loader["status"]="ready";
};
Func<bool> ownershipValid=()=>{
    if(plugin==null||!plugin.isActiveAndEnabled||!ReferenceEquals(readEngine(),expectedEngine)||readMode()!=3||engineInvalid()||!gateOff()||benchmarkActive()||readSave())return false;
    if(!ReferenceEquals(readMetrics(),ownedMetrics))return false;
    if(!ReferenceEquals(AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementCapture"),state)||!ReferenceEquals(AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementOverhead"),state)||!ReferenceEquals(AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementPlugin"),loader))return false;
    for(int i=0;i<policyGuards.Length;i++)if(!policyGuards[i]())return false;
    return true;
};
pre=c=>{
    if(c!=camera||phase>=2)return;
    try{
        if(!ownershipValid()){failure="Mode/engine/gate/policy/Benchmark/session ownership changed";request("ownership lost");return;}
        if(lastPoseFrame!=Time.frameCount){lastPoseFrame=Time.frameCount;poseFrames++;if(firstPoseFrame<0)firstPoseFrame=Time.frameCount;}
        if(poseFrames>=capacity){request("total FPS frame safety cap");return;}
        camera.transform.SetPositionAndRotation(position,rotation);
    }catch(Exception ex){failure=ex.ToString();request("pose error");}
};
post=c=>{
    if(c!=camera||phase!=1||lastPostFrame==Time.frameCount)return;
    try{
        if(!ownershipValid()){failure="Mode/engine/gate/policy/Benchmark/session ownership changed";request("ownership lost");return;}
        if(count==capacity){request("observer row safety cap");return;}
        lastPostFrame=Time.frameCount;long now=System.Diagnostics.Stopwatch.GetTimestamp();int row=count,index=row*4;
        qpcs[row]=now;frames[row]=Time.frameCount;seconds[row]=(now-originQpc)/frequency;frameMs[row]=Time.unscaledDeltaTime*1000.0;intervals[row]=(now-previousQpc)*1000.0/frequency;
        for(int i=0;i<4;i++){double value=readers[i]();cumulative[index+i]=value;delta[index+i]=value-previous[i];previous[i]=value;}
        previousQpc=now;metricRows[row]=detailed?-2:-1;count++;
        if(detailed){int metricRow=sampleMetrics(frames[row],3,expectedEngine,seconds[row]);metricRows[row]=metricRow;if(metricRow!=row)throw new InvalidOperationException("Unexpected detailed sample row: "+metricRow+" expected "+row);}
        if(count>=capacity)request("observer row safety cap");else if((now-resumeQpc)/frequency>=duration)request("duration complete");
    }catch(Exception ex){failure=ex.ToString();request("observer error");}
};
tick=()=>{
    try{
        if(phase==3)return;
        if(phase==2){cleanup();return;}
        if(!EditorApplication.isPlaying||plugin==null||!plugin.isActiveAndEnabled){request("plugin or Play Mode lost");return;}
        if(camera==null||Camera.main!=camera||!Comfort.Common.Singleton<EFT.GameWorld>.Instantiated||!ReferenceEquals(Comfort.Common.Singleton<EFT.GameWorld>.Instance,world)||!Comfort.Common.Singleton<EFT.AbstractGame>.Instantiated||!ReferenceEquals(Comfort.Common.Singleton<EFT.AbstractGame>.Instance,game)||game.Status!=startedStatus||world.MainPlayer!=player||player.HealthController==null||!player.HealthController.IsAlive){request("raid/player/camera lost");return;}
        if(stopRequested){request("explicit stop requested");return;}
        if(!ownershipValid()){failure="Mode/engine/gate/policy/Benchmark/session ownership changed";request("ownership lost");return;}
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        if((now-watchdogStart)/frequency>warmup+duration+30){request("wall deadline exceeded");return;}
        if(EditorApplication.isPaused){request("external pause");return;}
        if(phase==0&&poseFrames>0&&(now-warmupStart)/frequency>=warmup){
            EditorApplication.isPaused=true;
            if(detailed){
                ownedMetrics=startMetrics(metricsPath,"MeasurementOverhead; Benchmark OFF; stationary actual mode D; FPS postRender sample; "+metadataPath,plugin);
                sessionId=FieldReader<int>(metricsIdField,ownedMetrics)();originQpc=FieldReader<long>(metricsStartedField,ownedMetrics)();
                if(metricsCount(ownedMetrics)!=0)throw new InvalidOperationException("New detailed session already sampled");
            }else if(readMetrics()!=null)throw new InvalidOperationException("Off arm requires null runtime metrics throughout");
            baselineQpc=System.Diagnostics.Stopwatch.GetTimestamp();previousQpc=baselineQpc;
            for(int i=0;i<4;i++){baseline[i]=readers[i]();previous[i]=baseline[i];}
            if(!detailed)originQpc=baselineQpc;
            resumeQpc=System.Diagnostics.Stopwatch.GetTimestamp();phase=1;state["status"]="capturing";
            EditorApplication.isPaused=false;
        }else if(phase==1&&(now-resumeQpc)/frequency>=duration)request("duration complete");
    }catch(Exception ex){failure=ex.ToString();request("control error");}
};
state["statusReader"]=new Func<string>(()=>"status="+state["status"]+" active="+state["active"]+" label="+label+" detailed="+detailed+" phase="+phase+" mode="+(plugin==null?-1:readMode())+" benchmarkActive="+benchmarkActive()+" observerRows="+count+" metricSessionId="+sessionId+" poseFrames="+poseFrames+" elapsedCaptureSeconds="+(resumeQpc==0?"0":number(((phase>=2?endQpc:System.Diagnostics.Stopwatch.GetTimestamp())-resumeQpc)/frequency))+" reason="+state["reason"]+" error="+state["error"]+" directory="+directory);
state["requestStop"]=new Action(()=>{stopRequested=true;});state["restore"]=restore;state["preCull"]=pre;state["postRender"]=post;state["editorTick"]=tick;
AppDomain.CurrentDomain.SetData("FuckThisCulling.MeasurementOverhead",state);
// Compatibility exclusion lease: existing capture runner/disposal must also refuse the recorder-OFF arm.
AppDomain.CurrentDomain.SetData("FuckThisCulling.MeasurementCapture",state);
if(!loader.ContainsKey("baselineRestore"))loader["baselineRestore"]=restore;
try{
    setMode(0);properties[0].SetValue(entries[0],false,null);properties[4].SetValue(entries[4],false,null);
    properties[2].SetValue(entries[2],Enum.Parse(properties[2].PropertyType,"ExperimentalGpuWordMask"),null);
    properties[3].SetValue(entries[3],Enum.ToObject(properties[3].PropertyType,1),null);
    Camera.onPreCull+=pre; // Before SetMode constructs the engine and registers its own preCull.
    setMode(3);expectedEngine=readEngine();
    if(readMode()!=3||expectedEngine==null)throw new InvalidOperationException("Actual mode D engine missing");
    engineInvalid=(Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>),expectedEngine,engineType.GetProperty("Invalid",flags).GetGetMethod(true));
    var gate=type.GetField("gate",flags).GetValue(plugin);
    gateOff=(Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>),gate,gate.GetType().GetProperty("IsOff",flags).GetGetMethod(true));
    if(engineInvalid()||!gateOff())throw new InvalidOperationException("Mode D did not establish the actual geometry gate");
    for(int i=0;i<4;i++)readers[i]=FieldReader<double>(engineType.GetField(cumulativeNames[i],flags),expectedEngine);
    var guards=new List<Func<bool>>();
    foreach(var field in configFields){
        var entry=field.GetValue(plugin);var valueProperty=field.FieldType.GetProperty("Value");var value=valueProperty.GetValue(entry,null);
        metadata.AppendLine("armPolicy."+field.Name+"="+value);
        guards.Add(System.Linq.Expressions.Expression.Lambda<Func<bool>>(System.Linq.Expressions.Expression.Equal(System.Linq.Expressions.Expression.Property(System.Linq.Expressions.Expression.Constant(entry,field.FieldType),valueProperty),System.Linq.Expressions.Expression.Constant(value,valueProperty.PropertyType))).Compile());
    }
    policyGuards=guards.ToArray();
    if(!ownershipValid())throw new InvalidOperationException("Arm ownership/policy validation failed");
    Camera.onPostRender+=post;EditorApplication.update+=tick;
    System.IO.File.WriteAllText(metadataPath,metadata.ToString());
    warmupStart=System.Diagnostics.Stopwatch.GetTimestamp();watchdogStart=warmupStart;state["status"]="warmup";loader["status"]="overhead control active";
    EditorApplication.isPaused=false;
    return "Armed "+label+"; detailed="+detailed+"; Benchmark OFF; actual D GPUmask EveryFrame, overlay/timers OFF; stationary Editor CPU control; warmup="+warmup+"s capture="+duration+"s; bounded auto-pause/export/restore; "+directory;
}catch(Exception ex){failure=ex.ToString();request("arm error");cleanup();throw;}
