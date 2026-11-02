// CPU-only reflection fixture. No rendering, GPU work or lifecycle hooks.
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var engineType=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
var slotType=engineType.GetNestedType("Slot",BindingFlags.NonPublic);
int checks=0;void Check(bool value,string message){checks++;if(!value)throw new Exception("Budget queue fixture: "+message);}
// Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the CPU paths read through a null fallback.
var settings=KitSettings(assembly,("KeepShadows",true),("StableQueries",1),("CoverJitterCycle",false),("HideBudget",1),("MaxExternalStatusChecksPerFrame",2),("MaxAge",6),("StartupHideWarmupSeconds",0f),("StartupMaxNewHidesPerFrame",3),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f),("PreservedShadowMinDiameter",0f));
var engine=KitEngine(assembly,4,settings,KitHost(assembly,null,0),null);var cfg=KitSettingsOf(engine);
var hideBudget=KitGet(cfg,"HideBudget");var startupWarmupSeconds=KitGet(cfg,"StartupHideWarmupSeconds");var startupHideBudget=KitGet(cfg,"StartupMaxNewHidesPerFrame");
// The kit initializes the full registry; restore the minimal uninitialized state this fixture always ran with.
KitSet(engine,"_pc",null);KitSet(engine,"_mask",0);KitSet(engine,"_registryReady",false);KitSet(engine,"_admissionToken",-1);KitSet(engine,"_slots",Array.CreateInstance(slotType,0));KitSet(engine,"_expiredRequeue",new List<int>());
var entries=(System.Collections.IList)KitGet(engine,"_entries");var cache=KitGet(engine,"_deltaCache");
var objects=new List<GameObject>();var renderers=new List<MeshRenderer>();var data=new uint[5];
int Pending()=>KitPendingCount(engine);
bool Owned(int index)=>KitOwned(engine,index);
void NewFrame()=>KitSet(engine,"_budgetFrame",-1);
int StagedBudget()=>(int)KitGet(engine,"EffectiveHideBudget");
bool WarmupActive()=>(bool)KitGet(engine,"HideWarmupActive");
void Consume(uint packed,bool debug=false){data[4]=packed;KitConsume(engine,data,debug);}
void Reset(){KitRestoreAll(engine);KitCall(engine,"ResetClassification");KitSet(engine,"_retained",null);NewFrame();foreach(var renderer in renderers)renderer.enabled=true;}
void Queue(int index){KitCall(engine,"AddDesired",index);KitSet(entries[index],"admitted",true);KitCall(engine,"QueueHide",index);KitSet(engine,"_reapplyDesired",false);}
try
{
    Check(!WarmupActive()&&StagedBudget()==1,"disabled startup warm-up preserves the base hide budget");
    KitSet(engine,"hideWarmupStartedAt",Time.realtimeSinceStartupAsDouble-1d);KitSet(startupWarmupSeconds,"_typedValue",5f);
    Check(WarmupActive()&&StagedBudget()==3,"active startup warm-up raises base budget one to startup budget three");
    KitSet(hideBudget,"_typedValue",5);
    Check(WarmupActive()&&StagedBudget()==5,"startup warm-up never lowers a base budget above the startup budget");
    KitSet(hideBudget,"_typedValue",1);KitSet(startupHideBudget,"_typedValue",4);
    KitSet(startupHideBudget,"_typedValue",3);
    KitSet(engine,"hideWarmupStartedAt",Time.realtimeSinceStartupAsDouble-31d);
    Check(!WarmupActive()&&StagedBudget()==1,"expired startup warm-up returns to the base hide budget");
    KitSet(engine,"hideWarmupStartedAt",Time.realtimeSinceStartupAsDouble-1d);KitSet(startupWarmupSeconds,"_typedValue",0f);
    Check(!WarmupActive()&&StagedBudget()==1,"live zero duration disables warm-up despite a recent commit timestamp");
    KitSet(startupWarmupSeconds,"_typedValue",5f);
    Check(WarmupActive()&&StagedBudget()==3,"live duration changes re-enable warm-up within the commit window");
    KitSet(startupWarmupSeconds,"_typedValue",0f);KitSet(engine,"hideWarmupStartedAt",double.NaN);

    for(int i=0;i<4;i++)
    {
        var go=new GameObject("FuckThisCulling budget CPU renderer "+i);objects.Add(go);var renderer=go.AddComponent<MeshRenderer>();renderers.Add(renderer);
        renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
        KitInjectEntry(engine,renderer,0);
    }
    Consume(0x01010101);
    Check(KitOwnedCount(engine)==1&&Pending()==0&&((List<int>)KitGet(engine,"_waiting")).Count==3,"one hide; three mature admissions remain scheduled under shared budget");
    long writes=(long)KitGet(engine,"StateWrites");
    for(int i=0;i<8;i++)Consume(0x01010101);
    Check((long)KitGet(engine,"StateWrites")==writes&&Pending()==0&&((List<int>)KitGet(engine,"_waiting")).Count==3,"same-frame repeated consumption cannot exceed admission/hide budget");
    int first=((List<int>)KitGet(engine,"_waiting"))[0],next=((List<int>)KitGet(engine,"_waiting"))[1];
    uint visible=0x01010101u&~(255u<<(first*8));Consume(visible);
    Check(!KitWaiting(engine,first)&&((List<int>)KitGet(engine,"_waiting")).Count==2,"new visible classification cancels mature admission immediately");
    uint uncertain=visible&~(255u<<(next*8));uncertain|=2u<<(next*8);Consume(uncertain);
    Check(!KitWaiting(engine,next)&&((List<int>)KitGet(engine,"_waiting")).Count==1,"new uncertain classification cancels next mature admission immediately");
    int survivor=((List<int>)KitGet(engine,"_waiting"))[0];NewFrame();Consume(uncertain);
    Check(Owned(survivor)&&Pending()==0&&((List<int>)KitGet(engine,"_waiting")).Count==0,"remaining mature candidate drains on next simulated frame");

    Reset();Queue(0);Queue(1);Queue(2);KitCall(engine,"CancelHide",1,false);
    Check((int)KitGet(engine,"_pendingHead")==0&&(int)KitGet(entries[0],"pendingNext")==2&&(int)KitGet(entries[2],"pendingPrevious")==0,"middle cancellation preserves intrusive FIFO links");
    KitSet(entries[0],"version",(int)KitGet(entries[0],"version")+1);NewFrame();KitCall(engine,"PumpSuppression",false);
    Check(!Owned(0)&&Owned(2)&&Pending()==0&&(int)KitGet(engine,"_queueVisits")==2&&(int)KitGet(engine,"_hideAttempts")==1,"stale head costs a queue visit, not the apply budget: the next valid entry hides in the same frame under a one-hide budget");
    Reset();Queue(0);Queue(1);KitSet(engine,"_generation",2);NewFrame();KitCall(engine,"PumpSuppression",false);
    Check(!Owned(0)&&!Owned(1)&&Pending()==0,"generation mismatch discards stale queue without hide");
    var visitBudget=KitGet(cfg,"HideQueueVisitBudget");KitSet(visitBudget,"_typedValue",2);KitSet(hideBudget,"_typedValue",3);
    Check((int)KitGet(engine,"EffectiveQueueVisitBudget")==3,"queue visit budget is never below the effective hide budget");
    KitSet(visitBudget,"_typedValue",2);KitSet(hideBudget,"_typedValue",1);Reset();Queue(0);Queue(1);Queue(2);
    KitSet(entries[0],"version",(int)KitGet(entries[0],"version")+1);KitSet(entries[1],"version",(int)KitGet(entries[1],"version")+1);NewFrame();KitCall(engine,"PumpSuppression",false);
    Check(!Owned(2)&&Pending()==1&&(int)KitGet(engine,"_queueVisits")==2,"queue visits stop at the visit budget even when no hide was applied");
    // 1024 is SettingDefaults.MaxHideQueueVisitsPerFrame, the value the engine used while this entry was absent.
    KitSet(hideBudget,"_typedValue",1);KitSet(visitBudget,"_typedValue",1024);

    Reset();Queue(0);Queue(1);KitCall(engine,"PumpSuppression",true);
    Check(Pending()==0&&KitOwnedCount(engine)==0,"debug clears queued suppression");
    Queue(0);Queue(1);KitCall(engine,"ResetClassification");
    Check(Pending()==0&&(int)KitGet(engine,"_pendingHead")==-1&&(int)KitGet(engine,"_pendingTail")==-1,"classification reset clears queue and endpoints");
    Queue(0);KitCall(engine,"RestoreAll");Check(Pending()==0,"full restore clears queued suppression");
    Queue(0);var freezeSlot=KitNew(engine,"Slot");KitSet(freezeSlot,"token",50);KitSet(engine,"_retained",freezeSlot);KitSet(engine,"_applied",true);
    KitCall(engine,"ToggleFreeze");Check(Pending()==0&&(bool)KitGet(engine,"Frozen"),"freeze clears pending queue");
    KitCall(engine,"ToggleFreeze");Check(!(bool)KitGet(engine,"Frozen"),"resume restores normal state");

    Reset();KitSet(hideBudget,"_typedValue",4);foreach(var renderer in renderers)renderer.enabled=false;Consume(0x01010101);
    Check(((List<int>)KitGet(engine,"_retry")).Count==4&&Pending()==0,"native-disabled entries move to status-only retry set");
    writes=(long)KitGet(engine,"StateWrites");NewFrame();KitSet(engine,"ExternalDisabledChecks",0);
    foreach(var entry in entries)KitSet(entry,"nextStatusCheck",-1f);
    for(int i=0;i<20;i++)Consume(0x01010101);
    Check((long)KitGet(engine,"StateWrites")==writes&&(int)KitGet(engine,"ApplyOperations")==0,"repeated native-disabled entries produce no writes or apply operations");
    Check((int)KitGet(engine,"_statusChecks")==2&&(int)KitGet(engine,"ExternalDisabledChecks")<=2,"status checks remain bounded across repeated same-frame callbacks");
    KitSet(hideBudget,"_typedValue",1);renderers[0].enabled=true;KitSet(entries[0],"nextStatusCheck",-1f);KitSet(engine,"_retryCursor",((List<int>)KitGet(engine,"_retry")).IndexOf(0));NewFrame();KitCall(engine,"PumpSuppression",false);
    Check(Owned(0)&&!((bool)KitGet(entries[0],"retry")),"native re-enable returns through suppression queue and acquires ownership");

    Reset();KitSet(hideBudget,"_typedValue",2);Queue(0);Queue(1);KitCall(engine,"PumpSuppression",false);
    Check(Owned(0)&&Owned(1),"targeted expiry setup owns two desired admitted entries");
    foreach(int index in new[]{2,3}){KitCall(engine,"AddDesired",index);KitSet(entries[index],"admitted",true);}
    KitSet(hideBudget,"_typedValue",1);KitSet(engine,"_reapplyDesired",false);KitSet(engine,"_expiryFrame",-1);NewFrame();
    var beforeExpiry=((List<int>)KitGet(engine,"_owned")).ToArray();var expired=(List<int>)KitGet(engine,"_expiredRequeue");
    var expectedExpired=beforeExpiry.Reverse().Take(Math.Min(beforeExpiry.Length,1)).ToArray();
    KitCall(engine,"ExpireHeldVisibility");
    Check(!(bool)KitGet(engine,"_reapplyDesired"),"targeted expiry does not request a full desired requeue");
    Check(expired.SequenceEqual(expectedExpired),"targeted expiry records exactly the owned indices restored within HideBudget");
    Check(expectedExpired.All(index=>!Owned(index))&&beforeExpiry.Except(expectedExpired).All(Owned),"targeted expiry restores only its bounded owned subset");
    KitSet(engine,"_holdNewOcclusion",false);KitCall(engine,"PumpSuppressionOnly",false);
    Check(expectedExpired.All(index=>KitPending(engine,index)||Owned(index)),"targeted expiry pump requeues or reapplies every restored index");
    Check(new[]{2,3}.All(index=>!KitPending(engine,index)&&!Owned(index)),"targeted expiry pump leaves unrelated desired admitted unowned entries unqueued");
    Check(expired.Count==0,"targeted expiry pump drains expiredRequeue");

    KitSet(engine,"_expiryFrame",-1);NewFrame();KitCall(engine,"ExpireHeldVisibility");
    Check(expired.Count==1,"full requeue setup retains an expired index");
    KitSet(engine,"_reapplyDesired",true);KitCall(engine,"PumpSuppressionOnly",false);
    Check(((List<int>)KitGet(engine,"_desired")).All(index=>KitPending(engine,index)||Owned(index)),"explicit full requeue still queues every eligible desired entry");
    Check(new[]{2,3}.All(index=>KitPending(engine,index)||Owned(index)),"explicit full requeue includes unrelated desired admitted unowned entries");
    Check(!(bool)KitGet(engine,"_reapplyDesired")&&expired.Count==0,"explicit full requeue clears its flag and expiredRequeue");

    Reset();Consume(0);KitCall(cache,"Invalidate",2);Consume(0);
    Check((int)KitGet(cache,"ChangedCount")==1,"invalidating unchanged raw state re-emits one lane");
    Check(((int[])KitGet(cache,"ChangedIndices"))[0]==2&&((byte[])KitGet(cache,"CurrentStates"))[0]==0&&((byte[])KitGet(cache,"PreviousStates"))[0]==255,"invalidated lane carries correct index and fresh previous-state sentinel");
    var dynamicIndices=(List<int>)KitGet(engine,"_dynamicEntries");dynamicIndices.Add(0);dynamicIndices.Add(1);
    var slot=KitNew(engine,"Slot");KitSet(slot,"data",new uint[]{0,0,0,0,0x01010101});
    KitSet(slot,"entryVersions",new[]{(int)KitGet(entries[0],"version"),(int)KitGet(entries[1],"version")-1,0,0});
    KitCall(engine,"ValidateCoverageResult",slot);uint masked=((uint[])KitGet(slot,"data"))[4];
    Check((masked&3)==1&&((masked>>8)&3)==2,"matching incarnation retained and mismatched dynamic incarnation becomes uncertain");
    Check(((masked>>16)&0xffff)==0x0101,"version masking preserves unrelated lanes");
    var result="BUDGET_QUEUE_FIXTURE_PASS checks="+checks+"; active/expired/disabled startup warm-up, live warm-up duration and ceiling-divided hide budgets, FIFO cancellation, stale versions/generations, debug/freeze/reset, bounded native-disabled checks, re-enable, targeted expiry and full desired requeue, forced deltas and dynamic result masking. CPU-only; no rendering or performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/budget-queue-fixture-"+assembly.GetName().Version.ToString(3)+".txt",result);return result;
}
finally{KitRestoreAll(engine);foreach(var go in objects)Object.DestroyImmediate(go);}
