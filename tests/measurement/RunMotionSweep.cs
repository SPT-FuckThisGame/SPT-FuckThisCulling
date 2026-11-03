// Method-body snippet. Execute only on explicit request through Invoke-Bridge.ps1 -Snippet <this path>.
// Scripted motion and scope-sweep measurement for an Editor-hosted raid (mode D, actual Plugin lifecycle).
// Arguments: write @@OUT@@/measurement/motion-sweep.args first (UTF-8, one key=value per line, '#' comments):
//   label=<unique directory name>           required
//   seed=<int>                              default 1; seeds flick/reversal/scoped-flick amplitudes, ramps and holds
//   segments=all|strafe,lean,flick,ads,zoom,scoped   default all (groups; ads-release is appended when ADS is left on)
//   warmupFrames=<int 30..3000>             default 240 FPS pose frames before the settle check
//   settleStableFrames=<int 10..600>        default 90: owned-count window that must stay within max(8, 1%)
//   maxSettleFrames=<int 0..6000>           default 1500: after this the script starts anyway, settled=false is recorded
//   oracle=true|false                       default true: per-frame physics line-of-sight truth (see docs/development.md)
//   oracleMaxDistance=<m>                   default 150; hidden renderers farther than this are not tested
//   maxCandidates=<int 64..20000>           default 4000 nearest in-frustum hidden renderers tested per frame; overflow is counted
//   pointCap=<int 1..9>                     default 4: clear sample points counted per renderer (stops there)
//   minClearPoints=<int 1..pointCap>        default 1: clear points required to call a renderer visible in truth
//   resolveFrames=<int 0..30>               default 3: non-visible frames tolerated before an episode counts as resolved
//   strafeAmplitude=<m>                     default 0.8
//   allowUnavailable=true|false             default false: skip segments whose player prerequisites are missing (recorded)
//   maxRows=<int 600..40000>                default 12000 recorded FPS frames (warmup and script)
//   maxWallSeconds=<s>                      default 1200
//   override.<setting name>=<value>   a PluginSettings entry name (a Plugin ConfigEntry field on the aac2d6a baseline), e.g. override.NearZoneDistance=0 (restored on finish; installed config is never saved)
// One bounded arm per invocation, never another raid. No extra Camera.Render. Output: @@OUT@@/measurement/<label>/.
// Engine layouts: renderer/kind/proxy/retired/rawBounds are read from VisibilityEngine.Entry on the aac2d6a baseline and from EngineCore.Registry (RendererRegistry.Renderer/Kind/IsProxy/IsRetired/RawBounds) on later builds.
@@FIXTURE_KIT@@
const string root="@@OUT@@/measurement";
const string argsPath=root+"/motion-sweep.args";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
var invariant=System.Globalization.CultureInfo.InvariantCulture;
foreach(string leaseKey in new[]{"FuckThisCulling.MeasurementCapture","FuckThisCulling.MeasurementOverhead","FuckThisCulling.MeasurementMotionSweep"}){
    var existing=AppDomain.CurrentDomain.GetData(leaseKey) as Dictionary<string,object>;
    if(existing!=null&&existing.ContainsKey("active")&&(bool)existing["active"])throw new InvalidOperationException("Active capture/control: "+leaseKey);
}
if(!EditorApplication.isPlaying||!EditorApplication.isPaused||EditorApplication.isCompiling||EditorApplication.isUpdating)throw new InvalidOperationException("Paused, idle Play Mode required");
var loader=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementPlugin") as Dictionary<string,object>;
if(loader==null||!loader.ContainsKey("plugin")||!loader.ContainsKey("go")||!loader.ContainsKey("assembly"))throw new InvalidOperationException("Actual measurement plugin loader state required (LoadMeasurementPlugin)");
var plugin=loader["plugin"] as MonoBehaviour;var go=loader["go"] as GameObject;var assembly=loader["assembly"] as Assembly;
if(plugin==null||go==null||plugin.gameObject!=go||plugin.GetType().Assembly!=assembly||!plugin.isActiveAndEnabled)throw new InvalidOperationException("Owned actual plugin is not active");
if(Resources.FindObjectsOfTypeAll<MonoBehaviour>().Any(x=>x!=null&&x!=plugin&&x.GetType().FullName=="FuckThisCulling.Plugin"))throw new InvalidOperationException("Another research plugin exists");
var world=Comfort.Common.Singleton<EFT.GameWorld>.Instantiated?Comfort.Common.Singleton<EFT.GameWorld>.Instance:null;
var game=Comfort.Common.Singleton<EFT.AbstractGame>.Instantiated?Comfort.Common.Singleton<EFT.AbstractGame>.Instance:null;
var camera=Camera.main;
if(world==null||game==null||game.Status.ToString()!="Started"||world.MainPlayer==null||world.MainPlayer.HealthController==null||!world.MainPlayer.HealthController.IsAlive||camera==null||camera.name!="FPS Camera")throw new InvalidOperationException("Started alive FPS-camera raid required");
var player=world.MainPlayer;var startedStatus=game.Status;
if(!System.IO.File.Exists(argsPath))throw new InvalidOperationException("Write the arguments file first: "+argsPath);
// ---- arguments -------------------------------------------------------------------------------------------------------
var args=new Dictionary<string,string>();var overrides=new Dictionary<string,string>();
foreach(string rawLine in System.IO.File.ReadAllLines(argsPath)){
    string line=rawLine.Trim();if(line.Length==0||line[0]=='#')continue;
    int eq=line.IndexOf('=');if(eq<=0)throw new ArgumentException("Bad argument line: "+line);
    string key=line.Substring(0,eq).Trim(),value=line.Substring(eq+1).Trim();
    if(key.StartsWith("override.")){if(overrides.ContainsKey(key.Substring(9)))throw new ArgumentException("Duplicate "+key);overrides[key.Substring(9)]=value;continue;}
    if(args.ContainsKey(key))throw new ArgumentException("Duplicate argument: "+key);
    args[key]=value;
}
foreach(string key in args.Keys)if(!new[]{"label","seed","segments","warmupFrames","settleStableFrames","maxSettleFrames","oracle","oracleMaxDistance","maxCandidates","pointCap","minClearPoints","resolveFrames","strafeAmplitude","allowUnavailable","maxRows","maxWallSeconds"}.Contains(key))throw new ArgumentException("Unknown argument: "+key);
string ArgString(string name,string fallback){return args.ContainsKey(name)?args[name]:fallback;}
int ArgInt(string name,int fallback,int low,int high){int v=args.ContainsKey(name)?int.Parse(args[name],invariant):fallback;if(v<low||v>high)throw new ArgumentException(name+" must be in ["+low+","+high+"]");return v;}
double ArgDouble(string name,double fallback,double low,double high){double v=args.ContainsKey(name)?double.Parse(args[name],invariant):fallback;if(double.IsNaN(v)||double.IsInfinity(v)||v<low||v>high)throw new ArgumentException(name+" must be in ["+low+","+high+"]");return v;}
bool ArgBool(string name,bool fallback){if(!args.ContainsKey(name))return fallback;bool v;if(!bool.TryParse(args[name],out v))throw new ArgumentException(name+" must be true or false");return v;}
if(!args.ContainsKey("label"))throw new ArgumentException("label is required");
string label=args["label"];
if(string.IsNullOrWhiteSpace(label)||label=="."||label==".."||label.Length>100||label.Trim()!=label||label.IndexOfAny(System.IO.Path.GetInvalidFileNameChars())>=0||label.Contains("/")||label.Contains("\\"))throw new ArgumentException("Invalid unique local label");
int seed=ArgInt("seed",1,int.MinValue,int.MaxValue);
int warmupFrames=ArgInt("warmupFrames",240,30,3000),settleStableFrames=ArgInt("settleStableFrames",90,10,600),maxSettleFrames=ArgInt("maxSettleFrames",1500,0,6000);
bool oracle=ArgBool("oracle",true),allowUnavailable=ArgBool("allowUnavailable",false);
float oracleMaxDistance=(float)ArgDouble("oracleMaxDistance",150,5,2000);
int maxCandidates=ArgInt("maxCandidates",4000,64,20000),pointCap=ArgInt("pointCap",4,1,9),resolveFrames=ArgInt("resolveFrames",3,0,30);
int minClearPoints=ArgInt("minClearPoints",1,1,pointCap);
float strafeAmplitude=(float)ArgDouble("strafeAmplitude",0.8,0.1,3);
int maxRows=ArgInt("maxRows",12000,600,40000);double maxWallSeconds=ArgDouble("maxWallSeconds",1200,60,7200);
var groupSet=new HashSet<string>(ArgString("segments","all").Split(new[]{','},StringSplitOptions.RemoveEmptyEntries).Select(s=>s.Trim()));
foreach(string group in groupSet)if(!new[]{"all","strafe","lean","flick","ads","zoom","scoped"}.Contains(group))throw new ArgumentException("Unknown segment group: "+group);
bool GroupOn(string group){return groupSet.Contains("all")||groupSet.Contains(group);}
string directory=root+"/"+label;
if(System.IO.Directory.Exists(directory)||System.IO.File.Exists(directory))throw new InvalidOperationException("Label already exists: "+directory);
// ---- external type lookup (global-namespace EFT types are resolved by name so a changed build fails with a clear message) --
Type FindType(string name){foreach(var asm in AppDomain.CurrentDomain.GetAssemblies()){Type t=null;try{t=asm.GetType(name,false);}catch{}if(t!=null)return t;}return null;}
var maskType=FindType("LayersMaskController");var maskField=maskType==null?null:maskType.GetField("HighPolyWithTerrainMask",statics);
int rayMask=maskField==null?0:((LayerMask)maskField.GetValue(null)).value;
if(oracle&&rayMask==0)throw new NotSupportedException("LayersMaskController.HighPolyWithTerrainMask unavailable or zero; refusing an oracle without a verified collider mask (set oracle=false for counters only)");
var zoomType=FindType("ScopeZoomHandler");
// ---- script (deterministic: seed + fixed tables; commanded yaw offsets are precomputed and hashed) -----------------------
uint rngState=unchecked((uint)seed*2654435761u+0x9E3779B9u);if(rngState==0)rngState=0x1234567u;
float Rand01(){rngState^=rngState<<13;rngState^=rngState>>17;rngState^=rngState<<5;return (rngState&0xFFFFFFu)/16777216f;}
void Ramp(List<float> track,float target,int rampFrames){float origin=track.Count==0?0f:track[track.Count-1];for(int n=1;n<=rampFrames;n++){float t=n/(float)rampFrames;float eased=t*t*(3f-2f*t);track.Add(origin+(target-origin)*eased);}}
void HoldTrack(List<float> track,int holdFrames){float v=track.Count==0?0f:track[track.Count-1];for(int n=0;n<holdFrames;n++)track.Add(v);}
float[] BuildFlicks(int count,float minAmp,float maxAmp,int minRamp,int maxRamp,int minHold,int maxHold){
    var track=new List<float>();HoldTrack(track,10);
    for(int n=0;n<count;n++){
        float dir=Rand01()<.5f?-1f:1f;float amp=minAmp+Rand01()*(maxAmp-minAmp);
        int ramp=minRamp+(int)(Rand01()*(maxRamp-minRamp+1)),hold=minHold+(int)(Rand01()*(maxHold-minHold+1));
        Ramp(track,dir*amp,ramp);HoldTrack(track,hold);Ramp(track,0f,ramp*2);HoldTrack(track,hold);
    }
    return track.ToArray();
}
float[] BuildReversals(int count,float minAmp,float maxAmp,int rampFrames,int holdFrames){
    var track=new List<float>();HoldTrack(track,10);float sign=Rand01()<.5f?-1f:1f;
    for(int n=0;n<count;n++){float amp=minAmp+Rand01()*(maxAmp-minAmp);Ramp(track,sign*amp,rampFrames);HoldTrack(track,holdFrames);sign=-sign;}
    Ramp(track,0f,rampFrames*2);HoldTrack(track,10);return track.ToArray();
}
float[] BuildSweep(float amplitude,int period,int cycles){var sweep=new float[period*cycles];for(int n=0;n<sweep.Length;n++)sweep[n]=amplitude*Mathf.Sin(2f*Mathf.PI*n/period);return sweep;}
var segNames=new List<string>();var segGroups=new List<string>();var segLens=new List<int>();var segAim=new List<int>();var segTilt=new List<float>();var segZoom=new List<bool>();
var segStrafeAmp=new List<float>();var segStrafePeriod=new List<float>();var segYaw=new List<float[]>();
void AddSegment(string name,string group,int length,int aim=-1,float tilt=float.NaN,bool zoom=false,float strafeAmp=0f,float strafePeriod=0f,float[] yaw=null){
    if(yaw!=null)length=yaw.Length;
    segNames.Add(name);segGroups.Add(group);segLens.Add(length);segAim.Add(aim);segTilt.Add(tilt);segZoom.Add(zoom);segStrafeAmp.Add(strafeAmp);segStrafePeriod.Add(strafePeriod);segYaw.Add(yaw);
}
AddSegment("strafe-slow","strafe",480,strafeAmp:strafeAmplitude,strafePeriod:240f);
AddSegment("strafe-fast","strafe",360,strafeAmp:strafeAmplitude,strafePeriod:90f);
AddSegment("lean-in-right","lean",90,tilt:5f);AddSegment("lean-out-right","lean",90,tilt:0f);
AddSegment("lean-in-left","lean",90,tilt:-5f);AddSegment("lean-out-left","lean",90,tilt:0f);
AddSegment("yaw-flick","flick",0,yaw:BuildFlicks(6,50f,120f,4,10,20,40));
AddSegment("yaw-reversal","flick",0,yaw:BuildReversals(8,30f,70f,5,4));
for(int cycle=1;cycle<=3;cycle++){AddSegment("ads-enter-"+cycle,"ads",90,aim:1);AddSegment("ads-exit-"+cycle,"ads",60,aim:0);}
AddSegment("zoom-hold","zoom",60,aim:1);
for(int step=1;step<=4;step++)AddSegment("zoom-step-"+step,"zoom",60,zoom:true);
AddSegment("scoped-hold","scoped",60,aim:1);
AddSegment("scoped-yaw-slow","scoped",0,aim:1,yaw:BuildSweep(10f,240,2));
AddSegment("scoped-yaw-medium","scoped",0,aim:1,yaw:BuildSweep(25f,120,2));
AddSegment("scoped-yaw-fast","scoped",0,aim:1,yaw:BuildSweep(40f,60,3));
AddSegment("scoped-flick","scoped",0,aim:1,yaw:BuildFlicks(4,15f,40f,4,8,15,30));
// ---- player capability preflight -------------------------------------------------------------------------------------------
var movement=player.MovementContext;var firearm=player.HandsController as EFT.Player.FirearmController;
bool canTilt=movement!=null&&!movement.InMountState&&!movement.UsedSimplifiedSkeleton;bool canAim=firearm!=null;
var zoomHandlers=new List<Component>();
if(zoomType!=null)foreach(var found in Object.FindObjectsOfType(zoomType)){var comp=found as Component;var adjustable=zoomType.GetField("_adjustableOpticData",flags);if(comp!=null&&comp.gameObject.activeInHierarchy&&adjustable!=null&&adjustable.GetValue(comp)!=null)zoomHandlers.Add(comp);}
var forceZoom=zoomType==null?null:zoomType.GetMethod("ForceChangeScopeState",flags);var zoomFovField=zoomType==null?null:zoomType.GetField("_filedOfView",flags);
bool canZoom=canAim&&zoomHandlers.Count>0&&forceZoom!=null;
var unavailable=new List<string>();var keep=new List<int>();
for(int s=0;s<segNames.Count;s++){
    string reason=null;
    if(!GroupOn(segGroups[s]))continue;
    if(!float.IsNaN(segTilt[s])&&!canTilt)reason="no usable MovementContext for lean";
    else if((segAim[s]>=0||segZoom[s]||segGroups[s]=="scoped")&&!canAim)reason="player has no FirearmController in hands";
    else if(segZoom[s]&&!canZoom)reason="no active adjustable-zoom ScopeZoomHandler (variable-zoom optic required)";
    if(reason==null)keep.Add(s);else unavailable.Add(segNames[s]+": "+reason);
}
if(unavailable.Count>0&&!allowUnavailable)throw new InvalidOperationException("Segment prerequisites missing (set allowUnavailable=true to skip and record them, or equip/mount what is needed): "+string.Join("; ",unavailable));
if(keep.Count==0)throw new InvalidOperationException("Script is empty after availability filtering");
// A trailing ADS release keeps the player's aiming state independent of the last selected segment.
int lastAim=-1;foreach(int s in keep){if(segAim[s]>=0)lastAim=segAim[s];else if(segGroups[s]=="scoped"||segZoom[s])lastAim=1;}
var order=new List<int>(keep);
if(lastAim==1){AddSegment("ads-release","ads",90,aim:0);order.Add(segNames.Count-1);}
int segmentCount=order.Count;var segFrameStart=new int[segmentCount];int totalFrames=0;
for(int s=0;s<segmentCount;s++){segFrameStart[s]=totalFrames;totalFrames+=segLens[order[s]];}
var frameSegment=new int[totalFrames];
for(int s=0;s<segmentCount;s++)for(int n=0;n<segLens[order[s]];n++)frameSegment[segFrameStart[s]+n]=s;
string HashText(string text){using(var sha=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text))).Replace("-","").ToLowerInvariant();}
var scriptText=new System.Text.StringBuilder();
scriptText.AppendLine("script=motion-sweep-v1;seed="+seed+";strafeAmplitude="+strafeAmplitude.ToString("R",invariant)+";groups="+string.Join(",",groupSet.OrderBy(x=>x)));
for(int s=0;s<segmentCount;s++){
    int id=order[s];var yawText=new System.Text.StringBuilder();if(segYaw[id]!=null)foreach(float v in segYaw[id])yawText.Append(v.ToString("R",invariant)).Append(';');
    scriptText.AppendLine(s+"|"+segNames[id]+"|"+segGroups[id]+"|frames="+segLens[id]+"|start="+segFrameStart[s]+"|aim="+segAim[id]+"|tilt="+(float.IsNaN(segTilt[id])?"none":segTilt[id].ToString("R",invariant))+"|zoom="+segZoom[id]+"|strafe="+segStrafeAmp[id].ToString("R",invariant)+"/"+segStrafePeriod[id].ToString("R",invariant)+"|yawFrames="+(segYaw[id]==null?0:segYaw[id].Length)+"|yawSha256="+(segYaw[id]==null?"none":HashText(yawText.ToString())));
}
string scriptSha=HashText(scriptText.ToString());
// ---- actual plugin/engine API binding ----------------------------------------------------------------------------------------------
Func<T> FieldReader<T>(FieldInfo field,object owner){
    if(field==null)throw new MissingFieldException("Required actual-plugin field absent");
    var access=System.Linq.Expressions.Expression.Field(field.IsStatic?null:System.Linq.Expressions.Expression.Constant(owner,field.DeclaringType),field);
    return System.Linq.Expressions.Expression.Lambda<Func<T>>(System.Linq.Expressions.Expression.Convert(access,typeof(T))).Compile();
}
// The aac2d6a engine keeps the hide/restore transition counters as fields; later builds forward them from RendererSuppression as get-only properties.
Func<long> CounterReader(object engine,string name){
    var owner=KitOwner(engine,name);var owningType=owner.GetType();
    var counter=KitMember(owningType,name)??throw new MissingMemberException(owningType.FullName,name);
    if(counter is FieldInfo counterField)return FieldReader<long>(counterField,owner);
    var counterGetter=((PropertyInfo)counter).GetGetMethod(true)??throw new MissingMemberException(owningType.FullName,name);
    return (Func<long>)Delegate.CreateDelegate(typeof(Func<long>),owner,counterGetter);
}
var api=KitPluginApi(assembly);var type=plugin.GetType();
var benchmark=KitApiGet<Func<object,object>>(api,"benchmark")(plugin);
if(benchmark==null)throw new InvalidOperationException("Actual Plugin Awake incomplete");
var benchmarkActive=(Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>),benchmark,benchmark.GetType().GetProperty("Active",flags).GetGetMethod(true));
var readMetrics=KitApiGet<Func<object>>(api,"activeMeasurement");
if(benchmarkActive()||readMetrics()!=null)throw new InvalidOperationException("Benchmark/runtime measurement already active");
var setMode=KitApiGet<Func<object,Action<int>>>(api,"setMode")(plugin);
var readMode=KitApiGet<Func<object,Func<int>>>(api,"readMode")(plugin);
var engineType=KitApiGet<Type>(api,"engineType");var readEngine=KitApiGet<Func<object,Func<object>>>(api,"readEngine")(plugin);
// aac2d6a keeps per-slot state on a nested Entry and the engine's _entries list; builds after WP2.7 have neither (null here), their slot count is the registry's Count.
var entryType=engineType.GetNestedType("Entry",flags);
Func<object,T> EntryReader<T>(string fieldName){
    var field=entryType.GetField(fieldName,flags);if(field==null)throw new MissingFieldException("Entry."+fieldName+" absent in this build");
    var param=System.Linq.Expressions.Expression.Parameter(typeof(object),"entry");
    return System.Linq.Expressions.Expression.Lambda<Func<object,T>>(System.Linq.Expressions.Expression.Convert(System.Linq.Expressions.Expression.Field(System.Linq.Expressions.Expression.Convert(param,entryType),field),typeof(T)),param).Compile();
}
// aac2d6a keeps the slot identity (renderer/kind/proxy/retired/rawBounds) on Entry; later builds moved it to EngineCore.Registry, bound per engine instance at arm time (slot* readers).
bool entryLayout=entryType?.GetField("renderer",flags)!=null;
Func<object,MeshRenderer> entryRenderer=null;Func<object,int> entryKind=null;Func<object,bool> entryProxy=null,entryRetired=null;Func<object,Bounds> entryBounds=null;
if(entryLayout){entryRenderer=EntryReader<MeshRenderer>("renderer");entryKind=EntryReader<int>("kind");entryProxy=EntryReader<bool>("proxy");entryRetired=EntryReader<bool>("retired");entryBounds=EntryReader<Bounds>("rawBounds");}
// aac2d6a keeps disabledHide on Entry; later builds keep it in the engine's SuppressionLedger, bound per engine instance at arm time (slotDisabledHide).
Func<object,bool> entryDisabledHide=entryType?.GetField("disabledHide",flags)!=null?EntryReader<bool>("disabledHide"):null;
Func<int,bool> slotDisabledHide=null;
Func<int,MeshRenderer> slotRenderer=null;Func<int,int> slotKind=null;Func<int,bool> slotProxy=null,slotRetired=null;Func<int,Bounds> slotBounds=null;
var config=type.BaseType.GetProperty("Config",flags).GetValue(plugin,null);var saveProperty=config.GetType().GetProperty("SaveOnConfigSet");
if((bool)saveProperty.GetValue(config,null))throw new InvalidOperationException("Loader Config.SaveOnConfigSet must already be false");
var readSave=System.Linq.Expressions.Expression.Lambda<Func<bool>>(System.Linq.Expressions.Expression.Property(System.Linq.Expressions.Expression.Constant(config),saveProperty)).Compile();
// Settings owner: Plugin.Settings (PluginSettings) or, for the aac2d6a baseline DLL, the Plugin itself; each runner-controlled entry lists its legacy name first.
var settings=KitApiGet<Func<object,object>>(api,"settings")(plugin);
var names=new[]{new[]{"_overlaySetting","Overlay"},new[]{"_debugSetting","KeepAllResearchGeometryVisible"},new[]{"GpuTimers"}};
var entries=new object[names.Length];var properties=new PropertyInfo[names.Length];var originals=new object[names.Length];
for(int n=0;n<names.Length;n++){entries[n]=KitSettingEntry(settings,names[n]);properties[n]=entries[n].GetType().GetProperty("Value");originals[n]=properties[n].GetValue(entries[n],null);}
if((bool)originals[1])throw new InvalidOperationException("Installed runtime policy must already disable geometry-visibility debug; runner does not override that policy");
var overrideEntries=new List<object>();var overrideProperties=new List<PropertyInfo>();var overrideOriginals=new List<object>();var overrideValues=new List<object>();var overrideNames=new List<string>();
foreach(var pair in overrides){
    var entry=KitSettingEntryOrNull(settings,pair.Key);
    if(entry==null)throw new ArgumentException("override."+pair.Key+" is not a Plugin ConfigEntry field");
    if(entries.Any(controlled=>ReferenceEquals(controlled,entry)))throw new ArgumentException("override."+pair.Key+" is controlled by the runner");
    var property=entry.GetType().GetProperty("Value");
    object newValue=property.PropertyType.IsEnum?Enum.Parse(property.PropertyType,pair.Value):Convert.ChangeType(pair.Value,property.PropertyType,invariant);
    overrideEntries.Add(entry);overrideProperties.Add(property);overrideOriginals.Add(property.GetValue(entry,null));overrideValues.Add(newValue);overrideNames.Add(pair.Key);
}
// ---- player drivers (typed EFT API, as used by TarkovRebuildAutoRaid) -----------------------------------------------------
var originalRotation=player.Rotation;float originalTilt=movement==null?0f:movement.Tilt;bool originalAiming=firearm!=null&&firearm.IsAiming;
float originalZoomFov=zoomHandlers.Count>0&&zoomFovField!=null?(float)zoomFovField.GetValue(zoomHandlers[0]):-1f;
var position=camera.transform.position;var rotation=camera.transform.rotation;bool wasEnabled=plugin.enabled;
// ---- provenance ---------------------------------------------------------------------------------------------------------------
System.IO.Directory.CreateDirectory(directory);
string metadataPath=directory+"/motion-sweep.metadata.txt",framesPath=directory+"/frames.csv",episodesPath=directory+"/episodes.csv",scriptPath=directory+"/script.txt",argsCopyPath=directory+"/args.txt";
System.IO.File.Copy(argsPath,argsCopyPath);System.IO.File.WriteAllText(scriptPath,scriptText.ToString());
var metadata=new System.Text.StringBuilder(24000);
Func<string,string> hash=path=>{if(!System.IO.File.Exists(path))return "unavailable";using(var sha=System.Security.Cryptography.SHA256.Create())using(var stream=System.IO.File.OpenRead(path))return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();};
Func<double,string> number=v=>v.ToString("R",invariant);
metadata.AppendLine("schema=motion-sweep-1").AppendLine("classification=editor-real-map-no-bots-motion-sweep").AppendLine("claims=diagnostic Editor measurement of FTC missed renderers and reveal latency under scripted motion; not normal-client timing, presentation FPS, bot/AA/in-game visual acceptance or a performance claim");
metadata.AppendLine("label="+label).AppendLine("mode=D via actual Plugin.SetMode(3); actual PC geometry gate").AppendLine("seed="+seed).AppendLine("script.sha256="+scriptSha).AppendLine("script.frames="+totalFrames).AppendLine("script.segments="+segmentCount).AppendLine("script.groups="+string.Join(",",groupSet.OrderBy(x=>x)));
metadata.AppendLine("script.unavailable="+(unavailable.Count==0?"none":string.Join("; ",unavailable))).AppendLine("args.sha256="+hash(argsPath));
metadata.AppendLine("arg.warmupFrames="+warmupFrames).AppendLine("arg.settleStableFrames="+settleStableFrames).AppendLine("arg.maxSettleFrames="+maxSettleFrames).AppendLine("arg.oracle="+oracle).AppendLine("arg.oracleMaxDistance="+number(oracleMaxDistance)).AppendLine("arg.maxCandidates="+maxCandidates).AppendLine("arg.pointCap="+pointCap).AppendLine("arg.minClearPoints="+minClearPoints).AppendLine("arg.resolveFrames="+resolveFrames).AppendLine("arg.strafeAmplitude="+number(strafeAmplitude)).AppendLine("arg.maxRows="+maxRows).AppendLine("arg.maxWallSeconds="+number(maxWallSeconds));
metadata.AppendLine("overrides="+(overrideNames.Count==0?"none":string.Join(",",overrideNames.Select((nm,ix)=>nm+"="+overrideValues[ix]))));
metadata.AppendLine("driver.strafe=camera transform override at Camera.onPreCull from the arm-time pose (frame-indexed sinusoid along arm-time camera-right); player does not move");
metadata.AppendLine("driver.lean=MovementContext.SetTilt(+/-5 or 0, false) at segment entry (EFT then smooths the camera over its own frames)").AppendLine("driver.yaw=Player.Rotation=(arm-time yaw+commanded offset, arm-time pitch) every frame at Camera.onPreCull (effective one frame later); offsets precomputed and hashed");
metadata.AppendLine("driver.ads=FirearmController.SetAim(bool) at segment entry; success is recorded per frame as aiming/opticLive, never assumed").AppendLine("driver.zoom=ScopeZoomHandler.ForceChangeScopeState() per step (jumps between the optic's min and max zoom; no intermediate zoom values are driven)");
metadata.AppendLine("driver.limits=pose override and player drivers execute once per FPS camera preCull frame; script frames are frame-indexed so repeated runs replay the same commands regardless of frame time; Editor frame times (and the 0.4 s time-based ADS-exit hide block) are not frame-locked");
metadata.AppendLine("truth.definition=hidden-while-visible: renderer is FTC-owned-hidden at FPS postRender of frame f, inside the FPS (or live optic) frustum by its engine-registered unpadded world AABB (Entry.rawBounds) within oracleMaxDistance, and at least minClearPoints of 9 interior sample points (center + 8 corners shrunk to 75%, capped at pointCap) have an unobstructed physics ray from the camera (LayersMaskController.HighPolyWithTerrainMask, triggers ignored; a first hit inside the AABB expanded by 0.2 m counts as the renderer itself)");
metadata.AppendLine("truth.zeroAge=the ray test uses the pose actually rendered in frame f and collider state at that frame, independent of any Hi-Z result age").AppendLine("truth.episode=maximal run of oracle-visible frames for one owned renderer (gaps up to resolveFrames tolerated); ends revealed (FTC released the renderer), resolved (truth no longer visible while still hidden), identity (entry reassigned) or stopped (window end)");
metadata.AppendLine("truth.latency=revealed episodes only: frames and Unity unscaled-delta ms from the first oracle-visible frame to the frame FTC no longer owned the renderer; resolved/stopped episodes are censored, never latency samples");
metadata.AppendLine("truth.limits=physics colliders are not render meshes: foliage, fences, glass, decals and renderers without colliders do not block rays (false misses); thin colliders without render meshes block them (false occlusion); one-sided single-ray tests can miss peek-around visibility; AABB frustum tests are conservative; the oracle is an upper-bound proxy, not rendered-pixel truth; hide+restore within one frame is invisible to the set diff (engine counter deltas are recorded to expose it)");
metadata.AppendLine("sampleBoundary=FPS Camera.onPostRender after the engine consumed/applied results for the frame (state as rendered); harness oracle time is part of frame time and is recorded as oracleMs");
metadata.AppendLine("sourceAssembly="+assembly.Location).AppendLine("mvid="+assembly.ManifestModule.ModuleVersionId).AppendLine("assembly.sha256="+hash(assembly.Location));
metadata.AppendLine("runtime.fuckthisculling.sha256="+hash("@@ASSETS@@/fuckthisculling")).AppendLine("runtime.FuckThisCullingTiming.dll.sha256="+hash("@@BIN@@/FuckThisCullingTiming.dll"));
metadata.AppendLine("snapshot.path="+root+"/installed-config-before.cfg").AppendLine("snapshot.sha256="+hash(root+"/installed-config-before.cfg"));
metadata.AppendLine("loadedConfig.path="+config.GetType().GetProperty("ConfigFilePath").GetValue(config,null)).AppendLine("loadedConfig.SaveOnConfigSet=false; never Save/Reload").AppendLine("installedConfig.sha256="+hash("@@SPT@@/BepInEx/config/"+assembly.GetType("FuckThisCulling.PluginInfo",true).GetField("Guid").GetRawConstantValue()+".cfg"));
foreach(string file in System.IO.Directory.GetFiles("@@REPO@@/src/FuckThisCulling","*.cs",System.IO.SearchOption.AllDirectories).Where(p=>!p.Replace((char)92,(char)47).Contains("/obj/")&&!p.Replace((char)92,(char)47).Contains("/bin/")).OrderBy(x=>x))metadata.AppendLine("source."+System.IO.Path.GetFileName(file)+".sha256="+hash(file));
metadata.AppendLine("unity="+Application.unityVersion).AppendLine("device="+SystemInfo.graphicsDeviceType+";"+SystemInfo.graphicsDeviceName).AppendLine("location="+world.LocationId).AppendLine("game="+game.Status).AppendLine("playerAlive="+player.HealthController.IsAlive);
metadata.AppendLine("camera="+camera.name+";id="+camera.GetInstanceID()+";pixels="+camera.pixelWidth+"x"+camera.pixelHeight+";fov="+number(camera.fieldOfView)).AppendLine("originalPosition="+position.ToString("R")).AppendLine("originalRotation="+rotation.ToString("R")).AppendLine("originalEuler="+rotation.eulerAngles.ToString("R"));
metadata.AppendLine("player.rotation="+originalRotation.ToString("R")).AppendLine("player.tilt="+number(originalTilt)).AppendLine("player.aiming="+originalAiming).AppendLine("player.firearm="+(firearm==null?"none":firearm.Item.StringTemplateId));
metadata.AppendLine("zoom.handlers="+zoomHandlers.Count+";originalFov="+number(originalZoomFov)).AppendLine("physics.mask=0x"+rayMask.ToString("X8")).AppendLine("physics.queriesHitBackfaces="+Physics.queriesHitBackfaces).AppendLine("antiAliasing.msaa="+QualitySettings.antiAliasing);
metadata.AppendLine("SPT_DIR="+Environment.GetEnvironmentVariable("SPT_DIR")).AppendLine("extraBundle="+Environment.GetEnvironmentVariable("TARKOVREBUILD_EXTRA_SHADER_BUNDLE")).AppendLine("sceneViewCulling="+SessionState.GetBool("TarkovRebuild.CullingFollowsSceneView",false));
metadata.AppendLine("qpc.frequency="+System.Diagnostics.Stopwatch.Frequency).AppendLine("arm.utc="+DateTime.UtcNow.ToString("O")).AppendLine("arm.qpc="+System.Diagnostics.Stopwatch.GetTimestamp());
var configFields=KitSettingEntries(settings);
foreach(var setting in configFields)metadata.AppendLine("installedPolicy."+setting.name+"="+setting.type.GetProperty("Value").GetValue(setting.entry,null));
// ---- per-frame state -----------------------------------------------------------------------------------------------------------
var state=new Dictionary<string,object>{{"active",true},{"status","arming"},{"owner","MotionSweep"},{"label",label},{"classification","editor-real-map-no-bots-motion-sweep"},{"directory",directory},{"metadataPath",metadataPath},{"error",""},{"reason",""}};
var priorCapture=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementCapture");
object expectedEngine=null;Func<int> ownedCountNow=null;Func<int,int> ownedAtNow=null;System.Collections.IList entryList=null;Func<int> slotCountNow=null;
Func<bool> engineInvalid=null,gateOff=null,opticLiveNow=null;Func<bool>[] policyGuards=null;Func<int> readAge=null;Func<long> readHides=null,readRestores=null,readSubmitted=null,readAccepted=null,readRejected=null;Func<string> readRejection=null;Func<Camera> readOpticCamera=null;
int phase=0,poseFrames=0,lastPoseFrame=-1,lastPostFrame=-1,firstPoseFrame=-1,scriptStartPose=-1,scriptFrame=-1,currentSegment=-1,segmentFrame=0,settleStartPose=-1,rows=0;bool settled=false;
long warmupStart=0,endQpc=0,originQpc=0;double frequency=System.Diagnostics.Stopwatch.Frequency;
long watchdogStart=System.Diagnostics.Stopwatch.GetTimestamp();bool stopRequested=false;string finishReason="",failure="";
Camera.CameraCallback pre=null,post=null;EditorApplication.CallbackFunction tick=null;
var ownedHistory=new Queue<int>();
var framesSb=new System.Text.StringBuilder(1<<20);var episodesSb=new System.Text.StringBuilder(1<<18);
framesSb.AppendLine("row,frame,scriptFrame,segment,segmentFrame,measured,frameMs,cumMs,camX,camY,camZ,camYawDeg,camPitchDeg,rotDeltaDeg,posDeltaM,fov,cmdYawOffsetDeg,tilt,smoothedTilt,aiming,opticLive,opticFov,zoomFov,mode,rejection,resultAge,ownedCount,newHidesSet,revealsSet,hideTransitionsDelta,restoreTransitionsDelta,submittedDelta,acceptedDelta,rejectedDelta,oracle,inFrustumHidden,candidates,candidateOverflow,missedFps,missedOptic,missedAny,newEpisodes,episodesRevealed,episodesResolved,openEpisodes,oracleMs");
episodesSb.AppendLine("episode,entry,rendererId,rendererName,kind,disabledHide,startRow,startFrame,startScriptFrame,startSegment,measured,endRow,endFrame,endKind,latencyFrames,latencyMs,visibleFrames,spanFrames,startKind,hiddenFramesBeforeStart,startDistance,startVisFps,startVisOptic,opticLiveAtStart,aimingAtStart,maxClearPoints,resultAgeAtStart,resultAgeMax,resultAgeAtEnd,rotDegPerFrameAtStart");
var cumMs=new List<double>(maxRows);var rowFrames=new List<int>(maxRows);var rowScriptFrames=new List<int>(maxRows);var rowMeasured=new List<bool>(maxRows);
int capacity=0;int[] ownedSince=new int[0],stamp=new int[0],epStart=new int[0],epLastVis=new int[0],epVisible=new int[0],epClear=new int[0],epAgeStart=new int[0],epAgeMax=new int[0],epSegment=new int[0],epFlags=new int[0],candIndex=new int[0];
float[] epDistance=new float[0],epRotRate=new float[0],candKey=new float[0];MeshRenderer[] trackedRenderer=new MeshRenderer[0];
int episodeSerial=0,episodesRevealedTotal=0,episodesResolvedTotal=0,episodesIdentityTotal=0,episodesStoppedTotal=0;
var openEpisodes=new List<int>();var previousOwned=new List<int>();
var latencyFrames=new List<int>();
long totalHides=0,totalReveals=0,totalMissedFrames=0,totalOracleTicks=0;int candidateOverflowFrames=0,rowsMeasured=0;
long lastHides=0,lastRestores=0,lastSubmitted=0,lastAccepted=0,lastRejected=0;Vector3 lastCameraPosition=position;Quaternion lastCameraRotation=rotation;bool haveLastCamera=false;
var fpsPlanes=new Plane[6];var opticPlanes=new Plane[6];
void Ensure(int needed){
    if(needed<=capacity)return;
    int next=Math.Max(needed+256,capacity+capacity/2);
    int old=capacity;
    Array.Resize(ref ownedSince,next);Array.Resize(ref stamp,next);Array.Resize(ref epStart,next);Array.Resize(ref epLastVis,next);Array.Resize(ref epVisible,next);Array.Resize(ref epClear,next);
    Array.Resize(ref epAgeStart,next);Array.Resize(ref epAgeMax,next);Array.Resize(ref epSegment,next);Array.Resize(ref epFlags,next);Array.Resize(ref candIndex,next);
    Array.Resize(ref epDistance,next);Array.Resize(ref epRotRate,next);Array.Resize(ref candKey,next);Array.Resize(ref trackedRenderer,next);
    for(int n=old;n<next;n++){ownedSince[n]=-1;epStart[n]=-1;}
    capacity=next;
}
string CsvText(string text){if(text==null)return "";return text.IndexOfAny(new[]{',','"','\n','\r'})>=0?"\""+text.Replace("\"","\"\"")+"\"":text;}
// Close one open episode. kind: 0 revealed, 1 resolved, 2 identity, 3 stopped.
void CloseEpisode(int index,int row,int kind){
    string[] kindNames={"revealed","resolved","identity","stopped"};
    var r=trackedRenderer[index];int startRow=epStart[index];
    int latF=kind==0?row-startRow:-1;double latM=kind==0?cumMs[row]-cumMs[startRow]:-1;
    if(kind==0){episodesRevealedTotal++;if(rowMeasured[startRow])latencyFrames.Add(latF);}else if(kind==1)episodesResolvedTotal++;else if(kind==2)episodesIdentityTotal++;else episodesStoppedTotal++;
    int flagsBits=epFlags[index];
    episodesSb.Append(episodeSerial++).Append(',').Append(index).Append(',').Append(r==null?0:r.GetInstanceID()).Append(',').Append(CsvText(r==null?"destroyed":r.name)).Append(',').Append(r==null?-1:slotKind(index)).Append(',').Append((flagsBits&32)!=0?1:0).Append(',')
        .Append(startRow).Append(',').Append(rowFrames[startRow]).Append(',').Append(rowScriptFrames[startRow]).Append(',').Append(epSegment[index]<0?"warmup":segNames[order[epSegment[index]]]).Append(',').Append(rowMeasured[startRow]?1:0).Append(',')
        .Append(row).Append(',').Append(rowFrames[Math.Min(row,rowFrames.Count-1)]).Append(',').Append(kindNames[kind]).Append(',').Append(latF).Append(',').Append(latM<0?"-1":number(latM)).Append(',').Append(epVisible[index]).Append(',').Append(row-startRow).Append(',')
        .Append((flagsBits&64)!=0?"hide-created":"became-visible").Append(',').Append(Math.Max(0,startRow-ownedSince[index])).Append(',').Append(number(epDistance[index])).Append(',').Append((flagsBits&1)!=0?1:0).Append(',').Append((flagsBits&2)!=0?1:0).Append(',').Append((flagsBits&4)!=0?1:0).Append(',').Append((flagsBits&8)!=0?1:0).Append(',')
        .Append(epClear[index]).Append(',').Append(epAgeStart[index]).Append(',').Append(epAgeMax[index]).Append(',').Append(readAge()).Append(',').Append(number(epRotRate[index])).AppendLine();
    epStart[index]=-1;
}
Func<Vector3,Bounds,int,int> countClear=(origin,box,cap)=>{
    var expanded=box;expanded.Expand(0.2f);if(expanded.Contains(origin))return cap;
    var center=box.center;var half=box.extents*0.75f;int clear=0;
    for(int p=0;p<9&&clear<cap;p++){
        int q=p-1;Vector3 target=p==0?center:center+new Vector3((q&1)!=0?half.x:-half.x,(q&2)!=0?half.y:-half.y,(q&4)!=0?half.z:-half.z);
        var delta=target-origin;float distance=delta.magnitude;if(distance<0.05f){clear++;continue;}
        RaycastHit hit;
        if(!Physics.Raycast(origin,delta/distance,out hit,distance,rayMask,QueryTriggerInteraction.Ignore)||expanded.Contains(hit.point))clear++;
    }
    return clear;
};
Action restore=()=>{
    var errors=new List<Exception>();
    try{if(firearm!=null&&player!=null&&ReferenceEquals(player.HandsController,firearm)&&firearm.IsAiming!=originalAiming)firearm.SetAim(originalAiming);}catch(Exception ex){errors.Add(ex);}
    try{if(movement!=null)movement.SetTilt(originalTilt,false);}catch(Exception ex){errors.Add(ex);}
    try{if(player!=null)player.Rotation=originalRotation;}catch(Exception ex){errors.Add(ex);}
    try{
        // Zoom only has two reachable states (min/max); return to the extreme nearest the original value.
        if(zoomFovField!=null&&forceZoom!=null&&zoomHandlers.Count>0&&zoomHandlers[0]!=null&&originalZoomFov>0f){
            float before=(float)zoomFovField.GetValue(zoomHandlers[0]);
            if(Mathf.Abs(before-originalZoomFov)>=0.01f){
                forceZoom.Invoke(zoomHandlers[0],null);
                float after=(float)zoomFovField.GetValue(zoomHandlers[0]);
                if(Mathf.Abs(after-originalZoomFov)>Mathf.Abs(before-originalZoomFov))forceZoom.Invoke(zoomHandlers[0],null);
            }
        }
    }catch(Exception ex){errors.Add(ex);}
    if(plugin!=null){
        try{setMode(0);}catch(Exception ex){errors.Add(ex);}
        for(int n=0;n<overrideEntries.Count;n++)try{overrideProperties[n].SetValue(overrideEntries[n],overrideOriginals[n],null);}catch(Exception ex){errors.Add(ex);}
        for(int n=0;n<entries.Length;n++)try{properties[n].SetValue(entries[n],originals[n],null);}catch(Exception ex){errors.Add(ex);}
        try{plugin.enabled=wasEnabled;}catch(Exception ex){errors.Add(ex);}
    }
    try{if(camera!=null)camera.transform.SetPositionAndRotation(position,rotation);}catch(Exception ex){errors.Add(ex);}
    if(errors.Count!=0)throw new AggregateException("Motion sweep restoration encountered errors",errors);
};
if(!loader.ContainsKey("baselineRestore"))loader["baselineRestore"]=restore;
Action<string> request=reason=>{if(phase>=2)return;finishReason=reason;endQpc=System.Diagnostics.Stopwatch.GetTimestamp();phase=2;state["status"]="pause pending";EditorApplication.isPaused=true;};
Action cleanup=()=>{
    if(phase==3)return;
    EditorApplication.isPaused=true;Camera.onPreCull-=pre;Camera.onPostRender-=post;EditorApplication.update-=tick;
    try{for(int n=openEpisodes.Count-1;n>=0;n--)CloseEpisode(openEpisodes[n],Math.Max(0,rows-1),3);openEpisodes.Clear();}catch(Exception ex){failure+="\nClose episodes: "+ex;}
    try{restore();}catch(Exception ex){failure+="\nRestore: "+ex;}
    try{System.IO.File.WriteAllText(framesPath,framesSb.ToString());System.IO.File.WriteAllText(episodesPath,episodesSb.ToString());}catch(Exception ex){failure+="\nCSV export: "+ex;}
    try{
        var sortedFrames=latencyFrames.OrderBy(x=>x).ToArray();
        metadata.AppendLine("finish.utc="+DateTime.UtcNow.ToString("O")).AppendLine("finish.reason="+finishReason).AppendLine("finish.qpc="+endQpc).AppendLine("warmup.start.qpc="+warmupStart).AppendLine("capture.origin.qpc="+originQpc);
        metadata.AppendLine("rows="+rows).AppendLine("rows.measured="+rowsMeasured).AppendLine("pose.first.frame="+firstPoseFrame).AppendLine("pose.frames="+poseFrames).AppendLine("script.start.poseFrame="+scriptStartPose).AppendLine("script.frames.completed="+Math.Max(0,scriptFrame)).AppendLine("settled="+settled).AppendLine("settle.startPoseFrame="+settleStartPose);
        metadata.AppendLine("totals.hidesSet="+totalHides).AppendLine("totals.revealsSet="+totalReveals).AppendLine("totals.missedRendererFrames="+totalMissedFrames).AppendLine("totals.episodes="+episodeSerial).AppendLine("totals.revealed="+episodesRevealedTotal).AppendLine("totals.resolved="+episodesResolvedTotal).AppendLine("totals.identity="+episodesIdentityTotal).AppendLine("totals.stopped="+episodesStoppedTotal);
        metadata.AppendLine("totals.candidateOverflowFrames="+candidateOverflowFrames).AppendLine("totals.oracleMs="+number(totalOracleTicks*1000.0/frequency)).AppendLine("latency.measuredRevealed.count="+sortedFrames.Length).AppendLine("latency.measuredRevealed.p50Frames="+(sortedFrames.Length==0?"unavailable":sortedFrames[(sortedFrames.Length-1)/2].ToString(invariant))).AppendLine("latency.measuredRevealed.maxFrames="+(sortedFrames.Length==0?"unavailable":sortedFrames[sortedFrames.Length-1].ToString(invariant)));
        metadata.AppendLine("outputs=frames.csv,episodes.csv,script.txt,args.txt; run tests/analysis/AnalyzeMotionSweep.py on this directory").AppendLine("postcondition=paused; own callbacks detached; A requested; overrides/overlay/GpuTimers/player aim/tilt/yaw/camera pose restored; raid/Play/profile/save untouched").AppendLine("errors="+failure);
        System.IO.File.WriteAllText(metadataPath,metadata.ToString());
    }catch(Exception ex){failure+="\nMetadata export: "+ex;}
    phase=3;state["active"]=false;state["reason"]=finishReason;state["error"]=failure;state["status"]=failure.Length==0?"complete":"error";
    if(ReferenceEquals(AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementCapture"),state))AppDomain.CurrentDomain.SetData("FuckThisCulling.MeasurementCapture",priorCapture);
    if(ReferenceEquals(AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementPlugin"),loader))loader["status"]="ready";
};
Func<bool> ownershipValid=()=>{
    if(plugin==null||!plugin.isActiveAndEnabled||!ReferenceEquals(readEngine(),expectedEngine)||readMode()!=3||engineInvalid()||!gateOff()||benchmarkActive()||readSave())return false;
    if(readMetrics()!=null)return false;
    if(!ReferenceEquals(AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementCapture"),state)||!ReferenceEquals(AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementMotionSweep"),state)||!ReferenceEquals(AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementPlugin"),loader))return false;
    for(int n=0;n<policyGuards.Length;n++)if(!policyGuards[n]())return false;
    return true;
};
Action<int> enterSegment=segment=>{
    int id=order[segment];
    if(segAim[id]>=0){var fc=player.HandsController as EFT.Player.FirearmController;if(fc==null)throw new InvalidOperationException("FirearmController lost before ADS command");fc.SetAim(segAim[id]==1);}
    if(segZoom[id]){foreach(var handler in zoomHandlers)if(handler!=null)forceZoom.Invoke(handler,null);}
    if(!float.IsNaN(segTilt[id])){if(player.MovementContext==null)throw new InvalidOperationException("MovementContext lost before lean command");player.MovementContext.SetTilt(segTilt[id],false);}
};
float commandedYaw=float.NaN;
pre=cam=>{
    if(cam!=camera||phase>=2)return;
    try{
        if(!ownershipValid()){failure="Mode/engine/gate/policy/Benchmark/session ownership changed";request("ownership lost");return;}
        if(lastPoseFrame!=Time.frameCount){
            lastPoseFrame=Time.frameCount;poseFrames++;if(firstPoseFrame<0)firstPoseFrame=Time.frameCount;
            if(poseFrames>=maxRows){request("row safety cap");return;}
            commandedYaw=float.NaN;
            if(phase==0){
                int ownedNow=ownedCountNow();ownedHistory.Enqueue(ownedNow);while(ownedHistory.Count>settleStableFrames)ownedHistory.Dequeue();
                bool ready=false;
                if(poseFrames>=warmupFrames){
                    if(settleStartPose<0)settleStartPose=poseFrames;
                    int lo=int.MaxValue,hi=0;foreach(int c in ownedHistory){if(c<lo)lo=c;if(c>hi)hi=c;}
                    bool stable=ownedHistory.Count>=settleStableFrames&&hi>0&&hi-lo<=Math.Max(8,hi/100);
                    if(stable){ready=true;settled=true;}else if(maxSettleFrames==0||poseFrames-settleStartPose>=maxSettleFrames){ready=true;settled=false;}
                }
                if(ready){phase=1;scriptStartPose=poseFrames;state["status"]="script";}
            }
            if(phase==1){
                scriptFrame=poseFrames-scriptStartPose;
                if(scriptFrame>=totalFrames){request("script complete");return;}
                int segment=frameSegment[scriptFrame];
                if(segment!=currentSegment){
                    if(currentSegment>=0&&segStrafeAmp[order[currentSegment]]>0f)camera.transform.SetPositionAndRotation(position,rotation);
                    currentSegment=segment;segmentFrame=0;enterSegment(segment);
                }else segmentFrame++;
            }
        }
        if(phase==1){
            int id=order[currentSegment];
            if(segYaw[id]!=null){commandedYaw=segYaw[id][segmentFrame];player.Rotation=new Vector2(originalRotation.x+commandedYaw,originalRotation.y);}
            else if(segStrafeAmp[id]>0f){
                float angle=2f*Mathf.PI*segmentFrame/segStrafePeriod[id];
                camera.transform.SetPositionAndRotation(position+(rotation*Vector3.right)*(segStrafeAmp[id]*Mathf.Sin(angle)),rotation);
            }
        }
    }catch(Exception ex){failure=ex.ToString();request("driver error");}
};
post=cam=>{
    if(cam!=camera||phase>=2||lastPostFrame==Time.frameCount)return;
    try{
        if(!ownershipValid()){failure="Mode/engine/gate/policy/Benchmark/session ownership changed";request("ownership lost");return;}
        if(rows>=maxRows){request("row safety cap");return;}
        lastPostFrame=Time.frameCount;int row=rows;bool measured=phase==1;double frameMsNow=Time.unscaledDeltaTime*1000.0;
        cumMs.Add((row==0?0.0:cumMs[row-1])+frameMsNow);rowFrames.Add(Time.frameCount);rowScriptFrames.Add(measured?scriptFrame:-1);rowMeasured.Add(measured);
        Ensure(slotCountNow()+1);
        int stampId=row+1;int newHides=0,reveals=0,newEpisodes=0,closedRevealed=0,closedResolved=0,age=readAge();
        // Ownership diff over the engine's owned slots.
        int ownedCount=ownedCountNow();
        for(int k=0;k<ownedCount;k++){
            int index=ownedAtNow(k);if(index>=capacity)Ensure(index+1);
            stamp[index]=stampId;var rend=slotRenderer(index);
            if(ownedSince[index]<0||!ReferenceEquals(trackedRenderer[index],rend)){
                if(ownedSince[index]>=0&&epStart[index]>=0){CloseEpisode(index,row,2);openEpisodes.Remove(index);}
                ownedSince[index]=row;trackedRenderer[index]=rend;newHides++;
            }
        }
        for(int k=0;k<previousOwned.Count;k++){
            int index=previousOwned[k];
            if(stamp[index]==stampId)continue;
            reveals++;ownedSince[index]=-1;
            if(epStart[index]>=0){CloseEpisode(index,row,0);openEpisodes.Remove(index);closedRevealed++;}
        }
        previousOwned.Clear();for(int k=0;k<ownedCount;k++)previousOwned.Add(ownedAtNow(k));
        totalHides+=newHides;totalReveals+=reveals;
        // Truth: hidden renderers visible by line of sight.
        int aimingNow=-1;try{var fcNow=player.HandsController as EFT.Player.FirearmController;aimingNow=fcNow==null?-1:(fcNow.IsAiming?1:0);}catch{}
        bool opticOn=false;Camera opticCam=null;
        int inFrustum=0,evaluated=0,missedFps=0,missedOptic=0,missedAny=0;long oracleTicks=0;
        if(oracle){
            long oracleStart=System.Diagnostics.Stopwatch.GetTimestamp();
            var fpsPosition=camera.transform.position;
            GeometryUtility.CalculateFrustumPlanes(camera.nonJitteredProjectionMatrix*camera.worldToCameraMatrix,fpsPlanes);
            opticCam=readOpticCamera();opticOn=opticLiveNow()&&opticCam!=null&&opticCam.isActiveAndEnabled;
            Vector3 opticPosition=Vector3.zero;
            if(opticOn){GeometryUtility.CalculateFrustumPlanes(opticCam.nonJitteredProjectionMatrix*opticCam.worldToCameraMatrix,opticPlanes);opticPosition=opticCam.transform.position;}
            int candidateCount=0;
            for(int k=0;k<ownedCount;k++){
                int index=ownedAtNow(k);
                var rend=trackedRenderer[index];if(rend==null||slotRetired(index)||slotProxy(index))continue;
                var box=slotBounds(index);if(box.size.sqrMagnitude<=0f)continue;
                float distance=float.MaxValue;
                if(GeometryUtility.TestPlanesAABB(fpsPlanes,box)){float d=(box.ClosestPoint(fpsPosition)-fpsPosition).magnitude;if(d<=oracleMaxDistance)distance=d;}
                if(opticOn&&GeometryUtility.TestPlanesAABB(opticPlanes,box)){float d=(box.ClosestPoint(opticPosition)-opticPosition).magnitude;if(d<=oracleMaxDistance&&d<distance)distance=d;}
                if(distance==float.MaxValue)continue;
                candKey[candidateCount]=distance;candIndex[candidateCount]=index;candidateCount++;
            }
            inFrustum=candidateCount;
            if(candidateCount>1)Array.Sort(candKey,candIndex,0,candidateCount);
            evaluated=Math.Min(candidateCount,maxCandidates);if(candidateCount>evaluated)candidateOverflowFrames++;
            for(int k=0;k<evaluated;k++){
                int index=candIndex[k];var box=slotBounds(index);
                int clearFps=0,clearOptic=0;bool visFps=false,visOptic=false;
                if(GeometryUtility.TestPlanesAABB(fpsPlanes,box)&&(box.ClosestPoint(fpsPosition)-fpsPosition).magnitude<=oracleMaxDistance){clearFps=countClear(fpsPosition,box,pointCap);visFps=clearFps>=minClearPoints;}
                if(!visFps&&opticOn&&GeometryUtility.TestPlanesAABB(opticPlanes,box)&&(box.ClosestPoint(opticPosition)-opticPosition).magnitude<=oracleMaxDistance){clearOptic=countClear(opticPosition,box,pointCap);visOptic=clearOptic>=minClearPoints;}
                if(!visFps&&!visOptic)continue;
                missedAny++;if(visFps)missedFps++;else missedOptic++;
                int clearMax=Math.Max(clearFps,clearOptic);
                if(epStart[index]<0){
                    epStart[index]=row;epLastVis[index]=row;epVisible[index]=1;epClear[index]=clearMax;epAgeStart[index]=age;epAgeMax[index]=age;epSegment[index]=measured?currentSegment:-1;epDistance[index]=candKey[k];
                    epRotRate[index]=haveLastCamera?Quaternion.Angle(lastCameraRotation,camera.transform.rotation):0f;
                    epFlags[index]=(visFps?1:0)|(visOptic?2:0)|(opticOn?4:0)|(aimingNow==1?8:0)|(slotDisabledHide(index)?32:0)|(row-ownedSince[index]<=1?64:0);
                    openEpisodes.Add(index);newEpisodes++;
                }else{epLastVis[index]=row;epVisible[index]++;if(clearMax>epClear[index])epClear[index]=clearMax;}
            }
            oracleTicks=System.Diagnostics.Stopwatch.GetTimestamp()-oracleStart;totalOracleTicks+=oracleTicks;
        }
        totalMissedFrames+=missedAny;
        // Open episodes: track result age and close resolved ones after a visible-free gap.
        for(int k=openEpisodes.Count-1;k>=0;k--){
            int index=openEpisodes[k];if(age>epAgeMax[index])epAgeMax[index]=age;
            if(epLastVis[index]!=row&&row-epLastVis[index]>resolveFrames){CloseEpisode(index,row,1);openEpisodes.RemoveAt(k);closedResolved++;}
        }
        // Row.
        var cameraTransform=camera.transform;var euler=cameraTransform.eulerAngles;var cameraPosition=cameraTransform.position;
        float rotDelta=haveLastCamera?Quaternion.Angle(lastCameraRotation,cameraTransform.rotation):-1f;float posDelta=haveLastCamera?(cameraPosition-lastCameraPosition).magnitude:-1f;
        lastCameraPosition=cameraPosition;lastCameraRotation=cameraTransform.rotation;haveLastCamera=true;
        float tilt=float.NaN,smoothed=float.NaN;int aiming=aimingNow;
        try{var mc=player.MovementContext;if(mc!=null){tilt=mc.Tilt;smoothed=mc.SmoothedTilt;}}catch{}
        bool opticLiveRow=opticLiveNow();Camera opticRow=readOpticCamera();float opticFov=opticLiveRow&&opticRow!=null?opticRow.fieldOfView:-1f;
        float zoomFov=-1f;try{if(zoomFovField!=null&&zoomHandlers.Count>0&&zoomHandlers[0]!=null)zoomFov=(float)zoomFovField.GetValue(zoomHandlers[0]);}catch{}
        long hides=readHides(),restores=readRestores(),submitted=readSubmitted(),accepted=readAccepted(),rejected=readRejected();
        framesSb.Append(row).Append(',').Append(Time.frameCount).Append(',').Append(measured?scriptFrame:-1).Append(',').Append(measured?segNames[order[currentSegment]]:"warmup").Append(',').Append(measured?segmentFrame:-1).Append(',').Append(measured?1:0).Append(',')
            .Append(number(frameMsNow)).Append(',').Append(number(cumMs[row])).Append(',').Append(number(cameraPosition.x)).Append(',').Append(number(cameraPosition.y)).Append(',').Append(number(cameraPosition.z)).Append(',').Append(number(euler.y)).Append(',').Append(number(euler.x)).Append(',').Append(number(rotDelta)).Append(',').Append(number(posDelta)).Append(',').Append(number(camera.fieldOfView)).Append(',')
            .Append(measured&&!float.IsNaN(commandedYaw)?number(commandedYaw):"").Append(',').Append(number(tilt)).Append(',').Append(number(smoothed)).Append(',').Append(aiming).Append(',').Append(opticLiveRow?1:0).Append(',').Append(number(opticFov)).Append(',').Append(number(zoomFov)).Append(',').Append(readMode()).Append(',').Append(CsvText(readRejection())).Append(',').Append(age).Append(',')
            .Append(ownedCount).Append(',').Append(newHides).Append(',').Append(reveals).Append(',').Append(hides-lastHides).Append(',').Append(restores-lastRestores).Append(',').Append(submitted-lastSubmitted).Append(',').Append(accepted-lastAccepted).Append(',').Append(rejected-lastRejected).Append(',')
            .Append(oracle?1:0).Append(',').Append(oracle?inFrustum:-1).Append(',').Append(oracle?evaluated:-1).Append(',').Append(oracle?inFrustum-evaluated:-1).Append(',').Append(oracle?missedFps:-1).Append(',').Append(oracle?missedOptic:-1).Append(',').Append(oracle?missedAny:-1).Append(',')
            .Append(oracle?newEpisodes:-1).Append(',').Append(closedRevealed).Append(',').Append(oracle?closedResolved:-1).Append(',').Append(openEpisodes.Count).Append(',').Append(oracle?number(oracleTicks*1000.0/frequency):"-1").AppendLine();
        lastHides=hides;lastRestores=restores;lastSubmitted=submitted;lastAccepted=accepted;lastRejected=rejected;
        rows++;if(measured)rowsMeasured++;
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
        if((System.Diagnostics.Stopwatch.GetTimestamp()-watchdogStart)/frequency>maxWallSeconds){request("wall deadline exceeded");return;}
        if(EditorApplication.isPaused){request("external pause");return;}
    }catch(Exception ex){failure=ex.ToString();request("control error");}
};
state["statusReader"]=new Func<string>(()=>"status="+state["status"]+" active="+state["active"]+" label="+label+" phase="+phase+" mode="+(plugin==null?-1:readMode())+" rows="+rows+" poseFrames="+poseFrames+" settled="+settled+" scriptFrame="+scriptFrame+"/"+totalFrames+" segment="+(currentSegment<0?"none":segNames[order[currentSegment]])+" owned="+(ownedCountNow==null?-1:ownedCountNow())+" openEpisodes="+openEpisodes.Count+" episodes="+episodeSerial+" revealed="+episodesRevealedTotal+" missedRendererFrames="+totalMissedFrames+" reason="+state["reason"]+" error="+state["error"]+" directory="+directory);
state["requestStop"]=new Action(()=>{stopRequested=true;});state["restore"]=restore;state["preCull"]=pre;state["postRender"]=post;state["editorTick"]=tick;
AppDomain.CurrentDomain.SetData("FuckThisCulling.MeasurementMotionSweep",state);
// Compatibility exclusion lease: capture runner, disposal and capture status readers must also see this control.
AppDomain.CurrentDomain.SetData("FuckThisCulling.MeasurementCapture",state);
try{
    setMode(0);
    properties[0].SetValue(entries[0],false,null);properties[2].SetValue(entries[2],false,null);
    for(int n=0;n<overrideEntries.Count;n++)overrideProperties[n].SetValue(overrideEntries[n],overrideValues[n],null);
    Camera.onPreCull+=pre; // Before SetMode constructs the engine and registers its own preCull.
    setMode(3);expectedEngine=readEngine();
    if(readMode()!=3||expectedEngine==null)throw new InvalidOperationException("Actual mode D engine missing");
    engineInvalid=(Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>),expectedEngine,engineType.GetProperty("Invalid",flags).GetGetMethod(true));
    var gate=KitApiGet<Func<object,object>>(api,"readGate")(plugin);
    gateOff=(Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>),gate,gate.GetType().GetProperty("IsOff",flags).GetGetMethod(true));
    if(engineInvalid()||!gateOff())throw new InvalidOperationException("Mode D did not establish the actual geometry gate");
    entryList=(System.Collections.IList)engineType.GetField("_entries",flags)?.GetValue(expectedEngine);
    // Owned slots: aac2d6a keeps them in the engine's _owned list; later builds keep them in the SuppressionLedger of the engine's EngineCore (_core.Ledger OwnedCount/OwnedAt).
    var legacyOwnedField=engineType.GetField("_owned",flags);
    if(legacyOwnedField!=null)
    {
        var legacyOwned=(List<int>)legacyOwnedField.GetValue(expectedEngine);
        ownedCountNow=()=>legacyOwned.Count;ownedAtNow=ownedPosition=>legacyOwned[ownedPosition];slotDisabledHide=i=>entryDisabledHide(entryList[i]);
    }
    else
    {
        var ledgerCoreObject=engineType.GetField("_core",flags)?.GetValue(expectedEngine)??throw new MissingFieldException("VisibilityEngine._owned and _core both absent");
        var ledgerObject=ledgerCoreObject.GetType().GetProperty("Ledger",flags).GetValue(ledgerCoreObject,null);var ledgerType=ledgerObject.GetType();
        MethodInfo LedgerMethod(string methodName)=>ledgerType.GetMethod(methodName,flags)??throw new MissingMethodException(ledgerType.FullName,methodName);
        ownedCountNow=(Func<int>)Delegate.CreateDelegate(typeof(Func<int>),ledgerObject,ledgerType.GetProperty("OwnedCount",flags).GetGetMethod(true));
        ownedAtNow=(Func<int,int>)Delegate.CreateDelegate(typeof(Func<int,int>),ledgerObject,LedgerMethod("OwnedAt"));
        slotDisabledHide=(Func<int,bool>)Delegate.CreateDelegate(typeof(Func<int,bool>),ledgerObject,LedgerMethod("DisabledHide"));
    }
    // Slot identity readers: aac2d6a keeps renderer/kind/proxy/retired/rawBounds on Entry; later builds keep them in the registry of the engine's EngineCore (_core.Registry).
    if(entryLayout){slotRenderer=i=>entryRenderer(entryList[i]);slotKind=i=>entryKind(entryList[i]);slotProxy=i=>entryProxy(entryList[i]);slotRetired=i=>entryRetired(entryList[i]);slotBounds=i=>entryBounds(entryList[i]);slotCountNow=()=>entryList.Count;}
    else
    {
        var slotCoreObject=engineType.GetField("_core",flags)?.GetValue(expectedEngine)??throw new MissingFieldException("VisibilityEngine._core absent and Entry carries no slot identity");
        var slotRegistryTarget=slotCoreObject.GetType().GetProperty("Registry",flags).GetValue(slotCoreObject,null);var slotRegistryType=slotRegistryTarget.GetType();
        MethodInfo RegistryMethod(string methodName)=>slotRegistryType.GetMethod(methodName,flags)??throw new MissingMethodException(slotRegistryType.FullName,methodName);
        slotRenderer=(Func<int,MeshRenderer>)Delegate.CreateDelegate(typeof(Func<int,MeshRenderer>),slotRegistryTarget,RegistryMethod("Renderer"));
        var slotKindByte=(Func<int,byte>)Delegate.CreateDelegate(typeof(Func<int,byte>),slotRegistryTarget,RegistryMethod("Kind"));slotKind=i=>slotKindByte(i);
        slotProxy=(Func<int,bool>)Delegate.CreateDelegate(typeof(Func<int,bool>),slotRegistryTarget,RegistryMethod("IsProxy"));
        slotRetired=(Func<int,bool>)Delegate.CreateDelegate(typeof(Func<int,bool>),slotRegistryTarget,RegistryMethod("IsRetired"));
        slotBounds=(Func<int,Bounds>)Delegate.CreateDelegate(typeof(Func<int,Bounds>),slotRegistryTarget,RegistryMethod("RawBounds"));
        slotCountNow=(Func<int>)Delegate.CreateDelegate(typeof(Func<int>),slotRegistryTarget,slotRegistryType.GetProperty("Count",flags).GetGetMethod(true));
    }
    if(ownedCountNow==null||slotCountNow==null)throw new MissingFieldException("Engine owned list/slot count absent");
    var ageOwner=KitOwner(expectedEngine,"ResultAge");readAge=FieldReader<int>(KitMember(ageOwner.GetType(),"ResultAge") as FieldInfo,ageOwner);readRejection=FieldReader<string>(engineType.GetField("Rejection",flags),expectedEngine);
    readHides=CounterReader(expectedEngine,"HideTransitions");readRestores=CounterReader(expectedEngine,"RestoreTransitions");
    // Accepted/Rejected are engine fields on aac2d6a and forwarders to the ResultConsumer on later builds; CounterReader binds either.
    // Submitted lives on the query pipeline and the optic state on the optic view on later builds; KitPart returns the engine itself on the aac2d6a layout. Resolved once per engine instance, readers compiled once.
    var pipelinePart=KitPipeline(expectedEngine);var opticPart=KitOptic(expectedEngine);
    readSubmitted=CounterReader(expectedEngine,"Submitted");readAccepted=CounterReader(expectedEngine,"Accepted");readRejected=CounterReader(expectedEngine,"Rejected");
    opticLiveNow=FieldReader<bool>(opticPart.GetType().GetField("_opticLive",flags),opticPart);readOpticCamera=FieldReader<Camera>(opticPart.GetType().GetField("_opticCamera",flags),opticPart);
    lastHides=readHides();lastRestores=readRestores();lastSubmitted=readSubmitted();lastAccepted=readAccepted();lastRejected=readRejected();
    Ensure(slotCountNow()+256);
    var guards=new List<Func<bool>>();
    foreach(var setting in configFields){
        var entry=setting.entry;var valueProperty=setting.type.GetProperty("Value");var current=valueProperty.GetValue(entry,null);
        metadata.AppendLine("armPolicy."+setting.name+"="+current);
        guards.Add(System.Linq.Expressions.Expression.Lambda<Func<bool>>(System.Linq.Expressions.Expression.Equal(System.Linq.Expressions.Expression.Property(System.Linq.Expressions.Expression.Constant(entry,setting.type),valueProperty),System.Linq.Expressions.Expression.Constant(current,valueProperty.PropertyType))).Compile());
    }
    policyGuards=guards.ToArray();
    if(!ownershipValid())throw new InvalidOperationException("Arm ownership/policy validation failed");
    metadata.AppendLine("engine.entries="+slotCountNow()).AppendLine("engine.ownedAtArm="+ownedCountNow());
    Camera.onPostRender+=post;EditorApplication.update+=tick;
    originQpc=System.Diagnostics.Stopwatch.GetTimestamp();
    System.IO.File.WriteAllText(metadataPath,metadata.ToString());
    warmupStart=System.Diagnostics.Stopwatch.GetTimestamp();watchdogStart=warmupStart;state["status"]="warmup";loader["status"]="motion sweep active";
    EditorApplication.isPaused=false;
    return "Armed "+label+"; seed="+seed+" scriptSha256="+scriptSha+" frames="+totalFrames+" segments="+segmentCount+"; oracle="+oracle+"; warmup>="+warmupFrames+" frames then settle; bounded auto-pause/export/restore; "+directory;
}catch(Exception ex){failure=ex.ToString();request("arm error");cleanup();throw;}
