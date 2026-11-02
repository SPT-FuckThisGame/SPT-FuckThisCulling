// CPU-only registry/version/lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches, scene stepping or game loot initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var modPaths=a.GetType("FuckThisCulling.ModPaths",true);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Coverage geometry fixture: "+why);}
var objects=new List<GameObject>();Mesh replacement=null;
GameObject Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go;}
object Engine(int capacity)
{
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the registry and consumer read.
    var settings=KitSettings(a,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("KeepShadows",false),("CoverJitterCycle",false),("StableQueries",1),("BoundsScale",1.05f),("BoundsPadding",.75f),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f),("StaticBoundsPadding",-1f),("OrientedBounds",false),("DepthBiasMaxMetres",0f),("PreservedShadowMinDiameter",0f));
    var h=KitHost(a,null,"D");KitSet(modPaths,"_pluginDir","@@OUT@@/coverage-trace-fixture");
    return KitEngine(a,capacity,settings,h,null);
}
var engine=Engine(16);var cfg=KitSettingsOf(engine);KitSet(cfg,"StableQueries._typedValue",3);
var go=Cube("HiZ motion packet cube");var r=go.GetComponent<MeshRenderer>();KitAddCandidate(engine,r);
var entries=(System.Collections.IList)KitGet(engine,"_entries");var e=entries[0];
var slots=(Array)KitGet(engine,"_slots");
object Packet(int token)
{
    var s=KitNew(engine,"Slot");KitSet(s,"token",token);KitSet(s,"data",new uint[8]);KitSet(s,"queryProjection",Matrix4x4.identity);KitCall(engine,"SnapshotCoverage",s);return s;
}
int token=0;
void Consume(byte state)
{
    var s=Packet(++token);KitSet(engine,"_retained",s);KitSet(engine,"_budgetFrame",-1);KitConsume(engine,new uint[]{0,0,0,0,state,0,0,0},false);
}
try
{
    for(int i=0;i<3;i++)Consume(1);Check(r.forceRenderingOff,"confirmed candidate hidden");
    long writes=(long)KitGet(engine,"StateWrites");Consume(3);
    Check(r.forceRenderingOff&&(bool)KitGet(e,"owned")&&(long)KitGet(engine,"StateWrites")==writes,"outside keeps existing hide without native writes");
    Check(((int[])KitGet(engine,"InFrustum"))[0]==0&&!(bool)KitGet(e,"pending")&&!(bool)KitGet(e,"waiting")&&(byte)KitCall(KitGet(engine,"_deltaCache"),"GetRawState",0)==3,"outside updates raw/frustum state without a new hide or admission");
    Consume(2);Check(!r.forceRenderingOff&&!(bool)KitGet(e,"owned"),"uncertainty restores outside-held renderer immediately");
    for(int i=0;i<3;i++)Consume(1);Check(r.forceRenderingOff,"reconfirmed hide");
    long resets=(long)KitGet(engine,"ClassificationResets");
    KitRestoreAll(engine);KitSet(engine,"_reconfirmDesired",true);
    Consume(1);Check(!r.forceRenderingOff&&!(bool)KitGet(e,"admitted"),"cut requires fresh temporal proof despite unchanged packed lane");
    Check((int)KitGet(engine,"ChangedRenderers")==0&&(long)KitGet(engine,"ClassificationResets")==resets,"cut reconfirms without whole-registry classification reset");
    Consume(1);Check(!r.forceRenderingOff,"second sample below configured proof");Consume(1);Check(r.forceRenderingOff,"third fresh sample permits budgeted reapplication");
    KitRestoreAll(engine);KitSet(engine,"_reconfirmDesired",true);Consume(0);
    Check(!(bool)KitGet(e,"desired")&&!(bool)KitGet(e,"pending")&&!r.forceRenderingOff,"new visible packet cancels old cut admission");
    var busy=Packet(100);KitSet(busy,"busy",true);slots.SetValue(busy,0);
    var ready=Packet(101);KitSet(ready,"ready",true);slots.SetValue(ready,1);
    var retained=Packet(102);slots.SetValue(retained,2);KitSet(engine,"_retained",retained);
    foreach(var s in new[]{busy,ready,retained})Check(KitGet(s,"entryVersions")==null,"ordinary snapshot allocates no version array");
    KitCall(engine,"InvalidateEntry",0);KitCall(engine,"InvalidateEntry",0);
    foreach(var s in new[]{busy,ready,retained})
    {
        var dirty=(HashSet<int>)KitGet(s,"invalidatedEntries");Check(dirty.Count==1&&dirty.Contains(0),"busy ready retained packets receive deduplicated mutation");
        var data=(uint[])KitGet(s,"data");data[4]=1;KitCall(engine,"ValidateCoverageResult",s);
        Check((data[4]&255)==(22u<<2|2u),"stale incarnation lane becomes reason-coded uncertainty");
    }
    KitCall(engine,"SnapshotCoverage",busy);var bd=(uint[])KitGet(busy,"data");bd[4]=1;KitCall(engine,"ValidateCoverageResult",busy);
    Check(((HashSet<int>)KitGet(busy,"invalidatedEntries")).Count==0&&bd[4]==1,"only reused packet clears old mutation; new result remains valid");
    Check(((HashSet<int>)KitGet(ready,"invalidatedEntries")).Contains(0),"other old packet stays invalid");
    KitRetire(engine,0);var replacementObject=Cube("HiZ replacement packet cube");KitAddCandidate(engine,replacementObject.GetComponent<MeshRenderer>());
    Check(((Dictionary<MeshRenderer,int>)KitGet(engine,"_rendererIndex"))[replacementObject.GetComponent<MeshRenderer>()]==0,"replacement uses retired slot");
    Check(((HashSet<int>)KitGet(busy,"invalidatedEntries")).Contains(0),"replacement revokes captured packet for reused index");
    var future=Cube("HiZ appended packet cube");KitAddCandidate(engine,future.GetComponent<MeshRenderer>());
    int futureIndex=((Dictionary<MeshRenderer,int>)KitGet(engine,"_rendererIndex"))[future.GetComponent<MeshRenderer>()];
    Check(futureIndex==1&&((HashSet<int>)KitGet(busy,"invalidatedEntries")).Contains(1),"late membership revokes lane even if outside old query count");
    KitSet(busy,"entryVersions",new int[16]);KitSet(busy,"versionSnapshotValid",true);KitCall(engine,"SnapshotCoverage",busy);
    Check(!(bool)KitGet(busy,"versionSnapshotValid"),"non-trace packet cannot report stale diagnostic version");
    var dyn=(List<int>)KitGet(engine,"_dynamicEntries");dyn.Add(int.MaxValue);
    // A clean captured packet must not touch even one dynamic registry entry.
    KitCall(engine,"SnapshotCoverage",busy);KitCall(engine,"ValidateCoverageResult",busy);dyn.Remove(int.MaxValue);
    Check(true,"normal clean snapshot and validation perform no dynamic registry walk");
    string result="MOTION_PACKET_CPU_PASS checks="+checks+"; cut reconfirmation without full decode, offscreen ownership, immediate visible/uncertain restoration, sparse busy/ready/retained invalidation, late membership/reuse, zero dynamic sweep. No client FPS claim.";
    System.IO.File.WriteAllText("@@OUT@@/motion-packet-cpu.txt",result);return result;
}
finally{KitSet(modPaths,"_pluginDir",null);KitRestoreAll(engine);foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);}
