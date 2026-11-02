// CPU-only optic fallback, reveal-only packet consumption and transition checks.
// No camera renders, graphics commands, shader dispatches or gameplay hooks.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var et=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var ht=a.GetType("FuckThisCulling.Plugin",true);
var entryType=et.GetNestedType("Entry",BindingFlags.NonPublic);var boxType=et.GetNestedType("Box",BindingFlags.NonPublic);var slotType=et.GetNestedType("Slot",BindingFlags.NonPublic);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
object Call(object o,string n,params object[] args)=>o.GetType().GetMethod(n,flags).Invoke(o,args);
var generic=AppDomain.CurrentDomain.GetAssemblies().Select(x=>x.GetType("BepInEx.Configuration.ConfigEntry`1")).First(x=>x!=null);
object Config<T>(T value){var c=Empty(generic.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Optic camera CPU fixture: "+why);}
var metricsType=a.GetType("FuckThisCulling.Diagnostics.RuntimeMetrics",true);var counterType=metricsType.GetNestedType("Counter",BindingFlags.Public|BindingFlags.NonPublic);
var activeMetrics=ht.GetField("ActiveRuntimeMeasurement",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic);
const int confirmationSamples=3;
var host=Empty(ht);Set(host,"<Mode>k__BackingField",Enum.Parse(a.GetType("FuckThisCulling.TestMode"),"D"));
Set(host,"_debugSetting",Config(false));Set(host,"KeepShadows",Config(false));Set(host,"StableQueries",Config(confirmationSamples));Set(host,"CoverJitterCycle",Config(false));
Set(host,"HideBudget",Config(256));Set(host,"MaxExternalStatusChecksPerFrame",Config(32));
var engine=Empty(et);Set(engine,"_host",host);Set(engine,"_pendingHead",-1);Set(engine,"_pendingTail",-1);Set(engine,"_budgetFrame",-1);Set(engine,"_eligibleLayerMask",-1);Set(engine,"_generation",1);
foreach(string n in new[]{"_owned","_desired","_retry","_waiting","_opticLevels"}){var f=et.GetField(n,flags);f.SetValue(engine,Activator.CreateInstance(f.FieldType));}
foreach(string n in new[]{"Suppressed","InFrustum","AlreadyDisabled"})Set(engine,n,new int[3]);
Set(engine,"_deltaCache",Activator.CreateInstance(a.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),flags,null,new object[]{2},null));Set(engine,"_applyQueue",new int[2]);
var entries=(System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(entryType));Set(engine,"_entries",entries);var boxes=Array.CreateInstance(boxType,2);Set(engine,"_boxes",boxes);
var objects=new List<GameObject>();var renderers=new List<MeshRenderer>();
var cameraObject=new GameObject("FuckThisCulling CPU optic camera");var optic=cameraObject.AddComponent<Camera>();optic.enabled=false;optic.renderingPath=RenderingPath.Forward;optic.cullingMask=-1;
int token=0;
object Packet(uint packed,bool merged)
{
    var slot=Activator.CreateInstance(slotType,true);Set(slot,"token",++token);Set(slot,"data",new uint[]{0,0,0,0,packed});Set(slot,"queryProjection",Matrix4x4.identity);Set(slot,"opticMerged",merged);Call(engine,"SnapshotCoverage",slot);return slot;
}
void Consume(uint packed,bool merged=false){Set(engine,"_retained",Packet(packed,merged));Set(engine,"_budgetFrame",-1);Call(engine,"ConsumeRetained","");}
int Owned()=>((List<int>)Get(engine,"_owned")).Count;
void Reset(){Call(engine,"RestoreAll");Call(engine,"ResetClassification");Set(engine,"_opticLive",false);Set(engine,"_wasOpticLive",false);Set(engine,"_opticFrame",-1);}
void Confirm(bool merged)
{
    for(int sample=1;sample<confirmationSamples;sample++){Consume(1,merged);Check(Owned()==0&&!renderers[0].forceRenderingOff,"fresh proof remains visible before configured confirmation, merged="+merged);}
    Consume(1,merged);Check(Owned()==1&&renderers[0].forceRenderingOff,"configured confirmation hides normally, merged="+merged);
}
try
{
    for(int i=0;i<2;i++)
    {
        var go=new GameObject("FuckThisCulling CPU optic renderer "+i);objects.Add(go);var renderer=go.AddComponent<MeshRenderer>();renderers.Add(renderer);renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
        var entry=Activator.CreateInstance(entryType,true);Set(entry,"renderer",renderer);Set(entry,"kind",(byte)0);entries.Add(entry);var box=Activator.CreateInstance(boxType);Set(box,"valid",1u);boxes.SetValue(box,i);
    }
    Reset();Confirm(false);
    Set(engine,"_opticCamera",optic);Set(engine,"_opticManager",null);
    // An uninitialized Plugin has no logger; the one-time warning is outside this consumer regression.
    Set(engine,"_opticUnsupportedLogged",true);
    Check((bool)Call(engine,"IsOpticCamera",optic),"synthetic disabled camera is recognized by reference without resolving EFT optics");
    Check(Get(engine,"_shader")==null&&Get(engine,"_opticCommands")==null&&Get(engine,"_opticInfo")==null,"fallback starts without shader or optic GPU resources");
    // The optic call count is the runtime-metrics counter; a bare counter array stands in for a capture only around the legacy restore.
    Check(activeMetrics.GetValue(null)==null,"refuse to disturb another capture in this assembly");
    var metrics=Empty(metricsType);Set(metrics,"_total",new long[(int)Enum.Parse(counterType,"Count")]);
    int opticCallsCounter=(int)Enum.Parse(counterType,"OpticCameraCalls");
    long restorations=(long)Get(engine,"OtherRestorations");
    activeMetrics.SetValue(null,metrics);
    try{Call(engine,"OtherCamera",optic);}finally{activeMetrics.SetValue(null,null);}
    Check(Owned()==0&&!renderers[0].forceRenderingOff,"unsupported optic preserves legacy fail-open restoration");
    Check((long)Get(engine,"OtherRestorations")==restorations+1&&((long[])Get(metrics,"_total"))[opticCallsCounter]==1,"recognized unsupported optic counts actual legacy restoration");
    Check(Get(engine,"_opticCommands")==null&&Get(engine,"_opticInfo")==null&&((System.Collections.IList)Get(engine,"_opticLevels")).Count==0,"unsupported optic does not allocate GPU resources");

    // Editor cameras are not EFT optics: exercise supported-path packet semantics directly.
    Reset();Confirm(false);Set(engine,"_opticLive",true);
    long writes=(long)Get(engine,"StateWrites"),hides=(long)Get(engine,"HideTransitions"),expired=(long)Get(engine,"StaleExpiryRestores");
    for(int sample=0;sample<confirmationSamples*2;sample++)Consume(1u|1u<<8);
    Check(Owned()==1&&(bool)Get(entries[0],"owned")&&!(bool)Get(entries[1],"owned"),"unmerged optic packets preserve old ownership without acquiring a new hide");
    Check((long)Get(engine,"StateWrites")==writes&&(long)Get(engine,"HideTransitions")==hides,"unmerged occlusion performs no native writes or new hide transitions");
    Check(!(bool)Get(entries[1],"admitted")&&(int)Get(entries[1],"occludedSamples")==0&&(int)Get(engine,"_pendingCount")==0,"held samples cannot confirm or queue a new admission");
    Check((bool)Get(engine,"_holdNewOcclusion")&&!(bool)Get(engine,"_reconfirmDesired")&&(long)Get(engine,"StaleExpiryRestores")==expired,"optic hold is reveal-only without reconfirmation or expiry restoration");
    Consume(1u<<8);
    Check(Owned()==0&&!renderers[0].forceRenderingOff&&(long)Get(engine,"StateWrites")>writes,"visible unmerged packet immediately restores owned renderer during optic hold");
    Check(!(bool)Get(entries[1],"owned"),"visible restoration does not release the new-hide hold for another lane");

    Reset();Set(engine,"_opticLive",true);Confirm(true);Check(!(bool)Get(engine,"_holdNewOcclusion"),"optic-merged packets allow normal admission while optic is live");
    foreach(bool merged in new[]{false,true}){Reset();Confirm(merged);Check(!(bool)Get(engine,"_holdNewOcclusion"),"inactive optic accepts in-flight packet regardless of merge flag="+merged);}

    // The optic margin ring is canonical outside/hold, not a new occlusion proof.
    const uint ringHold=3u|(34u<<2),ringReveal=34u<<2;
    Reset();Set(engine,"_opticLive",true);Confirm(true);Consume(1u|1u<<8,true);
    Check((bool)Get(entries[1],"waiting")&&(int)Get(entries[1],"occludedSamples")>0&&!(bool)Get(entries[1],"owned"),"ring candidate starts unowned with actual occluded history and waiting confirmation");
    writes=(long)Get(engine,"StateWrites");hides=(long)Get(engine,"HideTransitions");
    Consume(ringHold|ringHold<<8,true);
    Check(Owned()==1&&(bool)Get(entries[0],"owned")&&renderers[0].forceRenderingOff&&(bool)Get(entries[0],"desired")&&(bool)Get(entries[0],"admitted"),"merged 3/34 keeps owned renderer hidden, desired and admitted");
    Check((long)Get(engine,"StateWrites")==writes&&(long)Get(engine,"HideTransitions")==hides,"merged ring hold performs no native state write or new hide");
    Check(!(bool)Get(entries[1],"owned")&&!renderers[1].forceRenderingOff&&!(bool)Get(entries[1],"waiting")&&!(bool)Get(entries[1],"pending")&&!(bool)Get(entries[1],"desired")&&!(bool)Get(entries[1],"admitted")&&(int)Get(entries[1],"occludedSamples")==0,"merged 3/34 clears unowned waiting/history without hiding");
    Consume(1u|1u<<8,true);Call(engine,"RemoveWaiting",1);Set(entries[1],"admitted",true);Set(entries[1],"occludedSamples",confirmationSamples);Call(engine,"QueueHide",1);
    Check((bool)Get(entries[1],"pending")&&(int)Get(engine,"_pendingCount")==1,"ring pending case starts with an admitted queued hide");
    writes=(long)Get(engine,"StateWrites");Consume(ringHold|ringHold<<8,true);
    Check(!(bool)Get(entries[1],"owned")&&!renderers[1].forceRenderingOff&&!(bool)Get(entries[1],"pending")&&!(bool)Get(entries[1],"waiting")&&!(bool)Get(entries[1],"desired")&&!(bool)Get(entries[1],"admitted")&&(int)Get(entries[1],"occludedSamples")==0&&(int)Get(engine,"_pendingCount")==0,"merged 3/34 cancels an unowned pending hide and admission");
    Check(Owned()==1&&renderers[0].forceRenderingOff&&(long)Get(engine,"StateWrites")==writes,"pending ring cancellation preserves owned hide without native writes");
    Consume(ringReveal|ringHold<<8,true);
    Check(Owned()==0&&!(bool)Get(entries[0],"owned")&&!renderers[0].forceRenderingOff&&(long)Get(engine,"StateWrites")>writes,"merged 0/34 immediately restores owned renderer");

    Reset();Confirm(false);Call(engine,"AddDesired",1);Set(entries[1],"admitted",true);Call(engine,"QueueHide",1);
    Check((int)Get(engine,"_pendingHead")==1&&(int)Get(engine,"_pendingCount")==1,"transition starts with an actual pending hide");
    writes=(long)Get(engine,"StateWrites");int owned=Owned();Set(engine,"_opticFrame",Time.frameCount);Call(engine,"ObserveOpticLive");
    Check((bool)Get(engine,"_opticLive")&&(bool)Get(engine,"_wasOpticLive")&&(int)Get(engine,"_pendingHead")==-1&&(int)Get(engine,"_pendingTail")==-1&&(int)Get(engine,"_pendingCount")==0&&!(bool)Get(entries[1],"pending"),"optic rising edge clears pending hide queue");
    Check(Owned()==owned&&renderers[0].forceRenderingOff&&(long)Get(engine,"StateWrites")==writes,"optic transition preserves owned renderer and native state writes");
    Call(engine,"QueueHide",1);Call(engine,"ObserveOpticLive");
    Check((int)Get(engine,"_pendingHead")==1&&(int)Get(engine,"_pendingCount")==1&&(bool)Get(entries[1],"pending"),"continued optic liveness does not clear pending hides again");
    Check(Owned()==owned&&(long)Get(engine,"StateWrites")==writes,"repeated optic observation never restores ownership");
    Set(engine,"_opticFrame",-1);Call(engine,"ObserveOpticLive");
    Check(!(bool)Get(engine,"_opticLive")&&(int)Get(engine,"_pendingHead")==-1&&Owned()==owned&&(long)Get(engine,"StateWrites")==writes,"optic falling edge clears pending hides without restoring ownership");
    for(int sample=0;sample<confirmationSamples*2;sample++)Consume(1u|1u<<8);
    Check(!(bool)Get(entries[1],"owned")&&(bool)Get(engine,"_holdNewOcclusion"),"exit window keeps FPS-only packets reveal-only while the weapon lowers");
    Set(engine,"_opticExitHoldUntil",-1f);for(int sample=0;sample<confirmationSamples*2;sample++)Consume(1u|1u<<8);
    Check((bool)Get(entries[1],"owned"),"after the exit window FPS-only packets hide normally");
    string result="OPTIC_CAMERA_CPU_PASS checks="+checks+"; unsupported optic legacy restoration, live unmerged reveal-only consumption, merged/inactive confirmation, merged ring 3/34 owned hold and waiting/pending cancellation, 0/34 immediate restoration, rising-edge-only pending-hide clear without owned restoration. CPU-only; no rendering, shader dispatch or GPU/client-performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/optic-camera-cpu.txt",result);return result;
}
finally{Call(engine,"RestoreAll");foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);Object.DestroyImmediate(cameraObject);}
