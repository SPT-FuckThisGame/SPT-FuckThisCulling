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
var settings=KitSettings(a,("PreservedShadowRadius",0f),("StableQueries",confirmationSamples),("CoverJitterCycle",false),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f),("StaticBoundsPadding",-1f),("OrientedBounds",false),("DepthBiasMaxMetres",0f),("PreservedShadowMinDiameter",0f));
var host=KitHost(a,null,"D");var engine=KitEngine(a,2,settings,host,null);
// The kit initializes the full registry; restore the minimal state this fixture always ran with.
KitSet(engine,"_pc",null);KitSet(KitFollowLanes(engine),"_gate",null);KitSet(KitLifecycle(engine),"_gate",null);KitSet(KitPipeline(engine),"_slots",null);KitSet(KitPipeline(engine),"_mask",0);KitSet(KitRegistry(engine),"_open",false);KitSet(KitRegistry(engine),"_eligibleLayerMask",-1);KitSet(KitOptic(engine),"_opticLevels",new List<RenderTexture>());
var objects=new List<GameObject>();var renderers=new List<MeshRenderer>();
var cameraObject=new GameObject("FuckThisCulling CPU optic camera");var optic=cameraObject.AddComponent<Camera>();optic.enabled=false;optic.renderingPath=RenderingPath.Forward;optic.cullingMask=-1;
int token=0;
object Packet(uint packed,bool merged)
{
    var slot=KitNewQuerySlot(engine);KitSet(slot,"token",++token);KitSet(slot,"data",new uint[]{0,0,0,0,packed});KitSet(slot,"queryProjection",Matrix4x4.identity);KitSet(slot,"opticMerged",merged);KitSnapshotCoverage(engine,slot);return slot;
}
void Consume(uint packed,bool merged=false){KitSet(engine,"_retained",Packet(packed,merged));KitSet(KitScheduler(engine),"_budgetFrame",-1);KitCallAny(engine,"ConsumeRetained","");}
int Owned()=>KitOwnedCount(engine);
void Reset(){KitRestoreAll(engine);KitCall(KitConfirmation(engine),"ResetClassification");KitSet(KitOptic(engine),"_opticLive",false);KitSet(KitOptic(engine),"_wasOpticLive",false);KitSet(KitOptic(engine),"_opticFrame",-1);}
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
    KitSet(KitOptic(engine),"_opticCamera",optic);KitSet(KitOptic(engine),"_opticManager",null);
    // The fixture initializes no plugin logger; the one-time warning is outside this consumer regression.
    KitSet(KitOptic(engine),"_opticUnsupportedLogged",true);
    Check((bool)KitCall(KitOptic(engine),"IsOpticCamera",optic),"synthetic disabled camera is recognized by reference without resolving EFT optics");
    Check(KitGet(KitPipeline(engine),"_shader")==null&&KitGet(KitOptic(engine),"_opticCommands")==null&&KitGet(KitOptic(engine),"_opticInfo")==null,"fallback starts without shader or optic GPU resources");
    // The optic call count is the runtime-metrics counter; a bare counter array stands in for a capture only around the legacy restore.
    Check(KitStatic(mt,"Active")==null,"refuse to disturb another capture in this assembly");
    var metrics=KitEmpty(metricsType);var ledger=KitEmpty(a.GetType("FuckThisCulling.Diagnostics.CounterLedger",true));KitSet(ledger,"_total",new long[(int)Enum.Parse(counterType,"Count")]);KitSet(metrics,"_ledger",ledger);
    int opticCallsCounter=(int)Enum.Parse(counterType,"OpticCameraCalls");
    long restorations=(long)KitGetAny(engine,"OtherRestorations");
    KitSet(mt,"Active",metrics);
    try{KitCall(engine,"OtherCamera",optic);}finally{KitSet(mt,"Active",null);}
    Check(Owned()==0&&!renderers[0].forceRenderingOff,"unsupported optic preserves legacy fail-open restoration");
    Check((long)KitGetAny(engine,"OtherRestorations")==restorations+1&&((long[])KitGet(metrics,"_ledger._total"))[opticCallsCounter]==1,"recognized unsupported optic counts actual legacy restoration");
    Check(KitGet(KitOptic(engine),"_opticCommands")==null&&KitGet(KitOptic(engine),"_opticInfo")==null&&((System.Collections.IList)KitGet(KitOptic(engine),"_opticLevels")).Count==0,"unsupported optic does not allocate GPU resources");

    // Editor cameras are not EFT optics: exercise supported-path packet semantics directly.
    Reset();Confirm(false);KitSet(KitOptic(engine),"_opticLive",true);
    long writes=(long)KitGetAny(engine,"StateWrites"),hides=(long)KitGetAny(engine,"HideTransitions"),expired=(long)KitGetAny(engine,"StaleExpiryRestores");
    for(int sample=0;sample<confirmationSamples*2;sample++)Consume(1u|1u<<8);
    Check(Owned()==1&&KitOwned(engine,0)&&!KitOwned(engine,1),"unmerged optic packets preserve old ownership without acquiring a new hide");
    Check((long)KitGetAny(engine,"StateWrites")==writes&&(long)KitGetAny(engine,"HideTransitions")==hides,"unmerged occlusion performs no native writes or new hide transitions");
    Check(!KitAdmitted(engine,1)&&KitOccludedSamples(engine,1)==0&&KitPendingCount(engine)==0,"held samples cannot confirm or queue a new admission");
    Check((bool)KitGet(KitConsumer(engine),"_holdNewOcclusion")&&!(bool)KitGet(KitConfirmation(engine),"_reconfirmDesired")&&(long)KitGetAny(engine,"StaleExpiryRestores")==expired,"optic hold is reveal-only without reconfirmation or expiry restoration");
    Consume(1u<<8);
    Check(Owned()==0&&!renderers[0].forceRenderingOff&&(long)KitGetAny(engine,"StateWrites")>writes,"visible unmerged packet immediately restores owned renderer during optic hold");
    Check(!KitOwned(engine,1),"visible restoration does not release the new-hide hold for another lane");

    Reset();KitSet(KitOptic(engine),"_opticLive",true);Confirm(true);Check(!(bool)KitGet(KitConsumer(engine),"_holdNewOcclusion"),"optic-merged packets allow normal admission while optic is live");
    foreach(bool merged in new[]{false,true}){Reset();Confirm(merged);Check(!(bool)KitGet(KitConsumer(engine),"_holdNewOcclusion"),"inactive optic accepts in-flight packet regardless of merge flag="+merged);}

    // The optic margin ring is canonical outside/hold (the shader never reveals with reason 34), not a new occlusion proof; an optic-visible lane is state 0 with an optic reason (23-25).
    const uint ringHold=3u|(34u<<2),opticVisible=24u<<2;
    Reset();KitSet(KitOptic(engine),"_opticLive",true);Confirm(true);Consume(1u|1u<<8,true);
    Check(KitWaiting(engine,1)&&KitOccludedSamples(engine,1)>0&&!KitOwned(engine,1),"ring candidate starts unowned with actual occluded history and waiting confirmation");
    writes=(long)KitGetAny(engine,"StateWrites");hides=(long)KitGetAny(engine,"HideTransitions");
    Consume(ringHold|ringHold<<8,true);
    Check(Owned()==1&&KitOwned(engine,0)&&renderers[0].forceRenderingOff&&KitDesired(engine,0)&&KitAdmitted(engine,0),"merged 3/34 keeps owned renderer hidden, desired and admitted");
    Check((long)KitGetAny(engine,"StateWrites")==writes&&(long)KitGetAny(engine,"HideTransitions")==hides,"merged ring hold performs no native state write or new hide");
    Check(!KitOwned(engine,1)&&!renderers[1].forceRenderingOff&&!KitWaiting(engine,1)&&!KitPending(engine,1)&&!KitDesired(engine,1)&&!KitAdmitted(engine,1)&&KitOccludedSamples(engine,1)==0,"merged 3/34 clears unowned waiting/history without hiding");
    Consume(1u|1u<<8,true);KitCall(KitConfirmation(engine),"RemoveWaiting",1);KitCall(KitCandidates(engine),"SetAdmitted",1,true);KitCall(KitCandidates(engine),"SetOccludedSamples",1,confirmationSamples);KitCall(KitScheduler(engine),"QueueHide",1);
    Check(KitPending(engine,1)&&KitPendingCount(engine)==1,"ring pending case starts with an admitted queued hide");
    writes=(long)KitGetAny(engine,"StateWrites");Consume(ringHold|ringHold<<8,true);
    Check(!KitOwned(engine,1)&&!renderers[1].forceRenderingOff&&!KitPending(engine,1)&&!KitWaiting(engine,1)&&!KitDesired(engine,1)&&!KitAdmitted(engine,1)&&KitOccludedSamples(engine,1)==0&&KitPendingCount(engine)==0,"merged 3/34 cancels an unowned pending hide and admission");
    Check(Owned()==1&&renderers[0].forceRenderingOff&&(long)KitGetAny(engine,"StateWrites")==writes,"pending ring cancellation preserves owned hide without native writes");
    Consume(opticVisible|ringHold<<8,true);
    Check(Owned()==0&&!KitOwned(engine,0)&&!renderers[0].forceRenderingOff&&(long)KitGetAny(engine,"StateWrites")>writes,"merged optic-visible 0/24 immediately restores owned renderer");

    Reset();Confirm(false);KitCall(KitConfirmation(engine),"AddDesired",1);KitCall(KitCandidates(engine),"SetAdmitted",1,true);KitCall(KitScheduler(engine),"QueueHide",1);
    Check((int)KitGet(KitHideQueue(engine),"PendingHead")==1&&KitPendingCount(engine)==1,"transition starts with an actual pending hide");
    writes=(long)KitGetAny(engine,"StateWrites");int owned=Owned();KitSet(KitOptic(engine),"_opticFrame",Time.frameCount);KitCall(KitOptic(engine),"ObserveOpticLive");
    Check((bool)KitGet(KitOptic(engine),"_opticLive")&&(bool)KitGet(KitOptic(engine),"_wasOpticLive")&&(int)KitGet(KitHideQueue(engine),"PendingHead")==-1&&(int)KitGet(KitHideQueue(engine),"PendingTail")==-1&&KitPendingCount(engine)==0&&!KitPending(engine,1),"optic rising edge clears pending hide queue");
    Check(Owned()==owned&&renderers[0].forceRenderingOff&&(long)KitGetAny(engine,"StateWrites")==writes,"optic transition preserves owned renderer and native state writes");
    KitCall(KitScheduler(engine),"QueueHide",1);KitCall(KitOptic(engine),"ObserveOpticLive");
    Check((int)KitGet(KitHideQueue(engine),"PendingHead")==1&&KitPendingCount(engine)==1&&KitPending(engine,1),"continued optic liveness does not clear pending hides again");
    Check(Owned()==owned&&(long)KitGetAny(engine,"StateWrites")==writes,"repeated optic observation never restores ownership");
    KitSet(KitOptic(engine),"_opticFrame",-1);KitCall(KitOptic(engine),"ObserveOpticLive");
    Check(!(bool)KitGet(KitOptic(engine),"_opticLive")&&(int)KitGet(KitHideQueue(engine),"PendingHead")==-1&&Owned()==owned&&(long)KitGetAny(engine,"StateWrites")==writes,"optic falling edge clears pending hides without restoring ownership");
    for(int sample=0;sample<confirmationSamples*2;sample++)Consume(1u|1u<<8);
    Check(!KitOwned(engine,1)&&(bool)KitGet(KitConsumer(engine),"_holdNewOcclusion"),"exit window keeps FPS-only packets reveal-only while the weapon lowers");
    KitSet(KitOptic(engine),"_opticExitHoldUntil",-1f);for(int sample=0;sample<confirmationSamples*2;sample++)Consume(1u|1u<<8);
    Check(KitOwned(engine,1),"after the exit window FPS-only packets hide normally");
    string result="OPTIC_CAMERA_CPU_PASS checks="+checks+"; unsupported optic legacy restoration, live unmerged reveal-only consumption, merged/inactive confirmation, merged ring 3/34 owned hold and waiting/pending cancellation, merged optic-visible 0/24 immediate restoration, rising-edge-only pending-hide clear without owned restoration. CPU-only; no rendering, shader dispatch or GPU/client-performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/optic-camera-cpu.txt",result);return result;
}
finally{KitRestoreAll(engine);foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);Object.DestroyImmediate(cameraObject);}
