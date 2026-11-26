// Unity Editor bridge method body; paused preparation/ownership checks; no render, dispatch or game initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
@@FIXTURE_KIT@@
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var harmony=Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll").GetType("HarmonyLib.Harmony",true);
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var et=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var rt=a.GetType("FuckThisCulling.RaidState",true);var pt=a.GetType("FuckThisCulling.Engine.StartupPreparation",true);
var gt=a.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);var lt=a.GetType("FuckThisCulling.Engine.CoverageLifecycle",true);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Startup preparation fixture: "+why);}
// Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones preparation consumption reads to the former fallbacks.
var settings=KitSettings(a,("PreservedShadowRadius",1e9f),("PreservedShadowMinDiameter",0f),("DisableHiddenLodGroups",false));
object Engine()
{
    var e=KitEngine(a,1,settings,KitHost(a,null,"D"),null);
    // The kit initializes the full registry; restore the unregistered state this fixture's preparation consumption always ran with.
    KitSet(e,"_core.Registry._open",false);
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
    int steps=0;while(!(bool)KitGet(p,"Complete")){KitCall(p,"Advance",0d);if(++steps>20000)throw new Exception("Preparation did not terminate");}
}
Dictionary<MeshRenderer,int> Slots(object engine)
{
    var result=new Dictionary<MeshRenderer,int>();for(int i=0;i<(int)KitGet(KitRegistry(engine),"Count");i++)result.Add(KitRenderer(engine,i),i);return result;
}
// Registry reads under the former Entry field names; unsupportedRecoveryDriver is the audit lanes' cached driver flag.
object Meta(object engine,int slot,string field)
{
    if(field=="unsupportedRecoveryDriver")return KitUnsupportedDriver(engine,slot);
    var reader=field=="kind"?"Kind":field=="dynamic"?"IsDynamic":field=="sky"?"IsSky":char.ToUpperInvariant(field[0])+field.Substring(1);
    return KitCall(KitRegistry(engine),reader,slot);
}
object Of(object engine,MeshRenderer renderer,string field)=>Meta(engine,Slots(engine)[renderer],field);
object Monolithic(params GameObject[] roots)
{
    var engine=Engine();
    foreach(var hierarchy in roots)foreach(var r in hierarchy.GetComponentsInChildren<MeshRenderer>(true))
    {
        if(r.GetComponentInParent<EFT.Player>(true)!=null||r.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly)continue;
        var filter=r.GetComponent<MeshFilter>();var mats=r.sharedMaterials;
        if(filter==null||filter.sharedMesh==null||mats.Length==0||mats.Any(m=>m==null||m.shader==null))continue;
        KitCallAny(engine,"AddCandidate",r,filter,mats);
    }
    return engine;
}
void Compare(object expected,object actual,string phase)
{
    var left=Slots(expected);var right=Slots(actual);Check(left.Count==right.Count,phase+" candidate count");
    foreach(var pair in left)
    {
        Check(right.ContainsKey(pair.Key),phase+" identity "+pair.Key.name);int other=right[pair.Key];
        foreach(string n in new[]{"loot","interactive","window","body","animator","animation","parent","anchor","anchorParent","mesh"})
            Check(Object.Equals(Meta(expected,pair.Value,n),Meta(actual,other,n)),phase+" nearest "+n+" "+pair.Key.name);
        foreach(string n in new[]{"kind","dynamic","unsupportedRecoveryDriver","sky","matrix","rawBounds"})Check(Meta(expected,pair.Value,n).Equals(Meta(actual,other,n)),phase+" metadata "+n+" "+pair.Key.name);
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
            foreach(var patch in (System.Collections.IEnumerable)KitGet(info,kind))
                result.Add((original,kind,(string)KitGet(patch,"owner"),(MethodInfo)KitGet(patch,"PatchMethod"),(int)KitGet(patch,"index"),(int)KitGet(patch,"priority"),slot++));
        }
    }
    return result;
}
void Drain(System.Collections.IEnumerator work,int maximum=2000000)
{
    int steps=0;try{while(work.MoveNext())if(++steps>maximum)throw new Exception("Preparation iterator did not terminate");}
    finally{(work as IDisposable)?.Dispose();}
}
HashSet<Renderer> RendererSet(object gate,string name)=>(HashSet<Renderer>)KitGet(gate,name);
string[] GateMembership(object gate)
{
    return ((System.Collections.IEnumerable)KitGet(gate,"ShadowGroups")).Cast<object>().Select(group=>
        string.Join(",",((HashSet<Renderer>)KitGet(group,"_details")).Select(r=>r.GetInstanceID()).OrderBy(x=>x))+"|"+
        string.Join(",",((HashSet<Renderer>)KitGet(group,"_shadows")).Select(r=>r.GetInstanceID()).OrderBy(x=>x))+"|"+KitGet(group,"SwitcherChildren")).OrderBy(x=>x).ToArray();
}
void BindIndices(object engine)
{
    var registry=KitRegistry(engine);int count=(int)KitGet(registry,"Count");
    for(int index=0;index<count;index++)KitCall(registry,"Index",index);
}
string[] ShadowMembership(object engine)
{
    var result=new List<string>();var map=(System.Collections.IDictionary)KitGet(KitShadows(engine),"_rendererGroups");
    foreach(System.Collections.DictionaryEntry pair in map)
    foreach(var group in (System.Collections.IEnumerable)pair.Value)
    {
        var source=KitGet(group,"source");string key=source==null?"sibling":string.Join(",",((HashSet<Renderer>)KitGet(source,"_shadows")).Select(r=>r.GetInstanceID()).OrderBy(x=>x));
        result.Add(((MeshRenderer)pair.Key).GetInstanceID()+":"+key+":"+KitGet(group,"linked")+":"+KitGet(group,"visible")+":"+KitGet(group,"shadowKept"));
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
    var patches=PatchSnapshot();var baseline=Monolithic(hierarchy);var prepared=Preparation();KitCall(prepared,"AddScene",scene);
    // Zero budget must still complete just one bounded step, not an entire subtree.
    KitCall(prepared,"Advance",0d);Check(!(bool)KitGet(prepared,"Complete")&&(int)KitGet(prepared,"Timings.Frames")==1,"tiny budget yields immediately");
    Finish(prepared);Check((int)KitGet(prepared,"Timings.Frames")>objects.Count,"explicit-stack walk spans many steps/frames");
    Check((int)KitGet(prepared,"Count")==Slots(baseline).Count,"prepared candidate count matches slow monolithic");
    Check(((System.Collections.IList)KitGet(prepared,"_walker._shadows")).Contains(shadow),"shadow child collected separately without flag changes");
    var consumed=Engine();KitCallAny(consumed,"ConsumePrepared",prepared);Compare(baseline,consumed,"unchanged");
    Check((EFT.Interactive.LootItem)Of(consumed,nearest,"loot")==nestedLoot,"nearest nested loot wins");
    Check((bool)Of(consumed,unsupported,"unsupportedRecoveryDriver"),"unowned animator is unsupported");
    Check((bool)Of(consumed,unsupportedBody,"unsupportedRecoveryDriver")&&(bool)Of(consumed,unsupportedAnimation,"unsupportedRecoveryDriver"),"unowned rigidbody and legacy animation are unsupported");
    foreach(var pair in shaderKinds)Check((byte)Of(consumed,pair.Key,"kind")==pair.Value,"tree/glass loop semantics "+pair.Key.name);
    Check((byte)Of(consumed,deep,"kind")==2,"window ownership overrides material kind");
    foreach(var pair in rendererFlags)Check(pair.Key.enabled==pair.Value.Item1&&pair.Key.forceRenderingOff==pair.Value.Item2&&pair.Key.shadowCastingMode==pair.Value.Item3,"preparation/metadata consumption preserves flags "+pair.Key.name);
    Check(PatchSnapshot().SetEquals(patches),"preparation installs no Harmony patches");Check(KitGetAny(consumed,"_coverageLifecycle")==null,"no lifecycle instance created");
    var mutation=Preparation();KitCall(mutation,"AddRoot",hierarchy.transform,false);Finish(mutation);
    Object.DestroyImmediate(destroyedRenderer.gameObject);var adopt=Node("new rigidbody parent",hierarchy.transform);var adoptedBody=adopt.AddComponent<Rigidbody>();adoptedBody.isKinematic=true;adoptedBody.useGravity=false;plain.transform.SetParent(adopt.transform,true);Object.DestroyImmediate(doomedOwner);
    var activated=Engine();KitCallAny(activated,"ConsumePrepared",mutation);Compare(Monolithic(hierarchy),activated,"activation revalidation");
    Check((Rigidbody)Of(activated,plain,"body")==adoptedBody,"reparent uses current rigidbody owner");
    Check(!(bool)Of(activated,destroyedOwnerRenderer,"dynamic"),"destroyed sole owner returns to static");
    Check((int)KitGet(mutation,"Count")==0&&(bool)KitGet(mutation,"Cancelled"),"consumption releases prepared state");
    // Newly loaded location scenes can join a preparation, including after its first completion.
    var streaming=Preparation();KitCall(streaming,"AddScene",scene);Finish(streaming);int before=(int)KitGet(streaming,"Count");
    extraScene=UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Additive);UnityEngine.SceneManagement.SceneManager.SetActiveScene(extraScene);
    Check(UnityEditor.SceneManagement.EditorSceneManager.SaveScene(extraScene,assetRoot+"/Locations/Extra.unity"),"extra Locations scene saved");var extra=Renderer("new location scene");KitCall(streaming,"AddScene",extraScene);Check(!(bool)KitGet(streaming,"Complete"),"new scene resumes completed preparation");Finish(streaming);Check((int)KitGet(streaming,"Count")==before+1,"new scene candidates included");
    var cancel=Preparation();KitCall(cancel,"AddRoot",hierarchy.transform,false);KitCall(cancel,"Advance",0d);KitCall(cancel,"Cancel");
    Check((bool)KitGet(cancel,"Cancelled")&&(int)KitGet(cancel,"Count")==0,"cancel discards candidates");
    foreach(string n in new[]{"_stack","_scenes","_sceneHandles","_roots","_candidates","_shadows","_seen"})Check((int)KitGet(KitGet(cancel,"_walker."+n),"Count")==0,"cancel clears "+n);
    KitCall(cancel,"AddRoot",hierarchy.transform,false);KitCall(cancel,"AddScene",scene);KitCall(cancel,"Advance",2d);Check((int)KitGet(cancel,"Count")==0,"cancelled state cannot resume");
    // The production readiness helper never uses a missing optional countdown contract
    // as permission to start early; Started remains independently available.
    Check((bool)KitCall(rt,"ActivationWindow",true,false,false,false),"Started fallback without countdown types");
    Check(!(bool)KitCall(rt,"ActivationWindow",false,true,false,true),"missing countdown types cannot activate Running");
    Check(!(bool)KitCall(rt,"ActivationWindow",false,true,true,false),"Running outside countdown rejected");
    Check((bool)KitCall(rt,"ActivationWindow",false,true,true,true),"Running countdown accepted");

    var layout=Activator.CreateInstance(a.GetType("FuckThisCulling.PerfectCulling.PcLayout",true),true);
    var worker=((FieldInfo)KitGet(layout,"Threads")).DeclaringType;var switcher=((FieldInfo)KitGet(layout,"SwitcherRenderers")).DeclaringType;
    bool workerBefore=(bool)KitStatic(worker,"disableWorkThread"),switcherBefore=(bool)KitStatic(switcher,"AllowRuntimeUpdate");
    void UnchangedGates()=>Check((bool)KitStatic(worker,"disableWorkThread")==workerBefore&&(bool)KitStatic(switcher,"AllowRuntimeUpdate")==switcherBefore,"preparation preserves both native global gates");
    var handoff=gt.GetMethod("HandoffGeometry",flags);var componentType=handoff.GetParameters()[1].ParameterType.GetElementType();
    var groupType=componentType.GetField("bakeGroups",flags).FieldType.GetElementType();
    var gateRoot=Node("prepared PC topology");var component=(Behaviour)gateRoot.AddComponent(componentType);component.enabled=false;
    var pcDetail=Renderer("prepared PC detail",gateRoot.transform);var pcProxy=Renderer("prepared PC proxy",gateRoot.transform);var pcShadow=Renderer("prepared PC shadow",gateRoot.transform);pcShadow.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
    var group=Activator.CreateInstance(groupType,true);KitSet(group,"renderers",new Renderer[]{pcDetail,pcShadow});KitSet(group,"runtimeProxies",new Renderer[]{pcProxy});
    var nativeGroups=Array.CreateInstance(groupType,1);nativeGroups.SetValue(group,0);KitSet(component,"bakeGroups",nativeGroups);
    var detailFlags=(pcDetail.enabled,pcDetail.forceRenderingOff,pcShadow.enabled,pcShadow.forceRenderingOff,pcProxy.enabled,pcProxy.forceRenderingOff);
    var gate=Activator.CreateInstance(gt,true);Drain((System.Collections.IEnumerator)KitCall(gate,"PrepareTopology"));
    var monolithicGate=Activator.CreateInstance(gt,true);KitCall(monolithicGate,"Discover");
    foreach(string n in new[]{"Owned","Proxies","ShadowLods"})Check(RendererSet(gate,n).SetEquals(RendererSet(monolithicGate,n)),"sliced/monolithic gate "+n+" parity");
    Check(GateMembership(gate).SequenceEqual(GateMembership(monolithicGate)),"sliced/monolithic PC shadow topology parity");
    Check(RendererSet(gate,"Owned").Contains(pcDetail)&&RendererSet(gate,"Proxies").Contains(pcProxy)&&RendererSet(gate,"ShadowLods").Contains(pcShadow),"prepared fixture topology actually discovered");
    Check(!(bool)KitGet(gate,"IsOff")&&!component.enabled,"topology preparation never acquires gate or enables writer");UnchangedGates();
    var snapshotStorage=KitGet(gate,"_preparedSnapshot");Check(snapshotStorage!=null,"snapshot dictionary storage allocated during preparation");
    foreach(string n in new[]{"_writers","_renderers","_groups","_lightAutocull"})
        Check((int)KitGet(KitGet(snapshotStorage,n),"Count")==0,"preparation does not snapshot current native flags early: "+n);
    for(int stop=0;stop<8;stop++)
    {
        var p=Preparation();var cancelledGate=Activator.CreateInstance(gt,true);KitSet(p,"_gate",cancelledGate);
        var work=(System.Collections.IEnumerator)KitCall(cancelledGate,"PrepareTopology");KitSet(p,"_runtimeWork",work);
        for(int step=0;step<stop;step++)if(!work.MoveNext())break;
        KitCall(p,"Cancel");
        Check(!(bool)KitGet(cancelledGate,"TopologyValid")&&!(bool)KitGet(cancelledGate,"IsOff")&&RendererSet(cancelledGate,"Owned").Count==0,"cancel topology phase "+stop+" releases cached ownership");
        UnchangedGates();
    }
    var cancelReady=Preparation();var readyGate=Activator.CreateInstance(gt,true);KitSet(cancelReady,"_gate",readyGate);
    Drain((System.Collections.IEnumerator)KitCall(readyGate,"PrepareTopology"));KitCall(cancelReady,"Cancel");
    Check(KitGet(readyGate,"_preparedSnapshot")==null&&RendererSet(readyGate,"Owned").Count==0,"cancel ready topology releases snapshot storage");UnchangedGates();
    var preparedShadows=Preparation();KitCall(preparedShadows,"AddRoot",gateRoot.transform,false);Finish(preparedShadows);
    var shadowPreparedEngine=Engine();KitUseGate(shadowPreparedEngine,gate);KitCallAny(shadowPreparedEngine,"ConsumePrepared",preparedShadows);BindIndices(shadowPreparedEngine);KitCall(KitDisabledLods(shadowPreparedEngine),"BeginShadowTopology");
    Drain((System.Collections.IEnumerator)KitCallAny(shadowPreparedEngine,"PrepareShadowLods"));
    var shadowReferenceEngine=Monolithic(gateRoot);KitUseGate(shadowReferenceEngine,gate);BindIndices(shadowReferenceEngine);KitCallAny(shadowReferenceEngine,"InitializeShadowLods");
    Check(ShadowMembership(shadowPreparedEngine).SequenceEqual(ShadowMembership(shadowReferenceEngine)),"prepared shadow membership/counters match monolithic");
    Check(KitStat(KitShadows(shadowPreparedEngine),"ShadowLodWrites")==0,"prepared shadow topology performs zero renderer writes");
    Check(pcDetail.enabled==detailFlags.Item1&&pcDetail.forceRenderingOff==detailFlags.Item2&&pcShadow.enabled==detailFlags.Item3&&pcShadow.forceRenderingOff==detailFlags.Item4&&pcProxy.enabled==detailFlags.Item5&&pcProxy.forceRenderingOff==detailFlags.Item6,"gate/bounds/shadow preparation preserves exact flags");

    // Cancel before resolution, during resolution, before the first patch, during
    // coverage and topology patch installation, and after every hook is installed.
    // Capture immediately before each preparation without a warm-up installation.
    string coverageOwner=(string)KitStatic(lt,"HarmonyId");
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
                foreignTarget=((MethodInfo[])KitCall(lt,"ResolveTopologyTargets"))[0];
                foreignHooks=Activator.CreateInstance(harmony,new object[]{foreignOwner});
                var callback=Activator.CreateInstance(harmony.Assembly.GetType("HarmonyLib.HarmonyMethod",true),new object[]{lt.GetMethod("OnTopologyMutation",statics)});
                harmony.GetMethods(flags).Single(method=>method.Name=="Patch"&&method.GetParameters().Length==5)
                    .Invoke(foreignHooks,new object[]{foreignTarget,null,callback,null,null});
            }
            var hookBaseline=PatchSnapshot();
            Check(!hookBaseline.Any(patch=>patch.owner==coverageOwner),"cancel hook phase "+stop+" starts without an existing coverage owner");
            if(stop=="Installed")Check(hookBaseline.Any(patch=>patch.owner==foreignOwner),"foreign owner baseline contains the shared callback");
            var p=Preparation();var router=KitCall(lt,"Prepare");KitSet(p,"_hooks",router);
            int steps=0;
            while(stop!="Created")
            {
                bool more=(bool)KitCall(router,"InstallStep");steps++;
                if(stop=="Resolving"&&KitGet(router,"_resolution")!=null)break;
                if(stop=="Resolved"&&KitGet(router,"_installation")!=null)break;
                if(stop=="Patching"&&KitGet(router,"_installation")!=null&&steps>1)
                {KitCall(router,"InstallStep");break;}
                if(stop=="Installed"&&!more)break;
                if(stop=="TopologyPatching"&&(int)KitGet(router,"_topologyIndex")>0)break;
                if(steps>2000000)throw new Exception("Hook installation failed to settle");
            }
            var installedPatches=PatchSnapshot();
            if(stop=="Patching"||stop=="TopologyPatching"||stop=="Installed")
                Check(installedPatches.Any(patch=>patch.owner==coverageOwner),"cancel hook phase "+stop+" has installed owned patches");
            if(stop=="Installed")
                foreach(var target in (MethodInfo[])KitCall(lt,"ResolveTopologyTargets"))
                    Check(installedPatches.Any(patch=>patch.original.Equals(target)&&patch.owner==coverageOwner&&patch.kind=="Postfixes"),"prepared router installs PC topology/writer journal "+target.DeclaringType.Name+"."+target.Name);
            KitCall(p,"Cancel");Check(KitGet(router,"_harmony")==null&&KitGet(router,"_resolution")==null,"cancel hook phase "+stop+" releases router/resolver");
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
    var journal=Preparation();KitCall(journal,"AddRoot",journalRoot.transform,false);Finish(journal);
    var hookRouter=KitCall(lt,"Prepare");KitSet(journal,"_hooks",hookRouter);
    int installs=0;while((bool)KitCall(hookRouter,"InstallStep"))if(++installs>2000000)throw new Exception("Hook installation failed to terminate");
    var latePcDetail=Renderer("late journaled PC detail",gateRoot.transform);
    KitSet(group,"renderers",new Renderer[]{pcDetail,pcShadow,latePcDetail});
    Check(!RendererSet(gate,"Owned").Contains(latePcDetail),"prepared topology does not invent later native membership");
    KitCall(gt,"TopologyChanged");
    var lateOwner=journalRoot.AddComponent<EFT.Interactive.LootItem>();
    bool journalEnabled=journalRenderer.enabled,journalForced=journalRenderer.forceRenderingOff;
    KitCall(hookRouter,"Before",lateOwner,false);KitCall(hookRouter,"After",lateOwner,true);
    var retainedCandidates=KitGet(journal,"_walker._candidates");int retainedCount=(int)KitGet(journal,"Count");
    int topologyBefore=(int)KitStatic(gt,"TopologyGeneration");
    for(int churn=0;churn<24;churn++)
    {
        var spawn=Node("bot-like loot "+churn,journalRoot.transform);var spawnedOwner=spawn.AddComponent<EFT.Interactive.LootItem>();
        Renderer("spawned loot detail "+churn,spawn.transform);var light=spawn.AddComponent<Light>();var culling=spawn.AddComponent<CullingLightObject>();
        KitCall(hookRouter,"After",spawnedOwner,true);
        KitCall(gt,"RecordTopologyMutation",culling,"Start");
        KitCall(gt,"RecordTopologyMutation",light,"OnDestroy");
        KitCall(gt,"RecordTopologyMutation",spawnedOwner,"Init");
        Check((int)KitStatic(gt,"TopologyGeneration")==topologyBefore,"Locations scene membership alone never classifies non-bake culling/light/loot as map topology "+churn);
        KitCall(hookRouter,"Before",lateOwner,false);journalRenderer.transform.localPosition+=Vector3.right;KitCall(hookRouter,"After",lateOwner,false);
        if((churn&1)==0){KitCall(hookRouter,"Before",spawnedOwner,true);Object.DestroyImmediate(spawn);}
        Drain((System.Collections.IEnumerator)KitCall(journal,"RevalidateOwners"));
        Check(!((bool)KitGet(journal,"Cancelled"))&&ReferenceEquals(retainedCandidates,KitGet(journal,"_walker._candidates"))&&(int)KitGet(journal,"Count")>=retainedCount,"continuous owner/loot/light churn retains preparation "+churn);
    }
    Check((int)KitStatic(gt,"TopologyGeneration")==topologyBefore,"non-bake CullingObject/light lifetimes never dirty map topology");
    var doorRoot=Node("door churn",journalRoot.transform);doorRoot.AddComponent<BoxCollider>();var doorOwner=doorRoot.AddComponent<EFT.Interactive.WorldInteractiveObject>();doorOwner.enabled=false;
    var doorDetail=Renderer("door churn detail",doorRoot.transform);
    var windowRoot=Node("window churn",journalRoot.transform);var windowOwner=windowRoot.AddComponent<EFT.Interactive.WindowBreaker>();windowOwner.enabled=false;Renderer("window churn detail",windowRoot.transform);
    var botRoot=Node("spawned bot exclusion",journalRoot.transform);botRoot.AddComponent<EFT.Player>();var botLoot=botRoot.AddComponent<EFT.Interactive.LootItem>();Renderer("bot gear excluded",botRoot.transform);
    var removedRoot=Node("removed owner only",journalRoot.transform);var removedOwner=removedRoot.AddComponent<EFT.Interactive.LootItem>();Renderer("surviving former loot mesh",removedRoot.transform);
    foreach(var changedOwner in new Component[]{doorOwner,windowOwner,botLoot,removedOwner})KitCall(hookRouter,"After",changedOwner,true);
    Drain((System.Collections.IEnumerator)KitCall(journal,"RevalidateOwners"));
    KitCall(hookRouter,"Before",removedOwner,true);Object.DestroyImmediate(removedOwner);
    for(int move=0;move<16;move++)
    {
        KitCall(hookRouter,"Before",doorOwner,false);doorDetail.transform.localPosition+=Vector3.forward;KitCall(hookRouter,"After",doorOwner,false);
        KitCall(hookRouter,"Before",windowOwner,false);KitCall(hookRouter,"After",windowOwner,false);
    }
    KitCall(hookRouter,"After",lateOwner,false);
    Check((bool)KitGet(journal,"OwnersDirty")&&journalRenderer.enabled==journalEnabled&&journalRenderer.forceRenderingOff==journalForced,"inert router journals owner mutation without engine/renderer writes");
    Drain((System.Collections.IEnumerator)KitCall(journal,"RevalidateOwners"));
    Check(!(bool)KitGet(journal,"OwnersDirty"),"journal consumed by sliced owner revalidation");
    var journalEngine=Engine();KitCallAny(journalEngine,"ConsumePrepared",journal);
    Check((EFT.Interactive.LootItem)Of(journalEngine,journalRenderer,"loot")==lateOwner,"journal revalidation discovers a new same-parent owner");
    Compare(Monolithic(journalRoot),journalEngine,"journal owner revalidation");
    Check(PatchSnapshot().SetEquals(patches),"consumption/cancellation releases router hooks");
    Check(!(bool)KitGet(gate,"TopologyValid"),"PC topology journal invalidates prepared generation");
    KitCall(gate,"Discover");Check((bool)KitGet(gate,"TopologyValid"),"dirty topology forces monolithic rediscovery before use");UnchangedGates();
    Check(ReferenceEquals(retainedCandidates,KitGet(journal,"_walker._candidates")),"gate-only rediscovery never replaces map candidate storage");
    Check(RendererSet(gate,"Owned").Contains(latePcDetail)&&latePcDetail.enabled&&!latePcDetail.forceRenderingOff,"dirty rediscovery includes new detail without renderer writes");
    var latePcProxy=Renderer("late journaled PC proxy",gateRoot.transform);
    var gateMaintenance=Preparation();KitCall(gateMaintenance,"AddRoot",gateRoot.transform,false);Finish(gateMaintenance);KitSet(gateMaintenance,"_gate",gate);
    var retainedGateCandidates=KitGet(gateMaintenance,"_walker._candidates");int retainedGateCount=(int)KitGet(gateMaintenance,"Count");
    KitSet(group,"runtimeProxies",new Renderer[]{pcProxy,latePcProxy});
    KitCall(gt,"RecordTopologyMutation",group,"CreateRuntimeProxies");
    Check(!(bool)KitGet(gate,"TopologyValid"),"genuine map bake-group membership dirties gate topology");
    Drain((System.Collections.IEnumerator)KitCall(gateMaintenance,"RefreshSteps"));
    Check((bool)KitGet(gate,"TopologyValid")&&RendererSet(gate,"Proxies").Contains(latePcProxy)&&!RendererSet(gate,"Proxies").Contains(latePcDetail),"production refresh cursor adds a distinct proxy without reclassifying a declared detail");
    Check(ReferenceEquals(retainedGateCandidates,KitGet(gateMaintenance,"_walker._candidates"))&&(int)KitGet(gateMaintenance,"Count")==retainedGateCount&&(string)KitGet(gateMaintenance,"Phase")=="Ready","map bake refresh redoes only gate topology, retaining map/owners/candidates");
    // A refresh must still reject genuinely contradictory native membership.
    // In particular, changing a detail to a proxy requires removing its detail
    // declaration as well; scene rediscovery must not silently choose a winner.
    bool overlapRejected=false;
    try
    {
        KitSet(group,"runtimeProxies",new Renderer[]{pcProxy,latePcProxy,latePcDetail});
        KitCall(gt,"RecordTopologyMutation",group,"CreateRuntimeProxies");
        Drain((System.Collections.IEnumerator)KitCall(gateMaintenance,"RefreshSteps"));
    }
    catch(InvalidOperationException error)
    {
        if(!error.Message.StartsWith("Ambiguous PC detail/proxy ownership:",StringComparison.Ordinal))throw;
        overlapRejected=true;
    }
    finally
    {
        KitSet(group,"runtimeProxies",new Renderer[]{pcProxy,latePcProxy});
        KitCall(gt,"RecordTopologyMutation",group,"CreateRuntimeProxies");
        Drain((System.Collections.IEnumerator)KitCall(gateMaintenance,"RefreshSteps"));
    }
    Check(overlapRejected&&(bool)KitGet(gate,"TopologyValid"),"genuine detail/proxy overlap is rejected and valid gate-only refresh recovers");
    // PerfectCullingCrossSceneSampler.Start/OnDestroy only wire/tear down worker, camera and grid-switcher state (never bake groups,
    // renderers or switchers), so the FPS camera's sampler start must not redo GateTopology/ShadowTopology: only the prepared writer arrays refresh.
    var samplerHost=Node("late FPS camera sampler",gateRoot.transform);var lateSampler=(Behaviour)samplerHost.AddComponent(worker);
    int generationBeforeSampler=(int)KitStatic(gt,"TopologyGeneration");
    int writersBeforeSampler=(int)KitStatic(gt,"WriterGeneration");
    var ownedBeforeSampler=new HashSet<Renderer>(RendererSet(gate,"Owned"));
    KitCall(gate,"RefreshPreparedWriters"); // Earlier fixture lifecycle events may already have bumped WriterGeneration; settle once, then require a no-op.
    Check(!(bool)KitCall(gate,"RefreshPreparedWriters")&&!((System.Collections.IEnumerable)KitGet(gate,"_preparedSamplers")).Cast<object>().Contains(lateSampler),"prepared writers are current and predate the late sampler");
    KitCall(gt,"RecordTopologyMutation",lateSampler,"Start");
    Check((int)KitStatic(gt,"TopologyGeneration")==generationBeforeSampler&&(bool)KitGet(gate,"TopologyValid"),"sampler Start on an unchanged layout never invalidates map topology");
    Check((int)KitStatic(gt,"WriterGeneration")==writersBeforeSampler+1,"sampler Start marks the prepared camera/sampler arrays stale");
    Check((bool)KitCall(gate,"RefreshPreparedWriters")&&((System.Collections.IEnumerable)KitGet(gate,"_preparedSamplers")).Cast<object>().Contains(lateSampler),"stale writer refresh re-discovers the late sampler cheaply");
    Check(!(bool)KitCall(gate,"RefreshPreparedWriters")&&RendererSet(gate,"Owned").SetEquals(ownedBeforeSampler)&&(bool)KitGet(gate,"TopologyValid"),"writer refresh is idempotent and leaves bake membership untouched");
    KitCall(gt,"RecordTopologyMutation",lateSampler,"OnDestroy");
    Check((int)KitStatic(gt,"TopologyGeneration")==generationBeforeSampler&&(bool)KitGet(gate,"TopologyValid"),"sampler OnDestroy never invalidates map topology");
    // Active D: a sampler started during handoff joins snapshot.Writers without touching topology, and the prepared arrays
    // are refreshable before Restore's PauseDrain (which calls RefreshPreparedWriters first) so its later jobs are drained.
    var previousActive=KitStatic(gt,"_activeGate");
    var handoffGate=Activator.CreateInstance(gt,true);Drain((System.Collections.IEnumerator)KitCall(handoffGate,"PrepareTopology"));
    var activeSnapshot=Activator.CreateInstance(gt.GetNestedType("Snapshot",BindingFlags.NonPublic),true);
    try
    {
        KitSet(handoffGate,"_snapshot",activeSnapshot);KitSet(gt,"_activeGate",handoffGate);
        var handoffSamplerHost=Node("sampler started during active D",gateRoot.transform);var handoffSampler=(Behaviour)handoffSamplerHost.AddComponent(worker);
        KitCall(handoffGate,"RefreshPreparedWriters");
        KitCall(gt,"RecordTopologyMutation",handoffSampler,"Start");
        Check(((System.Collections.IDictionary)KitGet(activeSnapshot,"_writers")).Contains(handoffSampler)&&(bool)KitGet(handoffGate,"TopologyValid"),"active-D sampler Start joins snapshot writers without invalidating topology");
        Check(!((System.Collections.IEnumerable)KitGet(handoffGate,"_preparedSamplers")).Cast<object>().Contains(handoffSampler),"active-D prepared sampler array is stale until refreshed");
        Check((bool)KitCall(handoffGate,"RefreshPreparedWriters")&&((System.Collections.IEnumerable)KitGet(handoffGate,"_preparedSamplers")).Cast<object>().Contains(handoffSampler),"refresh before Restore drain includes the active-D sampler");
    }
    finally { KitSet(gt,"_activeGate",previousActive);KitSet(handoffGate,"_snapshot",null); }
    // Genuine membership changes still invalidate: cross-scene group/switcher lifecycle and bake-group renderer lists.
    KitCall(gt,"RecordTopologyMutation",component,"Start");
    Check((int)KitStatic(gt,"TopologyGeneration")==generationBeforeSampler+1&&!(bool)KitGet(gate,"TopologyValid")&&
        ((string)KitStatic(gt,"TopologyMutationSource")).EndsWith(".Start",StringComparison.Ordinal),"cross-scene group Start on the map still invalidates topology with its source");
    Drain((System.Collections.IEnumerator)KitCall(gate,"PrepareTopology"));
    Check((bool)KitGet(gate,"TopologyValid"),"topology revalidates after a genuine group lifecycle change");
    KitCall(gt,"RecordTopologyMutation",group,"PushRuntimeRenderer");
    Check((int)KitStatic(gt,"TopologyGeneration")==generationBeforeSampler+2&&!(bool)KitGet(gate,"TopologyValid")&&
        ((string)KitStatic(gt,"TopologyMutationSource")).Contains("PushRuntimeRenderer"),"bake-group renderer-list change still invalidates topology after sampler lifecycle events");
    Drain((System.Collections.IEnumerator)KitCall(gate,"PrepareTopology"));
    Check((bool)KitGet(gate,"TopologyValid"),"topology revalidates after a genuine bake-group change");
    var lootPass=Preparation();KitCall(lootPass,"AddRoot",gateRoot.transform,false);Finish(lootPass);int beforeLoot=(int)KitGet(lootPass,"Count");
    Check(!(bool)KitCall(lootPass,"BeginLootPass",false)&&!(bool)KitGet(lootPass,"_lootScanned"),"loot scan cannot run before spawn readiness");
    Check((bool)KitCall(lootPass,"BeginLootPass",true)&&!(bool)KitGet(lootPass,"Complete"),"post-spawn loot pass resumes completed map preparation");
    KitCall(lootPass,"Advance",0d);Check(!(bool)KitGet(lootPass,"_lootScanned"),"loot snapshot/traversal yields with zero budget");
    Finish(lootPass);Check((bool)KitGet(lootPass,"_lootScanned")&&(int)KitGet(lootPass,"Count")>=beforeLoot&&!(bool)KitCall(lootPass,"BeginLootPass",true),"loot pass completes once, before consumption");
    var cancelLoot=Preparation();KitCall(cancelLoot,"BeginLootPass",true);KitCall(cancelLoot,"Advance",0d);KitCall(cancelLoot,"Cancel");
    Check(KitGet(cancelLoot,"_lootWork")==null&&!(bool)KitGet(cancelLoot,"OwnersDirty"),"cancel loot phase releases work/journal");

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
                // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones PrepareRuntime reads to the former fallbacks.
                var storageSettings=KitSettings(a,("FlipDepthY",false),("GpuTimers",false),("SmallObjectDistanceCull",false),("PreservedShadowRadius",1e9f),("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),
                    ("DynamicReserve",8),("BoundsScale",1.05f),("BoundsPadding",.75f),("StaticBoundsPadding",-1f),("PreservedShadowMinDiameter",0f),("SmallObjectDiameter",1f),("SmallObjectDistance",100f),
                    ("DisableHiddenLodGroups",false),("OrientedBounds",false),("DepthBiasMaxMetres",0f),("DetailPolicy","Conservative"),("DetailDistance",100f),("DetailDiameter",2f),("DetailVisibleArea",4f),("HeldGlimpseArea",8f));
                var storageHost=KitHost(a,null,"D");
                var p=Preparation();KitCall(p,"AddRoot",gateRoot.transform,false);Finish(p);
                var resourceGate=Activator.CreateInstance(gt,true);
                var staged=Activator.CreateInstance(et,flags,null,new object[]{storageHost,storageSettings,null,storageCamera,compute,resourceGate},null);detached.Add(staged);KitSet(p,"_staged",staged);
                var router=KitCall(lt,"Prepare");KitSet(p,"_hooks",router);
                var work=(System.Collections.IEnumerator)KitCallAny(staged,"PrepareRuntime",p);KitSet(p,"_runtimeWork",work);
                int steps=0;bool reached=false;
                while(work.MoveNext())
                {
                    if(phase!="ReadyStorage"&&(string)KitGet(p,"Phase")==phase){reached=true;break;}
                    if(++steps>2000000)throw new Exception("Detached engine preparation failed to settle");
                }
                Check(reached||phase=="ReadyStorage","reaches cancellable "+phase+" phase");
                Check(storageCamera.GetCommandBuffers(UnityEngine.Rendering.CameraEvent.BeforeReflections).Length==0,"preparation never attaches command buffer at "+phase);
                if(phase=="ReadyStorage")
                {
                    var replacementObject=Node("replacement gameplay camera");var replacement=replacementObject.AddComponent<Camera>();
                    replacement.enabled=false;replacement.renderingPath=RenderingPath.DeferredShading;
                    var oldEntries=KitGet(staged,"_core.Registry._records");var oldBounds=KitGet(KitPipeline(staged),"_bounds");var oldBoxes=KitGet(staged,"_core.Boxes._boxes");
                    Check(!(bool)KitCall(staged,"PreparedCameraObjectMatches",replacement),"different gameplay camera identity detected");
                    Drain((System.Collections.IEnumerator)KitCall(staged,"RefreshPreparedCameraSteps",replacement));
                    Check((bool)KitCall(staged,"PreparedCameraObjectMatches",replacement)&&ReferenceEquals(oldEntries,KitGet(staged,"_core.Registry._records"))&&ReferenceEquals(oldBounds,KitGet(KitPipeline(staged),"_bounds"))&&ReferenceEquals(oldBoxes,KitGet(staged,"_core.Boxes._boxes")),"camera replacement refreshes only camera/GPU hierarchy, not registration/storage");
                    Check(replacement.GetCommandBuffers(UnityEngine.Rendering.CameraEvent.BeforeReflections).Length==0,"camera refresh remains detached until commit");
                    replacement.cullingMask^=1;
                    Check((bool)KitCall(staged,"PreparedCameraObjectMatches",replacement)&&!(bool)KitCall(staged,"PreparedCameraMatches",replacement),"same-camera layout change is distinct from camera replacement");
                }
                KitCall(p,"Cancel");storageChecks++;
                Check((bool)KitGet(staged,"_disposed")&&KitGet(KitPipeline(staged),"_bounds")==null&&KitGet(KitPipeline(staged),"_info")==null&&KitGet(KitPipeline(staged),"_renderCommands")==null,"cancel "+phase+" releases engine buffers/commands");
                Check((int)KitGet(KitGet(KitPipeline(staged),"_levels"),"Count")==0&&KitGet(router,"_harmony")==null,"cancel "+phase+" releases RTs/router");
                foreach(var slot in (System.Collections.IEnumerable)KitGet(KitPipeline(staged),"_slots"))if(slot!=null)Check(KitGet(slot,"buffer")==null&&(IntPtr)KitGet(slot,"packet")==IntPtr.Zero,"cancel "+phase+" releases readback slot");
                Check(PatchSnapshot().SetEquals(patches),"cancel "+phase+" restores patch set");UnchangedGates();
            }
        }
    }
    Check(PatchSnapshot().SetEquals(patches),"all preparation paths restore patch set");
    return "STARTUP_PREPARATION_FIXTURE_PASS checks="+checks+"; owner/static mesh/matrix/bounds parity; continuous bot-like loot/light churn retains preparation with dirty-only revalidation; non-map CullingObject events do not invalidate map topology; gate-only dirty rediscovery retains candidates; camera replacement retains registry/bounds storage; inert hook router; post-spawn once-only loot pass; Started fallback/countdown readiness; zero preparation renderer/global-gate writes; phase cancellation restores hooks/storage. Optional storage cancellation phases="+storageChecks+", shader cases="+shaderCases+". No render/dispatch/live raid or performance claim.";
}
finally
{
    foreach(var p in preparations)KitCall(p,"Cancel");foreach(var e in detached)KitDispose(e);
    if(storageBundle!=null)storageBundle.Unload(true);
    foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);
    if(extraScene.IsValid())UnityEditor.SceneManagement.EditorSceneManager.CloseScene(extraScene,true);if(scene.IsValid())UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene,true);
    if(previousScene.IsValid())UnityEngine.SceneManagement.SceneManager.SetActiveScene(previousScene);
    foreach(var m in materials)if(m!=null)Object.DestroyImmediate(m);if(mesh!=null)Object.DestroyImmediate(mesh);AssetDatabase.DeleteAsset(assetRoot);
}
