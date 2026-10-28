// Paused CPU fixture: actual Walk/collector, registry Attach/Detach and real MeshRenderer native flags.
// Uses a temporary saved /Locations/ scene; no PC worker discovery, GPU dispatch or live raid.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var et=assembly.GetType("FuckThisCulling.VisibilityEngine",true);var ht=assembly.GetType("FuckThisCulling.Plugin",true);var gt=assembly.GetType("FuckThisCulling.PcGeometryGate",true);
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
    var engine=Empty(et);Set(engine,"host",host);Set(engine,"pc",Activator.CreateInstance(gt,true));engines.Add(engine);
    foreach(string n in new[]{"entries","owned","desired","retry","waiting","levels","rendererIndex","ownerEntries","scanSeen","dynamicEntries","coverageAuditEntries","dirtyBounds","freeDynamicEntries","ownerQueue","queuedOwners","retiredOwners","activationDeadline","stableVisible"})
    {var f=et.GetField(n,flags);f.SetValue(engine,Activator.CreateInstance(f.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"mask",mask);Set(engine,"registryReady",true);Set(engine,"generation",1);Set(engine,"pendingHead",-1);Set(engine,"pendingTail",-1);
    Set(engine,"boxes",Array.CreateInstance(et.GetNestedType("Box",BindingFlags.NonPublic),64));Set(engine,"applyQueue",new int[64]);Set(engine,"slots",Array.CreateInstance(et.GetNestedType("Slot",BindingFlags.NonPublic),3));
    Set(engine,"deltaCache",Activator.CreateInstance(assembly.GetType("FuckThisCulling.VisibilityDeltaCache",true),flags,null,new object[]{64},null));
    Call(engine,"CaptureShadowPolicy");return engine;
}
void Walk(object engine,GameObject node)=>Call(engine,"Walk",node.transform,false);
int Index(object engine,MeshRenderer r)=>((Dictionary<MeshRenderer,int>)Get(engine,"rendererIndex"))[r];
object Entry(object engine,int i)=>((System.Collections.IList)Get(engine,"entries"))[i];
object Group(object engine,Transform parent)=>((System.Collections.IDictionary)Get(engine,"siblingShadowGroups"))[parent];
bool Drawn(MeshRenderer r)=>r.enabled&&!r.forceRenderingOff;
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
        var engine=Engine(false,0,1<<0);Set(engine,"reservedLayerMask",1<<2);var parent=Node("discovery");
        var eligible=Cube("eligible",parent.transform,true);
        var owned=Cube("PC owned",parent.transform,true);var proxy=Cube("PC proxy",parent.transform,true);var lod=Cube("PC shadow LOD",parent.transform,true);
        var gate=Get(engine,"pc");((HashSet<Renderer>)Get(gate,"Owned")).Add(owned);((HashSet<Renderer>)Get(gate,"Proxies")).Add(proxy);((HashSet<Renderer>)Get(gate,"ShadowLods")).Add(lod);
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
        var adopted=(System.Collections.IDictionary)Get(engine,"siblingShadowProxies");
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
        Call(engine,"Hide",bi);Check(p.forceRenderingOff&&q.forceRenderingOff&&p.enabled&&q.enabled&&Drawn(r)&&Drawn(u),"all same-parent hidden suppress only their two proxies");Totals(engine,3,4,2,"all A hidden");Repeat(engine,"Hide",bi,"all hidden");
        Call(engine,"Hide",ci);Check(r.forceRenderingOff&&r.enabled&&Drawn(u),"different parent independently suppresses");Totals(engine,3,4,3,"both parents hidden");
        Call(engine,"Restore",ai);Check(Drawn(p)&&Drawn(q)&&r.forceRenderingOff&&Drawn(u),"any restored link reveals only same-parent proxies");Counts(ga,2,1,2*size,"A revealed");Repeat(engine,"Restore",ai,"partial restore");
        Call(engine,"Hide",ai);long writes=(long)Get(engine,"ShadowLodWrites");var retired=Entry(engine,ai);Call(engine,"RetireEntry",ai);
        Counts(ga,1,0,size,"retired hidden A");Check((bool)Get(retired,"retired")&&Get(retired,"shadowGroups")==null&&Drawn(a)&&p.forceRenderingOff&&q.forceRenderingOff,"retirement detaches exact link and restores detail without phantom visibility");
        Check((long)Get(engine,"ShadowLodWrites")==writes+4,"retirement restore/detach writes exactly twice per proxy");Repeat(engine,"RetireEntry",ai,"retire");Totals(engine,3,4,3,"retired totals");
        Walk(engine,a.gameObject);int replacement=Index(engine,a);Check(replacement==ai&&!ReferenceEquals(retired,Entry(engine,ai)),"actual AddCandidate replaces retired slot");Counts(ga,2,1,2*size,"re-registered A");
        Check(Drawn(p)&&Drawn(q)&&r.forceRenderingOff,"visible replacement reveals its parent only");writes=(long)Get(engine,"ShadowLodWrites");Walk(engine,a.gameObject);Counts(ga,2,1,2*size,"duplicate registration");Check((long)Get(engine,"ShadowLodWrites")==writes,"duplicate AddCandidate has no proxy writes");
        Call(engine,"Hide",ai);a.transform.SetParent(pb.transform,true);Set(engine,"coveragePass",(int)Get(engine,"coveragePass")+1);Call(engine,"RefreshDynamicEntry",ai);
        Counts(ga,1,0,size,"reparent old group");Counts(gb,2,1,2*size,"reparent new group");
        Check(Get(Entry(engine,ai),"parent")==pb.transform&&p.forceRenderingOff&&q.forceRenderingOff&&Drawn(r)&&Drawn(a),"actual refresh Detach/Attach migrates hidden renderer and reveals new parent");Totals(engine,3,4,2,"reparent totals");
        Set(engine,"coveragePass",(int)Get(engine,"coveragePass")+1);writes=(long)Get(engine,"ShadowLodWrites");Call(engine,"RefreshDynamicEntry",ai);Counts(gb,2,1,2*size,"duplicate refresh");Check((long)Get(engine,"ShadowLodWrites")==writes,"unchanged refresh no proxy write");
        Call(engine,"Hide",ai);Totals(engine,3,4,3,"all hidden after migration");
        // An external disable during suppression must never be undone by sibling restoration.
        q.enabled=false;Call(engine,"RestoreAll");Totals(engine,3,4,0,"RestoreAll");
        Check(!p.forceRenderingOff&&!q.forceRenderingOff&&!r.forceRenderingOff&&!u.forceRenderingOff&&p.enabled&&!q.enabled&&r.enabled&&u.enabled,"RestoreAll clears every forced flag but never enables externally disabled proxy");
        Counts(ga,1,1,size,"restored old group");Counts(gb,2,2,2*size,"restored new group");
        writes=(long)Get(engine,"ShadowLodWrites");Call(engine,"RestoreAll");Check((long)Get(engine,"ShadowLodWrites")==writes&&!q.enabled,"duplicate RestoreAll zero writes and enabled preserved");
        // Explicit teardown fallback also covers suppression surviving a partial initialization.
        Call(engine,"SetShadowGroupSuppressed",ga,true);Check(p.forceRenderingOff&&q.forceRenderingOff,"forced group suppression before teardown fallback");
        ((List<int>)Get(engine,"owned")).Clear();Call(engine,"RestoreAll");Check(!p.forceRenderingOff&&!q.forceRenderingOff&&!q.enabled,"RestoreAll explicit fallback restores residual suppression without touching enabled");Totals(engine,3,4,0,"fallback restored");
    }
    {
        var engine=Engine(false,0);var parent=Node("destroyed");var a=Cube("destroyed detail",parent.transform);var p=Cube("destroyed proxy",parent.transform,true);
        Walk(engine,parent);Call(engine,"InitializeShadowLods");int ai=Index(engine,a);Object.DestroyImmediate(p.gameObject);
        long writes=(long)Get(engine,"ShadowLodWrites");Call(engine,"Hide",ai);Repeat(engine,"Hide",ai,"destroyed hide");Call(engine,"RestoreAll");Call(engine,"RestoreAll");
        Check((long)Get(engine,"ShadowLodWrites")==writes,"destroyed proxy hide/restore/teardown never throws or writes");Totals(engine,1,1,0,"destroyed restored");
    }
    Check(EditorApplication.isPaused,"Editor remains paused");
    return "SIBLING_SHADOW_CPU_PASS checks="+checks+"; real Walk in temporary /Locations/ scene and real MeshRenderer flags; PC ownership/proxy/LOD, disabled/inactive/forced/player/wrong-layer/reserved/mesh/material/scene filters; default zero writes; both opt-ins all-linked, unlinked and independent parents; actual RetireEntry/AddCandidate and RefreshDynamicEntry Attach/Detach reparent counts; duplicate transitions, destroyed proxy, RestoreAll residual fallback and enabled preservation. CPU-only initialized registry; PC worker discovery, GPU and live raid not exercised; inactive EFT.Player root plus active inherited-block flag exercise player Walk pruning; objects/scene removed and Editor paused in finally.";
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
