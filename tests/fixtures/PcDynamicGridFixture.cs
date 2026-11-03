// Invoke through Invoke-Bridge.ps1 with the candidate DLL built, in already-paused Play mode.
// Fixture-owned camera, dormant sampler, group, switcher, renderers, query and ObservedCullingObject.
// Never runs native scene Update, rendering, physics, a scene step or GPU work. Drains existing grid jobs
// before temporarily substituting its static collections; restores the exact original references in finally.
if(!EditorApplication.isPlaying||!EditorApplication.isPaused)throw new Exception("PC dynamic-grid fixture requires already-paused Play mode.");
const string root="@@REPO@@";
string ownerId=null;
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var harmonyAssembly=Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var gt=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
var pt=assembly.GetType("FuckThisCulling.PerfectCulling.PcWriterSuppression",true);ownerId=(string)assembly.GetType("FuckThisCulling.PluginInfo",true).GetField("Guid",statics).GetRawConstantValue()+".pc-static-writers";
Type Nested(Type t,string n)
{
    if(t==null)throw new Exception("Nested type lookup has null declaring type: "+n);
    return t.GetNestedType(n,BindingFlags.Public|BindingFlags.NonPublic)??throw new Exception("Missing nested type "+t.FullName+"."+n);
}
FieldInfo Field(Type t,string n,BindingFlags scope)
{
    if(t==null)throw new Exception("Field lookup has null declaring type: "+n);
    return t.GetField(n,scope)??throw new Exception("Missing field "+t.FullName+"."+n);
}
MethodInfo Method(Type t,string n,BindingFlags scope,params Type[] arguments)
{
    if(t==null)throw new Exception("Method lookup has null declaring type: "+n+"/"+arguments.Length);
    return t.GetMethod(n,scope,null,arguments,null)??throw new Exception("Missing method "+t.FullName+"."+n+"/"+arguments.Length+" ("+string.Join(", ",arguments.Select(x=>x.FullName))+")");
}
ConstructorInfo Constructor(Type t,params Type[] arguments)
{
    if(t==null)throw new Exception("Constructor lookup has null declaring type /"+arguments.Length);
    return t.GetConstructor(flags,null,arguments,null)??throw new Exception("Missing constructor "+t.FullName+"/.ctor/"+arguments.Length);
}
Type ObjectType(object o,string operation,string n,int arity)
{
    if(o==null)throw new Exception(operation+" on <null>."+n+"/"+arity);
    return o.GetType();
}
object Get(object o,string n)
{
    var t=ObjectType(o,"Get",n,0);var field=t.GetField(n,flags);
    if(field==null)throw new Exception("Get missing instance field "+t.FullName+"."+n+"/0");
    return field.GetValue(o);
}
void Set(object o,string n,object value)
{
    var t=ObjectType(o,"Set",n,1);var field=t.GetField(n,flags);
    if(field==null)throw new Exception("Set missing instance field "+t.FullName+"."+n+"/1");
    field.SetValue(o,value);
}
PropertyInfo Property(Type t,string n)
{
    if(t==null)throw new Exception("Property lookup has null declaring type: "+n);
    var property=t.GetProperty(n,flags);
    if(property==null||property.GetIndexParameters().Length!=0)throw new Exception("Missing non-indexed instance property "+t.FullName+"."+n);
    return property;
}
object ReadProperty(object o,string n)
{
    var t=ObjectType(o,"ReadProperty",n,0);var p=Property(t,n);
    if(p.GetGetMethod(true)==null)throw new Exception("Missing getter "+t.FullName+"."+n+"/0");
    return p.GetValue(o,null);
}
void WriteProperty(object o,string n,object value)
{
    var t=ObjectType(o,"WriteProperty",n,1);var p=Property(t,n);
    if(p.GetSetMethod(true)==null)throw new Exception("Missing setter "+t.FullName+"."+n+"/1");
    p.SetValue(o,value,null);
}
object Call(object o,string n,params object[] args)
{
    var t=ObjectType(o,"Call",n,args.Length);
    var candidates=t.GetMethods(flags).Where(m=>m.Name==n&&!m.ContainsGenericParameters&&m.GetParameters().Length==args.Length).Where(m=>
    {
        var parameters=m.GetParameters();
        for(int i=0;i<args.Length;i++)
            if(args[i]==null?parameters[i].ParameterType.IsValueType&&Nullable.GetUnderlyingType(parameters[i].ParameterType)==null:!parameters[i].ParameterType.IsInstanceOfType(args[i]))return false;
        return true;
    }).ToArray();
    if(candidates.Length!=1)throw new Exception("Call "+t.FullName+"."+n+"/"+args.Length+" expected one compatible instance method; found "+candidates.Length);
    try{return candidates[0].Invoke(o,args);}
    catch(TargetInvocationException error){throw new Exception("Call failed: "+t.FullName+"."+n+"/"+args.Length,error.InnerException??error);}
}
var snapshotType=Nested(gt,"Snapshot");
var layout=Activator.CreateInstance(assembly.GetType("FuckThisCulling.PerfectCulling.PcLayout",true),true);
object NativeStatic(Type t,string n)
{
    if(t==null)throw new Exception("NativeStatic requires a declaring type for "+n);
    var field=t.GetField(n,statics);if(field!=null)return field.GetValue(null);
    // ScreenDistanceSwitcher.AllowRuntimeUpdate is a static property, not a field.
    var property=t.GetProperty(n,statics);var getter=property?.GetGetMethod(true);
    if(getter!=null&&getter.IsStatic)return property.GetValue(null,null);
    throw new Exception("Missing readable native static field/property "+t.FullName+"."+n);
}
void SetStatic(Type t,string n,object value)
{
    if(t==null)throw new Exception("SetStatic requires a declaring type for "+n);
    var field=t.GetField(n,statics);if(field!=null){field.SetValue(null,value);return;}
    var property=t.GetProperty(n,statics);var setter=property?.GetSetMethod(true);
    if(setter!=null&&setter.IsStatic){property.SetValue(null,value,null);return;}
    throw new Exception("Missing writable native static field/property "+t.FullName+"."+n);
}
object Member(object o,string n)
{
    var t=ObjectType(o,"Member",n,0);var field=t.GetField(n,flags);
    return field!=null?field.GetValue(o):ReadProperty(o,n);
}
Array Typed(Type t,params object[] values){var result=Array.CreateInstance(t,values.Length);for(int i=0;i<values.Length;i++)result.SetValue(values[i],i);return result;}
var targets=(MethodInfo[])Method(pt,"Targets",statics).Invoke(null,null);
var prefix=Method(pt,"StaticWriterPrefix",statics);
var patchInfo=Method(harmonyAssembly.GetType("HarmonyLib.Harmony",true),"GetPatchInfo",statics,typeof(MethodBase));
bool HasOwner(MethodInfo method)
{
    var info=patchInfo.Invoke(null,new object[]{method});if(info==null)return false;
    foreach(var patch in (System.Collections.IEnumerable)Member(info,"Prefixes"))if((string)Member(patch,"owner")==ownerId)return true;
    return false;
}
if(targets.Any(HasOwner))throw new Exception("Disable the live Hi-Z gate before running this fixture; existing static-writer interception will not be borrowed.");
var cameraType=((FieldInfo)Get(layout,"CameraJob")).DeclaringType;
var samplerType=((FieldInfo)Get(layout,"WorkerJob")).DeclaringType;
var gridType=((FieldInfo)Get(layout,"DynamicJob")).DeclaringType;
var switcherType=((FieldInfo)Get(layout,"SwitcherRenderers")).DeclaringType;
var groupOwnerType=samplerType.Assembly.GetType("Koenigz.PerfectCulling.EFT.PerfectCullingCrossSceneGroup",true);
var bakeType=Field(groupOwnerType,"bakeGroups",flags).FieldType.GetElementType();
var bakingVolumeType=samplerType.Assembly.GetType("Koenigz.PerfectCulling.EFT.PerfectCullingCrossSceneVolume",true);
var nativeAssembly=gridType.Assembly;
var observedType=nativeAssembly.GetType("ObservedCullingObject",true);
var queryType=nativeAssembly.GetType("Koenigz.PerfectCulling.EFT.CullingGridVisibilityQueryResult",true);
var contentField=(FieldInfo)Get(layout,"Content");var originalContent=contentField.GetValue(null);
void Complete(object target,FieldInfo field){if(target==null)return;var handle=field.GetValue(target);if(handle!=null)Call(handle,"Complete");}
// SetDirty and exit cell invalidation also use native globals. Drain existing sampler/camera jobs
// before capturing them, then substitute only fixture collections. Never invoke a live native Update.
foreach(var nativeSampler in Resources.FindObjectsOfTypeAll(samplerType))
{
    var threads=(System.Threading.Thread[])((FieldInfo)Get(layout,"Threads")).GetValue(nativeSampler);
    if(threads!=null&&threads.Any(t=>t!=null&&t.IsAlive))throw new Exception("Legacy native PC threads must be stopped before this isolated fixture.");
    var task=(System.Threading.Tasks.Task)((FieldInfo)Get(layout,"AdaptiveTask")).GetValue(nativeSampler);
    if(task!=null&&!task.IsCompleted)throw new Exception("Wait for native adaptive-grid initialization before this isolated fixture.");
    Complete(nativeSampler,(FieldInfo)Get(layout,"WorkerJob"));Complete(nativeSampler,(FieldInfo)Get(layout,"RecomputeJob"));
}
foreach(var nativeCamera in Resources.FindObjectsOfTypeAll(cameraType))Complete(nativeCamera,(FieldInfo)Get(layout,"CameraJob"));
Complete(originalContent,(FieldInfo)Get(layout,"DynamicJob"));Complete(originalContent,(FieldInfo)Get(layout,"StaticJob"));
bool originalWorker=(bool)NativeStatic(samplerType,"disableWorkThread"),originalSwitchers=(bool)NativeStatic(switcherType,"AllowRuntimeUpdate");
var savedStatics=new Dictionary<FieldInfo,object>();
foreach(string n in new[]{"list_0","list_1","list_2","list_3","_staticObjectVisibility","_staticSwitchQueueActivate","_staticSwitchQueueDeactivate","_lastQuery","_lastCullingCellId","_numDynamicVisibleLastFrame"})
{
    var f=Field(gridType,n,statics);savedStatics.Add(f,f.GetValue(null));
}
var activeCellField=Field(samplerType,"_activeCell",statics);var cameraHashField=Field(cameraType,"_lastFrameHash",statics);
savedStatics.Add(activeCellField,activeCellField.GetValue(null));savedStatics.Add(cameraHashField,cameraHashField.GetValue(null));
var objects=new List<GameObject>();var gates=new List<object>();
int checks=0;void Check(bool value,string why){checks++;if(!value)throw new Exception("PC dynamic-grid fixture: "+why);}
GameObject Node(string name){var go=new GameObject("HiZ dynamic-grid fixture "+name);go.SetActive(false);objects.Add(go);return go;}
var grid=System.Runtime.Serialization.FormatterServices.GetUninitializedObject(gridType);
Behaviour camera=null,sampler=null;Renderer renderer=null;object bake=null,observed=null;
try
{
    var cameraObject=Node("camera");cameraObject.AddComponent<Camera>().enabled=false;camera=(Behaviour)cameraObject.AddComponent(cameraType);cameraObject.SetActive(true);
    // Never activate this sampler: Start/OnDestroy.Shutdown own GLOBAL native grid teardown. A never-active
    // Unity component receives neither Start nor OnDestroy; only its enabled bit/default handles are tested.
    sampler=(Behaviour)Node("never-active sampler").AddComponent(samplerType);
    var groupObject=Node("group");var groupOwner=(Behaviour)groupObject.AddComponent(groupOwnerType);
    // CrossSceneGroup is NOT a BakingBehaviour. Only CrossSceneVolume derives from that abstract base.
    // Keep this volume never-active: the intercepted call must skip before its uninitialized bake-descriptor getter.
    var bakingOwner=(Behaviour)Node("never-active baking volume").AddComponent(bakingVolumeType);
    var switcher=(Behaviour)Node("screen switcher").AddComponent(switcherType);
    var detail=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(detail);detail.name="HiZ dynamic-grid fixture detail";detail.transform.SetParent(groupObject.transform,false);renderer=detail.GetComponent<MeshRenderer>();
    var proxyObject=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(proxyObject);proxyObject.transform.SetParent(groupObject.transform,false);var proxyRenderer=proxyObject.GetComponent<MeshRenderer>();
    var shadowObject=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(shadowObject);shadowObject.transform.SetParent(switcher.transform,false);var shadow=shadowObject.GetComponent<MeshRenderer>();shadow.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
    bake=Activator.CreateInstance(bakeType,true);Set(bake,"renderers",new Renderer[]{renderer});Call(bake,"Init");
    Set(bake,"runtimeProxies",new Renderer[]{proxyRenderer});Call(bake,"PushRuntimeRenderer",shadow);
    Set(groupOwner,"bakeGroups",Typed(bakeType,bake));((FieldInfo)Get(layout,"SwitcherRenderers")).SetValue(switcher,new Renderer[]{renderer,proxyRenderer});
    // Never-active owners bypass InitializeGroup(), which normally allocates these queues
    // AND registers AllCrossGroups. Supply only fixture-owned queues; do not touch the registry.
    foreach(string queue in new[]{"_queueActivate","_queueDeactivate"})
        Set(groupOwner,queue,Constructor(Field(groupOwnerType,queue,flags).FieldType,typeof(int)).Invoke(new object[]{65535}));
    observed=Constructor(observedType,typeof(Transform),typeof(float),typeof(float)).Invoke(new object[]{detail.transform,1f,100f});
    WriteProperty(observed,"Index",-1);WriteProperty(observed,"Position",Vector3.zero);
    WriteProperty(observed,"IsVisibleByCamera",true);Call(observed,"SetAutocullingWorkingStatus",true);Call(observed,"SetVisibility",false);
    // Never register with ObservedCullingManager: the real grid job's eligibility setter and CheckVisibility
    // are sufficient, and cannot touch a borrowed manager slot or another player's renderer.
    foreach(string n in new[]{"list_0","list_1","list_2","list_3"})SetStatic(gridType,n,Activator.CreateInstance(Field(gridType,n,statics).FieldType));
    ((System.Collections.IList)NativeStatic(gridType,"list_0")).Add(observed);
    ((System.Collections.IList)NativeStatic(gridType,"list_1")).Add(observed);
    SetStatic(gridType,"_staticObjectVisibility",new System.Collections.BitArray(1,true));
    SetStatic(gridType,"_staticSwitchQueueActivate",new Stack<int>());SetStatic(gridType,"_staticSwitchQueueDeactivate",new Stack<int>());
    var indexType=Field(queryType,"_visibilityIndices",flags).FieldType;
    var constructor=Constructor(queryType,typeof(Vector3),typeof(Bounds[]),indexType);
    var indices=Constructor(indexType,typeof(int)).Invoke(new object[]{1});Set(indices,"Buffer",new ushort[]{0});Set(indices,"Count",1);
    var query=constructor.Invoke(new object[]{Vector3.zero,new[]{new Bounds(Vector3.zero,Vector3.one*10)},indices});SetStatic(gridType,"_lastQuery",query);
    SetStatic(gridType,"_lastCullingCellId",-1);contentField.SetValue(null,grid);
    var dynamicJobType=Nested(gridType,"DynamicVisibilityUpdateJob");
    var dynamicJob=Activator.CreateInstance(dynamicJobType);var execute=Method(dynamicJobType,"Execute",flags,typeof(int));
    void Dynamic(Vector3 position,bool expected)
    {
        WriteProperty(observed,"Position",position);execute.Invoke(dynamicJob,new object[]{0});
        Check((bool)ReadProperty(observed,"IsAutocullVisible")==expected,"native dynamic TestAABB eligibility at "+position);
        Check((bool)ReadProperty(observed,"IsVisible")==expected,"ObservedCullingObject.CheckVisibility consumes changed grid eligibility");
    }
    foreach(bool workerBefore in new[]{false,true})foreach(bool enabledBefore in new[]{false,true})
    {
        SetStatic(samplerType,"disableWorkThread",workerBefore);SetStatic(switcherType,"AllowRuntimeUpdate",originalSwitchers);
        camera.enabled=enabledBefore;sampler.enabled=enabledBefore;groupOwner.enabled=true;switcher.enabled=true;
        renderer.enabled=false;renderer.forceRenderingOff=true;Set(bake,"isGroupEnabled",false);
        proxyRenderer.enabled=true;proxyRenderer.forceRenderingOff=false;shadow.enabled=true;shadow.forceRenderingOff=false;
        var gate=Activator.CreateInstance(gt,true);gates.Add(gate);var saved=Activator.CreateInstance(snapshotType,true);
        Set(saved,"_workerDisabled",workerBefore);Set(saved,"_switchersAllowed",originalSwitchers);Set(gate,"_snapshot",saved);
        Set(gate,"_preparedLayout",layout);Set(gate,"_preparedCameras",Typed(cameraType,camera));Set(gate,"_preparedSamplers",Typed(samplerType,sampler));
        var writers=(System.Collections.IDictionary)Get(saved,"_writers");foreach(var writer in new[]{camera,sampler,groupOwner,switcher})writers.Add(writer,writer.enabled);
        ((System.Collections.IDictionary)Get(saved,"_groups")).Add(bake,false);Call(gate,"CaptureRendererBaseline",renderer);
        Call(gate,"CaptureRendererBaseline",proxyRenderer);Call(gate,"CaptureRendererBaseline",shadow);
        Method(assembly.GetType("FuckThisCulling.PerfectCulling.PcNativeDrain",true),"PauseDrain",statics,snapshotType,cameraType.MakeArrayType(),samplerType.MakeArrayType(),layout.GetType()).Invoke(null,new object[]{saved,Typed(cameraType,camera),Typed(samplerType,sampler),layout});
        Method(pt,"Engage",statics,typeof(object)).Invoke(null,new object[]{gate});
        // Simulate Hi-Z's colour/proxy/shadow ownership after the exact native baseline was captured.
        proxyRenderer.enabled=false;shadow.forceRenderingOff=true;
        Check(camera.enabled==enabledBefore&&sampler.enabled==enabledBefore,"pause/drain preserves exact camera/sampler enabled bits, including originally disabled");
        Check((bool)NativeStatic(samplerType,"disableWorkThread")==workerBefore,"pause/drain preserves original worker flag, both values");
        Check(!groupOwner.enabled&&!switcher.enabled&&!(bool)NativeStatic(switcherType,"AllowRuntimeUpdate"),"only static group/switcher writers paused");
        foreach(var method in targets)Check(HasOwner(method)&&!(bool)prefix.Invoke(null,null),"installed prefix skips "+method.DeclaringType.Name+"."+method.Name);
        Check(!targets.Any(m=>m.Name=="DecompressCallback"||m.Name=="RuntimeUpdateVisibilitySetPackedMT"),"desired-data callbacks are not static renderer-writer targets");
        int counterBefore=(int)Get(groupOwner,"int_0");
        Call(groupOwner,"RuntimeUpdateVisibilitySetPackedMT",(object)null);
        Check((int)Get(groupOwner,"int_0")==counterBefore+1,"packed desired-data update still advances while renderer writers are intercepted");
        targets.Single(m=>m.Name=="UpdateScreenDistanceSwitchMT").Invoke(null,null);
        var activate=(Stack<int>)NativeStatic(gridType,"_staticSwitchQueueActivate");activate.Clear();activate.Push(0);
        WriteProperty(observed,"IsAutocullVisible",false);
        Call(grid,"LateUpdate");Call(grid,"UpdateStaticObjectsSwitchQueue");Call(grid,"UpdateStaticObjects");
        Check(activate.Count==1&&!(bool)ReadProperty(observed,"IsAutocullVisible"),"static grid queue untouched while engaged");
        Call(camera,"CamPreCullOptimized");Call(groupOwner,"UpdateSwitchQueues");Call(bakingOwner,"ToggleAllRenderers",true,false);
        WriteProperty(bake,"IsEnabled",true);Call(bake,"Toggle",false);Call(bake,"Toggle",true);Call(bake,"RuntimeSetForceRenderingOff",false);
        Call(switcher,"Show",false);Call(switcher,"Show",true);Call(switcher,"EnableScreenDistanceSwitcher",false);
        Check(!renderer.enabled&&renderer.forceRenderingOff&&!proxyRenderer.enabled&&shadow.enabled&&shadow.forceRenderingOff&&!(bool)Get(bake,"isGroupEnabled"),"detail/proxy/LOD write leaves and inlined-call parents cannot reclaim geometry");
        camera.transform.position=new Vector3(13,2,7);Call(camera,"Update");
        Check((Vector3)ReadProperty(camera,"ObservePosition")==camera.transform.position,"camera Update still updates dynamic observation point");
        Call(sampler,"LateUpdate");Check(activate.Count==1,"native sampler LateUpdate runs but its static grid handoff is intercepted");
        Dynamic(Vector3.zero,true);Dynamic(new Vector3(100,0,0),false);Dynamic(Vector3.zero,true);
        Check(!renderer.enabled&&renderer.forceRenderingOff&&!proxyRenderer.enabled&&shadow.forceRenderingOff,"dynamic eligibility does not write fixture static geometry");
        bool injected=false;
        try
        {
            if(workerBefore&&enabledBefore)throw new InvalidOperationException("controlled mid-ownership fixture failure");
        }
        catch(InvalidOperationException){injected=true;}
        finally{Call(gate,"Restore");}
        Check(injected==(workerBefore&&enabledBefore),"normal and controlled failure exits both restore through the production gate");
        Check(camera.enabled==enabledBefore&&sampler.enabled==enabledBefore&&groupOwner.enabled&&switcher.enabled,"exact writer enabled bits restored");
        Check((bool)NativeStatic(samplerType,"disableWorkThread")==workerBefore&&(bool)NativeStatic(switcherType,"AllowRuntimeUpdate")==originalSwitchers,"exact global gates restored");
        Check(!renderer.enabled&&renderer.forceRenderingOff&&proxyRenderer.enabled&&!proxyRenderer.forceRenderingOff&&shadow.enabled&&!shadow.forceRenderingOff&&shadow.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly&&!(bool)Get(bake,"isGroupEnabled"),"exact detail/proxy/shadow and group baseline restored before releasing interception");
        foreach(var method in targets)Check(!HasOwner(method)&&(bool)prefix.Invoke(null,null),"restored vanilla prefix contract for "+method.Name);
        // Prove real guarded leaves run again, not just the shared prefix's return value.
        Call(bake,"Toggle",true);Call(bake,"RuntimeSetForceRenderingOff",false);Check(renderer.enabled&&!renderer.forceRenderingOff&&!shadow.forceRenderingOff&&!proxyRenderer.enabled,"vanilla bake detail/shadow and inverse proxy writes run again");
        Call(bake,"Toggle",false);Check(proxyRenderer.enabled,"vanilla proxy can be re-enabled again");
        Call(switcher,"Show",false);Check(!renderer.enabled&&!proxyRenderer.enabled,"vanilla switcher writer runs again");
        WriteProperty(observed,"IsAutocullVisible",false);Call(grid,"LateUpdate");
        Check(activate.Count==0&&(bool)ReadProperty(observed,"IsAutocullVisible"),"vanilla static switch queue resumes");
        Call(gate,"Restore");Check((bool)prefix.Invoke(null,null),"duplicate restore leaves vanilla behavior");
    }
    Check(EditorApplication.isPaused,"Editor remains paused");
    return "PC_DYNAMIC_GRID_PASS checks="+checks+"; all static prefix registrations/toggle contracts; native renderer leaves blocked then resumed; camera observation Update and sampler LateUpdate kept live; both original enabled/worker flag values; exact restore and duplicate exit; native DynamicVisibilityUpdateJob.Execute -> TestAABB -> ObservedCullingObject eligibility/visibility inside/outside/inside. Coverage gap: no live sampler Update/overlap/snap/recompute, cell transition/decompression, manager registration/player renderer dispatch, runtime visuals or FPS measured; sampler is fixture-owned never-active to avoid global Shutdown.";
}
finally
{
    try{foreach(var gate in gates)Call(gate,"Restore");}
    finally
    {
        // No fixture jobs were scheduled: Execute was called synchronously on the real native job struct.
        try
        {
            contentField.SetValue(null,originalContent);
            SetStatic(samplerType,"disableWorkThread",originalWorker);SetStatic(switcherType,"AllowRuntimeUpdate",originalSwitchers);
            foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);
        }
        finally
        {
            // Camera OnDisable also calls SetDirty, so restore the original static hash AFTER destruction.
            foreach(var pair in savedStatics)pair.Key.SetValue(null,pair.Value);EditorApplication.isPaused=true;
        }
    }
}
