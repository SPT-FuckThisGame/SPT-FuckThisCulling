// Unity Editor bridge method body; paused preparation/ownership checks; no render, dispatch or game initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var harmony=Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll").GetType("HarmonyLib.Harmony",true);
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var et=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var ht=a.GetType("FuckThisCulling.Plugin",true);var pt=et.GetNestedType("StartupPreparation",BindingFlags.NonPublic);
var gt=a.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);var lt=a.GetType("FuckThisCulling.Engine.CoverageLifecycle",true);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
object Prop(object o,string n)=>o.GetType().GetProperty(n,flags).GetValue(o);
object Call(object o,string n,params object[] args)=>o.GetType().GetMethod(n,flags).Invoke(o,args);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Startup preparation fixture: "+why);}
void Config(object host,string name,object value)
{
    var type=ht.GetField(name,flags).FieldType;var entry=Empty(type);Set(entry,"_typedValue",value);Set(host,name,entry);
}
object Engine()
{
    var h=Empty(ht);Set(h,"<Mode>k__BackingField",Enum.Parse(a.GetType("FuckThisCulling.TestMode"),"D"));
    Config(h,"KeepShadows",true);Config(h,"PreservedShadowMinDiameter",0f);
    var e=Empty(et);Set(e,"_host",h);Set(e,"_pc",Activator.CreateInstance(a.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate"),true));Set(e,"_mask",-1);
    foreach(string n in new[]{"_entries","_scanSeen","_rendererIndex","_ownerEntries","_dynamicEntries"}){var f=et.GetField(n,flags);f.SetValue(e,Activator.CreateInstance(f.FieldType));}
    return e;
}
var objects=new List<GameObject>();var materials=new List<Material>();var preparations=new List<object>();
var previousScene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
var scene=default(UnityEngine.SceneManagement.Scene);var extraScene=default(UnityEngine.SceneManagement.Scene);
string assetRoot="Assets/FuckThisCullingStartupPreparationFixture_"+Guid.NewGuid().ToString("N");
GameObject Node(string name,Transform parent=null)
{
    var go=new GameObject("HiZ preparation "+name);go.SetActive(false);objects.Add(go);
    if(parent!=null)go.transform.SetParent(parent,false);return go;
}
Mesh mesh=null;Material ordinary=null;
MeshRenderer Renderer(string name,Transform parent=null,Material material=null)
{
    var go=Node(name,parent);go.AddComponent<MeshFilter>().sharedMesh=mesh;var r=go.AddComponent<MeshRenderer>();r.sharedMaterial=material??ordinary;return r;
}
object Preparation(){var p=Activator.CreateInstance(pt,true);preparations.Add(p);return p;}
void Finish(object p)
{
    int steps=0;while(!(bool)Prop(p,"Complete")){Call(p,"Advance",0d);if(++steps>20000)throw new Exception("Preparation did not terminate");}
}
Dictionary<MeshRenderer,object> Entries(object engine)
{
    var result=new Dictionary<MeshRenderer,object>();foreach(var e in (System.Collections.IList)Get(engine,"_entries"))result.Add((MeshRenderer)Get(e,"renderer"),e);return result;
}
object Monolithic(params GameObject[] roots)
{
    var engine=Engine();
    foreach(var hierarchy in roots)foreach(var r in hierarchy.GetComponentsInChildren<MeshRenderer>(true))
    {
        if(r.GetComponentInParent<EFT.Player>(true)!=null||r.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly)continue;
        var filter=r.GetComponent<MeshFilter>();var mats=r.sharedMaterials;
        if(filter==null||filter.sharedMesh==null||mats.Length==0||mats.Any(m=>m==null||m.shader==null))continue;
        Call(engine,"AddCandidate",r,filter,mats);
    }
    return engine;
}
void Compare(object expected,object actual,string phase)
{
    var left=Entries(expected);var right=Entries(actual);Check(left.Count==right.Count,phase+" candidate count");
    foreach(var pair in left)
    {
        Check(right.ContainsKey(pair.Key),phase+" identity "+pair.Key.name);var other=right[pair.Key];
        foreach(string n in new[]{"loot","interactive","window","body","animator","animation","parent","anchor","anchorParent","mesh"})
            Check(Object.Equals(Get(pair.Value,n),Get(other,n)),phase+" nearest "+n+" "+pair.Key.name);
        foreach(string n in new[]{"kind","dynamic","unsupportedRecoveryDriver","sky","matrix","rawBounds"})Check(Get(pair.Value,n).Equals(Get(other,n)),phase+" metadata "+n+" "+pair.Key.name);
    }
}
// HarmonyX keeps PatchInfo keys after the last patch is removed. In a fresh
// domain those historical keys grow on first installation; compare live patch
// records (including owners), not GetAllPatchedMethods() membership.
HashSet<(MethodBase original,string kind,string owner,MethodInfo patch,int index,int priority,int slot)> PatchSnapshot()
{
    var result=new HashSet<(MethodBase original,string kind,string owner,MethodInfo patch,int index,int priority,int slot)>();
    foreach(var original in ((System.Collections.IEnumerable)harmony.GetMethod("GetAllPatchedMethods",statics).Invoke(null,null)).Cast<MethodBase>())
    {
        var info=harmony.GetMethod("GetPatchInfo",statics).Invoke(null,new object[]{original});
        if(info==null)continue;
        foreach(string kind in new[]{"Prefixes","Postfixes","Transpilers","Finalizers","ILManipulators"})
        {
            int slot=0; // Preserve duplicate records as well as owner/method identity.
            foreach(var patch in (System.Collections.IEnumerable)Get(info,kind))
                result.Add((original,kind,(string)Get(patch,"owner"),(MethodInfo)Prop(patch,"PatchMethod"),(int)Get(patch,"index"),(int)Get(patch,"priority"),slot++));
        }
    }
    return result;
}
void Drain(System.Collections.IEnumerator work,int maximum=2000000)
{
    int steps=0;try{while(work.MoveNext())if(++steps>maximum)throw new Exception("Preparation iterator did not terminate");}
    finally{(work as IDisposable)?.Dispose();}
}
HashSet<Renderer> RendererSet(object gate,string name)=>(HashSet<Renderer>)Get(gate,name);
string[] GateMembership(object gate)
{
    return ((System.Collections.IEnumerable)Get(gate,"ShadowGroups")).Cast<object>().Select(group=>
        string.Join(",",((HashSet<Renderer>)Get(group,"Details")).Select(r=>r.GetInstanceID()).OrderBy(x=>x))+"|"+
        string.Join(",",((HashSet<Renderer>)Get(group,"Shadows")).Select(r=>r.GetInstanceID()).OrderBy(x=>x))+"|"+Get(group,"SwitcherChildren")).OrderBy(x=>x).ToArray();
}
void BindIndices(object engine)
{
    var indices=(Dictionary<MeshRenderer,int>)Get(engine,"_rendererIndex");int index=0;
    foreach(var entry in (System.Collections.IEnumerable)Get(engine,"_entries"))indices.Add((MeshRenderer)Get(entry,"renderer"),index++);
}
string[] ShadowMembership(object engine)
{
    var result=new List<string>();var map=(System.Collections.IDictionary)Get(engine,"_shadowRendererGroups");
    foreach(System.Collections.DictionaryEntry pair in map)
    foreach(var group in (System.Collections.IEnumerable)pair.Value)
    {
        var source=Get(group,"source");string key=source==null?"sibling":string.Join(",",((HashSet<Renderer>)Get(source,"Shadows")).Select(r=>r.GetInstanceID()).OrderBy(x=>x));
        result.Add(((MeshRenderer)pair.Key).GetInstanceID()+":"+key+":"+Get(group,"linked")+":"+Get(group,"visible")+":"+Get(group,"preservedSizes"));
    }
    return result.OrderBy(x=>x).ToArray();
}
AssetBundle storageBundle=null;var detached=new List<object>();int storageChecks=0;
try
{
    scene=UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Additive);
    UnityEngine.SceneManagement.SceneManager.SetActiveScene(scene);System.IO.Directory.CreateDirectory(assetRoot+"/Locations");
    Check(UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene,assetRoot+"/Locations/Fixture.unity"),"temporary Locations scene saved");
    var primitive=GameObject.CreatePrimitive(PrimitiveType.Cube);mesh=Object.Instantiate(primitive.GetComponent<MeshFilter>().sharedMesh);ordinary=new Material(primitive.GetComponent<MeshRenderer>().sharedMaterial);materials.Add(ordinary);Object.DestroyImmediate(primitive);
    var hierarchy=Node("root");var cursor=hierarchy.transform;
    var lootObject=Node("outer loot",cursor);var loot=lootObject.AddComponent<EFT.Interactive.LootItem>();cursor=lootObject.transform;Renderer("renderer on loot itself",cursor);
    var interactiveObject=Node("interactive",cursor);interactiveObject.AddComponent<BoxCollider>();var interactive=interactiveObject.AddComponent<EFT.Interactive.WorldInteractiveObject>();interactive.enabled=false;cursor=interactiveObject.transform;
    var windowObject=Node("window",cursor);var window=windowObject.AddComponent<EFT.Interactive.WindowBreaker>();window.enabled=false;cursor=windowObject.transform;
    var bodyObject=Node("body",cursor);var body=bodyObject.AddComponent<Rigidbody>();body.isKinematic=true;body.useGravity=false;cursor=bodyObject.transform;
    var animatorObject=Node("animator",cursor);var animator=animatorObject.AddComponent<Animator>();animator.enabled=false;cursor=animatorObject.transform;
    var animationObject=Node("animation",cursor);var animation=animationObject.AddComponent<Animation>();animation.enabled=false;cursor=animationObject.transform;
    var deep=Renderer("all six ancestors",Node("middle",cursor).transform);var self=Renderer("all six on self",hierarchy.transform);
    self.gameObject.AddComponent<EFT.Interactive.LootItem>();self.gameObject.AddComponent<BoxCollider>();self.gameObject.AddComponent<EFT.Interactive.WorldInteractiveObject>();self.gameObject.AddComponent<EFT.Interactive.WindowBreaker>();var selfBody=self.gameObject.AddComponent<Rigidbody>();selfBody.isKinematic=true;selfBody.useGravity=false;self.gameObject.AddComponent<Animator>().enabled=false;self.gameObject.AddComponent<Animation>().enabled=false;
    var nested=Node("nested nearest loot",cursor);var nestedLoot=nested.AddComponent<EFT.Interactive.LootItem>();var nearest=Renderer("nearest nested",nested.transform);
    var unsupportedObject=Node("unsupported branch",hierarchy.transform);unsupportedObject.AddComponent<Animator>().enabled=false;var unsupported=Renderer("unsupported animator",unsupportedObject.transform);
    var unsupportedBody=Renderer("unsupported body",hierarchy.transform);var unsupportedRigidbody=unsupportedBody.gameObject.AddComponent<Rigidbody>();unsupportedRigidbody.isKinematic=true;unsupportedRigidbody.useGravity=false;
    var unsupportedAnimation=Renderer("unsupported animation",hierarchy.transform);unsupportedAnimation.gameObject.AddComponent<Animation>().enabled=false;
    var plain=Renderer("reparent later",hierarchy.transform);var destroyedRenderer=Renderer("destroy renderer later",hierarchy.transform);
    var doomedOwnerObject=Node("destroy owner later",hierarchy.transform);var doomedOwner=doomedOwnerObject.AddComponent<Animator>();doomedOwner.enabled=false;var destroyedOwnerRenderer=Renderer("destroy owner renderer",doomedOwnerObject.transform);
    var player=Node("inactive player",hierarchy.transform);player.AddComponent<EFT.Player>();Renderer("excluded player",player.transform);
    var lod=Node("LOD group",hierarchy.transform);var detail=Renderer("LOD detail",lod.transform);var shadow=Renderer("shadow child",lod.transform);shadow.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
    lod.AddComponent<LODGroup>().SetLODs(new[]{new LOD(.5f,new UnityEngine.Renderer[]{detail}),new LOD(.1f,new UnityEngine.Renderer[]{shadow})});
    var invalid=Renderer("invalid material",hierarchy.transform);invalid.sharedMaterials=new Material[]{ordinary,null};
    int shaderCases=0;var shaderKinds=new Dictionary<MeshRenderer,byte>();
    foreach(string shaderName in new[]{"Nature/SpeedTree","Nature/SpeedTree8","Global Fog/Transparent Reflective Specular","FogSix/Glass/Transparent Reflective Specular"})
    {
        var shader=Shader.Find(shaderName);if(shader==null)continue;var m=new Material(shader);materials.Add(m);var r=Renderer("shader "+shaderName,hierarchy.transform,m);shaderCases++;
        shaderKinds.Add(r,(byte)(shaderName.Contains("SpeedTree")?1:shaderName=="Global Fog/Transparent Reflective Specular"||m.HasProperty("_FogSixGlass")?2:0));
    }
    for(int i=0;i<48;i++){var r=Renderer("budget child "+i,hierarchy.transform);r.enabled=(i&1)==0;r.forceRenderingOff=(i&2)!=0;r.shadowCastingMode=(i&4)==0?UnityEngine.Rendering.ShadowCastingMode.On:UnityEngine.Rendering.ShadowCastingMode.Off;}
    var rendererFlags=objects.SelectMany(go=>go.GetComponents<MeshRenderer>()).ToDictionary(r=>r,r=>(r.enabled,r.forceRenderingOff,r.shadowCastingMode));
    var patches=PatchSnapshot();var baseline=Monolithic(hierarchy);var prepared=Preparation();Call(prepared,"AddScene",scene);
    // Zero budget must still complete just one bounded step, not an entire subtree.
    Call(prepared,"Advance",0d);Check(!(bool)Prop(prepared,"Complete")&&(int)Prop(prepared,"Frames")==1,"tiny budget yields immediately");
    Finish(prepared);Check((int)Prop(prepared,"Frames")>objects.Count,"explicit-stack walk spans many steps/frames");
    Check((int)Prop(prepared,"Count")==Entries(baseline).Count,"prepared candidate count matches slow monolithic");
    Check(((System.Collections.IList)Get(prepared,"_shadows")).Contains(shadow),"shadow child collected separately without flag changes");
    var consumed=Engine();Call(consumed,"ConsumePrepared",prepared);Compare(baseline,consumed,"unchanged");
    Check((EFT.Interactive.LootItem)Get(Entries(consumed)[nearest],"loot")==nestedLoot,"nearest nested loot wins");
    Check((bool)Get(Entries(consumed)[unsupported],"unsupportedRecoveryDriver"),"unowned animator is unsupported");
    Check((bool)Get(Entries(consumed)[unsupportedBody],"unsupportedRecoveryDriver")&&(bool)Get(Entries(consumed)[unsupportedAnimation],"unsupportedRecoveryDriver"),"unowned rigidbody and legacy animation are unsupported");
    foreach(var pair in shaderKinds)Check((byte)Get(Entries(consumed)[pair.Key],"kind")==pair.Value,"tree/glass loop semantics "+pair.Key.name);
    Check((byte)Get(Entries(consumed)[deep],"kind")==2,"window ownership overrides material kind");
    foreach(var pair in rendererFlags)Check(pair.Key.enabled==pair.Value.Item1&&pair.Key.forceRenderingOff==pair.Value.Item2&&pair.Key.shadowCastingMode==pair.Value.Item3,"preparation/metadata consumption preserves flags "+pair.Key.name);
    Check(PatchSnapshot().SetEquals(patches),"preparation installs no Harmony patches");Check(Get(consumed,"_coverageLifecycle")==null,"no lifecycle instance created");
    var mutation=Preparation();Call(mutation,"AddRoot",hierarchy.transform,false);Finish(mutation);
    Object.DestroyImmediate(destroyedRenderer.gameObject);var adopt=Node("new rigidbody parent",hierarchy.transform);var adoptedBody=adopt.AddComponent<Rigidbody>();adoptedBody.isKinematic=true;adoptedBody.useGravity=false;plain.transform.SetParent(adopt.transform,true);Object.DestroyImmediate(doomedOwner);
    var activated=Engine();Call(activated,"ConsumePrepared",mutation);Compare(Monolithic(hierarchy),activated,"activation revalidation");
    Check((Rigidbody)Get(Entries(activated)[plain],"body")==adoptedBody,"reparent uses current rigidbody owner");
    Check(!(bool)Get(Entries(activated)[destroyedOwnerRenderer],"dynamic"),"destroyed sole owner returns to static");
    Check((int)Prop(mutation,"Count")==0&&(bool)Prop(mutation,"Cancelled"),"consumption releases prepared state");
    // Newly loaded location scenes can join a preparation, including after its first completion.
    var streaming=Preparation();Call(streaming,"AddScene",scene);Finish(streaming);int before=(int)Prop(streaming,"Count");
    extraScene=UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Additive);UnityEngine.SceneManagement.SceneManager.SetActiveScene(extraScene);
    Check(UnityEditor.SceneManagement.EditorSceneManager.SaveScene(extraScene,assetRoot+"/Locations/Extra.unity"),"extra Locations scene saved");var extra=Renderer("new location scene");Call(streaming,"AddScene",extraScene);Check(!(bool)Prop(streaming,"Complete"),"new scene resumes completed preparation");Finish(streaming);Check((int)Prop(streaming,"Count")==before+1,"new scene candidates included");
    var cancel=Preparation();Call(cancel,"AddRoot",hierarchy.transform,false);Call(cancel,"Advance",0d);Call(cancel,"Cancel");
    Check((bool)Prop(cancel,"Cancelled")&&(int)Prop(cancel,"Count")==0,"cancel discards candidates");
    foreach(string n in new[]{"_stack","_scenes","_sceneHandles","_roots","_candidates","_shadows","_seen"})Check((int)Prop(Get(cancel,n),"Count")==0,"cancel clears "+n);
    Call(cancel,"AddRoot",hierarchy.transform,false);Call(cancel,"AddScene",scene);Call(cancel,"Advance",2d);Check((int)Prop(cancel,"Count")==0,"cancelled state cannot resume");
    // The production readiness helper never uses a missing optional countdown contract
    // as permission to start early; Started remains independently available.
    var windowPredicate=ht.GetMethod("ActivationWindow",statics);
    Check((bool)windowPredicate.Invoke(null,new object[]{true,false,false,false}),"Started fallback without countdown types");
    Check(!(bool)windowPredicate.Invoke(null,new object[]{false,true,false,true}),"missing countdown types cannot activate Running");
    Check(!(bool)windowPredicate.Invoke(null,new object[]{false,true,true,false}),"Running outside countdown rejected");
    Check((bool)windowPredicate.Invoke(null,new object[]{false,true,true,true}),"Running countdown accepted");

    var layout=Activator.CreateInstance(gt.GetNestedType("Layout",BindingFlags.NonPublic),true);
    var worker=((FieldInfo)Get(layout,"Threads")).DeclaringType;var switcher=((FieldInfo)Get(layout,"SwitcherRenderers")).DeclaringType;
    object NativeFlag(Type t,string n)=>t.GetField(n,statics)?.GetValue(null)??t.GetProperty(n,statics).GetValue(null);
    bool workerBefore=(bool)NativeFlag(worker,"disableWorkThread"),switcherBefore=(bool)NativeFlag(switcher,"AllowRuntimeUpdate");
    void UnchangedGates()=>Check((bool)NativeFlag(worker,"disableWorkThread")==workerBefore&&(bool)NativeFlag(switcher,"AllowRuntimeUpdate")==switcherBefore,"preparation preserves both native global gates");
    var handoff=gt.GetMethod("HandoffGeometry",flags);var componentType=handoff.GetParameters()[1].ParameterType.GetElementType();
    var groupType=componentType.GetField("bakeGroups",flags).FieldType.GetElementType();
    var gateRoot=Node("prepared PC topology");var component=(Behaviour)gateRoot.AddComponent(componentType);component.enabled=false;
    var pcDetail=Renderer("prepared PC detail",gateRoot.transform);var pcProxy=Renderer("prepared PC proxy",gateRoot.transform);var pcShadow=Renderer("prepared PC shadow",gateRoot.transform);pcShadow.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
    var group=Activator.CreateInstance(groupType,true);Set(group,"renderers",new Renderer[]{pcDetail,pcShadow});Set(group,"runtimeProxies",new Renderer[]{pcProxy});
    var nativeGroups=Array.CreateInstance(groupType,1);nativeGroups.SetValue(group,0);Set(component,"bakeGroups",nativeGroups);
    var detailFlags=(pcDetail.enabled,pcDetail.forceRenderingOff,pcShadow.enabled,pcShadow.forceRenderingOff,pcProxy.enabled,pcProxy.forceRenderingOff);
    var gate=Activator.CreateInstance(gt,true);Drain((System.Collections.IEnumerator)Call(gate,"PrepareTopology"));
    var monolithicGate=Activator.CreateInstance(gt,true);Call(monolithicGate,"Discover");
    foreach(string n in new[]{"Owned","Proxies","ShadowLods"})Check(RendererSet(gate,n).SetEquals(RendererSet(monolithicGate,n)),"sliced/monolithic gate "+n+" parity");
    Check(GateMembership(gate).SequenceEqual(GateMembership(monolithicGate)),"sliced/monolithic PC shadow topology parity");
    Check(RendererSet(gate,"Owned").Contains(pcDetail)&&RendererSet(gate,"Proxies").Contains(pcProxy)&&RendererSet(gate,"ShadowLods").Contains(pcShadow),"prepared fixture topology actually discovered");
    Check(!(bool)Prop(gate,"IsOff")&&!component.enabled,"topology preparation never acquires gate or enables writer");UnchangedGates();
    var snapshotStorage=Get(gate,"_preparedSnapshot");Check(snapshotStorage!=null,"snapshot dictionary storage allocated during preparation");
    foreach(string n in new[]{"Writers","Renderers","Groups","LightAutocull"})
        Check((int)Prop(Get(snapshotStorage,n),"Count")==0,"preparation does not snapshot current native flags early: "+n);
    for(int stop=0;stop<8;stop++)
    {
        var p=Preparation();var cancelledGate=Activator.CreateInstance(gt,true);Set(p,"_gate",cancelledGate);
        var work=(System.Collections.IEnumerator)Call(cancelledGate,"PrepareTopology");Set(p,"_runtimeWork",work);
        for(int step=0;step<stop;step++)if(!work.MoveNext())break;
        Call(p,"Cancel");
        Check(!(bool)Prop(cancelledGate,"TopologyValid")&&!(bool)Prop(cancelledGate,"IsOff")&&RendererSet(cancelledGate,"Owned").Count==0,"cancel topology phase "+stop+" releases cached ownership");
        UnchangedGates();
    }
    var cancelReady=Preparation();var readyGate=Activator.CreateInstance(gt,true);Set(cancelReady,"_gate",readyGate);
    Drain((System.Collections.IEnumerator)Call(readyGate,"PrepareTopology"));Call(cancelReady,"Cancel");
    Check(Get(readyGate,"_preparedSnapshot")==null&&RendererSet(readyGate,"Owned").Count==0,"cancel ready topology releases snapshot storage");UnchangedGates();
    var preparedShadows=Preparation();Call(preparedShadows,"AddRoot",gateRoot.transform,false);Finish(preparedShadows);
    var shadowPreparedEngine=Engine();Set(shadowPreparedEngine,"_pc",gate);Call(shadowPreparedEngine,"ConsumePrepared",preparedShadows);BindIndices(shadowPreparedEngine);Set(shadowPreparedEngine,"_shadowTopologyPreparing",true);
    Drain((System.Collections.IEnumerator)Call(shadowPreparedEngine,"PrepareShadowLods"));
    var shadowReferenceEngine=Monolithic(gateRoot);Set(shadowReferenceEngine,"_pc",gate);BindIndices(shadowReferenceEngine);Call(shadowReferenceEngine,"InitializeShadowLods");
    Check(ShadowMembership(shadowPreparedEngine).SequenceEqual(ShadowMembership(shadowReferenceEngine)),"prepared shadow membership/counters match monolithic");
    Check((long)Get(shadowPreparedEngine,"ShadowLodWrites")==0,"prepared shadow topology performs zero renderer writes");
    Check(pcDetail.enabled==detailFlags.Item1&&pcDetail.forceRenderingOff==detailFlags.Item2&&pcShadow.enabled==detailFlags.Item3&&pcShadow.forceRenderingOff==detailFlags.Item4&&pcProxy.enabled==detailFlags.Item5&&pcProxy.forceRenderingOff==detailFlags.Item6,"gate/bounds/shadow preparation preserves exact flags");

    // Cancel before resolution, during resolution, before the first patch, during
    // coverage and topology patch installation, and after every hook is installed.
    // Capture immediately before each preparation without a warm-up installation.
    string coverageOwner=(string)lt.GetField("HarmonyId",statics).GetRawConstantValue();
    string foreignOwner="startup-preparation-fixture."+Guid.NewGuid().ToString("N");
    object foreignHooks=null;MethodInfo foreignTarget=null;
    var patchType=harmony.Assembly.GetType("HarmonyLib.HarmonyPatchType",true);
    var unpatch=harmony.GetMethod("Unpatch",flags,null,new[]{typeof(MethodBase),patchType,typeof(string)},null);
    try
    {
        foreach(string stop in new[]{"Created","Resolving","Resolved","Patching","TopologyPatching","Installed"})
        {
            if(stop=="Installed")
            {
                // A foreign owner intentionally shares our callback on one target.
                // Cleanup must preserve its record, not remove by MethodInfo.
                foreignTarget=((MethodInfo[])lt.GetMethod("ResolveTopologyTargets",statics).Invoke(null,null))[0];
                foreignHooks=Activator.CreateInstance(harmony,new object[]{foreignOwner});
                var callback=Activator.CreateInstance(harmony.Assembly.GetType("HarmonyLib.HarmonyMethod",true),new object[]{lt.GetMethod("OnTopologyMutation",statics)});
                harmony.GetMethods(flags).Single(method=>method.Name=="Patch"&&method.GetParameters().Length==5)
                    .Invoke(foreignHooks,new object[]{foreignTarget,null,callback,null,null});
            }
            var hookBaseline=PatchSnapshot();
            Check(!hookBaseline.Any(patch=>patch.owner==coverageOwner),"cancel hook phase "+stop+" starts without an existing coverage owner");
            if(stop=="Installed")Check(hookBaseline.Any(patch=>patch.owner==foreignOwner),"foreign owner baseline contains the shared callback");
            var p=Preparation();var router=lt.GetMethod("Prepare",statics).Invoke(null,null);Set(p,"_hooks",router);
            int steps=0;
            while(stop!="Created")
            {
                bool more=(bool)Call(router,"InstallStep");steps++;
                if(stop=="Resolving"&&Get(router,"_resolution")!=null)break;
                if(stop=="Resolved"&&Get(router,"_installation")!=null)break;
                if(stop=="Patching"&&Get(router,"_installation")!=null&&steps>1)
                {Call(router,"InstallStep");break;}
                if(stop=="Installed"&&!more)break;
                if(stop=="TopologyPatching"&&(int)Get(router,"_topologyIndex")>0)break;
                if(steps>2000000)throw new Exception("Hook installation failed to settle");
            }
            var installedPatches=PatchSnapshot();
            if(stop=="Patching"||stop=="TopologyPatching"||stop=="Installed")
                Check(installedPatches.Any(patch=>patch.owner==coverageOwner),"cancel hook phase "+stop+" has installed owned patches");
            if(stop=="Installed")
                foreach(var target in (MethodInfo[])lt.GetMethod("ResolveTopologyTargets",statics).Invoke(null,null))
                    Check(installedPatches.Any(patch=>patch.original.Equals(target)&&patch.owner==coverageOwner&&patch.kind=="Postfixes"),"prepared router installs PC topology/writer journal "+target.DeclaringType.Name+"."+target.Name);
            Call(p,"Cancel");Check(Get(router,"_harmony")==null&&Get(router,"_resolution")==null,"cancel hook phase "+stop+" releases router/resolver");
            var restoredPatches=PatchSnapshot();
            Check(!restoredPatches.Any(patch=>patch.owner==coverageOwner),"cancel hook phase "+stop+" removes every owned patch");
            Check(restoredPatches.SetEquals(hookBaseline),"cancel hook phase "+stop+" restores original patch set");UnchangedGates();
        }
    }
    finally
    {
        if(foreignHooks!=null)unpatch.Invoke(foreignHooks,new object[]{foreignTarget,Enum.Parse(patchType,"All"),foreignOwner});
    }
    var journalRoot=Node("journal owner");var journalRenderer=Renderer("journal detail",journalRoot.transform);
    var journal=Preparation();Call(journal,"AddRoot",journalRoot.transform,false);Finish(journal);
    var hookRouter=lt.GetMethod("Prepare",statics).Invoke(null,null);Set(journal,"_hooks",hookRouter);
    int installs=0;while((bool)Call(hookRouter,"InstallStep"))if(++installs>2000000)throw new Exception("Hook installation failed to terminate");
    var latePcDetail=Renderer("late journaled PC detail",gateRoot.transform);
    Set(group,"renderers",new Renderer[]{pcDetail,pcShadow,latePcDetail});
    Check(!RendererSet(gate,"Owned").Contains(latePcDetail),"prepared topology does not invent later native membership");
    gt.GetMethod("TopologyChanged",statics).Invoke(null,null);
    var lateOwner=journalRoot.AddComponent<EFT.Interactive.LootItem>();
    bool journalEnabled=journalRenderer.enabled,journalForced=journalRenderer.forceRenderingOff;
    Call(hookRouter,"Before",lateOwner,false);Call(hookRouter,"After",lateOwner,true);
    var retainedCandidates=Get(journal,"_candidates");int retainedCount=(int)Prop(journal,"Count");
    int topologyBefore=(int)gt.GetProperty("TopologyGeneration",statics).GetValue(null);
    var recordTopology=gt.GetMethod("RecordTopologyMutation",statics);
    for(int churn=0;churn<24;churn++)
    {
        var spawn=Node("bot-like loot "+churn,journalRoot.transform);var spawnedOwner=spawn.AddComponent<EFT.Interactive.LootItem>();
        Renderer("spawned loot detail "+churn,spawn.transform);var light=spawn.AddComponent<Light>();var culling=spawn.AddComponent<CullingLightObject>();
        Call(hookRouter,"After",spawnedOwner,true);
        recordTopology.Invoke(null,new object[]{culling,"Start"});
        recordTopology.Invoke(null,new object[]{light,"OnDestroy"});
        recordTopology.Invoke(null,new object[]{spawnedOwner,"Init"});
        Check((int)gt.GetProperty("TopologyGeneration",statics).GetValue(null)==topologyBefore,"Locations scene membership alone never classifies non-bake culling/light/loot as map topology "+churn);
        Call(hookRouter,"Before",lateOwner,false);journalRenderer.transform.localPosition+=Vector3.right;Call(hookRouter,"After",lateOwner,false);
        if((churn&1)==0){Call(hookRouter,"Before",spawnedOwner,true);Object.DestroyImmediate(spawn);}
        Drain((System.Collections.IEnumerator)Call(journal,"RevalidateOwners"));
        Check(!((bool)Prop(journal,"Cancelled"))&&ReferenceEquals(retainedCandidates,Get(journal,"_candidates"))&&(int)Prop(journal,"Count")>=retainedCount,"continuous owner/loot/light churn retains preparation "+churn);
    }
    Check((int)gt.GetProperty("TopologyGeneration",statics).GetValue(null)==topologyBefore,"non-bake CullingObject/light lifetimes never dirty map topology");
    var doorRoot=Node("door churn",journalRoot.transform);doorRoot.AddComponent<BoxCollider>();var doorOwner=doorRoot.AddComponent<EFT.Interactive.WorldInteractiveObject>();doorOwner.enabled=false;
    var doorDetail=Renderer("door churn detail",doorRoot.transform);
    var windowRoot=Node("window churn",journalRoot.transform);var windowOwner=windowRoot.AddComponent<EFT.Interactive.WindowBreaker>();windowOwner.enabled=false;Renderer("window churn detail",windowRoot.transform);
    var botRoot=Node("spawned bot exclusion",journalRoot.transform);botRoot.AddComponent<EFT.Player>();var botLoot=botRoot.AddComponent<EFT.Interactive.LootItem>();Renderer("bot gear excluded",botRoot.transform);
    var removedRoot=Node("removed owner only",journalRoot.transform);var removedOwner=removedRoot.AddComponent<EFT.Interactive.LootItem>();Renderer("surviving former loot mesh",removedRoot.transform);
    foreach(var changedOwner in new Component[]{doorOwner,windowOwner,botLoot,removedOwner})Call(hookRouter,"After",changedOwner,true);
    Drain((System.Collections.IEnumerator)Call(journal,"RevalidateOwners"));
    Call(hookRouter,"Before",removedOwner,true);Object.DestroyImmediate(removedOwner);
    for(int move=0;move<16;move++)
    {
        Call(hookRouter,"Before",doorOwner,false);doorDetail.transform.localPosition+=Vector3.forward;Call(hookRouter,"After",doorOwner,false);
        Call(hookRouter,"Before",windowOwner,false);Call(hookRouter,"After",windowOwner,false);
    }
    Call(hookRouter,"After",lateOwner,false);
    Check((bool)Prop(journal,"OwnersDirty")&&journalRenderer.enabled==journalEnabled&&journalRenderer.forceRenderingOff==journalForced,"inert router journals owner mutation without engine/renderer writes");
    Drain((System.Collections.IEnumerator)Call(journal,"RevalidateOwners"));
    Check(!(bool)Prop(journal,"OwnersDirty"),"journal consumed by sliced owner revalidation");
    var journalEngine=Engine();Call(journalEngine,"ConsumePrepared",journal);
    Check((EFT.Interactive.LootItem)Get(Entries(journalEngine)[journalRenderer],"loot")==lateOwner,"journal revalidation discovers a new same-parent owner");
    Compare(Monolithic(journalRoot),journalEngine,"journal owner revalidation");
    Check(PatchSnapshot().SetEquals(patches),"consumption/cancellation releases router hooks");
    Check(!(bool)Prop(gate,"TopologyValid"),"PC topology journal invalidates prepared generation");
    Call(gate,"Discover");Check((bool)Prop(gate,"TopologyValid"),"dirty topology forces monolithic rediscovery before use");UnchangedGates();
    Check(ReferenceEquals(retainedCandidates,Get(journal,"_candidates")),"gate-only rediscovery never replaces map candidate storage");
    Check(RendererSet(gate,"Owned").Contains(latePcDetail)&&latePcDetail.enabled&&!latePcDetail.forceRenderingOff,"dirty rediscovery includes new detail without renderer writes");
    var latePcProxy=Renderer("late journaled PC proxy",gateRoot.transform);
    var gateMaintenance=Preparation();Call(gateMaintenance,"AddRoot",gateRoot.transform,false);Finish(gateMaintenance);Set(gateMaintenance,"_gate",gate);
    var retainedGateCandidates=Get(gateMaintenance,"_candidates");int retainedGateCount=(int)Prop(gateMaintenance,"Count");
    Set(group,"runtimeProxies",new Renderer[]{pcProxy,latePcProxy});
    recordTopology.Invoke(null,new object[]{group,"CreateRuntimeProxies"});
    Check(!(bool)Prop(gate,"TopologyValid"),"genuine map bake-group membership dirties gate topology");
    Drain((System.Collections.IEnumerator)Call(gateMaintenance,"RefreshSteps"));
    Check((bool)Prop(gate,"TopologyValid")&&RendererSet(gate,"Proxies").Contains(latePcProxy)&&!RendererSet(gate,"Proxies").Contains(latePcDetail),"production refresh cursor adds a distinct proxy without reclassifying a declared detail");
    Check(ReferenceEquals(retainedGateCandidates,Get(gateMaintenance,"_candidates"))&&(int)Prop(gateMaintenance,"Count")==retainedGateCount&&(string)Prop(gateMaintenance,"Phase")=="Ready","map bake refresh redoes only gate topology, retaining map/owners/candidates");
    // A refresh must still reject genuinely contradictory native membership.
    // In particular, changing a detail to a proxy requires removing its detail
    // declaration as well; scene rediscovery must not silently choose a winner.
    bool overlapRejected=false;
    try
    {
        Set(group,"runtimeProxies",new Renderer[]{pcProxy,latePcProxy,latePcDetail});
        recordTopology.Invoke(null,new object[]{group,"CreateRuntimeProxies"});
        Drain((System.Collections.IEnumerator)Call(gateMaintenance,"RefreshSteps"));
    }
    catch(InvalidOperationException error)
    {
        if(!error.Message.StartsWith("Ambiguous PC detail/proxy ownership:",StringComparison.Ordinal))throw;
        overlapRejected=true;
    }
    finally
    {
        Set(group,"runtimeProxies",new Renderer[]{pcProxy,latePcProxy});
        recordTopology.Invoke(null,new object[]{group,"CreateRuntimeProxies"});
        Drain((System.Collections.IEnumerator)Call(gateMaintenance,"RefreshSteps"));
    }
    Check(overlapRejected&&(bool)Prop(gate,"TopologyValid"),"genuine detail/proxy overlap is rejected and valid gate-only refresh recovers");
    // PerfectCullingCrossSceneSampler.Start/OnDestroy only wire/tear down worker, camera and grid-switcher state (never bake groups,
    // renderers or switchers), so the FPS camera's sampler start must not redo GateTopology/ShadowTopology: only the prepared writer arrays refresh.
    var samplerHost=Node("late FPS camera sampler",gateRoot.transform);var lateSampler=(Behaviour)samplerHost.AddComponent(worker);
    int generationBeforeSampler=(int)gt.GetProperty("TopologyGeneration",statics).GetValue(null);
    int writersBeforeSampler=(int)gt.GetProperty("WriterGeneration",statics).GetValue(null);
    var ownedBeforeSampler=new HashSet<Renderer>(RendererSet(gate,"Owned"));
    Call(gate,"RefreshPreparedWriters"); // Earlier fixture lifecycle events may already have bumped WriterGeneration; settle once, then require a no-op.
    Check(!(bool)Call(gate,"RefreshPreparedWriters")&&!((System.Collections.IEnumerable)Get(gate,"_preparedSamplers")).Cast<object>().Contains(lateSampler),"prepared writers are current and predate the late sampler");
    recordTopology.Invoke(null,new object[]{lateSampler,"Start"});
    Check((int)gt.GetProperty("TopologyGeneration",statics).GetValue(null)==generationBeforeSampler&&(bool)Prop(gate,"TopologyValid"),"sampler Start on an unchanged layout never invalidates map topology");
    Check((int)gt.GetProperty("WriterGeneration",statics).GetValue(null)==writersBeforeSampler+1,"sampler Start marks the prepared camera/sampler arrays stale");
    Check((bool)Call(gate,"RefreshPreparedWriters")&&((System.Collections.IEnumerable)Get(gate,"_preparedSamplers")).Cast<object>().Contains(lateSampler),"stale writer refresh re-discovers the late sampler cheaply");
    Check(!(bool)Call(gate,"RefreshPreparedWriters")&&RendererSet(gate,"Owned").SetEquals(ownedBeforeSampler)&&(bool)Prop(gate,"TopologyValid"),"writer refresh is idempotent and leaves bake membership untouched");
    recordTopology.Invoke(null,new object[]{lateSampler,"OnDestroy"});
    Check((int)gt.GetProperty("TopologyGeneration",statics).GetValue(null)==generationBeforeSampler&&(bool)Prop(gate,"TopologyValid"),"sampler OnDestroy never invalidates map topology");
    // Active D: a sampler started during handoff joins snapshot.Writers without touching topology, and the prepared arrays
    // are refreshable before Restore's PauseDrain (which calls RefreshPreparedWriters first) so its later jobs are drained.
    var activeField=gt.GetField("_activeGate",statics);var previousActive=activeField.GetValue(null);
    var handoffGate=Activator.CreateInstance(gt,true);Drain((System.Collections.IEnumerator)Call(handoffGate,"PrepareTopology"));
    var activeSnapshot=Activator.CreateInstance(gt.GetNestedType("Snapshot",BindingFlags.NonPublic),true);
    try
    {
        Set(handoffGate,"_snapshot",activeSnapshot);activeField.SetValue(null,handoffGate);
        var handoffSamplerHost=Node("sampler started during active D",gateRoot.transform);var handoffSampler=(Behaviour)handoffSamplerHost.AddComponent(worker);
        Call(handoffGate,"RefreshPreparedWriters");
        recordTopology.Invoke(null,new object[]{handoffSampler,"Start"});
        Check(((System.Collections.IDictionary)Get(activeSnapshot,"Writers")).Contains(handoffSampler)&&(bool)Prop(handoffGate,"TopologyValid"),"active-D sampler Start joins snapshot writers without invalidating topology");
        Check(!((System.Collections.IEnumerable)Get(handoffGate,"_preparedSamplers")).Cast<object>().Contains(handoffSampler),"active-D prepared sampler array is stale until refreshed");
        Check((bool)Call(handoffGate,"RefreshPreparedWriters")&&((System.Collections.IEnumerable)Get(handoffGate,"_preparedSamplers")).Cast<object>().Contains(handoffSampler),"refresh before Restore drain includes the active-D sampler");
    }
    finally { activeField.SetValue(null,previousActive);Set(handoffGate,"_snapshot",null); }
    // Genuine membership changes still invalidate: cross-scene group/switcher lifecycle and bake-group renderer lists.
    recordTopology.Invoke(null,new object[]{component,"Start"});
    Check((int)gt.GetProperty("TopologyGeneration",statics).GetValue(null)==generationBeforeSampler+1&&!(bool)Prop(gate,"TopologyValid")&&
        ((string)gt.GetProperty("TopologyMutationSource",statics).GetValue(null)).EndsWith(".Start",StringComparison.Ordinal),"cross-scene group Start on the map still invalidates topology with its source");
    Drain((System.Collections.IEnumerator)Call(gate,"PrepareTopology"));
    Check((bool)Prop(gate,"TopologyValid"),"topology revalidates after a genuine group lifecycle change");
    recordTopology.Invoke(null,new object[]{group,"PushRuntimeRenderer"});
    Check((int)gt.GetProperty("TopologyGeneration",statics).GetValue(null)==generationBeforeSampler+2&&!(bool)Prop(gate,"TopologyValid")&&
        ((string)gt.GetProperty("TopologyMutationSource",statics).GetValue(null)).Contains("PushRuntimeRenderer"),"bake-group renderer-list change still invalidates topology after sampler lifecycle events");
    Drain((System.Collections.IEnumerator)Call(gate,"PrepareTopology"));
    Check((bool)Prop(gate,"TopologyValid"),"topology revalidates after a genuine bake-group change");
    var lootPass=Preparation();Call(lootPass,"AddRoot",gateRoot.transform,false);Finish(lootPass);int beforeLoot=(int)Prop(lootPass,"Count");
    Check(!(bool)Call(lootPass,"BeginLootPass",false)&&!(bool)Get(lootPass,"_lootScanned"),"loot scan cannot run before spawn readiness");
    Check((bool)Call(lootPass,"BeginLootPass",true)&&!(bool)Prop(lootPass,"Complete"),"post-spawn loot pass resumes completed map preparation");
    Call(lootPass,"Advance",0d);Check(!(bool)Get(lootPass,"_lootScanned"),"loot snapshot/traversal yields with zero budget");
    Finish(lootPass);Check((bool)Get(lootPass,"_lootScanned")&&(int)Prop(lootPass,"Count")>=beforeLoot&&!(bool)Call(lootPass,"BeginLootPass",true),"loot pass completes once, before consumption");
    var cancelLoot=Preparation();Call(cancelLoot,"BeginLootPass",true);Call(cancelLoot,"Advance",0d);Call(cancelLoot,"Cancel");
    Check(Get(cancelLoot,"_lootWork")==null&&!(bool)Prop(cancelLoot,"OwnersDirty"),"cancel loot phase releases work/journal");

    // Storage allocation needs a D3D11 Editor device, but never dispatches/renders.
    // Other platforms still exercise every CPU/topology/hook/loot assertion above.
    if(SystemInfo.graphicsDeviceType==UnityEngine.Rendering.GraphicsDeviceType.Direct3D11&&SystemInfo.supportsComputeShaders&&SystemInfo.supportsAsyncGPUReadback)
    {
        var cameraObject=Node("detached storage camera");var storageCamera=cameraObject.AddComponent<Camera>();storageCamera.enabled=false;storageCamera.renderingPath=RenderingPath.DeferredShading;
        if(storageCamera.actualRenderingPath==RenderingPath.DeferredShading)
        {
            storageBundle=AssetBundle.LoadFromFile("@@ASSETS@@/fuckthisculling");Check(storageBundle!=null,"storage fixture bundle available");
            var compute=storageBundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");Check(compute!=null,"storage fixture compute asset available");
            foreach(string phase in new[]{"Ambient","Candidates","Coverage","Storage","ShadowTopology","Audit","GPU","ReadyStorage"})
            {
                var h=Empty(ht);Set(h,"<Mode>k__BackingField",Enum.Parse(a.GetType("FuckThisCulling.TestMode"),"D"));
                foreach(string n in new[]{"FlipDepthY","GpuTimers","SmallObjectDistanceCull"})Config(h,n,false);
                foreach(string n in new[]{"KeepShadows","CullLoot","CullMovables","CullWindows","IncludePanes"})Config(h,n,true);
                Config(h,"DynamicReserve",8);Config(h,"BoundsScale",1.05f);Config(h,"BoundsPadding",.75f);Config(h,"StaticBoundsPadding",-1f);
                Config(h,"PreservedShadowMinDiameter",0f);Config(h,"SmallObjectDiameter",1f);Config(h,"SmallObjectDistance",100f);
                var p=Preparation();Call(p,"AddRoot",gateRoot.transform,false);Finish(p);
                var resourceGate=Activator.CreateInstance(gt,true);
                var staged=Activator.CreateInstance(et,flags,null,new object[]{h,storageCamera,compute,resourceGate,true},null);detached.Add(staged);Set(p,"_staged",staged);
                var router=lt.GetMethod("Prepare",statics).Invoke(null,null);Set(p,"_hooks",router);
                var work=(System.Collections.IEnumerator)Call(staged,"PrepareRuntime",p);Set(p,"_runtimeWork",work);
                int steps=0;bool reached=false;
                while(work.MoveNext())
                {
                    if(phase!="ReadyStorage"&&(string)Prop(p,"Phase")==phase){reached=true;break;}
                    if(++steps>2000000)throw new Exception("Detached engine preparation failed to settle");
                }
                Check(reached||phase=="ReadyStorage","reaches cancellable "+phase+" phase");
                Check(storageCamera.GetCommandBuffers(UnityEngine.Rendering.CameraEvent.BeforeReflections).Length==0,"preparation never attaches command buffer at "+phase);
                if(phase=="ReadyStorage")
                {
                    var replacementObject=Node("replacement gameplay camera");var replacement=replacementObject.AddComponent<Camera>();
                    replacement.enabled=false;replacement.renderingPath=RenderingPath.DeferredShading;
                    var oldEntries=Get(staged,"_entries");var oldBounds=Get(staged,"_bounds");var oldBoxes=Get(staged,"_boxes");
                    Check(!(bool)Call(staged,"PreparedCameraObjectMatches",replacement),"different gameplay camera identity detected");
                    Drain((System.Collections.IEnumerator)Call(staged,"RefreshPreparedCameraSteps",replacement));
                    Check((bool)Call(staged,"PreparedCameraObjectMatches",replacement)&&ReferenceEquals(oldEntries,Get(staged,"_entries"))&&ReferenceEquals(oldBounds,Get(staged,"_bounds"))&&ReferenceEquals(oldBoxes,Get(staged,"_boxes")),"camera replacement refreshes only camera/GPU hierarchy, not registration/storage");
                    Check(replacement.GetCommandBuffers(UnityEngine.Rendering.CameraEvent.BeforeReflections).Length==0,"camera refresh remains detached until commit");
                    replacement.cullingMask^=1;
                    Check((bool)Call(staged,"PreparedCameraObjectMatches",replacement)&&!(bool)Call(staged,"PreparedCameraMatches",replacement),"same-camera layout change is distinct from camera replacement");
                }
                Call(p,"Cancel");storageChecks++;
                Check((bool)Get(staged,"_disposed")&&Get(staged,"_bounds")==null&&Get(staged,"_info")==null&&Get(staged,"_renderCommands")==null,"cancel "+phase+" releases engine buffers/commands");
                Check((int)Prop(Get(staged,"_levels"),"Count")==0&&Get(router,"_harmony")==null,"cancel "+phase+" releases RTs/router");
                foreach(var slot in (System.Collections.IEnumerable)Get(staged,"_slots"))if(slot!=null)Check(Get(slot,"buffer")==null&&(IntPtr)Get(slot,"packet")==IntPtr.Zero,"cancel "+phase+" releases readback slot");
                Check(PatchSnapshot().SetEquals(patches),"cancel "+phase+" restores patch set");UnchangedGates();
            }
        }
    }
    Check(PatchSnapshot().SetEquals(patches),"all preparation paths restore patch set");
    return "STARTUP_PREPARATION_FIXTURE_PASS checks="+checks+"; owner/static mesh/matrix/bounds parity; continuous bot-like loot/light churn retains preparation with dirty-only revalidation; non-map CullingObject events do not invalidate map topology; gate-only dirty rediscovery retains candidates; camera replacement retains registry/bounds storage; inert hook router; post-spawn once-only loot pass; Started fallback/countdown readiness; zero preparation renderer/global-gate writes; phase cancellation restores hooks/storage. Optional storage cancellation phases="+storageChecks+", shader cases="+shaderCases+". No render/dispatch/live raid or performance claim.";
}
finally
{
    foreach(var p in preparations)Call(p,"Cancel");foreach(var e in detached)Call(e,"Dispose");
    if(storageBundle!=null)storageBundle.Unload(true);
    foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);
    if(extraScene.IsValid())UnityEditor.SceneManagement.EditorSceneManager.CloseScene(extraScene,true);if(scene.IsValid())UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene,true);
    if(previousScene.IsValid())UnityEngine.SceneManagement.SceneManager.SetActiveScene(previousScene);
    foreach(var m in materials)if(m!=null)Object.DestroyImmediate(m);if(mesh!=null)Object.DestroyImmediate(mesh);AssetDatabase.DeleteAsset(assetRoot);
}
