// Editor bridge method body: production ownership/LODGroup-disable paths, real components, no rendering or GPU state.
// LODGroup.enabled is directly observable, so every transition below asserts the real component state, not only journals/counters.
if(EditorApplication.isPlaying||!EditorApplication.isPaused)throw new Exception("Disabled LOD fixture requires already-paused Edit mode.");
@@FIXTURE_KIT@@
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var et=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var gt=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
var lodType=assembly.GetType("FuckThisCulling.Engine.DisabledLodController",true);
var shadowStateType=assembly.GetType("FuckThisCulling.Engine.ShadowLodState",true);var shadowGroupType=assembly.GetType("FuckThisCulling.Engine.ShadowGroupState",true);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Disabled LOD fixture: "+why);}
var objects=new List<GameObject>();var engines=new List<object>();
GameObject ObjectFor(string name)
{
    var go=new GameObject("HiZ disabled LOD fixture "+name);objects.Add(go);go.layer=31;go.transform.position=new Vector3(30000,10000,0);return go;
}
MeshRenderer Cube(string name,Transform parent)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(go);go.name="HiZ disabled LOD fixture "+name;go.layer=31;
    go.transform.SetParent(parent,false);return go.GetComponent<MeshRenderer>();
}
// Two levels: L0 = {A,B}, L1 = {C}.
LODGroup Group(string name,out MeshRenderer[] members)
{
    var root=ObjectFor(name);var group=root.AddComponent<LODGroup>();
    members=new[]{Cube(name+" L0 A",root.transform),Cube(name+" L0 B",root.transform),Cube(name+" L1",root.transform)};
    group.SetLODs(new[]{new LOD(.5f,new Renderer[]{members[0],members[1]}),new LOD(.1f,new Renderer[]{members[2]})});
    group.RecalculateBounds();return group;
}
LODGroup Single(string name,out MeshRenderer member)
{
    var root=ObjectFor(name);var group=root.AddComponent<LODGroup>();member=Cube(name+" only",root.transform);
    group.SetLODs(new[]{new LOD(.1f,new Renderer[]{member})});group.RecalculateBounds();return group;
}
LODGroup GroupWithShadow(string name,out MeshRenderer[] members,out MeshRenderer proxy)
{
    var group=Group(name,out members);proxy=Cube(name+" shadow proxy",group.transform);
    proxy.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
    group.SetLODs(new[]{new LOD(.5f,new Renderer[]{members[0],members[1]}),new LOD(.1f,new Renderer[]{members[2],proxy})});
    group.RecalculateBounds();return group;
}
// Mirrors ShadowPolicyCpuFixture's initialized registry (real AddCandidate/Hide/Restore/RetireEntry) without GPU state;
// the kit builds the engine through its production constructor and starts it outside the shadow-topology preparing phase.
object Engine(bool enabled=true,int capacity=32,bool keep=false)
{
    var settings=KitSettings(assembly,("PreservedShadowRadius",keep?1e9f:0f),("PreservedShadowMinDiameter",0f),("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("BoundsScale",1.05f),("BoundsPadding",.75f),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("DisableHiddenLodGroups",enabled));
    var engine=KitEngine(assembly,capacity,settings,KitHost(assembly,null,"D"),null);engines.Add(engine);return engine;
}
int[] RegisterAll(object engine,MeshRenderer[] members)=>members.Select(renderer=>KitRegister(engine,renderer)).ToArray();
bool LaneBit(object engine,int index,int bit)=>KitHeldBit(engine,index,bit);
bool HeldBit(object engine,int index)=>LaneBit(engine,index,0);
bool HiddenBit(object engine,int index)=>LaneBit(engine,index,1);
void EnsureDictionary(object owner,string name){if(KitGet(owner,name)==null){var field=owner.GetType().GetField(name,flags);field.SetValue(owner,Activator.CreateInstance(field.FieldType));}}
object LinkSiblingShadow(object engine,LODGroup group,MeshRenderer proxy,int[] indices,out object shadowState)
{
    // Inject only completed topology. Hide/Restore/SetGroupSuppressed drive the production ownership,
    // linked visibility, drawGroups and proxy-write transitions below. The topology (per-slot groups, renderer-group map, sibling proxies and groups) belongs to the
    // ShadowProxyController; the disabled-LOD controller learns the state through IndexShadowState, as the finalize step does.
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
object State(object engine,LODGroup group)=>((System.Collections.IDictionary)KitGet(KitLodResolver(engine),"_groups"))[group];
bool Flag(object obj,string name)=>(bool)KitGet(obj,name);
int Count(object obj,string name)=>(int)KitGet(obj,name);
int Pending(object engine)=>((System.Collections.IList)KitGet(KitLodSwitch(engine),"_queue")).Count-Count(KitLodSwitch(engine),"_queueHead");
System.Collections.IList Active(object engine)=>(System.Collections.IList)KitGet(KitLodSwitch(engine),"_active");
string Status(object engine)=>(string)KitGet(engine,"DisabledLodStatus");
void HideAll(object engine,int[] indices){foreach(int index in indices)KitHide(engine,index);}
void NextFrame(object engine)
{
    // The Editor stays paused: invalidate only the production frame stamp, not Time or global state.
    KitSet(KitLodSwitch(engine),"_budgetFrame",Time.frameCount-1);
}
// The Editor clock cannot be advanced: shift a queued group's dwell start and slot time into the past instead (Pump/Apply age every queued group).
float dwell=(float)KitStatic(lodType,"DwellSeconds");
void AgeGroup(object state)
{
    float since=(float)KitGet(state,"hiddenSince");if(!Flag(state,"queued")||since<0f)return;
    KitSet(state,"hiddenSince",since-dwell-1f);KitSet(state,"queuedAt",(float)KitGet(state,"queuedAt")-dwell-1f);
}
void AgeAll(object engine){foreach(var state in ((System.Collections.IDictionary)KitGet(KitLodResolver(engine),"_groups")).Values)AgeGroup(state);}
void Pump(object engine){AgeAll(engine);PumpRaw(engine);}
void PumpRaw(object engine)=>KitPumpOnly(engine,KitConsumeContext(engine,false));
void Apply(object engine){AgeAll(engine);ApplyRaw(engine);}
void ApplyRaw(object engine)=>KitApplyDisabledLods(engine,KitCallAny(engine,"Context"));
// Makes the membership pass due (the Editor clock cannot be advanced), so each Audit call runs one pass as it did when the pass was per-frame; the pacing blocks drive "_nextMembershipPassAt" themselves.
void Audit(object engine){KitSet(KitLodSwitch(engine),"_nextMembershipPassAt",0f);KitCall(KitLodSwitch(engine),"Audit");}
// The disabled-LOD controller's census takes the engine's apply guard as an argument; slot links and resolution live in the membership's per-slot arrays.
string CensusGroup(object engine,LODGroup group)=>(string)KitCall(KitDisabledLods(engine),"CensusGroup",group,(bool)KitGetAny(engine,"DisabledLodApplyBlocked"));
string CensusMember(object engine,Renderer member)=>(string)KitCall(KitDisabledLods(engine),"CensusMember",member);
object SlotGroup(object engine,int slot)=>((Array)KitGet(KitLodMembership(engine),"_slotGroups")).GetValue(slot);
bool Resolved(object engine,int slot)=>(bool)KitCall(KitDisabledLods(engine),"IsResolved",slot);
// The controller's shadow-state index is not rebuilt lazily from the engine any more: re-index the hand-linked states, as the finalize step does after a reset.
void ResetShadowStates(object engine,params object[] states){KitCall(KitDisabledLods(engine),"ResetShadowStates");foreach(var s in states)KitCall(KitDisabledLods(engine),"IndexShadowState",s);}
// A registered, fully hidden, applied group on the next frame.
(LODGroup group,MeshRenderer[] members,int[] indices,object state) Disabled(object engine,string name)
{
    var group=Group(name,out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);var state=State(engine,group);
    NextFrame(engine);Apply(engine);
    Check(!group.enabled&&Flag(state,"disabled")&&members.All(r=>r.forceRenderingOff),name+" setup disables the fully hidden group");
    return (group,members,indices,state);
}
// Registered colour members plus a managed sibling proxy; hidden and disabled through production ownership.
(LODGroup group,MeshRenderer[] members,MeshRenderer proxy,int[] indices,object shadowGroup,object shadowState,object state) Mixed(object engine,string name,bool proxyUsesForce)
{
    var group=GroupWithShadow(name,out var members,out var proxy);var indices=RegisterAll(engine,members);
    if(proxyUsesForce)((HashSet<Renderer>)KitGet(KitGate(engine),"_externalEnabledWriters")).Add(proxy);
    var shadowGroup=LinkSiblingShadow(engine,group,proxy,indices,out var shadowState);
    HideAll(engine,indices);var state=State(engine,group);NextFrame(engine);Apply(engine);
    Check(!group.enabled&&Flag(state,"disabled")&&Flag(shadowState,"suppressed"),name+" setup disables the fully hidden colour/shadow group");
    return (group,members,proxy,indices,shadowGroup,shadowState,state);
}
// PC gate rig: retained/follower state for an engine-registered PC detail, hidden through the production gate writer (ApplyRetainedVisibility),
// so the engine hooks fire exactly as in D. No native decode, bake groups, cameras or jobs are involved.
var retainedType=assembly.GetType("FuckThisCulling.PerfectCulling.PcRetainedDetails",true).GetNestedType("RetainedDetail",BindingFlags.NonPublic);var gateFlagsType=gt.GetNestedType("Flags",BindingFlags.NonPublic);var snapshotType=gt.GetNestedType("Snapshot",BindingFlags.NonPublic);
var gateLayout=Activator.CreateInstance(assembly.GetType("FuckThisCulling.PerfectCulling.PcLayout",true),true);
var samplerType=((FieldInfo)KitGet(gateLayout,"RecomputeJob")).DeclaringType;var switcherType=((FieldInfo)KitGet(gateLayout,"SwitcherRenderers")).DeclaringType;
bool originalWorker=(bool)KitStatic(samplerType,"disableWorkThread"),originalAllow=(bool)KitStatic(switcherType,"AllowRuntimeUpdate");
object RetainedOf(object gate)=>KitGet(gate,"Retained");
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
    KitCall(RetainedOf(gate),"ApplyRetainedVisibility",renderer,false);
}
// A snippet cannot declare an IPcGateHoldObserver, so the order of the gate's hold callbacks against the native writes is observed through
// NativeWriteTrace, which records every Renderer/LODGroup write right AFTER it happens. The engine (the bound observer) re-enables the group
// inside DetailDrawable/AllDetailsDrawable, before the gate writes the member: the group-enable write must therefore see the held member still hidden.
var traceType=assembly.GetType("FuckThisCulling.Diagnostics.NativeWriteTrace",true);
int wEnabled=(int)KitStatic(traceType,"RendererEnabled"),wLod=(int)KitStatic(traceType,"LodGroupEnabled");
void Traced(Action<UnityEngine.Object,int,int> sink,Action act)
{
    const BindingFlags traceFlags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    traceType.GetMethod("Attach",traceFlags).Invoke(null,new object[]{sink});
    try{act();}
    finally{traceType.GetMethod("Detach",traceFlags).Invoke(null,null);}
}
Action<UnityEngine.Object,int,int> GroupEnableObserver(LODGroup group,MeshRenderer member,List<string> order)=>(target,write,value)=>
{
    if(write==wLod&&value==1&&target==group)order.Add((group.enabled?"group enabled":"group disabled")+"/"+(member.enabled?"member drawable":"member hidden"));
};
try
{
    int perFrame=(int)KitStatic(lodType,"GroupsPerFrame");
    int auditPerFrame=(int)KitStatic(lodType,"AuditGroupsPerFrame");
    int membershipPerFrame=(int)KitStatic(lodType,"MembershipChecksPerFrame");
    float membershipInterval=(float)KitStatic(lodType,"MembershipCheckIntervalSeconds");
    float revalidateSeconds=(float)KitStatic(lodType,"MembershipRevalidateSeconds");
    int validationCap=(int)KitStatic(lodType,"ApplyValidationsPerFrame");
    Check(perFrame==128&&auditPerFrame==32&&membershipPerFrame==2&&membershipInterval==.05f&&revalidateSeconds==5f&&validationCap==8,"new-disable budget is 128, apply-time membership walks 8, audit visits are 32 per frame, membership passes check at most 2 groups once per 0.05 s, apply revalidates membership after 5 s");
    {
        var engine=Engine(false);var group=Group("setting off",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);Pump(engine);
        Check(members.All(r=>r.forceRenderingOff)&&indices.All(i=>KitOwned(engine,i)),"setting off still uses ordinary renderer-owned hides");
        Check(group.enabled&&((System.Collections.IDictionary)KitGet(KitLodResolver(engine),"_groups")).Count==0&&Pending(engine)==0&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&Count(KitDisabledLods(engine),"TrackedGroupCount")==0&&Status(engine)=="","setting off never tracks, queues or disables a fully hidden group");
        Check(KitStat(KitDisabledLods(engine),"Applies")==0&&KitStat(KitDisabledLods(engine),"Releases")==0,"setting off keeps apply/release counters zero");
        KitRestoreAll(engine);Check(group.enabled&&members.All(r=>!r.forceRenderingOff)&&KitStat(KitDisabledLods(engine),"Releases")==0,"setting off restores ordinary native flags without any LOD release");
    }
    {
        var engine=Engine();var group=Group("partial full and restore",out var members);var indices=RegisterAll(engine,members);
        Check(group.enabled&&group.lodCount==2&&group.GetLODs()[0].renderers.Length==2&&group.GetLODs()[1].renderers.Length==1,"real enabled LODGroup has two levels with two/one MeshRenderer members");
        KitHide(engine,indices[0]);KitHide(engine,indices[1]);var state=State(engine,group);Pump(engine);
        Check(Count(state,"hidden")==2&&group.enabled&&!Flag(state,"disabled")&&!Flag(state,"queued")&&Pending(engine)==0&&KitStat(KitDisabledLods(engine),"Applies")==0,"all but one member hidden leaves the group enabled and unqueued");
        KitHide(engine,indices[2]);
        Check(Count(state,"hidden")==3&&Flag(state,"queued")&&Pending(engine)==1&&group.enabled&&!Flag(state,"disabled"),"last member hide queues but does not disable before the pump end");
        Pump(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&Count(state,"activeIndex")==0&&Count(KitDisabledLods(engine),"DisabledGroupCount")==1&&Count(KitDisabledLods(engine),"TrackedGroupCount")==1&&KitStat(KitDisabledLods(engine),"Applies")==1&&Pending(engine)==0&&Active(engine).Count==1,"suppression pump end disables exactly one fully hidden group");
        Check(Status(engine)==" disabledLods=1/1 ineligible=0","enabled-experiment status reports active/tracked and ineligible counts");
        Check(group.lodCount==2&&members.All(r=>r.enabled&&r.forceRenderingOff),"disabling preserves LOD membership and every member's individual hidden flag");
        long releases=KitStat(KitDisabledLods(engine),"Releases");KitRestore(engine,indices[0]);
        Check(group.enabled&&!Flag(state,"disabled")&&Count(state,"activeIndex")==-1&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"Releases")==releases+1&&!members[0].forceRenderingOff,"one Restore re-enables the group at the moment the member's flags are restored");
        Check(members[0].enabled&&members[1].forceRenderingOff&&members[2].forceRenderingOff&&!KitOwned(engine,indices[0])&&KitOwned(engine,indices[1])&&Count(state,"hidden")==2,"Restore reveals only its member and keeps hidden siblings owned");
        KitRestore(engine,indices[0]);Check(KitStat(KitDisabledLods(engine),"Releases")==releases+1&&group.enabled,"duplicate Restore does not release twice");
        KitHide(engine,indices[0]);Check(Flag(state,"queued")&&group.enabled,"re-hiding the member re-queues the complete group without disabling yet");
        NextFrame(engine);Pump(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==2&&Count(KitDisabledLods(engine),"DisabledGroupCount")==1,"a re-completed group disables again on the next pump");
        KitRestoreAll(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"Releases")==releases+2&&members.All(r=>!r.forceRenderingOff),"RestoreAll re-enables the group and restores every member");
        KitRestoreAll(engine);Check(KitStat(KitDisabledLods(engine),"Releases")==releases+2,"duplicate RestoreAll does not release twice");
    }
    {
        // PC details hide with enabled=false; mixed with a forceRenderingOff member the group still qualifies.
        var engine=Engine();var group=Group("enabled false members",out var members);var indices=RegisterAll(engine,members);var gate=KitGate(engine);
        var details=(HashSet<Renderer>)KitGet(gate,"_details");
        for(int i=0;i<2;i++){details.Add(members[i]);KitCall(KitRegistry(engine),"SetPcMembership",indices[i],true,KitCall(KitRegistry(engine),"IsProxy",indices[i]));}
        HideAll(engine,indices);var state=State(engine,group);
        Check(!members[0].enabled&&!members[0].forceRenderingOff&&!members[1].enabled&&members[2].enabled&&members[2].forceRenderingOff&&(bool)KitCall(KitLedger(engine),"DisabledHide",indices[0]),"PC details hide with enabled=false while the other member uses forceRenderingOff");
        Pump(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==1,"members hidden by enabled=false and by forceRenderingOff together qualify for disabling");
        long releases=KitStat(KitDisabledLods(engine),"Releases");KitRestore(engine,indices[1]);
        Check(group.enabled&&!Flag(state,"disabled")&&members[1].enabled&&!members[0].enabled&&KitStat(KitDisabledLods(engine),"Releases")==releases+1,"Restore of an enabled=false member re-enables the group as the member is re-enabled");
        KitHide(engine,indices[1]);NextFrame(engine);Pump(engine);
        Check(!group.enabled&&!members[1].enabled&&KitStat(KitDisabledLods(engine),"Applies")==2,"re-hiding the enabled=false member disables the group again");
        members[0].enabled=true;NextFrame(engine);Audit(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&members[0].enabled&&KitStat(KitDisabledLods(engine),"AuditReleases")==1&&KitStat(KitDisabledLods(engine),"Relinquished")==0,"audit releases when an externally re-enabled PC detail no longer satisfies the hidden predicate, without rewriting it");
        KitRestoreAll(engine);Check(group.enabled&&members.All(r=>r.enabled&&!r.forceRenderingOff),"RestoreAll restores enabled=false and forceRenderingOff members");
    }
    {
        var engine=Engine(keep:true);var group=Group("shadows only member",out var members);var indices=RegisterAll(engine,members);var keep=KitGet(KitSettingsOf(engine),"PreservedShadowRadius");
        KitHide(engine,indices[0]);
        Check(KitOwned(engine,indices[0])&&members[0].shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly&&members[0].enabled&&!members[0].forceRenderingOff,"Keep shadows hides a member as ShadowsOnly");
        KitSet(keep,"_typedValue",0f);KitHide(engine,indices[1]);KitHide(engine,indices[2]);var state=State(engine,group);
        Check(Count(state,"hidden")==3&&Flag(state,"queued")&&members[1].forceRenderingOff&&members[2].forceRenderingOff,"every member is owned-hidden, one of them only ShadowsOnly");
        Pump(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"Applies")==0&&Pending(engine)==0,"a ShadowsOnly-hidden member blocks disabling because it would cast shadows at every level");
        KitRestore(engine,indices[0]);KitHide(engine,indices[0]);
        Check(members[0].forceRenderingOff&&members[0].shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On&&Flag(state,"queued"),"re-hiding with Keep shadows off uses forceRenderingOff and re-queues");
        NextFrame(engine);Pump(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==1,"once every member hides with forceRenderingOff the group disables");
    }
    {
        var engine=Engine(capacity:64);
        var restoreGroup=Disabled(engine,"external enable restore");restoreGroup.group.enabled=true;long relinquished=KitStat(KitDisabledLods(engine),"Relinquished");long releases=KitStat(KitDisabledLods(engine),"Releases");
        KitRestore(engine,restoreGroup.indices[0]);
        Check(restoreGroup.group.enabled&&!Flag(restoreGroup.state,"disabled")&&Count(restoreGroup.state,"activeIndex")==-1&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"Relinquished")==relinquished+1,"Restore relinquishes an externally enabled group: counted, enabled left true, journal dropped");
        Check(KitStat(KitDisabledLods(engine),"Releases")>=releases&&!restoreGroup.members[0].forceRenderingOff&&restoreGroup.members[1].forceRenderingOff,"relinquish does not disturb member restoration");
        var auditGroup=Disabled(engine,"external enable audit");auditGroup.group.enabled=true;relinquished=KitStat(KitDisabledLods(engine),"Relinquished");NextFrame(engine);Audit(engine);
        Check(auditGroup.group.enabled&&!Flag(auditGroup.state,"disabled")&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"Relinquished")==relinquished+1&&KitStat(KitDisabledLods(engine),"AuditReleases")==1,"audit relinquishes an externally enabled group exactly once");
        Check(auditGroup.members.All(r=>r.forceRenderingOff)&&auditGroup.indices.All(i=>KitOwned(engine,i)),"audit relinquish leaves member ownership and flags untouched");
        var allGroup=Disabled(engine,"external enable restore all");allGroup.group.enabled=true;relinquished=KitStat(KitDisabledLods(engine),"Relinquished");
        KitRestoreAll(engine);
        Check(allGroup.group.enabled&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"Relinquished")==relinquished+1&&allGroup.members.All(r=>!r.forceRenderingOff),"RestoreAll relinquishes an externally enabled group and still restores members");
    }
    {
        var engine=Engine(capacity:64);
        var revealed=Disabled(engine,"external member reveal");revealed.members[0].forceRenderingOff=false;
        Check(Flag(revealed.state,"disabled")&&!revealed.group.enabled,"an external reveal does not itself touch the group");
        NextFrame(engine);Audit(engine);
        Check(revealed.group.enabled&&!Flag(revealed.state,"disabled")&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"AuditReleases")==1&&KitStat(KitDisabledLods(engine),"Releases")==1&&KitStat(KitDisabledLods(engine),"Relinquished")==0,"audit releases a group whose member was externally revealed");
        Check(!revealed.members[0].forceRenderingOff&&revealed.members[1].forceRenderingOff&&revealed.members[2].forceRenderingOff&&revealed.indices.All(i=>KitOwned(engine,i)),"audit release does not rewrite member flags or ownership");
        Audit(engine);Check(KitStat(KitDisabledLods(engine),"AuditReleases")==1&&KitStat(KitDisabledLods(engine),"Releases")==1,"a second audit does not duplicate the release");
        var viaApply=Disabled(engine,"external member reveal via apply");viaApply.members[2].forceRenderingOff=false;NextFrame(engine);Apply(engine);
        Check(viaApply.group.enabled&&!Flag(viaApply.state,"disabled")&&KitStat(KitDisabledLods(engine),"AuditReleases")==2,"the once-per-frame audit inside ApplyDisabledLods releases an externally revealed member");
        Apply(engine);Check(KitStat(KitDisabledLods(engine),"AuditReleases")==2,"same-frame apply does not audit twice");
        KitRestoreAll(engine);
    }
    {
        var engine=Engine();var group=Group("external reveal before apply",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);var state=State(engine,group);
        members[0].forceRenderingOff=false;
        Check(KitOwned(engine,indices[0])&&Count(state,"hidden")==3&&Flag(state,"queued"),"external reveal before apply leaves ownership accounting and the queue intact");
        Apply(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"Applies")==0&&Pending(engine)==0,"apply rejects a group whose owned member was externally revealed");
    }
    {
        var engine=Engine();var inactive=Group("inactive at apply",out var inactiveMembers);var external=Group("externally disabled at apply",out var externalMembers);
        HideAll(engine,RegisterAll(engine,inactiveMembers));HideAll(engine,RegisterAll(engine,externalMembers));
        inactive.gameObject.SetActive(false);external.enabled=false;Apply(engine);
        Check(inactive.enabled&&!external.enabled&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"Applies")==0&&Pending(engine)==0,"inactive or externally disabled groups are skipped without any write");
        KitRestoreAll(engine);
        Check(!external.enabled&&inactive.enabled&&KitStat(KitDisabledLods(engine),"Releases")==0&&inactiveMembers.Concat(externalMembers).All(r=>!r.forceRenderingOff),"RestoreAll never enables a group the plugin did not disable");
    }
    {
        var engine=Engine(capacity:64);var gate=KitGate(engine);
        var groups=new List<LODGroup>();
        LODGroup Hidden(string name){var g=Group(name,out var m);HideAll(engine,RegisterAll(engine,m));groups.Add(g);return g;}
        var held=Hidden("guard hold");var debug=Hidden("guard debug");var frozen=Hidden("guard frozen");var invalid=Hidden("guard invalid");
        KitSet(KitConsumer(engine),"_holdNewOcclusion",true);NextFrame(engine);Apply(engine);KitSet(KitConsumer(engine),"_holdNewOcclusion",false);
        Check(groups.All(g=>g.enabled)&&KitStat(KitDisabledLods(engine),"Applies")==0,"holdNewOcclusion blocks new disables");
        KitSet(KitHostOf(engine),"DebugVisible",true);NextFrame(engine);Apply(engine);KitSet(KitHostOf(engine),"DebugVisible",false);
        Check(groups.All(g=>g.enabled)&&KitStat(KitDisabledLods(engine),"Applies")==0,"debug-visible mode blocks new disables");
        KitSet(engine,"<Frozen>k__BackingField",true);NextFrame(engine);Apply(engine);KitSet(engine,"<Frozen>k__BackingField",false);
        Check(groups.All(g=>g.enabled)&&KitStat(KitDisabledLods(engine),"Applies")==0,"Frozen blocks new disables");
        KitSet(engine,"_invalid",true);NextFrame(engine);Apply(engine);KitSet(engine,"_invalid",false);
        Check(groups.All(g=>g.enabled)&&KitStat(KitDisabledLods(engine),"Applies")==0&&Pending(engine)==4,"invalid engine blocks new disables and the completed groups stay queued");
        NextFrame(engine);Apply(engine);
        Check(groups.All(g=>!g.enabled)&&Count(KitDisabledLods(engine),"DisabledGroupCount")==4&&KitStat(KitDisabledLods(engine),"Applies")==4&&Pending(engine)==0,"once every guard clears the retained queue disables all four groups");
        KitRestoreAll(engine);Check(groups.All(g=>g.enabled)&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0,"RestoreAll re-enables every guarded-then-disabled group");
    }
    {
        // Budget: one more group than two frames of disables.
        int groupCount=perFrame*2+1;
        var engine=Engine(capacity:groupCount+8);var groups=new List<LODGroup>();var states=new List<object>();var firsts=new List<MeshRenderer>();
        for(int i=0;i<groupCount;i++)
        {
            var group=Single("bounded "+i,out var member);var index=KitRegister(engine,member);KitHide(engine,index);groups.Add(group);states.Add(State(engine,group));firsts.Add(member);
        }
        // The disable budget is exercised on freshly validated groups; the apply-time walk cap has its own block below.
        foreach(var s in states)KitSet(s,"membershipValidatedAt",Time.realtimeSinceStartup);
        Check(Pending(engine)==groupCount&&states.All(s=>Flag(s,"queued"))&&groups.All(g=>g.enabled),"every single-member group queues without disabling before apply");
        Apply(engine);
        Check(Count(KitDisabledLods(engine),"DisabledGroupCount")==perFrame&&KitStat(KitDisabledLods(engine),"Applies")==perFrame&&Pending(engine)==groupCount-perFrame&&Count(KitLodSwitch(engine),"_attempts")==perFrame,"first frame disables exactly the budget of 128 groups");
        Check(groups.Take(perFrame).All(g=>!g.enabled)&&groups.Skip(perFrame).All(g=>g.enabled),"the budget disables groups strictly in queue order");
        Apply(engine);Check(KitStat(KitDisabledLods(engine),"Applies")==perFrame&&Pending(engine)==groupCount-perFrame,"a second call in the same frame cannot renew the budget");
        NextFrame(engine);Apply(engine);
        Check(Count(KitDisabledLods(engine),"DisabledGroupCount")==perFrame*2&&Pending(engine)==1&&groups.Take(perFrame*2).All(g=>!g.enabled)&&groups[groupCount-1].enabled,"second frame disables another 128 groups and leaves one pending");
        NextFrame(engine);Apply(engine);
        Check(Count(KitDisabledLods(engine),"DisabledGroupCount")==groupCount&&KitStat(KitDisabledLods(engine),"Applies")==groupCount&&Pending(engine)==0&&groups.All(g=>!g.enabled)&&Active(engine).Count==groupCount&&Count(KitDisabledLods(engine),"TrackedGroupCount")==groupCount,"third frame disables the last group; nothing is lost or caught up");
        Check(Status(engine)==" disabledLods="+groupCount+"/"+groupCount+" ineligible=0","status reports every group disabled and tracked");
        KitRestoreAll(engine);
        Check(groups.All(g=>g.enabled)&&firsts.All(r=>!r.forceRenderingOff)&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"Releases")==groupCount&&Active(engine).Count==0,"RestoreAll releases every remaining disabled group and restores every member");
    }
    {
        // Apply-time membership walk cap: never-validated groups are walked (GetLODs) at most validationCap per frame; the rest stay queued and enabled.
        int groupCount=validationCap*2+1;
        var engine=Engine(capacity:groupCount+8);var groups=new List<LODGroup>();var states=new List<object>();
        for(int i=0;i<groupCount;i++)
        {
            var group=Single("walk cap "+i,out var member);var index=KitRegister(engine,member);KitHide(engine,index);groups.Add(group);states.Add(State(engine,group));
        }
        Apply(engine);
        Check(Count(KitDisabledLods(engine),"DisabledGroupCount")==validationCap&&KitStat(KitDisabledLods(engine),"Applies")==validationCap&&groups.Take(validationCap).All(g=>!g.enabled)&&groups.Skip(validationCap).All(g=>g.enabled),"the first frame validates and disables exactly the walk cap, in queue order");
        Check(Pending(engine)==groupCount-validationCap&&Count(KitLodSwitch(engine),"_attempts")==validationCap&&Flag(states[validationCap],"queued")&&(float)KitGet(states[validationCap],"hiddenSince")>=0f&&float.IsNegativeInfinity((float)KitGet(states[validationCap],"membershipValidatedAt")),"the group over the cap stays queued at the head with its dwell intact, unvalidated and unattempted");
        Check(states.Skip(validationCap).All(s=>Flag(s,"queued")&&!Flag(s,"disabled")&&!Flag(s,"ineligible")),"nothing behind the cap is dropped, disabled or invalidated");
        Apply(engine);Check(KitStat(KitDisabledLods(engine),"Applies")==validationCap&&Pending(engine)==groupCount-validationCap,"a second call in the same frame cannot renew the walk cap");
        NextFrame(engine);Apply(engine);
        Check(Count(KitDisabledLods(engine),"DisabledGroupCount")==validationCap*2&&Pending(engine)==1&&groups.Take(validationCap*2).All(g=>!g.enabled)&&groups[groupCount-1].enabled,"the next frame resumes in order and again walks only the cap");
        NextFrame(engine);Apply(engine);
        Check(Count(KitDisabledLods(engine),"DisabledGroupCount")==groupCount&&Pending(engine)==0&&groups.All(g=>!g.enabled)&&Active(engine).Count==groupCount,"every group is eventually validated and disabled; none is lost");
        KitRestoreAll(engine);
        Check(groups.All(g=>g.enabled)&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0,"RestoreAll releases every walk-cap group");
    }
    {
        // Audit bound: one more group than one audit visits; separate cursors for the audit and the membership walk.
        int groupCount=auditPerFrame+1;
        var engine=Engine(capacity:groupCount+8);var groups=new List<LODGroup>();var firsts=new List<MeshRenderer>();
        for(int i=0;i<groupCount;i++)
        {
            var group=Single("audit bound "+i,out var member);var index=KitRegister(engine,member);KitHide(engine,index);groups.Add(group);firsts.Add(member);KitSet(State(engine,group),"membershipValidatedAt",Time.realtimeSinceStartup);
        }
        Apply(engine);
        Check(Count(KitDisabledLods(engine),"DisabledGroupCount")==groupCount&&groups.All(g=>!g.enabled),"every audit-bound group is disabled in one frame");
        firsts[groupCount-1].forceRenderingOff=false;
        Audit(engine);
        Check(KitStat(KitDisabledLods(engine),"AuditReleases")==0&&!groups[groupCount-1].enabled&&Count(KitDisabledLods(engine),"DisabledGroupCount")==groupCount,"one audit visits at most 32 of the 33 active groups and stops before the externally revealed last one");
        Check(Count(KitLodSwitch(engine),"_auditCursor")==auditPerFrame&&Count(KitLodSwitch(engine),"_membershipCursor")==membershipPerFrame,"audit and membership cursors advance independently by 32 and 2 per audit");
        Audit(engine);
        Check(groups[groupCount-1].enabled&&KitStat(KitDisabledLods(engine),"AuditReleases")==1&&KitStat(KitDisabledLods(engine),"Releases")==1&&Count(KitDisabledLods(engine),"DisabledGroupCount")==groupCount-1&&Active(engine).Count==groupCount-1,"the next audit resumes round-robin and releases the externally revealed group");
        Check(Count(KitLodSwitch(engine),"_membershipCursor")==membershipPerFrame*2,"the membership cursor keeps its own position across audits");
        {
            // Time pacing: a pass that is not yet due does nothing; a long-overdue pass runs once and reschedules from now, so a hitch never causes a catch-up burst.
            var lodSwitch=KitLodSwitch(engine);float notDue=Time.realtimeSinceStartup+1000f;
            KitSet(lodSwitch,"_nextMembershipPassAt",notDue);KitCall(lodSwitch,"Audit");
            Check(Count(lodSwitch,"_membershipCursor")==membershipPerFrame*2&&(float)KitGet(lodSwitch,"_nextMembershipPassAt")==notDue,"an audit before the membership pass is due leaves the membership cursor and the schedule untouched");
            KitSet(lodSwitch,"_nextMembershipPassAt",0f);float before=Time.realtimeSinceStartup;KitCall(lodSwitch,"Audit");
            Check(Count(lodSwitch,"_membershipCursor")==membershipPerFrame*3&&(float)KitGet(lodSwitch,"_nextMembershipPassAt")>=before+membershipInterval,"an overdue membership pass checks at most 2 groups and is rescheduled one interval from now");
        }
        Check(Active(engine).Cast<object>().Select((s,i)=>Flag(s,"disabled")&&Count(s,"activeIndex")==i).All(v=>v),"audit release keeps every active index consistent with the dense active list");
        KitRestoreAll(engine);
        Check(groups.All(g=>g.enabled)&&firsts.All(r=>!r.forceRenderingOff)&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&Active(engine).Count==0,"RestoreAll releases every remaining audit-bound group and restores every member");
    }
    {
        // Re-apply inside the 5 s window skips the GetLODs walk; the membership cursor still catches the change once disabled.
        var engine=Engine();var group=Group("revalidate window",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);var state=State(engine,group);
        Check(float.IsNegativeInfinity((float)KitGet(state,"membershipValidatedAt")),"a new group has never been membership-validated");
        Apply(engine);
        float stamp=(float)KitGet(state,"membershipValidatedAt");
        Check(!group.enabled&&Flag(state,"disabled")&&!float.IsInfinity(stamp)&&KitStat(KitDisabledLods(engine),"Applies")==1,"the first apply of a group validates membership and stamps it");
        KitCall(KitLodSwitch(engine),"Release",state);Check(group.enabled&&!Flag(state,"disabled"),"fixture released the group for a re-apply");
        var replacement=Cube("revalidate replacement member",group.transform);KitRegister(engine,replacement);
        group.SetLODs(new[]{new LOD(.5f,new Renderer[]{members[0],replacement}),new LOD(.1f,new Renderer[]{members[2]})});
        KitCall(KitDisabledLods(engine),"RequeueAll");NextFrame(engine);Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&!Flag(state,"ineligible")&&KitStat(KitDisabledLods(engine),"Applies")==2&&(float)KitGet(state,"membershipValidatedAt")==stamp,"a re-apply within the revalidation window does not walk GetLODs and leaves the stamp unchanged");
        NextFrame(engine);Audit(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&Flag(state,"ineligible")&&KitStat(KitDisabledLods(engine),"AuditReleases")==1,"the membership cursor catches the change made inside the revalidation window");
    }
    {
        var engine=Engine();var group=Group("revalidate expired",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);var state=State(engine,group);
        Apply(engine);Check(!group.enabled&&Flag(state,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==1,"expired-stamp group first disables");
        KitCall(KitLodSwitch(engine),"Release",state);
        var replacement=Cube("expired replacement member",group.transform);KitRegister(engine,replacement);
        group.SetLODs(new[]{new LOD(.5f,new Renderer[]{members[0],replacement}),new LOD(.1f,new Renderer[]{members[2]})});
        KitSet(state,"membershipValidatedAt",float.NegativeInfinity);
        KitCall(KitDisabledLods(engine),"RequeueAll");NextFrame(engine);Apply(engine);
        Check(group.enabled&&Flag(state,"ineligible")&&!Flag(state,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==1,"a stale stamp makes apply revalidate membership and reject the changed group");
    }
    {
        var engine=Engine();var group=Group("apply membership mutation",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);var state=State(engine,group);
        var replacement=Cube("replacement member",group.transform);KitRegister(engine,replacement);
        group.SetLODs(new[]{new LOD(.5f,new Renderer[]{members[0],replacement}),new LOD(.1f,new Renderer[]{members[2]})});
        Apply(engine);
        Check(group.enabled&&Flag(state,"ineligible")&&Count(KitDisabledLods(engine),"IneligibleGroupCount")==1&&!Flag(state,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==0&&Status(engine)==" disabledLods=0/1 ineligible=1","same-size SetLODs member replacement fails apply-time membership revalidation and marks the group ineligible");
    }
    {
        var engine=Engine(capacity:64);var changed=Disabled(engine,"audit membership mutation");
        var replacement=Cube("audit replacement member",changed.group.transform);KitRegister(engine,replacement);
        changed.group.SetLODs(new[]{new LOD(.5f,new Renderer[]{changed.members[0],replacement}),new LOD(.1f,new Renderer[]{changed.members[2]})});
        NextFrame(engine);Audit(engine);
        Check(changed.group.enabled&&!Flag(changed.state,"disabled")&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"AuditReleases")==1,"audit releases a disabled group whose LOD membership changed");
        var inactive=Disabled(engine,"audit inactive");inactive.group.gameObject.SetActive(false);long audits=KitStat(KitDisabledLods(engine),"AuditReleases");NextFrame(engine);Audit(engine);
        Check(inactive.group.enabled&&!Flag(inactive.state,"disabled")&&KitStat(KitDisabledLods(engine),"AuditReleases")==audits+1&&KitStat(KitDisabledLods(engine),"Relinquished")==0,"audit releases a disabled group whose object became inactive by re-enabling the component");
        var destroyed=Disabled(engine,"audit destroyed");Object.DestroyImmediate(destroyed.group);
        Check(destroyed.group==null,"fixture destroyed the disabled LODGroup component");
        NextFrame(engine);Audit(engine);
        Check(Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&!Flag(destroyed.state,"disabled")&&KitStat(KitDisabledLods(engine),"Relinquished")==0&&Active(engine).Count==0,"audit drops a destroyed group from the journal without writing or relinquishing");
        KitRestoreAll(engine);Check(destroyed.members.All(r=>!r.forceRenderingOff),"RestoreAll after a destroyed group still restores its members");
    }
    {
        var engine=Engine();var missing=Group("unregistered member",out var a);KitRegister(engine,a[0]);KitRegister(engine,a[1]);KitHide(engine,0);KitHide(engine,1);
        var skinnedGroup=Group("skinned member",out var b);var skinObject=ObjectFor("skinned member renderer");skinObject.transform.SetParent(skinnedGroup.transform,false);
        var skin=skinObject.AddComponent<SkinnedMeshRenderer>();skinnedGroup.SetLODs(new[]{new LOD(.5f,new Renderer[]{b[0],b[1]}),new LOD(.1f,new Renderer[]{b[2],skin})});
        HideAll(engine,RegisterAll(engine,b));Apply(engine);
        Check(Flag(State(engine,missing),"ineligible")&&Flag(State(engine,skinnedGroup),"ineligible")&&Count(KitDisabledLods(engine),"IneligibleGroupCount")==2,"an unregistered MeshRenderer and a non-MeshRenderer member each make the group ineligible");
        Check(missing.enabled&&skinnedGroup.enabled&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"Applies")==0&&Pending(engine)==0,"ineligible groups are never queued or disabled");
    }
    {
        var engine=Engine();var group=GroupWithShadow("unmanaged shadow member",out var members,out var proxy);HideAll(engine,RegisterAll(engine,members));var state=State(engine,group);Pump(engine);
        Check(Flag(state,"ineligible")&&Count(KitDisabledLods(engine),"IneligibleGroupCount")==1&&((Array)KitGet(state,"shadowMembers")).Length==0&&proxy.enabled&&!proxy.forceRenderingOff,"an unregistered ShadowsOnly member without a ShadowLodState makes the group ineligible and is never adopted");
        Check(group.enabled&&!Flag(state,"disabled")&&Pending(engine)==0&&KitStat(KitDisabledLods(engine),"Applies")==0,"a group with an unmanaged shadow member is never disabled");
    }
    {
        var engine=Engine();var gate=KitGate(engine);var group=Group("PC cell group",out var members);var other=Group("not a PC group",out var otherMembers);
        ((System.Collections.IDictionary)KitGet(gate,"LodGroups._lodGroupOriginals")).Add(group,true);
        Check((bool)KitCall(gate,"IsPcLodGroup",group)&&!(bool)KitCall(gate,"IsPcLodGroup",other)&&!(bool)KitCall(gate,"IsPcLodGroup",(LODGroup)null),"gate reports exactly its captured PC static-cell groups");
        HideAll(engine,RegisterAll(engine,members));HideAll(engine,RegisterAll(engine,otherMembers));var state=State(engine,group);Pump(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&Flag(state,"ineligible")&&KitStat(KitDisabledLods(engine),"Applies")==1,"a PC static-cell group is never disabled while an ordinary neighbour group is");
        Check(!other.enabled&&Count(KitDisabledLods(engine),"DisabledGroupCount")==1&&Count(KitDisabledLods(engine),"IneligibleGroupCount")==1&&Count(KitDisabledLods(engine),"TrackedGroupCount")==2,"only the non-PC group is active; the PC group is ineligible");
        KitRestoreAll(engine);Check(group.enabled&&other.enabled&&((System.Collections.IDictionary)KitGet(gate,"LodGroups._lodGroupOriginals")).Contains(group)&&members.Concat(otherMembers).All(r=>!r.forceRenderingOff),"RestoreAll leaves PC ownership data untouched and restores everything");
    }
    {
        var engine=Engine();var group=Group("direct detach",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);Apply(engine);var state=State(engine,group);
        Check(Flag(state,"disabled")&&!group.enabled,"detach setup disables the group");
        KitCall(KitLifecycle(engine),"DetachDisabledLod",indices[0]);
        Check(group.enabled&&!Flag(state,"disabled")&&Flag(state,"ineligible")&&Count(KitDisabledLods(engine),"IneligibleGroupCount")==1&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"Releases")==1,"DetachDisabledLod immediately re-enables and invalidates the group");
        Check(SlotGroup(engine,indices[0])==null&&!Resolved(engine,indices[0]),"DetachDisabledLod clears the entry's group link and resolution");
    }
    {
        var engine=Engine();var group=Group("actual retirement",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);Apply(engine);var state=State(engine,group);
        Check(Flag(state,"disabled")&&!group.enabled,"retirement setup disables the group");
        KitRetire(engine,indices[0]);
        Check(KitRetired(engine,indices[0])&&!KitOwned(engine,indices[0])&&SlotGroup(engine,indices[0])==null&&!members[0].forceRenderingOff&&!((System.Collections.IDictionary)KitGet(KitRegistry(engine),"_rendererIndex")).Contains(members[0]),"actual RetireEntry restores and detaches the member and removes its registry identity");
        Check(group.enabled&&!Flag(state,"disabled")&&Flag(state,"ineligible")&&Count(KitDisabledLods(engine),"IneligibleGroupCount")==1&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"Releases")==1,"retirement re-enables the group before detach invalidates it");
    }
    {
        var engine=Engine();var group=Group("startup seeded",out var members);var gate=KitGate(engine);var startupHidden=(HashSet<Renderer>)KitGet(gate,"_startupHidden");var indices=new int[members.Length];
        // AddCandidate computes a dynamic entry's box before startupCandidate exists, so an inherited-disabled renderer gets valid=0 and the
        // seed would silently return. ShadowPolicyCpuFixture builds a valid box directly for the same reason.
        // The slot's box is read and written back through the engine's QueryBoxes.
        for(int i=0;i<members.Length;i++)
        {
            members[i].enabled=false;startupHidden.Add(members[i]);indices[i]=KitRegister(engine,members[i]);KitCall(KitRegistry(engine),"SetStartupCandidate",indices[i],true);
            var box=KitBox(engine,indices[i]);KitSet(box,"valid",1u);KitSetBox(engine,indices[i],box);
        }
        KitSeedStartup(engine,indices[0]);KitSeedStartup(engine,indices[1]);var state=State(engine,group);
        Check(state!=null&&indices.Take(2).All(i=>KitOwned(engine,i)),"startup seed claims the inherited-disabled members and resolves LOD membership");
        Check(Count(state,"hidden")==2&&group.enabled&&Pending(engine)==0,"partial startup seed counts owned-hidden members without queueing");
        KitSeedStartup(engine,indices[2]);Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&Count(state,"hidden")==3&&Count(engine,"StartupSuppressed")==3&&KitStat(KitDisabledLods(engine),"Applies")==1&&startupHidden.Count==0&&members.All(r=>!r.enabled),"production SeedStartupVisibility ownership of every inherited enabled=false member queues and disables the group");
        KitSeedStartup(engine,indices[2]);Check(Count(state,"hidden")==3&&Count(engine,"StartupSuppressed")==3,"a duplicate startup seed does not count ownership twice");
        KitRestoreAll(engine);Check(group.enabled&&!Flag(state,"disabled")&&KitStat(KitDisabledLods(engine),"Releases")==1&&members.All(r=>r.enabled&&!r.forceRenderingOff),"startup RestoreAll re-enables the group and the inherited-disabled members");
    }
    {
        var engine=Engine();var group=Group("dispose",out var members);HideAll(engine,RegisterAll(engine,members));Apply(engine);var state=State(engine,group);
        Check(Flag(state,"disabled")&&!group.enabled,"Dispose setup disables the group");
        // Empty slots and null GPU resources make the actual Dispose path CPU-only: no readback wait occurs.
        KitDispose(engine);
        Check(Flag(engine,"_disposed")&&group.enabled&&!Flag(state,"disabled")&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"Releases")==1&&members.All(r=>!r.forceRenderingOff),"actual Dispose re-enables disabled groups and restores members with no GPU resources");
        KitDispose(engine);Check(KitStat(KitDisabledLods(engine),"Releases")==1&&group.enabled,"duplicate Dispose does not release twice");
    }
    {
        var engine=Engine();var group=GroupWithShadow("sibling proxy",out var members,out var proxy);var indices=RegisterAll(engine,members);
        var shadowGroup=LinkSiblingShadow(engine,group,proxy,indices,out var shadowState);
        KitHide(engine,indices[0]);var state=State(engine,group);
        Check(!Flag(state,"ineligible")&&((int[])KitGet(state,"members")).Length==members.Length&&((Array)KitGet(state,"shadowMembers")).Length==1&&ReferenceEquals(((Array)KitGet(state,"shadowMembers")).GetValue(0),shadowState)&&ReferenceEquals(KitGet(shadowState,"lodGroup"),state),"registered colours plus a managed ShadowsOnly proxy resolve distinct colour/shadow membership with a back-link");
        Check(Count(state,"hidden")==1&&Count(state,"shadowHidden")==0&&Count(shadowGroup,"visible")==2&&proxy.enabled&&!proxy.forceRenderingOff&&!Flag(shadowState,"suppressed")&&Pending(engine)==0,"a partial colour hide leaves the linked proxy drawn and the LOD group unqueued");
        KitHide(engine,indices[1]);KitHide(engine,indices[2]);
        Check(Count(shadowGroup,"visible")==0&&Flag(shadowGroup,"suppressed")&&Flag(shadowState,"suppressed")&&!proxy.enabled&&!proxy.forceRenderingOff&&Flag(shadowState,"disabledByUs"),"all linked colours hidden suppress the proxy through the production enabled=false writer");
        Check(Count(state,"hidden")==members.Length&&Count(state,"shadowHidden")==1&&Flag(state,"queued")&&Pending(engine)==1&&group.enabled,"the last colour hide plus proxy suppression queue the complete colour/shadow group");
        Pump(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&Count(KitDisabledLods(engine),"DisabledGroupCount")==1&&KitStat(KitDisabledLods(engine),"Applies")==1&&!proxy.enabled&&members.All(r=>r.forceRenderingOff),"production apply disables a real mixed colour/shadow LODGroup only after the proxy is suppressed");
        long releases=KitStat(KitDisabledLods(engine),"Releases");KitRestore(engine,indices[0]);
        Check(group.enabled&&!Flag(state,"disabled")&&KitStat(KitDisabledLods(engine),"Releases")==releases+1&&Count(state,"hidden")==members.Length-1&&Count(state,"shadowHidden")==0,"one colour Restore re-enables the mixed group exactly once and updates both hidden counts");
        Check(proxy.enabled&&!proxy.forceRenderingOff&&!Flag(shadowState,"suppressed")&&Count(shadowState,"drawGroups")==1&&!members[0].forceRenderingOff&&members[1].forceRenderingOff&&members[2].forceRenderingOff,"the colour Restore reveals the linked proxy through production shadow ownership while hidden siblings stay hidden");
        KitRestore(engine,indices[0]);Check(KitStat(KitDisabledLods(engine),"Releases")==releases+1&&group.enabled,"duplicate colour Restore does not re-release");
    }
    {
        var engine=Engine();var mixed=Mixed(engine,"direct proxy unsuppression",false);
        Check(!mixed.proxy.enabled&&Count(mixed.state,"hidden")==3&&Count(mixed.state,"shadowHidden")==1,"direct-unsuppression setup has every colour hidden and the proxy suppressed");
        long releases=KitStat(KitDisabledLods(engine),"Releases");KitCall(KitShadows(engine),"SetGroupSuppressed",mixed.shadowGroup,false);
        Check(mixed.group.enabled&&!Flag(mixed.state,"disabled")&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"Releases")==releases+1&&Count(mixed.state,"shadowHidden")==0&&Count(mixed.state,"hidden")==3,"a direct proxy reveal re-enables the group before any colour ownership transition");
        Check(mixed.proxy.enabled&&!mixed.proxy.forceRenderingOff&&!Flag(mixed.shadowState,"suppressed")&&Count(mixed.shadowState,"drawGroups")==1&&mixed.members.All(r=>r.forceRenderingOff),"the direct reveal draws only the proxy; every linked colour stays hidden");
        KitCall(KitShadows(engine),"SetGroupSuppressed",mixed.shadowGroup,false);NextFrame(engine);Pump(engine);
        Check(mixed.group.enabled&&Pending(engine)==0&&KitStat(KitDisabledLods(engine),"Applies")==1&&KitStat(KitDisabledLods(engine),"Releases")==releases+1&&KitStat(KitDisabledLods(engine),"AuditReleases")==0,"a duplicate reveal and the next pump neither re-disable nor audit-release the deliberately drawn proxy group");
    }
    {
        var engine=Engine();var group=GroupWithShadow("visible linked detail",out var members,out var proxy);var indices=RegisterAll(engine,members);
        var outside=Cube("visible linked detail outside LOD",group.transform);int visibleIndex=KitRegister(engine,outside);
        var shadowGroup=LinkSiblingShadow(engine,group,proxy,indices.Concat(new[]{visibleIndex}).ToArray(),out var shadowState);
        HideAll(engine,indices);var state=State(engine,group);Pump(engine);
        Check(!Flag(state,"ineligible")&&Count(state,"hidden")==members.Length&&Count(state,"shadowHidden")==0&&Count(shadowGroup,"visible")==1&&!Flag(shadowState,"suppressed")&&proxy.enabled&&!proxy.forceRenderingOff,"a visible linked colour outside the LOD keeps the shared proxy deliberately drawn");
        Check(group.enabled&&!Flag(state,"disabled")&&!Flag(state,"queued")&&Pending(engine)==0&&KitStat(KitDisabledLods(engine),"Applies")==0,"all LOD colour members hidden cannot disable the group while the proxy stays drawn");
    }
    {
        var engine=Engine();var mixed=Mixed(engine,"external proxy force reveal",true);
        Check(mixed.proxy.enabled&&mixed.proxy.forceRenderingOff&&!Flag(mixed.shadowState,"disabledByUs"),"a proxy with a known external enabled writer hides via forceRenderingOff");
        long releases=KitStat(KitDisabledLods(engine),"Releases"),audits=KitStat(KitDisabledLods(engine),"AuditReleases");mixed.proxy.forceRenderingOff=false;NextFrame(engine);Pump(engine);
        Check(mixed.group.enabled&&!Flag(mixed.state,"disabled")&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0&&KitStat(KitDisabledLods(engine),"Releases")==releases+1&&KitStat(KitDisabledLods(engine),"AuditReleases")==audits+1,"the next-frame pump audit releases a mixed group after an external proxy forceRenderingOff clear");
        Check(Flag(mixed.shadowState,"suppressed")&&Count(mixed.state,"shadowHidden")==1&&!mixed.proxy.forceRenderingOff&&mixed.members.All(r=>r.forceRenderingOff)&&mixed.indices.All(i=>KitOwned(engine,i)),"the audit uses actual native proxy flags and rewrites neither the proxy nor colour ownership");
        Pump(engine);Check(KitStat(KitDisabledLods(engine),"Releases")==releases+1&&KitStat(KitDisabledLods(engine),"AuditReleases")==audits+1,"a same-frame pump does not duplicate the audit release");
    }
    {
        var engine=Engine();var mixed=Mixed(engine,"external proxy enable and requeue",false);
        mixed.proxy.enabled=true;NextFrame(engine);Audit(engine);
        Check(mixed.group.enabled&&!Flag(mixed.state,"disabled")&&KitStat(KitDisabledLods(engine),"AuditReleases")==1&&mixed.proxy.enabled&&Flag(mixed.shadowState,"suppressed"),"audit releases a mixed group when an external writer re-enables the hidden proxy");
        Check(!Flag(mixed.state,"queued")&&Pending(engine)==0&&!Flag(mixed.state,"ineligible"),"an audit release leaves the still-complete group eligible but unqueued");
        KitCall(KitDisabledLods(engine),"RequeueAll");
        Check(Flag(mixed.state,"queued")&&Pending(engine)==1,"RequeueDisabledLods re-queues eligible, fully hidden, enabled groups");
        NextFrame(engine);Apply(engine);
        Check(mixed.group.enabled&&!Flag(mixed.state,"disabled")&&Pending(engine)==0&&KitStat(KitDisabledLods(engine),"Applies")==1,"apply rejects the requeued group while the proxy is still externally drawn");
        mixed.proxy.enabled=false;KitCall(KitDisabledLods(engine),"RequeueAll");NextFrame(engine);Apply(engine);
        Check(!mixed.group.enabled&&Flag(mixed.state,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==2,"after the proxy is hidden again a requeue disables the group again");
        KitRestoreAll(engine);Check(mixed.group.enabled&&mixed.proxy.enabled&&!mixed.proxy.forceRenderingOff&&mixed.members.All(r=>!r.forceRenderingOff),"RestoreAll re-enables the group before the proxy and colours are restored");
    }
    {
        var engine=Engine();var mixed=Mixed(engine,"invalidate shadow",false);
        KitCall(KitDisabledLods(engine),"InvalidateShadow",mixed.shadowState);
        Check(mixed.group.enabled&&!Flag(mixed.state,"disabled")&&Flag(mixed.state,"ineligible")&&Count(KitDisabledLods(engine),"IneligibleGroupCount")==1&&KitGet(mixed.shadowState,"lodGroup")==null&&KitStat(KitDisabledLods(engine),"Releases")==1&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0,"InvalidateDisabledLodShadow immediately re-enables, invalidates the group and clears the proxy back-link");
    }
    {
        var engine=Engine();var mixed=Mixed(engine,"reset shadow states",false);
        ResetShadowStates(engine,mixed.shadowState);
        Check(mixed.group.enabled&&!Flag(mixed.state,"disabled")&&Flag(mixed.state,"ineligible")&&Count(KitDisabledLods(engine),"IneligibleGroupCount")==0&&Count(KitDisabledLods(engine),"TrackedGroupCount")==0&&KitGet(mixed.shadowState,"lodGroup")==null&&KitStat(KitDisabledLods(engine),"Releases")==1&&Count(KitDisabledLods(engine),"DisabledGroupCount")==0,"ResetDisabledLodShadowStates re-enables and drops every group with shadow members and clears back-links");
        KitRestoreAll(engine);Check(mixed.group.enabled&&mixed.proxy.enabled&&mixed.members.All(r=>!r.forceRenderingOff)&&KitStat(KitDisabledLods(engine),"Releases")==1,"RestoreAll after a shadow reset restores proxy and colours without another release");
    }
    {
        // A shadow reset forgets the group (instead of leaving it ineligible forever); the catch-up pass re-resolves its owned members.
        var engine=Engine();var mixed=Mixed(engine,"reset then catch-up",false);
        ResetShadowStates(engine,mixed.shadowState);
        Check(Count(KitDisabledLods(engine),"TrackedGroupCount")==0&&Count(KitDisabledLods(engine),"IneligibleGroupCount")==0&&!((System.Collections.IDictionary)KitGet(KitLodResolver(engine),"_groups")).Contains(mixed.group)&&mixed.indices.All(i=>!Resolved(engine,i)&&SlotGroup(engine,i)==null),"a shadow reset drops the group and unresolves its members");
        KitCall(KitDisabledLods(engine),"StartCatchup");KitStepDisabledLodCatchup(engine,KitCallAny(engine,"Context"));
        var state=State(engine,mixed.group);
        Check(!ReferenceEquals(state,mixed.state)&&!Flag(state,"ineligible")&&Count(state,"hidden")==3&&Count(state,"shadowHidden")==1&&Flag(state,"queued")&&ReferenceEquals(KitGet(mixed.shadowState,"lodGroup"),state)&&!(bool)KitGet(KitDisabledLods(engine),"CatchupActive"),"catch-up re-resolves the owned members into a fresh eligible group that links the proxy again");
        Apply(engine);Check(!mixed.group.enabled&&Flag(state,"disabled"),"the re-resolved group disables after its dwell");
        KitRestoreAll(engine);Check(mixed.group.enabled&&mixed.members.All(r=>!r.forceRenderingOff),"RestoreAll after catch-up restores the members and re-enables the group");
    }
    {
        // While the shadow topology is prepared nothing is resolved, so a proxy whose state does not exist yet cannot make the group ineligible.
        var engine=Engine();KitCall(KitDisabledLods(engine),"BeginShadowTopology");
        var group=GroupWithShadow("deferred shadow topology",out var members,out var proxy);var indices=RegisterAll(engine,members);
        HideAll(engine,indices);
        Check(Count(KitDisabledLods(engine),"TrackedGroupCount")==0&&Count(KitDisabledLods(engine),"IneligibleGroupCount")==0&&Pending(engine)==0&&indices.All(i=>KitOwned(engine,i)&&!Resolved(engine,i)),"owned hides are not resolved while the shadow topology is being prepared");
        var shadowGroup=LinkSiblingShadow(engine,group,proxy,indices,out var shadowState);
        KitCall(KitDisabledLods(engine),"BeginShadowFinalize");KitCall(KitDisabledLods(engine),"EndShadowFinalize");
        KitCall(KitShadows(engine),"SetGroupSuppressed",shadowGroup,true);
        Check(Flag(shadowState,"suppressed")&&!proxy.enabled,"the sibling proxy is suppressed once the topology is final");
        KitCall(KitDisabledLods(engine),"StartCatchup");KitStepDisabledLodCatchup(engine,KitCallAny(engine,"Context"));
        var state=State(engine,group);
        Check(!Flag(state,"ineligible")&&((Array)KitGet(state,"shadowMembers")).Length==1&&Count(state,"hidden")==3&&Count(state,"shadowHidden")==1&&Flag(state,"queued"),"catch-up resolves the deferred members with the tracked proxy as a shadow member");
        Apply(engine);Check(!group.enabled&&Flag(state,"disabled"),"the group with a tracked sibling proxy disables");
        KitRestoreAll(engine);
    }
    {
        // Gate hides from before the hooks were bound are replayed by the catch-up pass; a renderer registered after the gate hid it is counted at registration.
        var engine=Engine(capacity:64);var gate=KitGate(engine);var group=Group("gate replay",out var members);var indices=RegisterAll(engine,members);
        KitUnbindGateObserver(engine);GateHold(engine,members[2],true);
        Check(KitGateHeldCount(engine)==0&&!KitGateHeld(engine,indices[2])&&(bool)KitCall(RetainedOf(gate),"HidesDetail",members[2]),"a gate hide before the hooks are bound is not counted");
        KitBindGateObserver(engine);KitHide(engine,indices[0]);KitHide(engine,indices[1]);var state=State(engine,group);
        Check(Count(state,"hidden")==2&&!Flag(state,"queued"),"the unnoticed gate hide leaves the group incomplete");
        KitCall(KitDisabledLods(engine),"StartCatchup");KitStepDisabledLodCatchup(engine,KitCallAny(engine,"Context"));
        Check(KitGateHeldCount(engine)==1&&KitGateHeld(engine,indices[2])&&Count(state,"hidden")==3&&Flag(state,"queued")&&!(bool)KitGet(KitDisabledLods(engine),"CatchupActive"),"catch-up replays the gate hide into the group and queues it");
        Apply(engine);Check(!group.enabled&&Flag(state,"disabled"),"the replayed group disables after its dwell");
        KitRestoreAll(engine);
        var lateEngine=Engine(capacity:64);var lateGroup=Group("gate late registration",out var lateMembers);var a=KitRegister(lateEngine,lateMembers[0]);var b=KitRegister(lateEngine,lateMembers[1]);
        GateHold(lateEngine,lateMembers[2],true);
        Check(KitGateHeldCount(lateEngine)==0,"a gate-held renderer without an entry is not counted");
        int c=KitRegister(lateEngine,lateMembers[2]);
        Check(KitGateHeld(lateEngine,c)&&KitGateHeldCount(lateEngine)==1,"registration counts a renderer the gate already holds hidden");
        KitHide(lateEngine,a);KitHide(lateEngine,b);var lateState=State(lateEngine,lateGroup);
        Check(Count(lateState,"hidden")==3&&Flag(lateState,"queued")&&!Flag(lateState,"ineligible"),"engine hides complete the group with the late-registered gate-held member");
        KitRestoreAll(lateEngine);
    }
    {
        // PC proxies the handoff suppressed count as gate-held members and are released before gate Restore writes them.
        var engine=Engine(capacity:64);var gate=KitGate(engine);var group=Group("pc proxy member",out var members);var indices=RegisterAll(engine,members);
        GateRig(gate);
        var baseline=Activator.CreateInstance(gateFlagsType);KitSet(baseline,"Enabled",true);KitSet(baseline,"Forced",false);
        ((System.Collections.IDictionary)KitGet(KitGet(gate,"_snapshot"),"_renderers")).Add(members[2],baseline);
        ((HashSet<Renderer>)KitGet(gate,"Proxies")).Add(members[2]);members[2].enabled=false;
        Check((bool)KitCall(RetainedOf(gate),"HidesDetail",members[2]),"a suppressed PC proxy is held by the gate");
        KitCall(KitDisabledLods(engine),"StartCatchup");KitStepDisabledLodCatchup(engine,KitCallAny(engine,"Context"));
        Check(KitGateHeld(engine,indices[2])&&KitGateHeldCount(engine)==1,"replay counts the suppressed proxy");
        KitHide(engine,indices[0]);KitHide(engine,indices[1]);var state=State(engine,group);Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled"),"engine-owned members plus a suppressed proxy disable the group");
        var order=new List<string>();
        Traced(GroupEnableObserver(group,members[2],order),()=>KitCall(gate,"Restore"));
        Check(order.Count==1&&order[0]=="group enabled/member hidden"&&members[2].enabled&&group.enabled,"gate Restore re-enables the group before the proxy is restored");
        KitRestoreAll(engine);
    }
    {
        // Census: first blocking reason per enabled group.
        var off=Engine(false);var offGroup=Group("census off",out var offMembers);
        Check(CensusGroup(off,offGroup)=="setting-off","setting off is reported");
        var engine=Engine(capacity:64);
        var partialGroup=Group("census partial",out var pm);var pi=RegisterAll(engine,pm);KitHide(engine,pi[0]);KitHide(engine,pi[1]);
        Check(CensusGroup(engine,partialGroup)=="uncounted:drawn"&&CensusMember(engine,pm[0])=="ok-owned","a drawn member blocks and is named");
        pm[2].gameObject.SetActive(false);
        Check(CensusGroup(engine,partialGroup)=="uncounted:inactive","an inactive registered member blocks and is named");
        pm[2].gameObject.SetActive(true);KitHide(engine,pi[2]);
        Check(CensusGroup(engine,partialGroup)=="dwell-pending","a complete group inside its dwell is reported as such");
        var partialState=State(engine,partialGroup);AgeAll(engine);
        Check(CensusGroup(engine,partialGroup)=="apply-pending(budget/queue)","a complete group past its dwell waits for apply");
        ApplyRaw(engine);Check(!partialGroup.enabled,"setup: the group disables");partialGroup.enabled=true;
        Check(CensusGroup(engine,partialGroup)=="relinquished-external-enable","an externally re-enabled disabled group is reported as relinquished");
        var unmanaged=Group("census unmanaged",out var um);var ui=new[]{KitRegister(engine,um[0]),KitRegister(engine,um[1])};KitHide(engine,ui[0]);KitHide(engine,ui[1]);
        Check(CensusGroup(engine,unmanaged)=="ineligible:unmanaged-member"&&CensusMember(engine,um[2])=="unregistered-drawn","an unregistered member is the recorded ineligibility cause");
        var untracked=Group("census untracked",out var tm);RegisterAll(engine,tm);
        Check(CensusGroup(engine,untracked)=="untracked:drawn","a never-resolved group names its first non-qualifying member");
    }
    {
        // Disable dwell: only a group whose members all stayed hidden for the dwell is disabled; any reveal cancels it with no write.
        var engine=Engine();
        var steady=Group("dwell steady",out var steadyMembers);var steadyIndices=RegisterAll(engine,steadyMembers);HideAll(engine,steadyIndices);var steadyState=State(engine,steady);
        Check(dwell==.75f&&Flag(steadyState,"queued")&&(float)KitGet(steadyState,"hiddenSince")>=0f&&Pending(engine)==1,"completing a group starts the 0.75 s dwell and queues it");
        NextFrame(engine);ApplyRaw(engine);
        Check(steady.enabled&&!Flag(steadyState,"disabled")&&Flag(steadyState,"queued")&&Pending(engine)==1&&KitStat(KitDisabledLods(engine),"Applies")==0&&Count(KitLodSwitch(engine),"_attempts")==0,"a group inside its dwell is neither disabled nor charged to the 128/frame budget and keeps its slot");
        var flipper=Group("dwell flipper",out var flipMembers);var flipIndices=RegisterAll(engine,flipMembers);HideAll(engine,flipIndices);var flipState=State(engine,flipper);
        long releases=KitStat(KitDisabledLods(engine),"Releases");
        KitRestore(engine,flipIndices[1]);
        Check((float)KitGet(flipState,"hiddenSince")<0f&&flipper.enabled&&KitStat(KitDisabledLods(engine),"Releases")==releases&&KitStat(KitDisabledLods(engine),"Applies")==0,"a member reveal during the dwell cancels it without any release or setter call");
        AgeAll(engine);NextFrame(engine);ApplyRaw(engine);
        Check(!steady.enabled&&Flag(steadyState,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==1,"a steadily hidden group is disabled once its dwell elapsed");
        Check(flipper.enabled&&!Flag(flipState,"disabled")&&!Flag(flipState,"queued")&&Pending(engine)==0&&KitStat(KitDisabledLods(engine),"Releases")==releases,"the cancelled group is dropped from the queue and is never disabled");
        KitHide(engine,flipIndices[1]);
        Check(Flag(flipState,"queued")&&(float)KitGet(flipState,"hiddenSince")>=0f&&Pending(engine)==1,"re-completing the cancelled group starts a fresh dwell");
        NextFrame(engine);ApplyRaw(engine);
        Check(flipper.enabled&&!Flag(flipState,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==1,"the fresh dwell is not satisfied by the earlier hidden time");
        AgeGroup(flipState);NextFrame(engine);ApplyRaw(engine);
        Check(!flipper.enabled&&Flag(flipState,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==2,"the re-hidden group disables after its new dwell");
        releases=KitStat(KitDisabledLods(engine),"Releases");
        KitRestore(engine,flipIndices[0]);
        Check(flipper.enabled&&!Flag(flipState,"disabled")&&KitStat(KitDisabledLods(engine),"Releases")==releases+1,"a reveal of an already disabled group still re-enables it immediately");
        KitRestoreAll(engine);
    }
    {
        // A cancelled-then-re-hidden group keeps its old queue slot; Apply re-sorts it once without charging budget and lets the ready group behind it through.
        var engine=Engine();
        var a=Group("dwell re-hidden",out var aMembers);var aIndices=RegisterAll(engine,aMembers);HideAll(engine,aIndices);var aState=State(engine,a);
        var b=Group("dwell younger",out var bMembers);var bIndices=RegisterAll(engine,bMembers);HideAll(engine,bIndices);var bState=State(engine,b);
        KitSet(aState,"queuedAt",(float)KitGet(aState,"queuedAt")-1f);
        KitRestore(engine,aIndices[0]);KitHide(engine,aIndices[0]);
        Check(Flag(aState,"queued")&&Pending(engine)==2&&(float)KitGet(aState,"hiddenSince")>(float)KitGet(aState,"queuedAt"),"a re-hidden group keeps its single slot with a dwell start later than the slot time");
        AgeGroup(bState);NextFrame(engine);ApplyRaw(engine);
        Check(!b.enabled&&Flag(bState,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==1&&Count(KitLodSwitch(engine),"_attempts")==1,"the ready group behind a stale head is disabled and only it is charged to the budget");
        Check(a.enabled&&!Flag(aState,"disabled")&&Flag(aState,"queued")&&Pending(engine)==1&&(float)KitGet(aState,"hiddenSince")==(float)KitGet(aState,"queuedAt"),"the re-hidden group moved to its real position and still waits for its dwell");
        AgeGroup(aState);NextFrame(engine);ApplyRaw(engine);
        Check(!a.enabled&&Flag(aState,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==2&&Pending(engine)==0,"the re-hidden group disables once its own dwell elapsed");
        KitRestoreAll(engine);
    }
    {
        // A proxy reveal is a member reveal too; teardown drops pending candidates without writes.
        var engine=Engine();var group=GroupWithShadow("dwell proxy reveal",out var members,out var proxy);var indices=RegisterAll(engine,members);
        var shadowGroup=LinkSiblingShadow(engine,group,proxy,indices,out var shadowState);HideAll(engine,indices);var state=State(engine,group);
        Check(Flag(state,"queued")&&(float)KitGet(state,"hiddenSince")>=0f&&Count(state,"shadowHidden")==1,"colour hides plus proxy suppression start the dwell");
        KitCall(KitShadows(engine),"SetGroupSuppressed",shadowGroup,false);
        Check((float)KitGet(state,"hiddenSince")<0f&&group.enabled&&KitStat(KitDisabledLods(engine),"Releases")==0,"a proxy reveal during the dwell cancels it without a write");
        AgeAll(engine);NextFrame(engine);ApplyRaw(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&!Flag(state,"queued")&&KitStat(KitDisabledLods(engine),"Applies")==0&&Pending(engine)==0,"the proxy-cancelled group is never disabled");
        var pending=Group("dwell teardown",out var pendingMembers);HideAll(engine,RegisterAll(engine,pendingMembers));var pendingState=State(engine,pending);
        Check(Flag(pendingState,"queued")&&Pending(engine)==1,"a candidate is pending inside its dwell");
        KitRestoreAll(engine);
        Check(pending.enabled&&!Flag(pendingState,"queued")&&(float)KitGet(pendingState,"hiddenSince")<0f&&Pending(engine)==0&&KitStat(KitDisabledLods(engine),"Applies")==0&&KitStat(KitDisabledLods(engine),"Releases")==0&&pendingMembers.All(r=>!r.forceRenderingOff),"RestoreAll clears pending dwell candidates with no setter call or release");
    }
    {
        // Members held hidden by the PC gate (uncertain follower / retained state) count like engine-owned hides: a mixed group disables after the dwell.
        var engine=Engine(capacity:64);var gate=KitGate(engine);var group=Group("gate mix",out var members);var indices=RegisterAll(engine,members);
        KitHide(engine,indices[0]);KitHide(engine,indices[1]);var state=State(engine,group);
        Check(Count(state,"hidden")==2&&Pending(engine)==0&&KitGateHeldCount(engine)==0,"two engine-owned hides leave the group incomplete");
        GateHold(engine,members[2],true);
        Check(!members[2].enabled&&!members[2].forceRenderingOff&&KitGateHeldCount(engine)==1&&KitGateHeld(engine,indices[2])&&(bool)KitCall(RetainedOf(gate),"HidesDetail",members[2]),"the follower hides the third member with enabled=false and the gate reports it held");
        Check(!KitOwned(engine,indices[2])&&Count(state,"hidden")==3&&Flag(state,"queued")&&Pending(engine)==1&&group.enabled&&!Flag(state,"ineligible"),"the gate hide counts the member, resolves the group and queues the complete group for its dwell");
        Check(HiddenBit(engine,indices[0])&&HiddenBit(engine,indices[1])&&HiddenBit(engine,indices[2])&&HeldBit(engine,indices[0])&&!HeldBit(engine,indices[2]),"engine-owned lanes are held+hidden; the gate-held lane gets the hidden bit only (a gate hide is not a proven occlusion)");
        KitSet(KitRegistry(engine),"_eligible",new[]{10,0,0});var overlay=KitCall(engine,"OverlayMetrics");
        Check((int)KitGet(overlay,"Hidden")==3&&(int)KitGet(overlay,"PcHidden")==1&&(int)KitGet(overlay,"Eligible")==10,"overlay hidden figure adds the gate-held member to the two engine-owned hides and reports the PC share");
        NextFrame(engine);ApplyRaw(engine);
        Check(group.enabled&&KitStat(KitDisabledLods(engine),"Applies")==0,"a mixed group inside its dwell is not disabled");
        Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==1&&!members[2].enabled,"after the dwell the mixed engine-owned/follower-hidden group is disabled");
        var order=new List<string>();
        bool bitAtDrawable=true;
        long releases=KitStat(KitDisabledLods(engine),"Releases");
        var groupObserver=GroupEnableObserver(group,members[2],order);
        // The member's own reveal write follows the DetailDrawable hook: the lane's hidden bit sampled there is the bit the hook left behind.
        Traced((target,write,value)=>{groupObserver(target,write,value);if(write==wEnabled&&value==1&&target==members[2])bitAtDrawable=HiddenBit(engine,indices[2]);},()=>KitCall(RetainedOf(gate),"ApplyRetainedVisibility",members[2],true));
        Check(order.Count==1&&order[0]=="group enabled/member hidden","the follower reveal re-enables the disabled group BEFORE the member's enabled=true write");
        Check(members[2].enabled&&group.enabled&&!Flag(state,"disabled")&&KitStat(KitDisabledLods(engine),"Releases")==releases+1&&Count(state,"hidden")==2&&KitGateHeldCount(engine)==0&&!KitGateHeld(engine,indices[2]),"the reveal releases the group once and drops the member from the hidden and gate-held counts");
        Check((float)KitGet(state,"hiddenSince")<0f&&!(bool)KitCall(RetainedOf(gate),"HidesDetail",members[2]),"the reveal cancels the dwell and the gate no longer holds the member");
        Check(!bitAtDrawable&&!HiddenBit(engine,indices[2])&&HiddenBit(engine,indices[0]),"DetailDrawable clears the gate-held lane's hidden bit before the reveal write and leaves the engine-owned lanes alone");
        KitRestoreAll(engine);Check(members.All(r=>!r.forceRenderingOff),"RestoreAll restores the engine-owned members");
    }
    {
        // A follower revealed during the dwell cancels it; the group is never disabled until a fresh dwell completes.
        var engine=Engine(capacity:64);var gate=KitGate(engine);var group=Group("gate dwell reveal",out var members);var indices=RegisterAll(engine,members);
        KitHide(engine,indices[0]);KitHide(engine,indices[1]);var state=State(engine,group);
        GateHold(engine,members[2],true);
        Check(Flag(state,"queued")&&(float)KitGet(state,"hiddenSince")>=0f,"the gate hide starts the dwell");
        long releases=KitStat(KitDisabledLods(engine),"Releases");
        KitCall(RetainedOf(gate),"ApplyRetainedVisibility",members[2],true);
        Check((float)KitGet(state,"hiddenSince")<0f&&group.enabled&&KitStat(KitDisabledLods(engine),"Releases")==releases&&members[2].enabled,"a follower reveal during the dwell cancels it without any group write");
        Apply(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==0&&Pending(engine)==0,"a group whose follower member was revealed during the dwell is never disabled");
        KitCall(RetainedOf(gate),"ApplyRetainedVisibility",members[2],false);
        Check(Flag(state,"queued")&&(float)KitGet(state,"hiddenSince")>=0f&&Count(state,"hidden")==3,"the follower hiding again starts a fresh dwell");
        NextFrame(engine);ApplyRaw(engine);
        Check(group.enabled&&KitStat(KitDisabledLods(engine),"Applies")==0,"the fresh dwell is not satisfied by the earlier hidden time");
        Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==1,"the re-hidden group disables after its new dwell");
        KitRestoreAll(engine);
    }
    {
        // Gate Restore re-enables every disabled group before it writes any baseline.
        var engine=Engine(capacity:64);var gate=KitGate(engine);var group=Group("gate restore",out var members);var indices=RegisterAll(engine,members);
        KitHide(engine,indices[0]);KitHide(engine,indices[1]);var state=State(engine,group);
        GateHold(engine,members[2],true);Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&!members[2].enabled,"setup: mixed group disabled with a follower-held member");
        var order=new List<string>();
        Traced(GroupEnableObserver(group,members[2],order),()=>KitCall(gate,"Restore"));
        Check(order.Count==1&&order[0]=="group enabled/member hidden","gate Restore re-enables the disabled group before the member baseline is written");
        Check(members[2].enabled&&group.enabled&&!Flag(state,"disabled")&&KitGateHeldCount(engine)==0&&Count(state,"hidden")==2&&members[0].forceRenderingOff&&members[1].forceRenderingOff,"gate Restore reveals the held member and clears the gate-held count while engine-owned members stay with the engine");
        KitRestoreAll(engine);Check(group.enabled&&members.All(r=>r.enabled&&!r.forceRenderingOff),"engine RestoreAll completes the exit");
    }
    foreach(string exit in new[]{"EndUncertain","ReleaseRetainedForMutation","FailOpenRetained"})
    {
        // Every other gate path that stops holding a member re-enables its group first.
        var engine=Engine(capacity:64);var gate=KitGate(engine);var group=Group("gate exit "+exit,out var members);var indices=RegisterAll(engine,members);
        KitHide(engine,indices[0]);KitHide(engine,indices[1]);var state=State(engine,group);
        GateHold(engine,members[2],true);Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled"),exit+" setup disables the mixed group");
        var order=new List<string>();
        Traced(GroupEnableObserver(group,members[2],order),()=>{if(exit=="FailOpenRetained")KitCall(RetainedOf(gate),exit,"fixture");else KitCall(RetainedOf(gate),exit,members[2]);});
        Check(order.Count>=1&&order[0]=="group enabled/member hidden","gate "+exit+" re-enables the group before the member can draw");
        Check(members[2].enabled&&group.enabled&&!Flag(state,"disabled")&&KitGateHeldCount(engine)==0&&Count(state,"hidden")==2,"gate "+exit+" leaves the member drawn, the group enabled and the counts consistent");
        KitRestoreAll(engine);
    }
    {
        // Startup-retained (gate-held) members claimed by the engine keep their group count exactly once; the group stays disabled through the transfer.
        var engine=Engine(capacity:64);var gate=KitGate(engine);var group=Group("gate claim",out var members);var indices=RegisterAll(engine,members);
        for(int i=0;i<members.Length;i++)
        {
            var box=KitBox(engine,indices[i]);KitSet(box,"valid",1u);KitSetBox(engine,indices[i],box);
            GateHold(engine,members[i],false);
        }
        var state=State(engine,group);
        Check(Count(state,"hidden")==3&&KitGateHeldCount(engine)==3&&Flag(state,"queued"),"three retained gate-held members complete the group");
        Apply(engine);Check(!group.enabled&&Flag(state,"disabled"),"a group held hidden only by retained gate state disables after the dwell");
        long releases=KitStat(KitDisabledLods(engine),"Releases");
        KitSeedStartup(engine,indices[0]);
        Check(KitOwned(engine,indices[0])&&KitGateHeldCount(engine)==2&&Count(state,"hidden")==3&&!group.enabled&&KitStat(KitDisabledLods(engine),"Releases")==releases,"claiming a gate-held member transfers it to the engine without changing the count or touching the disabled group");
        KitSeedStartup(engine,indices[1]);KitSeedStartup(engine,indices[2]);
        Check(indices.All(i=>KitOwned(engine,i))&&KitGateHeldCount(engine)==0&&Count(state,"hidden")==3&&!group.enabled&&members.All(r=>!r.enabled),"after every claim the group stays disabled with every member engine-owned");
        KitRestoreAll(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&Count(state,"hidden")==0&&members.All(r=>r.enabled),"RestoreAll then re-enables the group and restores the members");
    }
    {
        // RestoreAll never reveals gate-held members, so it requeues the groups they keep complete.
        var engine=Engine(capacity:64);var gate=KitGate(engine);var group=Group("gate restore all",out var members);var indices=RegisterAll(engine,members);
        foreach(var member in members)GateHold(engine,member,true);
        var state=State(engine,group);Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&KitGateHeldCount(engine)==3,"a group held hidden only by followers disables after its dwell");
        Check(indices.All(i=>HiddenBit(engine,i)&&!HeldBit(engine,i)),"every follower-held lane has the hidden bit and no held bit");
        long releases=KitStat(KitDisabledLods(engine),"Releases");KitRestoreAll(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&KitStat(KitDisabledLods(engine),"Releases")==releases+1&&members.All(r=>!r.enabled)&&KitGateHeldCount(engine)==3,"RestoreAll re-enables the group and leaves the gate-held members hidden");
        Check(indices.All(i=>HiddenBit(engine,i)),"RestoreAll leaves gate-held lanes hidden: the gate still holds them");
        Check(Flag(state,"queued")&&(float)KitGet(state,"hiddenSince")>=0f&&Pending(engine)==1,"RestoreAll requeues the still-complete gate-held group for a fresh dwell");
        NextFrame(engine);ApplyRaw(engine);Check(group.enabled&&KitStat(KitDisabledLods(engine),"Applies")==1,"the requeued group waits out its fresh dwell");
        Apply(engine);Check(!group.enabled&&Flag(state,"disabled")&&KitStat(KitDisabledLods(engine),"Applies")==2,"the requeued group disables again after the dwell");
        KitCall(gate,"Restore");
        Check(group.enabled&&!Flag(state,"disabled")&&members.All(r=>r.enabled)&&KitGateHeldCount(engine)==0,"gate Restore re-enables the group and reveals every held member");
        Check(indices.All(i=>!HiddenBit(engine,i)&&!HeldBit(engine,i)),"gate Restore (AllDetailsDrawable) clears every hidden bit");
    }
    {
        // A gate-held renderer that is not a registered entry keeps the group ineligible; an external re-enable of a held member is audited.
        var engine=Engine(capacity:64);var group=Group("gate unregistered",out var members);var registered=new[]{KitRegister(engine,members[0]),KitRegister(engine,members[1])};
        foreach(var member in members)GateHold(engine,member,true);
        var state=State(engine,group);
        Check(Flag(state,"ineligible")&&KitGateHeldCount(engine)==2&&Pending(engine)==0,"an unregistered gate-held member makes the group ineligible and it is never queued");
        Apply(engine);Check(group.enabled&&KitStat(KitDisabledLods(engine),"Applies")==0,"the ineligible group is never disabled");
        var audited=Engine(capacity:64);var auditGroup=Group("gate audit",out var auditMembers);var auditIndices=RegisterAll(audited,auditMembers);
        KitHide(audited,auditIndices[0]);KitHide(audited,auditIndices[1]);var auditState=State(audited,auditGroup);GateHold(audited,auditMembers[2],true);Apply(audited);
        Check(!auditGroup.enabled&&Flag(auditState,"disabled"),"setup: audited gate-held group is disabled");
        auditMembers[2].enabled=true;NextFrame(audited);Audit(audited);
        Check(auditGroup.enabled&&!Flag(auditState,"disabled")&&KitStat(KitDisabledLods(audited),"AuditReleases")==1&&KitStat(KitDisabledLods(audited),"Relinquished")==0,"audit releases a group whose gate-held member was externally re-enabled, because the gate no longer holds it");
        KitRestoreAll(audited);
    }
    Check(EditorApplication.isPaused&&!EditorApplication.isPlaying,"Editor remains in paused Edit mode");
    var result="DISABLED_LOD_CPU_PASS checks="+checks+"; production Hide/Restore/PumpSuppressionOnly/ApplyDisabledLods/AuditDisabledLods/RestoreAll/Dispose/DetachDisabledLod/RetireEntry/SeedStartupVisibility/ShadowOwnershipChanged/SetShadowGroupSuppressed/RequeueDisabledLods/InvalidateDisabledLodShadow/ResetDisabledLodShadowStates/StartDisabledLodCatchup/StepDisabledLodCatchup/CensusLodGroup/CensusLodMember/OverlayMetrics and PcGeometryGate.IsPcLodGroup/HidesDetail/ApplyRetainedVisibility/EndUncertain/ReleaseRetainedForMutation/FailOpenRetained/Restore with the engine's real gate hooks; real two-level LODGroups with LODGroup.enabled asserted directly; setting off, partial/full hidden, forceRenderingOff and enabled=false members, ShadowsOnly-hidden member blocking, immediate re-enable on Restore/shadow reveal/RestoreAll/Dispose/retire/detach, external group enable relinquish (Restore/audit/RestoreAll) with no write-back, external member/proxy reveal audit, membership/inactive/destroyed audit, 128-per-frame disable budget across 257 groups, 8-per-frame apply-time membership walk cap across 17 never-validated groups (capped group stays queued and enabled, resumes in order), 32-visit round-robin audit with an independent 2-per-frame membership cursor, 5 s apply-time membership revalidation window, apply guards, PC static-cell exclusion, unregistered/non-mesh/unmanaged-shadow ineligibility, managed sibling proxy membership and visible-linked-detail veto, startup-seeded ownership, PC-gate-held (follower/retained) members completing groups with engine-owned members, group re-enable before every gate reveal/exit (follower reveal, end of follow, lifecycle release, fail-open, gate Restore), reveal during the dwell, gate-to-engine claim transfer, RestoreAll requeue of gate-held groups, unregistered gate-held member ineligibility, external re-enable audit, the engine/PC overlay split, resolution deferral while the shadow topology is prepared with catch-up afterwards, shadow-reset forgetting and re-resolution, gate-hide replay (hooks unbound / entry registered later), PC proxies as gate-held members and first-blocking-reason census classification. CPU-only: no rendering, GPU, PC discovery, native decode or in-game LOD/shadow verification.";
    System.IO.File.WriteAllText("@@OUT@@/disabled-lod-cpu.txt",result);return result;
}
finally
{
    try{foreach(var engine in engines)KitRestoreAll(engine);}
    finally{foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);EditorApplication.isPaused=true;}
}
