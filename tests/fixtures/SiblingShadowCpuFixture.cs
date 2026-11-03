// Paused CPU fixture: actual Walk/collector, registry Attach/Detach and real MeshRenderer native flags.
// Uses a temporary saved /Locations/ scene; no PC worker discovery, GPU dispatch or live raid.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Sibling shadow fixture: "+why);}
var objects=new List<GameObject>();var engines=new List<object>();
var previousScene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
var scene=default(UnityEngine.SceneManagement.Scene);
string assetRoot="Assets/FuckThisCullingSiblingFixture_"+Guid.NewGuid().ToString("N");
GameObject Node(string name,Transform parent=null)
{
    var go=new GameObject("HiZ sibling fixture "+name);objects.Add(go);UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go,scene);
    go.transform.position=new Vector3(30000,10000,0);if(parent!=null)go.transform.SetParent(parent,true);return go;
}
MeshRenderer Cube(string name,Transform parent,bool proxy=false)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(go);go.name="HiZ sibling fixture "+name;
    UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go,scene);go.transform.position=new Vector3(30000,10000,0);if(parent!=null)go.transform.SetParent(parent,true);
    var r=go.GetComponent<MeshRenderer>();r.shadowCastingMode=proxy?UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly:UnityEngine.Rendering.ShadowCastingMode.On;return r;
}
object Engine(bool preserve,float threshold,int mask=-1)
{
    // The kit binds real settings; DisableHiddenLodGroups is pinned off because this fixture formerly left it unbound (engine fallback false).
    var settings=KitSettings(assembly,("KeepShadows",preserve),("PreservedShadowMinDiameter",threshold),("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("BoundsScale",1.05f),("BoundsPadding",.75f),("DisableHiddenLodGroups",false));
    var engine=KitEngine(assembly,64,settings,KitHost(assembly,null,"D"),null);engines.Add(engine);KitSet(KitPipeline(engine),"_mask",mask);return engine;
}
void Walk(object engine,GameObject node)=>KitCallAny(engine,"Walk",node.transform,false);
int Index(object engine,MeshRenderer r)
{
    int slot=KitSlotOf(engine,r);if(slot<0)throw new KeyNotFoundException("Sibling shadow fixture: renderer not registered "+r.name);return slot;
}
object Group(object engine,Transform parent)=>((System.Collections.IDictionary)KitGet(KitShadows(engine),"_siblingGroups"))[parent];
bool Drawn(MeshRenderer r)=>r.enabled&&!r.forceRenderingOff;
// Suppressed by FTC via enabled=false (renderer leaves Unity's scene): no forceRenderingOff write.
bool Off(MeshRenderer r)=>!r.enabled&&!r.forceRenderingOff;
// Suppressed via the forceRenderingOff fallback (external enabled writer or no gate).
bool Forced(MeshRenderer r)=>r.enabled&&r.forceRenderingOff;
object SiblingState(object engine,MeshRenderer r)=>((System.Collections.IDictionary)KitGet(KitShadows(engine),"_siblingProxies"))[r];
bool OwnedOff(object state)=>(bool)KitGet(state,"disabledByUs");
// Empties only the ledger's owned set (flags and counters stay), as clearing the old _owned list did. No engine method produces that state, so it goes through the ledger writer private to RendererSuppression.
void ClearOwnedSet(object engine)
{
    var writer=KitLedgerWriter(engine);var ledger=KitLedger(engine);var slots=new List<int>();
    for(int position=0;position<KitOwnedCount(engine);position++)slots.Add((int)KitCall(ledger,"OwnedAt",position));
    foreach(int slot in slots)KitCall(writer,"RemoveOwned",slot);
}
void Counts(object group,int linked,int visible,int preserved,string label)
{
    Check((int)KitGet(group,"linked")==linked&&(int)KitGet(group,"visible")==visible&&(int)KitGet(group,"preservedSizes")==preserved,label+" linked/visible/preservedSizes");
}
void Totals(object engine,int groups,int proxies,int suppressed,string label)
{
    Check((int)KitGet(KitShadows(engine),"SiblingShadowGroups")==groups&&(int)KitGet(KitShadows(engine),"SiblingShadowProxies")==proxies&&KitStat(KitShadows(engine),"SiblingShadowSuppressed")==suppressed,label+" group/proxy/suppressed totals");
}
void Repeat(object engine,string method,int index,string label)
{
    long writes=KitStat(KitShadows(engine),"ShadowLodWrites"),all=KitStat(KitOwner(engine,"StateWrites"),"StateWrites");
    // Hide/Restore live on RendererSuppression and Retire on SlotLifecycle behind the kit primitives; every other method is still an engine method.
    if(method=="Hide")KitHide(engine,index);else if(method=="Restore")KitRestore(engine,index);else if(method=="Retire")KitRetire(engine,index);else KitCallAny(engine,method,index);
    Check(KitStat(KitShadows(engine),"ShadowLodWrites")==writes&&KitStat(KitOwner(engine,"StateWrites"),"StateWrites")==all,label+" duplicate has zero writes");
}
try
{
    scene=UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Additive);
    System.IO.Directory.CreateDirectory(assetRoot+"/Locations");
    Check(UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene,assetRoot+"/Locations/Fixture.unity"),"temporary Locations scene saved");
    Check(scene.path.Replace('\\','/').Contains("/Locations/"),"real scene path passes production location filter");
    {
        var engine=Engine(false,0,1<<0);KitCall(KitRegistry(engine),"ReserveLayers",1<<2);var parent=Node("discovery");
        var eligible=Cube("eligible",parent.transform,true);
        var owned=Cube("PC owned",parent.transform,true);var proxy=Cube("PC proxy",parent.transform,true);var lod=Cube("PC shadow LOD",parent.transform,true);
        var gate=KitGate(engine);((HashSet<Renderer>)KitGet(gate,"Owned")).Add(owned);((HashSet<Renderer>)KitGet(gate,"Proxies")).Add(proxy);((HashSet<Renderer>)KitGet(gate,"ShadowLods")).Add(lod);
        var disabled=Cube("disabled",parent.transform,true);disabled.enabled=false;
        var inactive=Cube("inactive",parent.transform,true);inactive.gameObject.SetActive(false);
        var forced=Cube("inherited forced",parent.transform,true);forced.forceRenderingOff=true;
        var wrong=Cube("wrong layer",parent.transform,true);wrong.gameObject.layer=1;
        var reserved=Cube("reserved layer",parent.transform,true);reserved.gameObject.layer=2;
        var noMesh=Cube("missing mesh",parent.transform,true);noMesh.GetComponent<MeshFilter>().sharedMesh=null;
        var noMaterials=Cube("missing materials",parent.transform,true);noMaterials.sharedMaterials=new Material[0];
        var nullMaterial=Cube("null material",parent.transform,true);nullMaterial.sharedMaterials=new Material[]{null};
        var player=Node("inactive player",parent.transform);player.SetActive(false);player.AddComponent<EFT.Player>();var playerProxy=Cube("player subtree",player.transform,true);
        var inheritedBlocked=Cube("active inherited player-block flag",null,true);KitCallAny(engine,"Walk",inheritedBlocked.transform,true);
        var wrongScene=Cube("wrong scene",null,true);UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(wrongScene.gameObject,previousScene);
        Walk(engine,wrongScene.gameObject);Walk(engine,parent);Walk(engine,parent);
        var adopted=(System.Collections.IDictionary)KitGet(KitShadows(engine),"_siblingProxies");
        Check(adopted.Count==1&&adopted.Contains(eligible),"real Walk adopts only eligible standalone proxy once");
        foreach(var rejected in new[]{owned,proxy,lod,disabled,inactive,forced,wrong,reserved,noMesh,noMaterials,nullMaterial,playerProxy,inheritedBlocked,wrongScene})
            Check(!adopted.Contains(rejected),"real Walk rejects "+rejected.name);
        KitCallAny(engine,"InitializeShadowLods");Totals(engine,1,1,0,"discovery");Counts(Group(engine,parent.transform),0,0,0,"unlinked discovery");
        Check(KitStat(KitShadows(engine),"ShadowLodWrites")==0&&Drawn(eligible),"unlinked group never written");
        var late=Cube("post-initialization proxy",parent.transform,true);Walk(engine,late.gameObject);
        Check(adopted.Count==1&&!adopted.Contains(late),"later Walk cannot adopt a new proxy");
        KitRestoreAll(engine);Check(!disabled.enabled&&!inactive.gameObject.activeSelf&&forced.forceRenderingOff,"discovery and teardown preserve inherited native flags");
    }
    // Default policy preserves every proxy, including multiple same-parent proxies.
    {
        var engine=Engine(true,0);var parent=Node("default");var a=Cube("default A",parent.transform);var b=Cube("default B",parent.transform);
        var p=Cube("default proxy A",parent.transform,true);var q=Cube("default proxy B",parent.transform,true);
        Walk(engine,parent);KitCallAny(engine,"InitializeShadowLods");int ai=Index(engine,a),bi=Index(engine,b);var group=Group(engine,parent.transform);
        Counts(group,2,2,2,"default initial");Totals(engine,1,2,0,"default initial");
        for(int iteration=0;iteration<3;iteration++)
        {
            KitHide(engine,ai);KitHide(engine,bi);Counts(group,2,0,2,"default all hidden");
            Check(Drawn(p)&&Drawn(q)&&KitStat(KitShadows(engine),"ShadowLodWrites")==0,"default all-hidden zero sibling writes");Repeat(engine,"Hide",bi,"default hide");
            KitRestore(engine,ai);KitRestoreAll(engine);Counts(group,2,2,2,"default restored");
            Check(Drawn(p)&&Drawn(q)&&KitStat(KitShadows(engine),"ShadowLodWrites")==0,"default restore zero sibling writes");Repeat(engine,"Restore",ai,"default restore");
        }
    }
    // Exercise both policy opt-ins with independent parents, an unlinked group and replacement/reparent paths.
    foreach(bool preserve in new[]{false,true})
    {
        var engine=Engine(preserve,preserve?10f:0f);var pa=Node("policy A "+preserve);var pb=Node("policy B "+preserve);var pu=Node("unlinked "+preserve);
        var a=Cube("linked A",pa.transform);var b=Cube("linked B",pa.transform);var c=Cube("independent C",pb.transform);
        var p=Cube("proxy A",pa.transform,true);var q=Cube("second proxy A",pa.transform,true);var r=Cube("proxy B",pb.transform,true);var u=Cube("unlinked proxy",pu.transform,true);
        Walk(engine,pa);Walk(engine,pb);Walk(engine,pu);KitCallAny(engine,"InitializeShadowLods");
        int ai=Index(engine,a),bi=Index(engine,b),ci=Index(engine,c);var ga=Group(engine,pa.transform);var gb=Group(engine,pb.transform);var gu=Group(engine,pu.transform);int size=preserve?0:1;
        Counts(ga,2,2,2*size,"policy initial A");Counts(gb,1,1,size,"policy initial B");Counts(gu,0,0,0,"policy unlinked");Totals(engine,3,4,0,"policy initial");
        KitHide(engine,ai);Check(Drawn(p)&&Drawn(q)&&Drawn(r)&&Drawn(u)&&KitStat(KitShadows(engine),"ShadowLodWrites")==0,"one hidden link cannot suppress siblings");Repeat(engine,"Hide",ai,"partial hide");
        KitHide(engine,bi);Check(Off(p)&&Off(q)&&Drawn(r)&&Drawn(u),"all same-parent hidden suppress only their two proxies via enabled=false without forceRenderingOff");Totals(engine,3,4,2,"all A hidden");Repeat(engine,"Hide",bi,"all hidden");
        KitHide(engine,ci);Check(Off(r)&&Drawn(u),"different parent independently suppresses via enabled=false");Totals(engine,3,4,3,"both parents hidden");
        KitRestore(engine,ai);Check(Drawn(p)&&Drawn(q)&&Off(r)&&Drawn(u),"any restored link re-enables only same-parent proxies");Counts(ga,2,1,2*size,"A revealed");Repeat(engine,"Restore",ai,"partial restore");
        KitHide(engine,ai);long writes=KitStat(KitShadows(engine),"ShadowLodWrites");int retiredIncarnation=KitIncarnation(engine,ai);KitRetire(engine,ai);
        Counts(ga,1,0,size,"retired hidden A");Check(KitRetired(engine,ai)&&(int)KitCall(KitShadows(engine),"GroupCount",ai)==0&&Drawn(a)&&Off(p)&&Off(q),"retirement detaches exact link and restores detail without phantom visibility");
        Check(KitStat(KitShadows(engine),"ShadowLodWrites")==writes+4,"retirement restore/detach writes exactly twice per proxy");Repeat(engine,"Retire",ai,"retire");Totals(engine,3,4,3,"retired totals");
        Walk(engine,a.gameObject);int replacement=Index(engine,a);Check(replacement==ai&&KitIncarnation(engine,ai)!=retiredIncarnation,"actual AddCandidate replaces retired slot");Counts(ga,2,1,2*size,"re-registered A");
        Check(Drawn(p)&&Drawn(q)&&Off(r),"visible replacement reveals its parent only");writes=KitStat(KitShadows(engine),"ShadowLodWrites");Walk(engine,a.gameObject);Counts(ga,2,1,2*size,"duplicate registration");Check(KitStat(KitShadows(engine),"ShadowLodWrites")==writes,"duplicate AddCandidate has no proxy writes");
        KitHide(engine,ai);a.transform.SetParent(pb.transform,true);KitCall(KitLifecycle(engine),"BeginCoveragePass");KitCall(KitLifecycle(engine),"RefreshDynamicEntryCore",ai,false,false);
        Counts(ga,1,0,size,"reparent old group");Counts(gb,2,1,2*size,"reparent new group");
        Check(KitCall(KitRegistry(engine),"Parent",ai)==pb.transform&&Off(p)&&Off(q)&&Drawn(r)&&Drawn(a),"actual refresh Detach/Attach migrates hidden renderer and reveals new parent");Totals(engine,3,4,2,"reparent totals");
        KitCall(KitLifecycle(engine),"BeginCoveragePass");writes=KitStat(KitShadows(engine),"ShadowLodWrites");KitCall(KitLifecycle(engine),"RefreshDynamicEntryCore",ai,false,false);Counts(gb,2,1,2*size,"duplicate refresh");Check(KitStat(KitShadows(engine),"ShadowLodWrites")==writes,"unchanged refresh no proxy write");
        KitHide(engine,ai);Totals(engine,3,4,3,"all hidden after migration");
        // RestoreAll exactly restores every proxy FTC disabled; a drawn proxy disabled by someone else is never touched.
        u.enabled=false;KitRestoreAll(engine);Totals(engine,3,4,0,"RestoreAll");
        Check(Drawn(p)&&Drawn(q)&&Drawn(r)&&!u.forceRenderingOff&&!u.enabled,"RestoreAll restores enabled=true/force=false on every suppressed proxy but never enables an externally disabled drawn proxy");
        Counts(ga,1,1,size,"restored old group");Counts(gb,2,2,2*size,"restored new group");
        writes=KitStat(KitShadows(engine),"ShadowLodWrites");KitRestoreAll(engine);Check(KitStat(KitShadows(engine),"ShadowLodWrites")==writes&&!u.enabled,"duplicate RestoreAll zero writes and external disable preserved");
        // Explicit teardown fallback also covers suppression surviving a partial initialization.
        KitCall(KitShadows(engine),"SetGroupSuppressed",ga,true);Check(Off(p)&&Off(q),"disabled group suppression before teardown fallback");
        ClearOwnedSet(engine);KitRestoreAll(engine);Check(Drawn(p)&&Drawn(q)&&!u.enabled,"RestoreAll explicit fallback re-enables residual disabled proxies without touching external disable");Totals(engine,3,4,0,"fallback restored");
    }
    {
        var engine=Engine(false,0);var parent=Node("destroyed");var a=Cube("destroyed detail",parent.transform);var p=Cube("destroyed proxy",parent.transform,true);
        Walk(engine,parent);KitCallAny(engine,"InitializeShadowLods");int ai=Index(engine,a);Object.DestroyImmediate(p.gameObject);
        long writes=KitStat(KitShadows(engine),"ShadowLodWrites");KitHide(engine,ai);Repeat(engine,"Hide",ai,"destroyed hide");KitRestoreAll(engine);KitRestoreAll(engine);
        Check(KitStat(KitShadows(engine),"ShadowLodWrites")==writes,"destroyed proxy hide/restore/teardown never throws or writes");Totals(engine,1,1,0,"destroyed restored");
    }
    // A sibling proxy destroyed after the Walk adopted it and before shadow preparation is skipped (pre-fix: MissingReferenceException on its transform); the survivor still forms the group.
    {
        var engine=Engine(false,0);var parent=Node("destroyed sibling");var survivor=Cube("surviving sibling proxy",parent.transform,true);var doomed=Cube("doomed sibling proxy",parent.transform,true);
        Walk(engine,parent);var adopted=(System.Collections.IDictionary)KitGet(KitShadows(engine),"_siblingProxies");
        Check(adopted.Count==2&&adopted.Contains(survivor)&&adopted.Contains(doomed),"destroyed sibling: real Walk adopts both standalone proxies under one parent");
        // The destroyed GameObject leaves the cleanup list: the adopted map keeps its dead key, nothing else may touch it.
        objects.Remove(doomed.gameObject);Object.DestroyImmediate(doomed.gameObject);Check(doomed==null&&survivor!=null,"destroyed sibling: only the doomed proxy is destroyed");
        Exception failure=null;try{KitCallAny(engine,"InitializeShadowLods");}catch(Exception thrown){failure=thrown;}
        Check(failure==null,"destroyed sibling: InitializeShadowLods skips the destroyed proxy without throwing ("+failure+")");
        var group=Group(engine,parent.transform);var members=(Array)KitGet(group,"shadows");
        Check(members.Length==1&&ReferenceEquals(KitGet(members.GetValue(0),"renderer"),survivor),"destroyed sibling: surviving proxy is the parent's sibling group's only shadow member");
        Totals(engine,1,2,0,"destroyed sibling initialized");Counts(group,0,0,0,"destroyed sibling group");
        KitRestoreAll(engine);Check(Drawn(survivor)&&KitStat(KitShadows(engine),"SiblingShadowSuppressed")==0,"destroyed sibling: RestoreAll leaves the surviving proxy drawn");
    }
    // Sibling suppression uses enabled=false (not forceRenderingOff); drawing re-enables; disabledByUs tracks ownership.
    {
        var engine=Engine(false,0);var parent=Node("disable");var a=Cube("disable detail",parent.transform);var p=Cube("disable proxy",parent.transform,true);
        Walk(engine,parent);KitCallAny(engine,"InitializeShadowLods");int ai=Index(engine,a);var state=SiblingState(engine,p);
        Check(Drawn(p)&&!OwnedOff(state)&&KitStat(KitShadows(engine),"ShadowLodWrites")==0,"disable: initial proxy drawn, not owned, no writes");
        KitHide(engine,ai);Check(Off(p)&&OwnedOff(state)&&KitStat(KitShadows(engine),"SiblingShadowSuppressed")==1,"disable: suppressed sibling ends enabled=false, forceRenderingOff=false and records disabledByUs");
        Repeat(engine,"Hide",ai,"disable hide");
        KitRestore(engine,ai);Check(Drawn(p)&&!OwnedOff(state)&&KitStat(KitShadows(engine),"SiblingShadowSuppressed")==0,"disable: drawing again re-enables the sibling and clears disabledByUs");Repeat(engine,"Restore",ai,"disable restore");
        KitHide(engine,ai);Check(Off(p)&&OwnedOff(state),"disable: re-suppression disables again");
        KitRestoreAll(engine);Check(Drawn(p)&&!OwnedOff(state)&&KitStat(KitShadows(engine),"SiblingShadowSuppressed")==0,"disable: RestoreAll restores enabled=true and force=false");
        long writes=KitStat(KitShadows(engine),"ShadowLodWrites");KitRestoreAll(engine);Check(KitStat(KitShadows(engine),"ShadowLodWrites")==writes&&Drawn(p),"disable: duplicate RestoreAll has zero writes");
        // Explicit sibling-only restoration (partial initialization/failure path) exactly re-enables a disabled proxy.
        KitHide(engine,ai);Check(Off(p),"disable: suppressed before explicit sibling restore");
        ClearOwnedSet(engine);KitCall(KitShadows(engine),"RestoreSiblings");Check(Drawn(p)&&!OwnedOff(state),"disable: RestoreSiblingShadowProxies restores enabled=true exactly");
    }
    // A sibling with a known external enabled writer keeps the forceRenderingOff path; its neighbour still disables.
    {
        var engine=Engine(false,0);var parent=Node("external writer");var a=Cube("external detail",parent.transform);
        var guarded=Cube("external guarded proxy",parent.transform,true);var free=Cube("external free proxy",parent.transform,true);
        ((HashSet<Renderer>)KitGet(KitGate(engine),"_externalEnabledWriters")).Add(guarded);
        Walk(engine,parent);KitCallAny(engine,"InitializeShadowLods");int ai=Index(engine,a);var gs=SiblingState(engine,guarded);var fs=SiblingState(engine,free);
        KitHide(engine,ai);Check(Forced(guarded)&&!OwnedOff(gs),"external writer: sibling keeps forceRenderingOff with enabled=true and no disabledByUs");
        Check(Off(free)&&OwnedOff(fs),"external writer: neighbour without writer disables via enabled=false");Repeat(engine,"Hide",ai,"external writer hide");
        KitRestore(engine,ai);Check(Drawn(guarded)&&Drawn(free)&&!OwnedOff(gs)&&!OwnedOff(fs),"external writer: draw clears force path and re-enables disabled neighbour");
        KitHide(engine,ai);KitRestoreAll(engine);Check(Drawn(guarded)&&Drawn(free)&&KitStat(KitShadows(engine),"SiblingShadowSuppressed")==0,"external writer: RestoreAll restores both exactly");
    }
    // Without a gate the contract falls back to forceRenderingOff and never disables.
    {
        var engine=Engine(false,0);var gate=KitGate(engine);var parent=Node("no gate");var p=Cube("no gate proxy",parent.transform,true);
        // The gate lives in three owners now (engine, shadow policy, disabled-LOD membership); "no gate" clears all of them.
        var shadows=KitShadows(engine);var lods=KitLodMembership(engine);
        try
        {
            KitSet(engine,"_pc",null);KitSet(shadows,"_gate",null);KitSet(lods,"_pc",null);
            var state=Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.ShadowLodState",true),true);KitSet(state,"renderer",p);KitSet(state,"sibling",true);KitSet(state,"suppressed",true);
            KitCall(shadows,"WriteShadowLod",state);Check(Forced(p)&&!OwnedOff(state),"no gate: suppression keeps forceRenderingOff, enabled stays true, never disabledByUs");
            KitSet(state,"suppressed",false);KitCall(shadows,"WriteShadowLod",state);Check(Drawn(p)&&!OwnedOff(state),"no gate: draw clears forceRenderingOff");
        }
        finally{KitSet(engine,"_pc",gate);KitSet(shadows,"_gate",gate);KitSet(lods,"_pc",gate);}
    }
    // External re-enable while suppressed is relinquished, and rebuild finalization never strands a disabled-by-us sibling.
    {
        var engine=Engine(false,0);var parent=Node("relinquish");var a=Cube("relinquish detail",parent.transform);
        var p=Cube("relinquish proxy",parent.transform,true);var q=Cube("relinquish second proxy",parent.transform,true);
        Walk(engine,parent);KitCallAny(engine,"InitializeShadowLods");int ai=Index(engine,a);var ps=SiblingState(engine,p);var qs=SiblingState(engine,q);
        KitHide(engine,ai);Check(Off(p)&&Off(q)&&OwnedOff(ps)&&OwnedOff(qs),"relinquish: both proxies disabled by us");
        KitCallAny(engine,"ShadowFinalize");
        Check(ReferenceEquals(KitGet(ps,"renderer"),p)&&ReferenceEquals(KitGet(qs,"renderer"),q)&&Off(p)&&Off(q)&&OwnedOff(ps)&&OwnedOff(qs),"relinquish: finalization never classifies a sibling disabled by us as externally ineligible");
        long writes=KitStat(KitShadows(engine),"ShadowLodWrites");p.enabled=true;KitCall(KitShadows(engine),"WriteShadowLod",ps);
        Check(p.enabled&&KitGet(ps,"renderer")==null&&KitStat(KitShadows(engine),"ShadowLodWrites")==writes,"relinquish: external re-enable is never overwritten with enabled=false and the sibling is dropped");
        KitRestoreAll(engine);Check(p.enabled&&Drawn(q)&&KitStat(KitShadows(engine),"SiblingShadowSuppressed")==0,"relinquish: RestoreAll restores the remaining sibling and leaves the relinquished one alone");
    }
    Check(EditorApplication.isPaused,"Editor remains paused");
    return "SIBLING_SHADOW_CPU_PASS checks="+checks+"; real Walk in temporary /Locations/ scene and real MeshRenderer flags; PC ownership/proxy/LOD, disabled/inactive/forced/player/wrong-layer/reserved/mesh/material/scene filters; default zero writes; both opt-ins all-linked, unlinked and independent parents; suppressed siblings end enabled=false/force=false and draw/RestoreAll/RestoreSiblingShadowProxies re-enable exactly; external-enabled-writer and no-gate siblings keep forceRenderingOff; external re-enable relinquish and finalization of disabled-by-us siblings; actual RetireEntry/AddCandidate and RefreshDynamicEntry Attach/Detach reparent counts; duplicate transitions, destroyed proxy, sibling proxy destroyed between Walk adoption and preparation skipped with the survivor forming the group, RestoreAll residual fallback and external disable of a drawn proxy preserved. CPU-only initialized registry; PC worker discovery, GPU and live raid not exercised; inactive EFT.Player root plus active inherited-block flag exercise player Walk pruning; objects/scene removed and Editor paused in finally.";
}
finally
{
    try{foreach(var engine in engines)KitRestoreAll(engine);}
    finally
    {
        try
        {
            foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);
            if(previousScene.IsValid()&&previousScene.isLoaded)UnityEngine.SceneManagement.SceneManager.SetActiveScene(previousScene);
            if(scene.IsValid()&&scene.isLoaded)UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene,true);
            if(System.IO.Directory.Exists(assetRoot)){AssetDatabase.Refresh();AssetDatabase.DeleteAsset(assetRoot);}
        }
        finally{EditorApplication.isPaused=true;}
    }
}
