// CPU-only registry/version/lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches, scene stepping or game loot initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var et=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var ht=a.GetType("FuckThisCulling.Plugin",true);var boxType=et.GetNestedType("Box",BindingFlags.NonPublic);var slotType=et.GetNestedType("Slot",BindingFlags.NonPublic);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
// Each explicit refresh models a fresh game frame; shared-frame budgets have a separate fixture.
object Call(object o,string n,params object[] args){if(n=="RefreshCoverage")Set(o,"_coverageFrame",-1);return o.GetType().GetMethod(n,flags).Invoke(o,args);}
var generic=AppDomain.CurrentDomain.GetAssemblies().Select(x=>x.GetType("BepInEx.Configuration.ConfigEntry`1")).First(x=>x!=null);
object Config<T>(T value){var c=Empty(generic.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Coverage geometry fixture: "+why);}
var objects=new List<GameObject>();Mesh replacement=null;
GameObject Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go;}
object Engine(int capacity)
{
    var h=Empty(ht);Set(h,"<Mode>k__BackingField",Enum.Parse(a.GetType("FuckThisCulling.TestMode"),"D"));
    Set(h,"_debugSetting",Config(false));Set(h,"<Directory>k__BackingField","@@OUT@@/coverage-trace-fixture");
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(h,n,Config(true));
    Set(h,"KeepShadows",Config(false));Set(h,"CoverJitterCycle",Config(false));Set(h,"StableQueries",Config(1));Set(h,"BoundsScale",Config(1.05f));Set(h,"BoundsPadding",Config(.75f));Set(h,"HideBudget",Config(256));Set(h,"MaxExternalStatusChecksPerFrame",Config(32));
    var engine=Empty(et);Set(engine,"_host",h);Set(engine,"_pc",Activator.CreateInstance(a.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate"),true));Set(engine,"_mask",-1);Set(engine,"_registryReady",true);Set(engine,"_generation",1);Set(engine,"_pendingHead",-1);Set(engine,"_pendingTail",-1);Set(engine,"_budgetFrame",-1);Set(engine,"_coverageFrame",-1);
    foreach(string n in new[]{"_entries","_owned","_desired","_retry","_waiting","_expiredRequeue","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline"}){var f=et.GetField(n,flags);f.SetValue(engine,Activator.CreateInstance(f.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"_boxes",Array.CreateInstance(boxType,capacity));Set(engine,"_applyQueue",new int[capacity]);Set(engine,"_slots",Array.CreateInstance(slotType,3));Set(engine,"_deltaCache",Activator.CreateInstance(a.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),flags,null,new object[]{capacity},null));return engine;
}
var engine=Engine(16);var host=Get(engine,"_host");Set(host,"StableQueries",Config(3));
var renderers=new List<MeshRenderer>();
for(int i=0;i<8;i++){var go=Cube("HiZ incremental motion cube "+i);var r=go.GetComponent<MeshRenderer>();renderers.Add(r);Call(engine,"AddCandidate",r,go.GetComponent<MeshFilter>(),r.sharedMaterials);}
int token=0;
object Packet(uint packed0,uint packed1)
{
    var s=Activator.CreateInstance(slotType,true);Set(s,"token",++token);var data=new uint[8];data[4]=packed0;data[5]=packed1;Set(s,"data",data);Set(s,"queryProjection",Matrix4x4.identity);Call(engine,"SnapshotCoverage",s);Set(engine,"_retained",s);Set(engine,"_budgetFrame",-1);return s;
}
void Consume(uint a0=0x01010101u,uint a1=0x01010101u,string reason="")
{Packet(a0,a1);Call(engine,"ConsumeRetained",reason);}
var entries=(System.Collections.IList)Get(engine,"_entries");
try
{
    for(int i=0;i<3;i++)Consume();Check(renderers.All(r=>r.forceRenderingOff),"initial proof hides eight candidates");
    long writes=(long)Get(engine,"StateWrites"),resets=(long)Get(engine,"ClassificationResets"),clock=(long)Get(engine,"_confirmationClock");
    Consume(reason:"rotation/cut");
    Check(renderers.All(r=>r.forceRenderingOff)&&(long)Get(engine,"StateWrites")==writes,"turning retains every existing native hide");
    Check((long)Get(engine,"ClassificationResets")==resets&&(long)Get(engine,"_confirmationClock")==clock,"turning does not reset classifications or advance hide proof");
    Check((long)Get(engine,"IncrementalPoseResults")==1&&(int)Get(engine,"ChangedRenderers")==0,"unchanged moving sample has no decoded renderer deltas");
    Consume(0x01010100u,reason:"rotation/cut");
    Check(!renderers[0].forceRenderingOff&&renderers.Skip(1).All(r=>r.forceRenderingOff),"moving sample reveals only newly visible renderer");
    Consume(0x01010200u,reason:"translation/cut");
    Check(!renderers[1].forceRenderingOff&&renderers.Skip(2).All(r=>r.forceRenderingOff),"uncertainty reveals only affected renderer during walking");
    for(int i=0;i<24;i++)Consume(reason:"rotation/cut");
    Check(!renderers[0].forceRenderingOff&&!renderers[1].forceRenderingOff&&renderers.Skip(2).All(r=>r.forceRenderingOff),"stale occlusion cannot newly hide candidates even across many turns");
    Check((long)Get(engine,"_confirmationClock")==clock,"moving-only results never mature new proof");
    Consume();Consume();Check(!renderers[0].forceRenderingOff&&!renderers[1].forceRenderingOff,"two fresh samples still below required three");Consume();
    Check(renderers.All(r=>r.forceRenderingOff),"fresh confirmation resumes incrementally without global restart");
    Consume(reason:"projection");Consume(reason:"projection jitter");
    Check(renderers.All(r=>r.forceRenderingOff),"projection lag retains existing state without new hiding");
    Set(host,"HideBudget",Config(2));Set(engine,"_expiryFrame",-1);writes=(long)Get(engine,"RestoreTransitions");Consume(reason:"age");
    Check((long)Get(engine,"RestoreTransitions")-writes==2&&renderers.Count(r=>r.forceRenderingOff)==6,"expired GPU result drains only bounded visibility recovery");
    Call(engine,"ConsumeRetained","age");Check((long)Get(engine,"RestoreTransitions")-writes==2,"duplicate callback shares stale recovery budget");
    Consume(reason:"generation");Check(renderers.All(r=>!r.forceRenderingOff),"actual generation fault remains fail-open");
    var cache=Get(engine,"_deltaCache");Call(cache,"PrimeOutside");var outside=new uint[8];for(int i=4;i<outside.Length;i++)outside[i]=0x03030303u;
    Call(cache,"Update",outside,4);Check((int)cache.GetType().GetProperty("ChangedCount",flags).GetValue(cache)==0,"outside baseline skips all initial outside lanes");
    outside[4]&=~255u;Call(cache,"Update",outside,4);Check((int)cache.GetType().GetProperty("RawChangedCount",flags).GetValue(cache)==1&&(int)cache.GetType().GetProperty("ChangedCount",flags).GetValue(cache)==0&&((int[])Get(cache,"FrustumCounts"))[0]==1,"initial unowned visible lane updates raw/frustum state without a renderer action");
    Call(cache,"Invalidate",5);Call(cache,"Update",outside,4);Check((int)cache.GetType().GetProperty("ChangedCount",flags).GetValue(cache)==1,"forced lifecycle invalidation survives outside priming");
    string result="INCREMENTAL_MOTION_CPU_PASS checks="+checks+"; retained native flags through normal turn/walk/projection lag, only visible/uncertain deltas reveal, no stale new hides or confirmation progress, fresh incremental admission, bounded aged recovery, real fault restoration and outside priming. No client visual/frame claim.";
    System.IO.File.WriteAllText("@@OUT@@/incremental-motion-cpu.txt",result);return result;
}
finally{Call(engine,"RestoreAll");foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);}
