// Invoke-Bridge.ps1 script, after building the candidate DLL, in already-paused Play mode.
// Fixture-isolated post-PauseDrain stages only: no scene stepping, camera rendering, native manager job or GPU work.
// Each budgeted slice is exactly ONE MoveNext, matching AdvanceHandoff's do/while with a tiny elapsed-time budget.
if(!EditorApplication.isPlaying||!EditorApplication.isPaused)throw new Exception("PC chunked light fixture requires already-paused Play mode.");
const string root="@@REPO@@";
@@FIXTURE_KIT@@
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags staticFlags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var gt=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);var snapshotType=gt.GetNestedType("Snapshot",BindingFlags.NonPublic);
var lt=assembly.GetType("FuckThisCulling.PerfectCulling.PcLightEligibility",true);
var layoutType=assembly.GetType("FuckThisCulling.PerfectCulling.PcLayout",true);var layout=Activator.CreateInstance(layoutType,true);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
void Set(object o,string n,object value)=>o.GetType().GetField(n,flags).SetValue(o,value);
MethodInfo Method(Type t,string n,BindingFlags binding,params Type[] types)=>t.GetMethod(n,binding,null,types,null)??throw new Exception("Missing exact fixture reflection surface: "+t.FullName+"."+n);
object Call(object o,string n)=>Method(o.GetType(),n,flags,Type.EmptyTypes).Invoke(o,null);
var componentArrayType=gt.GetField("_preparedComponents",flags).FieldType;var componentType=componentArrayType.GetElementType();
var switcherArrayType=gt.GetField("_preparedSwitchers",flags).FieldType;var switcherType=switcherArrayType.GetElementType();
var groupType=componentType.GetField("bakeGroups",flags).FieldType.GetElementType();
var collect=Method(gt,"Collect",flags,componentArrayType,switcherArrayType,layoutType);
var handoff=Method(gt,"HandoffGeometry",flags,snapshotType,componentArrayType,switcherArrayType,layoutType,typeof(bool));
var reconcile=Method(gt,"ReconcileSteps",flags,typeof(bool));
var captureBaseline=Method(gt,"CaptureRendererBaseline",flags,typeof(Renderer));
var worker=((FieldInfo)Get(layout,"Threads")).DeclaringType;var switcher=((FieldInfo)Get(layout,"SwitcherRenderers")).DeclaringType;
object StaticValue(Type t,string n)=>t.GetField(n,staticFlags)?.GetValue(null)??t.GetProperty(n,staticFlags)?.GetValue(null)??throw new Exception("Missing native static flag "+n);
void SetStatic(Type t,string n,bool value){var field=t.GetField(n,staticFlags);if(field!=null)field.SetValue(null,value);else t.GetProperty(n,staticFlags).SetValue(null,value,null);}
bool WorkerFlag()=>(bool)StaticValue(worker,"disableWorkThread");bool SwitcherFlag()=>(bool)StaticValue(switcher,"AllowRuntimeUpdate");
bool originalWorker=WorkerFlag(),originalSwitchers=SwitcherFlag();
var nativeWorkerField=typeof(CullingObject).GetField("_setComponentsEnabledWorker",flags);
if(nativeWorkerField==null||nativeWorkerField.FieldType!=typeof(System.Collections.IEnumerator))throw new Exception("Unsupported native component worker field.");
System.Collections.IEnumerator NativeWorker(CullingObject c)=>(System.Collections.IEnumerator)nativeWorkerField.GetValue(c);
var manager=CullingManager.Instance;
if(manager==null||manager.IsOpticEnabled())throw new Exception("PC chunked light fixture needs an existing native manager without active optic override; no globals will be changed.");
manager.FinishCullingJob();
var data=(CullingManager.CullingObjectData[])Get(manager,"_objectsData");var active=(List<int>)Get(manager,"_activeSpheresIndices");
if(data==null||active.Count>9980)throw new Exception("Insufficient native registration capacity for controlled fixture.");
bool managerEnabled=manager.enabled;var originalActive=new HashSet<int>(active);
var objects=new List<GameObject>();var registered=new List<CullingObject>();var slots=new List<int>();var gates=new List<object>();
var liveCursors=new List<System.Collections.IEnumerator>();
int checks=0,caseNumber=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("PC chunked light fixture: "+why);}
GameObject NewObject(string name){var go=new GameObject("HiZ PC chunked light "+name);go.SetActive(false);objects.Add(go);return go;}
Renderer NewRenderer(string name)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name="HiZ PC chunked light "+name;objects.Add(go);return go.GetComponent<MeshRenderer>();
}
CullingObject Native(string name,bool advanced)
{
    manager.FinishCullingJob();
    if(active.Count>=data.Length)throw new Exception("Insufficient native registration capacity for complete chunked-light cursor sweep.");
    var go=NewObject(name);
    if(advanced){go.AddComponent<MeshFilter>();go.AddComponent<MeshRenderer>();var area=go.AddComponent<AreaLight>();area.enabled=false;area.m_Intensity=.75f;}
    else{var lamp=go.AddComponent<Light>();lamp.enabled=false;lamp.intensity=.75f;lamp.range=8;lamp.shadows=LightShadows.Soft;}
    CullingObject c=advanced?(CullingObject)go.AddComponent<CullingAdvancedLightObject>():go.AddComponent<CullingLightObject>();
    c._transform=go.transform;c._componentsToTurnOff=new List<Component>();c._gameObjectsToTurnOff=new List<GameObject>();
    if(advanced){var a=(CullingAdvancedLightObject)c;a._light=go.GetComponent<AreaLight>();a._fadeStartDistance=10;a._fadeEndDistance=20;a._maxLightIntensity=.75f;a._isControlledByLampController=true;}
    // Register before activation: Awake/OnDestroy must never borrow an unrelated/default native slot.
    c.Start();int index=c.Index;
    if(index<0||index>=data.Length||!ReferenceEquals(data[index].CullingObject,c))throw new Exception("Native registration failed; unsafe lifecycle refused.");
    registered.Add(c);slots.Add(index);go.SetActive(true);
    if(!advanced){var b=(CullingLightObject)c;b._light=go.GetComponent<Light>();b._fadeStartDistance=10;b._fadeEndDistance=20;b.CullDistance=20;b.CacheLightSqrDistances();b.CacheShadowSqrDistances();b.Switch(false);b.IntensityMultiplier=.4f;b.GetLight().intensity=0;}
    else{var a=(CullingAdvancedLightObject)c;a.IntensityMultiplier=.4f;((AreaLight)a._light).m_Intensity=0;}
    c.CullByDistanceOnly=false;manager.UpdateCullingSettings(c,index);c.IsVisible=true;c.IsAutocullVisible=false;
    c._componentsSwitchPerFrameOnEnable=1;c._componentsSwitchPerFrameOnDisable=1;return c;
}
Array Typed(Type element,params object[] values){var a=Array.CreateInstance(element,values.Length);for(int i=0;i<values.Length;i++)a.SetValue(values[i],i);return a;}
object Group(CullingObject[] lights,Renderer[] renderers,bool enabled)
{
    var g=Activator.CreateInstance(groupType,true);Set(g,"cullingLightObjects",lights);Set(g,"renderers",renderers);Set(g,"isGroupEnabled",enabled);Set(g,"updateCounter",enabled?17:16);return g;
}
Component Owner(params object[] groups)
{
    var c=NewObject("bake owner").AddComponent(componentType);((Behaviour)c).enabled=false;Set(c,"bakeGroups",Typed(groupType,groups));
    Set(c,"AllowAdaptiveGridMapping",false);((FieldInfo)Get(layout,"GroupCounter")).SetValue(c,17);((FieldInfo)Get(layout,"VisibilityLock")).SetValue(c,new object());return c;
}
(CullingObject[] lights,Renderer[] renderers,Renderer[] details,Renderer[] nativeOnly,object[] groups,Behaviour[] writers,Array components) Fixture()
{
    int id=++caseNumber;var lights=new CullingObject[4];var details=new Renderer[4];var nativeOnly=new Renderer[4];var all=new List<Renderer>();var groups=new object[4];
    for(int i=0;i<lights.Length;i++)
    {
        lights[i]=Native(id+" family "+i,i>=2);lights[i].IsAutocullVisible=(i&1)!=0;
        var detail=NewRenderer(id+" detail "+i);var native=NewRenderer(id+" native-only "+i);var tail=NewRenderer(id+" tail "+i);var last=NewRenderer(id+" last "+i);
        detail.enabled=(i&1)!=0;detail.forceRenderingOff=(i&1)==0;detail.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
        native.enabled=false;native.forceRenderingOff=true;native.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
        tail.enabled=true;tail.forceRenderingOff=false;tail.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.TwoSided;
        last.enabled=true;last.forceRenderingOff=true;last.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
        lights[i]._componentsToTurnOff.Add(detail);lights[i]._componentsToTurnOff.Add(native);lights[i]._componentsToTurnOff.Add(tail);lights[i]._componentsToTurnOff.Add(last);
        details[i]=detail;nativeOnly[i]=native;all.Add(detail);all.Add(native);all.Add(tail);all.Add(last);
        groups[i]=Group(new[]{lights[i],lights[i]},new[]{detail,tail},(i&1)!=0);
    }
    var proxy=NewRenderer(id+" proxy");proxy.enabled=true;proxy.forceRenderingOff=false;proxy.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
    var shadow=NewRenderer(id+" shadow");shadow.enabled=false;shadow.forceRenderingOff=true;shadow.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
    Set(groups[0],"runtimeProxies",new[]{proxy});Set(groups[1],"renderers",new[]{details[1],(Renderer)lights[1]._componentsToTurnOff[2],shadow});all.Add(proxy);all.Add(shadow);
    var owner=Owner(groups);var writerOn=NewObject(id+" enabled writer").AddComponent<Light>();writerOn.enabled=true;
    var writerOff=NewObject(id+" disabled writer").AddComponent<Light>();writerOff.enabled=false;
    return(lights,all.ToArray(),details,nativeOnly,groups,new Behaviour[]{(Behaviour)owner,writerOn,writerOff},Typed(componentType,owner,owner,null));
}
void SuspendVisibility(CullingObject light,bool eligible)
{
    // Native yields count CHANGED flags, not visited components. Four opposite flags
    // leave three real continuations after StartCoroutine's first synchronous step.
    foreach(var r in light._componentsToTurnOff.OfType<Renderer>())r.enabled=!eligible;
    light.SetAutocullVisibility(eligible);
    Check(NativeWorker(light)!=null,"controlled eligibility retains a native continuation");
}
void SuspendEnable(CullingObject light)=>SuspendVisibility(light,true);
bool Written(object gate,CullingObject light)=>((System.Collections.IEnumerable)Get(Get(gate,"_snapshot"),"_writtenLights")).Cast<CullingObject>().Contains(light);
(Renderer renderer,bool enabled,bool forced,UnityEngine.Rendering.ShadowCastingMode shadow)[] RendererState(Renderer[] renderers)=>renderers.Select(r=>(renderer:r,enabled:r.enabled,forced:r.forceRenderingOff,shadow:r.shadowCastingMode)).ToArray();
void CheckRenderers((Renderer renderer,bool enabled,bool forced,UnityEngine.Rendering.ShadowCastingMode shadow)[] expected,string why)
{
    foreach(var r in expected)Check(r.renderer.enabled==r.enabled&&r.renderer.forceRenderingOff==r.forced&&r.renderer.shadowCastingMode==r.shadow,why+" "+r.renderer.name);
}
object Gate(Array components,Behaviour[] writers)
{
    var gate=Activator.CreateInstance(gt,true);var saved=Activator.CreateInstance(snapshotType,true);
    Set(saved,"_workerDisabled",WorkerFlag());Set(saved,"_switchersAllowed",SwitcherFlag());Set(gate,"_snapshot",saved);gates.Add(gate);
    collect.Invoke(gate,new object[]{components,Array.CreateInstance(switcherType,0),layout});
    Set(gate,"_preparedComponents",components);Set(gate,"_preparedSwitchers",Array.CreateInstance(switcherType,0));Set(gate,"_preparedLayout",layout);
    Set(gate,"_preparedGeneration",gt.GetProperty("TopologyGeneration",staticFlags).GetValue(null,null));
    // Reproduce only fixture-owned static writers and the screen-switch gate. Dynamic workers stay live.
    // Do NOT invoke PauseDrain here: it also visits live PC jobs; PcDynamicGridFixture covers that boundary.
    var savedWriters=(System.Collections.IDictionary)Get(saved,"_writers");
    foreach(var writer in writers){savedWriters.Add(writer,writer.enabled);writer.enabled=false;}
    SetStatic(switcher,"AllowRuntimeUpdate",false);return gate;
}
System.Collections.IEnumerator Cursor(object gate,string method)
{
    var cursor=(System.Collections.IEnumerator)Call(gate,method);liveCursors.Add(cursor);return cursor;
}
void DisposeCursor(System.Collections.IEnumerator cursor){(cursor as IDisposable)?.Dispose();liveCursors.Remove(cursor);}
int Exhaust(System.Collections.IEnumerator cursor)
{
    int steps=0;try{while(cursor.MoveNext()){if(++steps>4096)throw new Exception("Unbounded fixture stage.");}}finally{DisposeCursor(cursor);}return steps;
}
void Snapshot(object gate,Renderer[] renderers)
{
    var before=RendererState(renderers);var work=Cursor(gate,"SnapshotSteps");
    try{while(work.MoveNext())CheckRenderers(before,"Snapshot never writes a renderer before capture");}finally{DisposeCursor(work);}
    var captured=(System.Collections.IDictionary)Get(Get(gate,"_snapshot"),"_renderers");
    foreach(var r in renderers)Check(captured.Contains(r),"Snapshot includes bake-owned, native-only, proxy and shadow renderer baselines");
}
void Reconcile(object gate,bool keep)
{
    var work=(System.Collections.IEnumerator)reconcile.Invoke(gate,new object[]{keep});liveCursors.Add(work);Exhaust(work);
}
void CheckRestored(object gate,CullingObject[] lights,bool[] originalLights,(Renderer renderer,bool enabled,bool forced,UnityEngine.Rendering.ShadowCastingMode shadow)[] renderers,object[] groups,bool[] originalGroups,Behaviour[] writers,bool[] originalWriters,string why,bool requireSettled=true)
{
    Call(gate,"Restore");
    for(int i=0;i<lights.Length;i++)if(lights[i]!=null)Check(lights[i].IsAutocullVisible==originalLights[i]&&(!requireSettled||NativeWorker(lights[i])==null),why+" original eligibility and owned workers settled "+i);
    CheckRenderers(renderers,why+" exact renderer baseline");
    for(int i=0;i<groups.Length;i++)Check((bool)Get(groups[i],"isGroupEnabled")==originalGroups[i],why+" exact group bit "+i);
    for(int i=0;i<writers.Length;i++)Check(writers[i].enabled==originalWriters[i],why+" exact writer enabled "+i);
    Check(WorkerFlag()==originalWorker&&SwitcherFlag()==originalSwitchers&&manager.enabled==managerEnabled,why+" exact global gates and native manager");
    Check(((string)gt.GetProperty("Status",flags).GetValue(gate,null)).Contains("failures=0"),why+" no swallowed restore failure");
}
void Dispatch(CullingObject c,float distance,bool inFrustum=true)
{
    int index=c.Index;Check(ReferenceEquals(data[index].CullingObject,c),"native dispatch owns its slot");
    var v=data[index].VisibilityData;v.CurrentCameraDistanceSqr=distance*distance;v.IsCulledByDistance=distance>c.CullDistance;v.InFpsFrustum=inFrustum;v.InOpticFructum=false;v.CullingByDistanceOnly=false;
    data[index].VisibilityData=v;data[index].JobVisibilityFlag=v.IsObjectVisible()&&c.IsAutocullVisible;c.SqrCameraDistance=distance*distance;
    c.SetVisibility(data[index].JobVisibilityFlag);if(c.IsAutocullVisible)for(int i=0;i<20;i++)c.CustomUpdate();
}
(bool eligible,bool visible,bool enabled,float intensity,float multiplier) LightState(CullingObject light)
{
    if(light is CullingLightObject b)return(b.IsAutocullVisible,b.IsVisible,b.GetLight().enabled,b.GetLight().intensity,b.IntensityMultiplier);
    var a=(CullingAdvancedLightObject)light;var area=(AreaLight)a._light;return(a.IsAutocullVisible,a.IsVisible,area.enabled,area.m_Intensity,(float)Get(a,"_intensityMultiplier"));
}
void EnableLamp(CullingObject light,float multiplier)
{
    if(light is CullingLightObject b){b.GetLight().enabled=true;b.Switch(true);b.IntensityMultiplier=multiplier;}
    else{var a=(CullingAdvancedLightObject)light;((AreaLight)a._light).enabled=true;a.IntensityMultiplier=multiplier;}
}
try
{
    // Identical fixtures: both geometry variants, both native families, original hidden/eligible lights.
    foreach(bool keep in new[]{false,true})
    {
        var legacy=Fixture();var chunked=Fixture();
        var oldLights=legacy.lights.Select(x=>x.IsAutocullVisible).ToArray();var newLights=chunked.lights.Select(x=>x.IsAutocullVisible).ToArray();
        var oldRenderers=RendererState(legacy.renderers);var newRenderers=RendererState(chunked.renderers);
        var oldGroups=legacy.groups.Select(x=>(bool)Get(x,"isGroupEnabled")).ToArray();var newGroups=chunked.groups.Select(x=>(bool)Get(x,"isGroupEnabled")).ToArray();
        var oldWriters=legacy.writers.Select(x=>x.enabled).ToArray();var newWriters=chunked.writers.Select(x=>x.enabled).ToArray();
        var oldGate=Gate(legacy.components,legacy.writers);
        handoff.Invoke(oldGate,new object[]{Get(oldGate,"_snapshot"),legacy.components,Array.CreateInstance(switcherType,0),layout,keep});
        // Avoid overlapping global snapshots: restore old gate after collecting its complete outcome.
        var oldLightResult=legacy.lights.Select(LightState).ToArray();var oldRendererResult=RendererState(legacy.renderers);
        CheckRestored(oldGate,legacy.lights,oldLights,oldRenderers,legacy.groups,oldGroups,legacy.writers,oldWriters,"legacy parity rollback");
        var newGate=Gate(chunked.components,chunked.writers);Snapshot(newGate,chunked.renderers);
        int lightSlices=Exhaust(Cursor(newGate,"LightSteps"));Check(lightSlices>=chunked.lights.Length,"tiny budget exposes per-light/continuation slices");Reconcile(newGate,keep);
        for(int i=0;i<chunked.lights.Length;i++)
        {
            var actual=LightState(chunked.lights[i]);var expected=oldLightResult[i];
            Check(actual.eligible==expected.eligible&&actual.visible==expected.visible&&actual.enabled==expected.enabled&&Mathf.Approximately(actual.intensity,expected.intensity)&&Mathf.Approximately(actual.multiplier,expected.multiplier),"legacy/chunked final basic/advanced eligibility, visibility and lamp policy "+i);
            Check(actual.eligible==newLights[i]&&NativeWorker(chunked.lights[i])==null,"completed chunked handoff preserves original hidden/eligible bit with no scheduled writer");
            if(chunked.lights[i] is CullingLightObject basic)Check(!basic.IsLightEnabled,"chunked handoff preserves switched-off basic lamp policy");
            else{var advanced=(CullingAdvancedLightObject)chunked.lights[i];Check(advanced._isControlledByLampController&&advanced._maxLightIntensity==.75f,"chunked handoff preserves advanced lamp-controller policy");}
        }
        for(int i=0;i<chunked.renderers.Length;i++)
        {
            var expected=oldRendererResult[i];var actual=chunked.renderers[i];Check(actual.enabled==expected.enabled&&actual.forceRenderingOff==expected.forced&&actual.shadowCastingMode==expected.shadow,"legacy/chunked final detail/native-only/proxy/shadow parity "+i);
        }
        CheckRestored(newGate,chunked.lights,newLights,newRenderers,chunked.groups,newGroups,chunked.writers,newWriters,"chunked parity rollback");
        // Reactivate independently so each gate's saved global bits describe the true initial state.
        oldGate=Gate(legacy.components,legacy.writers);handoff.Invoke(oldGate,new object[]{Get(oldGate,"_snapshot"),legacy.components,Array.CreateInstance(switcherType,0),layout,keep});
        var nativeTrace=new List<(bool eligible,bool visible,bool enabled,float intensity,float multiplier)>();
        foreach(var light in legacy.lights)
        {
            EnableLamp(light,.6f);
            foreach(var sample in new[]{(distance:2f,frustum:true),(distance:100f,frustum:true),(distance:2f,frustum:true),(distance:2f,frustum:false),(distance:2f,frustum:true)})
            {Dispatch(light,sample.distance,sample.frustum);var state=LightState(light);nativeTrace.Add(state);Check(state.visible==(light.IsAutocullVisible&&sample.distance==2f&&sample.frustum),"legacy native visibility obeys unchanged PC eligibility and distance/frustum");Check((state.intensity>0)==state.visible,"legacy native intensity obeys PC eligibility and distance/frustum");}
            EnableLamp(light,0);Dispatch(light,2);nativeTrace.Add(LightState(light));Check(Mathf.Approximately(LightState(light).intensity,0),"legacy zero multiplier remains dark");
        }
        Call(oldGate,"Restore");newGate=Gate(chunked.components,chunked.writers);Snapshot(newGate,chunked.renderers);Exhaust(Cursor(newGate,"LightSteps"));Reconcile(newGate,keep);
        int trace=0;
        foreach(var light in chunked.lights)
        {
            EnableLamp(light,.6f);
            foreach(var sample in new[]{(distance:2f,frustum:true),(distance:100f,frustum:true),(distance:2f,frustum:true),(distance:2f,frustum:false),(distance:2f,frustum:true),(distance:2f,frustum:true)})
            {
                if(trace%6==5)EnableLamp(light,0);Dispatch(light,sample.distance,sample.frustum);var actual=LightState(light);var expected=nativeTrace[trace++];
                Check(actual.eligible==expected.eligible&&actual.visible==expected.visible&&actual.enabled==expected.enabled&&Mathf.Approximately(actual.intensity,expected.intensity)&&Mathf.Approximately(actual.multiplier,expected.multiplier),"legacy/chunked native near-far-near/frustum/zero-intensity trace parity");
            }
        }
        Call(newGate,"Restore");
    }
    // The chunked handoff must initialize the same live follower as synchronous handoff.
    foreach(bool keep in new[]{false,true})
    {
        var f=Fixture();var originals=f.lights.Select(x=>x.IsAutocullVisible).ToArray();var originalRenderers=RendererState(f.renderers);
        var originalGroups=f.groups.Select(x=>(bool)Get(x,"isGroupEnabled")).ToArray();var originalWriters=f.writers.Select(x=>x.enabled).ToArray();
        var gate=Gate(f.components,f.writers);Snapshot(gate,f.renderers);Exhaust(Cursor(gate,"LightSteps"));Reconcile(gate,keep);
        var follower=KitGet(gate,"Lights._lightRefresh");
        foreach(int i in new[]{0,2,3})Set(f.groups[i],"updateCounter",17);Set(f.groups[1],"updateCounter",16);
        void Refresh()
        {
            Method(follower.GetType(),"Reset",flags,Type.EmptyTypes).Invoke(follower,null);
            int budget=(int)lt.GetField("LightStepsPerFrame",staticFlags).GetRawConstantValue(),steps=0;
            while((bool)Method(follower.GetType(),"MoveNext",flags,Type.EmptyTypes).Invoke(follower,null))
                if(++steps>budget)throw new Exception("Four-light follower exceeded its production frame budget.");
        }
        Refresh();
        Check(f.lights[0].IsAutocullVisible&&!f.lights[1].IsAutocullVisible&&f.lights[2].IsAutocullVisible&&f.lights[3].IsAutocullVisible,"chunked follower converges both native families to live desired counters");
        f.lights[3].SetAutocullVisibility(false);Refresh();
        Check(!f.lights[3].IsAutocullVisible&&!Written(gate,f.lights[3]),"chunked follower relinquishes external owner and its restoration journal");
        Method(lt,"FailOpenLights",flags,typeof(string)).Invoke(KitGet(gate,"Lights"),new object[]{"controlled chunked follower failure"});
        Check(f.lights.Take(3).All(x=>x.IsAutocullVisible&&NativeWorker(x)==null)&&!f.lights[3].IsAutocullVisible,"chunked follower fails open and settles owned lights without overwriting external owner");
        var restored=(bool[])originals.Clone();restored[3]=false;
        CheckRestored(gate,f.lights,restored,originalRenderers,f.groups,originalGroups,f.writers,originalWriters,"chunked live follower rollback keep="+keep);
    }
    // A real pending native worker already exists before Lights; capture and retain its exact identity.
    foreach(bool keep in new[]{false,true})
    {
        var f=Fixture();var light=f.lights[0];SuspendEnable(light);var retained=NativeWorker(light);Check(retained!=null,"budget-one pending enable worker exists");
        foreach(var renderer in f.renderers){renderer.enabled=false;renderer.forceRenderingOff=true;}
        var originalLights=f.lights.Select(x=>x.IsAutocullVisible).ToArray();var originalRenderers=RendererState(f.renderers);var originalGroups=f.groups.Select(x=>(bool)Get(x,"isGroupEnabled")).ToArray();var originalWriters=f.writers.Select(x=>x.enabled).ToArray();
        var gate=Gate(f.components,f.writers);Snapshot(gate,f.renderers);var work=Cursor(gate,"LightSteps");
        Check(work.MoveNext()&&ReferenceEquals(NativeWorker(light),retained),"first continuation slice retains exact native IEnumerator identity instead of replacing it");
        Check(!f.nativeOnly[0].enabled||!((Renderer)light._componentsToTurnOff[2]).enabled,"budget-one continuation does not exhaust all component writes in one slice");
        Exhaust(work);Reconcile(gate,keep);var reconciled=RendererState(f.renderers);
        Check(NativeWorker(light)==null&&!retained.MoveNext(),"same retained native worker is detached and exhausted after Lights");CheckRenderers(reconciled,"retained iterator cannot overwrite post-reconcile flags");
        CheckRestored(gate,f.lights,originalLights,originalRenderers,f.groups,originalGroups,f.writers,originalWriters,"suspended native worker rollback");
        Check(!retained.MoveNext(),"retained worker stays exhausted after rollback");CheckRenderers(originalRenderers,"retained iterator cannot overwrite final restore");
    }
    // Count the real native cursor boundaries, then cancel at EVERY boundary including before first/after terminal.
    int cursorCount=0;
    {
        var f=Fixture();SuspendEnable(f.lights[0]);var gate=Gate(f.components,f.writers);Snapshot(gate,f.renderers);cursorCount=Exhaust(Cursor(gate,"LightSteps"));Call(gate,"Restore");
    }
    Check(cursorCount>0,"cancellation cursor count is nonzero");
    foreach(bool keep in new[]{false,true})
    {
        bool sawBasicFamily=false,sawAdvancedFamily=false,sawNativeContinuation=false,sawBeforeFirst=false,sawTerminal=false;
        for(int cutoff=0;cutoff<=cursorCount+1;cutoff++)
        {
        var f=Fixture();SuspendEnable(f.lights[0]);var retained=NativeWorker(f.lights[0]);Check(retained!=null,"cancellation setup has a real suspended worker");
        var originalLights=f.lights.Select(x=>x.IsAutocullVisible).ToArray();var originalRenderers=RendererState(f.renderers);var originalGroups=f.groups.Select(x=>(bool)Get(x,"isGroupEnabled")).ToArray();var originalWriters=f.writers.Select(x=>x.enabled).ToArray();
        var gate=Gate(f.components,f.writers);Snapshot(gate,f.renderers);var work=Cursor(gate,"LightSteps");bool more=true;
        for(int step=0;step<cutoff;step++){more=work.MoveNext();Check(more||step==cursorCount,"only final cursor returns false");}
        sawBeforeFirst|=cutoff==0&&!Written(gate,f.lights[0]);
        sawBasicFamily|=Written(gate,f.lights[0])&&!Written(gate,f.lights[1])&&f.lights[0].IsAutocullVisible==originalLights[0]&&NativeWorker(f.lights[0])==null;
        sawAdvancedFamily|=Written(gate,f.lights[2])&&!Written(gate,f.lights[3])&&f.lights[2].IsAutocullVisible==originalLights[2]&&NativeWorker(f.lights[2])==null;
        int enabled=f.lights[0]._componentsToTurnOff.OfType<Renderer>().Count(r=>r.enabled);
        // First synchronous native setter step enabled exactly one component;
        // 2..3 proves LightSteps stopped BETWEEN real native continuation steps.
        sawNativeContinuation|=cutoff>0&&ReferenceEquals(NativeWorker(f.lights[0]),retained)&&enabled>1&&enabled<4;
        sawTerminal|=cutoff==cursorCount+1&&!more;
        if(cutoff==cursorCount+1){Check(!more,"after-last cancellation reaches terminal cursor");Reconcile(gate,keep);}
        // Perturb all properties after capture; emergency restoration must beat native worker side effects.
        foreach(var r in originalRenderers){r.renderer.enabled=!r.enabled;r.renderer.forceRenderingOff=!r.forced;r.renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.TwoSided;}
        for(int i=0;i<f.groups.Length;i++)Set(f.groups[i],"isGroupEnabled",!originalGroups[i]);
        DisposeCursor(work); // StartupPreparation.Cancel disposes its handoff cursor BEFORE gate.Restore.
        CheckRestored(gate,f.lights,originalLights,originalRenderers,f.groups,originalGroups,f.writers,originalWriters,"cancel cursor "+cutoff+" keep="+keep,cutoff>0);
        // Before the first light slice, ownership has not transferred: Restore must not advance this native worker.
        if(cutoff>0){Check(!retained.MoveNext(),"cancel drains retained continuation at cursor "+cutoff);CheckRenderers(originalRenderers,"cancel continuation cannot overwrite final flags");}
        else Check(ReferenceEquals(NativeWorker(f.lights[0]),retained),"before-first cancellation leaves the untouched native-owned worker identity alone");
        Call(gate,"Restore");CheckRenderers(originalRenderers,"duplicate cancellation is a no-op");
        }
        Check(sawBeforeFirst&&sawTerminal,"cancellation sweep observes before-first and terminal cursors keep="+keep);
        Check(sawBasicFamily&&sawAdvancedFamily,"cancellation sweep observes mid-family cursors in BOTH native light families keep="+keep);
        Check(sawNativeContinuation,"cancellation sweep observes mid-native-continuation cursor with unperformed renderer writes keep="+keep);
    }
    // Snapshot must win over an intervening renderer edit, including a component outside bake ownership.
    {
        var f=Fixture();var originalLights=f.lights.Select(x=>x.IsAutocullVisible).ToArray();var originalRenderers=RendererState(f.renderers);var originalGroups=f.groups.Select(x=>(bool)Get(x,"isGroupEnabled")).ToArray();var originalWriters=f.writers.Select(x=>x.enabled).ToArray();
        var gate=Gate(f.components,f.writers);Snapshot(gate,f.renderers);
        foreach(var r in f.renderers){r.enabled=!r.enabled;r.forceRenderingOff=!r.forceRenderingOff;r.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.TwoSided;}
        // Exact single-Renderer overload: it must not replace the earlier baseline after the intervening mutation.
        captureBaseline.Invoke(gate,new object[]{f.nativeOnly[0]});
        Exhaust(Cursor(gate,"LightSteps"));Reconcile(gate,true);
        CheckRestored(gate,f.lights,originalLights,originalRenderers,f.groups,originalGroups,f.writers,originalWriters,"Snapshot/Lights mutation restores PRE-handoff renderer baseline");
    }
    // Handoff creates no native worker: replace an EXISTING enable/disable worker
    // at a real light yield. Drain both identities without reasserting an eligibility bit.
    foreach(bool pendingVisibility in new[]{false,true})foreach(bool cancel in new[]{true,false})foreach(bool replacementVisibility in new[]{true,false})
    {
        var f=Fixture();SuspendVisibility(f.lights[0],pendingVisibility);
        var originalLights=f.lights.Select(x=>x.IsAutocullVisible).ToArray();var originalRenderers=RendererState(f.renderers);var originalGroups=f.groups.Select(x=>(bool)Get(x,"isGroupEnabled")).ToArray();var originalWriters=f.writers.Select(x=>x.enabled).ToArray();
        var gate=Gate(f.components,f.writers);Snapshot(gate,f.renderers);var work=Cursor(gate,"LightSteps");Check(work.MoveNext(),"handoff suspends while draining existing native worker");
        var light=f.lights[0];var retained=NativeWorker(light);Check(retained!=null,"replacement starts with suspended real native worker");
        SuspendVisibility(light,replacementVisibility);var replacement=NativeWorker(light);Check(!ReferenceEquals(replacement,retained),"native setter installs a distinct replacement worker");
        // Native SetComponentsEnabledWorker walks forward when enabling and in REVERSE when disabling, so its first synchronous step visits
        // component 0 (enable) or component 3 (disable); the opposite end is the unvisited write.
        Check(((Renderer)light._componentsToTurnOff[replacementVisibility?3:0]).enabled!=replacementVisibility,"replacement leaves an UNVISITED renderer write");
        if(cancel)
        {
            DisposeCursor(work);
            Check(!retained.MoveNext(),"cancellation exhausts the DISPLACED retained iterator before Restore");
            Check(ReferenceEquals(NativeWorker(light),replacement),"cancellation preserves replacement identity for Restore to drain");
        }
        else
        {
            Exhaust(work);
            for(int i=0;i<f.lights.Length;i++)Check(f.lights[i].IsAutocullVisible==(i==0?replacementVisibility:originalLights[i])&&NativeWorker(f.lights[i])==null,"LightSteps settles workers without replacing original/external eligibility");
            Reconcile(gate,true);
            var reconciled=RendererState(f.renderers);
            Check(!retained.MoveNext(),"displaced retained iterator is exhausted BEFORE reconcile can be overwritten");CheckRenderers(reconciled,"displaced retained iterator cannot overwrite post-reconcile flags");
            Check(!replacement.MoveNext(),"replacement iterator is exhausted BEFORE reconcile can be overwritten");CheckRenderers(reconciled,"replacement iterator cannot overwrite post-reconcile flags");
        }
        // Opposite-bit replacement belongs to another owner, even if no live follower pass ran.
        var restoredLights=(bool[])originalLights.Clone();restoredLights[0]=replacementVisibility;
        CheckRestored(gate,f.lights,restoredLights,originalRenderers,f.groups,originalGroups,f.writers,originalWriters,"worker replacement pending="+pendingVisibility+" cancel="+cancel+" bit="+replacementVisibility);
        Check(!retained.MoveNext(),"replacement rollback exhausts the displaced retained identity");CheckRenderers(originalRenderers,"displaced iterator cannot overwrite final restored flags");
        Check(!replacement.MoveNext(),"replacement rollback exhausts the replacement identity");CheckRenderers(originalRenderers,"replacement iterator cannot overwrite final restored flags");
    }
    foreach(bool cancel in new[]{true,false})
    {
        var f=Fixture();SuspendEnable(f.lights[0]);var originalLights=f.lights.Select(x=>x.IsAutocullVisible).ToArray();var originalRenderers=RendererState(f.renderers);var originalGroups=f.groups.Select(x=>(bool)Get(x,"isGroupEnabled")).ToArray();var originalWriters=f.writers.Select(x=>x.enabled).ToArray();
        var gate=Gate(f.components,f.writers);Snapshot(gate,f.renderers);var work=Cursor(gate,"LightSteps");Check(work.MoveNext()&&NativeWorker(f.lights[0])!=null,"destroyed owner starts with preexisting suspended native worker");
        Check(work.MoveNext()&&NativeWorker(f.lights[0])!=null,"destroy owner inside an active retained continuation");
        var doomed=f.lights[0];int index=doomed.Index;manager.FinishCullingJob();Object.DestroyImmediate(doomed.gameObject);Check(!ReferenceEquals(data[index].CullingObject,doomed),"destroyed worker owner unregisters only its owned slot");
        if(cancel)DisposeCursor(work);else{Exhaust(work);Reconcile(gate,true);for(int i=0;i<f.lights.Length;i++)if(f.lights[i]!=null)Check(f.lights[i].IsAutocullVisible==originalLights[i]&&NativeWorker(f.lights[i])==null,"destroyed owner does not prevent surviving unchanged-eligibility completion");}
        CheckRestored(gate,f.lights,originalLights,originalRenderers,f.groups,originalGroups,f.writers,originalWriters,"destroyed worker owner cancel="+cancel);
        Check(((string)gt.GetProperty("Status",flags).GetValue(gate,null)).Contains("destroyedLights=1"),"destroyed pending owner is reported without exception");
    }
    string result="PC_LIGHT_CHUNKED_NATIVE_PASS checks="+checks+"; one-MoveNext light/continuation budget; synchronous/chunked unchanged hidden/eligible parity basic/advanced keep/reveal, PC-gated native distance/frustum/intensity trace, live desired-counter follower in both geometry variants, external-owner relinquish and fail-open release with exact owned exit restore; retained worker identity/exhaustion, cancel every light cursor ("+cursorCount+" yielded slices; observed before-first, BOTH mid-family, mid-native-continuation, terminal), renderer/group/global/writer exact restore, pending enable/disable same/opposite-bit worker replacement with external eligibility relinquish, destroyed pending owner, Snapshot-before-Lights baseline ordering. Fixture-isolated post-PauseDrain stages and owned native slots only; no global PC drain/native job/scene step/render/GPU/performance acceptance.";
    string evidence="@@OUT@@/pc-light-chunked-native-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")+".txt";System.IO.File.WriteAllText(evidence,result);return result+";artifact="+evidence;
}
finally
{
    try{foreach(var cursor in liveCursors.ToArray())DisposeCursor(cursor);}
    finally
    {
        try{foreach(var gate in gates)Call(gate,"Restore");}
        finally
        {
            bool unsafeUnregistered=false;
            try
            {
                manager.FinishCullingJob();
                for(int i=objects.Count-1;i>=0;i--)if(objects[i]!=null)
                {
                    var native=objects[i].GetComponent<CullingObject>();
                    if(native!=null&&!registered.Any(x=>ReferenceEquals(x,native))){unsafeUnregistered=true;continue;}
                    Object.DestroyImmediate(objects[i]);
                }
            }
            finally
            {
                try
                {
                    for(int i=0;i<registered.Count;i++)if(ReferenceEquals(data[slots[i]].CullingObject,registered[i]))manager.Unregister(registered[i]);
                }
                finally
                {
                    SetStatic(worker,"disableWorkThread",originalWorker);SetStatic(switcher,"AllowRuntimeUpdate",originalSwitchers);
                }
            }
            if(!new HashSet<int>(active).SetEquals(originalActive))throw new Exception("PC chunked light fixture leaked or removed native registration ownership.");
            if(WorkerFlag()!=originalWorker||SwitcherFlag()!=originalSwitchers||manager.enabled!=managerEnabled)throw new Exception("PC chunked light fixture changed a global gate.");
            if(unsafeUnregistered)throw new Exception("Native registration failed before ownership was established; retained inactive fixture object rather than risk unregistering a borrowed/default slot.");
        }
    }
}
