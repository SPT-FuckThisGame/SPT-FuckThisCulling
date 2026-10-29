// Method-body snippet. Execute only on explicit request through Invoke-Bridge.ps1 -Snippet <this path>.
// First SetData("FuckThisCulling.MeasurementNext", new Dictionary<string,object> {
// {"label","a-cpu-1-stationary"},{"mode","A"},{"detector","CpuPackedScan"},{"cadence",1},
// {"overlay",false},{"gpuTimers",false},{"scenario","stationary"},
// {"durationSeconds",35.0},{"warmupSeconds",5.0}}). Required keys: first seven; duration/warmup optional.
// Optional metrics=true only. false requires a supported recorder-off Benchmark API (not present).
// State: FuckThisCulling.MeasurementCapture Dictionary: active/status/label/classification/scenario,
// directory/metadataPath/benchmarkPath/error/reason, statusReader Func<string>, requestStop Action,
// restore Action, preCull/postRender CameraCallback, editorTick CallbackFunction. Loader retains baselineRestore.
// One bounded arm per invocation, never another raid. Timed frames use actual Plugin lifecycle and Benchmark.
const string root="@@OUT@@/measurement";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
var prior=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementCapture") as Dictionary<string,object>;
if(prior!=null&&prior.ContainsKey("active")&&(bool)prior["active"])throw new InvalidOperationException("Capture already active; inspect MeasurementCaptureStatus or invoke its requestStop Action");
var loader=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementPlugin") as Dictionary<string,object>;
if(loader==null||!loader.ContainsKey("plugin")||!loader.ContainsKey("go")||!loader.ContainsKey("assembly"))throw new InvalidOperationException("Actual measurement plugin loader state required");
var plugin=loader["plugin"] as MonoBehaviour;var go=loader["go"] as GameObject;var assembly=loader["assembly"] as Assembly;
if(plugin==null||go==null||plugin.gameObject!=go||plugin.GetType().Assembly!=assembly||!plugin.isActiveAndEnabled)throw new InvalidOperationException("Owned actual plugin is not active");
if(!EditorApplication.isPlaying||!EditorApplication.isPaused||EditorApplication.isCompiling)throw new InvalidOperationException("Paused Play Mode, not compiling, required");
var world=Comfort.Common.Singleton<EFT.GameWorld>.Instantiated?Comfort.Common.Singleton<EFT.GameWorld>.Instance:null;
var game=Comfort.Common.Singleton<EFT.AbstractGame>.Instantiated?Comfort.Common.Singleton<EFT.AbstractGame>.Instance:null;
var camera=Camera.main;
if(world==null||game==null||game.Status.ToString()!="Started"||world.MainPlayer==null||world.MainPlayer.HealthController==null||!world.MainPlayer.HealthController.IsAlive||camera==null||camera.name!="FPS Camera")throw new InvalidOperationException("Started alive FPS-camera raid required");
var player=world.MainPlayer;var startedStatus=game.Status;
var args=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementNext") as Dictionary<string,object>;
if(args==null)throw new InvalidOperationException("Set FuckThisCulling.MeasurementNext arguments first");
foreach(string key in args.Keys)if(!new[]{"label","mode","detector","cadence","overlay","gpuTimers","scenario","durationSeconds","warmupSeconds","metrics"}.Contains(key))throw new ArgumentException("Unknown capture argument: "+key);
string label=(string)args["label"],mode=(string)args["mode"],detector=(string)args["detector"],scenario=(string)args["scenario"];
if(string.IsNullOrWhiteSpace(label)||label=="."||label==".."||label.Length>100||label.Trim()!=label||label.IndexOfAny(System.IO.Path.GetInvalidFileNameChars())>=0||label.Contains("/")||label.Contains("\\"))throw new ArgumentException("Invalid local capture label");
if(mode!="A"&&mode!="D")throw new ArgumentException("mode must be A or D");
if(detector!="CpuPackedScan"&&detector!="ExperimentalGpuWordMask")throw new ArgumentException("Unsupported detector");
int cadence=Convert.ToInt32(args["cadence"]);bool overlay=(bool)args["overlay"],gpuTimers=(bool)args["gpuTimers"];
if(cadence!=1&&cadence!=2)throw new ArgumentException("cadence must be 1 or 2");
if(!new[]{"stationary","slow-rotation","fast-rotation","camera-translation"}.Contains(scenario))throw new ArgumentException("Unsupported diagnostic scenario");
double duration=args.ContainsKey("durationSeconds")?Convert.ToDouble(args["durationSeconds"],System.Globalization.CultureInfo.InvariantCulture):35;
double warmup=args.ContainsKey("warmupSeconds")?Convert.ToDouble(args["warmupSeconds"],System.Globalization.CultureInfo.InvariantCulture):5;
if(double.IsNaN(duration)||double.IsInfinity(duration)||duration<=0||duration>120||double.IsNaN(warmup)||double.IsInfinity(warmup)||warmup<0||warmup>30)throw new ArgumentException("durationSeconds: (0,120]; warmupSeconds: [0,30]");
if(args.ContainsKey("metrics")&&!(bool)args["metrics"])throw new NotSupportedException("metrics=false prerequisite: supported Benchmark arm that retains legacy frame/local measurements without StartRuntimeMeasurement; existing Toggle always starts recorders. No fake recorder-off result.");
var type=plugin.GetType();var benchmark=type.GetField("benchmark",flags).GetValue(plugin);var bt=benchmark.GetType();
var active=(Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>),benchmark,bt.GetProperty("Active",flags).GetGetMethod(true));
var toggle=(Action)Delegate.CreateDelegate(typeof(Action),benchmark,bt.GetMethod("Toggle",flags));
var stopWithReason=(Action<string>)Delegate.CreateDelegate(typeof(Action<string>),benchmark,bt.GetMethod("Stop",flags));
Action stop=()=>stopWithReason("measurement harness stop");
if(active()||type.GetField("ActiveRuntimeMeasurement",BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public).GetValue(null)!=null)throw new InvalidOperationException("An existing Benchmark/runtime measurement is active");
var modeMethod=type.GetMethod("SetMode",flags);var enumType=modeMethod.GetParameters()[0].ParameterType;
var argument=System.Linq.Expressions.Expression.Parameter(typeof(int),"mode");
var setMode=System.Linq.Expressions.Expression.Lambda<Action<int>>(System.Linq.Expressions.Expression.Call(System.Linq.Expressions.Expression.Constant(plugin,type),modeMethod,System.Linq.Expressions.Expression.Convert(argument,enumType)),argument).Compile();
var hostExpression=System.Linq.Expressions.Expression.Constant(plugin,type);
var readMode=System.Linq.Expressions.Expression.Lambda<Func<int>>(System.Linq.Expressions.Expression.Convert(System.Linq.Expressions.Expression.Property(hostExpression,type.GetProperty("Mode",flags)),typeof(int))).Compile();
var engineField=type.GetField("engine",flags);var engineExpression=System.Linq.Expressions.Expression.Field(hostExpression,engineField);
var readEngine=System.Linq.Expressions.Expression.Lambda<Func<object>>(System.Linq.Expressions.Expression.Convert(engineExpression,typeof(object))).Compile();
var invalidProperty=engineField.FieldType.GetProperty("Invalid",flags);
var engineInvalid=System.Linq.Expressions.Expression.Lambda<Func<bool>>(System.Linq.Expressions.Expression.AndAlso(System.Linq.Expressions.Expression.NotEqual(engineExpression,System.Linq.Expressions.Expression.Constant(null,engineField.FieldType)),System.Linq.Expressions.Expression.Property(engineExpression,invalidProperty))).Compile();
var countField=bt.GetField("count",flags);
var readCount=System.Linq.Expressions.Expression.Lambda<Func<int>>(System.Linq.Expressions.Expression.Field(System.Linq.Expressions.Expression.Constant(benchmark,bt),countField)).Compile();
var config=type.BaseType.GetProperty("Config",flags).GetValue(plugin,null);var saveProperty=config.GetType().GetProperty("SaveOnConfigSet");
if((bool)saveProperty.GetValue(config,null))throw new InvalidOperationException("Loader Config.SaveOnConfigSet must already be false");
var names=new[]{"overlaySetting","debugSetting","ChangeDetection","Cadence","GpuTimers"};
var entries=new object[names.Length];var properties=new PropertyInfo[names.Length];var originals=new object[names.Length];
for(int i=0;i<names.Length;i++){entries[i]=type.GetField(names[i],flags).GetValue(plugin);properties[i]=entries[i].GetType().GetProperty("Value");originals[i]=properties[i].GetValue(entries[i],null);}
if((bool)originals[1])throw new InvalidOperationException("Installed runtime policy must already disable geometry-visibility debug; runner does not override that policy");
var position=camera.transform.position;var rotation=camera.transform.rotation;bool wasEnabled=plugin.enabled;
string directory=root+"/"+label;if(System.IO.Directory.Exists(directory))throw new InvalidOperationException("Capture label directory already exists: "+directory);
System.IO.Directory.CreateDirectory(directory);
string metadataPath=directory+"/capture.metadata.txt";
var metadata=new System.Text.StringBuilder(16000);
Func<string,string> hash=path=>{if(!System.IO.File.Exists(path))return "unavailable";using(var sha=System.Security.Cryptography.SHA256.Create())using(var stream=System.IO.File.OpenRead(path))return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();};
metadata.AppendLine("classification=editor-real-map-no-bots").AppendLine("claims=diagnostic Editor real-map capture; not normal-client timing, real walking, presentation FPS, or performance-win evidence");
metadata.AppendLine("label="+label).AppendLine("mode="+mode).AppendLine("detector="+detector).AppendLine("cadence="+cadence).AppendLine("overlay="+overlay).AppendLine("gpuTimers="+gpuTimers).AppendLine("scenario="+scenario);
metadata.AppendLine("durationSeconds="+duration.ToString("R",System.Globalization.CultureInfo.InvariantCulture)).AppendLine("warmupSeconds="+warmup.ToString("R",System.Globalization.CultureInfo.InvariantCulture));
metadata.AppendLine("motion=diagnostic camera only; no player locomotion; stationary locks original world pose; slow yaw +/-15deg period240frames; fast yaw +/-70deg period60frames; translation +/-0.8m original camera-right period240frames; frame-indexed sinusoid begins at first warmup FPS preCull");
metadata.AppendLine("sampleBoundary=actual Plugin.LateUpdate Benchmark.Sample before rendering; FPS postRender observed separately; no manual Update/LateUpdate/OnGUI calls");
metadata.AppendLine("poseOrdering=own Camera.onPreCull registered before SetMode creates VisibilityEngine; game may still update non-pose camera internals; no extra Camera.Render");
metadata.AppendLine("timedLimits=max 60000 observed FPS frames or 120 capture seconds; watchdog duration+warmup+30 wall seconds; Benchmark capacity72000; editor loop stalls cannot be interrupted until next callback");
metadata.AppendLine("sourceAssembly="+assembly.Location).AppendLine("mvid="+assembly.ManifestModule.ModuleVersionId).AppendLine("assembly.sha256="+hash(assembly.Location));
metadata.AppendLine("runtime.fuckthisculling.sha256="+hash("@@ASSETS@@/fuckthisculling")).AppendLine("runtime.FuckThisCullingTiming.dll.sha256="+hash("@@BIN@@/FuckThisCullingTiming.dll"));
metadata.AppendLine("snapshot.path="+root+"/installed-config-before.cfg").AppendLine("snapshot.sha256="+hash(root+"/installed-config-before.cfg"));
metadata.AppendLine("loadedConfig.path="+config.GetType().GetProperty("ConfigFilePath").GetValue(config,null)).AppendLine("loadedConfig.SaveOnConfigSet=false; never Save/Reload");
metadata.AppendLine("installedConfig.sha256="+hash("@@SPT@@/BepInEx/config/"+assembly.GetType("FuckThisCulling.PluginInfo",true).GetField("Guid").GetRawConstantValue()+".cfg"));
metadata.AppendLine("sourceFiles=non-timed SHA256 at arm; loaded DLL identity above is authoritative, source hashes alone do not prove binary linkage");
foreach(string file in System.IO.Directory.GetFiles("@@REPO@@/src/FuckThisCulling","*.cs").OrderBy(x=>x))metadata.AppendLine("source."+System.IO.Path.GetFileName(file)+".sha256="+hash(file));
metadata.AppendLine("unity="+Application.unityVersion).AppendLine("device="+SystemInfo.graphicsDeviceType+";"+SystemInfo.graphicsDeviceName).AppendLine("location="+world.LocationId).AppendLine("game="+game.Status).AppendLine("playerAlive="+player.HealthController.IsAlive);
metadata.AppendLine("camera="+camera.name+";id="+camera.GetInstanceID()+";pixels="+camera.pixelWidth+"x"+camera.pixelHeight).AppendLine("originalPosition="+position.ToString("R")).AppendLine("originalRotation="+rotation.ToString("R"));
metadata.AppendLine("SPT_DIR="+Environment.GetEnvironmentVariable("SPT_DIR")).AppendLine("extraBundle="+Environment.GetEnvironmentVariable("TARKOVREBUILD_EXTRA_SHADER_BUNDLE")).AppendLine("sceneViewCulling="+SessionState.GetBool("TarkovRebuild.CullingFollowsSceneView",false));
metadata.AppendLine("qpc.frequency="+System.Diagnostics.Stopwatch.Frequency).AppendLine("arm.utc="+DateTime.UtcNow.ToString("O")).AppendLine("arm.qpc="+System.Diagnostics.Stopwatch.GetTimestamp());
foreach(var field in type.GetFields(flags))if(field.FieldType.IsGenericType&&field.FieldType.GetGenericTypeDefinition().FullName=="BepInEx.Configuration.ConfigEntry`1"){var entry=field.GetValue(plugin);metadata.AppendLine("installedPolicy."+field.Name+"="+field.FieldType.GetProperty("Value").GetValue(entry,null));}
var state=new Dictionary<string,object>{{"active",true},{"status","arming"},{"label",label},{"classification","editor-real-map-no-bots"},{"scenario",scenario},{"directory",directory},{"metadataPath",metadataPath},{"benchmarkPath","not started"},{"error",""},{"reason",""}};
int firstPoseFrame=-1,lastPoseFrame=-1,poseFrames=0,lastPostFrame=-1,observedFrames=0,captureStartFrame=-1,phase=0; // 0 warmup,1 capture,2 pause pending,3 cleaned
long warmupStart=0,captureStart=0,endQpc=0;double frequency=System.Diagnostics.Stopwatch.Frequency;
long watchdogStart=System.Diagnostics.Stopwatch.GetTimestamp();bool stopRequested=false;string finishReason="",failure="";object expectedEngine=null;
Camera.CameraCallback pre=null,post=null;EditorApplication.CallbackFunction tick=null;
Action restore=()=>{
    var errors=new List<Exception>();
    if(plugin!=null){
        try{setMode(0);}catch(Exception ex){errors.Add(ex);}
        for(int i=0;i<entries.Length;i++)try{properties[i].SetValue(entries[i],originals[i],null);}catch(Exception ex){errors.Add(ex);}
        try{plugin.enabled=wasEnabled;}catch(Exception ex){errors.Add(ex);}
    }
    try{if(camera!=null)camera.transform.SetPositionAndRotation(position,rotation);}catch(Exception ex){errors.Add(ex);}
    if(errors.Count!=0)throw new AggregateException("Capture restoration encountered errors",errors);
};
// Kept for disposal too: restore the original settings/toggle/pose, but always vanilla A (never restore suppression).
if(!loader.ContainsKey("baselineRestore"))loader["baselineRestore"]=restore;
Action<string> request=reason=>{if(phase>=2)return;finishReason=reason;endQpc=System.Diagnostics.Stopwatch.GetTimestamp();phase=2;EditorApplication.isPaused=true;};
Action cleanup=()=>{
    if(phase==3)return;
    EditorApplication.isPaused=true;Camera.onPreCull-=pre;Camera.onPostRender-=post;EditorApplication.update-=tick;
    // No frame callback performs export. Stop/export and teardown execute only here in paused Editor.update.
    try{stop();}catch(Exception ex){failure+="\nStop/export: "+ex;}
    try{restore();}catch(Exception ex){failure+="\nRestore: "+ex;}
    try{
        metadata.AppendLine("finish.utc="+DateTime.UtcNow.ToString("O")).AppendLine("finish.reason="+finishReason).AppendLine("finish.qpc="+endQpc).AppendLine("warmup.start.qpc="+warmupStart).AppendLine("capture.start.qpc="+captureStart);
        metadata.AppendLine("capture.start.frame="+captureStartFrame).AppendLine("pose.first.frame="+firstPoseFrame).AppendLine("pose.frames="+poseFrames).AppendLine("observed.capture.fpsFrames="+observedFrames).AppendLine("benchmark.rows="+readCount());
        metadata.AppendLine("capture.elapsed.qpcSeconds="+(captureStart==0?"unavailable":((endQpc-captureStart)/frequency).ToString("R",System.Globalization.CultureInfo.InvariantCulture)));
        metadata.AppendLine("benchmark.path="+state["benchmarkPath"]).AppendLine("errors="+failure).AppendLine("postcondition=paused; own callbacks removed; mode A requested; settings/pose restored; raid and Editor Play not stopped");
        System.IO.File.WriteAllText(metadataPath,metadata.ToString());
    }catch(Exception ex){failure+="\nMetadata: "+ex;}
    phase=3;state["active"]=false;state["reason"]=finishReason;state["error"]=failure;state["status"]=failure.Length==0?"complete":"error";loader["status"]="ready";
};
pre=c=>{
    if(c!=camera||phase>=2)return;
    try{
        if(firstPoseFrame<0)firstPoseFrame=Time.frameCount;
        if(lastPoseFrame!=Time.frameCount){lastPoseFrame=Time.frameCount;poseFrames++;}
        int frame=Time.frameCount-firstPoseFrame;float radians=frame*(2f*Mathf.PI/(scenario=="fast-rotation"?60f:240f));
        float yaw=scenario=="slow-rotation"?15f*Mathf.Sin(radians):scenario=="fast-rotation"?70f*Mathf.Sin(radians):0f;
        var offset=scenario=="camera-translation"?(rotation*Vector3.right)*(.8f*Mathf.Sin(radians)):Vector3.zero;
        camera.transform.SetPositionAndRotation(position+offset,Quaternion.AngleAxis(yaw,Vector3.up)*rotation);
    }catch(Exception ex){failure=ex.ToString();request("pose error");}
};
post=c=>{
    if(c!=camera||phase!=1||lastPostFrame==Time.frameCount)return;
    lastPostFrame=Time.frameCount;observedFrames++;
    if(observedFrames>=60000)request("frame safety cap");
    else if((System.Diagnostics.Stopwatch.GetTimestamp()-captureStart)/frequency>=duration)request("duration complete");
};
tick=()=>{
    try{
        if(phase==3)return;
        if(phase==2){cleanup();return;}
        if(!EditorApplication.isPlaying||plugin==null||!plugin.isActiveAndEnabled){request("plugin or Play Mode lost");return;}
        if(camera==null||Camera.main!=camera||!Comfort.Common.Singleton<EFT.GameWorld>.Instantiated||!ReferenceEquals(Comfort.Common.Singleton<EFT.GameWorld>.Instance,world)||!Comfort.Common.Singleton<EFT.AbstractGame>.Instantiated||!ReferenceEquals(Comfort.Common.Singleton<EFT.AbstractGame>.Instance,game)||game.Status!=startedStatus||world.MainPlayer!=player||player.HealthController==null||!player.HealthController.IsAlive){request("raid/player/camera lost");return;}
        if(stopRequested){request("explicit stop requested");return;}
        if(readMode()!=(mode=="D"?3:0)||engineInvalid()||!ReferenceEquals(readEngine(),expectedEngine)){request("mode or engine changed");return;}
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        if((now-watchdogStart)/frequency>warmup+duration+30){request("wall deadline exceeded");return;}
        if(EditorApplication.isPaused){request("external pause");return;}
        if(phase==0&&(now-warmupStart)/frequency>=warmup){
            // Start recorder allocation/metadata while paused and before any timed frame.
            EditorApplication.isPaused=true;toggle();
            state["benchmarkPath"]=bt.GetField("outputFile",flags).GetValue(benchmark);
            captureStartFrame=Time.frameCount+1;captureStart=System.Diagnostics.Stopwatch.GetTimestamp();phase=1;state["status"]="capturing";
            EditorApplication.isPaused=false;
        }else if(phase==1){
            if(!active()){request("Benchmark stopped externally");return;}
            if(readCount()>=60000){request("Benchmark row safety cap");return;}
            if((now-captureStart)/frequency>=duration)request("duration complete");
        }
    }catch(Exception ex){failure=ex.ToString();request("capture error");}
};
state["statusReader"]=new Func<string>(()=>"status="+state["status"]+" active="+state["active"]+" label="+label+" mode="+readMode()+" scenario="+scenario+" phase="+phase+" benchmarkActive="+active()+" rows="+readCount()+" observedFPSFrames="+observedFrames+" poseFrames="+poseFrames+" elapsedCaptureQpcSeconds="+(captureStart==0?0:((phase>=2?endQpc:System.Diagnostics.Stopwatch.GetTimestamp())-captureStart)/frequency).ToString("R",System.Globalization.CultureInfo.InvariantCulture)+" reason="+state["reason"]+" error="+state["error"]+" directory="+directory);
state["requestStop"]=new Action(()=>{stopRequested=true;});state["restore"]=restore;state["preCull"]=pre;state["postRender"]=post;state["editorTick"]=tick;
AppDomain.CurrentDomain.SetData("FuckThisCulling.MeasurementCapture",state);
try{
    // Explicit arm overrides only. All eligibility/shadows/jitter/detail policy values stay installed.
    setMode(0);properties[0].SetValue(entries[0],overlay,null);
    properties[2].SetValue(entries[2],Enum.Parse(properties[2].PropertyType,detector),null);properties[3].SetValue(entries[3],Enum.ToObject(properties[3].PropertyType,cadence),null);properties[4].SetValue(entries[4],gpuTimers,null);
    Camera.onPreCull+=pre; // MUST precede engine registration, including repeated arms.
    setMode(mode=="D"?3:0);expectedEngine=readEngine();
    if(mode=="D"&&expectedEngine==null)throw new InvalidOperationException("Actual mode D engine missing");
    Camera.onPostRender+=post;EditorApplication.update+=tick;
    foreach(var field in type.GetFields(flags))if(field.FieldType.IsGenericType&&field.FieldType.GetGenericTypeDefinition().FullName=="BepInEx.Configuration.ConfigEntry`1"){var entry=field.GetValue(plugin);metadata.AppendLine("armPolicy."+field.Name+"="+field.FieldType.GetProperty("Value").GetValue(entry,null));}
    System.IO.File.WriteAllText(metadataPath,metadata.ToString());
    warmupStart=System.Diagnostics.Stopwatch.GetTimestamp();watchdogStart=warmupStart;state["status"]="warmup";loader["status"]="capture active";
    EditorApplication.isPaused=false;
    return "Armed "+label+"; classification=editor-real-map-no-bots; warmup="+warmup+"s capture="+duration+"s; auto-pause/export/restore; "+directory;
}catch(Exception ex){failure=ex.ToString();request("arm error");cleanup();throw;}
