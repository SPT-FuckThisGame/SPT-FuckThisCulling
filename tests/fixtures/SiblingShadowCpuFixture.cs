// Paused CPU fixture: actual Walk/collector, registry Attach/Detach and real MeshRenderer native flags.
// Uses a temporary saved /Locations/ scene; no PC worker discovery, GPU dispatch or live raid.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var et=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var ht=assembly.GetType("FuckThisCulling.Plugin",true);var gt=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
object Call(object o,string n,params object[] args)
{
    try{return o.GetType().GetMethod(n,flags).Invoke(o,args);}
    catch(TargetInvocationException ex){throw new Exception("Sibling fixture runtime method "+n+" failed",ex.InnerException??ex);}
}
var generic=AppDomain.CurrentDomain.GetAssemblies().Select(x=>x.GetType("BepInEx.Configuration.ConfigEntry`1")).First(x=>x!=null);
object Config<T>(T value){var c=Empty(generic.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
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
    var host=Empty(ht);Set(host,"KeepShadows",Config(preserve));Set(host,"PreservedShadowMinDiameter",Config(threshold));
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(host,n,Config(true));
    Set(host,"BoundsScale",Config(1.05f));Set(host,"BoundsPadding",Config(.75f));
    Set(host,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode",true),"D"));
    var engine=Empty(et);Set(engine,"_host",host);Set(engine,"_pc",Activator.CreateInstance(gt,true));engines.Add(engine);
    foreach(string n in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_coverageAuditEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline"})
    {var f=et.GetField(n,flags);f.SetValue(engine,Activator.CreateInstance(f.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"_mask",mask);Set(engine,"_registryReady",true);Set(engine,"_generation",1);Set(engine,"_pendingHead",-1);Set(engine,"_pendingTail",-1);
    Set(engine,"_boxes",Array.CreateInstance(et.GetNestedType("Box",BindingFlags.NonPublic),64));Set(engine,"_applyQueue",new int[64]);Set(engine,"_slots",Array.CreateInstance(et.GetNestedType("Slot",BindingFlags.NonPublic),3));
    Set(engine,"_deltaCache",Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache",true),flags,null,new object[]{64},null));
    Call(engine,"CaptureShadowPolicy");return engine;
}
void Walk(object engine,GameObject node)=>Call(engine,"Walk",node.transform,false);
int Index(object engine,MeshRenderer r)=>((Dictionary<MeshRenderer,int>)Get(engine,"_rendererIndex"))[r];
object Entry(object engine,int i)=>((System.Collections.IList)Get(engine,"_entries"))[i];
object Group(object engine,Transform parent)=>((System.Collections.IDictionary)Get(engine,"_siblingShadowGroups"))[parent];
bool Drawn(MeshRenderer r)=>r.enabled&&!r.forceRenderingOff;
// Suppressed by FTC via enabled=false (renderer leaves Unity's scene): no forceRenderingOff write.
bool Off(MeshRenderer r)=>!r.enabled&&!r.forceRenderingOff;
// Suppressed via the forceRenderingOff fallback (external enabled writer or no gate).
bool Forced(MeshRenderer r)=>r.enabled&&r.forceRenderingOff;
object SiblingState(object engine,MeshRenderer r)=>((System.Collections.IDictionary)Get(engine,"_siblingShadowProxies"))[r];
bool OwnedOff(object state)=>(bool)Get(state,"disabledByUs");
void Counts(object group,int linked,int visible,int preserved,string label)
{
    Check((int)Get(group,"linked")==linked&&(int)Get(group,"visible")==visible&&(int)Get(group,"preservedSizes")==preserved,label+" linked/visible/preservedSizes");
}
void Totals(object engine,int groups,int proxies,int suppressed,string label)
{
    Check((int)Get(engine,"SiblingShadowGroups")==groups&&(int)Get(engine,"SiblingShadowProxies")==proxies&&(int)Get(engine,"SiblingShadowSuppressed")==suppressed,label+" group/proxy/suppressed totals");
}
void Repeat(object engine,string method,int index,string label)
{
    long writes=(long)Get(engine,"ShadowLodWrites"),all=(long)Get(engine,"StateWrites");Call(engine,method,index);
    Check((long)Get(engine,"ShadowLodWrites")==writes&&(long)Get(engine,"StateWrites")==all,label+" duplicate has zero writes");
}
try
{
    scene=UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Additive);
    System.IO.Directory.CreateDirectory(assetRoot+"/Locations");
    Check(UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene,assetRoot+"/Locations/Fixture.unity"),"temporary Locations scene saved");
    Check(scene.path.Replace('\\','/').Contains("/Locations/"),"real scene path passes production location filter");
    {
        var engine=Engine(false,0,1<<0);Set(engine,"_reservedLayerMask",1<<2);var parent=Node("discovery");
        var eligible=Cube("eligible",parent.transform,true);
        var owned=Cube("PC owned",parent.transform,true);var proxy=Cube("PC proxy",parent.transform,true);var lod=Cube("PC shadow LOD",parent.transform,true);
        var gate=Get(engine,"_pc");((HashSet<Renderer>)Get(gate,"Owned")).Add(owned);((HashSet<Renderer>)Get(gate,"Proxies")).Add(proxy);((HashSet<Renderer>)Get(gate,"ShadowLods")).Add(lod);
        var disabled=Cube("disabled",parent.transform,true);disabled.enabled=false;
        var inactive=Cube("inactive",parent.transform,true);inactive.gameObject.SetActive(false);
        var forced=Cube("inherited forced",parent.transform,true);forced.forceRenderingOff=true;
        var wrong=Cube("wrong layer",parent.transform,true);wrong.gameObject.layer=1;
        var reserved=Cube("reserved layer",parent.transform,true);reserved.gameObject.layer=2;
        var noMesh=Cube("missing mesh",parent.transform,true);noMesh.GetComponent<MeshFilter>().sharedMesh=null;
        var noMaterials=Cube("missing materials",parent.transform,true);noMaterials.sharedMaterials=new Material[0];
        var nullMaterial=Cube("null material",parent.transform,true);nullMaterial.sharedMaterials=new Material[]{null};
        var player=Node("inactive player",parent.transform);player.SetActive(false);player.AddComponent<EFT.Player>();var playerProxy=Cube("player subtree",player.transform,true);
        var inheritedBlocked=Cube("active inherited player-block flag",null,true);Call(engine,"Walk",inheritedBlocked.transform,true);
        var wrongScene=Cube("wrong scene",null,true);UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(wrongScene.gameObject,previousScene);
        Walk(engine,wrongScene.gameObject);Walk(engine,parent);Walk(engine,parent);
        var adopted=(System.Collections.IDictionary)Get(engine,"_siblingShadowProxies");
        Check(adopted.Count==1&&adopted.Contains(eligible),"real Walk adopts only eligible standalone proxy once");
        foreach(var rejected in new[]{owned,proxy,lod,disabled,inactive,forced,wrong,reserved,noMesh,noMaterials,nullMaterial,playerProxy,inheritedBlocked,wrongScene})
            Check(!adopted.Contains(rejected),"real Walk rejects "+rejected.name);
        Call(engine,"InitializeShadowLods");Totals(engine,1,1,0,"discovery");Counts(Group(engine,parent.transform),0,0,0,"unlinked discovery");
        Check((long)Get(engine,"ShadowLodWrites")==0&&Drawn(eligible),"unlinked group never written");
        var late=Cube("post-initialization proxy",parent.transform,true);Walk(engine,late.gameObject);
        Check(adopted.Count==1&&!adopted.Contains(late),"later Walk cannot adopt a new proxy");
        Call(engine,"RestoreAll");Check(!disabled.enabled&&!inactive.gameObject.activeSelf&&forced.forceRenderingOff,"discovery and teardown preserve inherited native flags");
    }
    // Default policy preserves every proxy, including multiple same-parent proxies.
    {
        var engine=Engine(true,0);var parent=Node("default");var a=Cube("default A",parent.transform);var b=Cube("default B",parent.transform);
        var p=Cube("default proxy A",parent.transform,true);var q=Cube("default proxy B",parent.transform,true);
        Walk(engine,parent);Call(engine,"InitializeShadowLods");int ai=Index(engine,a),bi=Index(engine,b);var group=Group(engine,parent.transform);
        Counts(group,2,2,2,"default initial");Totals(engine,1,2,0,"default initial");
        for(int iteration=0;iteration<3;iteration++)
        {
            Call(engine,"Hide",ai);Call(engine,"Hide",bi);Counts(group,2,0,2,"default all hidden");
            Check(Drawn(p)&&Drawn(q)&&(long)Get(engine,"ShadowLodWrites")==0,"default all-hidden zero sibling writes");Repeat(engine,"Hide",bi,"default hide");
            Call(engine,"Restore",ai);Call(engine,"RestoreAll");Counts(group,2,2,2,"default restored");
            Check(Drawn(p)&&Drawn(q)&&(long)Get(engine,"ShadowLodWrites")==0,"default restore zero sibling writes");Repeat(engine,"Restore",ai,"default restore");
        }
    }
    // Exercise both policy opt-ins with independent parents, an unlinked group and replacement/reparent paths.
    foreach(bool preserve in new[]{false,true})
    {
        var engine=Engine(preserve,preserve?10f:0f);var pa=Node("policy A "+preserve);var pb=Node("policy B "+preserve);var pu=Node("unlinked "+preserve);
        var a=Cube("linked A",pa.transform);var b=Cube("linked B",pa.transform);var c=Cube("independent C",pb.transform);
        var p=Cube("proxy A",pa.transform,true);var q=Cube("second proxy A",pa.transform,true);var r=Cube("proxy B",pb.transform,true);var u=Cube("unlinked proxy",pu.transform,true);
        Walk(engine,pa);Walk(engine,pb);Walk(engine,pu);Call(engine,"InitializeShadowLods");
        int ai=Index(engine,a),bi=Index(engine,b),ci=Index(engine,c);var ga=Group(engine,pa.transform);var gb=Group(engine,pb.transform);var gu=Group(engine,pu.transform);int size=preserve?0:1;
        Counts(ga,2,2,2*size,"policy initial A");Counts(gb,1,1,size,"policy initial B");Counts(gu,0,0,0,"policy unlinked");Totals(engine,3,4,0,"policy initial");
        Call(engine,"Hide",ai);Check(Drawn(p)&&Drawn(q)&&Drawn(r)&&Drawn(u)&&(long)Get(engine,"ShadowLodWrites")==0,"one hidden link cannot suppress siblings");Repeat(engine,"Hide",ai,"partial hide");
        Call(engine,"Hide",bi);Check(Off(p)&&Off(q)&&Drawn(r)&&Drawn(u),"all same-parent hidden suppress only their two proxies via enabled=false without forceRenderingOff");Totals(engine,3,4,2,"all A hidden");Repeat(engine,"Hide",bi,"all hidden");
        Call(engine,"Hide",ci);Check(Off(r)&&Drawn(u),"different parent independently suppresses via enabled=false");Totals(engine,3,4,3,"both parents hidden");
        Call(engine,"Restore",ai);Check(Drawn(p)&&Drawn(q)&&Off(r)&&Drawn(u),"any restored link re-enables only same-parent proxies");Counts(ga,2,1,2*size,"A revealed");Repeat(engine,"Restore",ai,"partial restore");
        Call(engine,"Hide",ai);long writes=(long)Get(engine,"ShadowLodWrites");var retired=Entry(engine,ai);Call(engine,"RetireEntry",ai);
        Counts(ga,1,0,size,"retired hidden A");Check((bool)Get(retired,"retired")&&Get(retired,"shadowGroups")==null&&Drawn(a)&&Off(p)&&Off(q),"retirement detaches exact link and restores detail without phantom visibility");
        Check((long)Get(engine,"ShadowLodWrites")==writes+4,"retirement restore/detach writes exactly twice per proxy");Repeat(engine,"RetireEntry",ai,"retire");Totals(engine,3,4,3,"retired totals");
        Walk(engine,a.gameObject);int replacement=Index(engine,a);Check(replacement==ai&&!ReferenceEquals(retired,Entry(engine,ai)),"actual AddCandidate replaces retired slot");Counts(ga,2,1,2*size,"re-registered A");
        Check(Drawn(p)&&Drawn(q)&&Off(r),"visible replacement reveals its parent only");writes=(long)Get(engine,"ShadowLodWrites");Walk(engine,a.gameObject);Counts(ga,2,1,2*size,"duplicate registration");Check((long)Get(engine,"ShadowLodWrites")==writes,"duplicate AddCandidate has no proxy writes");
        Call(engine,"Hide",ai);a.transform.SetParent(pb.transform,true);Set(engine,"_coveragePass",(int)Get(engine,"_coveragePass")+1);Call(engine,"RefreshDynamicEntry",ai);
        Counts(ga,1,0,size,"reparent old group");Counts(gb,2,1,2*size,"reparent new group");
        Check(Get(Entry(engine,ai),"parent")==pb.transform&&Off(p)&&Off(q)&&Drawn(r)&&Drawn(a),"actual refresh Detach/Attach migrates hidden renderer and reveals new parent");Totals(engine,3,4,2,"reparent totals");
        Set(engine,"_coveragePass",(int)Get(engine,"_coveragePass")+1);writes=(long)Get(engine,"ShadowLodWrites");Call(engine,"RefreshDynamicEntry",ai);Counts(gb,2,1,2*size,"duplicate refresh");Check((long)Get(engine,"ShadowLodWrites")==writes,"unchanged refresh no proxy write");
        Call(engine,"Hide",ai);Totals(engine,3,4,3,"all hidden after migration");
        // RestoreAll exactly restores every proxy FTC disabled; a drawn proxy disabled by someone else is never touched.
        u.enabled=false;Call(engine,"RestoreAll");Totals(engine,3,4,0,"RestoreAll");
        Check(Drawn(p)&&Drawn(q)&&Drawn(r)&&!u.forceRenderingOff&&!u.enabled,"RestoreAll restores enabled=true/force=false on every suppressed proxy but never enables an externally disabled drawn proxy");
        Counts(ga,1,1,size,"restored old group");Counts(gb,2,2,2*size,"restored new group");
        writes=(long)Get(engine,"ShadowLodWrites");Call(engine,"RestoreAll");Check((long)Get(engine,"ShadowLodWrites")==writes&&!u.enabled,"duplicate RestoreAll zero writes and external disable preserved");
        // Explicit teardown fallback also covers suppression surviving a partial initialization.
        Call(engine,"SetShadowGroupSuppressed",ga,true);Check(Off(p)&&Off(q),"disabled group suppression before teardown fallback");
        ((List<int>)Get(engine,"_owned")).Clear();Call(engine,"RestoreAll");Check(Drawn(p)&&Drawn(q)&&!u.enabled,"RestoreAll explicit fallback re-enables residual disabled proxies without touching external disable");Totals(engine,3,4,0,"fallback restored");
    }
    {
        var engine=Engine(false,0);var parent=Node("destroyed");var a=Cube("destroyed detail",parent.transform);var p=Cube("destroyed proxy",parent.transform,true);
        Walk(engine,parent);Call(engine,"InitializeShadowLods");int ai=Index(engine,a);Object.DestroyImmediate(p.gameObject);
        long writes=(long)Get(engine,"ShadowLodWrites");Call(engine,"Hide",ai);Repeat(engine,"Hide",ai,"destroyed hide");Call(engine,"RestoreAll");Call(engine,"RestoreAll");
        Check((long)Get(engine,"ShadowLodWrites")==writes,"destroyed proxy hide/restore/teardown never throws or writes");Totals(engine,1,1,0,"destroyed restored");
    }
    // Sibling suppression uses enabled=false (not forceRenderingOff); drawing re-enables; disabledByUs tracks ownership.
    {
        var engine=Engine(false,0);var parent=Node("disable");var a=Cube("disable detail",parent.transform);var p=Cube("disable proxy",parent.transform,true);
        Walk(engine,parent);Call(engine,"InitializeShadowLods");int ai=Index(engine,a);var state=SiblingState(engine,p);
        Check(Drawn(p)&&!OwnedOff(state)&&(long)Get(engine,"ShadowLodWrites")==0,"disable: initial proxy drawn, not owned, no writes");
        Call(engine,"Hide",ai);Check(Off(p)&&OwnedOff(state)&&(int)Get(engine,"SiblingShadowSuppressed")==1,"disable: suppressed sibling ends enabled=false, forceRenderingOff=false and records disabledByUs");
        Repeat(engine,"Hide",ai,"disable hide");
        Call(engine,"Restore",ai);Check(Drawn(p)&&!OwnedOff(state)&&(int)Get(engine,"SiblingShadowSuppressed")==0,"disable: drawing again re-enables the sibling and clears disabledByUs");Repeat(engine,"Restore",ai,"disable restore");
        Call(engine,"Hide",ai);Check(Off(p)&&OwnedOff(state),"disable: re-suppression disables again");
        Call(engine,"RestoreAll");Check(Drawn(p)&&!OwnedOff(state)&&(int)Get(engine,"SiblingShadowSuppressed")==0,"disable: RestoreAll restores enabled=true and force=false");
        long writes=(long)Get(engine,"ShadowLodWrites");Call(engine,"RestoreAll");Check((long)Get(engine,"ShadowLodWrites")==writes&&Drawn(p),"disable: duplicate RestoreAll has zero writes");
        // Explicit sibling-only restoration (partial initialization/failure path) exactly re-enables a disabled proxy.
        Call(engine,"Hide",ai);Check(Off(p),"disable: suppressed before explicit sibling restore");
        ((List<int>)Get(engine,"_owned")).Clear();Call(engine,"RestoreSiblingShadowProxies");Check(Drawn(p)&&!OwnedOff(state),"disable: RestoreSiblingShadowProxies restores enabled=true exactly");
    }
    // A sibling with a known external enabled writer keeps the forceRenderingOff path; its neighbour still disables.
    {
        var engine=Engine(false,0);var parent=Node("external writer");var a=Cube("external detail",parent.transform);
        var guarded=Cube("external guarded proxy",parent.transform,true);var free=Cube("external free proxy",parent.transform,true);
        ((HashSet<Renderer>)Get(Get(engine,"_pc"),"_externalEnabledWriters")).Add(guarded);
        Walk(engine,parent);Call(engine,"InitializeShadowLods");int ai=Index(engine,a);var gs=SiblingState(engine,guarded);var fs=SiblingState(engine,free);
        Call(engine,"Hide",ai);Check(Forced(guarded)&&!OwnedOff(gs),"external writer: sibling keeps forceRenderingOff with enabled=true and no disabledByUs");
        Check(Off(free)&&OwnedOff(fs),"external writer: neighbour without writer disables via enabled=false");Repeat(engine,"Hide",ai,"external writer hide");
        Call(engine,"Restore",ai);Check(Drawn(guarded)&&Drawn(free)&&!OwnedOff(gs)&&!OwnedOff(fs),"external writer: draw clears force path and re-enables disabled neighbour");
        Call(engine,"Hide",ai);Call(engine,"RestoreAll");Check(Drawn(guarded)&&Drawn(free)&&(int)Get(engine,"SiblingShadowSuppressed")==0,"external writer: RestoreAll restores both exactly");
    }
    // Without a gate the contract falls back to forceRenderingOff and never disables.
    {
        var engine=Engine(false,0);var gate=Get(engine,"_pc");var parent=Node("no gate");var p=Cube("no gate proxy",parent.transform,true);
        try
        {
            Set(engine,"_pc",null);
            var state=Activator.CreateInstance(et.GetNestedType("ShadowLodState",BindingFlags.NonPublic),true);Set(state,"renderer",p);Set(state,"sibling",true);Set(state,"suppressed",true);
            Call(engine,"WriteShadowLod",state);Check(Forced(p)&&!OwnedOff(state),"no gate: suppression keeps forceRenderingOff, enabled stays true, never disabledByUs");
            Set(state,"suppressed",false);Call(engine,"WriteShadowLod",state);Check(Drawn(p)&&!OwnedOff(state),"no gate: draw clears forceRenderingOff");
        }
        finally{Set(engine,"_pc",gate);}
    }
    // External re-enable while suppressed is relinquished, and rebuild finalization never strands a disabled-by-us sibling.
    {
        var engine=Engine(false,0);var parent=Node("relinquish");var a=Cube("relinquish detail",parent.transform);
        var p=Cube("relinquish proxy",parent.transform,true);var q=Cube("relinquish second proxy",parent.transform,true);
        Walk(engine,parent);Call(engine,"InitializeShadowLods");int ai=Index(engine,a);var ps=SiblingState(engine,p);var qs=SiblingState(engine,q);
        Call(engine,"Hide",ai);Check(Off(p)&&Off(q)&&OwnedOff(ps)&&OwnedOff(qs),"relinquish: both proxies disabled by us");
        Call(engine,"FinalizePreparedShadows");
        Check(ReferenceEquals(Get(ps,"renderer"),p)&&ReferenceEquals(Get(qs,"renderer"),q)&&Off(p)&&Off(q)&&OwnedOff(ps)&&OwnedOff(qs),"relinquish: finalization never classifies a sibling disabled by us as externally ineligible");
        long writes=(long)Get(engine,"ShadowLodWrites");p.enabled=true;Call(engine,"WriteShadowLod",ps);
        Check(p.enabled&&Get(ps,"renderer")==null&&(long)Get(engine,"ShadowLodWrites")==writes,"relinquish: external re-enable is never overwritten with enabled=false and the sibling is dropped");
        Call(engine,"RestoreAll");Check(p.enabled&&Drawn(q)&&(int)Get(engine,"SiblingShadowSuppressed")==0,"relinquish: RestoreAll restores the remaining sibling and leaves the relinquished one alone");
    }
    Check(EditorApplication.isPaused,"Editor remains paused");
    return "SIBLING_SHADOW_CPU_PASS checks="+checks+"; real Walk in temporary /Locations/ scene and real MeshRenderer flags; PC ownership/proxy/LOD, disabled/inactive/forced/player/wrong-layer/reserved/mesh/material/scene filters; default zero writes; both opt-ins all-linked, unlinked and independent parents; suppressed siblings end enabled=false/force=false and draw/RestoreAll/RestoreSiblingShadowProxies re-enable exactly; external-enabled-writer and no-gate siblings keep forceRenderingOff; external re-enable relinquish and finalization of disabled-by-us siblings; actual RetireEntry/AddCandidate and RefreshDynamicEntry Attach/Detach reparent counts; duplicate transitions, destroyed proxy, RestoreAll residual fallback and external disable of a drawn proxy preserved. CPU-only initialized registry; PC worker discovery, GPU and live raid not exercised; inactive EFT.Player root plus active inherited-block flag exercise player Walk pruning; objects/scene removed and Editor paused in finally.";
}
finally
{
    try{foreach(var engine in engines)Call(engine,"RestoreAll");}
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
