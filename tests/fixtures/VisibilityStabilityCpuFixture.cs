// CPU-only registry/version/lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches, scene stepping or game loot initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var et=a.GetType("FuckThisCulling.VisibilityEngine",true);var ht=a.GetType("FuckThisCulling.Plugin",true);var boxType=et.GetNestedType("Box",BindingFlags.NonPublic);var slotType=et.GetNestedType("Slot",BindingFlags.NonPublic);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
// Each explicit refresh models a fresh game frame; shared-frame budgets have a separate fixture.
object Call(object o,string n,params object[] args){if(n=="RefreshCoverage")Set(o,"coverageFrame",-1);return o.GetType().GetMethod(n,flags).Invoke(o,args);}
var generic=AppDomain.CurrentDomain.GetAssemblies().Select(x=>x.GetType("BepInEx.Configuration.ConfigEntry`1")).First(x=>x!=null);
object Config<T>(T value){var c=Empty(generic.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Coverage geometry fixture: "+why);}
var objects=new List<GameObject>();Mesh replacement=null;
GameObject Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go;}
object Engine(int capacity)
{
    var h=Empty(ht);Set(h,"<Mode>k__BackingField",Enum.Parse(a.GetType("FuckThisCulling.TestMode"),"D"));
    Set(h,"debugSetting",Config(false));Set(h,"<Directory>k__BackingField","@@OUT@@/coverage-trace-fixture");
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(h,n,Config(true));
    Set(h,"KeepShadows",Config(false));Set(h,"CoverJitterCycle",Config(false));Set(h,"StableQueries",Config(1));Set(h,"BoundsScale",Config(1.05f));Set(h,"BoundsPadding",Config(.75f));Set(h,"HideBudget",Config(256));Set(h,"DisabledCheckBudget",Config(32));
    var engine=Empty(et);Set(engine,"host",h);Set(engine,"pc",Activator.CreateInstance(a.GetType("FuckThisCulling.PcGeometryGate"),true));Set(engine,"mask",-1);Set(engine,"registryReady",true);Set(engine,"generation",1);Set(engine,"pendingHead",-1);Set(engine,"pendingTail",-1);Set(engine,"budgetFrame",-1);Set(engine,"coverageFrame",-1);
    foreach(string n in new[]{"entries","owned","desired","retry","waiting","levels","rendererIndex","ownerEntries","scanSeen","dynamicEntries","dirtyBounds","freeDynamicEntries","ownerQueue","queuedOwners","retiredOwners","activationDeadline"}){var f=et.GetField(n,flags);f.SetValue(engine,Activator.CreateInstance(f.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"boxes",Array.CreateInstance(boxType,capacity));Set(engine,"applyQueue",new int[capacity]);Set(engine,"slots",Array.CreateInstance(slotType,3));Set(engine,"deltaCache",Activator.CreateInstance(a.GetType("FuckThisCulling.VisibilityDeltaCache"),flags,null,new object[]{capacity},null));return engine;
}
var engine=Engine(8);var host=Get(engine,"host");Set(host,"StabilizeVisibility",Config(true));Set(host,"StableQueries",Config(18));
var go=Cube("HiZ stability static cube");var r=go.GetComponent<MeshRenderer>();Call(engine,"AddCandidate",r,go.GetComponent<MeshFilter>(),r.sharedMaterials);
var entries=(System.Collections.IList)Get(engine,"entries");var e=entries[0];Set(e,"dynamic",false);Call(engine,"SyncCoverageAudit",0);
int token=0;Vector3 pose=Vector3.zero;var projection=Matrix4x4.identity;
void Consume(byte state,bool debug=false,bool fresh=true)
{
    var slot=Activator.CreateInstance(slotType,true);Set(slot,"token",fresh?++token:token);Set(slot,"position",pose);Set(slot,"rotation",Quaternion.identity);Set(slot,"queryProjection",projection);Set(engine,"retained",slot);Set(engine,"budgetFrame",-1);
    Call(engine,"ConsumeData",new uint[]{0,0,0,0,state,0},debug);
}
int Locked()=>(int)et.GetProperty("StabilizedVisibleCount",flags).GetValue(engine);
try
{
    for(int i=0;i<18;i++)Consume(1);
    Check((bool)Get(e,"owned")&&r.forceRenderingOff,"stable occlusion still hides after original confirmation");
    Consume(0);Check(!(bool)Get(e,"owned")&&!r.forceRenderingOff&&Locked()==1,"first disproof restores immediately and locks visible");
    long hides=(long)Get(engine,"HideTransitions"),restores=(long)Get(engine,"RestoreTransitions");
    for(int i=0;i<128;i++)Consume((byte)(i%2));
    Check((long)Get(engine,"HideTransitions")==hides&&(long)Get(engine,"RestoreTransitions")==restores,"stationary jitter cannot repeatedly write renderer state");
    Check((int)Get(engine,"ChangedRenderers")==0&&((List<int>)Get(engine,"waiting")).Count==0,"steady jitter avoids CPU lane/confirmation churn");
    Consume(2);Check((byte)Call(Get(engine,"deltaCache"),"GetRawState",0)==2&&!r.forceRenderingOff,"uncertain result stays distinct and visible");
    Consume(3);Check((byte)Call(Get(engine,"deltaCache"),"GetRawState",0)==3&&((int[])Get(engine,"InFrustum"))[0]==0,"outside state and frustum accounting remain distinct");Consume(0);
    pose=new Vector3(.1f,0,0);Consume(1);Check(Locked()==0&&!(bool)Get(e,"owned"),"translation clears mask and restarts admission");
    for(int i=0;i<17;i++)Consume(1);Check((bool)Get(e,"owned"),"fresh view can cull again after fresh evidence");
    Consume(0);Check(Locked()==1,"new view can identify an unstable boundary");Call(engine,"InvalidateEntry",0);
    Check(Locked()==0&&(int)Get(e,"stabilityIndex")==-1,"geometry/version invalidation clears per-slot filter");
    for(int i=0;i<18;i++)Consume(1);Check((bool)Get(e,"owned"),"new geometry is not stuck in ignored state");Consume(0);
    projection.m00=1.1f;Consume(1);Check(Locked()==0,"FOV/projection changes clear filtered state");
    Call(engine,"ResetClassification");Set(host,"HideBudget",Config(0));for(int i=0;i<18;i++)Consume(1);
    Check((bool)Get(e,"waiting")&&!(bool)Get(e,"owned"),"mature confirmation waits under shared zero hide budget");Consume(0);Set(host,"HideBudget",Config(256));
    for(int i=0;i<24;i++)Consume(1);Check(!(bool)Get(e,"pending")&&!(bool)Get(e,"owned"),"later jitter cannot revive a cancelled queued hide");
    Set(host,"StabilizeVisibility",Config(false));for(int i=0;i<18;i++)Consume(1);
    Check(Locked()==0&&(bool)Get(e,"owned"),"opt-out restores original confirmation behavior");
    Set(host,"StabilizeVisibility",Config(true));Consume(0,true);Check(Locked()==0&&!r.forceRenderingOff,"visible debug bypasses stabilizer and owns no hides");
    for(int i=0;i<18;i++)Consume(1);Consume(0);Check(Locked()==1,"filter can re-arm after debug");
    Call(engine,"DiscardPendingResults");Check(Locked()==0,"generation discard clears all masks");
    projection.m00=float.NaN;Consume(0);Check(!(bool)et.GetProperty("StationaryStabilityActive",flags).GetValue(engine),"invalid projection cannot build a stable view");
    string result="VISIBILITY_STABILITY_CPU_PASS checks="+checks+"; original admission, immediate restore, stable-view mask, no repeated writes, guards/frustum counts, translation/FOV/geometry/generation reset, cancelled queue, opt-out/debug. No client performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/visibility-stability-cpu.txt",result);return result;
}
finally{Call(engine,"RestoreAll");Call(engine,"ResetVisibilityStability");foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);}
