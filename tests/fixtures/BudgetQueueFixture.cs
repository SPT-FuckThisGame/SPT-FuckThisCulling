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
KitSet(engine,"_pc",null);KitSet(KitConsumer(engine),"_gate",null);KitSet(KitLifecycle(engine),"_gate",null);KitSet(engine,"_mask",0);KitSet(KitRegistry(engine),"_open",false);KitSet(KitConfirmation(engine),"_admissionToken",-1);KitSet(engine,"_slots",Array.CreateInstance(slotType,0));
var cache=KitGet(engine,"_deltaCache");
var objects=new List<GameObject>();var renderers=new List<MeshRenderer>();var data=new uint[5];
int Pending()=>KitPendingCount(engine);
bool Owned(int index)=>KitOwned(engine,index);
void NewFrame()=>KitNewFrame(engine);
int StagedBudget()=>(int)KitGet(KitScheduler(engine),"EffectiveHideBudget");
bool WarmupActive()=>(bool)KitGet(KitScheduler(engine),"HideWarmupActive");
void Consume(uint packed,bool debug=false){data[4]=packed;KitConsume(engine,data,debug);}
void Reset(){KitRestoreAll(engine);KitCall(KitConfirmation(engine),"ResetClassification");KitSet(engine,"_retained",null);NewFrame();foreach(var renderer in renderers)renderer.enabled=true;}
void Queue(int index){KitCall(KitConfirmation(engine),"AddDesired",index);KitCall(KitCandidates(engine),"SetAdmitted",index,true);KitCall(KitScheduler(engine),"QueueHide",index);KitSet(KitConfirmation(engine),"_reapplyDesired",false);}
object Hq()=>KitHideQueue(engine);
int RetryPosition(int slot){var queue=Hq();int count=(int)KitGet(queue,"RetryCount");for(int position=0;position<count;position++)if((int)KitCall(queue,"RetryAt",position)==slot)return position;return -1;}
try
{
    Check(!WarmupActive()&&StagedBudget()==1,"disabled startup warm-up preserves the base hide budget");
    KitCall(KitScheduler(engine),"StartWarmup",Time.realtimeSinceStartupAsDouble-1d);KitSet(startupWarmupSeconds,"_typedValue",5f);
    Check(WarmupActive()&&StagedBudget()==3,"active startup warm-up raises base budget one to startup budget three");
    KitSet(hideBudget,"_typedValue",5);
    Check(WarmupActive()&&StagedBudget()==5,"startup warm-up never lowers a base budget above the startup budget");
    KitSet(hideBudget,"_typedValue",1);KitSet(startupHideBudget,"_typedValue",4);
    KitSet(startupHideBudget,"_typedValue",3);
    KitCall(KitScheduler(engine),"StartWarmup",Time.realtimeSinceStartupAsDouble-31d);
    Check(!WarmupActive()&&StagedBudget()==1,"expired startup warm-up returns to the base hide budget");
    KitCall(KitScheduler(engine),"StartWarmup",Time.realtimeSinceStartupAsDouble-1d);KitSet(startupWarmupSeconds,"_typedValue",0f);
    Check(!WarmupActive()&&StagedBudget()==1,"live zero duration disables warm-up despite a recent commit timestamp");
    KitSet(startupWarmupSeconds,"_typedValue",5f);
    Check(WarmupActive()&&StagedBudget()==3,"live duration changes re-enable warm-up within the commit window");
    KitSet(startupWarmupSeconds,"_typedValue",0f);KitCall(KitScheduler(engine),"StartWarmup",double.NaN);

    for(int i=0;i<4;i++)
    {
        var go=new GameObject("FuckThisCulling budget CPU renderer "+i);objects.Add(go);var renderer=go.AddComponent<MeshRenderer>();renderers.Add(renderer);
        renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
        KitInjectEntry(engine,renderer,0);
    }
    Consume(0x01010101);
    Check(KitOwnedCount(engine)==1&&Pending()==0&&KitWaitingCount(engine)==3,"one hide; three mature admissions remain scheduled under shared budget");
    long writes=(long)KitGet(engine,"StateWrites");
    for(int i=0;i<8;i++)Consume(0x01010101);
    Check((long)KitGet(engine,"StateWrites")==writes&&Pending()==0&&KitWaitingCount(engine)==3,"same-frame repeated consumption cannot exceed admission/hide budget");
    int first=(int)KitCall(KitCandidates(engine),"WaitingAt",0),next=(int)KitCall(KitCandidates(engine),"WaitingAt",1);
    uint visible=0x01010101u&~(255u<<(first*8));Consume(visible);
    Check(!KitWaiting(engine,first)&&KitWaitingCount(engine)==2,"new visible classification cancels mature admission immediately");
    uint uncertain=visible&~(255u<<(next*8));uncertain|=2u<<(next*8);Consume(uncertain);
    Check(!KitWaiting(engine,next)&&KitWaitingCount(engine)==1,"new uncertain classification cancels next mature admission immediately");
    int survivor=(int)KitCall(KitCandidates(engine),"WaitingAt",0);NewFrame();Consume(uncertain);
    Check(Owned(survivor)&&Pending()==0&&KitWaitingCount(engine)==0,"remaining mature candidate drains on next simulated frame");

    Reset();Queue(0);Queue(1);Queue(2);KitCall(KitScheduler(engine),"CancelHide",1,false);
    Check((int)KitGet(Hq(),"PendingHead")==0&&(int)KitCall(Hq(),"PendingNext",0)==2&&(int)KitCall(Hq(),"PendingPrevious",2)==0,"middle cancellation preserves intrusive FIFO links");
    KitCall(KitRegistry(engine),"BumpVersion",0);NewFrame();KitPump(engine,false);
    Check(!Owned(0)&&Owned(2)&&Pending()==0&&(int)KitGet(KitScheduler(engine),"_queueVisits")==2&&(int)KitGet(KitScheduler(engine),"_hideAttempts")==1,"stale head costs a queue visit, not the apply budget: the next valid entry hides in the same frame under a one-hide budget");
    Reset();Queue(0);Queue(1);KitSetGeneration(engine,2);NewFrame();KitPump(engine,false);
    Check(!Owned(0)&&!Owned(1)&&Pending()==0,"generation mismatch discards stale queue without hide");
    var visitBudget=KitGet(cfg,"HideQueueVisitBudget");KitSet(visitBudget,"_typedValue",2);KitSet(hideBudget,"_typedValue",3);
    Check((int)KitGet(KitScheduler(engine),"EffectiveQueueVisitBudget")==3,"queue visit budget is never below the effective hide budget");
    KitSet(visitBudget,"_typedValue",2);KitSet(hideBudget,"_typedValue",1);Reset();Queue(0);Queue(1);Queue(2);
    KitCall(KitRegistry(engine),"BumpVersion",0);KitCall(KitRegistry(engine),"BumpVersion",1);NewFrame();KitPump(engine,false);
    Check(!Owned(2)&&Pending()==1&&(int)KitGet(KitScheduler(engine),"_queueVisits")==2,"queue visits stop at the visit budget even when no hide was applied");
    // 1024 is SettingDefaults.MaxHideQueueVisitsPerFrame, the value the engine used while this entry was absent.
    KitSet(hideBudget,"_typedValue",1);KitSet(visitBudget,"_typedValue",1024);

    Reset();Queue(0);Queue(1);KitPump(engine,true);
    Check(Pending()==0&&KitOwnedCount(engine)==0,"debug clears queued suppression");
    Queue(0);Queue(1);KitCall(KitConfirmation(engine),"ResetClassification");
    Check(Pending()==0&&(int)KitGet(Hq(),"PendingHead")==-1&&(int)KitGet(Hq(),"PendingTail")==-1,"classification reset clears queue and endpoints");
    Queue(0);KitCall(engine,"RestoreAll");Check(Pending()==0,"full restore clears queued suppression");
    Queue(0);var freezeSlot=KitNew(engine,"Slot");KitSet(freezeSlot,"token",50);KitSet(engine,"_retained",freezeSlot);KitSet(KitConsumer(engine),"_applied",true);
    KitCall(engine,"ToggleFreeze");Check(Pending()==0&&(bool)KitGet(engine,"Frozen"),"freeze clears pending queue");
    KitCall(engine,"ToggleFreeze");Check(!(bool)KitGet(engine,"Frozen"),"resume restores normal state");

    Reset();KitSet(hideBudget,"_typedValue",4);foreach(var renderer in renderers)renderer.enabled=false;Consume(0x01010101);
    Check((int)KitGet(Hq(),"RetryCount")==4&&Pending()==0,"native-disabled entries move to status-only retry set");
    writes=(long)KitGet(engine,"StateWrites");NewFrame();KitCall(KitScheduler(engine),"ResetDisabledChecks");
    for(int statusSlot=0;statusSlot<(int)KitGet(KitRegistry(engine),"Count");statusSlot++)KitCall(Hq(),"SetNextStatusCheck",statusSlot,-1f);
    for(int i=0;i<20;i++)Consume(0x01010101);
    Check((long)KitGet(engine,"StateWrites")==writes&&(int)KitGet(engine,"ApplyOperations")==0,"repeated native-disabled entries produce no writes or apply operations");
    Check((int)KitGet(KitScheduler(engine),"_statusChecks")==2&&(int)KitGet(engine,"ExternalDisabledChecks")<=2,"status checks remain bounded across repeated same-frame callbacks");
    KitSet(hideBudget,"_typedValue",1);renderers[0].enabled=true;KitCall(Hq(),"SetNextStatusCheck",0,-1f);KitSet(KitScheduler(engine),"_retryCursor",RetryPosition(0));NewFrame();KitPump(engine,false);
    Check(Owned(0)&&!(bool)KitCall(Hq(),"IsRetry",0),"native re-enable returns through suppression queue and acquires ownership");

    Reset();KitSet(hideBudget,"_typedValue",2);Queue(0);Queue(1);KitPump(engine,false);
    Check(Owned(0)&&Owned(1),"targeted expiry setup owns two desired admitted entries");
    foreach(int index in new[]{2,3}){KitCall(KitConfirmation(engine),"AddDesired",index);KitCall(KitCandidates(engine),"SetAdmitted",index,true);}
    KitSet(hideBudget,"_typedValue",1);KitSet(KitConfirmation(engine),"_reapplyDesired",false);KitSet(KitConsumer(engine),"_expiryFrame",-1);NewFrame();
    var beforeExpiry=Enumerable.Range(0,KitOwnedCount(engine)).Select(position=>(int)KitCall(KitLedger(engine),"OwnedAt",position)).ToArray();var expired=(List<int>)KitGet(KitConfirmation(engine),"_expiredRequeue");
    var expectedExpired=beforeExpiry.Reverse().Take(Math.Min(beforeExpiry.Length,1)).ToArray();
    KitCall(KitConsumer(engine),"ExpireHeldVisibility",KitConsumeContext(engine,false));
    Check(!(bool)KitGet(KitConfirmation(engine),"_reapplyDesired"),"targeted expiry does not request a full desired requeue");
    Check(expired.SequenceEqual(expectedExpired),"targeted expiry records exactly the owned indices restored within HideBudget");
    Check(expectedExpired.All(index=>!Owned(index))&&beforeExpiry.Except(expectedExpired).All(Owned),"targeted expiry restores only its bounded owned subset");
    KitSet(KitConsumer(engine),"_holdNewOcclusion",false);KitCall(KitConsumer(engine),"PumpSuppressionOnly",KitConsumeContext(engine,false));
    Check(expectedExpired.All(index=>KitPending(engine,index)||Owned(index)),"targeted expiry pump requeues or reapplies every restored index");
    Check(new[]{2,3}.All(index=>!KitPending(engine,index)&&!Owned(index)),"targeted expiry pump leaves unrelated desired admitted unowned entries unqueued");
    Check(expired.Count==0,"targeted expiry pump drains expiredRequeue");

    KitSet(KitConsumer(engine),"_expiryFrame",-1);NewFrame();KitCall(KitConsumer(engine),"ExpireHeldVisibility",KitConsumeContext(engine,false));
    Check(expired.Count==1,"full requeue setup retains an expired index");
    KitSet(KitConfirmation(engine),"_reapplyDesired",true);KitCall(KitConsumer(engine),"PumpSuppressionOnly",KitConsumeContext(engine,false));
    Check(Enumerable.Range(0,KitDesiredCount(engine)).Select(position=>(int)KitCall(KitCandidates(engine),"DesiredAt",position)).All(index=>KitPending(engine,index)||Owned(index)),"explicit full requeue still queues every eligible desired entry");
    Check(new[]{2,3}.All(index=>KitPending(engine,index)||Owned(index)),"explicit full requeue includes unrelated desired admitted unowned entries");
    Check(!(bool)KitGet(KitConfirmation(engine),"_reapplyDesired")&&expired.Count==0,"explicit full requeue clears its flag and expiredRequeue");

    Reset();Consume(0);KitCall(cache,"Invalidate",2);Consume(0);
    Check((int)KitGet(cache,"ChangedCount")==1,"invalidating unchanged raw state re-emits one lane");
    Check(((int[])KitGet(cache,"ChangedIndices"))[0]==2&&((byte[])KitGet(cache,"CurrentStates"))[0]==0&&((byte[])KitGet(cache,"PreviousStates"))[0]==255,"invalidated lane carries correct index and fresh previous-state sentinel");
    var dynamicSlots=(List<int>)KitGet(KitRegistry(engine),"_dynamicSlots");dynamicSlots.Add(0);dynamicSlots.Add(1);
    var slot=KitNew(engine,"Slot");KitSet(slot,"data",new uint[]{0,0,0,0,0x01010101});
    KitSet(slot,"entryVersions",new[]{KitVersion(engine,0),KitVersion(engine,1)-1,0,0});
    KitCall(engine,"ValidateCoverageResult",slot);uint masked=((uint[])KitGet(slot,"data"))[4];
    Check((masked&3)==1&&((masked>>8)&3)==2,"matching incarnation retained and mismatched dynamic incarnation becomes uncertain");
    Check(((masked>>16)&0xffff)==0x0101,"version masking preserves unrelated lanes");
    var result="BUDGET_QUEUE_FIXTURE_PASS checks="+checks+"; active/expired/disabled startup warm-up, live warm-up duration and ceiling-divided hide budgets, FIFO cancellation, stale versions/generations, debug/freeze/reset, bounded native-disabled checks, re-enable, targeted expiry and full desired requeue, forced deltas and dynamic result masking. CPU-only; no rendering or performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/budget-queue-fixture-"+assembly.GetName().Version.ToString(3)+".txt",result);return result;
}
finally{KitRestoreAll(engine);foreach(var go in objects)Object.DestroyImmediate(go);}
