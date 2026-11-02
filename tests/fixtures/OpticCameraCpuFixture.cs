// CPU-only optic fallback, reveal-only packet consumption and transition checks.
// No camera renders, graphics commands, shader dispatches or gameplay hooks.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var mt=a.GetType("FuckThisCulling.Diagnostics.RuntimeMeasurement",true);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Optic camera CPU fixture: "+why);}
var metricsType=a.GetType("FuckThisCulling.Diagnostics.RuntimeMetrics",true);var counterType=metricsType.GetNestedType("Counter",BindingFlags.Public|BindingFlags.NonPublic);
const int confirmationSamples=3;
// Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the consumer reads.
var settings=KitSettings(a,("KeepShadows",false),("StableQueries",confirmationSamples),("CoverJitterCycle",false),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f),("StaticBoundsPadding",-1f),("OrientedBounds",false),("DepthBiasMaxMetres",0f),("PreservedShadowMinDiameter",0f));
var host=KitHost(a,null,"D");var engine=KitEngine(a,2,settings,host,null);
// The kit initializes the full registry; restore the minimal uninitialized state this fixture always ran with.
KitSet(engine,"_pc",null);KitSet(engine,"_slots",null);KitSet(engine,"_mask",0);KitSet(engine,"_registryReady",false);KitSet(engine,"_eligibleLayerMask",-1);KitSet(engine,"_opticLevels",new List<RenderTexture>());
var entries=(System.Collections.IList)KitGet(engine,"_entries");
var objects=new List<GameObject>();var renderers=new List<MeshRenderer>();
var cameraObject=new GameObject("FuckThisCulling CPU optic camera");var optic=cameraObject.AddComponent<Camera>();optic.enabled=false;optic.renderingPath=RenderingPath.Forward;optic.cullingMask=-1;
int token=0;
object Packet(uint packed,bool merged)
{
    var slot=KitNew(engine,"Slot");KitSet(slot,"token",++token);KitSet(slot,"data",new uint[]{0,0,0,0,packed});KitSet(slot,"queryProjection",Matrix4x4.identity);KitSet(slot,"opticMerged",merged);KitCall(engine,"SnapshotCoverage",slot);return slot;
}
void Consume(uint packed,bool merged=false){KitSet(engine,"_retained",Packet(packed,merged));KitSet(engine,"_budgetFrame",-1);KitCall(engine,"ConsumeRetained","");}
int Owned()=>((List<int>)KitGet(engine,"_owned")).Count;
void Reset(){KitRestoreAll(engine);KitCall(engine,"ResetClassification");KitSet(engine,"_opticLive",false);KitSet(engine,"_wasOpticLive",false);KitSet(engine,"_opticFrame",-1);}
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
        KitInjectEntry(engine,renderer,0);
    }
    Reset();Confirm(false);
    KitSet(engine,"_opticCamera",optic);KitSet(engine,"_opticManager",null);
    // The fixture initializes no plugin logger; the one-time warning is outside this consumer regression.
    KitSet(engine,"_opticUnsupportedLogged",true);
    Check((bool)KitCall(engine,"IsOpticCamera",optic),"synthetic disabled camera is recognized by reference without resolving EFT optics");
    Check(KitGet(engine,"_shader")==null&&KitGet(engine,"_opticCommands")==null&&KitGet(engine,"_opticInfo")==null,"fallback starts without shader or optic GPU resources");
    // The optic call count is the runtime-metrics counter; a bare counter array stands in for a capture only around the legacy restore.
    Check(KitStatic(mt,"Active")==null,"refuse to disturb another capture in this assembly");
    var metrics=KitEmpty(metricsType);KitSet(metrics,"_total",new long[(int)Enum.Parse(counterType,"Count")]);
    int opticCallsCounter=(int)Enum.Parse(counterType,"OpticCameraCalls");
    long restorations=(long)KitGet(engine,"OtherRestorations");
    KitSet(mt,"Active",metrics);
    try{KitCall(engine,"OtherCamera",optic);}finally{KitSet(mt,"Active",null);}
    Check(Owned()==0&&!renderers[0].forceRenderingOff,"unsupported optic preserves legacy fail-open restoration");
    Check((long)KitGet(engine,"OtherRestorations")==restorations+1&&((long[])KitGet(metrics,"_total"))[opticCallsCounter]==1,"recognized unsupported optic counts actual legacy restoration");
    Check(KitGet(engine,"_opticCommands")==null&&KitGet(engine,"_opticInfo")==null&&((System.Collections.IList)KitGet(engine,"_opticLevels")).Count==0,"unsupported optic does not allocate GPU resources");

    // Editor cameras are not EFT optics: exercise supported-path packet semantics directly.
    Reset();Confirm(false);KitSet(engine,"_opticLive",true);
    long writes=(long)KitGet(engine,"StateWrites"),hides=(long)KitGet(engine,"HideTransitions"),expired=(long)KitGet(engine,"StaleExpiryRestores");
    for(int sample=0;sample<confirmationSamples*2;sample++)Consume(1u|1u<<8);
    Check(Owned()==1&&(bool)KitGet(entries[0],"owned")&&!(bool)KitGet(entries[1],"owned"),"unmerged optic packets preserve old ownership without acquiring a new hide");
    Check((long)KitGet(engine,"StateWrites")==writes&&(long)KitGet(engine,"HideTransitions")==hides,"unmerged occlusion performs no native writes or new hide transitions");
    Check(!(bool)KitGet(entries[1],"admitted")&&(int)KitGet(entries[1],"occludedSamples")==0&&(int)KitGet(engine,"_pendingCount")==0,"held samples cannot confirm or queue a new admission");
    Check((bool)KitGet(engine,"_holdNewOcclusion")&&!(bool)KitGet(engine,"_reconfirmDesired")&&(long)KitGet(engine,"StaleExpiryRestores")==expired,"optic hold is reveal-only without reconfirmation or expiry restoration");
    Consume(1u<<8);
    Check(Owned()==0&&!renderers[0].forceRenderingOff&&(long)KitGet(engine,"StateWrites")>writes,"visible unmerged packet immediately restores owned renderer during optic hold");
    Check(!(bool)KitGet(entries[1],"owned"),"visible restoration does not release the new-hide hold for another lane");

    Reset();KitSet(engine,"_opticLive",true);Confirm(true);Check(!(bool)KitGet(engine,"_holdNewOcclusion"),"optic-merged packets allow normal admission while optic is live");
    foreach(bool merged in new[]{false,true}){Reset();Confirm(merged);Check(!(bool)KitGet(engine,"_holdNewOcclusion"),"inactive optic accepts in-flight packet regardless of merge flag="+merged);}

    // The optic margin ring is canonical outside/hold, not a new occlusion proof.
    const uint ringHold=3u|(34u<<2),ringReveal=34u<<2;
    Reset();KitSet(engine,"_opticLive",true);Confirm(true);Consume(1u|1u<<8,true);
    Check((bool)KitGet(entries[1],"waiting")&&(int)KitGet(entries[1],"occludedSamples")>0&&!(bool)KitGet(entries[1],"owned"),"ring candidate starts unowned with actual occluded history and waiting confirmation");
    writes=(long)KitGet(engine,"StateWrites");hides=(long)KitGet(engine,"HideTransitions");
    Consume(ringHold|ringHold<<8,true);
    Check(Owned()==1&&(bool)KitGet(entries[0],"owned")&&renderers[0].forceRenderingOff&&(bool)KitGet(entries[0],"desired")&&(bool)KitGet(entries[0],"admitted"),"merged 3/34 keeps owned renderer hidden, desired and admitted");
    Check((long)KitGet(engine,"StateWrites")==writes&&(long)KitGet(engine,"HideTransitions")==hides,"merged ring hold performs no native state write or new hide");
    Check(!(bool)KitGet(entries[1],"owned")&&!renderers[1].forceRenderingOff&&!(bool)KitGet(entries[1],"waiting")&&!(bool)KitGet(entries[1],"pending")&&!(bool)KitGet(entries[1],"desired")&&!(bool)KitGet(entries[1],"admitted")&&(int)KitGet(entries[1],"occludedSamples")==0,"merged 3/34 clears unowned waiting/history without hiding");
    Consume(1u|1u<<8,true);KitCall(engine,"RemoveWaiting",1);KitSet(entries[1],"admitted",true);KitSet(entries[1],"occludedSamples",confirmationSamples);KitCall(engine,"QueueHide",1);
    Check((bool)KitGet(entries[1],"pending")&&(int)KitGet(engine,"_pendingCount")==1,"ring pending case starts with an admitted queued hide");
    writes=(long)KitGet(engine,"StateWrites");Consume(ringHold|ringHold<<8,true);
    Check(!(bool)KitGet(entries[1],"owned")&&!renderers[1].forceRenderingOff&&!(bool)KitGet(entries[1],"pending")&&!(bool)KitGet(entries[1],"waiting")&&!(bool)KitGet(entries[1],"desired")&&!(bool)KitGet(entries[1],"admitted")&&(int)KitGet(entries[1],"occludedSamples")==0&&(int)KitGet(engine,"_pendingCount")==0,"merged 3/34 cancels an unowned pending hide and admission");
    Check(Owned()==1&&renderers[0].forceRenderingOff&&(long)KitGet(engine,"StateWrites")==writes,"pending ring cancellation preserves owned hide without native writes");
    Consume(ringReveal|ringHold<<8,true);
    Check(Owned()==0&&!(bool)KitGet(entries[0],"owned")&&!renderers[0].forceRenderingOff&&(long)KitGet(engine,"StateWrites")>writes,"merged 0/34 immediately restores owned renderer");

    Reset();Confirm(false);KitCall(engine,"AddDesired",1);KitSet(entries[1],"admitted",true);KitCall(engine,"QueueHide",1);
    Check((int)KitGet(engine,"_pendingHead")==1&&(int)KitGet(engine,"_pendingCount")==1,"transition starts with an actual pending hide");
    writes=(long)KitGet(engine,"StateWrites");int owned=Owned();KitSet(engine,"_opticFrame",Time.frameCount);KitCall(engine,"ObserveOpticLive");
    Check((bool)KitGet(engine,"_opticLive")&&(bool)KitGet(engine,"_wasOpticLive")&&(int)KitGet(engine,"_pendingHead")==-1&&(int)KitGet(engine,"_pendingTail")==-1&&(int)KitGet(engine,"_pendingCount")==0&&!(bool)KitGet(entries[1],"pending"),"optic rising edge clears pending hide queue");
    Check(Owned()==owned&&renderers[0].forceRenderingOff&&(long)KitGet(engine,"StateWrites")==writes,"optic transition preserves owned renderer and native state writes");
    KitCall(engine,"QueueHide",1);KitCall(engine,"ObserveOpticLive");
    Check((int)KitGet(engine,"_pendingHead")==1&&(int)KitGet(engine,"_pendingCount")==1&&(bool)KitGet(entries[1],"pending"),"continued optic liveness does not clear pending hides again");
    Check(Owned()==owned&&(long)KitGet(engine,"StateWrites")==writes,"repeated optic observation never restores ownership");
    KitSet(engine,"_opticFrame",-1);KitCall(engine,"ObserveOpticLive");
    Check(!(bool)KitGet(engine,"_opticLive")&&(int)KitGet(engine,"_pendingHead")==-1&&Owned()==owned&&(long)KitGet(engine,"StateWrites")==writes,"optic falling edge clears pending hides without restoring ownership");
    for(int sample=0;sample<confirmationSamples*2;sample++)Consume(1u|1u<<8);
    Check(!(bool)KitGet(entries[1],"owned")&&(bool)KitGet(engine,"_holdNewOcclusion"),"exit window keeps FPS-only packets reveal-only while the weapon lowers");
    KitSet(engine,"_opticExitHoldUntil",-1f);for(int sample=0;sample<confirmationSamples*2;sample++)Consume(1u|1u<<8);
    Check((bool)KitGet(entries[1],"owned"),"after the exit window FPS-only packets hide normally");
    string result="OPTIC_CAMERA_CPU_PASS checks="+checks+"; unsupported optic legacy restoration, live unmerged reveal-only consumption, merged/inactive confirmation, merged ring 3/34 owned hold and waiting/pending cancellation, 0/34 immediate restoration, rising-edge-only pending-hide clear without owned restoration. CPU-only; no rendering, shader dispatch or GPU/client-performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/optic-camera-cpu.txt",result);return result;
}
finally{KitRestoreAll(engine);foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);Object.DestroyImmediate(cameraObject);}
