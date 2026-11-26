// CPU-only state/retirement checks. No rendering or GPU commands.
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
bool Frozen(object engine)=>(bool)KitGet(engine,"Frozen");
int checks=0;void Check(bool okay,string message){checks++;if(!okay)throw new Exception("Freeze fixture: "+message);}
// Entries not overridden take their real defaults; this fixture formerly bound only the shadow setting, so keep hidden LOD groups off.
var settings=KitSettings(assembly,("PreservedShadowRadius",1e9f),("DisableHiddenLodGroups",false));
var host=KitHost(assembly,null,0);var engine=KitEngine(assembly,3,settings,host,null);
// The kit initializes the full registry; restore the minimal state this fixture always ran with.
KitSet(engine,"_pc",null);KitSet(KitFollowLanes(engine),"_gate",null);KitSet(KitPipeline(engine),"_mask",0);KitSet(KitRegistry(engine),"_open",false);
var slots=(Array)KitGet(KitPipeline(engine),"_slots");
var source=KitNewQuerySlot(engine);KitSet(source,"frame",Time.frameCount);KitSet(source,"token",123);KitSet(source,"generation",1);KitSet(source,"ready",true);slots.SetValue(source,0);
var pending=KitNewQuerySlot(engine);KitSet(pending,"generation",1);KitSet(pending,"busy",true);slots.SetValue(pending,1);
var go=new GameObject("FuckThisCulling freeze fixture renderer");var renderer=go.AddComponent<MeshRenderer>();renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
KitInjectEntry(engine,renderer,1);
var cameraObject=new GameObject("FuckThisCulling freeze fixture camera");var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;KitSet(engine,"_camera",camera);
var otherObject=new GameObject("FuckThisCulling freeze other camera");var other=otherObject.AddComponent<Camera>();other.enabled=false;
void Apply(){KitHide(engine,0);KitSet(engine,"_retained",source);KitSet(KitConsumer(engine),"_applied",true);}
try
{
    KitCall(engine,"ToggleFreeze");Check(!Frozen(engine),"refuse before applied result");
    Apply();long writes=KitStat(KitOwner(engine,"StateWrites"),"StateWrites");KitCall(engine,"ToggleFreeze");
    Check(Frozen(engine),"freeze entered");Check((int)KitGet(engine,"FrozenToken")==123,"source query captured");
    Check(KitOwned(engine,0)&&renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"suppression held");Check(KitStat(KitOwner(engine,"StateWrites"),"StateWrites")==writes,"no freeze rewrite");
    Check(!(bool)KitGet(source,"ready")&&KitGet(engine,"_retained")==null,"ready results discarded");Check((bool)KitGet(pending,"busy"),"pending slot retained");
    camera.transform.position=new Vector3(100,0,0);camera.transform.rotation=Quaternion.Euler(0,180,0);
    KitCall(engine,"PreCull",camera);KitCall(engine,"PreCull",other);KitCall(engine,"PreRender",camera);KitCall(engine,"PostRender",camera);
    Check(KitStat(KitPipeline(engine),"Submitted")==0&&KitStat(KitOwner(engine,"Accepted"),"Accepted")==0&&KitStat(KitOwner(engine,"Rejected"),"Rejected")==0,"no queries, consume or stale checks");
    Check(KitStat(KitOwner(engine,"OtherRestorations"),"OtherRestorations")==0&&KitOwned(engine,0),"no thaw for another camera");Check(KitStat(KitOwner(engine,"StateWrites"),"StateWrites")==writes,"pose changes preserve flags");
    Check(KitTimingMs(engine,"HiZMs")==0,"frozen GPU work inactive");
    KitReadback(engine,pending,new UnityEngine.Rendering.AsyncGPUReadbackRequest());
    Check(!(bool)KitGet(pending,"busy")&&!(bool)KitGet(pending,"ready"),"late callback retired without publication");Check(KitStat(KitPipeline(engine),"ReadbackErrors")==0,"discarded callback is not inspected");
    KitCall(engine,"ToggleFreeze");Check(!Frozen(engine)&&KitOwned(engine,0),"resume retains visibility until a fresh result");Check(renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"resume does not rewrite held shadow mode");
    Check(KitGet(engine,"_retained")==null&&(int)KitGet(KitConsumer(engine),"_lastConsumed")==-1,"fresh result required");
    KitSet(pending,"busy",true);KitReadback(engine,pending,new UnityEngine.Rendering.AsyncGPUReadbackRequest());Check(!(bool)KitGet(pending,"ready")&&KitStat(KitPipeline(engine),"ReadbackErrors")==0,"pre-freeze callback ignored after resume");
    Apply();KitCall(engine,"ToggleFreeze");KitRestoreAll(engine);Check(!Frozen(engine)&&!KitOwned(engine,0),"full restore exits freeze");
    Apply();KitCall(engine,"ToggleFreeze");KitDispose(engine);Check(!Frozen(engine)&&!KitOwned(engine,0),"teardown exits freeze");Check(renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On&&!renderer.forceRenderingOff,"teardown preserves flags");
    var result="FREEZE_FIXTURE_PASS checks="+checks+"; held flags across motion/cameras, no reevaluation, late callback retirement, fresh resume and full teardown restoration. CPU-only; live hotkey untested.";
    System.IO.File.WriteAllText("@@OUT@@/freeze-fixture-"+assembly.GetName().Version.ToString(3)+".txt",result);return result;
}
finally{KitRestoreAll(engine);Object.DestroyImmediate(go);Object.DestroyImmediate(cameraObject);Object.DestroyImmediate(otherObject);}
