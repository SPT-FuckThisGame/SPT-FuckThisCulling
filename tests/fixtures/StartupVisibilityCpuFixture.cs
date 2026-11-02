// Paused, CPU-only Unity renderer ownership checks. No render/dispatch/scene stepping.
// Injects the post-drain PC snapshot; worker draining remains a separate gate contract.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var gt=a.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
var layout=Activator.CreateInstance(a.GetType("FuckThisCulling.PerfectCulling.PcLayout",true),true);
var worker=((FieldInfo)KitGet(layout,"Threads")).DeclaringType;
var switcher=((FieldInfo)KitGet(layout,"SwitcherRenderers")).DeclaringType;
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Startup visibility fixture: "+why);}
var objects=new List<GameObject>();var gates=new List<object>();var engines=new List<object>();
MeshRenderer Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go.GetComponent<MeshRenderer>();}
object Gate()
{
    var gate=Activator.CreateInstance(gt,true);gates.Add(gate);
    var snapshot=KitNew(gate,"Snapshot");
    KitSet(snapshot,"WorkerDisabled",KitStatic(worker,"disableWorkThread"));KitSet(snapshot,"SwitchersAllowed",KitStatic(switcher,"AllowRuntimeUpdate"));KitSet(gate,"_snapshot",snapshot);return gate;
}
void SaveHidden(object gate,MeshRenderer r,bool enabled,bool forced)
{
    r.enabled=enabled;r.forceRenderingOff=forced;
    var saved=KitNew(gate,"Flags");KitSet(saved,"Enabled",enabled);KitSet(saved,"Forced",forced);
    ((System.Collections.IDictionary)KitGet(KitGet(gate,"_snapshot"),"Renderers")).Add(r,saved);
    ((HashSet<Renderer>)KitGet(gate,"_startupHidden")).Add(r);
}
object Engine(object gate,bool shadows)
{
    // Entries not overridden take their real defaults; this fixture formerly bound only KeepShadows, so keep hidden LOD groups off.
    var settings=KitSettings(a,("KeepShadows",shadows),("DisableHiddenLodGroups",false));
    var engine=KitEngine(a,3,settings,KitHost(a,null,0),gate);engines.Add(engine);
    // The kit initializes the full registry; restore the minimal uninitialized state this fixture always ran with.
    KitSet(engine,"_slots",null);KitSet(engine,"_mask",0);KitSet(engine,"_generation",0);KitSet(engine,"_registryReady",false);return engine;
}
object Entry(object engine,MeshRenderer r,bool valid=true)
{
    int slot=KitInjectEntry(engine,r,0);var e=KitEntry(engine,slot);KitSet(e,"startupCandidate",true);
    if(!valid){var box=KitNew(engine,"Box");KitSet(box,"valid",0u);((Array)KitGet(engine,"_boxes")).SetValue(box,slot);}
    return e;
}
try
{
    foreach(bool preserve in new[]{false,true})foreach(int native in new[]{1,2,3})foreach(bool shadowOff in new[]{false,true})
    {
        var gate=Gate();var r=Cube("HiZ startup inherited "+preserve+"/"+native+"/"+shadowOff);
        bool enabled=(native&1)==0,forced=(native&2)!=0;
        var shadow=shadowOff?UnityEngine.Rendering.ShadowCastingMode.Off:UnityEngine.Rendering.ShadowCastingMode.On;r.shadowCastingMode=shadow;
        SaveHidden(gate,r,enabled,forced);var engine=Engine(gate,preserve);var e=Entry(engine,r);
        Check((bool)KitCall(gate,"HasStartupHidden",r),"gate tracks hidden candidate");KitCall(engine,"SeedStartupVisibility",0);
        Check((bool)KitGet(e,"owned")&&KitOwnedCount(engine)==1&&KitSuppressed(engine)[0]==1,"seed takes normal ownership/counts");
        Check(!(bool)KitCall(gate,"HasStartupHidden",r)&&!(bool)KitCall(gate,"ClaimStartupHidden",r),"claim is unique and pending set drained");
        if(preserve&&!shadowOff)Check(r.enabled&&!r.forceRenderingOff&&r.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"shadow preservation safely replaces native hide");
        else Check(r.enabled==enabled&&r.forceRenderingOff==forced&&r.shadowCastingMode==shadow,"native colour-hidden flags retained without shadows");
        long writes=KitStat(engine,"StateWrites");KitCall(engine,"SeedStartupVisibility",0);
        Check(KitStat(engine,"StateWrites")==writes&&KitOwnedCount(engine)==1,"duplicate seed causes no writes/count changes");
        KitCall(gate,"RestoreUnclaimedStartupVisibility");
        Check((bool)KitGet(e,"owned"),"unclaimed cleanup leaves claimed ownership intact");
        KitRestore(engine,0);
        Check(r.enabled&&!r.forceRenderingOff&&r.shadowCastingMode==shadow,"HiZ reveal restores visible baseline and shadow mode");
        Check(!(bool)KitGet(e,"owned")&&KitOwnedCount(engine)==0&&KitSuppressed(engine)[0]==0,"reveal releases ownership/counts");
        writes=KitStat(engine,"StateWrites");KitRestore(engine,0);Check(KitStat(engine,"StateWrites")==writes,"duplicate restore is a no-op");
        KitCall(gate,"Restore");Check(r.enabled==enabled&&r.forceRenderingOff==forced&&r.shadowCastingMode==shadow,"mode A restores exact saved native flags");
    }
    {
        var gate=Gate();var unsupported=Cube("HiZ unsupported startup");SaveHidden(gate,unsupported,false,true);
        var engine=Engine(gate,false);var e=Entry(engine,unsupported,false);KitCall(engine,"SeedStartupVisibility",0);
        Check(!(bool)KitGet(e,"owned")&&(bool)KitCall(gate,"HasStartupHidden",unsupported)&&!(bool)KitGet(e,"startupCandidate"),"invalid box cannot claim hidden geometry or retain a native-flag bypass");
        KitCall(gate,"RestoreUnclaimedStartupVisibility");
        Check(unsupported.enabled&&!unsupported.forceRenderingOff&&!(bool)KitCall(gate,"HasStartupHidden",unsupported),"unsupported pending geometry becomes visible");
        KitCall(gate,"Restore");Check(!unsupported.enabled&&unsupported.forceRenderingOff,"unsupported original flags remain recoverable for A");
    }
    {
        var gate=Gate();var r=Cube("HiZ external startup owner");SaveHidden(gate,r,false,true);var engine=Engine(gate,false);var e=Entry(engine,r);KitCall(engine,"SeedStartupVisibility",0);
        r.enabled=true;r.forceRenderingOff=false;long writes=KitStat(engine,"StateWrites");KitRestore(engine,0);
        Check(KitStat(engine,"StateWrites")==writes,"externally changed native flags are relinquished without writes");KitCall(gate,"Restore");
    }
    {
        var gate=Gate();var r=Cube("HiZ unclaimed pending restore");SaveHidden(gate,r,false,true);KitCall(gate,"Restore");
        Check(!(bool)KitCall(gate,"HasStartupHidden",r)&&!r.enabled&&r.forceRenderingOff,"gate restore clears pending ownership without making colour visible");
    }
    string result="STARTUP_VISIBILITY_CPU_PASS checks="+checks+"; actual renderer flags, valid-box claims, duplicate claims, shadow preservation, visible baseline, exact native restore, unsupported cleanup, external ownership. Injected post-drain snapshot; no worker-drain/live visual/performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/startup-visibility-cpu.txt",result);return result;
}
finally
{
    foreach(var engine in engines){var list=(System.Collections.IList)KitGet(engine,"_entries");if(list.Count>0)KitRestore(engine,0);}
    foreach(var gate in gates)KitCall(gate,"Restore");
    foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);
}
