// Editor bridge method body: production native-write ORDER for disabled LODGroups, real components, no rendering or GPU state.
// Rule pinned here: a disabled group is re-enabled BEFORE any of its members is revealed, and a gate hold is released only AFTER the group.
// A sink on NativeWriteTrace (reached by reflection) sees every Renderer/LODGroup write the engine and gate make, in order.
if(EditorApplication.isPlaying||!EditorApplication.isPaused)throw new Exception("Suppression order fixture requires already-paused Edit mode.");
@@FIXTURE_KIT@@
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var et=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var gt=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
var lodType=assembly.GetType("FuckThisCulling.Engine.DisabledLodController",true);
var shadowStateType=assembly.GetType("FuckThisCulling.Engine.ShadowLodState",true);var shadowGroupType=assembly.GetType("FuckThisCulling.Engine.ShadowGroupState",true);
var traceType=assembly.GetType("FuckThisCulling.Diagnostics.NativeWriteTrace",true);
var attach=traceType.GetMethod("Attach",statics)??throw new MissingMethodException("NativeWriteTrace.Attach");
var detach=traceType.GetMethod("Detach",statics)??throw new MissingMethodException("NativeWriteTrace.Detach");
var record=traceType.GetMethod("Record",statics)??throw new MissingMethodException("NativeWriteTrace.Record");
int wEnabled=(int)KitStatic(traceType,"RendererEnabled"),wForce=(int)KitStatic(traceType,"ForceRenderingOff"),wShadow=(int)KitStatic(traceType,"ShadowCastingMode"),wLod=(int)KitStatic(traceType,"LodGroupEnabled");
int shadowsOnly=(int)UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Suppression order fixture: "+why);}
var objects=new List<GameObject>();var engines=new List<object>();
GameObject ObjectFor(string name)
{
    var go=new GameObject("HiZ suppression order fixture "+name);objects.Add(go);go.layer=31;go.transform.position=new Vector3(30000,10000,0);return go;
}
MeshRenderer Cube(string name,Transform parent)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(go);go.name="HiZ suppression order fixture "+name;go.layer=31;
    go.transform.SetParent(parent,false);return go.GetComponent<MeshRenderer>();
}
// Two levels: L0 = {A,B}, L1 = {C,D}.
LODGroup Group(string name,out MeshRenderer[] members)
{
    var root=ObjectFor(name);var group=root.AddComponent<LODGroup>();
    members=new[]{Cube(name+" L0 A",root.transform),Cube(name+" L0 B",root.transform),Cube(name+" L1 C",root.transform),Cube(name+" L1 D",root.transform)};
    group.SetLODs(new[]{new LOD(.5f,new Renderer[]{members[0],members[1]}),new LOD(.1f,new Renderer[]{members[2],members[3]})});
    group.RecalculateBounds();return group;
}
LODGroup GroupWithShadow(string name,out MeshRenderer[] members,out MeshRenderer proxy)
{
    var group=Group(name,out members);proxy=Cube(name+" shadow proxy",group.transform);
    proxy.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
    group.SetLODs(new[]{new LOD(.5f,new Renderer[]{members[0],members[1]}),new LOD(.1f,new Renderer[]{members[2],members[3],proxy})});
    group.RecalculateBounds();return group;
}
// Same engine rig as DisabledLodCpuFixture (the kit initializes the DisabledLods fields), DisableHiddenLodGroups pinned on.
object Engine(int capacity=64)
{
    var settings=KitSettings(assembly,("PreservedShadowRadius",0f),("PreservedShadowMinDiameter",0f),("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("BoundsScale",1.05f),("BoundsPadding",.75f),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("DisableHiddenLodGroups",true));
    var engine=KitEngine(assembly,capacity,settings,KitHost(assembly,null,"D"),null);engines.Add(engine);return engine;
}
int[] RegisterAll(object engine,MeshRenderer[] members)=>members.Select(renderer=>KitRegister(engine,renderer)).ToArray();
void EnsureDictionary(object owner,string name){if(KitGet(owner,name)==null){var field=owner.GetType().GetField(name,flags);field.SetValue(owner,Activator.CreateInstance(field.FieldType));}}
object LinkSiblingShadow(object engine,LODGroup group,MeshRenderer proxy,int[] indices,out object shadowState)
{
    // Inject only completed topology; Hide/Restore/SetGroupSuppressed drive the production ownership and proxy writes. The topology (per-slot groups, renderer-group map,
    // sibling proxies and groups) belongs to the ShadowProxyController; the disabled-LOD controller learns the state through IndexShadowState, as the finalize step does.
    var shadowsOf=KitShadows(engine);
    foreach(string n in new[]{"_rendererGroups","_siblingProxies","_siblingGroups"})EnsureDictionary(shadowsOf,n);
    shadowState=Activator.CreateInstance(shadowStateType,true);
    KitSet(shadowState,"renderer",proxy);KitSet(shadowState,"sibling",true);KitSet(shadowState,"drawGroups",1);
    var shadows=Array.CreateInstance(shadowStateType,1);shadows.SetValue(shadowState,0);
    var shadowGroup=Activator.CreateInstance(shadowGroupType,true);
    KitSet(shadowGroup,"sibling",true);KitSet(shadowGroup,"parent",group.transform);KitSet(shadowGroup,"shadows",shadows);
    KitSet(shadowGroup,"linked",indices.Length);KitSet(shadowGroup,"visible",indices.Length);KitSet(shadowGroup,"shadowKept",0);
    ((System.Collections.IDictionary)KitGet(shadowsOf,"_siblingProxies")).Add(proxy,shadowState);
    ((System.Collections.IDictionary)KitGet(shadowsOf,"_siblingGroups")).Add(group.transform,shadowGroup);
    foreach(int index in indices)
    {
        var groups=(System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(shadowGroupType));
        groups.Add(shadowGroup);((Array)KitGet(shadowsOf,"_slotGroups")).SetValue(groups,index);
        ((System.Collections.IDictionary)KitGet(shadowsOf,"_rendererGroups")).Add(KitRenderer(engine,index),groups);
    }
    KitCall(KitDisabledLods(engine),"IndexShadowState",shadowState);
    KitSet(shadowsOf,"SiblingShadowGroups",1);KitSet(shadowsOf,"SiblingShadowProxies",1);return shadowGroup;
}
void HideAll(object engine,int[] indices){foreach(int index in indices)KitHide(engine,index);}
// The Editor stays paused: invalidate only the production frame stamp, not Time or global state.
void NextFrame(object engine){KitSet(KitLodSwitch(engine),"_budgetFrame",Time.frameCount-1);}
// The Editor clock cannot be advanced: shift a queued group's dwell start and slot time into the past instead.
float dwell=(float)KitStatic(lodType,"DwellSeconds");
void AgeAll(object engine)
{
    foreach(var state in ((System.Collections.IDictionary)KitGet(KitLodResolver(engine),"_groups")).Values)
    {
        float since=(float)KitGet(state,"hiddenSince");if(!(bool)KitGet(state,"queued")||since<0f)continue;
        KitSet(state,"hiddenSince",since-dwell-1f);KitSet(state,"queuedAt",(float)KitGet(state,"queuedAt")-dwell-1f);
    }
}
void Apply(object engine){AgeAll(engine);KitApplyDisabledLods(engine,KitConsumeContext(engine,false));}
// Engine-owned hides only: every member hidden through production Hide, group disabled through production ApplyDisabledLods.
(LODGroup group,MeshRenderer[] members,int[] indices) Disabled(object engine,string name)
{
    var group=Group(name,out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);
    NextFrame(engine);Apply(engine);return (group,members,indices);
}
// Registered colour members plus a managed sibling proxy that production suppresses through its enabled=false writer (PC shadow LOD).
(LODGroup group,MeshRenderer[] members,MeshRenderer proxy,int[] indices) Mixed(object engine,string name)
{
    var group=GroupWithShadow(name,out var members,out var proxy);var indices=RegisterAll(engine,members);
    LinkSiblingShadow(engine,group,proxy,indices,out var shadowState);HideAll(engine,indices);NextFrame(engine);Apply(engine);
    Check(!proxy.enabled&&!proxy.forceRenderingOff&&(bool)KitGet(shadowState,"suppressed"),name+": setup did not suppress the proxy through enabled=false");
    return (group,members,proxy,indices);
}
// PC gate rig: retained/follower state for an engine-registered PC detail, hidden through the production gate writer (ApplyRetainedVisibility),
// so the gate hooks (the tracker's DetailHidden) fire exactly as in D. No native decode, bake groups, cameras or jobs are involved.
var retainedType=assembly.GetType("FuckThisCulling.PerfectCulling.PcRetainedDetails",true).GetNestedType("RetainedDetail",BindingFlags.NonPublic);var gateFlagsType=gt.GetNestedType("Flags",BindingFlags.NonPublic);var snapshotType=gt.GetNestedType("Snapshot",BindingFlags.NonPublic);
var gateLayout=Activator.CreateInstance(assembly.GetType("FuckThisCulling.PerfectCulling.PcLayout",true),true);
var samplerType=((FieldInfo)KitGet(gateLayout,"RecomputeJob")).DeclaringType;var switcherType=((FieldInfo)KitGet(gateLayout,"SwitcherRenderers")).DeclaringType;
bool originalWorker=(bool)KitStatic(samplerType,"disableWorkThread"),originalAllow=(bool)KitStatic(switcherType,"AllowRuntimeUpdate");
void GateRig(object gate)
{
    if(KitGet(gate,"_snapshot")!=null)return;
    var saved=Activator.CreateInstance(snapshotType,true);KitSet(saved,"_workerDisabled",originalWorker);KitSet(saved,"_switchersAllowed",originalAllow);KitSet(gate,"_snapshot",saved);
}
void GateHold(object engine,MeshRenderer renderer,bool follower)
{
    var gate=KitGate(engine);GateRig(gate);
    var baseline=Activator.CreateInstance(gateFlagsType);KitSet(baseline,"Enabled",true);KitSet(baseline,"Forced",false);
    ((System.Collections.IDictionary)KitGet(KitGet(gate,"_snapshot"),"_renderers")).Add(renderer,baseline);
    ((HashSet<Renderer>)KitGet(gate,"_details")).Add(renderer);
    var state=Activator.CreateInstance(retainedType,true);
    KitSet(state,"Baseline",baseline);KitSet(state,"ExpectedEnabled",true);KitSet(state,"ExpectedForced",false);KitSet(state,"Follower",follower);KitSet(state,"Uncertain",follower);
    if(follower){((List<Renderer>)KitGet(gate,"Retained._followers._followOrder")).Add(renderer);KitSet(state,"InFollowOrder",true);}
    ((System.Collections.IDictionary)KitGet(gate,"Retained._retainedDetails")).Add(renderer,state);((System.Collections.IDictionary)KitGet(gate,"Retained._retainedHistory")).Add(renderer,state);
    // The engine's per-slot history memos are valid only for the ledger's history epoch; this direct injection bypasses the ledger's writers.
    KitSet(gate,"Retained._historyEpoch",(int)KitGet(gate,"Retained._historyEpoch")+1);
    KitCall(KitGet(gate,"Retained"),"ApplyRetainedVisibility",renderer,false);
}
// Three engine-owned hides plus one gate-held follower (as DisabledLodCpuFixture "gate mix"): the gate hold counts as the fourth hidden member.
(LODGroup group,MeshRenderer[] members,int[] indices) GateHeld(object engine,string name)
{
    var group=Group(name,out var members);var indices=RegisterAll(engine,members);
    for(int i=0;i<members.Length-1;i++)KitHide(engine,indices[i]);
    GateHold(engine,members[members.Length-1],true);
    Check(KitGateHeld(engine,indices[members.Length-1])&&!KitOwned(engine,indices[members.Length-1]),name+": setup did not leave the last member gate-held");
    NextFrame(engine);Apply(engine);return (group,members,indices);
}

// ---- Sink and checker ------------------------------------------------------------------------------------------------------------
var log=new List<(int id,int write,int value)>();
var violations=new List<string>();var sinkErrors=new List<string>();
var memberGroup=new Dictionary<int,LODGroup>();
bool armed=false,gatePath=false;string pathName="";object pathEngine=null;int pathGroupId=0,watchId=0;int[] pathHeld=new int[0];
int pathReveals=0,pathGroupEnables=0,watchReveals=0;
Action<UnityEngine.Object,int,int> sink=(target,write,value)=>
{
    try
    {
        int id=target.GetInstanceID();log.Add((id,write,value));
        if(!armed)return;
        if(write==wLod)
        {
            if(value!=1)return;
            pathGroupEnables++;
            // Hold check: the group is released while the gate still holds every member it held when the path started.
            if(gatePath&&id==pathGroupId)foreach(int slot in pathHeld)if(!KitGateHeld(pathEngine,slot))violations.Add(pathName+": LODGroup re-enabled after gate hold of slot "+slot+" was already cleared");
            return;
        }
        bool reveal=write==wEnabled&&value==1||write==wForce&&value==0||write==wShadow&&value!=shadowsOnly;
        if(!reveal||!memberGroup.TryGetValue(id,out var group))return;
        pathReveals++;if(id==watchId)watchReveals++;
        // Reveal check: the member is revealed only while its LODGroup is already enabled.
        if(group==null||!group.enabled)violations.Add(pathName+": member "+target.name+" revealed (write "+write+"="+value+") while its LODGroup was still disabled");
    }
    catch(Exception error){sinkErrors.Add(pathName+": "+error.GetType().Name+": "+error.Message);}
};
void Arm(string name,bool gate,object engine,LODGroup group,MeshRenderer[] tracked,int[] held,MeshRenderer watch)
{
    Check(!group.enabled,"setup did not disable group ("+name+")");
    foreach(var renderer in tracked)memberGroup[renderer.GetInstanceID()]=group;
    pathName=name;gatePath=gate;pathEngine=engine;pathGroupId=group.GetInstanceID();watchId=watch!=null?watch.GetInstanceID():0;pathHeld=held;
    pathReveals=pathGroupEnables=watchReveals=0;violations.Clear();
}
int paths=0,reveals=0;
// One path from a fresh setup: Arm asserts the precondition, act performs the production call, the sink checks order while it runs.
void Run(string name,bool gate,object engine,LODGroup group,MeshRenderer[] tracked,int[] held,MeshRenderer watch,Action act)
{
    Arm(name,gate,engine,group,tracked,held,watch);
    armed=true;
    try{act();}
    finally{armed=false;}
    Check(sinkErrors.Count==0,"sink failed: "+string.Join("; ",sinkErrors));
    Check(gate?pathGroupEnables>=1:pathReveals>=1,"path not exercised: "+name);
    Check(watch==null||watchReveals>=1,"path not exercised: "+name);
    Check(violations.Count==0,string.Join("; ",violations));
    Check(group.enabled,name+": group is still disabled after the path");
    paths++;reveals+=pathReveals;
}
bool attached=false;
try
{
    attach.Invoke(null,new object[]{sink});attached=true;
    {
        var engine=Engine();var s=Disabled(engine,"Restore");
        Run("Restore",false,engine,s.group,s.members,s.indices,null,()=>KitRestore(engine,s.indices[0]));
    }
    {
        var engine=Engine();var s=Disabled(engine,"RestoreAll");
        Run("RestoreAll",false,engine,s.group,s.members,s.indices,null,()=>KitRestoreAll(engine));
    }
    {
        var engine=Engine();var s=GateHeld(engine,"gate DetailDrawable");var slot=s.indices[s.members.Length-1];
        Run("gate DetailDrawable",true,engine,s.group,s.members,new[]{slot},null,()=>KitGateDetailDrawable(engine,s.members[s.members.Length-1]));
        Check(!KitGateHeld(engine,slot),"gate DetailDrawable did not clear the hold after releasing the group");
    }
    {
        var engine=Engine();var s=GateHeld(engine,"gate AllDetailsDrawable");var slot=s.indices[s.members.Length-1];
        Run("gate AllDetailsDrawable",true,engine,s.group,s.members,new[]{slot},null,()=>KitGateAllDetailsDrawable(engine));
        Check(!KitGateHeld(engine,slot),"gate AllDetailsDrawable did not clear the hold after releasing the group");
    }
    {
        var engine=Engine();var s=Mixed(engine,"shadow proxy reveal");
        Run("shadow proxy reveal",false,engine,s.group,s.members.Concat(new[]{s.proxy}).ToArray(),s.indices,s.proxy,()=>KitRestore(engine,s.indices[0]));
        Check(s.proxy.enabled&&!s.proxy.forceRenderingOff,"shadow proxy reveal left the proxy hidden");
    }
    {
        var engine=Engine();var s=Disabled(engine,"RetireEntry");
        Run("RetireEntry",false,engine,s.group,s.members,s.indices,null,()=>KitRetire(engine,s.indices[0]));
    }
    {
        var engine=Engine();var s=Disabled(engine,"Dispose");
        // Empty slots and null GPU resources make the actual Dispose path CPU-only: no readback wait occurs.
        Run("Dispose",false,engine,s.group,s.members,s.indices,null,()=>KitDispose(engine));
    }
    Check(paths==7,"fixture ran "+paths+" paths, expected 7");
    // Negative control: a reveal written while the group is disabled must be flagged by the very same checker.
    {
        var engine=Engine();var s=Disabled(engine,"negative control");
        Arm("negative control",false,engine,s.group,s.members,s.indices,null);
        armed=true;
        try{record.Invoke(null,new object[]{s.members[0],wForce,0});}
        finally{armed=false;}
        Check(sinkErrors.Count==0,"sink failed in the negative control: "+string.Join("; ",sinkErrors));
        Check(!s.group.enabled&&s.members[0].forceRenderingOff,"negative control must not change native state");
        Check(violations.Count==1&&pathReveals==1,"negative control was not flagged by the reveal check");
        violations.Clear();
    }
    Check(log.Count>0&&log.Any(r=>r.write==wLod&&r.value==0)&&log.Any(r=>r.write==wLod&&r.value==1),"the ordered log recorded no LODGroup disable/enable pair");
    Check(EditorApplication.isPaused&&!EditorApplication.isPlaying,"Editor remains in paused Edit mode");
    var result="SUPPRESSION_ORDER_PASS paths="+paths+" reveals="+reveals+" negative=tripped; checks="+checks+"; records="+log.Count;
    System.IO.File.WriteAllText("@@OUT@@/suppression-order.txt",result);return result;
}
finally
{
    try{if(attached)detach.Invoke(null,null);}
    finally
    {
        try{foreach(var engine in engines)KitRestoreAll(engine);}
        finally{foreach(var go in objects)if(go!=null)UnityEngine.Object.DestroyImmediate(go);EditorApplication.isPaused=true;}
    }
}
