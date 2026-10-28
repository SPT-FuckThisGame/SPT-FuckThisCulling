// Run through Invoke-Bridge.ps1 after building the candidate DLL, in already-paused Play mode.
// Exercises production post-drain handoff on fixture-owned groups and properly registered native lights.
// Never runs the global PC gate, native manager Update/job, camera render, scene step or GPU work.
if(!EditorApplication.isPlaying||!EditorApplication.isPaused)throw new Exception("PC light fixture requires already-paused Play mode.");
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags staticFlags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var gt=assembly.GetType("FuckThisCulling.PcGeometryGate",true);var snapshotType=gt.GetNestedType("Snapshot",BindingFlags.NonPublic);
var layout=Activator.CreateInstance(gt.GetNestedType("Layout",BindingFlags.NonPublic),true);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
void Set(object o,string n,object value)=>o.GetType().GetField(n,flags).SetValue(o,value);
object Call(object o,string n,params object[] args)=>o.GetType().GetMethod(n,flags).Invoke(o,args);
object StaticCall(string n,params object[] args)=>gt.GetMethod(n,staticFlags).Invoke(null,args);
var worker=((FieldInfo)Get(layout,"Threads")).DeclaringType;var switcher=((FieldInfo)Get(layout,"SwitcherRenderers")).DeclaringType;
object StaticValue(Type t,string n)=>t.GetField(n,staticFlags)?.GetValue(null)??t.GetProperty(n,staticFlags)?.GetValue(null)??throw new Exception("Missing native static flag "+n);
bool WorkerFlag()=>(bool)StaticValue(worker,"disableWorkThread");bool SwitcherFlag()=>(bool)StaticValue(switcher,"AllowRuntimeUpdate");
bool originalWorker=WorkerFlag(),originalSwitchers=SwitcherFlag();
var nativeWorkerField=typeof(CullingObject).GetField("_setComponentsEnabledWorker",flags);
if(nativeWorkerField==null||nativeWorkerField.FieldType!=typeof(System.Collections.IEnumerator))throw new Exception("Unsupported native component worker field.");
System.Collections.IEnumerator NativeWorker(CullingObject c)=>(System.Collections.IEnumerator)nativeWorkerField.GetValue(c);
var manager=CullingManager.Instance;
if(manager==null||manager.IsOpticEnabled())throw new Exception("PC light fixture needs an existing native manager without active optic override; no globals will be changed.");
manager.FinishCullingJob();
var data=(CullingManager.CullingObjectData[])Get(manager,"_objectsData");var active=(List<int>)Get(manager,"_activeSpheresIndices");
if(data==null||active.Count>9980)throw new Exception("Insufficient native registration capacity for controlled fixture.");
bool managerEnabled=manager.enabled;var originalActive=new HashSet<int>(active);
var objects=new List<GameObject>();var registered=new List<CullingObject>();var slots=new List<int>();var gates=new List<object>();
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("PC light fixture: "+why);}
GameObject NewObject(string name){var go=new GameObject("HiZ PC light fixture "+name);go.SetActive(false);objects.Add(go);return go;}
CullingObject Native(string name,bool light,bool derived=false,bool advanced=false)
{
    manager.FinishCullingJob();
    var go=NewObject(name);if(light){var lamp=go.AddComponent<Light>();lamp.intensity=.75f;lamp.range=8;lamp.shadows=LightShadows.Soft;}
    if(advanced){go.AddComponent<MeshFilter>();go.AddComponent<MeshRenderer>();var area=go.AddComponent<AreaLight>();area.enabled=false;area.m_Intensity=.75f;}
    CullingObject c=advanced?(CullingObject)go.AddComponent<CullingAdvancedLightObject>():light?(CullingObject)go.AddComponent(derived?typeof(CullingLightObjectInverse):typeof(CullingLightObject)):go.AddComponent<CullingObject>();
    c._transform=go.transform;c._componentsToTurnOff=new List<Component>();c._gameObjectsToTurnOff=new List<GameObject>();
    if(advanced){var l=(CullingAdvancedLightObject)c;l._light=go.GetComponent<AreaLight>();l._fadeStartDistance=10;l._fadeEndDistance=20;l._maxLightIntensity=.75f;l._isControlledByLampController=true;}
    // Register before activation, so even Awake/OnDestroy paths can never touch a borrowed/default slot.
    c.Start();int index=c.Index;
    if(index<0||index>=data.Length||!ReferenceEquals(data[index].CullingObject,c))throw new Exception("Native registration failed; unsafe fixture lifecycle refused.");
    registered.Add(c);slots.Add(index);go.SetActive(true);
    if(light){var l=(CullingLightObject)c;l._light=go.GetComponent<Light>();l._fadeStartDistance=10;l._fadeEndDistance=20;l.CullDistance=20;l.CacheLightSqrDistances();l.CacheShadowSqrDistances();}
    c.CullByDistanceOnly=false;manager.UpdateCullingSettings(c,index);c.IsVisible=false;c.IsAutocullVisible=false;return c;
}
var handoff=gt.GetMethod("HandoffGeometry",flags);var componentType=handoff.GetParameters()[1].ParameterType.GetElementType();
var switcherType=handoff.GetParameters()[2].ParameterType.GetElementType();var groupType=componentType.GetField("bakeGroups",flags).FieldType.GetElementType();
Array Typed(Type element,params object[] values){var a=Array.CreateInstance(element,values.Length);for(int i=0;i<values.Length;i++)a.SetValue(values[i],i);return a;}
object Group(CullingObject[] lights,Renderer[] renderers=null)
{
    var g=Activator.CreateInstance(groupType,true);Set(g,"cullingLightObjects",lights);Set(g,"renderers",renderers);Set(g,"isGroupEnabled",false);return g;
}
Component Component(params object[] groups)
{
    var go=NewObject("bake owner");var c=go.AddComponent(componentType);((Behaviour)c).enabled=false;Set(c,"bakeGroups",Typed(groupType,groups));return c;
}
object Gate()
{
    var gate=Activator.CreateInstance(gt,true);var saved=Activator.CreateInstance(snapshotType,true);
    Set(saved,"WorkerDisabled",WorkerFlag());Set(saved,"SwitchersAllowed",SwitcherFlag());Set(gate,"snapshot",saved);gates.Add(gate);return gate;
}
System.Collections.IDictionary Lights(object gate)=>(System.Collections.IDictionary)Get(Get(gate,"snapshot"),"LightAutocull");
void Handoff(object gate,Array components,bool keep)=>handoff.Invoke(gate,new object[]{Get(gate,"snapshot"),components,Array.CreateInstance(switcherType,0),layout,keep});
void Dispatch(CullingObject c,float distance,bool inFrustum=true)
{
    // Supply camera results only to our own slot, then use native VisibilityData and the manager's dispatch policy.
    // The global native job cannot be invoked safely here: it would rewrite every object in the user's live scene.
    int index=c.Index;Check(ReferenceEquals(data[index].CullingObject,c),"dispatch owns registered slot");
    var v=data[index].VisibilityData;v.CurrentCameraDistanceSqr=distance*distance;v.IsCulledByDistance=distance>c.CullDistance;v.InFpsFrustum=inFrustum;v.InOpticFructum=false;v.CullingByDistanceOnly=false;
    data[index].VisibilityData=v;data[index].JobVisibilityFlag=v.IsObjectVisible()&&c.IsAutocullVisible;c.SqrCameraDistance=distance*distance;
    c.SetVisibility(data[index].JobVisibilityFlag);if(c.IsAutocullVisible)for(int i=0;i<20;i++)c.CustomUpdate();
}
try
{
    var hidden=(CullingLightObject)Native("originally PC hidden",true);var visible=(CullingLightObject)Native("originally PC visible",true);
    var derived=(CullingLightObject)Native("derived inverse light",true,true);var generic=Native("generic unsupported culling object",false);
    var unbaked=(CullingLightObject)Native("unbaked light",true);visible.IsAutocullVisible=true;
    var rendererObject=GameObject.CreatePrimitive(PrimitiveType.Cube);rendererObject.name="HiZ PC light fixture detail";objects.Add(rendererObject);var renderer=rendererObject.GetComponent<MeshRenderer>();
    var shared=Group(new CullingObject[]{hidden,visible,derived,generic,null,hidden},new Renderer[]{renderer});
    var owner=Component(shared,shared,null,Group(null));var other=Component(shared);var components=Typed(componentType,owner,other);
    // Analytic/audio references are not part of light eligibility ownership. Include an existing analytic source read-only when available.
    var analyticField=groupType.GetField("analyticSources",flags);var analyticType=analyticField.FieldType.GetElementType();
    var analytic=Resources.FindObjectsOfTypeAll(analyticType).OfType<Behaviour>().FirstOrDefault(x=>x!=null&&x.gameObject.scene.IsValid()&&x.gameObject.scene.isLoaded);
    bool analyticEnabled=analytic!=null&&analytic.enabled;bool analyticActive=analytic!=null&&analytic.gameObject.activeSelf;
    if(analytic!=null)analyticField.SetValue(shared,Typed(analyticType,analytic));
    foreach(bool keep in new[]{false,true})for(int cycle=0;cycle<2;cycle++)
    {
        hidden.SetAutocullVisibility(false);visible.SetAutocullVisibility(true);derived.SetAutocullVisibility(false);generic.SetAutocullVisibility(false);unbaked.SetAutocullVisibility(false);
        hidden.IsVisible=false;visible.IsVisible=false;derived.IsVisible=false;renderer.enabled=false;renderer.forceRenderingOff=true;
        hidden.GetLight().enabled=false;hidden.Switch(false);hidden.IntensityMultiplier=.4f;hidden.GetLight().intensity=0;
        var gate=Gate();var saved=Get(gate,"snapshot");Handoff(gate,components,keep);
        Check(Lights(gate).Count==3,"shared groups, repeated refs and owners dedupe; only actual lights captured");
        Check(!(bool)Lights(gate)[hidden]&&(bool)Lights(gate)[visible]&&!(bool)Lights(gate)[derived],"exact hidden/visible/derived original bits captured");
        Check(hidden.IsAutocullVisible&&visible.IsAutocullVisible&&derived.IsAutocullVisible,"PC eligibility released for both handoff variants");
        Check(!hidden.IsVisible&&!visible.IsVisible,"handoff never forces native visibility true");
        Check(!hidden.GetLight().enabled&&!hidden.IsLightEnabled&&hidden.IntensityMultiplier==.4f&&hidden.GetLight().intensity==0,"handoff preserves switched-off light and intensity-zero policy");
        Check(!generic.IsAutocullVisible&&!unbaked.IsAutocullVisible,"generic and unbaked light eligibility untouched");
        Check(keep?(!renderer.enabled&&renderer.forceRenderingOff):(renderer.enabled&&!renderer.forceRenderingOff),"production keep/reveal geometry branch remains distinct");
        hidden.GetLight().enabled=true;hidden.Switch(true);hidden.IntensityMultiplier=.6f;
        Dispatch(hidden,2);Check(hidden.IsVisible&&hidden.GetLight().intensity>0,"native near light recovers after PC eligibility release");
        Dispatch(hidden,100);Check(!hidden.IsVisible&&Mathf.Approximately(hidden.GetLight().intensity,0),"native far culling still darkens light");
        Dispatch(hidden,2);Check(hidden.IsVisible&&hidden.GetLight().intensity>0,"native return near recovers without PC writes");
        Dispatch(hidden,2,false);Check(!hidden.IsVisible&&Mathf.Approximately(hidden.GetLight().intensity,0),"native frustum exclusion still darkens light");
        Dispatch(hidden,2);Check(hidden.IsVisible&&hidden.GetLight().intensity>0,"native frustum return recovers");
        hidden.IntensityMultiplier=0;Dispatch(hidden,2);Check(Mathf.Approximately(hidden.GetLight().intensity,0),"zero native intensity multiplier stays dark");
        hidden.GetLight().enabled=false;hidden.Switch(false);hidden.IntensityMultiplier=.23f;float nativeIntensity=hidden.GetLight().intensity;
        Call(gate,"Restore");
        Check(!hidden.IsAutocullVisible&&visible.IsAutocullVisible&&!derived.IsAutocullVisible,"A-D-A-D restores exact original eligibility each cycle and variant");
        Check(!hidden.GetLight().enabled&&!hidden.IsLightEnabled&&hidden.IntensityMultiplier==.23f&&hidden.GetLight().intensity==nativeIntensity,"restore does not rewind switch/multiplier/intensity changes during handoff");
        Check(!renderer.enabled&&renderer.forceRenderingOff,"native renderer snapshot restored exactly");
        Check(WorkerFlag()==originalWorker&&SwitcherFlag()==originalSwitchers&&manager.enabled==managerEnabled,"all global gates and native manager unchanged");
        Call(gate,"Restore");Check(!hidden.IsAutocullVisible&&visible.IsAutocullVisible,"duplicate restore no-op");
    }
    {
        visible.IsVisible=true;visible.GetLight().enabled=false;visible.Switch(false);visible._componentsToTurnOff.Add(visible.GetLight());
        var gate=Gate();Handoff(gate,components,false);
        Check(visible.IsAutocullVisible&&!visible.GetLight().enabled&&!visible.IsLightEnabled,"already-eligible light does not receive a redundant native setter with component side effects");
        Call(gate,"Restore");Check(!visible.GetLight().enabled&&!visible.IsLightEnabled,"unchanged eligibility restore also avoids native setter side effects");
        visible._componentsToTurnOff.Clear();visible.IsVisible=false;
    }
    {
        var gate=Gate();var saved=Get(gate,"snapshot");StaticCall("CaptureLightAutocull",saved,Typed(componentType,null,owner,other));
        Check(Lights(gate).Count==3&&!hidden.IsAutocullVisible,"capture alone has no eligibility mutation and skips null owner");
        // Fault injection after a real first release: exercises production rollback state, not a corrupt native component.
        bool injected=false;
        try{hidden.SetAutocullVisibility(true);throw new InvalidOperationException("controlled mid-release failure");}
        catch(InvalidOperationException){injected=true;Call(gate,"Restore");}
        Check(injected&&!hidden.IsAutocullVisible&&visible.IsAutocullVisible&&!derived.IsAutocullVisible,"partial-release failure rolls every pre-captured original bit back");
    }
    {
        // Native setter can touch a renderer. It must run before the gate's FINAL renderer restore.
        hidden.IsVisible=true;hidden._componentsToTurnOff.Add(renderer);renderer.enabled=true;renderer.forceRenderingOff=false;hidden.IsAutocullVisible=false;
        var gate=Gate();Handoff(gate,components,false);Check(renderer.enabled,"fixture native component list is enabled on release");
        Call(gate,"Restore");Check(!hidden.IsAutocullVisible&&renderer.enabled&&!renderer.forceRenderingOff,"final renderer flags win after native eligibility restore side effects");
        renderer.enabled=false;renderer.forceRenderingOff=true;hidden.IsAutocullVisible=false;
        var keepGate=Gate();Handoff(keepGate,components,true);
        Check(!renderer.enabled&&renderer.forceRenderingOff&&(bool)Call(keepGate,"HasStartupHidden",renderer),"keep-visibility preserves pre-release hidden detail despite native component enable");
        Call(keepGate,"Restore");Check(!renderer.enabled&&renderer.forceRenderingOff,"keep-visibility also restores original native renderer flags");
        hidden._componentsToTurnOff.Clear();
    }
    {
        // Budget=1 must yield before the final native component write. Two bake-owned details plus one native-only detail
        // distinguish full native settlement from merely cancelling the coroutine before its remaining writes.
        var secondObject=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(secondObject);var second=secondObject.GetComponent<MeshRenderer>();
        var nativeOnlyObject=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(nativeOnlyObject);var nativeOnly=nativeOnlyObject.GetComponent<MeshRenderer>();
        var budgetOwner=Component(Group(new CullingObject[]{hidden},new Renderer[]{renderer,second}));var budgetComponents=Typed(componentType,budgetOwner);
        hidden._componentsToTurnOff.Add(renderer);hidden._componentsToTurnOff.Add(second);hidden._componentsToTurnOff.Add(nativeOnly);
        hidden._componentsSwitchPerFrameOnEnable=1;hidden._componentsSwitchPerFrameOnDisable=1;hidden.IsVisible=true;
        foreach(bool keep in new[]{false,true})
        {
            hidden.IsAutocullVisible=false;renderer.enabled=false;renderer.forceRenderingOff=true;second.enabled=true;second.forceRenderingOff=false;nativeOnly.enabled=false;
            var gate=Gate();Handoff(gate,budgetComponents,keep);
            Check(NativeWorker(hidden)==null&&nativeOnly.enabled,"release drains all budgeted native writes, including a non-bake-owned component");
            Check(keep?(!renderer.enabled&&renderer.forceRenderingOff):(renderer.enabled&&!renderer.forceRenderingOff),"budgeted handoff preserves requested startup-hidden/revealed detail");
            Check(second.enabled&&!second.forceRenderingOff,"budgeted handoff leaves originally visible detail visible");
            // The original false bit is already restored, but its native disable worker is still pending.
            hidden.SetAutocullVisibility(false);var pendingRestore=NativeWorker(hidden);Check(pendingRestore!=null,"budget-one restore regression has a real pending native iterator");
            Call(gate,"Restore");
            Check(NativeWorker(hidden)==null&&!pendingRestore.MoveNext(),"restore exhausts and detaches an already-correct-flag worker");
            Check(!renderer.enabled&&renderer.forceRenderingOff&&second.enabled&&!second.forceRenderingOff&&!nativeOnly.enabled,"native disable writes settle BEFORE final exact A renderer restore");
            Check(!pendingRestore.MoveNext()&&!renderer.enabled&&second.enabled,"attempting the retained restore iterator cannot rewrite final A flags");

            // Already-eligible light, pending enable worker: a redundant setter would replace the iterator and leave
            // the retained iterator unfinished. Drain the same worker, while preserving the switched-off native Light.
            hidden.GetLight().enabled=false;hidden.Switch(false);renderer.enabled=false;second.enabled=false;nativeOnly.enabled=false;
            hidden.SetAutocullVisibility(true);var pendingRelease=NativeWorker(hidden);Check(pendingRelease!=null,"budget-one release regression has a real pending native iterator");
            renderer.enabled=false;renderer.forceRenderingOff=true;second.enabled=false;second.forceRenderingOff=true;
            var correctGate=Gate();Handoff(correctGate,budgetComponents,keep);
            Check(NativeWorker(hidden)==null&&!pendingRelease.MoveNext()&&nativeOnly.enabled,"already-correct eligibility drains the SAME pending enable worker without a setter");
            Check(!hidden.GetLight().enabled&&!hidden.IsLightEnabled,"settling native renderer work does not enable a switched-off light");
            Check(keep?(!renderer.enabled&&renderer.forceRenderingOff&&!second.enabled&&second.forceRenderingOff):(renderer.enabled&&!renderer.forceRenderingOff&&second.enabled&&!second.forceRenderingOff),"retained release continuation cannot alter final C/D renderer flags");
            Check(!pendingRelease.MoveNext(),"attempting the retained release iterator remains exhausted");
            // Restore must likewise drain an already-correct TRUE worker before reapplying both original hidden flags.
            renderer.enabled=false;second.enabled=false;nativeOnly.enabled=false;hidden.SetAutocullVisibility(true);var pendingTrueRestore=NativeWorker(hidden);
            Call(correctGate,"Restore");
            Check(NativeWorker(hidden)==null&&pendingTrueRestore!=null&&!pendingTrueRestore.MoveNext(),"unchanged-true A restore drains its pending native worker");
            Check(!renderer.enabled&&renderer.forceRenderingOff&&!second.enabled&&second.forceRenderingOff&&!hidden.GetLight().enabled,"post-restore continuation cannot overwrite original hidden flags or lamp policy");
        }
        hidden._componentsToTurnOff.Clear();hidden._componentsSwitchPerFrameOnEnable=25;hidden._componentsSwitchPerFrameOnDisable=25;hidden.IsAutocullVisible=false;
    }
    {
        var inactive=(CullingLightObject)Native("inactive native worker owner",true);var child=NewObject("inactive native controlled child");child.transform.SetParent(inactive.transform,false);
        inactive._gameObjectsToTurnOff.Add(child);inactive.gameObject.SetActive(false);inactive.IsVisible=true;inactive.IsAutocullVisible=false;
        var gate=Gate();Handoff(gate,Typed(componentType,Component(Group(new CullingObject[]{inactive}))),false);
        Check(inactive.IsAutocullVisible&&NativeWorker(inactive)==null&&!child.activeSelf&&!inactive.gameObject.activeSelf,"inactive native worker is detached without advancing child activation");
        Call(gate,"Restore");Check(!inactive.IsAutocullVisible&&NativeWorker(inactive)==null&&!child.activeSelf,"inactive native restore also leaves unstarted component work inert");
    }
    {
        var doomed=(CullingLightObject)Native("destroyed after capture",true);var doomedGroup=Group(new CullingObject[]{doomed,hidden});var doomedOwner=Component(doomedGroup);var gate=Gate();
        Handoff(gate,Typed(componentType,doomedOwner),false);int doomedIndex=doomed.Index;
        var survivingWriter=NewObject("surviving writer").AddComponent<Light>();var destroyedWriter=NewObject("destroyed writer").AddComponent<Light>();
        var writers=(System.Collections.IDictionary)Get(Get(gate,"snapshot"),"Writers");writers.Add(destroyedWriter,true);writers.Add(survivingWriter,true);survivingWriter.enabled=false;
        Object.DestroyImmediate(destroyedWriter.gameObject);
        manager.FinishCullingJob();Object.DestroyImmediate(doomed.gameObject);
        Check(!ReferenceEquals(data[doomedIndex].CullingObject,doomed),"destroyed fixture unregisters only its own slot");
        Call(gate,"Restore");Check(!hidden.IsAutocullVisible&&((string)gt.GetProperty("Status",flags).GetValue(gate,null)).Contains("destroyedLights=1"),"destroyed light skipped while surviving originals restore");
        Check(survivingWriter.enabled&&((string)gt.GetProperty("Status",flags).GetValue(gate,null)).Contains("destroyedWriters=1"),"surviving writers restore despite destroyed writer/light refs");
        var afterDestroyed=Gate();Handoff(afterDestroyed,Typed(componentType,doomedOwner),false);Check(Lights(afterDestroyed).Count==1,"destroyed baked ref skipped during capture");Call(afterDestroyed,"Restore");
    }
    {
        var gate=Gate();Handoff(gate,Typed(componentType,Component(null,Group(null))),true);Check(Lights(gate).Count==0,"null/empty bake groups and light refs are a no-op");Call(gate,"Restore");
    }
    {
        // Fresh AreaLight has no quad/material: its native Init returns false without render/GPU setup.
        // MeshFilter/MeshRenderer exist solely for its native OnDisable lifecycle contract.
        var advanced=(CullingAdvancedLightObject)Native("advanced area light",false,false,true);var area=(AreaLight)advanced._light;
        var advancedOwner=Component(Group(new CullingObject[]{advanced,hidden,advanced,generic}));var advancedComponents=Typed(componentType,advancedOwner,advancedOwner);
        foreach(bool original in new[]{false,true})foreach(bool keep in new[]{false,true})
        {
            advanced.IsAutocullVisible=original;advanced.IsVisible=false;advanced.IntensityMultiplier=.4f;area.enabled=false;area.m_Intensity=0;
            var gate=Gate();Handoff(gate,advancedComponents,keep);
            Check(Lights(gate).Count==2&&(bool)Lights(gate)[advanced]==original,"basic/advanced families dedupe together while generic culling remains unsupported");
            Check(advanced.IsAutocullVisible&&!advanced.IsVisible&&!area.enabled&&area.m_Intensity==0&&(float)Get(advanced,"_intensityMultiplier")==.4f,"advanced handoff releases only eligibility, preserving controlled-off and intensity-zero state");
            area.enabled=true;advanced.IntensityMultiplier=.6f;Dispatch(advanced,2);
            Check(advanced.IsVisible&&area.m_Intensity>0,"advanced native near recovery after eligibility release");
            Dispatch(advanced,100);Check(!advanced.IsVisible&&Mathf.Approximately(area.m_Intensity,0),"advanced native far culling remains effective");
            Dispatch(advanced,2);Check(advanced.IsVisible&&area.m_Intensity>0,"advanced native near return recovers without PC writes");
            Dispatch(advanced,2,false);Check(!advanced.IsVisible&&Mathf.Approximately(area.m_Intensity,0),"advanced native frustum exclusion remains effective");
            Dispatch(advanced,2);Check(advanced.IsVisible&&area.m_Intensity>0,"advanced native frustum return recovers");
            advanced.IntensityMultiplier=0;Dispatch(advanced,2);Check(Mathf.Approximately(area.m_Intensity,0),"advanced native zero multiplier remains dark");
            area.enabled=false;advanced.IntensityMultiplier=.23f;area.m_Intensity=.125f;Call(gate,"Restore");
            Check(advanced.IsAutocullVisible==original&&!hidden.IsAutocullVisible,"advanced originally-hidden/visible eligibility restores exactly in both geometry variants");
            Check(!area.enabled&&area.m_Intensity==.125f&&(float)Get(advanced,"_intensityMultiplier")==.23f&&advanced._isControlledByLampController&&advanced._maxLightIntensity==.75f,"advanced restore preserves live lamp-controller and intensity policy changes");
        }
    }
    if(analytic!=null)Check(analytic.enabled==analyticEnabled&&analytic.gameObject.activeSelf==analyticActive,"analytic source behaviour/activation untouched");
    Check(!generic.IsAutocullVisible&&!unbaked.IsAutocullVisible,"unsupported and unbaked eligibility unchanged through all transitions");
    string result="PC_LIGHT_HANDOFF_NATIVE_PASS checks="+checks+"; real post-drain HandoffGeometry both keep/reveal variants, A-D-A-D, basic/advanced light families, dedup/derived/filtering, native near-far-near/frustum/intensity-zero/lamp policy, budget-one native component-worker draining and exhausted continuation probes after C/D/A flags (including unchanged eligibility), inactive owner nonactivation, renderer restore ordering, injected partial-release rollback, null/empty/destroyed refs, native registration ownership. Controlled native dispatch uses VisibilityData.IsObjectVisible plus native SetVisibility/CustomUpdate on owned slots only; no global PC drain/native job/live visual/GPU/performance acceptance.";
    string evidence="@@OUT@@/pc-light-handoff-native-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")+".txt";System.IO.File.WriteAllText(evidence,result);return result+";artifact="+evidence;
}
finally
{
    try{foreach(var gate in gates)Call(gate,"Restore");}
    finally
    {
        manager.FinishCullingJob();
        // OnDestroy normally unregisters. For never-activated objects, clean a slot ONLY if it still owns that exact object.
        bool unsafeUnregistered=false;
        for(int i=objects.Count-1;i>=0;i--)if(objects[i]!=null)
        {
            var native=objects[i].GetComponent<CullingObject>();
            if(native!=null&&!registered.Any(x=>ReferenceEquals(x,native))){unsafeUnregistered=true;continue;}
            Object.DestroyImmediate(objects[i]);
        }
        for(int i=0;i<registered.Count;i++)if(ReferenceEquals(data[slots[i]].CullingObject,registered[i]))manager.Unregister(registered[i]);
        if(!new HashSet<int>(active).SetEquals(originalActive))throw new Exception("PC light fixture leaked or removed native registration ownership.");
        if(WorkerFlag()!=originalWorker||SwitcherFlag()!=originalSwitchers||manager.enabled!=managerEnabled)throw new Exception("PC light fixture changed a global gate.");
        if(unsafeUnregistered)throw new Exception("Native registration failed before ownership was established; retained inactive fixture object rather than risk unregistering a borrowed/default slot.");
    }
}
