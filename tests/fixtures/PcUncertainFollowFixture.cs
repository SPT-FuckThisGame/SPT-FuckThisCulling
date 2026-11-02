// Already-paused Edit-mode bridge fixture. Real VisibilityEngine.ConsumeRetained over synthetic one-lane and multi-lane packets and a real
// PcGeometryGate follower index over synthetic bake groups. No native decode, interception, scene step, camera render, jobs or GPU work.
if(EditorApplication.isPlaying||!EditorApplication.isPaused)throw new Exception("Uncertain-follow fixture requires already-paused Edit mode.");
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.FlattenHierarchy;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var gt=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);var et=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var ht=assembly.GetType("FuckThisCulling.Plugin",true);
var snapshotType=gt.GetNestedType("Snapshot",BindingFlags.NonPublic);var flagsType=gt.GetNestedType("Flags",BindingFlags.NonPublic);
var slotType=et.GetNestedType("Slot",BindingFlags.NonPublic);var boxType=et.GetNestedType("Box",BindingFlags.NonPublic);
FieldInfo Field(Type t,string n,BindingFlags f)=>t.GetField(n,f)??throw new Exception("Missing follow fixture field "+t.FullName+"."+n);
object Get(object o,string n)=>Field(o.GetType(),n,flags).GetValue(o);
void Set(object o,string n,object value)=>Field(o.GetType(),n,flags).SetValue(o,value);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
object Call(object o,string n,params object[] args)
{
    var matches=o.GetType().GetMethods(flags).Where(m=>m.Name==n&&m.GetParameters().Length==args.Length).ToArray();
    if(matches.Length!=1)throw new Exception("Ambiguous/missing follow fixture method "+o.GetType().FullName+"."+n);
    try{return matches[0].Invoke(o,args);}catch(TargetInvocationException e){throw new Exception("Follow fixture call "+n,e.InnerException??e);}
}
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Uncertain-follow fixture: "+why);}
var generic=AppDomain.CurrentDomain.GetAssemblies().Select(x=>x.GetType("BepInEx.Configuration.ConfigEntry`1")).First(x=>x!=null);
object Config<T>(T value){var c=Empty(generic.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
var layout=Activator.CreateInstance(gt.GetNestedType("Layout",BindingFlags.NonPublic),true);
var samplerType=((FieldInfo)Get(layout,"RecomputeJob")).DeclaringType;
var switcherType=((FieldInfo)Get(layout,"SwitcherRenderers")).DeclaringType;
var native=samplerType.Assembly;var ownerType=native.GetType("Koenigz.PerfectCulling.EFT.PerfectCullingCrossSceneGroup",true);
var bakeType=Field(ownerType,"bakeGroups",flags).FieldType.GetElementType();
var gridType=((FieldInfo)Get(layout,"DynamicJob")).DeclaringType;
var pt=assembly.GetType("FuckThisCulling.PerfectCulling.PcDynamicGridPassthrough",true);
var decodedGroups=(System.Collections.IDictionary)Field(pt,"DecodedGroups",statics).GetValue(null);
var savedDecodedGroups=new List<System.Collections.DictionaryEntry>();
foreach(System.Collections.DictionaryEntry item in decodedGroups)savedDecodedGroups.Add(item);
var savedStatics=new Dictionary<FieldInfo,object>();
foreach(string n in new[]{"_observerEpoch","_decodedEpoch","_decodedCell","_decodeGeneration","_decodedPosition","_observerError"})
{var f=Field(pt,n,statics);savedStatics.Add(f,f.GetValue(null));}
foreach(var f in new[]{Field(gridType,"list_0",statics),Field(samplerType,"_cullingCellId",statics)})savedStatics.Add(f,f.GetValue(null));
var samplerSingleton=samplerType.GetProperty("Instance",statics);var originalSampler=samplerSingleton.GetValue(null,null);
var worker=Field(samplerType,"disableWorkThread",statics);var allow=switcherType.GetProperty("AllowRuntimeUpdate",statics);
bool originalWorker=(bool)worker.GetValue(null),originalAllow=(bool)allow.GetValue(null,null);
var objects=new List<GameObject>();var gates=new List<object>();var engines=new List<object>();
MeshRenderer Cube(string name)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name="HiZ follow fixture "+name;objects.Add(go);return go.GetComponent<MeshRenderer>();
}
GameObject Node(string name)
{
    var go=new GameObject("HiZ follow fixture "+name);go.SetActive(false);objects.Add(go);return go;
}
Array Typed(Type t,params object[] values)
{
    var array=Array.CreateInstance(t,values.Length);for(int i=0;i<values.Length;i++)array.SetValue(values[i],i);return array;
}
object Bake(bool visible,params Renderer[] renderers)
{
    var group=Activator.CreateInstance(bakeType,true);Set(group,"renderers",renderers);Call(group,"Init");Set(group,"updateCounter",visible?17:16);return group;
}
object Owner(params object[] groups)
{
    var owner=(Behaviour)Node("never-active bake owner").AddComponent(ownerType);owner.enabled=false;
    Set(owner,"AllowAdaptiveGridMapping",false);Set(owner,"bakeGroups",Typed(ownerType.GetField("bakeGroups",flags).FieldType.GetElementType(),groups));
    ((FieldInfo)Get(layout,"GroupCounter")).SetValue(owner,17);
    ((FieldInfo)Get(layout,"VisibilityLock")).SetValue(owner,new object());return owner;
}
Camera ReadyCamera(object gate)
{
    var camera=Node("synthetic ready observer").AddComponent<Camera>();camera.transform.position=new Vector3(11,13,17);
    Set(gate,"_decodeCamera",camera);
    Ready(camera.transform.position,123L);return camera;
}
void Ready(Vector3 position,long generation)
{
    Field(pt,"_observerEpoch",statics).SetValue(null,991);Field(pt,"_decodedEpoch",statics).SetValue(null,991);
    Field(pt,"_decodedCell",statics).SetValue(null,37);Field(samplerType,"_cullingCellId",statics).SetValue(null,37);
    Field(pt,"_decodeGeneration",statics).SetValue(null,generation);Field(pt,"_decodedPosition",statics).SetValue(null,position);
    Field(pt,"_observerError",statics).SetValue(null,null);
}
void Generation(long generation)=>Field(pt,"_decodeGeneration",statics).SetValue(null,generation);
void LoseReadiness()=>Field(pt,"_decodedEpoch",statics).SetValue(null,990);
void RegainReadiness(long generation){Field(pt,"_decodedEpoch",statics).SetValue(null,991);Generation(generation);}
System.Collections.IDictionary Followed(object gate)=>(System.Collections.IDictionary)Get(gate,"_retainedDetails");
System.Collections.IDictionary History(object gate)=>(System.Collections.IDictionary)Get(gate,"_retainedHistory");
void Flags(Renderer r,bool enabled,bool forced,string why)=>Check(r.enabled==enabled&&r.forceRenderingOff==forced,why+" (enabled="+r.enabled+" forced="+r.forceRenderingOff+")");
int token=0;
object EngineFor(object gate,bool keepShadows)
{
    var h=Empty(ht);Set(h,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode"),"D"));
    Set(h,"_debugSetting",Config(false));Set(h,"<Directory>k__BackingField","@@OUT@@/uncertain-follow-fixture");
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(h,n,Config(true));
    Set(h,"KeepShadows",Config(keepShadows));Set(h,"CoverJitterCycle",Config(false));Set(h,"StableQueries",Config(1));Set(h,"BoundsScale",Config(1.05f));Set(h,"BoundsPadding",Config(.75f));Set(h,"HideBudget",Config(256));Set(h,"MaxExternalStatusChecksPerFrame",Config(32));
    var engine=Empty(et);engines.Add(engine);Set(engine,"_host",h);Set(engine,"_pc",gate);Set(engine,"_mask",-1);Set(engine,"_registryReady",true);Set(engine,"_generation",1);Set(engine,"_pendingHead",-1);Set(engine,"_pendingTail",-1);Set(engine,"_budgetFrame",-1);Set(engine,"_coverageFrame",-1);
    foreach(string n in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline"}){var f=et.GetField(n,flags);f.SetValue(engine,Activator.CreateInstance(f.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"_heldBits",new uint[1]);Set(engine,"_heldDirtyMin",int.MaxValue);Set(engine,"_heldDirtyMax",-1);
    Set(engine,"_boxes",Array.CreateInstance(boxType,8));Set(engine,"_applyQueue",new int[8]);Set(engine,"_slots",Array.CreateInstance(slotType,3));Set(engine,"_deltaCache",Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),flags,null,new object[]{8},null));
    return engine;
}
// One PC detail in one bake group, registered as a static, valid Hi-Z entry whose lane is a follow lane.
(object Gate,object Engine,object Entry,object Group,object Owner,MeshRenderer Renderer,List<string> Logs) Build(string name,bool groupVisible,bool keepShadows=false,bool baselineHidden=false,int secondGroup=-1)
{
    var rig=(Gate:(object)null,Engine:(object)null,Entry:(object)null,Group:(object)null,Owner:(object)null,Renderer:(MeshRenderer)null,Logs:new List<string>());var r=Cube(name);rig.Renderer=r;
    var gate=Activator.CreateInstance(gt,true);gates.Add(gate);rig.Gate=gate;
    var saved=Activator.CreateInstance(snapshotType,true);Set(saved,"WorkerDisabled",originalWorker);Set(saved,"SwitchersAllowed",originalAllow);
    Set(gate,"_snapshot",saved);Set(gate,"_useDesiredSeed",true);Set(gate,"_preparedLayout",layout);
    Set(gate,"_preparedGeneration",gt.GetProperty("TopologyGeneration",statics).GetValue(null,null));
    Set(gate,"RetainedLog",(Action<string>)(text=>rig.Logs.Add(text)));
    var baseline=Activator.CreateInstance(flagsType);Set(baseline,"Enabled",!baselineHidden);Set(baseline,"Forced",baselineHidden);
    ((System.Collections.IDictionary)Get(saved,"Renderers")).Add(r,baseline);
    ((HashSet<Renderer>)Get(gate,"_details")).Add(r);((HashSet<Renderer>)Get(gate,"Owned")).Add(r);
    rig.Group=Bake(groupVisible,r);rig.Owner=secondGroup<0?Owner(rig.Group):Owner(rig.Group,Bake(secondGroup==1,r));
    Set(gate,"_preparedComponents",Typed(ownerType,rig.Owner));Set(gate,"_preparedSwitchers",Array.CreateInstance(switcherType,0));
    Set(gate,"FollowRequested",true);Call(gate,"PrepareRetainedSources");
    Check(Followed(gate).Count==0&&((System.Collections.IDictionary)Get(gate,"_followHeads")).Contains(r),"follower index is built without any startup retention");
    ReadyCamera(gate);
    var engine=EngineFor(gate,keepShadows);rig.Engine=engine;
    Call(engine,"AddCandidate",r,r.GetComponent<MeshFilter>(),r.sharedMaterials);
    rig.Entry=((System.Collections.IList)Get(engine,"_entries"))[0];
    // PC map geometry is registered statically; the isolated engine registers late slots as dynamic.
    Set(rig.Entry,"dynamic",false);((System.Collections.IList)Get(engine,"_dynamicEntries")).Clear();
    Call(engine,"EnsureClassificationCache");
    Check((bool)Get(rig.Entry,"pc")&&(bool)Get(rig.Entry,"pcFollow"),"CanDisable PC detail is a follow lane");
    r.enabled=true;r.forceRenderingOff=false;
    return rig;
}
void Packet((object Gate,object Engine,object Entry,object Group,object Owner,MeshRenderer Renderer,List<string> Logs) rig,byte state)
{
    var s=Activator.CreateInstance(slotType,true);Set(s,"token",++token);Set(s,"data",new uint[]{0,0,0,0,state,0});Set(s,"queryProjection",Matrix4x4.identity);
    Call(rig.Engine,"SnapshotCoverage",s);Set(rig.Engine,"_retained",s);Set(rig.Engine,"_budgetFrame",-1);Call(rig.Engine,"ConsumeRetained","");
}
bool Owned((object Gate,object Engine,object Entry,object Group,object Owner,MeshRenderer Renderer,List<string> Logs) rig)=>(bool)Get(rig.Entry,"owned");
// Several PC details of one bake group registered as static, valid Hi-Z entries whose lanes are follow lanes (engine capacity 8 lanes).
(object Gate,object Engine,List<MeshRenderer> Renderers) BuildMany(string name,int count,bool groupVisible)
{
    var gate=Activator.CreateInstance(gt,true);gates.Add(gate);
    var saved=Activator.CreateInstance(snapshotType,true);Set(saved,"WorkerDisabled",originalWorker);Set(saved,"SwitchersAllowed",originalAllow);
    Set(gate,"_snapshot",saved);Set(gate,"_useDesiredSeed",true);Set(gate,"_preparedLayout",layout);
    Set(gate,"_preparedGeneration",gt.GetProperty("TopologyGeneration",statics).GetValue(null,null));
    var renderers=new List<MeshRenderer>();
    for(int i=0;i<count;i++)
    {
        var r=Cube(name+" "+i);r.transform.position=new Vector3(i*3f,0f,0f);renderers.Add(r);
        var baseline=Activator.CreateInstance(flagsType);Set(baseline,"Enabled",true);Set(baseline,"Forced",false);
        ((System.Collections.IDictionary)Get(saved,"Renderers")).Add(r,baseline);
        ((HashSet<Renderer>)Get(gate,"_details")).Add(r);((HashSet<Renderer>)Get(gate,"Owned")).Add(r);
    }
    var group=Bake(groupVisible,renderers.Select(x=>(Renderer)x).ToArray());
    Set(gate,"_preparedComponents",Typed(ownerType,Owner(group)));Set(gate,"_preparedSwitchers",Array.CreateInstance(switcherType,0));
    Set(gate,"FollowRequested",true);Call(gate,"PrepareRetainedSources");
    Check(Followed(gate).Count==0&&((System.Collections.IDictionary)Get(gate,"_followHeads")).Count==count,"follower index covers every eligible detail");
    ReadyCamera(gate);
    var engine=EngineFor(gate,false);
    foreach(var r in renderers)Call(engine,"AddCandidate",r,r.GetComponent<MeshFilter>(),r.sharedMaterials);
    var entries=(System.Collections.IList)Get(engine,"_entries");
    Check(entries.Count==count,"every detail is registered as an engine entry");
    foreach(var entry in entries)Set(entry,"dynamic",false);
    ((System.Collections.IList)Get(engine,"_dynamicEntries")).Clear();
    Call(engine,"EnsureClassificationCache");
    foreach(var entry in entries)Check((bool)Get(entry,"pc")&&(bool)Get(entry,"pcFollow"),"every CanDisable PC detail is a follow lane");
    foreach(var r in renderers){r.enabled=true;r.forceRenderingOff=false;}
    return (gate,engine,renderers);
}
// One packet carrying the raw Hi-Z state (0 visible, 1 occluded, 2 uncertain, 3 outside) of each lane.
void PacketLanes(object engine,params byte[] states)
{
    var data=new uint[6];for(int i=0;i<states.Length;i++)data[4+i/4]|=(uint)states[i]<<((i&3)*8);
    var s=Activator.CreateInstance(slotType,true);Set(s,"token",++token);Set(s,"data",data);Set(s,"queryProjection",Matrix4x4.identity);
    Call(engine,"SnapshotCoverage",s);Set(engine,"_retained",s);Set(engine,"_budgetFrame",-1);Call(engine,"ConsumeRetained","");
}
try
{
    Field(gridType,"list_0",statics).SetValue(null,Activator.CreateInstance(Field(gridType,"list_0",statics).FieldType));
    samplerSingleton.SetValue(null,null,null);
    // Cache lane: only unowned uncertain/outside lanes add transitions, ordinary actions stay untouched.
    {
        var cache=Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),flags,null,new object[]{1},null);
        Call(cache,"Configure",0,(byte)0,true);Call(cache,"EnableActionFiltering");Call(cache,"SetFollow",0,true);
        int Changes(byte state){Call(cache,"Update",new uint[]{0,0,0,0,state},4);return (int)cache.GetType().GetProperty("ChangedCount",flags).GetValue(cache);}
        Check(Changes(0)==1,"first observation reports an eligible follow lane");
        Check(Changes(0)==0,"stationary visible follow lane is silent");
        Check(Changes(2)==1&&((byte[])Get(cache,"CurrentStates"))[0]==2,"visible to uncertain is a follow transition");
        Check(Changes(3)==0,"uncertain to outside stays one follow state");
        Check(Changes(0)==1,"outside to visible ends the follow state");
        Check(Changes(1)==1&&((byte[])Get(cache,"CurrentStates"))[0]==1,"occluded keeps its ordinary action transition");
        Check(Changes(2)==1,"occluded to uncertain reports the action ending and follow start");
        Call(cache,"SetOwned",0,true);Check(Changes(2)==1,"ownership change revisits an uncertain follow lane");
        Call(cache,"SetOwned",0,false);Check(Changes(2)==1,"restore revisits the unowned uncertain lane");
        Call(cache,"SetFollow",0,false);Check(Changes(2)==1&&Changes(2)==0,"clearing the follow flag revisits once");
        var plain=Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),flags,null,new object[]{1},null);
        Call(plain,"Configure",0,(byte)0,true);Call(plain,"EnableActionFiltering");Call(plain,"Update",new uint[]{0,0,0,0,0},4);
        Call(plain,"Update",new uint[]{0,0,0,0,2},4);Check((int)plain.GetType().GetProperty("ChangedCount",flags).GetValue(plain)==0,"non-follow lanes keep silent uncertain transitions");
    }
    // Uncertain + PC desired hidden: hidden through the paced follower while ready; PC desired visible keeps/reveals it.
    {
        var rig=Build("hidden group",false);var gate=rig.Gate;var r=rig.Renderer;
        Call(gate,"UpdateRetainedDetails",1d);Flags(r,true,false,"nothing is followed before Hi-Z reports uncertainty");
        Packet(rig,2);Flags(r,true,false,"uncertain classification itself never writes renderer flags");
        Call(gate,"UpdateRetainedDetails",2d);
        Check(Followed(gate).Contains(r)&&(bool)Get(Followed(gate)[r],"Follower"),"uncertain unowned PC detail enters follower ownership");
        Flags(r,false,false,"uncertain PC detail hidden by its bake group's completed desired decode is hidden with enabled=false");
        Check(!Owned(rig)&&((string)gt.GetProperty("Status",flags).GetValue(gate,null)).Contains("uncertain follow=armed"),"follower hide is not engine ownership and is reported in gate status");
        Call(gate,"UpdateRetainedDetails",3d);Flags(r,false,false,"unchanged generation leaves the hide alone (no native rewrite)");
        long rehides=(long)Get(gate,"_retainedRehides");
        Generation(124L);Call(gate,"UpdateRetainedDetails",4d);Check((long)Get(gate,"_retainedRehides")==rehides,"new generation with the same decision performs no native write");
        Set(rig.Group,"updateCounter",17);Generation(125L);Call(gate,"UpdateRetainedDetails",5d);
        Flags(r,true,false,"uncertain + live desired visible reveals through the follower");
        Set(rig.Group,"updateCounter",16);Generation(126L);Call(gate,"UpdateRetainedDetails",6d);
        Flags(r,false,false,"a later hidden group decision hides the still-uncertain detail again");
        // Visible always wins, immediately, without waiting for a follower pass.
        Packet(rig,0);Flags(r,true,false,"Hi-Z visible reveals immediately regardless of PC desired visibility");
        Check(!Followed(gate).Contains(r),"visible ends the follow");
        Generation(127L);Call(gate,"UpdateRetainedDetails",7d);Flags(r,true,false,"ended follow is not re-hidden by the follower pass");
        Call(gate,"Restore");Flags(r,true,false,"gate exit restores the exact baseline");
    }
    {
        var rig=Build("visible group",true);var gate=rig.Gate;var r=rig.Renderer;
        Call(gate,"UpdateRetainedDetails",1d);Packet(rig,3);Call(gate,"UpdateRetainedDetails",2d);
        Check(Followed(gate).Contains(r),"outside-frustum unowned PC detail is followed too");
        Flags(r,true,false,"outside + desired visible stays drawn");
        Packet(rig,2);Flags(r,true,false,"outside to uncertain keeps the same follow");
        Call(gate,"Restore");Flags(r,true,false,"visible follower restores baseline");
    }
    // Readiness lost: reveal immediately, stay drawn while not ready, resume when completed matching decode is ready again.
    {
        var rig=Build("readiness",false);var gate=rig.Gate;var r=rig.Renderer;
        Call(gate,"UpdateRetainedDetails",1d);Packet(rig,2);Call(gate,"UpdateRetainedDetails",2d);Flags(r,false,false,"setup: follower hides while ready");
        LoseReadiness();Call(gate,"UpdateRetainedDetails",3d);
        Flags(r,true,false,"readiness loss reveals followed details immediately (no grace)");
        Check(Followed(gate).Count==0&&!(bool)Get(gate,"_followArmed")&&!(bool)Get(gate,"_retainedStopped"),"readiness loss disarms followers without stopping retention");
        Check(rig.Logs.Exists(t=>t.Contains("uncertain-detail follow released 1 details")),"immediate release is logged");
        Packet(rig,0);Packet(rig,2);Call(gate,"UpdateRetainedDetails",4d);
        Flags(r,true,false,"uncertain while not ready fails open and is not hidden");
        RegainReadiness(124L);Call(gate,"UpdateRetainedDetails",9d);
        Flags(r,false,false,"completed matching decode resumes the follow and re-hides per desired visibility");
        Check(Followed(gate).Contains(r)&&rig.Logs.Exists(t=>t.Contains("uncertain-detail follow resumed")),"resumption is logged");
        Call(gate,"Restore");Flags(r,true,false,"restore after resume returns the exact baseline");
    }
    // Followers use PC's own cell rule: leaving the decoded cell's bounds with the published cell id unchanged keeps the follow; a changed id releases immediately.
    {
        var rig=Build("outside cell bounds",false);var gate=rig.Gate;var r=rig.Renderer;
        Call(gate,"UpdateRetainedDetails",1d);Packet(rig,2);Call(gate,"UpdateRetainedDetails",2d);Flags(r,false,false,"setup: follower hides while ready");
        ((Camera)Get(gate,"_decodeCamera")).transform.position+=new Vector3(500f,0f,500f);Generation(124L);Call(gate,"UpdateRetainedDetails",3d);
        Flags(r,false,false,"camera outside the decoded cell with an unchanged published cell id keeps the follower hide");
        Check(Followed(gate).Contains(r)&&(bool)Get(gate,"_followArmed")&&!rig.Logs.Exists(t=>t.Contains("uncertain-detail follow released")),"outside-bounds movement never releases followers");
        Field(samplerType,"_cullingCellId",statics).SetValue(null,38);Call(gate,"UpdateRetainedDetails",4d);
        Flags(r,true,false,"a changed published cell id reveals followed details immediately");
        Check(Followed(gate).Count==0&&!(bool)Get(gate,"_followArmed")&&rig.Logs.Exists(t=>t.Contains("uncertain-detail follow released 1 details")),"cell change disarms followers and logs the release");
        Call(gate,"Restore");Flags(r,true,false,"cell-change exit restores the exact baseline");
    }
    // Undecoded owner group: that detail alone fails open, the pass continues, readiness is untouched.
    {
        var rig=Build("unresolved",false);var gate=rig.Gate;var r=rig.Renderer;
        Set(rig.Owner,"AllowAdaptiveGridMapping",true);decodedGroups[rig.Owner]=16;
        Call(gate,"UpdateRetainedDetails",1d);Packet(rig,2);Call(gate,"UpdateRetainedDetails",2d);
        Flags(r,true,false,"undecodable group never hides a followed detail");
        Check((long)Get(gate,"_followUnresolved")>0&&Get(gate,"_retainedFailure")==null&&!(bool)Get(gate,"_retainedStopped"),"unresolved follower is fail-open per renderer, not a retention failure");
        decodedGroups[rig.Owner]=17;Generation(124L);Call(gate,"UpdateRetainedDetails",3d);
        Flags(r,false,false,"decoded group decision applies on the next completed generation");
        Call(gate,"Restore");decodedGroups.Remove(rig.Owner);Flags(r,true,false,"unresolved cycle restores baseline");
    }
    // Occluded: a follower-hidden detail becomes an engine-owned hold (no reveal, no rehide); a drawn one takes the ordinary path.
    {
        var rig=Build("occluded hidden",false);var gate=rig.Gate;var r=rig.Renderer;
        Call(gate,"UpdateRetainedDetails",1d);Packet(rig,2);Call(gate,"UpdateRetainedDetails",2d);Flags(r,false,false,"setup: follower hides");
        Packet(rig,1);
        Check(Owned(rig)&&!r.enabled&&!Followed(gate).Contains(r),"occluded adopts the follower hide as engine ownership without reveal");
        Check(!(bool)Get(gate,"ClaimFollowers"),"claim permission is scoped to the explicit occluded transition");
        Generation(124L);Call(gate,"UpdateRetainedDetails",3d);Flags(r,false,false,"follower no longer touches the engine-owned hide");
        Packet(rig,0);Check(!Owned(rig),"visible releases the adopted hide through the ordinary engine path");Flags(r,true,false,"engine restore reveals");
        Call(rig.Engine,"RestoreAll");Call(gate,"Restore");Flags(r,true,false,"exit restores baseline after claim and restore");
    }
    {
        var rig=Build("occluded drawn",true);var gate=rig.Gate;var r=rig.Renderer;
        Call(gate,"UpdateRetainedDetails",1d);Packet(rig,2);Call(gate,"UpdateRetainedDetails",2d);Check(Followed(gate).Contains(r),"setup: drawn follower");
        Packet(rig,1);
        // StableQueries=1 lets the ordinary engine path confirm and hide in the same consume, so only the follow state is asserted.
        Check(!Followed(gate).Contains(r)&&(bool)Get(History(gate)[r],"Transferred")&&!(bool)Get(History(gate)[r],"Uncertain"),"occluded ends the follow of a drawn detail without any follower write");
        Call(rig.Engine,"RestoreAll");Call(gate,"Restore");Flags(r,true,false,"drawn occluded detail restores baseline after the ordinary engine path");
    }
    // Exact original baselines: a baseline-hidden PC detail restored to its original applied-hidden flags.
    {
        var rig=Build("baseline hidden",false,false,true);var gate=rig.Gate;var r=rig.Renderer;
        Call(gate,"UpdateRetainedDetails",1d);Packet(rig,2);Call(gate,"UpdateRetainedDetails",2d);Flags(r,false,false,"setup: follower hides a revealed baseline-hidden detail");
        Call(gate,"Restore");Flags(r,false,true,"exit restores the exact applied-hidden baseline flags");
    }
    // Lifecycle/ownership: mutation release is permanent; external writes are relinquished, never overwritten.
    {
        var rig=Build("lifecycle",false);var gate=rig.Gate;var r=rig.Renderer;
        Call(gate,"UpdateRetainedDetails",1d);Packet(rig,2);Call(gate,"UpdateRetainedDetails",2d);Flags(r,false,false,"setup: follower hides");
        Call(gate,"ReleaseRetainedForMutation",r);Flags(r,true,false,"owner mutation reveals a follower-hidden detail immediately");
        Packet(rig,0);Packet(rig,2);Generation(124L);Call(gate,"UpdateRetainedDetails",3d);
        Flags(r,true,false,"a lifecycle-released detail is never followed again");Check(Followed(gate).Count==0,"released detail stays out of the follower set");
        Call(gate,"Restore");Flags(r,true,false,"mutation-released detail leaves the new native owner's state");
    }
    {
        var rig=Build("external write",false);var gate=rig.Gate;var r=rig.Renderer;
        Call(gate,"UpdateRetainedDetails",1d);Packet(rig,2);Call(gate,"UpdateRetainedDetails",2d);Flags(r,false,false,"setup: follower hides");
        r.enabled=true;Generation(124L);Call(gate,"UpdateRetainedDetails",3d);
        Flags(r,true,false,"an externally re-enabled detail is relinquished, not hidden again");Check(!Followed(gate).Contains(r),"external write ends follower ownership");
        Call(gate,"Restore");Flags(r,true,false,"relinquished detail is not overwritten on exit");
    }
    // PreserveShadows keeps casters of hidden objects: enabled=false would drop them, so those entries are not followed.
    {
        var rig=Build("preserve shadows",false,true);var gate=rig.Gate;var r=rig.Renderer;
        Check((bool)Get(rig.Entry,"pcFollow"),"setup: follow lane exists even with PreserveShadows");
        Call(gate,"UpdateRetainedDetails",1d);Packet(rig,2);Call(gate,"UpdateRetainedDetails",2d);
        Flags(r,true,false,"PreserveShadows entries stay drawn");Check(Followed(gate).Count==0&&History(gate).Count==0,"PreserveShadows entries create no follower provenance");
        Call(gate,"Restore");
    }
    // Hard failure still stops everything, including followers.
    {
        var rig=Build("camera loss",false);var gate=rig.Gate;var r=rig.Renderer;
        Call(gate,"UpdateRetainedDetails",1d);Packet(rig,2);Call(gate,"UpdateRetainedDetails",2d);Flags(r,false,false,"setup: follower hides");
        Set(gate,"_decodeCamera",null);Call(gate,"UpdateRetainedDetails",3d);
        Flags(r,true,false,"gameplay camera loss releases followers");Check((bool)Get(gate,"_retainedStopped")&&Followed(gate).Count==0,"camera loss stops followers permanently");
        Packet(rig,0);Packet(rig,2);Call(gate,"UpdateRetainedDetails",4d);Flags(r,true,false,"stopped gate never follows again");
        Call(gate,"Restore");Flags(r,true,false,"camera-loss exit restores baseline");
    }
    // Same AND-visibility rule as retained details: hidden while ANY bake group hides it, revealed only when all are visible.
    {
        var rig=Build("two groups hidden+visible",false,false,false,1);var gate=rig.Gate;var r=rig.Renderer;
        Call(gate,"UpdateRetainedDetails",1d);Packet(rig,2);Call(gate,"UpdateRetainedDetails",2d);
        Check(((System.Collections.IList)Get(Followed(gate)[r],"Sources")).Count==2,"both bake memberships are cached for the follower");
        Flags(r,false,false,"one hidden group hides the detail even though the other group is visible");
        Set(rig.Group,"updateCounter",17);Generation(124L);Call(gate,"UpdateRetainedDetails",3d);
        Flags(r,true,false,"all groups visible reveals the follower");
        Call(gate,"Restore");Flags(r,true,false,"two-group follower restores baseline");
    }
    {
        var rig=Build("two groups visible+visible",true,false,false,1);var gate=rig.Gate;var r=rig.Renderer;
        Call(gate,"UpdateRetainedDetails",1d);Packet(rig,3);Call(gate,"UpdateRetainedDetails",2d);
        Flags(r,true,false,"both groups visible keeps an uncertain detail drawn");Check(Followed(gate).Contains(r),"setup: still followed while visible");
        Call(gate,"Restore");
    }
    // A renderer mutated by a lifecycle owner before its first follow, or promoted to dynamic, is never followed.
    {
        var rig=Build("mutated before follow",false);var gate=rig.Gate;var r=rig.Renderer;
        Call(gate,"ReleaseRetainedForMutation",r);
        Call(gate,"UpdateRetainedDetails",1d);Packet(rig,2);Call(gate,"UpdateRetainedDetails",2d);
        Flags(r,true,false,"mutation tombstone keeps a never-followed detail drawn");Check(Followed(gate).Count==0&&History(gate).Count==0,"tombstone creates no follower state");
        Call(gate,"Restore");
    }
    {
        var rig=Build("promoted to dynamic",false);var gate=rig.Gate;var r=rig.Renderer;
        Set(rig.Entry,"dynamic",true);Call(rig.Engine,"ConfigureClassification",0);
        Check(!(bool)Get(rig.Entry,"pcFollow"),"promotion drops the follow lane");
        Call(gate,"UpdateRetainedDetails",1d);Packet(rig,2);Call(gate,"UpdateRetainedDetails",2d);
        Flags(r,true,false,"promoted entry stays drawn");Check(Followed(gate).Count==0&&History(gate).Count==0,"promoted entry is never followed");
        Call(gate,"Restore");
    }
    // More follow-eligible lanes than the per-consume registration limit (injected as 2 here, 256 in production): deferred lanes
    // are retried from the overflow queue on later consumes and every desired-hidden lane ends up hidden; none is dropped.
    {
        var many=BuildMany("many lanes",6,false);var gate=many.Gate;var lanes=many.Renderers;
        Set(many.Engine,"pcFollowPerConsumeOverride",2);
        // Followers arm on the first gate update that has a follow request (an update with nothing followed returns early).
        PacketLanes(many.Engine,2,2,2,3,3,3);Call(gate,"UpdateRetainedDetails",1d);var overflow=(System.Collections.IList)Get(many.Engine,"_pcFollowOverflow");
        Check(Followed(gate).Count==2&&overflow.Count==4&&(long)Get(gate,"FollowDeferred")==4,"lanes beyond the per-consume limit are queued, not dropped");
        PacketLanes(many.Engine,2,2,2,3,3,3);
        Check(Followed(gate).Count==4&&overflow.Count==2,"a later consume registers the next deferred lanes without any lane changing state");
        PacketLanes(many.Engine,2,2,2,3,3,3);
        Check(Followed(gate).Count==6&&overflow.Count==0&&(long)Get(gate,"FollowDeferred")==4,"every deferred lane is eventually followed and retries do not defer again");
        foreach(var entry in (System.Collections.IList)Get(many.Engine,"_entries"))Check(!(bool)Get(entry,"pcFollowQueued"),"no lane stays flagged as queued");
        Call(gate,"UpdateRetainedDetails",2d);
        foreach(var r in lanes)Flags(r,false,false,"every uncertain/outside lane hidden by PC desired visibility is hidden after enough frames");
        Check(((string)gt.GetProperty("Status",flags).GetValue(gate,null)).Contains("capped=4"),"status counts deferred registrations");
        Call(many.Engine,"RestoreAll");Call(gate,"Restore");
        foreach(var r in lanes)Flags(r,true,false,"exit restores every follower baseline");
    }
    // A lane that becomes visible while queued is skipped on retry and stays drawn; the other queued lanes are still followed.
    {
        var many=BuildMany("queued lane turns visible",6,false);var gate=many.Gate;var lanes=many.Renderers;
        Set(many.Engine,"pcFollowPerConsumeOverride",2);
        PacketLanes(many.Engine,2,2,2,3,3,3);Call(gate,"UpdateRetainedDetails",1d);
        PacketLanes(many.Engine,2,2,2,3,3,0);
        Check(Followed(gate).Count==4,"visible while queued consumes no registration budget");
        PacketLanes(many.Engine,2,2,2,3,3,0);
        Check(Followed(gate).Count==5&&((System.Collections.IList)Get(many.Engine,"_pcFollowOverflow")).Count==0,"remaining queued lanes are all registered");
        Call(gate,"UpdateRetainedDetails",2d);
        for(int i=0;i<5;i++)Flags(lanes[i],false,false,"followed lane hidden");
        Flags(lanes[5],true,false,"lane that turned visible while queued stays drawn");
        Call(many.Engine,"RestoreAll");Call(gate,"Restore");
        foreach(var r in lanes)Flags(r,true,false,"exit restores every baseline");
    }
    Check(EditorApplication.isPaused&&!EditorApplication.isPlaying,"Editor remains in paused Edit mode");
    var result="PC_UNCERTAIN_FOLLOW_FIXTURE_PASS checks="+checks+"; delta-cache follow lanes (unowned uncertain/outside only, ownership and flag revisits, non-follow silence), uncertain + desired hidden hides with enabled=false, uncertain + desired visible stays drawn and reveals on later visible decisions, Hi-Z visible immediate reveal regardless of desired, outside lane follow, readiness loss immediate reveal then resume on completed matching decode (uncertain-while-not-ready fails open), per-renderer undecoded-group fail-open, occluded adoption of a follower hide without reveal-rehide and drawn-detail ordinary path, exact applied-hidden/visible baseline restore, lifecycle release permanence, external-write relinquishment, PreserveShadows exclusion, camera-loss stop, and more follow lanes than the per-consume registration limit (deferred lanes retried from the overflow queue until every desired-hidden lane is hidden, none dropped, visible-while-queued skipped). Synthetic packets and reflected production engine/gate operations; no native decode, scene step, jobs, GPU, in-game visuals or performance exercised.";
    System.IO.File.WriteAllText("@@OUT@@/pc-uncertain-follow-fixture.txt",result);return result;
}
finally
{
    try
    {
        foreach(var engine in engines)Call(engine,"RestoreAll");
        foreach(var gate in gates)Call(gate,"Restore");
    }
    finally
    {
        worker.SetValue(null,originalWorker);allow.SetValue(null,originalAllow,null);
        samplerSingleton.SetValue(null,originalSampler,null);
        foreach(var pair in savedStatics)pair.Key.SetValue(null,pair.Value);
        decodedGroups.Clear();foreach(var item in savedDecodedGroups)decodedGroups.Add(item.Key,item.Value);
        foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);
    }
}
