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
var engine=Engine(16);var host=Get(engine,"host");Set(host,"StableQueries",Config(3));
var go=Cube("HiZ motion packet cube");var r=go.GetComponent<MeshRenderer>();Call(engine,"AddCandidate",r,go.GetComponent<MeshFilter>(),r.sharedMaterials);
var entries=(System.Collections.IList)Get(engine,"entries");var e=entries[0];
var slots=(Array)Get(engine,"slots");
object Packet(int token)
{
    var s=Activator.CreateInstance(slotType,true);Set(s,"token",token);Set(s,"data",new uint[8]);Set(s,"queryProjection",Matrix4x4.identity);Call(engine,"SnapshotCoverage",s);return s;
}
int token=0;
void Consume(byte state)
{
    var s=Packet(++token);Set(engine,"retained",s);Set(engine,"budgetFrame",-1);Call(engine,"ConsumeData",new uint[]{0,0,0,0,state,0,0,0},false);
}
try
{
    for(int i=0;i<3;i++)Consume(1);Check(r.forceRenderingOff,"confirmed candidate hidden");
    long writes=(long)Get(engine,"StateWrites");Consume(3);
    Check(r.forceRenderingOff&&(bool)Get(e,"owned")&&(long)Get(engine,"StateWrites")==writes,"outside keeps existing hide without native writes");
    Check(((int[])Get(engine,"InFrustum"))[0]==0&&!(bool)Get(e,"pending")&&!(bool)Get(e,"waiting")&&(byte)Call(Get(engine,"deltaCache"),"GetRawState",0)==3,"outside updates raw/frustum state without a new hide or admission");
    Consume(2);Check(!r.forceRenderingOff&&!(bool)Get(e,"owned"),"uncertainty restores outside-held renderer immediately");
    for(int i=0;i<3;i++)Consume(1);Check(r.forceRenderingOff,"reconfirmed hide");
    long resets=(long)Get(engine,"ClassificationResets");
    Call(engine,"RestoreAll");Set(engine,"reconfirmDesired",true);
    Consume(1);Check(!r.forceRenderingOff&&!(bool)Get(e,"admitted"),"cut requires fresh temporal proof despite unchanged packed lane");
    Check((int)Get(engine,"ChangedRenderers")==0&&(long)Get(engine,"ClassificationResets")==resets,"cut reconfirms without whole-registry classification reset");
    Consume(1);Check(!r.forceRenderingOff,"second sample below configured proof");Consume(1);Check(r.forceRenderingOff,"third fresh sample permits budgeted reapplication");
    Call(engine,"RestoreAll");Set(engine,"reconfirmDesired",true);Consume(0);
    Check(!(bool)Get(e,"desired")&&!(bool)Get(e,"pending")&&!r.forceRenderingOff,"new visible packet cancels old cut admission");
    var busy=Packet(100);Set(busy,"busy",true);slots.SetValue(busy,0);
    var ready=Packet(101);Set(ready,"ready",true);slots.SetValue(ready,1);
    var retained=Packet(102);slots.SetValue(retained,2);Set(engine,"retained",retained);
    foreach(var s in new[]{busy,ready,retained})Check(Get(s,"entryVersions")==null,"ordinary snapshot allocates no version array");
    Call(engine,"InvalidateEntry",0);Call(engine,"InvalidateEntry",0);
    foreach(var s in new[]{busy,ready,retained})
    {
        var dirty=(HashSet<int>)Get(s,"invalidatedEntries");Check(dirty.Count==1&&dirty.Contains(0),"busy ready retained packets receive deduplicated mutation");
        var data=(uint[])Get(s,"data");data[4]=1;Call(engine,"ValidateCoverageResult",s);
        Check((data[4]&255)==(22u<<2|2u),"stale incarnation lane becomes reason-coded uncertainty");
    }
    Call(engine,"SnapshotCoverage",busy);var bd=(uint[])Get(busy,"data");bd[4]=1;Call(engine,"ValidateCoverageResult",busy);
    Check(((HashSet<int>)Get(busy,"invalidatedEntries")).Count==0&&bd[4]==1,"only reused packet clears old mutation; new result remains valid");
    Check(((HashSet<int>)Get(ready,"invalidatedEntries")).Contains(0),"other old packet stays invalid");
    Call(engine,"RetireEntry",0);var replacementObject=Cube("HiZ replacement packet cube");Call(engine,"AddCandidate",replacementObject.GetComponent<MeshRenderer>(),replacementObject.GetComponent<MeshFilter>(),replacementObject.GetComponent<MeshRenderer>().sharedMaterials);
    Check(((Dictionary<MeshRenderer,int>)Get(engine,"rendererIndex"))[replacementObject.GetComponent<MeshRenderer>()]==0,"replacement uses retired slot");
    Check(((HashSet<int>)Get(busy,"invalidatedEntries")).Contains(0),"replacement revokes captured packet for reused index");
    var future=Cube("HiZ appended packet cube");Call(engine,"AddCandidate",future.GetComponent<MeshRenderer>(),future.GetComponent<MeshFilter>(),future.GetComponent<MeshRenderer>().sharedMaterials);
    int futureIndex=((Dictionary<MeshRenderer,int>)Get(engine,"rendererIndex"))[future.GetComponent<MeshRenderer>()];
    Check(futureIndex==1&&((HashSet<int>)Get(busy,"invalidatedEntries")).Contains(1),"late membership revokes lane even if outside old query count");
    Set(busy,"entryVersions",new int[16]);Set(busy,"versionSnapshotValid",true);Call(engine,"SnapshotCoverage",busy);
    Check(!(bool)Get(busy,"versionSnapshotValid"),"non-trace packet cannot report stale diagnostic version");
    var dyn=(List<int>)Get(engine,"dynamicEntries");dyn.Add(int.MaxValue);
    // A clean captured packet must not touch even one dynamic registry entry.
    Call(engine,"SnapshotCoverage",busy);Call(engine,"ValidateCoverageResult",busy);dyn.Remove(int.MaxValue);
    Check(true,"normal clean snapshot and validation perform no dynamic registry walk");
    string result="MOTION_PACKET_CPU_PASS checks="+checks+"; cut reconfirmation without full decode, offscreen ownership, immediate visible/uncertain restoration, sparse busy/ready/retained invalidation, late membership/reuse, zero dynamic sweep. No client FPS claim.";
    System.IO.File.WriteAllText("@@OUT@@/motion-packet-cpu.txt",result);return result;
}
finally{Call(engine,"RestoreAll");Call(engine,"ResetVisibilityStability");foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);}
