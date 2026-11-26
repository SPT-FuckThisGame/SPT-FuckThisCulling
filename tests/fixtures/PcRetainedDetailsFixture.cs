// Already-paused Edit-mode bridge fixture. Synthetic post-drain snapshots only.
// No native decode, interception, scene step, camera render, jobs or GPU work.
if(EditorApplication.isPlaying||!EditorApplication.isPaused)throw new Exception("Retained-details fixture requires already-paused Edit mode.");
@@FIXTURE_KIT@@
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.FlattenHierarchy;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var gt=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
FieldInfo Field(Type t,string n,BindingFlags f)=>t.GetField(n,f)??throw new Exception("Missing retained fixture field "+t.FullName+"."+n);
object Get(object o,string n)=>KitGet(o,n);
void Set(object o,string n,object value)=>KitSet(o,n,value);
object Call(object o,string n,params object[] args)
{
    int dot=n.LastIndexOf('.');if(dot>=0){o=KitGet(o,n.Substring(0,dot));n=n.Substring(dot+1);}
    var matches=o.GetType().GetMethods(flags).Where(m=>m.Name==n&&m.GetParameters().Length==args.Length).ToArray();
    if(matches.Length!=1)throw new Exception("Ambiguous/missing retained fixture method "+o.GetType().FullName+"."+n);
    try{return matches[0].Invoke(o,args);}catch(TargetInvocationException e){throw new Exception("Retained fixture call "+n,e.InnerException??e);}
}
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Retained-details fixture: "+why);}
var layout=Activator.CreateInstance(assembly.GetType("FuckThisCulling.PerfectCulling.PcLayout",true),true);
var samplerType=((FieldInfo)Get(layout,"RecomputeJob")).DeclaringType;
var switcherType=((FieldInfo)Get(layout,"SwitcherRenderers")).DeclaringType;
var native=samplerType.Assembly;var ownerType=native.GetType("Koenigz.PerfectCulling.EFT.PerfectCullingCrossSceneGroup",true);
var bakeType=Field(ownerType,"bakeGroups",flags).FieldType.GetElementType();
var cellType=native.GetType("Koenigz.PerfectCulling.EFT.AutocullLODGroupCell",true);
var gridType=((FieldInfo)Get(layout,"DynamicJob")).DeclaringType;
var pt=assembly.GetType("FuckThisCulling.PerfectCulling.PcDecodeObserver",true);var rt=assembly.GetType("FuckThisCulling.PerfectCulling.PcRetainedDetails",true);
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
MeshRenderer Detail(string name)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name="HiZ retained fixture "+name;go.SetActive(false);objects.Add(go);return go.GetComponent<MeshRenderer>();
}
GameObject Node(string name)
{
    var go=new GameObject("HiZ retained fixture "+name);go.SetActive(false);objects.Add(go);return go;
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
    Set(owner,"AllowAdaptiveGridMapping",false);Set(owner,"bakeGroups",Typed(bakeType,groups));
    ((FieldInfo)Get(layout,"GroupCounter")).SetValue(owner,17);
    ((FieldInfo)Get(layout,"VisibilityLock")).SetValue(owner,new object());return owner;
}
void Prepare(object gate,object owner,params object[] switchers)
{
    Set(gate,"_preparedComponents",Typed(ownerType,owner));Set(gate,"_preparedSwitchers",Typed(switcherType,switchers));
}
Camera ReadyCamera(object gate)
{
    var camera=Node("synthetic ready observer").AddComponent<Camera>();camera.transform.position=new Vector3(11,13,17);
    Set(gate,"Seed._decodeCamera",camera);
    Field(pt,"_observerEpoch",statics).SetValue(null,991);Field(pt,"_decodedEpoch",statics).SetValue(null,991);
    Field(pt,"_decodedCell",statics).SetValue(null,37);Field(samplerType,"_cullingCellId",statics).SetValue(null,37);
    Field(pt,"_decodeGeneration",statics).SetValue(null,123L);Field(pt,"_decodedPosition",statics).SetValue(null,camera.transform.position);
    Field(pt,"_observerError",statics).SetValue(null,null);return camera;
}
object Gate(bool desired=true)
{
    var gate=Activator.CreateInstance(gt,true);gates.Add(gate);
    var saved=Activator.CreateInstance(gt.GetNestedType("Snapshot",BindingFlags.NonPublic),true);
    Set(saved,"_workerDisabled",originalWorker);Set(saved,"_switchersAllowed",originalAllow);
    Set(gate,"_snapshot",saved);Set(gate,"Seed._useDesiredSeed",desired);Set(gate,"_preparedLayout",layout);
    Set(gate,"_preparedComponents",Array.CreateInstance(ownerType,0));Set(gate,"_preparedSwitchers",Array.CreateInstance(switcherType,0));
    Set(gate,"_preparedGeneration",gt.GetProperty("TopologyGeneration",statics).GetValue(null,null));
    return gate;
}
void Save(object gate,MeshRenderer r,bool baselineEnabled,bool baselineForced,bool currentEnabled,bool currentForced)
{
    var saved=Activator.CreateInstance(gt.GetNestedType("Flags",BindingFlags.NonPublic));
    Set(saved,"Enabled",baselineEnabled);Set(saved,"Forced",baselineForced);
    ((System.Collections.IDictionary)Get(Get(gate,"_snapshot"),"_renderers")).Add(r,saved);
    ((HashSet<Renderer>)Get(gate,"_details")).Add(r);((HashSet<Renderer>)Get(gate,"_startupHidden")).Add(r);
    r.enabled=currentEnabled;r.forceRenderingOff=currentForced;
}
System.Collections.IDictionary Retained(object gate)=>(System.Collections.IDictionary)Get(gate,"Retained._retainedDetails");
void Flags(Renderer r,bool enabled,bool forced,string why)=>Check(r.enabled==enabled&&r.forceRenderingOff==forced,why);
void Retain(object gate)
{
    if(!(bool)Get(gate,"Seed._useDesiredSeed")){Call(gate,"RestoreUnclaimedStartupVisibility");return;}
    // Ownership/lifecycle tests do not depend on membership-free handoff. Give each
    // synthetic owner a real bake source; explicit handoff scenarios below test release.
    var hidden=(HashSet<Renderer>)Get(gate,"_startupHidden");
    var group=Bake(false,hidden.ToArray());var owner=Owner(group);Prepare(gate,owner);
    foreach(var renderer in hidden)Call(gate,"Retained.RetainDetail",renderer);
    hidden.Clear();Call(gate,"Retained.PrepareRetainedSources");
}
// Kit engine over a hand-built single registry slot. Pinned to what this fixture's hand-built host carried: mode A, PreservedShadowRadius 0, hidden-LOD disabling off.
object Engine(object gate,MeshRenderer renderer,bool valid,bool candidate)
{
    var settings=KitSettings(assembly,("PreservedShadowRadius",0f),("PreservedShadowMinDiameter",0f),("DisableHiddenLodGroups",false));
    var engine=KitEngine(assembly,1,settings,KitHost(assembly,null,0),gate);engines.Add(engine);
    KitInjectEntry(engine,renderer,0);SetValid(engine,valid);KitCall(KitRegistry(engine),"SetStartupCandidate",0,candidate);return engine;
}
void SetValid(object engine,bool valid)
{
    var box=Activator.CreateInstance(KitBoxType(assembly));KitSet(box,"valid",valid?1u:0u);KitSetBox(engine,0,box);
}
try
{
    Field(gridType,"list_0",statics).SetValue(null,Activator.CreateInstance(Field(gridType,"list_0",statics).FieldType));
    samplerSingleton.SetValue(null,null,null);
    foreach(int baseline in new[]{0,1,2,3})
    {
        bool enabled=(baseline&1)==0,forced=(baseline&2)!=0;
        var gate=Gate();var r=Detail("baseline "+baseline);Save(gate,r,enabled,forced,enabled&&forced,forced);
        bool hiddenEnabled=r.enabled,hiddenForced=r.forceRenderingOff;Retain(gate);
        Check(((HashSet<Renderer>)Get(gate,"_startupHidden")).Count==0&&Retained(gate).Contains(r),"unclaimed startup journal drains into retained ownership");
        Flags(r,hiddenEnabled,hiddenForced,"retention does not reveal omitted detail");
        Check((bool)Call(gate,"Retained.HasRetainedHidden",r),"retained hidden detail is claimable");
        string status=(string)gt.GetProperty("Status",flags).GetValue(gate,null);
        Check(status.Contains("retained=1")&&status.Contains("retained passes=")&&status.Contains("reveals=")&&status.Contains("re-hides=")&&status.Contains("fail-open="),"gate status exposes retained ownership, pacing counters and failure");
        Call(gate,"Retained.ApplyRetainedVisibility",r,true);Flags(r,true,false,"native desired-visible reveals applied and desired-only hides");
        Check(!(bool)Call(gate,"Retained.HasRetainedHidden",r)&&!(bool)Call(gate,"Retained.ClaimRetainedHidden",r)&&Retained(gate).Contains(r),"visible retained detail cannot be claimed and remains refreshable");
        Call(gate,"Retained.ApplyRetainedVisibility",r,false);Check(!r.enabled&&!r.forceRenderingOff,"native desired-hidden rehides CanDisable retained detail with enabled=false");
        Check(!(bool)Get(Retained(gate)[r],"ExpectedEnabled")&&!(bool)Get(Retained(gate)[r],"ExpectedForced"),"rehide tracks ExpectedEnabled=false without force-off");
        Check((bool)Call(gate,"Retained.HasRetainedHidden",r),"rehidden retained detail becomes claimable again");
        Call(gate,"Retained.ApplyRetainedVisibility",r,true);Flags(r,true,false,"second native visible decision reveals immediately");
        Check(Convert.ToInt64(Get(gate,"Retained._retainedReveals"))>=2&&Convert.ToInt64(Get(gate,"Retained._retainedRehides"))>=1,"retained reveal and rehide counters record transitions");
        Call(gate,"Retained.RestoreRetainedDetails");Flags(r,enabled,forced,"retained restore recovers exact enabled/force baseline");
        Check(Retained(gate).Count==0,"restore clears active retained ownership");
        Call(gate,"Retained.RestoreRetainedDetails");Flags(r,enabled,forced,"duplicate retained restore is harmless");
        Call(gate,"Restore");Flags(r,enabled,forced,"full gate restore preserves exact native flags");
    }
    {
        var gate=Gate();var r=Detail("cached bake sources AND cursor");Save(gate,r,true,false,false,false);
        var first=Bake(true,r);var second=Bake(false,r);var owner=Owner(first,second);Prepare(gate,owner);
        Call(gate,"RestoreUnclaimedStartupVisibility");
        var sources=(System.Collections.IList)Get(Retained(gate)[r],"Sources");
        Check(sources.Count==2,"handoff caches every shared bake-group membership");
        foreach(var source in sources)
            Check(ReferenceEquals(Get(source,"SyncRoot"),((FieldInfo)Get(layout,"VisibilityLock")).GetValue(owner)),"cached bake source carries its owner's visibility lock");
        var cursor=Get(gate,"Retained._retainedRefresh");Call(cursor,"Reset");
        Check((bool)Call(cursor,"MoveNext"),"cached bake cursor consumes first source step");Flags(r,false,false,"partial desired-visible source does not reveal before final AND source");
        Check((bool)Call(cursor,"MoveNext"),"cached bake cursor consumes hidden source step");Flags(r,false,false,"one hidden bake group vetoes visible bake group");
        Set(second,"updateCounter",17);Call(cursor,"Reset");Call(cursor,"MoveNext");Flags(r,false,false,"next partial refresh still waits for complete decision");
        Call(cursor,"MoveNext");Flags(r,true,false,"completed visible bake AND decision reveals in final source step without a later queue");
        ((FieldInfo)Get(layout,"GroupCounter")).SetValue(owner,18);
        Call(cursor,"Reset");Call(cursor,"MoveNext");Call(cursor,"MoveNext");
        Flags(r,false,false,"cached sources observe owner counter changes and rehide stale bake groups with enabled=false");
        Set(first,"updateCounter",18);Set(second,"updateCounter",18);
        Call(cursor,"Reset");Call(cursor,"MoveNext");Flags(r,false,false,"updated counter still waits for the complete bake AND decision");
        Call(cursor,"MoveNext");Flags(r,true,false,"matching live group counters reveal without rebuilding cached sources");
        Check((int)Field(rt,"RetainedStepsPerFrame",statics).GetRawConstantValue()==64,"production retained refresh uses fixed 64-step frame budget");
        Call(gate,"Restore");Flags(r,true,false,"cached-bake refresh restores native baseline");
    }
    {
        var gate=Gate();var switcher=(Behaviour)Node("frozen switcher").AddComponent(switcherType);switcher.enabled=false;
        Set(switcher,"IsAutocullVisible",true);
        var switchOnly=Detail("switcher-only veto");switchOnly.transform.SetParent(switcher.transform,false);
        var bakeSwitch=Detail("bake and switcher veto");bakeSwitch.transform.SetParent(switcher.transform,false);
        var cellOnly=Detail("cell-only veto");var bakeCell=Detail("bake and cell veto");
        var lod=Node("frozen static LOD cell").AddComponent<LODGroup>();
        lod.SetLODs(new[]{new LOD(.01f,new Renderer[]{cellOnly,bakeCell})});
        var cell=Activator.CreateInstance(cellType,new object[]{new List<LODGroup>{lod}});Set(cell,"_isAutocullVisible",false);
        var staticList=(System.Collections.IList)Field(gridType,"list_0",statics).GetValue(null);staticList.Add(cell);
        Save(gate,switchOnly,false,true,false,true);Save(gate,cellOnly,true,false,false,false);
        Save(gate,bakeSwitch,true,false,false,false);Save(gate,bakeCell,true,false,false,false);
        var visible=Bake(true,bakeSwitch,bakeCell);var hidden=Bake(false,bakeCell);var owner=Owner(visible,hidden);Prepare(gate,owner,switcher);
        Call(gate,"CaptureDesiredVisibility",Get(gate,"_preparedComponents"),Get(gate,"_preparedSwitchers"),layout);
        var desired=(System.Collections.IDictionary)Get(gate,"Seed._desiredVisibility");
        Check(new Renderer[]{switchOnly,cellOnly,bakeSwitch,bakeCell}.All(r=>desired.Contains(r)&&!(bool)desired[r]),"startup desired seed still ANDs bake groups with switcher and cell vetoes");
        Call(gate,"RestoreUnclaimedStartupVisibility");
        Flags(switchOnly,true,false,"switcher-only unclaimed detail reveals at handoff");Flags(cellOnly,true,false,"cell-only unclaimed detail reveals at handoff");
        Flags(bakeSwitch,false,false,"bake-backed switcher detail remains hidden at handoff");Flags(bakeCell,false,false,"bake-backed cell detail remains hidden at handoff");
        Check(Retained(gate).Count==2&&!Retained(gate).Contains(switchOnly)&&!Retained(gate).Contains(cellOnly),"only bake-backed details remain under retained refresh");
        Check(Convert.ToInt64(Get(gate,"Retained._retainedVetoOnlyReveals"))==2,"handoff counts veto-only releases separately");
        Check(((string)gt.GetProperty("Status",flags).GetValue(gate,null)).Contains("veto-only"),"status exposes veto-only handoff reveal count");
        foreach(Renderer r in new[]{bakeSwitch,bakeCell})
            foreach(var source in (System.Collections.IList)Get(Retained(gate)[r],"Sources"))
                Check(Get(source,"Component")!=null&&Get(source,"Switcher")==null&&Get(source,"Cell")==null,"refresh retains only live bake memberships, not frozen switcher or cell terms");
        var cursor=Get(gate,"Retained._retainedRefresh");Call(cursor,"Reset");
        while((bool)Call(cursor,"MoveNext")){}
        Flags(bakeSwitch,true,false,"live visible bake group reveals despite frozen hidden switcher");Flags(bakeCell,false,false,"hidden bake group still vetoes frozen-cell detail");
        Set(hidden,"updateCounter",17);Call(cursor,"Reset");while((bool)Call(cursor,"MoveNext")){}
        Flags(bakeCell,true,false,"live bake visibility reveals despite frozen hidden static cell");
        Check((bool)Get(switcher,"IsAutocullVisible")&&!(bool)Get(cell,"_isAutocullVisible"),"refresh does not thaw or rewrite frozen veto sources");
        Call(gate,"Restore");Flags(switchOnly,false,true,"veto-only release retains exact native baseline history");
        Flags(cellOnly,true,false,"cell-only release restores baseline");Flags(bakeSwitch,true,false,"switcher-backed bake baseline restores");Flags(bakeCell,true,false,"cell-backed bake baseline restores");
        staticList.Remove(cell);
    }
    foreach(bool initiallyVisible in new[]{false,true})
    {
        var gate=Gate();var earlier=Detail("complete reveal before decode loss");var partial=Detail("unfinished decision "+initiallyVisible);
        Save(gate,earlier,true,false,false,false);Save(gate,partial,true,false,false,false);
        var groups=new List<object>{Bake(true,earlier)};
        for(int i=0;i<65;i++)groups.Add(Bake(i!=0||!initiallyVisible,partial));
        var owner=Owner(groups.ToArray());Prepare(gate,owner);Call(gate,"RestoreUnclaimedStartupVisibility");
        var order=(List<Renderer>)Get(gate,"Retained._retainedOrder");order.Clear();order.Add(earlier);order.Add(partial);
        Set(owner,"AllowAdaptiveGridMapping",true);ReadyCamera(gate);decodedGroups[owner]=17;
        if(initiallyVisible)Call(gate,"Retained.ApplyRetainedVisibility",partial,true);
        Call(gate,"Retained.UpdateRetainedDetails",10d);
        Flags(earlier,true,false,"complete earlier reveal applies before later detail finishes");
        Flags(partial,initiallyVisible,false,"64-step budget cannot apply unfinished reveal or rehide");
        var cursor=Get(gate,"Retained._retainedRefresh");
        Check((bool)Get(cursor,"Running")&&(int)Get(cursor,"_sourceIndex")==63,"multi-frame pass stops mid-detail at the fixed frame budget");
        // Global DesiredReady remains true, while the native owner has advanced beyond
        // its last completed group decode. This is transient, not observer failure.
        ((FieldInfo)Get(layout,"GroupCounter")).SetValue(owner,18);
        Call(gate,"Retained.UpdateRetainedDetails",10.1d);
        Flags(earlier,true,false,"abort preserves already completed reveals");Flags(partial,initiallyVisible,false,"decode miss applies neither unfinished reveal nor unfinished rehide");
        Check(Retained(gate).Count==2&&!(bool)Get(gate,"Retained._readiness._retainedStopped")&&Get(gate,"Retained._readiness._retainedFailure")==null,"transient group decode miss keeps ownership without fail-open");
        Check(!(bool)Get(cursor,"Running")&&(int)Get(cursor,"_index")==0&&(int)Get(cursor,"_sourceIndex")==0&&(bool)Get(cursor,"_visible")&&(long)Get(cursor,"_readGeneration")==-1L,"abort clears all partial cursor state");
        Check((long)Get(gate,"Retained._retainedRefreshPasses")==0L&&(long)Get(gate,"Retained._retainedRefresh._passGeneration")==-1L,"aborted pass is not counted and permits same-generation retry");
        ((FieldInfo)Get(layout,"GroupCounter")).SetValue(owner,17);
        Set(groups[1],"updateCounter",17);
        Call(gate,"Retained.UpdateRetainedDetails",10.2d);
        Check((bool)Get(cursor,"Running")&&(int)Get(cursor,"_sourceIndex")==63,"same decode generation restarts from first renderer and source");
        Flags(partial,initiallyVisible,false,"retry still waits for its complete decision");
        Call(gate,"Retained.UpdateRetainedDetails",10.3d);
        Flags(partial,true,false,"fresh complete retry discards pre-abort hidden accumulator and reveals");
        Check((long)Get(gate,"Retained._retainedRefreshPasses")==1L&&Get(gate,"Retained._readiness._retainedFailure")==null,"only completed ready retry counts as a refresh pass");
        Call(gate,"Restore");Flags(earlier,true,false,"completed-reveal history restores baseline");Flags(partial,true,false,"aborted-decision history restores baseline");
        decodedGroups.Remove(owner);
    }
    {
        var gate=Gate();var r=Detail("final decision readiness loss");Save(gate,r,true,false,false,false);
        var owner=Owner(Bake(true,r),Bake(true,r));Prepare(gate,owner);Call(gate,"RestoreUnclaimedStartupVisibility");
        ReadyCamera(gate);var cursor=Get(gate,"Retained._retainedRefresh");Call(cursor,"Reset");Call(cursor,"ObserveGeneration",123L);
        Call(cursor,"MoveNext");Field(pt,"_decodedEpoch",statics).SetValue(null,990);
        Check(!(bool)Call(cursor,"MoveNext"),"DesiredReady loss at final decision aborts cursor");
        Flags(r,false,false,"final readiness loss never applies unfinished visible decision");
        Check(!(bool)Get(cursor,"Running")&&Get(gate,"Retained._readiness._retainedFailure")==null&&Retained(gate).Contains(r),"final readiness loss pauses ownership without fail-open");
        Field(pt,"_decodedEpoch",statics).SetValue(null,991);Call(gate,"Retained.UpdateRetainedDetails",20d);
        Flags(r,true,false,"ready retry after final-readiness abort completes at same generation");
        Check((long)Get(gate,"Retained._retainedRefreshPasses")==1L,"final-readiness abort is not counted as complete");
        Call(gate,"Restore");
    }
    {
        var gate=Gate();var earlier=Detail("epoch race earlier reveal");var partial=Detail("epoch race unfinished detail");
        Save(gate,earlier,true,false,false,false);Save(gate,partial,true,false,false,false);
        var owner=Owner(Bake(true,earlier),Bake(true,partial),Bake(true,partial));Prepare(gate,owner);Call(gate,"RestoreUnclaimedStartupVisibility");
        var order=(List<Renderer>)Get(gate,"Retained._retainedOrder");order.Clear();order.Add(earlier);order.Add(partial);
        Set(owner,"AllowAdaptiveGridMapping",true);ReadyCamera(gate);decodedGroups[owner]=17;
        var cursor=Get(gate,"Retained._retainedRefresh");Call(cursor,"Reset");Call(cursor,"ObserveGeneration",123L);
        Call(cursor,"MoveNext");Call(cursor,"MoveNext");
        // DecodePrefix can invalidate the epoch after the outer DesiredReady check
        // but before the next source is read; no native callback or thread is run.
        Field(pt,"_decodedEpoch",statics).SetValue(null,-1);
        Check(!(bool)Call(cursor,"MoveNext")&&(bool)Get(cursor,"Interrupted"),"GroupDecoded epoch invalidation interrupts an already-running cursor");
        Flags(earlier,true,false,"decode-prefix epoch race preserves earlier completed reveal");Flags(partial,false,false,"decode-prefix epoch race does not apply unfinished reveal");
        Check(Get(gate,"Retained._readiness._retainedFailure")==null&&Retained(gate).Count==2&&(long)Get(gate,"Retained._retainedRefresh._passGeneration")==-1L,"epoch race abort retains ownership and permits same-generation retry without fail-open");
        Field(pt,"_decodedEpoch",statics).SetValue(null,991);Call(gate,"Retained.UpdateRetainedDetails",30d);
        Flags(partial,true,false,"same-generation readiness retry restarts after decode-prefix epoch race");
        Check((long)Get(gate,"Retained._retainedRefreshPasses")==1L,"epoch-race abort does not count an incomplete pass");
        Call(gate,"Restore");decodedGroups.Remove(owner);
    }
    {
        var gate=Gate();var r=Detail("persistent group decode loss");Save(gate,r,false,true,false,true);Retain(gate);
        var owner=((Array)Get(gate,"_preparedComponents")).GetValue(0);Set(owner,"AllowAdaptiveGridMapping",true);ReadyCamera(gate);decodedGroups[owner]=16;
        Call(gate,"Retained.UpdateRetainedDetails",40d);Flags(r,false,true,"first transient group miss retains owned hide");
        Call(gate,"Retained.UpdateRetainedDetails",44.999d);Flags(r,false,true,"repeated cursor interruptions retain hide throughout five-second grace");
        Check((long)Get(gate,"Retained._retainedRefreshPasses")==0L&&Retained(gate).Contains(r),"repeated interrupted attempts do not count as completed passes");
        Call(gate,"Retained.UpdateRetainedDetails",45d);Flags(r,true,false,"persistent group decode loss fails open at the original five-second deadline");
        Check(Retained(gate).Count==0&&!string.IsNullOrEmpty((string)Get(gate,"Retained._readiness._retainedFailure")),"group-decode timeout releases active ownership with failure reason");
        Call(gate,"Restore");Flags(r,false,true,"group-decode timeout retains exact native baseline restoration");decodedGroups.Remove(owner);
    }
    {
        var gate=Gate();var r=Detail("permanent bake membership loss");Save(gate,r,false,true,false,true);Retain(gate);ReadyCamera(gate);
        var sources=(System.Collections.IList)Get(Retained(gate)[r],"Sources");
        var source=sources[0];Set(source,"Group",null);sources[0]=source;
        Call(gate,"Retained.UpdateRetainedDetails",50d);Flags(r,true,false,"permanent bake membership loss still fails open immediately");
        Check(Retained(gate).Count==0&&(bool)Get(gate,"Retained._readiness._retainedStopped")&&((string)Get(gate,"Retained._readiness._retainedFailure")).Contains("retained bake membership lost"),"nontransient source error releases ownership and records its real failure");
        Call(gate,"Restore");Flags(r,false,true,"source-error fail-open preserves exact native baseline");
    }
    {
        var gate=Gate(false);var r=Detail("fallback legacy reveal");Save(gate,r,false,true,false,true);Retain(gate);
        Flags(r,true,false,"applied-flags fallback keeps legacy unclaimed reveal");Check(Retained(gate).Count==0,"fallback does not invent retained desired ownership");
        Call(gate,"Restore");Flags(r,false,true,"fallback retains exact native restoration snapshot");
    }
    {
        var gate=Gate();var r=Detail("late startup claim");Save(gate,r,false,true,false,true);
        var engine=Engine(gate,r,false,true);KitCall(KitSuppression(engine),"SeedStartupVisibility",0);
        Check(!KitOwned(engine,0)&&(bool)Call(gate,"HasStartupHidden",r),"initial ineligible box leaves startup claim pending for late reconciliation");
        SetValid(engine,true);KitCall(KitRegistry(engine),"SetStartupCandidate",0,true);KitCall(KitSuppression(engine),"SeedStartupVisibility",0);
        Check(KitOwned(engine,0)&&!(bool)Call(gate,"HasStartupHidden",r),"eligible late startup reconciliation can claim before final unclaimed handoff");
        Retain(gate);Check(Retained(gate).Count==0,"late startup claim never enters retained ownership");
        KitRestore(engine,0);Call(gate,"Restore");Flags(r,false,true,"late startup claim restores native baseline on exit");
    }
    foreach(int baseline in new[]{0,3})
    {
        var gate=Gate();var r=Detail("retained engine handover "+baseline);bool enabled=baseline==0,forced=baseline!=0;
        Save(gate,r,enabled,forced,false,forced);Retain(gate);
        var engine=Engine(gate,r,false,false);KitCall(KitSuppression(engine),"SeedStartupVisibility",0);
        Check(!KitOwned(engine,0)&&(bool)Call(gate,"Retained.HasRetainedHidden",r),"ineligible entry cannot consume retained hidden ownership");
        SetValid(engine,true);KitCall(KitSuppression(engine),"SeedStartupVisibility",0);
        Check(KitOwned(engine,0)&&Retained(gate).Count==0,"later eligibility adopts retained hide even after startupCandidate was consumed");
        Check(!(bool)Call(gate,"Retained.ClaimRetainedHidden",r)&&KitOwnedCount(engine)==1,"retained-to-engine handover is unique");
        Check(KitSuppressed(engine)[0]==1&&KitStat(KitOwner(engine,"StartupSuppressed"),"StartupSuppressed")==1,"retained claim uses normal engine suppression accounting");
        long writes=KitStat(KitOwner(engine,"StateWrites"),"StateWrites");KitCall(KitSuppression(engine),"SeedStartupVisibility",0);
        Check(KitStat(KitOwner(engine,"StateWrites"),"StateWrites")==writes&&KitOwnedCount(engine)==1,"duplicate retained seed performs no writes or duplicate membership");
        KitRestore(engine,0);Flags(r,true,false,"engine can reveal adopted retained hide");
        Call(gate,"Restore");Flags(r,enabled,forced,"gate history restores original native baseline after engine handover");
    }
    {
        var gate=Gate();var r=Detail("external flags after retained engine claim");Save(gate,r,false,true,false,true);Retain(gate);
        var engine=Engine(gate,r,true,false);KitCall(KitSuppression(engine),"SeedStartupVisibility",0);
        Check(KitOwned(engine,0)&&Retained(gate).Count==0,"engine claims retained hidden flags before external override");
        r.enabled=true;r.forceRenderingOff=false;long writes=KitStat(KitOwner(engine,"StateWrites"),"StateWrites");
        KitRestore(engine,0);Flags(r,true,false,"engine restore relinquishes both externally changed inherited flags");
        Check(KitStat(KitOwner(engine,"StateWrites"),"StateWrites")==writes&&!KitOwned(engine,0),"external override releases engine ownership without flag writes");
        Call(gate,"Restore");Flags(r,true,false,"gate restore preserves both external overrides after retained-to-engine handover");
    }
    {
        var gate=Gate();var r=Detail("retained owner mutation");Save(gate,r,false,true,false,true);Retain(gate);
        Call(gate,"Retained.ReleaseRetainedForMutation",r);Flags(r,true,false,"owner mutation immediately reveals unclaimed retained hidden flags");
        Check(Retained(gate).Count==0&&!(bool)Call(gate,"Retained.HasRetainedHidden",r),"owner mutation drops retained refresh and claim ownership");
        Call(gate,"Retained.ApplyRetainedVisibility",r,false);Flags(r,true,false,"cached native source cannot rehide released owner geometry");
        Call(gate,"Restore");Flags(r,true,false,"new native owner supersedes old retained baseline on gate exit");
    }
    {
        var gate=Gate();var r=Detail("owner mutation after retained engine claim");Save(gate,r,false,true,false,true);Retain(gate);
        var engine=Engine(gate,r,true,false);KitCall(KitSuppression(engine),"SeedStartupVisibility",0);
        Check(KitOwned(engine,0),"engine owns inherited hide before mutation boundary");
        Call(gate,"Retained.ReleaseRetainedForMutation",r);KitRestore(engine,0);
        Flags(r,true,false,"engine restoration reveals owned flags after mutation relinquishes gate baseline");
        Call(gate,"Restore");Flags(r,true,false,"gate exit does not reinstate stale native flags after transferred-owner mutation");
    }
    {
        var gate=Gate();var r=Detail("fail-open hidden");Save(gate,r,false,true,false,true);Retain(gate);
        Call(gate,"Retained.FailOpenRetained","fixture observer failure");Flags(r,true,false,"fail-open reveals retained hidden detail");
        Check(Retained(gate).Count==0&&(string)Get(gate,"Retained._readiness._retainedFailure")=="fixture observer failure","fail-open clears active retained ownership and records reason");
        Call(gate,"Retained.FailOpenRetained","fixture duplicate failure");Flags(r,true,false,"duplicate fail-open remains visible");
        Check((string)Get(gate,"Retained._readiness._retainedFailure")=="fixture observer failure"&&((string)gt.GetProperty("Status",flags).GetValue(gate,null)).Contains("fail-open=fixture observer failure"),"first retained failure remains latched and visible in gate status");
        Call(gate,"Restore");Flags(r,false,true,"fail-open retains history for exact native exit restoration");
    }
    {
        var gate=Gate();var r=Detail("external property owner");Save(gate,r,false,true,false,true);Retain(gate);
        Call(gate,"Retained.ApplyRetainedVisibility",r,true);r.forceRenderingOff=true;
        Call(gate,"Retained.ApplyRetainedVisibility",r,true);Flags(r,true,true,"external force-off is relinquished, not overwritten by visible refresh");
        r.forceRenderingOff=false;Call(gate,"Restore");
        Flags(r,false,false,"restore recovers still-owned enabled baseline without clobbering relinquished force flag");
    }
    {
        var gate=Gate();var r=Detail("CanDisable desired-only seed and rehide");Save(gate,r,true,false,false,false);
        Check((bool)Call(gate,"CanDisable",r)&&!(bool)Call(gate,"CanDisable",(Renderer)null),"synthetic gate detail is disable-capable and null is not");
        Retain(gate);var state=Retained(gate)[r];
        Check(!(bool)Get(state,"ExpectedEnabled")&&!(bool)Get(state,"ExpectedForced"),"desired-only CanDisable seed expects enabled=false without force-off");
        Flags(r,false,false,"desired-only CanDisable retention keeps the enabled=false hide");
        Call(gate,"Retained.ApplyRetainedVisibility",r,true);Flags(r,true,false,"native desired-visible re-enables CanDisable retained detail");
        Check((bool)Get(state,"ExpectedEnabled")&&!(bool)Get(state,"ExpectedForced"),"reveal tracks ExpectedEnabled=true");
        long rehides=(long)Get(gate,"Retained._retainedRehides");
        Call(gate,"Retained.ApplyRetainedVisibility",r,false);Flags(r,false,false,"native desired-hidden rehide writes enabled=false, not force-off");
        Check(!(bool)Get(state,"ExpectedEnabled")&&!(bool)Get(state,"ExpectedForced")&&(long)Get(gate,"Retained._retainedRehides")==rehides+1,"rehide tracks ExpectedEnabled=false and counts once");
        Call(gate,"Retained.ApplyRetainedVisibility",r,false);Check((long)Get(gate,"Retained._retainedRehides")==rehides+1,"duplicate rehide of already-hidden detail performs no write");
        r.enabled=true;Call(gate,"Retained.ApplyRetainedVisibility",r,false);Flags(r,true,false,"external enable is relinquished, not disabled again by a rehide");
        Check(!Retained(gate).Contains(r)&&(long)Get(gate,"Retained._retainedRehides")==rehides+1,"external enable releases retained ownership without a rehide write");
        Call(gate,"Restore");Flags(r,true,false,"gate restore leaves the externally re-enabled detail enabled");
    }
    {
        var gate=Gate();var r=Detail("external enabled writer keeps force-off");Save(gate,r,true,false,true,true);
        ((HashSet<Renderer>)Get(gate,"_externalEnabledWriters")).Add(r);
        Check(!(bool)Call(gate,"CanDisable",r),"CanDisable rejects a detail with an external enabled writer");
        Retain(gate);var state=Retained(gate)[r];
        Check((bool)Get(state,"ExpectedEnabled")&&(bool)Get(state,"ExpectedForced"),"desired-only seed of externally written detail expects force-off with enabled=true");
        Call(gate,"Retained.ApplyRetainedVisibility",r,true);Flags(r,true,false,"reveal of externally written detail clears force-off");
        Call(gate,"Retained.ApplyRetainedVisibility",r,false);Flags(r,true,true,"rehide of externally written detail never writes enabled=false");
        Check((bool)Get(state,"ExpectedEnabled")&&(bool)Get(state,"ExpectedForced"),"externally written rehide tracks ExpectedForced");
        Call(gate,"Restore");Flags(r,true,false,"externally written detail restores native baseline");
    }
    {
        var gate=Gate();var r=Detail("decode-readiness grace period");Save(gate,r,false,true,false,true);Retain(gate);
        var go=new GameObject("HiZ retained fixture unmatched decode camera");go.SetActive(false);objects.Add(go);
        var camera=go.AddComponent<Camera>();camera.transform.position=new Vector3(123456,234567,345678);Set(gate,"Seed._decodeCamera",camera);
        // Follower readiness ignores camera position (native PC cell semantics); lose it through a stale decode epoch instead.
        Field(pt,"_decodedEpoch",statics).SetValue(null,(int)Field(pt,"_observerEpoch",statics).GetValue(null)-1);
        Call(gate,"Retained.UpdateRetainedDetails",100d);Flags(r,false,true,"first unmatched decode retains original hide");
        Call(gate,"Retained.UpdateRetainedDetails",104.999d);Flags(r,false,true,"readiness grace period does not reveal before five seconds");
        Check(Retained(gate).Contains(r),"lost readiness retains ownership before deadline");
        Call(gate,"Retained.UpdateRetainedDetails",105d);Flags(r,true,false,"five-second readiness loss fails open at deadline");
        Check(Retained(gate).Count==0&&!string.IsNullOrEmpty((string)Get(gate,"Retained._readiness._retainedFailure")),"readiness timeout releases retained ownership with a recorded reason");
        Call(gate,"Restore");Flags(r,false,true,"readiness timeout preserves exact native restoration history");
    }
    {
        var gate=Gate();var r=Detail("camera-loss safety");Save(gate,r,true,false,false,false);Retain(gate);
        Call(gate,"Retained.UpdateRetainedDetails",100d);Flags(r,true,false,"missing gameplay camera fails open immediately");
        Check(Retained(gate).Count==0&&!string.IsNullOrEmpty((string)Get(gate,"Retained._readiness._retainedFailure")),"camera-loss fail-open records failure and releases active ownership");
        Call(gate,"Restore");Flags(r,true,false,"camera-loss exit restores native visible baseline");
    }
    {
        // Readiness fail-open is a suspension: exact baselines are released, then retention resumes on completed matching decode.
        var logs=new List<string>();
        var gate=Gate();Action<string> sink=text=>logs.Add(text);KitCall(gate,"BindHoldObserver",null,sink);
        var steady=Detail("resume steady");var released=Detail("resume lifecycle release");var adopted=Detail("resume engine adoption");var external=Detail("resume external write");
        foreach(var item in new[]{steady,released,adopted,external})Save(gate,item,false,true,false,true);
        Retain(gate);
        var owner=((Array)Get(gate,"_preparedComponents")).GetValue(0);Set(owner,"AllowAdaptiveGridMapping",true);
        ReadyCamera(gate);decodedGroups[owner]=17;
        var group=Get(((System.Collections.IList)Get(Retained(gate)[steady],"Sources"))[0],"Group");
        Call(gate,"Retained.UpdateRetainedDetails",10d);
        Check(Retained(gate).Count==4&&Get(gate,"Retained._readiness._retainedFailure")==null,"ready retention holds all four hidden details");
        Field(pt,"_decodedEpoch",statics).SetValue(null,990);
        Call(gate,"Retained.UpdateRetainedDetails",20d);Flags(steady,false,true,"readiness loss keeps the hide inside the grace period");
        Call(gate,"Retained.UpdateRetainedDetails",25d);
        foreach(var item in new[]{steady,released,adopted,external})Flags(item,true,false,"readiness fail-open reveals every retained detail");
        Check((bool)Get(gate,"Retained._readiness._retainedSuspended")&&!(bool)Get(gate,"Retained._readiness._retainedStopped")&&Retained(gate).Count==0&&!string.IsNullOrEmpty((string)Get(gate,"Retained._readiness._retainedFailure")),"readiness fail-open is a resumable suspension, not a permanent stop");
        Check(logs.Exists(t=>t.Contains("retention suspended")),"suspension is logged as resumable");
        Call(gate,"Retained.UpdateRetainedDetails",26d);
        Check(Retained(gate).Count==0&&(long)Get(gate,"Retained._readiness._retainedResumptions")==0,"fail-open while readiness is still lost stays revealed and does not resume");
        // Hi-Z adoption, lifecycle release and external writes made while suspended must survive resumption.
        // The engine's own BindHoldObserver replaced the log sink; bind the gate-hold tracker again as observer together with the fixture's sink.
        var engine=Engine(gate,adopted,true,false);KitCall(gate,"BindHoldObserver",KitGateObserver(engine),sink);KitCall(KitSuppression(engine),"SeedStartupVisibility",0);
        Check(!KitOwned(engine,0),"eligible Hi-Z entry adopts a drawn suspended detail without hiding it");
        Call(gate,"Retained.ReleaseRetainedForMutation",released);external.enabled=false;
        Field(pt,"_decodedEpoch",statics).SetValue(null,991);decodedGroups[owner]=16;
        Call(gate,"Retained.UpdateRetainedDetails",30d);
        Check((bool)Get(gate,"Retained._readiness._retainedSuspended")&&Retained(gate).Count==0&&!logs.Exists(t=>t.Contains("resumed")),"ready decode without the owner group decoded keeps retention suspended and silent");
        decodedGroups[owner]=17;Field(pt,"_decodeGeneration",statics).SetValue(null,124L);
        Call(gate,"Retained.UpdateRetainedDetails",31d);
        Check(!(bool)Get(gate,"Retained._readiness._retainedSuspended")&&(long)Get(gate,"Retained._readiness._retainedResumptions")==1&&Get(gate,"Retained._readiness._retainedFailure")==null,"completed matching decode resumes retention");
        Check(Retained(gate).Count==1&&Retained(gate).Contains(steady),"resumption re-derives only still-unclaimed, owned, unchanged details");
        Flags(steady,false,false,"resumed paced refresh re-hides per live bake-group decision with enabled=false");
        Flags(adopted,true,false,"engine-adopted detail is not re-hidden");Flags(released,true,false,"lifecycle-released detail is not re-hidden");Flags(external,false,false,"externally written detail is not touched");
        Check(logs.Exists(t=>t.Contains("retained details resumed")),"resumption is logged distinctly");
        Check(((string)gt.GetProperty("Status",flags).GetValue(gate,null)).Contains("resumed=1"),"gate status exposes resumptions");
        Set(group,"updateCounter",17);Field(pt,"_decodeGeneration",statics).SetValue(null,125L);Call(gate,"Retained.UpdateRetainedDetails",32d);
        Flags(steady,true,false,"resumed retention reveals when the live group becomes visible");
        Set(gate,"Seed._decodeCamera",null);Call(gate,"Retained.UpdateRetainedDetails",33d);
        Check((bool)Get(gate,"Retained._readiness._retainedStopped"),"camera loss still stops retention permanently");
        ReadyCamera(gate);Field(pt,"_decodeGeneration",statics).SetValue(null,126L);Call(gate,"Retained.UpdateRetainedDetails",34d);
        Check(Retained(gate).Count==0&&(long)Get(gate,"Retained._readiness._retainedResumptions")==1,"permanent stop never resumes");
        Call(gate,"Restore");Flags(steady,false,true,"restore returns the exact baseline after a suspend/resume cycle");
        Flags(adopted,false,true,"adopted detail restores its exact baseline");decodedGroups.Remove(owner);
    }
    {
        // Follower readiness is PC's own cell rule: moving outside the decoded cell's bounds with an unchanged published cell id keeps retention; a changed id is a readiness loss.
        var gate=Gate();var moved=Detail("outside cell bounds");Save(gate,moved,false,true,false,true);Retain(gate);
        var owner=((Array)Get(gate,"_preparedComponents")).GetValue(0);Set(owner,"AllowAdaptiveGridMapping",true);
        var camera=ReadyCamera(gate);decodedGroups[owner]=17;
        Call(gate,"Retained.UpdateRetainedDetails",10d);
        Check(Retained(gate).Count==1,"setup: ready retention holds the hidden detail");
        camera.transform.position+=new Vector3(500,0,500);Field(pt,"_decodeGeneration",statics).SetValue(null,124L);
        Call(gate,"Retained.UpdateRetainedDetails",20d);Call(gate,"Retained.UpdateRetainedDetails",26d);
        Check(Retained(gate).Count==1&&!(bool)Get(gate,"Retained._readiness._retainedSuspended")&&Get(gate,"Retained._readiness._retainedFailure")==null&&!moved.enabled,"camera outside the decoded cell with an unchanged published cell id never suspends retention");
        Field(samplerType,"_cullingCellId",statics).SetValue(null,38);
        Call(gate,"Retained.UpdateRetainedDetails",30d);Check(!moved.enabled&&!(bool)Get(gate,"Retained._readiness._retainedSuspended"),"changed published cell id keeps the hide inside the grace period");
        Call(gate,"Retained.UpdateRetainedDetails",36d);
        Check(moved.enabled&&(bool)Get(gate,"Retained._readiness._retainedSuspended")&&Retained(gate).Count==0,"changed published cell id fails open after the grace period");
        Call(gate,"Restore");decodedGroups.Remove(owner);
    }
    Check(EditorApplication.isPaused&&!EditorApplication.isPlaying,"Editor remains in paused Edit mode");
    return "PC_RETAINED_DETAILS_FIXTURE_PASS checks="+checks+"; bake-backed unclaimed retention, startup all-source AND versus live bake-only refresh, veto-only handoff reveals/counts, shared-bake AND and same-step reveal, cached source lock identity and live owner/group counter changes, fixed refresh budget, mid-cursor GroupDecoded and final DesiredReady abort/retry at unchanged generation, completed reveals preserved and unfinished reveal/rehide suppressed, exact baseline restore, fallback legacy reveal, late startup claim, invalid-to-valid retained engine adoption, unique claims/counts, external-property relinquish, fail-open history/status, five-second decode-readiness grace, readiness fail-open as a resumable suspension (fail-open while not ready, silent while the owner group decode is incomplete, resume on completed matching decode skipping Hi-Z-adopted/lifecycle-released/externally written details, paced re-hide, distinct log/status, camera loss still permanent), immediate camera-loss safety, CanDisable desired-only seeds and rehides written as enabled=false (ExpectedEnabled tracked, reveal re-enables, external enable relinquished) versus force-off for externally written details. Synthetic post-drain snapshots and reflected production operations; no native decode, scene step, jobs, GPU, in-game visuals or performance exercised.";
}
finally
{
    try
    {
        foreach(var engine in engines)if(KitOwned(engine,0))KitRestore(engine,0);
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
