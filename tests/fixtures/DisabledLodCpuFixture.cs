// Editor bridge method body: production ownership/LODGroup-disable paths, real components, no rendering or GPU state.
// LODGroup.enabled is directly observable, so every transition below asserts the real component state, not only journals/counters.
if(EditorApplication.isPlaying||!EditorApplication.isPaused)throw new Exception("Disabled LOD fixture requires already-paused Edit mode.");
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags staticFlags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var et=assembly.GetType("FuckThisCulling.VisibilityEngine",true);var ht=assembly.GetType("FuckThisCulling.Plugin",true);var gt=assembly.GetType("FuckThisCulling.PcGeometryGate",true);
var entryType=et.GetNestedType("Entry",BindingFlags.NonPublic);var boxType=et.GetNestedType("Box",BindingFlags.NonPublic);var slotType=et.GetNestedType("Slot",BindingFlags.NonPublic);
var shadowStateType=et.GetNestedType("ShadowLodState",BindingFlags.NonPublic);var shadowGroupType=et.GetNestedType("ShadowGroupState",BindingFlags.NonPublic);
var deltaCacheType=assembly.GetType("FuckThisCulling.VisibilityDeltaCache",true);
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
    Set(host,"KeepShadows",Config(keep));Set(host,"PreservedShadowMinDiameter",Config(0f));Set(host,"debugSetting",Config(false));
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(host,n,Config(true));
    Set(host,"BoundsScale",Config(1.05f));Set(host,"BoundsPadding",Config(.75f));Set(host,"HideBudget",Config(256));Set(host,"DisabledCheckBudget",Config(32));
    Set(host,"DisableHiddenLodGroups",Config(enabled));
    Set(host,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode",true),"D"));
    var engine=Empty(et);Set(engine,"host",host);Set(engine,"pc",Activator.CreateInstance(gt,true));engines.Add(engine);
    foreach(string n in new[]{"entries","owned","desired","retry","waiting","levels","rendererIndex","ownerEntries","scanSeen","dynamicEntries","coverageAuditEntries","dirtyBounds","freeDynamicEntries","ownerQueue","queuedOwners","retiredOwners","activationDeadline","stableVisible","lodGroups","disabledLodQueue","disabledLodActive","disabledLodRenderers","disabledLodMembers","disabledLodShadowMembers"})
    {var field=et.GetField(n,flags)??throw new Exception("Missing engine field "+n);field.SetValue(engine,Activator.CreateInstance(field.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"mask",-1);Set(engine,"registryReady",true);Set(engine,"generation",1);Set(engine,"pendingHead",-1);Set(engine,"pendingTail",-1);
    Set(engine,"budgetFrame",-1);Set(engine,"coverageFrame",-1);Set(engine,"hideWarmupStartedAt",double.NaN);
    Set(engine,"boxes",Array.CreateInstance(boxType,capacity));Set(engine,"applyQueue",new int[capacity]);Set(engine,"slots",Array.CreateInstance(slotType,3));
    Set(engine,"deltaCache",Activator.CreateInstance(deltaCacheType,flags,null,new object[]{capacity},null));
    Set(engine,"disableLods",enabled);Set(engine,"disabledLodBudgetFrame",-1);
    Call(engine,"CaptureShadowPolicy");return engine;
}
int Register(object engine,MeshRenderer renderer)
{
    Call(engine,"AddCandidate",renderer,renderer.GetComponent<MeshFilter>(),renderer.sharedMaterials);
    return ((Dictionary<MeshRenderer,int>)Get(engine,"rendererIndex"))[renderer];
}
int[] RegisterAll(object engine,MeshRenderer[] members)=>members.Select(renderer=>Register(engine,renderer)).ToArray();
object Entry(object engine,int index)=>((System.Collections.IList)Get(engine,"entries"))[index];
void EnsureDictionary(object engine,string name){if(Get(engine,name)==null){var field=et.GetField(name,flags);field.SetValue(engine,Activator.CreateInstance(field.FieldType));}}
object LinkSiblingShadow(object engine,LODGroup group,MeshRenderer proxy,int[] indices,out object shadowState)
{
    // Inject only completed topology. Hide/Restore/SetShadowGroupSuppressed drive the production ownership,
    // linked visibility, drawGroups and proxy-write transitions below.
    foreach(string n in new[]{"shadowRendererGroups","siblingShadowProxies","siblingShadowGroups"})EnsureDictionary(engine,n);
    shadowState=Activator.CreateInstance(shadowStateType,true);
    Set(shadowState,"renderer",proxy);Set(shadowState,"sibling",true);Set(shadowState,"drawGroups",1);
    var shadows=Array.CreateInstance(shadowStateType,1);shadows.SetValue(shadowState,0);
    var shadowGroup=Activator.CreateInstance(shadowGroupType,true);
    Set(shadowGroup,"sibling",true);Set(shadowGroup,"parent",group.transform);Set(shadowGroup,"shadows",shadows);
    Set(shadowGroup,"linked",indices.Length);Set(shadowGroup,"visible",indices.Length);Set(shadowGroup,"preservedSizes",indices.Length);
    ((System.Collections.IDictionary)Get(engine,"siblingShadowProxies")).Add(proxy,shadowState);
    ((System.Collections.IDictionary)Get(engine,"siblingShadowGroups")).Add(group.transform,shadowGroup);
    foreach(int index in indices)
    {
        var entry=Entry(engine,index);var groups=(System.Collections.IList)Activator.CreateInstance(entryType.GetField("shadowGroups",flags).FieldType);
        groups.Add(shadowGroup);Set(entry,"shadowGroups",groups);Set(entry,"shadowPreservedSize",true);
        ((System.Collections.IDictionary)Get(engine,"shadowRendererGroups")).Add(Get(entry,"renderer"),groups);
    }
    Set(engine,"SiblingShadowGroups",1);Set(engine,"SiblingShadowProxies",1);return shadowGroup;
}
object State(object engine,LODGroup group)=>((System.Collections.IDictionary)Get(engine,"lodGroups"))[group];
bool Flag(object obj,string name)=>(bool)Get(obj,name);
int Count(object obj,string name)=>(int)Get(obj,name);
long Counter(object engine,string name)=>(long)Get(engine,name);
int Pending(object engine)=>((System.Collections.IList)Get(engine,"disabledLodQueue")).Count-Count(engine,"disabledLodQueueHead");
System.Collections.IList Active(object engine)=>(System.Collections.IList)Get(engine,"disabledLodActive");
bool Owned(object engine,int index)=>Flag(Entry(engine,index),"owned");
string Status(object engine)=>(string)et.GetProperty("DisabledLodStatus",flags).GetValue(engine);
void HideAll(object engine,int[] indices){foreach(int index in indices)Call(engine,"Hide",index);}
void NextFrame(object engine)
{
    // The Editor stays paused: invalidate only the production frame stamp, not Time or global state.
    Set(engine,"disabledLodBudgetFrame",Time.frameCount-1);
}
void Pump(object engine)=>Call(engine,"PumpSuppressionOnly",false);
void Apply(object engine)=>Call(engine,"ApplyDisabledLods");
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
    if(proxyUsesForce)((HashSet<Renderer>)Get(Get(engine,"pc"),"externalEnabledWriters")).Add(proxy);
    var shadowGroup=LinkSiblingShadow(engine,group,proxy,indices,out var shadowState);
    HideAll(engine,indices);var state=State(engine,group);NextFrame(engine);Apply(engine);
    Check(!group.enabled&&Flag(state,"disabled")&&Flag(shadowState,"suppressed"),name+" setup disables the fully hidden colour/shadow group");
    return (group,members,proxy,indices,shadowGroup,shadowState,state);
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
        Check(group.enabled&&((System.Collections.IDictionary)Get(engine,"lodGroups")).Count==0&&Pending(engine)==0&&Count(engine,"DisabledLodGroups")==0&&Count(engine,"LodGroupsTracked")==0&&Status(engine)=="","setting off never tracks, queues or disables a fully hidden group");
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
        var engine=Engine();var group=Group("enabled false members",out var members);var indices=RegisterAll(engine,members);var gate=Get(engine,"pc");
        var details=(HashSet<Renderer>)Get(gate,"details");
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
        var engine=Engine(keep:true);var group=Group("shadows only member",out var members);var indices=RegisterAll(engine,members);var keep=Get(Get(engine,"host"),"KeepShadows");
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
        var engine=Engine(capacity:64);var gate=Get(engine,"pc");var hold=Get(engine,"host");
        var groups=new List<LODGroup>();
        LODGroup Hidden(string name){var g=Group(name,out var m);HideAll(engine,RegisterAll(engine,m));groups.Add(g);return g;}
        var held=Hidden("guard hold");var debug=Hidden("guard debug");var frozen=Hidden("guard frozen");var invalid=Hidden("guard invalid");
        Set(engine,"holdNewOcclusion",true);NextFrame(engine);Apply(engine);Set(engine,"holdNewOcclusion",false);
        Check(groups.All(g=>g.enabled)&&Counter(engine,"DisabledLodApplies")==0,"holdNewOcclusion blocks new disables");
        var debugConfig=Get(hold,"debugSetting");Set(debugConfig,"_typedValue",true);NextFrame(engine);Apply(engine);Set(debugConfig,"_typedValue",false);
        Check(groups.All(g=>g.enabled)&&Counter(engine,"DisabledLodApplies")==0,"debug-visible mode blocks new disables");
        Set(engine,"<Frozen>k__BackingField",true);NextFrame(engine);Apply(engine);Set(engine,"<Frozen>k__BackingField",false);
        Check(groups.All(g=>g.enabled)&&Counter(engine,"DisabledLodApplies")==0,"Frozen blocks new disables");
        Set(engine,"invalid",true);NextFrame(engine);Apply(engine);Set(engine,"invalid",false);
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
        Check(Count(engine,"DisabledLodGroups")==perFrame&&Counter(engine,"DisabledLodApplies")==perFrame&&Pending(engine)==groupCount-perFrame&&Count(engine,"disabledLodAttempts")==perFrame,"first frame disables exactly the budget of 128 groups");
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
        Check(Count(engine,"disabledLodAuditCursor")==auditPerFrame&&Count(engine,"disabledLodMembershipCursor")==membershipPerFrame,"audit and membership cursors advance independently by 32 and 2 per audit");
        Audit(engine);
        Check(groups[groupCount-1].enabled&&Counter(engine,"DisabledLodAuditReleases")==1&&Counter(engine,"DisabledLodReleases")==1&&Count(engine,"DisabledLodGroups")==groupCount-1&&Active(engine).Count==groupCount-1,"the next audit resumes round-robin and releases the externally revealed group");
        Check(Count(engine,"disabledLodMembershipCursor")==membershipPerFrame*2,"the membership cursor keeps its own position across audits");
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
        var engine=Engine();var gate=Get(engine,"pc");var group=Group("PC cell group",out var members);var other=Group("not a PC group",out var otherMembers);
        ((System.Collections.IDictionary)Get(gate,"lodGroupOriginals")).Add(group,true);
        Check((bool)Call(gate,"IsPcLodGroup",group)&&!(bool)Call(gate,"IsPcLodGroup",other)&&!(bool)Call(gate,"IsPcLodGroup",(LODGroup)null),"gate reports exactly its captured PC static-cell groups");
        HideAll(engine,RegisterAll(engine,members));HideAll(engine,RegisterAll(engine,otherMembers));var state=State(engine,group);Pump(engine);
        Check(group.enabled&&!Flag(state,"disabled")&&Flag(state,"ineligible")&&Counter(engine,"DisabledLodApplies")==1,"a PC static-cell group is never disabled while an ordinary neighbour group is");
        Check(!other.enabled&&Count(engine,"DisabledLodGroups")==1&&Count(engine,"LodGroupsIneligible")==1&&Count(engine,"LodGroupsTracked")==2,"only the non-PC group is active; the PC group is ineligible");
        Call(engine,"RestoreAll");Check(group.enabled&&other.enabled&&((System.Collections.IDictionary)Get(gate,"lodGroupOriginals")).Contains(group)&&members.Concat(otherMembers).All(r=>!r.forceRenderingOff),"RestoreAll leaves PC ownership data untouched and restores everything");
    }
    {
        var engine=Engine();var group=Group("direct detach",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);Apply(engine);var state=State(engine,group);
        Check(Flag(state,"disabled")&&!group.enabled,"detach setup disables the group");
        Call(engine,"DetachDisabledLod",Entry(engine,indices[0]));
        Check(group.enabled&&!Flag(state,"disabled")&&Flag(state,"ineligible")&&Count(engine,"LodGroupsIneligible")==1&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodReleases")==1,"DetachDisabledLod immediately re-enables and invalidates the group");
        Check(Get(Entry(engine,indices[0]),"lodGroup")==null&&!Flag(Entry(engine,indices[0]),"lodResolved"),"DetachDisabledLod clears the entry's group link and resolution");
    }
    {
        var engine=Engine();var group=Group("actual retirement",out var members);var indices=RegisterAll(engine,members);HideAll(engine,indices);Apply(engine);var state=State(engine,group);var retired=Entry(engine,indices[0]);
        Check(Flag(state,"disabled")&&!group.enabled,"retirement setup disables the group");
        Call(engine,"RetireEntry",indices[0]);
        Check(Flag(retired,"retired")&&!Flag(retired,"owned")&&Get(retired,"lodGroup")==null&&!members[0].forceRenderingOff&&!((System.Collections.IDictionary)Get(engine,"rendererIndex")).Contains(members[0]),"actual RetireEntry restores and detaches the member and removes its registry identity");
        Check(group.enabled&&!Flag(state,"disabled")&&Flag(state,"ineligible")&&Count(engine,"LodGroupsIneligible")==1&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodReleases")==1,"retirement re-enables the group before detach invalidates it");
    }
    {
        var engine=Engine();var group=Group("startup seeded",out var members);var gate=Get(engine,"pc");var startupHidden=(HashSet<Renderer>)Get(gate,"startupHidden");var indices=new int[members.Length];
        // AddCandidate computes a dynamic entry's box before startupCandidate exists, so an inherited-disabled renderer gets valid=0 and the
        // seed would silently return. ShadowPolicyCpuFixture builds a valid box directly for the same reason.
        var boxes=(Array)Get(engine,"boxes");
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
        Check(Flag(engine,"disposed")&&group.enabled&&!Flag(state,"disabled")&&Count(engine,"DisabledLodGroups")==0&&Counter(engine,"DisabledLodReleases")==1&&members.All(r=>!r.forceRenderingOff),"actual Dispose re-enables disabled groups and restores members with no GPU resources");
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
        Check(mixed.group.enabled&&!Flag(mixed.state,"disabled")&&Flag(mixed.state,"ineligible")&&Count(engine,"LodGroupsIneligible")==1&&Get(mixed.shadowState,"lodGroup")==null&&Counter(engine,"DisabledLodReleases")==1&&Count(engine,"DisabledLodGroups")==0,"ResetDisabledLodShadowStates re-enables and invalidates every group with shadow members and clears back-links");
        Call(engine,"RestoreAll");Check(mixed.group.enabled&&mixed.proxy.enabled&&mixed.members.All(r=>!r.forceRenderingOff)&&Counter(engine,"DisabledLodReleases")==1,"RestoreAll after a shadow reset restores proxy and colours without another release");
    }
    Check(EditorApplication.isPaused&&!EditorApplication.isPlaying,"Editor remains in paused Edit mode");
    var result="DISABLED_LOD_CPU_PASS checks="+checks+"; production Hide/Restore/PumpSuppressionOnly/ApplyDisabledLods/AuditDisabledLods/RestoreAll/Dispose/DetachDisabledLod/RetireEntry/SeedStartupVisibility/ShadowOwnershipChanged/SetShadowGroupSuppressed/RequeueDisabledLods/InvalidateDisabledLodShadow/ResetDisabledLodShadowStates and PcGeometryGate.IsPcLodGroup; real two-level LODGroups with LODGroup.enabled asserted directly; setting off, partial/full hidden, forceRenderingOff and enabled=false members, ShadowsOnly-hidden member blocking, immediate re-enable on Restore/shadow reveal/RestoreAll/Dispose/retire/detach, external group enable relinquish (Restore/audit/RestoreAll) with no write-back, external member/proxy reveal audit, membership/inactive/destroyed audit, 128-per-frame disable budget across 257 groups, 32-visit round-robin audit with an independent 2-per-frame membership cursor, 5 s apply-time membership revalidation window, apply guards, PC static-cell exclusion, unregistered/non-mesh/unmanaged-shadow ineligibility, managed sibling proxy membership and visible-linked-detail veto, startup-seeded ownership. CPU-only: no rendering, GPU, PC discovery or in-game LOD/shadow verification.";
    System.IO.File.WriteAllText("@@OUT@@/disabled-lod-cpu.txt",result);return result;
}
finally
{
    try{foreach(var engine in engines)Call(engine,"RestoreAll");}
    finally{foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);EditorApplication.isPaused=true;}
}
