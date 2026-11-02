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
    foreach(string n in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline"}){var f=et.GetField(n,flags);f.SetValue(engine,Activator.CreateInstance(f.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"_boxes",Array.CreateInstance(boxType,capacity));Set(engine,"_applyQueue",new int[capacity]);Set(engine,"_slots",Array.CreateInstance(slotType,3));Set(engine,"_deltaCache",Activator.CreateInstance(a.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),flags,null,new object[]{capacity},null));return engine;
}
const int n=1024;var engine=Engine(n);var host=Get(engine,"_host");Set(host,"StableQueries",Config(3));Set(host,"HideBudget",Config(0));Set(host,"MaxExternalStatusChecksPerFrame",Config(0));
var entries=(System.Collections.IList)Get(engine,"_entries");var boxArray=(Array)Get(engine,"_boxes");
var entryType=et.GetNestedType("Entry",BindingFlags.NonPublic);var valid=Activator.CreateInstance(boxType);Set(valid,"valid",1u);
for(int i=0;i<n;i++){entries.Add(Activator.CreateInstance(entryType,true));boxArray.SetValue(valid,i);}
var data=new uint[4+n/4];for(int i=4;i<data.Length;i++)data[i]=0x01010101u;
int token=0;
void Consume(bool fresh=true,bool frame=true)
{
    var slot=Activator.CreateInstance(slotType,true);Set(slot,"token",fresh?++token:token);Set(slot,"queryProjection",Matrix4x4.identity);Set(engine,"_retained",slot);if(frame)Set(engine,"_budgetFrame",-1);Call(engine,"ConsumeData",data,false);
}
var waiting=(List<int>)Get(engine,"_waiting");
try
{
    Consume();Check(waiting.Count==n&&(int)Get(engine,"ConfirmationVisits")==0,"all candidates schedule without a confirmation scan");
    Consume();Check((int)Get(engine,"ConfirmationVisits")==0,"not-yet-due candidates are not visited");Consume();
    Check(waiting.Count==n&&(int)Get(engine,"ConfirmationVisits")==0,"mature cohort waits without a bulk admission when budget is zero");
    foreach(int index in new[]{0,512,1023}){int shift=(index&3)*8;data[4+index/4]&=~(255u<<shift);}Consume();
    Check(waiting.Count==n-3&&!(bool)Get(entries[0],"waiting")&&!(bool)Get(entries[512],"waiting")&&!(bool)Get(entries[1023],"waiting"),"new visible results cancel head middle and tail");
    Check((int)Get(engine,"_confirmationHead")==1&&(int)Get(engine,"_confirmationTail")==1022,"FIFO endpoints survive O1 cancellations");
    Set(host,"HideBudget",Config(2));Consume();
    Check((int)Get(engine,"ConfirmationVisits")==2&&waiting.Count==n-5,"only two mature admissions drain under budget");
    Check((bool)Get(entries[1],"admitted")&&(bool)Get(entries[2],"admitted")&&!(bool)Get(entries[3],"admitted"),"FIFO order is independent of swap-removed list order");
    long clock=(long)Get(engine,"_confirmationClock");Consume(false,false);
    Check((long)Get(engine,"_confirmationClock")==clock&&waiting.Count==n-5,"same retained token neither advances proof nor exceeds frame budget");
    Set(engine,"_budgetFrame",-1);Call(engine,"PumpSuppression",false);
    Check(waiting.Count==n-7&&(bool)Get(entries[3],"admitted")&&(bool)Get(entries[4],"admitted"),"due work drains next frame without another readback");
    Call(engine,"InvalidateEntry",5);Check(!(bool)Get(entries[5],"waiting"),"geometry invalidation removes scheduled proof");
    Set(host,"HideBudget",Config(0));Consume();
    Check((bool)Get(entries[5],"waiting")&&(int)Get(engine,"_confirmationTail")==5&&!(bool)Get(entries[5],"admitted"),"invalidated same-state lane starts a fresh deadline at tail");
    Set(engine,"_holdNewOcclusion",true);clock=(long)Get(engine,"_confirmationClock");Consume();
    Check((long)Get(engine,"_confirmationClock")==clock&&(int)Get(engine,"ConfirmationVisits")==0,"moving stale data cannot advance or drain new-hide proof");
    Set(engine,"_holdNewOcclusion",false);Call(engine,"ResetClassification");
    Check(waiting.Count==0&&(int)Get(engine,"_confirmationHead")==-1&&(int)Get(engine,"_confirmationTail")==-1,"proof generation reset clears list and queue");
    Check((long)Get(engine,"StateWrites")==0,"null-renderer scheduling fixture never writes native state");
    string result="CONFIRMATION_SCHEDULE_CPU_PASS checks="+checks+"; large cohort, due clock, no waiting scan, budgeted maturity, head/middle/tail cancellation, FIFO order, retained token/frame budget, geometry reproof, stale holds and reset. CPU-only.";
    System.IO.File.WriteAllText("@@OUT@@/confirmation-schedule-cpu.txt",result);return result;
}
finally{Call(engine,"RestoreAll");}
