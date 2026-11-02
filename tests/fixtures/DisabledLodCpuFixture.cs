// Editor bridge method body: production ownership/LODGroup-disable paths, real components, no rendering or GPU state.
// LODGroup.enabled is directly observable, so every transition below asserts the real component state, not only journals/counters.
if(EditorApplication.isPlaying||!EditorApplication.isPaused)throw new Exception("Disabled LOD fixture requires already-paused Edit mode.");
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags staticFlags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var et=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var ht=assembly.GetType("FuckThisCulling.Plugin",true);var gt=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
var entryType=et.GetNestedType("Entry",BindingFlags.NonPublic);var boxType=et.GetNestedType("Box",BindingFlags.NonPublic);var slotType=et.GetNestedType("Slot",BindingFlags.NonPublic);
var shadowStateType=et.GetNestedType("ShadowLodState",BindingFlags.NonPublic);var shadowGroupType=et.GetNestedType("ShadowGroupState",BindingFlags.NonPublic);
var deltaCacheType=assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache",true);
object Empty(Type type)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
void Set(object obj,string name,object value)=>(obj.GetType().GetField(name,flags)??throw new Exception("Missing field "+obj.GetType().Name+"."+name)).SetValue(obj,value);
object Get(object obj,string name)=>(obj.GetType().GetField(name,flags)??throw new Exception("Missing field "+obj.GetType().Name+"."+name)).GetValue(obj);
object Call(object obj,string name,params object[] args)
{
    try{return (obj.GetType().GetMethod(name,flags)??throw new Exception("Missing method "+obj.GetType().Name+"."+name)).Invoke(obj,args);}
    catch(TargetInvocationException ex){throw new Exception("Disabled LOD runtime method "+name+" failed",ex.InnerException??ex);}
}
var configType=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("BepInEx.Configuration.ConfigEntry`1")).First(t=>t!=null);
object Config<T>(T value){var config=Empty(configType.MakeGenericType(typeof(T)));Set(config,"_typedValue",value);return config;}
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
// the DisabledLods fields carry field initializers that an uninitialized engine skips.
object Engine(bool enabled=true,int capacity=32,bool keep=false)
{
    var host=Empty(ht);
    Set(host,"KeepShadows",Config(keep));Set(host,"PreservedShadowMinDiameter",Config(0f));Set(host,"_debugSetting",Config(false));
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(host,n,Config(true));
    Set(host,"BoundsScale",Config(1.05f));Set(host,"BoundsPadding",Config(.75f));Set(host,"HideBudget",Config(256));Set(host,"MaxExternalStatusChecksPerFrame",Config(32));
    Set(host,"DisableHiddenLodGroups",Config(enabled));
    Set(host,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode",true),"D"));
    var engine=Empty(et);Set(engine,"_host",host);Set(engine,"_pc",Activator.CreateInstance(gt,true));engines.Add(engine);
    foreach(string n in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_coverageAuditEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline","_lodGroups","_disabledLodQueue","_disabledLodActive","_disabledLodRenderers","_disabledLodMembers","_disabledLodShadowMembers"})
    {var field=et.GetField(n,flags)??throw new Exception("Missing engine field "+n);field.SetValue(engine,Activator.CreateInstance(field.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"_mask",-1);Set(engine,"_registryReady",true);Set(engine,"_generation",1);Set(engine,"_pendingHead",-1);Set(engine,"_pendingTail",-1);
    Set(engine,"_budgetFrame",-1);Set(engine,"_coverageFrame",-1);Set(engine,"hideWarmupStartedAt",double.NaN);
    Set(engine,"_boxes",Array.CreateInstance(boxType,capacity));Set(engine,"_applyQueue",new int[capacity]);Set(engine,"_slots",Array.CreateInstance(slotType,3));
    Set(engine,"_deltaCache",Activator.CreateInstance(deltaCacheType,flags,null,new object[]{capacity},null));
    Set(engine,"_disableLods",enabled);Set(engine,"_disabledLodBudgetFrame",-1);
    // Two bits per lane (bit 0 held, bit 1 hidden); the engine's SyncHeldBit keeps them, the GPU upload is not exercised here.
    Set(engine,"_heldBits",new uint[(capacity+15)/16]);Set(engine,"_heldDirtyMin",int.MaxValue);Set(engine,"_heldDirtyMax",-1);
    Call(engine,"CaptureShadowPolicy");Call(engine,"BindPcDetailHooks");return engine;
}
int Register(object engine,MeshRenderer renderer)
{
    Call(engine,"AddCandidate",renderer,renderer.GetComponent<MeshFilter>(),renderer.sharedMaterials);
    return ((Dictionary<MeshRenderer,int>)Get(engine,"_rendererIndex"))[renderer];
}
int[] RegisterAll(object engine,MeshRenderer[] members)=>members.Select(renderer=>Register(engine,renderer)).ToArray();
object Entry(object engine,int index)=>((System.Collections.IList)Get(engine,"_entries"))[index];
bool LaneBit(object engine,int index,int bit)=>((((uint[])Get(engine,"_heldBits"))[index>>4]>>((index&15)*2+bit))&1u)!=0;
bool HeldBit(object engine,int index)=>LaneBit(engine,index,0);
bool HiddenBit(object engine,int index)=>LaneBit(engine,index,1);
void EnsureDictionary(object engine,string name){if(Get(engine,name)==null){var field=et.GetField(name,flags);field.SetValue(engine,Activator.CreateInstance(field.FieldType));}}
object LinkSiblingShadow(object engine,LODGroup group,MeshRenderer proxy,int[] indices,out object shadowState)
{
    // Inject only completed topology. Hide/Restore/SetShadowGroupSuppressed drive the production ownership,
    // linked visibility, drawGroups and proxy-write transitions below.
    foreach(string n in new[]{"_shadowRendererGroups","_siblingShadowProxies","_siblingShadowGroups"})EnsureDictionary(engine,n);
    shadowState=Activator.CreateInstance(shadowStateType,true);
    Set(shadowState,"renderer",proxy);Set(shadowState,"sibling",true);Set(shadowState,"drawGroups",1);
    var shadows=Array.CreateInstance(shadowStateType,1);shadows.SetValue(shadowState,0);
    var shadowGroup=Activator.CreateInstance(shadowGroupType,true);
    Set(shadowGroup,"sibling",true);Set(shadowGroup,"parent",group.transform);Set(shadowGroup,"shadows",shadows);
    Set(shadowGroup,"linked",indices.Length);Set(shadowGroup,"visible",indices.Length);Set(shadowGroup,"preservedSizes",indices.Length);
    ((System.Collections.IDictionary)Get(engine,"_siblingShadowProxies")).Add(proxy,shadowState);
    ((System.Collections.IDictionary)Get(engine,"_siblingShadowGroups")).Add(group.transform,shadowGroup);
    foreach(int index in indices)
    {
        var entry=Entry(engine,index);var groups=(System.Collections.IList)Activator.CreateInstance(entryType.GetField("shadowGroups",flags).FieldType);
        groups.Add(shadowGroup);Set(entry,"shadowGroups",groups);Set(entry,"shadowPreservedSize",true);
        ((System.Collections.IDictionary)Get(engine,"_shadowRendererGroups")).Add(Get(entry,"renderer"),groups);
    }
    Set(engine,"SiblingShadowGroups",1);Set(engine,"SiblingShadowProxies",1);return shadowGroup;
}
object State(object engine,LODGroup group)=>((System.Collections.IDictionary)Get(engine,"_lodGroups"))[group];
bool Flag(object obj,string name)=>(bool)Get(obj,name);
int Count(object obj,string name)=>(int)Get(obj,name);
long Counter(object engine,string name)=>(long)Get(engine,name);
int Pending(object engine)=>((System.Collections.IList)Get(engine,"_disabledLodQueue")).Count-Count(engine,"_disabledLodQueueHead");
System.Collections.IList Active(object engine)=>(System.Collections.IList)Get(engine,"_disabledLodActive");
bool Owned(object engine,int index)=>Flag(Entry(engine,index),"owned");
string Status(object engine)=>(string)et.GetProperty("DisabledLodStatus",flags).GetValue(engine);
void HideAll(object engine,int[] indices){foreach(int index in indices)Call(engine,"Hide",index);}
void NextFrame(object engine)
{
    // The Editor stays paused: invalidate only the production frame stamp, not Time or global state.
    Set(engine,"_disabledLodBudgetFrame",Time.frameCount-1);
}
// The Editor clock cannot be advanced: shift a queued group's dwell start and slot time into the past instead (Pump/Apply age every queued group).
float dwell=(float)et.GetField("DisabledLodDwellSeconds",staticFlags).GetRawConstantValue();
void AgeGroup(object state)
{
    float since=(float)Get(state,"hiddenSince");if(!Flag(state,"queued")||since<0f)return;
    Set(state,"hiddenSince",since-dwell-1f);Set(state,"queuedAt",(float)Get(state,"queuedAt")-dwell-1f);
}
void AgeAll(object engine){foreach(var state in ((System.Collections.IDictionary)Get(engine,"_lodGroups")).Values)AgeGroup(state);}
void Pump(object engine){AgeAll(engine);PumpRaw(engine);}
void PumpRaw(object engine)=>Call(engine,"PumpSuppressionOnly",false);
void Apply(object engine){AgeAll(engine);ApplyRaw(engine);}
void ApplyRaw(object engine)=>Call(engine,"ApplyDisabledLods");
void Audit(object engine)=>Call(engine,"AuditDisabledLods");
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
    if(proxyUsesForce)((HashSet<Renderer>)Get(Get(engine,"_pc"),"_externalEnabledWriters")).Add(proxy);
    var shadowGroup=LinkSiblingShadow(engine,group,proxy,indices,out var shadowState);
    HideAll(engine,indices);var state=State(engine,group);NextFrame(engine);Apply(engine);
    Check(!group.enabled&&Flag(state,"disabled")&&Flag(shadowState,"suppressed"),name+" setup disables the fully hidden colour/shadow group");
    return (group,members,proxy,indices,shadowGroup,shadowState,state);
}
// PC gate rig: retained/follower state for an engine-registered PC detail, hidden through the production gate writer (ApplyRetainedVisibility),
// so the engine hooks fire exactly as in D. No native decode, bake groups, cameras or jobs are involved.
var retainedType=gt.GetNestedType("RetainedDetail",BindingFlags.NonPublic);var gateFlagsType=gt.GetNestedType("Flags",BindingFlags.NonPublic);var snapshotType=gt.GetNestedType("Snapshot",BindingFlags.NonPublic);
var gateLayout=Activator.CreateInstance(gt.GetNestedType("Layout",BindingFlags.NonPublic),true);
var samplerType=((FieldInfo)Get(gateLayout,"RecomputeJob")).DeclaringType;var switcherType=((FieldInfo)Get(gateLayout,"SwitcherRenderers")).DeclaringType;
bool originalWorker=(bool)samplerType.GetField("disableWorkThread",staticFlags).GetValue(null),originalAllow=(bool)switcherType.GetProperty("AllowRuntimeUpdate",staticFlags).GetValue(null,null);
void GateRig(object gate)
{
    if(Get(gate,"_snapshot")!=null)return;
    var saved=Activator.CreateInstance(snapshotType,true);Set(saved,"WorkerDisabled",originalWorker);Set(saved,"SwitchersAllowed",originalAllow);Set(gate,"_snapshot",saved);
}
void GateHold(object engine,MeshRenderer renderer,bool follower)
{
    var gate=Get(engine,"_pc");GateRig(gate);
    var baseline=Activator.CreateInstance(gateFlagsType);Set(baseline,"Enabled",true);Set(baseline,"Forced",false);
    ((System.Collections.IDictionary)Get(Get(gate,"_snapshot"),"Renderers")).Add(renderer,baseline);
    ((HashSet<Renderer>)Get(gate,"_details")).Add(renderer);
    var state=Activator.CreateInstance(retainedType,true);
    Set(state,"Baseline",baseline);Set(state,"ExpectedEnabled",true);Set(state,"ExpectedForced",false);Set(state,"Follower",follower);Set(state,"Uncertain",follower);
    if(follower){((List<Renderer>)Get(gate,"_followOrder")).Add(renderer);Set(state,"InFollowOrder",true);}
    ((System.Collections.IDictionary)Get(gate,"_retainedDetails")).Add(renderer,state);((System.Collections.IDictionary)Get(gate,"_retainedHistory")).Add(renderer,state);
    Call(gate,"ApplyRetainedVisibility",renderer,false);
}
try
{
    int perFrame=(int)et.GetField("DisabledLodGroupsPerFrame",staticFlags).GetRawConstantValue();
    int auditPerFrame=(int)et.GetField("DisabledLodAuditGroupsPerFrame",staticFlags).GetRawConstantValue();
    int membershipPerFrame=(int)et.GetField("DisabledLodMembershipChecksPerFrame",staticFlags).GetRawConstantValue();
    float revalidateSeconds=(float)et.GetField("DisabledLodMembershipRevalidateSeconds",staticFlags).GetRawConstantValue();
    Check(perFrame==128&&auditPerFrame==32&&membershipPerFrame==2&&revalidateSeconds==5f,"new-disable budget is 128, audit visits are 32 and membership checks 2 per frame, apply revalidates membership after 5 s");
    {
        var engine=Engine(false);var group=Group("setting off",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);Pump(engine);
        Check(members.All(r=>r.forceRenderingOff)&&indices.All(i=>Owned(engine,i)),"setting off still uses ordinary renderer-owned hides");
        Check(group.enabled&&((System.Collections.IDictionary)Get(engine,"_lodGroups")).Count==0&&Pending(engine)==0&&Count(engine,"DisabledLodGroups")==0&&Count(engine,"LodGroupsTracked")==0&&Status(engine)=="","setting off never tracks, queues or disables a fully hidden group");
        Check(Counter(engine,"DisabledLodApplies")==0&&Counter(engine,"DisabledLodReleases")==0,"setting off keeps apply/release counters zero");
        Call(engine,"RestoreAll");Check(group.enabled&&members.All(r=>!r.forceRenderingOff)&&Counter(engine,"DisabledLodReleases")==0,"setting off restores ordinary native flags without any LOD release");
    }
    {
        var engine=Engine();var group=Group("partial full and restore",out var members);var indices=RegisterAll(engine,members);
        Check(group.enabled&&group.lodCount==2&&group.GetLODs()[0].renderers.Length==2&&group.GetLODs()[1].renderers.Length==1,"real enabled LODGroup has two levels with two/one MeshRenderer members");
        Call(engine,"Hide",indices[0]);Call(engine,"Hide",indices[1]);var state=State(engine,group);Pump(engine);
        Check(Count(state,"hidden")==2&&group.enabled&&!Flag(state,"disabled")&&!Flag(state,"queued")&&Pending(engine)==0&&Counter(engine,"DisabledLodApplies")==0,"all but one member hidden leaves the group enabled and unqueued");
        Call(engine,"Hide",indices[2]);
        Check(Count(state,"hidden")==3&&Flag(state,"queued")&&Pending(engine)==1&&group.enabled&&!Flag(state,"disabled"),"last member hide queues but does not disable before the pump end");
        Pump(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&Count(state,"activeIndex")==0&&Count(engine,"DisabledLodGroups")==1&&Count(engine,"LodGroupsTracked")==1&&Counter(engine,"DisabledLodApplies")==1&&Pending(engine)==0&&Active(engine).Count==1,"suppression pump end disables exactly one fully hidden group");
        Check(Status(engine)==" disabledLods=1/1 ineligible=0","enabled-experiment status reports active/tracked and ineligible counts");
        Check(group.lodCount==2&&members.All(r=>r.enabled&&r.forceRenderingOff),"disabling preserves LOD membership and every member's individual hidden flag");
        long releases=Counter(engine,"DisabledLodReleases");Call(engine,"Restore",indices[0]);
        Check(group.enabled&&!Flag(state,"disabled")&&Count(state,"activeIndex")==-1&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodReleases")==releases+1&&!members[0].forceRenderingOff,"one Restore re-enables the group at the moment the member's flags are restored");
        Check(members[0].enabled&&members[1].forceRenderingOff&&members[2].forceRenderingOff&&!Owned(engine,indices[0])&&Owned(engine,indices[1])&&Count(state,"hidden")==2,"Restore reveals only its member and keeps hidden siblings owned");
        Call(engine,"Restore",indices[0]);Check(Counter(engine,"DisabledLodReleases")==releases+1&&group.enabled,"duplicate Restore does not release twice");
        Call(engine,"Hide",indices[0]);Check(Flag(state,"queued")&&group.enabled,"re-hiding the member re-queues the complete group without disabling yet");
        NextFrame(engine);Pump(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&Counter(engine,"DisabledLodApplies")==2&&Count(engine,"DisabledLodGroups")==1,"a re-completed group disables again on the next pump");
        Call(engine,"RestoreAll");
        Check(group.enabled&&!Flag(state,"disabled")&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodReleases")==releases+2&&members.All(r=>!r.forceRenderingOff),"RestoreAll re-enables the group and restores every member");
        Call(engine,"RestoreAll");Check(Counter(engine,"DisabledLodReleases")==releases+2,"duplicate RestoreAll does not release twice");
    }
    {
        // PC details hide with enabled=false; mixed with a forceRenderingOff member the group still qualifies.
        var engine=Engine();var group=Group("enabled false members",out var members);var indices=RegisterAll(engine,members);var gate=Get(engine,"_pc");
        var details=(HashSet<Renderer>)Get(gate,"_details");
        for(int i=0;i<2;i++){details.Add(members[i]);Set(Entry(engine,indices[i]),"pc",true);}
        HideAll(engine,indices);var state=State(engine,group);
        Check(!members[0].enabled&&!members[0].forceRenderingOff&&!members[1].enabled&&members[2].enabled&&members[2].forceRenderingOff&&Flag(Entry(engine,indices[0]),"disabledHide"),"PC details hide with enabled=false while the other member uses forceRenderingOff");
        Pump(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&Counter(engine,"DisabledLodApplies")==1,"members hidden by enabled=false and by forceRenderingOff together qualify for disabling");
        long releases=Counter(engine,"DisabledLodReleases");Call(engine,"Restore",indices[1]);
        Check(group.enabled&&!Flag(state,"disabled")&&members[1].enabled&&!members[0].enabled&&Counter(engine,"DisabledLodReleases")==releases+1,"Restore of an enabled=false member re-enables the group as the member is re-enabled");
        Call(engine,"Hide",indices[1]);NextFrame(engine);Pump(engine);
        Check(!group.enabled&&!members[1].enabled&&Counter(engine,"DisabledLodApplies")==2,"re-hiding the enabled=false member disables the group again");
        members[0].enabled=true;NextFrame(engine);Audit(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&members[0].enabled&&Counter(engine,"DisabledLodAuditReleases")==1&&Counter(engine,"DisabledLodRelinquished")==0,"audit releases when an externally re-enabled PC detail no longer satisfies the hidden predicate, without rewriting it");
        Call(engine,"RestoreAll");Check(group.enabled&&members.All(r=>r.enabled&&!r.forceRenderingOff),"RestoreAll restores enabled=false and forceRenderingOff members");
    }
    {
        var engine=Engine(keep:true);var group=Group("shadows only member",out var members);var indices=RegisterAll(engine,members);var keep=Get(Get(engine,"_host"),"KeepShadows");
        Call(engine,"Hide",indices[0]);
        Check(Owned(engine,indices[0])&&members[0].shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly&&members[0].enabled&&!members[0].forceRenderingOff,"Keep shadows hides a member as ShadowsOnly");
        Set(keep,"_typedValue",false);Call(engine,"Hide",indices[1]);Call(engine,"Hide",indices[2]);var state=State(engine,group);
        Check(Count(state,"hidden")==3&&Flag(state,"queued")&&members[1].forceRenderingOff&&members[2].forceRenderingOff,"every member is owned-hidden, one of them only ShadowsOnly");
        Pump(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodApplies")==0&&Pending(engine)==0,"a ShadowsOnly-hidden member blocks disabling because it would cast shadows at every level");
        Call(engine,"Restore",indices[0]);Call(engine,"Hide",indices[0]);
        Check(members[0].forceRenderingOff&&members[0].shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On&&Flag(state,"queued"),"re-hiding with Keep shadows off uses forceRenderingOff and re-queues");
        NextFrame(engine);Pump(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&Counter(engine,"DisabledLodApplies")==1,"once every member hides with forceRenderingOff the group disables");
    }
    {
        var engine=Engine(capacity:64);
        var restoreGroup=Disabled(engine,"external enable restore");restoreGroup.group.enabled=true;long relinquished=Counter(engine,"DisabledLodRelinquished");long releases=Counter(engine,"DisabledLodReleases");
        Call(engine,"Restore",restoreGroup.indices[0]);
        Check(restoreGroup.group.enabled&&!Flag(restoreGroup.state,"disabled")&&Count(restoreGroup.state,"activeIndex")==-1&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodRelinquished")==relinquished+1,"Restore relinquishes an externally enabled group: counted, enabled left true, journal dropped");
        Check(Counter(engine,"DisabledLodReleases")>=releases&&!restoreGroup.members[0].forceRenderingOff&&restoreGroup.members[1].forceRenderingOff,"relinquish does not disturb member restoration");
        var auditGroup=Disabled(engine,"external enable audit");auditGroup.group.enabled=true;relinquished=Counter(engine,"DisabledLodRelinquished");NextFrame(engine);Audit(engine);
        Check(auditGroup.group.enabled&&!Flag(auditGroup.state,"disabled")&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodRelinquished")==relinquished+1&&Counter(engine,"DisabledLodAuditReleases")==1,"audit relinquishes an externally enabled group exactly once");
        Check(auditGroup.members.All(r=>r.forceRenderingOff)&&auditGroup.indices.All(i=>Owned(engine,i)),"audit relinquish leaves member ownership and flags untouched");
        var allGroup=Disabled(engine,"external enable restore all");allGroup.group.enabled=true;relinquished=Counter(engine,"DisabledLodRelinquished");
        Call(engine,"RestoreAll");
        Check(allGroup.group.enabled&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodRelinquished")==relinquished+1&&allGroup.members.All(r=>!r.forceRenderingOff),"RestoreAll relinquishes an externally enabled group and still restores members");
    }
    {
        var engine=Engine(capacity:64);
        var revealed=Disabled(engine,"external member reveal");revealed.members[0].forceRenderingOff=false;
        Check(Flag(revealed.state,"disabled")&&!revealed.group.enabled,"an external reveal does not itself touch the group");
        NextFrame(engine);Audit(engine);
        Check(revealed.group.enabled&&!Flag(revealed.state,"disabled")&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodAuditReleases")==1&&Counter(engine,"DisabledLodReleases")==1&&Counter(engine,"DisabledLodRelinquished")==0,"audit releases a group whose member was externally revealed");
        Check(!revealed.members[0].forceRenderingOff&&revealed.members[1].forceRenderingOff&&revealed.members[2].forceRenderingOff&&revealed.indices.All(i=>Owned(engine,i)),"audit release does not rewrite member flags or ownership");
        Audit(engine);Check(Counter(engine,"DisabledLodAuditReleases")==1&&Counter(engine,"DisabledLodReleases")==1,"a second audit does not duplicate the release");
        var viaApply=Disabled(engine,"external member reveal via apply");viaApply.members[2].forceRenderingOff=false;NextFrame(engine);Apply(engine);
        Check(viaApply.group.enabled&&!Flag(viaApply.state,"disabled")&&Counter(engine,"DisabledLodAuditReleases")==2,"the once-per-frame audit inside ApplyDisabledLods releases an externally revealed member");
        Apply(engine);Check(Counter(engine,"DisabledLodAuditReleases")==2,"same-frame apply does not audit twice");
        Call(engine,"RestoreAll");
    }
    {
        var engine=Engine();var group=Group("external reveal before apply",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);var state=State(engine,group);
        members[0].forceRenderingOff=false;
        Check(Owned(engine,indices[0])&&Count(state,"hidden")==3&&Flag(state,"queued"),"external reveal before apply leaves ownership accounting and the queue intact");
        Apply(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodApplies")==0&&Pending(engine)==0,"apply rejects a group whose owned member was externally revealed");
    }
    {
        var engine=Engine();var inactive=Group("inactive at apply",out var inactiveMembers);var external=Group("externally disabled at apply",out var externalMembers);
        HideAll(engine,RegisterAll(engine,inactiveMembers));HideAll(engine,RegisterAll(engine,externalMembers));
        inactive.gameObject.SetActive(false);external.enabled=false;Apply(engine);
        Check(inactive.enabled&&!external.enabled&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodApplies")==0&&Pending(engine)==0,"inactive or externally disabled groups are skipped without any write");
        Call(engine,"RestoreAll");
        Check(!external.enabled&&inactive.enabled&&Counter(engine,"DisabledLodReleases")==0&&inactiveMembers.Concat(externalMembers).All(r=>!r.forceRenderingOff),"RestoreAll never enables a group the plugin did not disable");
    }
    {
        var engine=Engine(capacity:64);var gate=Get(engine,"_pc");var hold=Get(engine,"_host");
        var groups=new List<LODGroup>();
        LODGroup Hidden(string name){var g=Group(name,out var m);HideAll(engine,RegisterAll(engine,m));groups.Add(g);return g;}
        var held=Hidden("guard hold");var debug=Hidden("guard debug");var frozen=Hidden("guard frozen");var invalid=Hidden("guard invalid");
        Set(engine,"_holdNewOcclusion",true);NextFrame(engine);Apply(engine);Set(engine,"_holdNewOcclusion",false);
        Check(groups.All(g=>g.enabled)&&Counter(engine,"DisabledLodApplies")==0,"holdNewOcclusion blocks new disables");
        var debugConfig=Get(hold,"_debugSetting");Set(debugConfig,"_typedValue",true);NextFrame(engine);Apply(engine);Set(debugConfig,"_typedValue",false);
        Check(groups.All(g=>g.enabled)&&Counter(engine,"DisabledLodApplies")==0,"debug-visible mode blocks new disables");
        Set(engine,"<Frozen>k__BackingField",true);NextFrame(engine);Apply(engine);Set(engine,"<Frozen>k__BackingField",false);
        Check(groups.All(g=>g.enabled)&&Counter(engine,"DisabledLodApplies")==0,"Frozen blocks new disables");
        Set(engine,"_invalid",true);NextFrame(engine);Apply(engine);Set(engine,"_invalid",false);
        Check(groups.All(g=>g.enabled)&&Counter(engine,"DisabledLodApplies")==0&&Pending(engine)==4,"invalid engine blocks new disables and the completed groups stay queued");
        NextFrame(engine);Apply(engine);
        Check(groups.All(g=>!g.enabled)&&Count(engine,"DisabledLodGroups")==4&&Counter(engine,"DisabledLodApplies")==4&&Pending(engine)==0,"once every guard clears the retained queue disables all four groups");
        Call(engine,"RestoreAll");Check(groups.All(g=>g.enabled)&&Count(engine,"DisabledLodGroups")==0,"RestoreAll re-enables every guarded-then-disabled group");
    }
    {
        // Budget: one more group than two frames of disables.
        int groupCount=perFrame*2+1;
        var engine=Engine(capacity:groupCount+8);var groups=new List<LODGroup>();var states=new List<object>();var firsts=new List<MeshRenderer>();
        for(int i=0;i<groupCount;i++)
        {
            var group=Single("bounded "+i,out var member);var index=Register(engine,member);Call(engine,"Hide",index);groups.Add(group);states.Add(State(engine,group));firsts.Add(member);
        }
        Check(Pending(engine)==groupCount&&states.All(s=>Flag(s,"queued"))&&groups.All(g=>g.enabled),"every single-member group queues without disabling before apply");
        Apply(engine);
        Check(Count(engine,"DisabledLodGroups")==perFrame&&Counter(engine,"DisabledLodApplies")==perFrame&&Pending(engine)==groupCount-perFrame&&Count(engine,"_disabledLodAttempts")==perFrame,"first frame disables exactly the budget of 128 groups");
        Check(groups.Take(perFrame).All(g=>!g.enabled)&&groups.Skip(perFrame).All(g=>g.enabled),"the budget disables groups strictly in queue order");
        Apply(engine);Check(Counter(engine,"DisabledLodApplies")==perFrame&&Pending(engine)==groupCount-perFrame,"a second call in the same frame cannot renew the budget");
        NextFrame(engine);Apply(engine);
        Check(Count(engine,"DisabledLodGroups")==perFrame*2&&Pending(engine)==1&&groups.Take(perFrame*2).All(g=>!g.enabled)&&groups[groupCount-1].enabled,"second frame disables another 128 groups and leaves one pending");
        NextFrame(engine);Apply(engine);
        Check(Count(engine,"DisabledLodGroups")==groupCount&&Counter(engine,"DisabledLodApplies")==groupCount&&Pending(engine)==0&&groups.All(g=>!g.enabled)&&Active(engine).Count==groupCount&&Count(engine,"LodGroupsTracked")==groupCount,"third frame disables the last group; nothing is lost or caught up");
        Check(Status(engine)==" disabledLods="+groupCount+"/"+groupCount+" ineligible=0","status reports every group disabled and tracked");
        Call(engine,"RestoreAll");
        Check(groups.All(g=>g.enabled)&&firsts.All(r=>!r.forceRenderingOff)&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodReleases")==groupCount&&Active(engine).Count==0,"RestoreAll releases every remaining disabled group and restores every member");
    }
    {
        // Audit bound: one more group than one audit visits; separate cursors for the audit and the membership walk.
        int groupCount=auditPerFrame+1;
        var engine=Engine(capacity:groupCount+8);var groups=new List<LODGroup>();var firsts=new List<MeshRenderer>();
        for(int i=0;i<groupCount;i++)
        {
            var group=Single("audit bound "+i,out var member);var index=Register(engine,member);Call(engine,"Hide",index);groups.Add(group);firsts.Add(member);
        }
        Apply(engine);
        Check(Count(engine,"DisabledLodGroups")==groupCount&&groups.All(g=>!g.enabled),"every audit-bound group is disabled in one frame");
        firsts[groupCount-1].forceRenderingOff=false;
        Audit(engine);
        Check(Counter(engine,"DisabledLodAuditReleases")==0&&!groups[groupCount-1].enabled&&Count(engine,"DisabledLodGroups")==groupCount,"one audit visits at most 32 of the 33 active groups and stops before the externally revealed last one");
        Check(Count(engine,"_disabledLodAuditCursor")==auditPerFrame&&Count(engine,"_disabledLodMembershipCursor")==membershipPerFrame,"audit and membership cursors advance independently by 32 and 2 per audit");
        Audit(engine);
        Check(groups[groupCount-1].enabled&&Counter(engine,"DisabledLodAuditReleases")==1&&Counter(engine,"DisabledLodReleases")==1&&Count(engine,"DisabledLodGroups")==groupCount-1&&Active(engine).Count==groupCount-1,"the next audit resumes round-robin and releases the externally revealed group");
        Check(Count(engine,"_disabledLodMembershipCursor")==membershipPerFrame*2,"the membership cursor keeps its own position across audits");
        Check(Active(engine).Cast<object>().Select((s,i)=>Flag(s,"disabled")&&Count(s,"activeIndex")==i).All(v=>v),"audit release keeps every active index consistent with the dense active list");
        Call(engine,"RestoreAll");
        Check(groups.All(g=>g.enabled)&&firsts.All(r=>!r.forceRenderingOff)&&Count(engine,"DisabledLodGroups")==0&&Active(engine).Count==0,"RestoreAll releases every remaining audit-bound group and restores every member");
    }
    {
        // Re-apply inside the 5 s window skips the GetLODs walk; the membership cursor still catches the change once disabled.
        var engine=Engine();var group=Group("revalidate window",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);var state=State(engine,group);
        Check(float.IsNegativeInfinity((float)Get(state,"membershipValidatedAt")),"a new group has never been membership-validated");
        Apply(engine);
        float stamp=(float)Get(state,"membershipValidatedAt");
        Check(!group.enabled&&Flag(state,"disabled")&&!float.IsInfinity(stamp)&&Counter(engine,"DisabledLodApplies")==1,"the first apply of a group validates membership and stamps it");
        Call(engine,"ReleaseDisabledLod",state);Check(group.enabled&&!Flag(state,"disabled"),"fixture released the group for a re-apply");
        var replacement=Cube("revalidate replacement member",group.transform);Register(engine,replacement);
        group.SetLODs(new[]{new LOD(.5f,new Renderer[]{members[0],replacement}),new LOD(.1f,new Renderer[]{members[2]})});
        Call(engine,"RequeueDisabledLods");NextFrame(engine);Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&!Flag(state,"ineligible")&&Counter(engine,"DisabledLodApplies")==2&&(float)Get(state,"membershipValidatedAt")==stamp,"a re-apply within the revalidation window does not walk GetLODs and leaves the stamp unchanged");
        NextFrame(engine);Audit(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&Flag(state,"ineligible")&&Counter(engine,"DisabledLodAuditReleases")==1,"the membership cursor catches the change made inside the revalidation window");
    }
    {
        var engine=Engine();var group=Group("revalidate expired",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);var state=State(engine,group);
        Apply(engine);Check(!group.enabled&&Flag(state,"disabled")&&Counter(engine,"DisabledLodApplies")==1,"expired-stamp group first disables");
        Call(engine,"ReleaseDisabledLod",state);
        var replacement=Cube("expired replacement member",group.transform);Register(engine,replacement);
        group.SetLODs(new[]{new LOD(.5f,new Renderer[]{members[0],replacement}),new LOD(.1f,new Renderer[]{members[2]})});
        Set(state,"membershipValidatedAt",float.NegativeInfinity);
        Call(engine,"RequeueDisabledLods");NextFrame(engine);Apply(engine);
        Check(group.enabled&&Flag(state,"ineligible")&&!Flag(state,"disabled")&&Counter(engine,"DisabledLodApplies")==1,"a stale stamp makes apply revalidate membership and reject the changed group");
    }
    {
        var engine=Engine();var group=Group("apply membership mutation",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);var state=State(engine,group);
        var replacement=Cube("replacement member",group.transform);Register(engine,replacement);
        group.SetLODs(new[]{new LOD(.5f,new Renderer[]{members[0],replacement}),new LOD(.1f,new Renderer[]{members[2]})});
        Apply(engine);
        Check(group.enabled&&Flag(state,"ineligible")&&Count(engine,"LodGroupsIneligible")==1&&!Flag(state,"disabled")&&Counter(engine,"DisabledLodApplies")==0&&Status(engine)==" disabledLods=0/1 ineligible=1","same-size SetLODs member replacement fails apply-time membership revalidation and marks the group ineligible");
    }
    {
        var engine=Engine(capacity:64);var changed=Disabled(engine,"audit membership mutation");
        var replacement=Cube("audit replacement member",changed.group.transform);Register(engine,replacement);
        changed.group.SetLODs(new[]{new LOD(.5f,new Renderer[]{changed.members[0],replacement}),new LOD(.1f,new Renderer[]{changed.members[2]})});
        NextFrame(engine);Audit(engine);
        Check(changed.group.enabled&&!Flag(changed.state,"disabled")&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodAuditReleases")==1,"audit releases a disabled group whose LOD membership changed");
        var inactive=Disabled(engine,"audit inactive");inactive.group.gameObject.SetActive(false);long audits=Counter(engine,"DisabledLodAuditReleases");NextFrame(engine);Audit(engine);
        Check(inactive.group.enabled&&!Flag(inactive.state,"disabled")&&Counter(engine,"DisabledLodAuditReleases")==audits+1&&Counter(engine,"DisabledLodRelinquished")==0,"audit releases a disabled group whose object became inactive by re-enabling the component");
        var destroyed=Disabled(engine,"audit destroyed");Object.DestroyImmediate(destroyed.group);
        Check(destroyed.group==null,"fixture destroyed the disabled LODGroup component");
        NextFrame(engine);Audit(engine);
        Check(Count(engine,"DisabledLodGroups")==0&&!Flag(destroyed.state,"disabled")&&Counter(engine,"DisabledLodRelinquished")==0&&Active(engine).Count==0,"audit drops a destroyed group from the journal without writing or relinquishing");
        Call(engine,"RestoreAll");Check(destroyed.members.All(r=>!r.forceRenderingOff),"RestoreAll after a destroyed group still restores its members");
    }
    {
        var engine=Engine();var missing=Group("unregistered member",out var a);Register(engine,a[0]);Register(engine,a[1]);Call(engine,"Hide",0);Call(engine,"Hide",1);
        var skinnedGroup=Group("skinned member",out var b);var skinObject=ObjectFor("skinned member renderer");skinObject.transform.SetParent(skinnedGroup.transform,false);
        var skin=skinObject.AddComponent<SkinnedMeshRenderer>();skinnedGroup.SetLODs(new[]{new LOD(.5f,new Renderer[]{b[0],b[1]}),new LOD(.1f,new Renderer[]{b[2],skin})});
        HideAll(engine,RegisterAll(engine,b));Apply(engine);
        Check(Flag(State(engine,missing),"ineligible")&&Flag(State(engine,skinnedGroup),"ineligible")&&Count(engine,"LodGroupsIneligible")==2,"an unregistered MeshRenderer and a non-MeshRenderer member each make the group ineligible");
        Check(missing.enabled&&skinnedGroup.enabled&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodApplies")==0&&Pending(engine)==0,"ineligible groups are never queued or disabled");
    }
    {
        var engine=Engine();var group=GroupWithShadow("unmanaged shadow member",out var members,out var proxy);HideAll(engine,RegisterAll(engine,members));var state=State(engine,group);Pump(engine);
        Check(Flag(state,"ineligible")&&Count(engine,"LodGroupsIneligible")==1&&((Array)Get(state,"shadowMembers")).Length==0&&proxy.enabled&&!proxy.forceRenderingOff,"an unregistered ShadowsOnly member without a ShadowLodState makes the group ineligible and is never adopted");
        Check(group.enabled&&!Flag(state,"disabled")&&Pending(engine)==0&&Counter(engine,"DisabledLodApplies")==0,"a group with an unmanaged shadow member is never disabled");
    }
    {
        var engine=Engine();var gate=Get(engine,"_pc");var group=Group("PC cell group",out var members);var other=Group("not a PC group",out var otherMembers);
        ((System.Collections.IDictionary)Get(gate,"_lodGroupOriginals")).Add(group,true);
        Check((bool)Call(gate,"IsPcLodGroup",group)&&!(bool)Call(gate,"IsPcLodGroup",other)&&!(bool)Call(gate,"IsPcLodGroup",(LODGroup)null),"gate reports exactly its captured PC static-cell groups");
        HideAll(engine,RegisterAll(engine,members));HideAll(engine,RegisterAll(engine,otherMembers));var state=State(engine,group);Pump(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&Flag(state,"ineligible")&&Counter(engine,"DisabledLodApplies")==1,"a PC static-cell group is never disabled while an ordinary neighbour group is");
        Check(!other.enabled&&Count(engine,"DisabledLodGroups")==1&&Count(engine,"LodGroupsIneligible")==1&&Count(engine,"LodGroupsTracked")==2,"only the non-PC group is active; the PC group is ineligible");
        Call(engine,"RestoreAll");Check(group.enabled&&other.enabled&&((System.Collections.IDictionary)Get(gate,"_lodGroupOriginals")).Contains(group)&&members.Concat(otherMembers).All(r=>!r.forceRenderingOff),"RestoreAll leaves PC ownership data untouched and restores everything");
    }
    {
        var engine=Engine();var group=Group("direct detach",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);Apply(engine);var state=State(engine,group);
        Check(Flag(state,"disabled")&&!group.enabled,"detach setup disables the group");
        Call(engine,"DetachDisabledLod",indices[0],Entry(engine,indices[0]));
        Check(group.enabled&&!Flag(state,"disabled")&&Flag(state,"ineligible")&&Count(engine,"LodGroupsIneligible")==1&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodReleases")==1,"DetachDisabledLod immediately re-enables and invalidates the group");
        Check(Get(Entry(engine,indices[0]),"lodGroup")==null&&!Flag(Entry(engine,indices[0]),"lodResolved"),"DetachDisabledLod clears the entry's group link and resolution");
    }
    {
        var engine=Engine();var group=Group("actual retirement",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);Apply(engine);var state=State(engine,group);var retired=Entry(engine,indices[0]);
        Check(Flag(state,"disabled")&&!group.enabled,"retirement setup disables the group");
        Call(engine,"RetireEntry",indices[0]);
        Check(Flag(retired,"retired")&&!Flag(retired,"owned")&&Get(retired,"lodGroup")==null&&!members[0].forceRenderingOff&&!((System.Collections.IDictionary)Get(engine,"_rendererIndex")).Contains(members[0]),"actual RetireEntry restores and detaches the member and removes its registry identity");
        Check(group.enabled&&!Flag(state,"disabled")&&Flag(state,"ineligible")&&Count(engine,"LodGroupsIneligible")==1&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodReleases")==1,"retirement re-enables the group before detach invalidates it");
    }
    {
        var engine=Engine();var group=Group("startup seeded",out var members);var gate=Get(engine,"_pc");var startupHidden=(HashSet<Renderer>)Get(gate,"_startupHidden");var indices=new int[members.Length];
        // AddCandidate computes a dynamic entry's box before startupCandidate exists, so an inherited-disabled renderer gets valid=0 and the
        // seed would silently return. ShadowPolicyCpuFixture builds a valid box directly for the same reason.
        var boxes=(Array)Get(engine,"_boxes");
        for(int i=0;i<members.Length;i++)
        {
            members[i].enabled=false;startupHidden.Add(members[i]);indices[i]=Register(engine,members[i]);Set(Entry(engine,indices[i]),"startupCandidate",true);
            var box=boxes.GetValue(indices[i]);Set(box,"valid",1u);boxes.SetValue(box,indices[i]);
        }
        Call(engine,"SeedStartupVisibility",indices[0]);Call(engine,"SeedStartupVisibility",indices[1]);var state=State(engine,group);
        Check(state!=null&&indices.Take(2).All(i=>Owned(engine,i)),"startup seed claims the inherited-disabled members and resolves LOD membership");
        Check(Count(state,"hidden")==2&&group.enabled&&Pending(engine)==0,"partial startup seed counts owned-hidden members without queueing");
        Call(engine,"SeedStartupVisibility",indices[2]);Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&Count(state,"hidden")==3&&Count(engine,"StartupSuppressed")==3&&Counter(engine,"DisabledLodApplies")==1&&startupHidden.Count==0&&members.All(r=>!r.enabled),"production SeedStartupVisibility ownership of every inherited enabled=false member queues and disables the group");
        Call(engine,"SeedStartupVisibility",indices[2]);Check(Count(state,"hidden")==3&&Count(engine,"StartupSuppressed")==3,"a duplicate startup seed does not count ownership twice");
        Call(engine,"RestoreAll");Check(group.enabled&&!Flag(state,"disabled")&&Counter(engine,"DisabledLodReleases")==1&&members.All(r=>r.enabled&&!r.forceRenderingOff),"startup RestoreAll re-enables the group and the inherited-disabled members");
    }
    {
        var engine=Engine();var group=Group("dispose",out var members);HideAll(engine,RegisterAll(engine,members));Apply(engine);var state=State(engine,group);
        Check(Flag(state,"disabled")&&!group.enabled,"Dispose setup disables the group");
        // Empty slots and null GPU resources make the actual Dispose path CPU-only: no readback wait occurs.
        Call(engine,"Dispose");
        Check(Flag(engine,"_disposed")&&group.enabled&&!Flag(state,"disabled")&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodReleases")==1&&members.All(r=>!r.forceRenderingOff),"actual Dispose re-enables disabled groups and restores members with no GPU resources");
        Call(engine,"Dispose");Check(Counter(engine,"DisabledLodReleases")==1&&group.enabled,"duplicate Dispose does not release twice");
    }
    {
        var engine=Engine();var group=GroupWithShadow("sibling proxy",out var members,out var proxy);var indices=RegisterAll(engine,members);
        var shadowGroup=LinkSiblingShadow(engine,group,proxy,indices,out var shadowState);
        Call(engine,"Hide",indices[0]);var state=State(engine,group);
        Check(!Flag(state,"ineligible")&&((int[])Get(state,"members")).Length==members.Length&&((Array)Get(state,"shadowMembers")).Length==1&&ReferenceEquals(((Array)Get(state,"shadowMembers")).GetValue(0),shadowState)&&ReferenceEquals(Get(shadowState,"lodGroup"),state),"registered colours plus a managed ShadowsOnly proxy resolve distinct colour/shadow membership with a back-link");
        Check(Count(state,"hidden")==1&&Count(state,"shadowHidden")==0&&Count(shadowGroup,"visible")==2&&proxy.enabled&&!proxy.forceRenderingOff&&!Flag(shadowState,"suppressed")&&Pending(engine)==0,"a partial colour hide leaves the linked proxy drawn and the LOD group unqueued");
        Call(engine,"Hide",indices[1]);Call(engine,"Hide",indices[2]);
        Check(Count(shadowGroup,"visible")==0&&Flag(shadowGroup,"suppressed")&&Flag(shadowState,"suppressed")&&!proxy.enabled&&!proxy.forceRenderingOff&&Flag(shadowState,"disabledByUs"),"all linked colours hidden suppress the proxy through the production enabled=false writer");
        Check(Count(state,"hidden")==members.Length&&Count(state,"shadowHidden")==1&&Flag(state,"queued")&&Pending(engine)==1&&group.enabled,"the last colour hide plus proxy suppression queue the complete colour/shadow group");
        Pump(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&Count(engine,"DisabledLodGroups")==1&&Counter(engine,"DisabledLodApplies")==1&&!proxy.enabled&&members.All(r=>r.forceRenderingOff),"production apply disables a real mixed colour/shadow LODGroup only after the proxy is suppressed");
        long releases=Counter(engine,"DisabledLodReleases");Call(engine,"Restore",indices[0]);
        Check(group.enabled&&!Flag(state,"disabled")&&Counter(engine,"DisabledLodReleases")==releases+1&&Count(state,"hidden")==members.Length-1&&Count(state,"shadowHidden")==0,"one colour Restore re-enables the mixed group exactly once and updates both hidden counts");
        Check(proxy.enabled&&!proxy.forceRenderingOff&&!Flag(shadowState,"suppressed")&&Count(shadowState,"drawGroups")==1&&!members[0].forceRenderingOff&&members[1].forceRenderingOff&&members[2].forceRenderingOff,"the colour Restore reveals the linked proxy through production shadow ownership while hidden siblings stay hidden");
        Call(engine,"Restore",indices[0]);Check(Counter(engine,"DisabledLodReleases")==releases+1&&group.enabled,"duplicate colour Restore does not re-release");
    }
    {
        var engine=Engine();var mixed=Mixed(engine,"direct proxy unsuppression",false);
        Check(!mixed.proxy.enabled&&Count(mixed.state,"hidden")==3&&Count(mixed.state,"shadowHidden")==1,"direct-unsuppression setup has every colour hidden and the proxy suppressed");
        long releases=Counter(engine,"DisabledLodReleases");Call(engine,"SetShadowGroupSuppressed",mixed.shadowGroup,false);
        Check(mixed.group.enabled&&!Flag(mixed.state,"disabled")&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodReleases")==releases+1&&Count(mixed.state,"shadowHidden")==0&&Count(mixed.state,"hidden")==3,"a direct proxy reveal re-enables the group before any colour ownership transition");
        Check(mixed.proxy.enabled&&!mixed.proxy.forceRenderingOff&&!Flag(mixed.shadowState,"suppressed")&&Count(mixed.shadowState,"drawGroups")==1&&mixed.members.All(r=>r.forceRenderingOff),"the direct reveal draws only the proxy; every linked colour stays hidden");
        Call(engine,"SetShadowGroupSuppressed",mixed.shadowGroup,false);NextFrame(engine);Pump(engine);
        Check(mixed.group.enabled&&Pending(engine)==0&&Counter(engine,"DisabledLodApplies")==1&&Counter(engine,"DisabledLodReleases")==releases+1&&Counter(engine,"DisabledLodAuditReleases")==0,"a duplicate reveal and the next pump neither re-disable nor audit-release the deliberately drawn proxy group");
    }
    {
        var engine=Engine();var group=GroupWithShadow("visible linked detail",out var members,out var proxy);var indices=RegisterAll(engine,members);
        var outside=Cube("visible linked detail outside LOD",group.transform);int visibleIndex=Register(engine,outside);
        var shadowGroup=LinkSiblingShadow(engine,group,proxy,indices.Concat(new[]{visibleIndex}).ToArray(),out var shadowState);
        HideAll(engine,indices);var state=State(engine,group);Pump(engine);
        Check(!Flag(state,"ineligible")&&Count(state,"hidden")==members.Length&&Count(state,"shadowHidden")==0&&Count(shadowGroup,"visible")==1&&!Flag(shadowState,"suppressed")&&proxy.enabled&&!proxy.forceRenderingOff,"a visible linked colour outside the LOD keeps the shared proxy deliberately drawn");
        Check(group.enabled&&!Flag(state,"disabled")&&!Flag(state,"queued")&&Pending(engine)==0&&Counter(engine,"DisabledLodApplies")==0,"all LOD colour members hidden cannot disable the group while the proxy stays drawn");
    }
    {
        var engine=Engine();var mixed=Mixed(engine,"external proxy force reveal",true);
        Check(mixed.proxy.enabled&&mixed.proxy.forceRenderingOff&&!Flag(mixed.shadowState,"disabledByUs"),"a proxy with a known external enabled writer hides via forceRenderingOff");
        long releases=Counter(engine,"DisabledLodReleases"),audits=Counter(engine,"DisabledLodAuditReleases");mixed.proxy.forceRenderingOff=false;NextFrame(engine);Pump(engine);
        Check(mixed.group.enabled&&!Flag(mixed.state,"disabled")&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodReleases")==releases+1&&Counter(engine,"DisabledLodAuditReleases")==audits+1,"the next-frame pump audit releases a mixed group after an external proxy forceRenderingOff clear");
        Check(Flag(mixed.shadowState,"suppressed")&&Count(mixed.state,"shadowHidden")==1&&!mixed.proxy.forceRenderingOff&&mixed.members.All(r=>r.forceRenderingOff)&&mixed.indices.All(i=>Owned(engine,i)),"the audit uses actual native proxy flags and rewrites neither the proxy nor colour ownership");
        Pump(engine);Check(Counter(engine,"DisabledLodReleases")==releases+1&&Counter(engine,"DisabledLodAuditReleases")==audits+1,"a same-frame pump does not duplicate the audit release");
    }
    {
        var engine=Engine();var mixed=Mixed(engine,"external proxy enable and requeue",false);
        mixed.proxy.enabled=true;NextFrame(engine);Audit(engine);
        Check(mixed.group.enabled&&!Flag(mixed.state,"disabled")&&Counter(engine,"DisabledLodAuditReleases")==1&&mixed.proxy.enabled&&Flag(mixed.shadowState,"suppressed"),"audit releases a mixed group when an external writer re-enables the hidden proxy");
        Check(!Flag(mixed.state,"queued")&&Pending(engine)==0&&!Flag(mixed.state,"ineligible"),"an audit release leaves the still-complete group eligible but unqueued");
        Call(engine,"RequeueDisabledLods");
        Check(Flag(mixed.state,"queued")&&Pending(engine)==1,"RequeueDisabledLods re-queues eligible, fully hidden, enabled groups");
        NextFrame(engine);Apply(engine);
        Check(mixed.group.enabled&&!Flag(mixed.state,"disabled")&&Pending(engine)==0&&Counter(engine,"DisabledLodApplies")==1,"apply rejects the requeued group while the proxy is still externally drawn");
        mixed.proxy.enabled=false;Call(engine,"RequeueDisabledLods");NextFrame(engine);Apply(engine);
        Check(!mixed.group.enabled&&Flag(mixed.state,"disabled")&&Counter(engine,"DisabledLodApplies")==2,"after the proxy is hidden again a requeue disables the group again");
        Call(engine,"RestoreAll");Check(mixed.group.enabled&&mixed.proxy.enabled&&!mixed.proxy.forceRenderingOff&&mixed.members.All(r=>!r.forceRenderingOff),"RestoreAll re-enables the group before the proxy and colours are restored");
    }
    {
        var engine=Engine();var mixed=Mixed(engine,"invalidate shadow",false);
        Call(engine,"InvalidateDisabledLodShadow",mixed.shadowState);
        Check(mixed.group.enabled&&!Flag(mixed.state,"disabled")&&Flag(mixed.state,"ineligible")&&Count(engine,"LodGroupsIneligible")==1&&Get(mixed.shadowState,"lodGroup")==null&&Counter(engine,"DisabledLodReleases")==1&&Count(engine,"DisabledLodGroups")==0,"InvalidateDisabledLodShadow immediately re-enables, invalidates the group and clears the proxy back-link");
    }
    {
        var engine=Engine();var mixed=Mixed(engine,"reset shadow states",false);
        Call(engine,"ResetDisabledLodShadowStates");
        Check(mixed.group.enabled&&!Flag(mixed.state,"disabled")&&Flag(mixed.state,"ineligible")&&Count(engine,"LodGroupsIneligible")==0&&Count(engine,"LodGroupsTracked")==0&&Get(mixed.shadowState,"lodGroup")==null&&Counter(engine,"DisabledLodReleases")==1&&Count(engine,"DisabledLodGroups")==0,"ResetDisabledLodShadowStates re-enables and drops every group with shadow members and clears back-links");
        Call(engine,"RestoreAll");Check(mixed.group.enabled&&mixed.proxy.enabled&&mixed.members.All(r=>!r.forceRenderingOff)&&Counter(engine,"DisabledLodReleases")==1,"RestoreAll after a shadow reset restores proxy and colours without another release");
    }
    {
        // A shadow reset forgets the group (instead of leaving it ineligible forever); the catch-up pass re-resolves its owned members.
        var engine=Engine();var mixed=Mixed(engine,"reset then catch-up",false);
        Call(engine,"ResetDisabledLodShadowStates");
        Check(Count(engine,"LodGroupsTracked")==0&&Count(engine,"LodGroupsIneligible")==0&&!((System.Collections.IDictionary)Get(engine,"_lodGroups")).Contains(mixed.group)&&mixed.indices.All(i=>!Flag(Entry(engine,i),"lodResolved")&&Get(Entry(engine,i),"lodGroup")==null),"a shadow reset drops the group and unresolves its members");
        Call(engine,"StartDisabledLodCatchup");Call(engine,"StepDisabledLodCatchup");
        var state=State(engine,mixed.group);
        Check(!ReferenceEquals(state,mixed.state)&&!Flag(state,"ineligible")&&Count(state,"hidden")==3&&Count(state,"shadowHidden")==1&&Flag(state,"queued")&&ReferenceEquals(Get(mixed.shadowState,"lodGroup"),state)&&!(bool)Get(engine,"_disabledLodCatchupActive"),"catch-up re-resolves the owned members into a fresh eligible group that links the proxy again");
        Apply(engine);Check(!mixed.group.enabled&&Flag(state,"disabled"),"the re-resolved group disables after its dwell");
        Call(engine,"RestoreAll");Check(mixed.group.enabled&&mixed.members.All(r=>!r.forceRenderingOff),"RestoreAll after catch-up restores the members and re-enables the group");
    }
    {
        // While the shadow topology is prepared nothing is resolved, so a proxy whose state does not exist yet cannot make the group ineligible.
        var engine=Engine();Set(engine,"_shadowTopologyPreparing",true);
        var group=GroupWithShadow("deferred shadow topology",out var members,out var proxy);var indices=RegisterAll(engine,members);
        HideAll(engine,indices);
        Check(Count(engine,"LodGroupsTracked")==0&&Count(engine,"LodGroupsIneligible")==0&&Pending(engine)==0&&indices.All(i=>Owned(engine,i)&&!Flag(Entry(engine,i),"lodResolved")),"owned hides are not resolved while the shadow topology is being prepared");
        var shadowGroup=LinkSiblingShadow(engine,group,proxy,indices,out var shadowState);
        Set(engine,"_shadowTopologyPreparing",false);
        Call(engine,"SetShadowGroupSuppressed",shadowGroup,true);
        Check(Flag(shadowState,"suppressed")&&!proxy.enabled,"the sibling proxy is suppressed once the topology is final");
        Call(engine,"StartDisabledLodCatchup");Call(engine,"StepDisabledLodCatchup");
        var state=State(engine,group);
        Check(!Flag(state,"ineligible")&&((Array)Get(state,"shadowMembers")).Length==1&&Count(state,"hidden")==3&&Count(state,"shadowHidden")==1&&Flag(state,"queued"),"catch-up resolves the deferred members with the tracked proxy as a shadow member");
        Apply(engine);Check(!group.enabled&&Flag(state,"disabled"),"the group with a tracked sibling proxy disables");
        Call(engine,"RestoreAll");
    }
    {
        // Gate hides from before the hooks were bound are replayed by the catch-up pass; a renderer registered after the gate hid it is counted at registration.
        var engine=Engine(capacity:64);var gate=Get(engine,"_pc");var group=Group("gate replay",out var members);var indices=RegisterAll(engine,members);
        Call(engine,"UnbindPcDetailHooks");GateHold(engine,members[2],true);
        Check(Count(engine,"PcGateHidden")==0&&!Flag(Entry(engine,indices[2]),"lodGateHidden")&&(bool)Call(gate,"HidesDetail",members[2]),"a gate hide before the hooks are bound is not counted");
        Call(engine,"BindPcDetailHooks");Call(engine,"Hide",indices[0]);Call(engine,"Hide",indices[1]);var state=State(engine,group);
        Check(Count(state,"hidden")==2&&!Flag(state,"queued"),"the unnoticed gate hide leaves the group incomplete");
        Call(engine,"StartDisabledLodCatchup");Call(engine,"StepDisabledLodCatchup");
        Check(Count(engine,"PcGateHidden")==1&&Flag(Entry(engine,indices[2]),"lodGateHidden")&&Count(state,"hidden")==3&&Flag(state,"queued")&&!(bool)Get(engine,"_disabledLodCatchupActive"),"catch-up replays the gate hide into the group and queues it");
        Apply(engine);Check(!group.enabled&&Flag(state,"disabled"),"the replayed group disables after its dwell");
        Call(engine,"RestoreAll");
        var lateEngine=Engine(capacity:64);var lateGroup=Group("gate late registration",out var lateMembers);var a=Register(lateEngine,lateMembers[0]);var b=Register(lateEngine,lateMembers[1]);
        GateHold(lateEngine,lateMembers[2],true);
        Check(Count(lateEngine,"PcGateHidden")==0,"a gate-held renderer without an entry is not counted");
        int c=Register(lateEngine,lateMembers[2]);
        Check(Flag(Entry(lateEngine,c),"lodGateHidden")&&Count(lateEngine,"PcGateHidden")==1,"registration counts a renderer the gate already holds hidden");
        Call(lateEngine,"Hide",a);Call(lateEngine,"Hide",b);var lateState=State(lateEngine,lateGroup);
        Check(Count(lateState,"hidden")==3&&Flag(lateState,"queued")&&!Flag(lateState,"ineligible"),"engine hides complete the group with the late-registered gate-held member");
        Call(lateEngine,"RestoreAll");
    }
    {
        // PC proxies the handoff suppressed count as gate-held members and are released before gate Restore writes them.
        var engine=Engine(capacity:64);var gate=Get(engine,"_pc");var group=Group("pc proxy member",out var members);var indices=RegisterAll(engine,members);
        GateRig(gate);
        var baseline=Activator.CreateInstance(gateFlagsType);Set(baseline,"Enabled",true);Set(baseline,"Forced",false);
        ((System.Collections.IDictionary)Get(Get(gate,"_snapshot"),"Renderers")).Add(members[2],baseline);
        ((HashSet<Renderer>)Get(gate,"Proxies")).Add(members[2]);members[2].enabled=false;
        Check((bool)Call(gate,"HidesDetail",members[2]),"a suppressed PC proxy is held by the gate");
        Call(engine,"StartDisabledLodCatchup");Call(engine,"StepDisabledLodCatchup");
        Check(Flag(Entry(engine,indices[2]),"lodGateHidden")&&Count(engine,"PcGateHidden")==1,"replay counts the suppressed proxy");
        Call(engine,"Hide",indices[0]);Call(engine,"Hide",indices[1]);var state=State(engine,group);Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled"),"engine-owned members plus a suppressed proxy disable the group");
        var order=new List<string>();var all=(Action)Get(gate,"AllDetailsDrawable");
        Set(gate,"AllDetailsDrawable",(Action)(()=>{all();order.Add((group.enabled?"group enabled":"group disabled")+"/"+(members[2].enabled?"member drawable":"member hidden"));}));
        Call(gate,"Restore");
        Check(order.Count==1&&order[0]=="group enabled/member hidden"&&members[2].enabled&&group.enabled,"gate Restore re-enables the group before the proxy is restored");
        Call(engine,"RestoreAll");
    }
    {
        // Census: first blocking reason per enabled group.
        var off=Engine(false);var offGroup=Group("census off",out var offMembers);
        Check((string)Call(off,"CensusLodGroup",offGroup)=="setting-off","setting off is reported");
        var engine=Engine(capacity:64);
        var partial=Group("census partial",out var pm);var pi=RegisterAll(engine,pm);Call(engine,"Hide",pi[0]);Call(engine,"Hide",pi[1]);
        Check((string)Call(engine,"CensusLodGroup",partial)=="uncounted:drawn"&&(string)Call(engine,"CensusLodMember",pm[0])=="ok-owned","a drawn member blocks and is named");
        pm[2].gameObject.SetActive(false);
        Check((string)Call(engine,"CensusLodGroup",partial)=="uncounted:inactive","an inactive registered member blocks and is named");
        pm[2].gameObject.SetActive(true);Call(engine,"Hide",pi[2]);
        Check((string)Call(engine,"CensusLodGroup",partial)=="dwell-pending","a complete group inside its dwell is reported as such");
        var partialState=State(engine,partial);AgeAll(engine);
        Check((string)Call(engine,"CensusLodGroup",partial)=="apply-pending(budget/queue)","a complete group past its dwell waits for apply");
        ApplyRaw(engine);Check(!partial.enabled,"setup: the group disables");partial.enabled=true;
        Check((string)Call(engine,"CensusLodGroup",partial)=="relinquished-external-enable","an externally re-enabled disabled group is reported as relinquished");
        var unmanaged=Group("census unmanaged",out var um);var ui=new[]{Register(engine,um[0]),Register(engine,um[1])};Call(engine,"Hide",ui[0]);Call(engine,"Hide",ui[1]);
        Check((string)Call(engine,"CensusLodGroup",unmanaged)=="ineligible:unmanaged-member"&&(string)Call(engine,"CensusLodMember",um[2])=="unregistered-drawn","an unregistered member is the recorded ineligibility cause");
        var untracked=Group("census untracked",out var tm);RegisterAll(engine,tm);
        Check((string)Call(engine,"CensusLodGroup",untracked)=="untracked:drawn","a never-resolved group names its first non-qualifying member");
    }
    {
        // Disable dwell: only a group whose members all stayed hidden for the dwell is disabled; any reveal cancels it with no write.
        var engine=Engine();
        var steady=Group("dwell steady",out var steadyMembers);var steadyIndices=RegisterAll(engine,steadyMembers);HideAll(engine,steadyIndices);var steadyState=State(engine,steady);
        Check(dwell==.75f&&Flag(steadyState,"queued")&&(float)Get(steadyState,"hiddenSince")>=0f&&Pending(engine)==1,"completing a group starts the 0.75 s dwell and queues it");
        NextFrame(engine);ApplyRaw(engine);
        Check(steady.enabled&&!Flag(steadyState,"disabled")&&Flag(steadyState,"queued")&&Pending(engine)==1&&Counter(engine,"DisabledLodApplies")==0&&Count(engine,"_disabledLodAttempts")==0,"a group inside its dwell is neither disabled nor charged to the 128/frame budget and keeps its slot");
        var flipper=Group("dwell flipper",out var flipMembers);var flipIndices=RegisterAll(engine,flipMembers);HideAll(engine,flipIndices);var flipState=State(engine,flipper);
        long releases=Counter(engine,"DisabledLodReleases");
        Call(engine,"Restore",flipIndices[1]);
        Check((float)Get(flipState,"hiddenSince")<0f&&flipper.enabled&&Counter(engine,"DisabledLodReleases")==releases&&Counter(engine,"DisabledLodApplies")==0,"a member reveal during the dwell cancels it without any release or setter call");
        AgeAll(engine);NextFrame(engine);ApplyRaw(engine);
        Check(!steady.enabled&&Flag(steadyState,"disabled")&&Counter(engine,"DisabledLodApplies")==1,"a steadily hidden group is disabled once its dwell elapsed");
        Check(flipper.enabled&&!Flag(flipState,"disabled")&&!Flag(flipState,"queued")&&Pending(engine)==0&&Counter(engine,"DisabledLodReleases")==releases,"the cancelled group is dropped from the queue and is never disabled");
        Call(engine,"Hide",flipIndices[1]);
        Check(Flag(flipState,"queued")&&(float)Get(flipState,"hiddenSince")>=0f&&Pending(engine)==1,"re-completing the cancelled group starts a fresh dwell");
        NextFrame(engine);ApplyRaw(engine);
        Check(flipper.enabled&&!Flag(flipState,"disabled")&&Counter(engine,"DisabledLodApplies")==1,"the fresh dwell is not satisfied by the earlier hidden time");
        AgeGroup(flipState);NextFrame(engine);ApplyRaw(engine);
        Check(!flipper.enabled&&Flag(flipState,"disabled")&&Counter(engine,"DisabledLodApplies")==2,"the re-hidden group disables after its new dwell");
        releases=Counter(engine,"DisabledLodReleases");
        Call(engine,"Restore",flipIndices[0]);
        Check(flipper.enabled&&!Flag(flipState,"disabled")&&Counter(engine,"DisabledLodReleases")==releases+1,"a reveal of an already disabled group still re-enables it immediately");
        Call(engine,"RestoreAll");
    }
    {
        // A cancelled-then-re-hidden group keeps its old queue slot; Apply re-sorts it once without charging budget and lets the ready group behind it through.
        var engine=Engine();
        var a=Group("dwell re-hidden",out var aMembers);var aIndices=RegisterAll(engine,aMembers);HideAll(engine,aIndices);var aState=State(engine,a);
        var b=Group("dwell younger",out var bMembers);var bIndices=RegisterAll(engine,bMembers);HideAll(engine,bIndices);var bState=State(engine,b);
        Set(aState,"queuedAt",(float)Get(aState,"queuedAt")-1f);
        Call(engine,"Restore",aIndices[0]);Call(engine,"Hide",aIndices[0]);
        Check(Flag(aState,"queued")&&Pending(engine)==2&&(float)Get(aState,"hiddenSince")>(float)Get(aState,"queuedAt"),"a re-hidden group keeps its single slot with a dwell start later than the slot time");
        AgeGroup(bState);NextFrame(engine);ApplyRaw(engine);
        Check(!b.enabled&&Flag(bState,"disabled")&&Counter(engine,"DisabledLodApplies")==1&&Count(engine,"_disabledLodAttempts")==1,"the ready group behind a stale head is disabled and only it is charged to the budget");
        Check(a.enabled&&!Flag(aState,"disabled")&&Flag(aState,"queued")&&Pending(engine)==1&&(float)Get(aState,"hiddenSince")==(float)Get(aState,"queuedAt"),"the re-hidden group moved to its real position and still waits for its dwell");
        AgeGroup(aState);NextFrame(engine);ApplyRaw(engine);
        Check(!a.enabled&&Flag(aState,"disabled")&&Counter(engine,"DisabledLodApplies")==2&&Pending(engine)==0,"the re-hidden group disables once its own dwell elapsed");
        Call(engine,"RestoreAll");
    }
    {
        // A proxy reveal is a member reveal too; teardown drops pending candidates without writes.
        var engine=Engine();var group=GroupWithShadow("dwell proxy reveal",out var members,out var proxy);var indices=RegisterAll(engine,members);
        var shadowGroup=LinkSiblingShadow(engine,group,proxy,indices,out var shadowState);HideAll(engine,indices);var state=State(engine,group);
        Check(Flag(state,"queued")&&(float)Get(state,"hiddenSince")>=0f&&Count(state,"shadowHidden")==1,"colour hides plus proxy suppression start the dwell");
        Call(engine,"SetShadowGroupSuppressed",shadowGroup,false);
        Check((float)Get(state,"hiddenSince")<0f&&group.enabled&&Counter(engine,"DisabledLodReleases")==0,"a proxy reveal during the dwell cancels it without a write");
        AgeAll(engine);NextFrame(engine);ApplyRaw(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&!Flag(state,"queued")&&Counter(engine,"DisabledLodApplies")==0&&Pending(engine)==0,"the proxy-cancelled group is never disabled");
        var pending=Group("dwell teardown",out var pendingMembers);HideAll(engine,RegisterAll(engine,pendingMembers));var pendingState=State(engine,pending);
        Check(Flag(pendingState,"queued")&&Pending(engine)==1,"a candidate is pending inside its dwell");
        Call(engine,"RestoreAll");
        Check(pending.enabled&&!Flag(pendingState,"queued")&&(float)Get(pendingState,"hiddenSince")<0f&&Pending(engine)==0&&Counter(engine,"DisabledLodApplies")==0&&Counter(engine,"DisabledLodReleases")==0&&pendingMembers.All(r=>!r.forceRenderingOff),"RestoreAll clears pending dwell candidates with no setter call or release");
    }
    {
        // Members held hidden by the PC gate (uncertain follower / retained state) count like engine-owned hides: a mixed group disables after the dwell.
        var engine=Engine(capacity:64);var gate=Get(engine,"_pc");var group=Group("gate mix",out var members);var indices=RegisterAll(engine,members);
        Call(engine,"Hide",indices[0]);Call(engine,"Hide",indices[1]);var state=State(engine,group);
        Check(Count(state,"hidden")==2&&Pending(engine)==0&&Count(engine,"PcGateHidden")==0,"two engine-owned hides leave the group incomplete");
        GateHold(engine,members[2],true);
        Check(!members[2].enabled&&!members[2].forceRenderingOff&&Count(engine,"PcGateHidden")==1&&Flag(Entry(engine,indices[2]),"lodGateHidden")&&(bool)Call(gate,"HidesDetail",members[2]),"the follower hides the third member with enabled=false and the gate reports it held");
        Check(!Owned(engine,indices[2])&&Count(state,"hidden")==3&&Flag(state,"queued")&&Pending(engine)==1&&group.enabled&&!Flag(state,"ineligible"),"the gate hide counts the member, resolves the group and queues the complete group for its dwell");
        Check(HiddenBit(engine,indices[0])&&HiddenBit(engine,indices[1])&&HiddenBit(engine,indices[2])&&HeldBit(engine,indices[0])&&!HeldBit(engine,indices[2]),"engine-owned lanes are held+hidden; the gate-held lane gets the hidden bit only (a gate hide is not a proven occlusion)");
        Set(engine,"Eligible",new[]{10,0,0});var overlay=Call(engine,"OverlayMetrics");
        Check((int)Get(overlay,"Hidden")==3&&(int)Get(overlay,"PcHidden")==1&&(int)Get(overlay,"Eligible")==10,"overlay hidden figure adds the gate-held member to the two engine-owned hides and reports the PC share");
        NextFrame(engine);ApplyRaw(engine);
        Check(group.enabled&&Counter(engine,"DisabledLodApplies")==0,"a mixed group inside its dwell is not disabled");
        Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&Counter(engine,"DisabledLodApplies")==1&&!members[2].enabled,"after the dwell the mixed engine-owned/follower-hidden group is disabled");
        var order=new List<string>();var drawable=(Action<Renderer>)Get(gate,"DetailDrawable");
        bool bitAtDrawable=true;
        Set(gate,"DetailDrawable",(Action<Renderer>)(r=>{drawable(r);bitAtDrawable=HiddenBit(engine,indices[2]);order.Add((group.enabled?"group enabled":"group disabled")+"/"+(r.enabled?"member drawable":"member hidden"));}));
        long releases=Counter(engine,"DisabledLodReleases");
        Call(gate,"ApplyRetainedVisibility",members[2],true);
        Check(order.Count==1&&order[0]=="group enabled/member hidden","the follower reveal re-enables the disabled group BEFORE the member's enabled=true write");
        Check(members[2].enabled&&group.enabled&&!Flag(state,"disabled")&&Counter(engine,"DisabledLodReleases")==releases+1&&Count(state,"hidden")==2&&Count(engine,"PcGateHidden")==0&&!Flag(Entry(engine,indices[2]),"lodGateHidden"),"the reveal releases the group once and drops the member from the hidden and gate-held counts");
        Check((float)Get(state,"hiddenSince")<0f&&!(bool)Call(gate,"HidesDetail",members[2]),"the reveal cancels the dwell and the gate no longer holds the member");
        Check(!bitAtDrawable&&!HiddenBit(engine,indices[2])&&HiddenBit(engine,indices[0]),"DetailDrawable clears the gate-held lane's hidden bit before the reveal write and leaves the engine-owned lanes alone");
        Set(gate,"DetailDrawable",drawable);
        Call(engine,"RestoreAll");Check(members.All(r=>!r.forceRenderingOff),"RestoreAll restores the engine-owned members");
    }
    {
        // A follower revealed during the dwell cancels it; the group is never disabled until a fresh dwell completes.
        var engine=Engine(capacity:64);var gate=Get(engine,"_pc");var group=Group("gate dwell reveal",out var members);var indices=RegisterAll(engine,members);
        Call(engine,"Hide",indices[0]);Call(engine,"Hide",indices[1]);var state=State(engine,group);
        GateHold(engine,members[2],true);
        Check(Flag(state,"queued")&&(float)Get(state,"hiddenSince")>=0f,"the gate hide starts the dwell");
        long releases=Counter(engine,"DisabledLodReleases");
        Call(gate,"ApplyRetainedVisibility",members[2],true);
        Check((float)Get(state,"hiddenSince")<0f&&group.enabled&&Counter(engine,"DisabledLodReleases")==releases&&members[2].enabled,"a follower reveal during the dwell cancels it without any group write");
        Apply(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&Counter(engine,"DisabledLodApplies")==0&&Pending(engine)==0,"a group whose follower member was revealed during the dwell is never disabled");
        Call(gate,"ApplyRetainedVisibility",members[2],false);
        Check(Flag(state,"queued")&&(float)Get(state,"hiddenSince")>=0f&&Count(state,"hidden")==3,"the follower hiding again starts a fresh dwell");
        NextFrame(engine);ApplyRaw(engine);
        Check(group.enabled&&Counter(engine,"DisabledLodApplies")==0,"the fresh dwell is not satisfied by the earlier hidden time");
        Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&Counter(engine,"DisabledLodApplies")==1,"the re-hidden group disables after its new dwell");
        Call(engine,"RestoreAll");
    }
    {
        // Gate Restore re-enables every disabled group before it writes any baseline.
        var engine=Engine(capacity:64);var gate=Get(engine,"_pc");var group=Group("gate restore",out var members);var indices=RegisterAll(engine,members);
        Call(engine,"Hide",indices[0]);Call(engine,"Hide",indices[1]);var state=State(engine,group);
        GateHold(engine,members[2],true);Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&!members[2].enabled,"setup: mixed group disabled with a follower-held member");
        var order=new List<string>();var all=(Action)Get(gate,"AllDetailsDrawable");
        Set(gate,"AllDetailsDrawable",(Action)(()=>{all();order.Add((group.enabled?"group enabled":"group disabled")+"/"+(members[2].enabled?"member drawable":"member hidden"));}));
        Call(gate,"Restore");
        Check(order.Count==1&&order[0]=="group enabled/member hidden","gate Restore re-enables the disabled group before the member baseline is written");
        Check(members[2].enabled&&group.enabled&&!Flag(state,"disabled")&&Count(engine,"PcGateHidden")==0&&Count(state,"hidden")==2&&members[0].forceRenderingOff&&members[1].forceRenderingOff,"gate Restore reveals the held member and clears the gate-held count while engine-owned members stay with the engine");
        Call(engine,"RestoreAll");Check(group.enabled&&members.All(r=>r.enabled&&!r.forceRenderingOff),"engine RestoreAll completes the exit");
    }
    foreach(string exit in new[]{"EndUncertain","ReleaseRetainedForMutation","FailOpenRetained"})
    {
        // Every other gate path that stops holding a member re-enables its group first.
        var engine=Engine(capacity:64);var gate=Get(engine,"_pc");var group=Group("gate exit "+exit,out var members);var indices=RegisterAll(engine,members);
        Call(engine,"Hide",indices[0]);Call(engine,"Hide",indices[1]);var state=State(engine,group);
        GateHold(engine,members[2],true);Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled"),exit+" setup disables the mixed group");
        var order=new List<string>();var drawable=(Action<Renderer>)Get(gate,"DetailDrawable");
        Set(gate,"DetailDrawable",(Action<Renderer>)(r=>{drawable(r);order.Add((group.enabled?"group enabled":"group disabled")+"/"+(r.enabled?"member drawable":"member hidden"));}));
        if(exit=="FailOpenRetained")Call(gate,exit,"fixture");else Call(gate,exit,members[2]);
        Check(order.Count>=1&&order[0]=="group enabled/member hidden","gate "+exit+" re-enables the group before the member can draw");
        Check(members[2].enabled&&group.enabled&&!Flag(state,"disabled")&&Count(engine,"PcGateHidden")==0&&Count(state,"hidden")==2,"gate "+exit+" leaves the member drawn, the group enabled and the counts consistent");
        Call(engine,"RestoreAll");
    }
    {
        // Startup-retained (gate-held) members claimed by the engine keep their group count exactly once; the group stays disabled through the transfer.
        var engine=Engine(capacity:64);var gate=Get(engine,"_pc");var group=Group("gate claim",out var members);var boxes=(Array)Get(engine,"_boxes");var indices=RegisterAll(engine,members);
        for(int i=0;i<members.Length;i++)
        {
            var box=boxes.GetValue(indices[i]);Set(box,"valid",1u);boxes.SetValue(box,indices[i]);
            GateHold(engine,members[i],false);
        }
        var state=State(engine,group);
        Check(Count(state,"hidden")==3&&Count(engine,"PcGateHidden")==3&&Flag(state,"queued"),"three retained gate-held members complete the group");
        Apply(engine);Check(!group.enabled&&Flag(state,"disabled"),"a group held hidden only by retained gate state disables after the dwell");
        long releases=Counter(engine,"DisabledLodReleases");
        Call(engine,"SeedStartupVisibility",indices[0]);
        Check(Owned(engine,indices[0])&&Count(engine,"PcGateHidden")==2&&Count(state,"hidden")==3&&!group.enabled&&Counter(engine,"DisabledLodReleases")==releases,"claiming a gate-held member transfers it to the engine without changing the count or touching the disabled group");
        Call(engine,"SeedStartupVisibility",indices[1]);Call(engine,"SeedStartupVisibility",indices[2]);
        Check(indices.All(i=>Owned(engine,i))&&Count(engine,"PcGateHidden")==0&&Count(state,"hidden")==3&&!group.enabled&&members.All(r=>!r.enabled),"after every claim the group stays disabled with every member engine-owned");
        Call(engine,"RestoreAll");
        Check(group.enabled&&!Flag(state,"disabled")&&Count(state,"hidden")==0&&members.All(r=>r.enabled),"RestoreAll then re-enables the group and restores the members");
    }
    {
        // RestoreAll never reveals gate-held members, so it requeues the groups they keep complete.
        var engine=Engine(capacity:64);var gate=Get(engine,"_pc");var group=Group("gate restore all",out var members);var indices=RegisterAll(engine,members);
        foreach(var member in members)GateHold(engine,member,true);
        var state=State(engine,group);Apply(engine);
        Check(!group.enabled&&Flag(state,"disabled")&&Count(engine,"PcGateHidden")==3,"a group held hidden only by followers disables after its dwell");
        Check(indices.All(i=>HiddenBit(engine,i)&&!HeldBit(engine,i)),"every follower-held lane has the hidden bit and no held bit");
        long releases=Counter(engine,"DisabledLodReleases");Call(engine,"RestoreAll");
        Check(group.enabled&&!Flag(state,"disabled")&&Counter(engine,"DisabledLodReleases")==releases+1&&members.All(r=>!r.enabled)&&Count(engine,"PcGateHidden")==3,"RestoreAll re-enables the group and leaves the gate-held members hidden");
        Check(indices.All(i=>HiddenBit(engine,i)),"RestoreAll leaves gate-held lanes hidden: the gate still holds them");
        Check(Flag(state,"queued")&&(float)Get(state,"hiddenSince")>=0f&&Pending(engine)==1,"RestoreAll requeues the still-complete gate-held group for a fresh dwell");
        NextFrame(engine);ApplyRaw(engine);Check(group.enabled&&Counter(engine,"DisabledLodApplies")==1,"the requeued group waits out its fresh dwell");
        Apply(engine);Check(!group.enabled&&Flag(state,"disabled")&&Counter(engine,"DisabledLodApplies")==2,"the requeued group disables again after the dwell");
        Call(gate,"Restore");
        Check(group.enabled&&!Flag(state,"disabled")&&members.All(r=>r.enabled)&&Count(engine,"PcGateHidden")==0,"gate Restore re-enables the group and reveals every held member");
        Check(indices.All(i=>!HiddenBit(engine,i)&&!HeldBit(engine,i)),"gate Restore (AllDetailsDrawable) clears every hidden bit");
    }
    {
        // A gate-held renderer that is not a registered entry keeps the group ineligible; an external re-enable of a held member is audited.
        var engine=Engine(capacity:64);var group=Group("gate unregistered",out var members);var registered=new[]{Register(engine,members[0]),Register(engine,members[1])};
        foreach(var member in members)GateHold(engine,member,true);
        var state=State(engine,group);
        Check(Flag(state,"ineligible")&&Count(engine,"PcGateHidden")==2&&Pending(engine)==0,"an unregistered gate-held member makes the group ineligible and it is never queued");
        Apply(engine);Check(group.enabled&&Counter(engine,"DisabledLodApplies")==0,"the ineligible group is never disabled");
        var audited=Engine(capacity:64);var auditGroup=Group("gate audit",out var auditMembers);var auditIndices=RegisterAll(audited,auditMembers);
        Call(audited,"Hide",auditIndices[0]);Call(audited,"Hide",auditIndices[1]);var auditState=State(audited,auditGroup);GateHold(audited,auditMembers[2],true);Apply(audited);
        Check(!auditGroup.enabled&&Flag(auditState,"disabled"),"setup: audited gate-held group is disabled");
        auditMembers[2].enabled=true;NextFrame(audited);Audit(audited);
        Check(auditGroup.enabled&&!Flag(auditState,"disabled")&&Counter(audited,"DisabledLodAuditReleases")==1&&Counter(audited,"DisabledLodRelinquished")==0,"audit releases a group whose gate-held member was externally re-enabled, because the gate no longer holds it");
        Call(audited,"RestoreAll");
    }
    Check(EditorApplication.isPaused&&!EditorApplication.isPlaying,"Editor remains in paused Edit mode");
    var result="DISABLED_LOD_CPU_PASS checks="+checks+"; production Hide/Restore/PumpSuppressionOnly/ApplyDisabledLods/AuditDisabledLods/RestoreAll/Dispose/DetachDisabledLod/RetireEntry/SeedStartupVisibility/ShadowOwnershipChanged/SetShadowGroupSuppressed/RequeueDisabledLods/InvalidateDisabledLodShadow/ResetDisabledLodShadowStates/StartDisabledLodCatchup/StepDisabledLodCatchup/CensusLodGroup/CensusLodMember/OverlayMetrics and PcGeometryGate.IsPcLodGroup/HidesDetail/ApplyRetainedVisibility/EndUncertain/ReleaseRetainedForMutation/FailOpenRetained/Restore with the engine's real gate hooks; real two-level LODGroups with LODGroup.enabled asserted directly; setting off, partial/full hidden, forceRenderingOff and enabled=false members, ShadowsOnly-hidden member blocking, immediate re-enable on Restore/shadow reveal/RestoreAll/Dispose/retire/detach, external group enable relinquish (Restore/audit/RestoreAll) with no write-back, external member/proxy reveal audit, membership/inactive/destroyed audit, 128-per-frame disable budget across 257 groups, 32-visit round-robin audit with an independent 2-per-frame membership cursor, 5 s apply-time membership revalidation window, apply guards, PC static-cell exclusion, unregistered/non-mesh/unmanaged-shadow ineligibility, managed sibling proxy membership and visible-linked-detail veto, startup-seeded ownership, PC-gate-held (follower/retained) members completing groups with engine-owned members, group re-enable before every gate reveal/exit (follower reveal, end of follow, lifecycle release, fail-open, gate Restore), reveal during the dwell, gate-to-engine claim transfer, RestoreAll requeue of gate-held groups, unregistered gate-held member ineligibility, external re-enable audit, the engine/PC overlay split, resolution deferral while the shadow topology is prepared with catch-up afterwards, shadow-reset forgetting and re-resolution, gate-hide replay (hooks unbound / entry registered later), PC proxies as gate-held members and first-blocking-reason census classification. CPU-only: no rendering, GPU, PC discovery, native decode or in-game LOD/shadow verification.";
    System.IO.File.WriteAllText("@@OUT@@/disabled-lod-cpu.txt",result);return result;
}
finally
{
    try{foreach(var engine in engines)Call(engine,"RestoreAll");}
    finally{foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);EditorApplication.isPaused=true;}
}
