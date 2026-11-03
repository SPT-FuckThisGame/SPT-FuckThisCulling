// Invoke through Invoke-Bridge.ps1 with the candidate DLL, in already-paused Play mode.
// Owns all geometry, packed bytes, decoder and singleton substitutions; schedules no jobs/frames/GPU work.
if(!EditorApplication.isPlaying||!EditorApplication.isPaused)throw new Exception("Desired-seed fixture requires already-paused Play mode.");
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var harmonyAssembly=Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var gt=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);var pt=assembly.GetType("FuckThisCulling.PerfectCulling.PcWriterSuppression",true);var dt=assembly.GetType("FuckThisCulling.PerfectCulling.PcDecodeObserver",true);string ownerId=(string)assembly.GetType("FuckThisCulling.PluginInfo",true).GetField("Guid",statics).GetRawConstantValue()+".pc-static-writers";
FieldInfo Field(Type t,string n,BindingFlags f)=>t.GetField(n,f)??throw new Exception("Missing fixture field "+t.FullName+"."+n);
object Get(object o,string n)=>Field(o.GetType(),n,flags).GetValue(o);
void Set(object o,string n,object v)=>Field(o.GetType(),n,flags).SetValue(o,v);
object Call(object o,string n,params object[] args)
{
    var methods=o.GetType().GetMethods(flags).Where(m=>m.Name==n&&m.GetParameters().Length==args.Length).ToArray();
    if(methods.Length!=1)throw new Exception("Ambiguous/missing fixture method "+o.GetType().FullName+"."+n);
    try{return methods[0].Invoke(o,args);}catch(TargetInvocationException e){throw new Exception("Fixture call "+n,e.InnerException??e);}
}
object Static(Type t,string n,params object[] args)=>t.GetMethod(n,statics).Invoke(null,args);
Array Typed(Type t,params object[] values){var a=Array.CreateInstance(t,values.Length);for(int i=0;i<values.Length;i++)a.SetValue(values[i],i);return a;}
var layout=Activator.CreateInstance(assembly.GetType("FuckThisCulling.PerfectCulling.PcLayout",true),true);
var snapshotType=gt.GetNestedType("Snapshot",BindingFlags.NonPublic);
var samplerType=((FieldInfo)Get(layout,"RecomputeJob")).DeclaringType;var cameraType=((FieldInfo)Get(layout,"CameraJob")).DeclaringType;
var native=samplerType.Assembly;var ownerType=native.GetType("Koenigz.PerfectCulling.EFT.PerfectCullingCrossSceneGroup",true);
var bakeType=Field(ownerType,"bakeGroups",flags).FieldType.GetElementType();var switcherType=((FieldInfo)Get(layout,"SwitcherRenderers")).DeclaringType;
var adaptiveType=native.GetType("Koenigz.PerfectCulling.EFT.PerfectCullingAdaptiveGrid",true);
var packedType=native.GetType("Koenigz.PerfectCulling.EFT.PackedCullingGridData",true);
var decoderType=packedType.GetNestedType("IndexDataDecompressor",BindingFlags.Public|BindingFlags.NonPublic);
var recompute=samplerType.GetNestedType("RecomputeVisibilityJob",BindingFlags.Public|BindingFlags.NonPublic);
var callback=recompute.GetMethod("DecompressCallback",flags);
var decode=decoderType.GetMethods(flags).Single(m=>m.Name=="DecompressCullingCell"&&m.GetParameters().Length==2);
var singleton=adaptiveType.GetProperty("Instance",statics);var originalGrid=singleton.GetValue(null,null);
var samplerSingleton=samplerType.GetProperty("Instance",statics);var originalSampler=samplerSingleton.GetValue(null,null);
var targets=(MethodInfo[])Static(pt,"Targets");
var harmonyType=harmonyAssembly.GetType("HarmonyLib.Harmony",true);
foreach(var method in targets.Concat(new[]{callback,decode}))
{
    var info=harmonyType.GetMethod("GetPatchInfo",statics).Invoke(null,new object[]{method});
    if(info!=null)
    {
        var owners=(System.Collections.IEnumerable)info.GetType().GetProperty("Owners",flags).GetValue(info,null);
        foreach(var owner in owners)if(((string)owner).StartsWith(ownerId))throw new Exception("Disable live Hi-Z interception before this fixture.");
    }
}
void Complete(object target,FieldInfo f){if(target!=null&&f.GetValue(target) is Unity.Jobs.JobHandle handle)handle.Complete();}
foreach(var sampler in Resources.FindObjectsOfTypeAll(samplerType))
{
    var threads=(System.Threading.Thread[])((FieldInfo)Get(layout,"Threads")).GetValue(sampler);
    var task=(System.Threading.Tasks.Task)((FieldInfo)Get(layout,"AdaptiveTask")).GetValue(sampler);
    if(threads!=null&&threads.Any(t=>t!=null&&t.IsAlive)||task!=null&&!task.IsCompleted)throw new Exception("Wait for native PC initialization/legacy threads before this fixture.");
    Complete(sampler,(FieldInfo)Get(layout,"WorkerJob"));Complete(sampler,(FieldInfo)Get(layout,"RecomputeJob"));
}
foreach(var camera in Resources.FindObjectsOfTypeAll(cameraType))Complete(camera,(FieldInfo)Get(layout,"CameraJob"));
var content=((FieldInfo)Get(layout,"Content")).GetValue(null);Complete(content,(FieldInfo)Get(layout,"DynamicJob"));Complete(content,(FieldInfo)Get(layout,"StaticJob"));
var gridType=((FieldInfo)Get(layout,"DynamicJob")).DeclaringType;
var savedStatics=new Dictionary<FieldInfo,object>();
foreach(var f in new[]{Field(samplerType,"_activeCell",statics),Field(samplerType,"_cullingCellId",statics),Field(cameraType,"_lastFrameHash",statics),Field(gridType,"list_0",statics)})savedStatics.Add(f,f.GetValue(null));
var allow=switcherType.GetProperty("AllowRuntimeUpdate",statics);bool originalAllow=(bool)allow.GetValue(null,null);
var worker=Field(samplerType,"disableWorkThread",statics);bool originalWorker=(bool)worker.GetValue(null);
var objects=new List<GameObject>();var gates=new List<object>();object packed=null,decoder=null;
int checks=0;void Check(bool v,string why){checks++;if(!v)throw new Exception("Desired-seed fixture: "+why);}
GameObject Node(string name){var go=new GameObject("HiZ desired-seed fixture "+name);go.SetActive(false);objects.Add(go);return go;}
Renderer Detail(string name,Transform parent)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(go);go.name="HiZ desired-seed fixture "+name;go.transform.SetParent(parent,false);return go.GetComponent<MeshRenderer>();
}
object Bake(params Renderer[] renderers)
{
    var group=Activator.CreateInstance(bakeType,true);Set(group,"renderers",renderers);Call(group,"Init");return group;
}
object Gate(Behaviour owner)
{
    var gate=Activator.CreateInstance(gt,true);gates.Add(gate);var saved=Activator.CreateInstance(snapshotType,true);
    Set(saved,"_workerDisabled",originalWorker);Set(saved,"_switchersAllowed",originalAllow);
    ((System.Collections.IDictionary)Get(saved,"_writers")).Add(owner,owner.enabled);
    Set(gate,"_snapshot",saved);Set(gate,"_preparedLayout",layout);Set(gate,"_preparedCameras",Typed(cameraType));Set(gate,"_preparedSamplers",Typed(samplerType));return gate;
}
void Pause(object gate)
{
    assembly.GetType("FuckThisCulling.PerfectCulling.PcNativeDrain",true).GetMethod("PauseDrain",statics).Invoke(null,new object[]{Get(gate,"_snapshot"),Typed(cameraType),Typed(samplerType),layout});Static(pt,"Engage",gate);
}
bool Ready(object gate,double now,Camera camera,double start)=>(bool)Call(gate,"SeedReady",now,camera,start);
try
{
    Field(gridType,"list_0",statics).SetValue(null,Activator.CreateInstance(Field(gridType,"list_0",statics).FieldType));
    samplerSingleton.SetValue(null,null,null); // Select the native non-runtime switcher path without running a sampler.
    var owner=(Behaviour)Node("cross scene owner").AddComponent(ownerType);owner.enabled=false;
    var hidden=Detail("desired hidden but applied visible",owner.transform);var revealed=Detail("desired visible but applied hidden",owner.transform);var shared=Detail("shared AND",owner.transform);
    var staticDetail=Detail("static content in occluded bake group",owner.transform);var occludedSwitch=Detail("occluded bake detail under proxy-hidden switcher",owner.transform);
    var a=Bake(hidden,shared,staticDetail,occludedSwitch);var b=Bake(revealed,shared);
    var lodGroup=Node("static content LOD").AddComponent<LODGroup>();staticDetail.transform.SetParent(lodGroup.transform,false);lodGroup.SetLODs(new[]{new LOD(0.01f,new[]{staticDetail})});
    var cellType=native.GetType("Koenigz.PerfectCulling.EFT.AutocullLODGroupCell",true);
    var cell=Activator.CreateInstance(cellType,new object[]{new List<LODGroup>{lodGroup}});Set(cell,"_isAutocullVisible",true);
    ((System.Collections.IList)Field(gridType,"list_0",statics).GetValue(null)).Add(cell);
    var switcher=(Behaviour)Node("desired switcher").AddComponent(switcherType);switcher.enabled=false;
    var switchDetail=Detail("switcher desired detail visible",switcher.transform);occludedSwitch.transform.SetParent(switcher.transform,false);
    Set(switcher,"_runtimeRenderers",new Renderer[0]);Set(switcher,"IsAutocullVisible",false);
    staticDetail.enabled=false;staticDetail.forceRenderingOff=true;switchDetail.enabled=false;switchDetail.forceRenderingOff=true;
    Set(a,"runtimeGroupIndex",(ushort)0);Set(b,"runtimeGroupIndex",(ushort)1);Set(a,"isGroupEnabled",true);Set(b,"isGroupEnabled",false);
    Set(owner,"bakeGroups",Typed(bakeType,a,b));Set(owner,"AllowAdaptiveGridMapping",true);
    // InitializeGroup() owns this allocation in real groups but also registers native globals.
    // This never-active owner supplies the same queue state without borrowing that registration.
    foreach(string queue in new[]{"_queueActivate","_queueDeactivate"})
        Set(owner,queue,Activator.CreateInstance(Field(ownerType,queue,flags).FieldType,new object[]{65535}));
    hidden.enabled=true;hidden.forceRenderingOff=false;revealed.enabled=false;revealed.forceRenderingOff=true;shared.enabled=true;shared.forceRenderingOff=false;
    var adaptive=Node("never-active adaptive grid").AddComponent(adaptiveType);
    var mapping=(System.Collections.IList)Activator.CreateInstance(Field(adaptiveType,"_runtimeGroupMapping",flags).FieldType);mapping.Add(owner);Set(adaptive,"_runtimeGroupMapping",mapping);singleton.SetValue(null,adaptive,null);
    var camera=Node("observer camera").AddComponent<Camera>();camera.transform.position=new Vector3(7,2,9);
    var gate=Gate(owner);Set(Get(gate,"Seed"),"_decodeCamera",camera);Static(dt,"Observe",gate);Static(dt,"NewObserver");
    Field(samplerType,"_cullingCellId",statics).SetValue(null,0);
    Check(!Ready(gate,10,camera,10),"publishing CullingCellId without a decode does not certify readiness");
    // Real native packed-cell decoder and zlib. One cross group, visible bake-array index 1.
    // LSB-first index delta 1 follows a two-bit width selector 0 (packed byte 4).
    byte[] compressed={120,156,99,100,96,100,96,100,96,1,0,0,26,0,8};
    var bytes=new List<byte>();bytes.AddRange(BitConverter.GetBytes(1));bytes.AddRange(BitConverter.GetBytes(16));bytes.AddRange(new byte[16]);
    int cellOffset=bytes.Count;bytes.AddRange(new byte[40]);int sizeOffset=bytes.Count;bytes.AddRange(BitConverter.GetBytes(compressed.Length));int payloadOffset=bytes.Count;bytes.AddRange(compressed);
    bytes.AddRange(BitConverter.GetBytes(cellOffset));bytes.AddRange(BitConverter.GetBytes(1));
    packed=Activator.CreateInstance(packedType,true);Set(packed,"_data",bytes.ToArray());Call(packed,"PostLoadInitialize");decoder=Activator.CreateInstance(decoderType,new[]{packed});
    var job=Activator.CreateInstance(recompute);Set(job,"ObservePosition",camera.transform.position);
    var callbackDelegate=Delegate.CreateDelegate(decode.GetParameters()[1].ParameterType,job,callback);
    foreach(string member in new[]{"_packedCullingGridData","_sourceCullingData","_tempDecompressBuffer","_tempIndexBuffer","_lastReport","_bitStreamReader","_zStream"})
        Check(Get(decoder,member)!=null,"native decoder constructor initializes "+member);
    Check(callbackDelegate.Target!=null&&Get(owner,"_queueActivate")!=null&&Get(owner,"_queueDeactivate")!=null,"closed native job callback and owner queues initialized before decoding");
    void Decode()=>decode.Invoke(decoder,new object[]{0,callbackDelegate});
    Decode();
    Check((int)Get(a,"updateCounter")!=(int)Get(owner,"int_0")&&(int)Get(b,"updateCounter")== (int)Get(owner,"int_0"),"native compressed callback publishes desired invisible/visible counters");
    Check(Ready(gate,10.1,camera,10)&&(bool)Get(Get(gate,"Seed"),"_desiredSeedRequested"),"successful current observer/cell decode enables desired seeding");
    Field(samplerType,"_cullingCellId",statics).SetValue(null,1);
    Check(!Ready(gate,11,camera,10),"cell change invalidates previous successful generation");
    Check(Ready(gate,15,camera,10)&&!(bool)Get(Get(gate,"Seed"),"_desiredSeedRequested"),"five-second timeout selects applied-flags fallback without taking ownership");
    Field(samplerType,"_cullingCellId",statics).SetValue(null,0);Check(Ready(gate,15.1,camera,10),"matching decoded cell becomes ready again");
    var components=Typed(ownerType,owner);var switchers=Typed(switcherType,switcher);
    Call(gate,"Collect",components,switchers,layout);Pause(gate);Set(Get(gate,"Seed"),"_useDesiredSeed",true);Call(gate,"CaptureDesiredVisibility",components,switchers,layout);
    Call(gate,"HandoffGeometry",Get(gate,"_snapshot"),components,switchers,layout,true);
    // PC details (CanDisable) seed desired-only hides with PC's own enabled=false; only renderers with other enabled writers use forceRenderingOff.
    Check(!hidden.enabled&&!hidden.forceRenderingOff&&(bool)Call(gate,"CanDisable",hidden),"desired-invisible PC detail hidden with enabled=false before native deactivation queue drains");
    Check(!revealed.enabled&&revealed.forceRenderingOff&&(bool)Call(gate,"HasStartupHidden",revealed),"desired-visible detail retains applied-hidden flags and startup claim at handoff");
    Check(!shared.enabled&&!shared.forceRenderingOff&&(bool)Call(gate,"HasStartupHidden",shared),"applied-visible renderer shared by visible and occluded bake groups is seeded hidden with enabled=false (any occluded group hides)");
    Check(!staticDetail.enabled&&staticDetail.forceRenderingOff&&(bool)Call(gate,"HasStartupHidden",staticDetail),"visible static LOD cell vetoes only; it cannot reveal a detail its bake group occludes");
    Check(!switchDetail.enabled&&switchDetail.forceRenderingOff&&(bool)Call(gate,"HasStartupHidden",switchDetail),"desired-visible switcher-only detail retains applied-hidden flags and startup claim");
    Check(!occludedSwitch.enabled&&!occludedSwitch.forceRenderingOff&&(bool)Call(gate,"HasStartupHidden",occludedSwitch),"proxy-hidden switcher vetoes only; it cannot reveal a detail its bake group occludes (hidden with enabled=false)");
    Check((bool)Call(gate,"HasStartupHidden",hidden)&&(bool)Call(gate,"HasStartupHidden",revealed)&&(bool)Call(gate,"HasStartupHidden",shared),"Hi-Z owns the union of applied-hidden and desired-hidden seed details");
    var seedStatus=(string)gt.GetProperty("Status",flags).GetValue(gate,null);
    Check(seedStatus.Contains("seed source=pc-desired")&&seedStatus.Contains("details hidden 6, applied-hidden 3, desired-hidden 4, desired-only-hidden 3, shared-group-mixed 1"),"desired seed status reports union, both source counts and mixed shared-group renderers");
    Check((int)Get(Get(gate,"_handoff"),"_restoredDetails")==0&&seedStatus.Contains("restoredSuppressedDetails=0, startupHidden=6"),"desired seed never restores applied-hidden details at handoff");
    // Native list_0 is null before PrepareStaticContent and after Dispose; handoff capture must treat it as empty.
    var staticList=Field(gridType,"list_0",statics).GetValue(null);Field(gridType,"list_0",statics).SetValue(null,null);
    try { Call(gate,"CaptureDesiredVisibility",components,switchers,layout); }
    finally { Field(gridType,"list_0",statics).SetValue(null,staticList); }
    var desired=(System.Collections.IDictionary)Get(Get(gate,"Seed"),"_desiredVisibility");
    Check(desired.Contains(hidden)&&desired.Contains(switchDetail)&&!(bool)desired[staticDetail]&&!(bool)desired[occludedSwitch],"null native static-content list captures bake/switcher membership without static entries");
    Check(!(bool)desired[hidden]&&(bool)desired[revealed]&&!(bool)desired[shared]&&(bool)desired[switchDetail],"desired reconstruction hides shared bake-group renderers when any group is occluded and keeps switcher-only memberships independently of applied-hidden seed flags");
    int before=(int)Get(owner,"int_0");
    for(int i=0;i<64;i++)Decode();
    Check((int)Get(owner,"int_0")==before+64,"real DecompressCallback continues while engaged");
    Check((int)Get(Get(owner,"_queueActivate"),"Count")<=2&&(int)Get(Get(owner,"_queueDeactivate"),"Count")<=2,"rebuild clears queues and bounds them by bake-group count under repeated suppressed updates");
    Call(owner,"UpdateSwitchQueues");Call(a,"Toggle",false);Call(b,"Toggle",true);Call(a,"RuntimeSetForceRenderingOff",false);
    bakeType.GetProperty("IsEnabled",flags).SetValue(a,false,null);
    Check(!hidden.enabled&&!hidden.forceRenderingOff&&!revealed.enabled&&revealed.forceRenderingOff&&!shared.enabled&&!shared.forceRenderingOff,"all attempted renderer writers stay suppressed after live desired-data updates");
    Check((bool)Get(a,"isGroupEnabled")&&!(bool)Get(b,"isGroupEnabled"),"suppressed native writer cannot mutate applied-group flags");
    bool cancelled=false;
    try { throw new InvalidOperationException("controlled desired-seed cancellation"); }
    catch(InvalidOperationException) { cancelled=true; }
    finally { Call(gate,"Restore"); }
    Check(cancelled,"controlled cancellation uses production exact-restore path");
    Check(hidden.enabled&&!hidden.forceRenderingOff&&!revealed.enabled&&revealed.forceRenderingOff&&shared.enabled&&!shared.forceRenderingOff,"exact renderer baseline restored, including desired-only seed changes");
    Check(!staticDetail.enabled&&staticDetail.forceRenderingOff&&!switchDetail.enabled&&switchDetail.forceRenderingOff&&occludedSwitch.enabled&&!occludedSwitch.forceRenderingOff,"exact static-content/switcher detail baselines restored");
    Check((bool)Get(a,"isGroupEnabled")&&!(bool)Get(b,"isGroupEnabled")&&!owner.enabled,"exact group and writer baseline restored");
    Check(Field(samplerType,"_activeCell",statics).GetValue(null)==null,"exit invalidates cell cache so vanilla rebuilds current desired queues");
    // Empty payload and zlib error must not certify readiness even with the same published cell id.
    var data=(byte[])Get(packed,"_data");Static(dt,"NewObserver");Array.Copy(BitConverter.GetBytes(0),0,data,sizeOffset,4);Decode();
    Set(Get(gate,"Seed"),"_seedWaitStart",double.NaN);Check(!Ready(gate,20,camera,20),"zero-size payload emits no decode readiness");
    Array.Copy(BitConverter.GetBytes(compressed.Length),0,data,sizeOffset,4);byte first=data[payloadOffset];data[payloadOffset]=0;Decode();data[payloadOffset]=first;
    Check(!Ready(gate,20.1,camera,20),"ignored native zlib error/old output buffer cannot certify decode readiness");
    Decode();Check(Ready(gate,20.2,camera,20),"valid stream recovers readiness after rejected empty/error streams");
    camera.transform.position+=Vector3.right;Check(!Ready(gate,20.3,camera,20),"different observer position cannot borrow a decode");camera.transform.position-=Vector3.right;
    Static(dt,"NewObserver");Check(!Ready(gate,20.4,camera,20),"new gameplay-camera observer epoch invalidates an old same-cell decode");
    // Fault only the observer hook, not native PC: malformed observer input must not escape into
    // the decoder, certify readiness, or prevent a subsequent real decode from succeeding.
    // TemporaryCullingCellData is a readonly ref struct: Mono cannot box it for
    // Activator/MethodInfo.Invoke. Bind the observer's exact native delegate and call it typed.
    var observerCallback=(Koenigz.PerfectCulling.EFT.CullingCellReadCallback)Delegate.CreateDelegate(
        typeof(Koenigz.PerfectCulling.EFT.CullingCellReadCallback),dt.GetMethod("DecodeCallbackPostfix",statics));
    for(int i=0;i<2;i++)
    {
        Static(dt,"DecodePrefix",0,callbackDelegate);
        observerCallback(new Koenigz.PerfectCulling.EFT.TemporaryCullingCellData(999,null));
        Static(dt,"DecodePostfix");
        Check(!Ready(gate,20.5+i*0.1,camera,20),"observer fault returns normally and invalidates desired readiness");
    }
    Check((int)Field(dt,"_observerFailureLogged",statics).GetValue(null)==1,"observer warning uses a single latched emission");
    Decode();Check(Ready(gate,20.8,camera,20),"real native decode recovers after fail-open observer faults");
    Static(dt,"NewObserver");
    var fallback=Gate(owner);Set(Get(fallback,"Seed"),"_decodeCamera",camera);
    Check(!Ready(fallback,30,camera,30)&&Ready(fallback,35,camera,30),"fallback waits non-blocking until timeout");
    Call(fallback,"Collect",components,switchers,layout);Pause(fallback);Call(fallback,"HandoffGeometry",Get(fallback,"_snapshot"),components,switchers,layout,true);
    Check(hidden.enabled&&!hidden.forceRenderingOff&&!revealed.enabled&&revealed.forceRenderingOff&&(bool)Call(fallback,"HasStartupHidden",revealed),"timeout fallback seeds applied flags rather than stale desired counters");
    var fallbackStatus=(string)gt.GetProperty("Status",flags).GetValue(fallback,null);
    Check(fallbackStatus.Contains("seed source=applied-flags(fallback: ")&&fallbackStatus.Contains("details hidden 3, applied-hidden 3, desired-hidden 0, desired-only-hidden 0"),"fallback status counts only applied-hidden details");
    Call(fallback,"Restore");Call(fallback,"Restore");
    Check(hidden.enabled&&!hidden.forceRenderingOff&&!revealed.enabled&&revealed.forceRenderingOff&&shared.enabled&&!shared.forceRenderingOff,"fallback cancellation/duplicate exit restores exact baseline");
    var noSeed=Gate(owner);Call(noSeed,"Collect",components,switchers,layout);Pause(noSeed);Set(Get(noSeed,"Seed"),"_useDesiredSeed",true);Call(noSeed,"CaptureDesiredVisibility",components,switchers,layout);
    Call(noSeed,"HandoffGeometry",Get(noSeed,"_snapshot"),components,switchers,layout,false);
    Check(hidden.enabled&&!hidden.forceRenderingOff&&revealed.enabled&&!revealed.forceRenderingOff&&shared.enabled&&!shared.forceRenderingOff&&staticDetail.enabled&&!staticDetail.forceRenderingOff&&switchDetail.enabled&&!switchDetail.forceRenderingOff&&occludedSwitch.enabled&&!occludedSwitch.forceRenderingOff,"disabled startup seed reveals all eligible details regardless of applied or desired state");
    Check((int)Get(Get(noSeed,"_handoff"),"_restoredDetails")==3&&((ICollection<Renderer>)Get(noSeed,"_startupHidden")).Count==0,"disabled seed counts restored applied-hidden details without startup claims");
    Call(noSeed,"Restore");
    Check(hidden.enabled&&!hidden.forceRenderingOff&&!revealed.enabled&&revealed.forceRenderingOff&&shared.enabled&&!shared.forceRenderingOff&&!staticDetail.enabled&&staticDetail.forceRenderingOff&&!switchDetail.enabled&&switchDetail.forceRenderingOff&&occludedSwitch.enabled&&!occludedSwitch.forceRenderingOff,"disabled seed restores all exact renderer baselines");
    Check(EditorApplication.isPaused,"Editor remains paused");
    return "PC_DESIRED_SEED_PASS checks="+checks+"; real zlib/native compressed callback; applied/desired-hidden union and source counts; shared bake groups AND (any occluded group hides); switcher/static-cell veto-only; null static-content list; disabled seed reveal; exact restore; cell/observer/epoch readiness; empty and failed decode rejection; timeout applied-flags fallback; callback live with bounded queues while renderer writers remain suppressed. No scene step, native Update, gameplay camera activation, GPU, runtime visuals or FPS exercised.";
}
finally
{
    try
    {
        foreach(var gate in gates){try{Call(gate,"Restore");}finally{Static(dt,"StopObserving",gate);}}
    }
    finally
    {
        try{if(decoder!=null)Call(decoder,"Dispose");if(packed!=null)Call(packed,"Dispose");}
        finally
        {
            singleton.SetValue(null,originalGrid,null);samplerSingleton.SetValue(null,originalSampler,null);foreach(var pair in savedStatics)pair.Key.SetValue(null,pair.Value);
            allow.SetValue(null,originalAllow,null);worker.SetValue(null,originalWorker);
            foreach(var go in objects)if(go!=null)UnityEngine.Object.DestroyImmediate(go);
        }
    }
}
