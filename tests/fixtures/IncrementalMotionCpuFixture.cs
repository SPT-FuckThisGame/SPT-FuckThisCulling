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
    var created=KitEngine(a,capacity,settings,h,null);
    // The aged-recovery re-queue list is allocated lazily in production; this fixture always built it up front.
    KitSet(created,"_expiredRequeue",new List<int>());return created;
}
var engine=Engine(16);var cfg=KitSettingsOf(engine);KitSet(cfg,"StableQueries._typedValue",3);
var renderers=new List<MeshRenderer>();
for(int i=0;i<8;i++){var go=Cube("HiZ incremental motion cube "+i);var r=go.GetComponent<MeshRenderer>();renderers.Add(r);KitAddCandidate(engine,r);}
int token=0;
object Packet(uint packed0,uint packed1)
{
    var s=KitNew(engine,"Slot");KitSet(s,"token",++token);var data=new uint[8];data[4]=packed0;data[5]=packed1;KitSet(s,"data",data);KitSet(s,"queryProjection",Matrix4x4.identity);KitCall(engine,"SnapshotCoverage",s);KitSet(engine,"_retained",s);KitSet(engine,"_budgetFrame",-1);return s;
}
void Consume(uint a0=0x01010101u,uint a1=0x01010101u,string reason="")
{Packet(a0,a1);KitCall(engine,"ConsumeRetained",reason);}
var entries=(System.Collections.IList)KitGet(engine,"_entries");
try
{
    for(int i=0;i<3;i++)Consume();Check(renderers.All(r=>r.forceRenderingOff),"initial proof hides eight candidates");
    long writes=(long)KitGet(engine,"StateWrites"),resets=(long)KitGet(engine,"ClassificationResets"),clock=(long)KitGet(engine,"_confirmationClock");
    Consume(reason:"rotation/cut");
    Check(renderers.All(r=>r.forceRenderingOff)&&(long)KitGet(engine,"StateWrites")==writes,"turning retains every existing native hide");
    Check((long)KitGet(engine,"ClassificationResets")==resets&&(long)KitGet(engine,"_confirmationClock")==clock,"turning does not reset classifications or advance hide proof");
    Check((long)KitGet(engine,"IncrementalPoseResults")==1&&(int)KitGet(engine,"ChangedRenderers")==0,"unchanged moving sample has no decoded renderer deltas");
    Consume(0x01010100u,reason:"rotation/cut");
    Check(!renderers[0].forceRenderingOff&&renderers.Skip(1).All(r=>r.forceRenderingOff),"moving sample reveals only newly visible renderer");
    Consume(0x01010200u,reason:"translation/cut");
    Check(!renderers[1].forceRenderingOff&&renderers.Skip(2).All(r=>r.forceRenderingOff),"uncertainty reveals only affected renderer during walking");
    for(int i=0;i<24;i++)Consume(reason:"rotation/cut");
    Check(!renderers[0].forceRenderingOff&&!renderers[1].forceRenderingOff&&renderers.Skip(2).All(r=>r.forceRenderingOff),"stale occlusion cannot newly hide candidates even across many turns");
    Check((long)KitGet(engine,"_confirmationClock")==clock,"moving-only results never mature new proof");
    Consume();Consume();Check(!renderers[0].forceRenderingOff&&!renderers[1].forceRenderingOff,"two fresh samples still below required three");Consume();
    Check(renderers.All(r=>r.forceRenderingOff),"fresh confirmation resumes incrementally without global restart");
    Consume(reason:"projection");Consume(reason:"projection jitter");
    Check(renderers.All(r=>r.forceRenderingOff),"projection lag retains existing state without new hiding");
    KitSet(cfg,"HideBudget._typedValue",2);KitSet(engine,"_expiryFrame",-1);writes=(long)KitGet(engine,"RestoreTransitions");Consume(reason:"age");
    Check((long)KitGet(engine,"RestoreTransitions")-writes==2&&renderers.Count(r=>r.forceRenderingOff)==6,"expired GPU result drains only bounded visibility recovery");
    KitCall(engine,"ConsumeRetained","age");Check((long)KitGet(engine,"RestoreTransitions")-writes==2,"duplicate callback shares stale recovery budget");
    Consume(reason:"generation");Check(renderers.All(r=>!r.forceRenderingOff),"actual generation fault remains fail-open");
    var cache=KitGet(engine,"_deltaCache");KitCall(cache,"PrimeOutside");var outside=new uint[8];for(int i=4;i<outside.Length;i++)outside[i]=0x03030303u;
    KitCall(cache,"Update",outside,4);Check((int)KitGet(cache,"ChangedCount")==0,"outside baseline skips all initial outside lanes");
    outside[4]&=~255u;KitCall(cache,"Update",outside,4);Check((int)KitGet(cache,"RawChangedCount")==1&&(int)KitGet(cache,"ChangedCount")==0&&((int[])KitGet(cache,"FrustumCounts"))[0]==1,"initial unowned visible lane updates raw/frustum state without a renderer action");
    KitCall(cache,"Invalidate",5);KitCall(cache,"Update",outside,4);Check((int)KitGet(cache,"ChangedCount")==1,"forced lifecycle invalidation survives outside priming");
    string result="INCREMENTAL_MOTION_CPU_PASS checks="+checks+"; retained native flags through normal turn/walk/projection lag, only visible/uncertain deltas reveal, no stale new hides or confirmation progress, fresh incremental admission, bounded aged recovery, real fault restoration and outside priming. No client visual/frame claim.";
    System.IO.File.WriteAllText("@@OUT@@/incremental-motion-cpu.txt",result);return result;
}
finally{KitSet(modPaths,"_pluginDir",null);KitRestoreAll(engine);foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);}
