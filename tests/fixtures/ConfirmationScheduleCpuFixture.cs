// CPU-only registry/version/lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches, scene stepping or game loot initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Coverage geometry fixture: "+why);}
// Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the CPU paths read through a null fallback.
var settings=KitSettings(a,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("KeepShadows",false),("CoverJitterCycle",false),("StableQueries",3),("BoundsScale",1.05f),("BoundsPadding",.75f),("HideBudget",0),("MaxExternalStatusChecksPerFrame",0),("StartupHideWarmupSeconds",0f),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f),("PreservedShadowMinDiameter",0f));
var modPaths=a.GetType("FuckThisCulling.ModPaths",true);KitSet(modPaths,"_pluginDir","@@OUT@@/coverage-trace-fixture");
const int n=1024;var engine=KitEngine(a,n,settings,KitHost(a,null,"D"),null);
var hideBudget=KitGet(KitSettingsOf(engine),"HideBudget");
for(int i=0;i<n;i++)KitInjectEntry(engine,null,0);
var data=new uint[4+n/4];for(int i=4;i<data.Length;i++)data[i]=0x01010101u;
int token=0;
void Consume(bool fresh=true,bool frame=true)
{
    var slot=KitNew(engine,"Slot");KitSet(slot,"token",fresh?++token:token);KitSet(slot,"queryProjection",Matrix4x4.identity);KitSet(engine,"_retained",slot);if(frame)KitSet(engine,"_budgetFrame",-1);KitConsume(engine,data,false);
}
var waiting=(List<int>)KitGet(engine,"_waiting");
try
{
    Consume();Check(waiting.Count==n&&(int)KitGet(engine,"ConfirmationVisits")==0,"all candidates schedule without a confirmation scan");
    Consume();Check((int)KitGet(engine,"ConfirmationVisits")==0,"not-yet-due candidates are not visited");Consume();
    Check(waiting.Count==n&&(int)KitGet(engine,"ConfirmationVisits")==0,"mature cohort waits without a bulk admission when budget is zero");
    foreach(int index in new[]{0,512,1023}){int shift=(index&3)*8;data[4+index/4]&=~(255u<<shift);}Consume();
    Check(waiting.Count==n-3&&!KitWaiting(engine,0)&&!KitWaiting(engine,512)&&!KitWaiting(engine,1023),"new visible results cancel head middle and tail");
    Check((int)KitGet(engine,"_confirmationHead")==1&&(int)KitGet(engine,"_confirmationTail")==1022,"FIFO endpoints survive O1 cancellations");
    KitSet(hideBudget,"_typedValue",2);Consume();
    Check((int)KitGet(engine,"ConfirmationVisits")==2&&waiting.Count==n-5,"only two mature admissions drain under budget");
    Check(KitAdmitted(engine,1)&&KitAdmitted(engine,2)&&!KitAdmitted(engine,3),"FIFO order is independent of swap-removed list order");
    long clock=(long)KitGet(engine,"_confirmationClock");Consume(false,false);
    Check((long)KitGet(engine,"_confirmationClock")==clock&&waiting.Count==n-5,"same retained token neither advances proof nor exceeds frame budget");
    KitSet(engine,"_budgetFrame",-1);KitCall(engine,"PumpSuppression",false);
    Check(waiting.Count==n-7&&KitAdmitted(engine,3)&&KitAdmitted(engine,4),"due work drains next frame without another readback");
    KitCall(engine,"InvalidateEntry",5);Check(!KitWaiting(engine,5),"geometry invalidation removes scheduled proof");
    KitSet(hideBudget,"_typedValue",0);Consume();
    Check(KitWaiting(engine,5)&&(int)KitGet(engine,"_confirmationTail")==5&&!KitAdmitted(engine,5),"invalidated same-state lane starts a fresh deadline at tail");
    KitSet(engine,"_holdNewOcclusion",true);clock=(long)KitGet(engine,"_confirmationClock");Consume();
    Check((long)KitGet(engine,"_confirmationClock")==clock&&(int)KitGet(engine,"ConfirmationVisits")==0,"moving stale data cannot advance or drain new-hide proof");
    KitSet(engine,"_holdNewOcclusion",false);KitCall(engine,"ResetClassification");
    Check(waiting.Count==0&&(int)KitGet(engine,"_confirmationHead")==-1&&(int)KitGet(engine,"_confirmationTail")==-1,"proof generation reset clears list and queue");
    Check((long)KitGet(engine,"StateWrites")==0,"null-renderer scheduling fixture never writes native state");
    string result="CONFIRMATION_SCHEDULE_CPU_PASS checks="+checks+"; large cohort, due clock, no waiting scan, budgeted maturity, head/middle/tail cancellation, FIFO order, retained token/frame budget, geometry reproof, stale holds and reset. CPU-only.";
    System.IO.File.WriteAllText("@@OUT@@/confirmation-schedule-cpu.txt",result);return result;
}
finally{KitRestoreAll(engine);KitSet(modPaths,"_pluginDir",null);}
