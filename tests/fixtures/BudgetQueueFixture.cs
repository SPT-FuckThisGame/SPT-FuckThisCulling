// CPU-only reflection fixture. No rendering, GPU work or lifecycle hooks.
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var engineType=assembly.GetType("FuckThisCulling.VisibilityEngine",true);
var pluginType=assembly.GetType("FuckThisCulling.Plugin",true);
var entryType=engineType.GetNestedType("Entry",BindingFlags.NonPublic);
var boxType=engineType.GetNestedType("Box",BindingFlags.NonPublic);
var slotType=engineType.GetNestedType("Slot",BindingFlags.NonPublic);
object Empty(Type type)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
void Set(object obj,string name,object value)=>obj.GetType().GetField(name,flags).SetValue(obj,value);
object Get(object obj,string name)=>obj.GetType().GetField(name,flags).GetValue(obj);
object Call(object obj,string name,params object[] args)=>obj.GetType().GetMethod(name,flags).Invoke(obj,args);
int checks=0;void Check(bool value,string message){checks++;if(!value)throw new Exception("Budget queue fixture: "+message);}
var genericEntry=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("BepInEx.Configuration.ConfigEntry`1")).First(t=>t!=null);
var host=Empty(pluginType);var engine=Empty(engineType);
object Config<T>(string name,T value){var config=Empty(genericEntry.MakeGenericType(typeof(T)));Set(config,"_typedValue",value);Set(host,name,config);return config;}
Config("KeepShadows",true);Config("StableQueries",1);Config("CoverJitterCycle",false);
var hideBudget=Config("HideBudget",1);Config("DisabledCheckBudget",2);Config("MaxAge",6);
var startupWarmupSeconds=Config("StartupHideWarmupSeconds",0f);var startupHideBudget=Config("StartupMaxNewHidesPerFrame",3);
Set(engine,"hideWarmupStartedAt",double.NaN);
Set(engine,"host",host);Set(engine,"pendingHead",-1);Set(engine,"pendingTail",-1);Set(engine,"budgetFrame",-1);
Set(engine,"generation",1);Set(engine,"admissionToken",-1);
foreach(string name in new[]{"owned","desired","retry","waiting","dynamicEntries","expiredRequeue"})Set(engine,name,new List<int>());
foreach(string name in new[]{"Suppressed","InFrustum","AlreadyDisabled"})Set(engine,name,new int[3]);
Set(engine,"applyQueue",new int[4]);Set(engine,"slots",Array.CreateInstance(slotType,0));
var cache=Activator.CreateInstance(assembly.GetType("FuckThisCulling.VisibilityDeltaCache"),flags,null,new object[]{4},null);Set(engine,"deltaCache",cache);
var entries=(System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(entryType));Set(engine,"entries",entries);
var boxes=Array.CreateInstance(boxType,4);Set(engine,"boxes",boxes);
var objects=new List<GameObject>();var renderers=new List<MeshRenderer>();var data=new uint[5];
int Pending()=>(int)Get(engine,"pendingCount");
bool Owned(int index)=>(bool)Get(entries[index],"owned");
void NewFrame()=>Set(engine,"budgetFrame",-1);
int StagedBudget()=>(int)engineType.GetProperty("StagedHideBudget",flags).GetValue(engine);
bool WarmupActive()=>(bool)engineType.GetProperty("HideWarmupActive",flags).GetValue(engine);
void Consume(uint packed,bool debug=false){data[4]=packed;Call(engine,"ConsumeData",data,debug);}
void Reset(){Call(engine,"RestoreAll");Call(engine,"ResetClassification");Set(engine,"retained",null);NewFrame();foreach(var renderer in renderers)renderer.enabled=true;}
void Queue(int index){Call(engine,"AddDesired",index);Set(entries[index],"admitted",true);Call(engine,"QueueHide",index);Set(engine,"reapplyDesired",false);}
try
{
    Check(!WarmupActive()&&StagedBudget()==1,"disabled startup warm-up preserves the base hide budget");
    Set(engine,"hideWarmupStartedAt",Time.realtimeSinceStartupAsDouble-1d);Set(startupWarmupSeconds,"_typedValue",5f);
    Check(WarmupActive()&&StagedBudget()==3,"active startup warm-up raises base budget one to startup budget three");
    Set(hideBudget,"_typedValue",5);
    Check(WarmupActive()&&StagedBudget()==5,"startup warm-up never lowers a base budget above the startup budget");
    Set(hideBudget,"_typedValue",1);Set(startupHideBudget,"_typedValue",4);
    var warmupSlot=Activator.CreateInstance(slotType,true);Set(warmupSlot,"ranged",true);Set(warmupSlot,"sliceCount",3);Set(engine,"retained",warmupSlot);Set(engine,"stagedPath",true);
    Check(WarmupActive()&&StagedBudget()==2,"staged startup warm-up uses ceiling division of the raised budget across three slices");
    Set(engine,"stagedPath",false);Set(engine,"retained",null);Set(startupHideBudget,"_typedValue",3);
    Set(engine,"hideWarmupStartedAt",Time.realtimeSinceStartupAsDouble-31d);
    Check(!WarmupActive()&&StagedBudget()==1,"expired startup warm-up returns to the base hide budget");
    Set(engine,"hideWarmupStartedAt",Time.realtimeSinceStartupAsDouble-1d);Set(startupWarmupSeconds,"_typedValue",0f);
    Check(!WarmupActive()&&StagedBudget()==1,"live zero duration disables warm-up despite a recent commit timestamp");
    Set(startupWarmupSeconds,"_typedValue",5f);
    Check(WarmupActive()&&StagedBudget()==3,"live duration changes re-enable warm-up within the commit window");
    Set(startupWarmupSeconds,"_typedValue",0f);Set(engine,"hideWarmupStartedAt",double.NaN);

    for(int i=0;i<4;i++)
    {
        var go=new GameObject("FuckThisCulling budget CPU renderer "+i);objects.Add(go);var renderer=go.AddComponent<MeshRenderer>();renderers.Add(renderer);
        renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
        var entry=Activator.CreateInstance(entryType,true);Set(entry,"renderer",renderer);Set(entry,"kind",(byte)0);entries.Add(entry);
        var box=Activator.CreateInstance(boxType);Set(box,"valid",1u);boxes.SetValue(box,i);
    }
    Consume(0x01010101);
    Check(((List<int>)Get(engine,"owned")).Count==1&&Pending()==0&&((List<int>)Get(engine,"waiting")).Count==3,"one hide; three mature admissions remain scheduled under shared budget");
    long writes=(long)Get(engine,"StateWrites");
    for(int i=0;i<8;i++)Consume(0x01010101);
    Check((long)Get(engine,"StateWrites")==writes&&Pending()==0&&((List<int>)Get(engine,"waiting")).Count==3,"same-frame repeated consumption cannot exceed admission/hide budget");
    int first=((List<int>)Get(engine,"waiting"))[0],next=((List<int>)Get(engine,"waiting"))[1];
    uint visible=0x01010101u&~(255u<<(first*8));Consume(visible);
    Check(!(bool)Get(entries[first],"waiting")&&((List<int>)Get(engine,"waiting")).Count==2,"new visible classification cancels mature admission immediately");
    uint uncertain=visible&~(255u<<(next*8));uncertain|=2u<<(next*8);Consume(uncertain);
    Check(!(bool)Get(entries[next],"waiting")&&((List<int>)Get(engine,"waiting")).Count==1,"new uncertain classification cancels next mature admission immediately");
    int survivor=((List<int>)Get(engine,"waiting"))[0];NewFrame();Consume(uncertain);
    Check(Owned(survivor)&&Pending()==0&&((List<int>)Get(engine,"waiting")).Count==0,"remaining mature candidate drains on next simulated frame");

    Reset();Queue(0);Queue(1);Queue(2);Call(engine,"CancelHide",1,false);
    Check((int)Get(engine,"pendingHead")==0&&(int)Get(entries[0],"pendingNext")==2&&(int)Get(entries[2],"pendingPrevious")==0,"middle cancellation preserves intrusive FIFO links");
    Set(entries[0],"version",(int)Get(entries[0],"version")+1);NewFrame();Call(engine,"PumpSuppression",false);
    Check(!Owned(0)&&Owned(2)&&Pending()==0&&(int)Get(engine,"queueVisits")==2&&(int)Get(engine,"hideAttempts")==1,"stale head costs a queue visit, not the apply budget: the next valid entry hides in the same frame under a one-hide budget");
    Reset();Queue(0);Queue(1);Set(engine,"generation",2);NewFrame();Call(engine,"PumpSuppression",false);
    Check(!Owned(0)&&!Owned(1)&&Pending()==0,"generation mismatch discards stale queue without hide");
    var visitBudget=Config("HideQueueVisitBudget",2);Set(hideBudget,"_typedValue",3);
    Check((int)engineType.GetProperty("StagedQueueVisitBudget",flags).GetValue(engine)==3,"queue visit budget is never below the effective hide budget");
    Set(visitBudget,"_typedValue",2);Set(hideBudget,"_typedValue",1);Reset();Queue(0);Queue(1);Queue(2);
    Set(entries[0],"version",(int)Get(entries[0],"version")+1);Set(entries[1],"version",(int)Get(entries[1],"version")+1);NewFrame();Call(engine,"PumpSuppression",false);
    Check(!Owned(2)&&Pending()==1&&(int)Get(engine,"queueVisits")==2,"queue visits stop at the visit budget even when no hide was applied");
    Set(hideBudget,"_typedValue",1);Set(host,"HideQueueVisitBudget",null);

    Reset();Queue(0);Queue(1);Call(engine,"PumpSuppression",true);
    Check(Pending()==0&&((List<int>)Get(engine,"owned")).Count==0,"debug clears queued suppression");
    Queue(0);Queue(1);Call(engine,"ResetClassification");
    Check(Pending()==0&&(int)Get(engine,"pendingHead")==-1&&(int)Get(engine,"pendingTail")==-1,"classification reset clears queue and endpoints");
    Queue(0);Call(engine,"RestoreAll");Check(Pending()==0,"full restore clears queued suppression");
    Queue(0);var freezeSlot=Activator.CreateInstance(slotType,true);Set(freezeSlot,"token",50);Set(engine,"retained",freezeSlot);Set(engine,"applied",true);
    Call(engine,"ToggleFreeze");Check(Pending()==0&&(bool)engineType.GetProperty("Frozen",flags).GetValue(engine),"freeze clears pending queue");
    Call(engine,"ToggleFreeze");Check(!(bool)engineType.GetProperty("Frozen",flags).GetValue(engine),"resume restores normal state");

    Reset();Set(hideBudget,"_typedValue",4);foreach(var renderer in renderers)renderer.enabled=false;Consume(0x01010101);
    Check(((List<int>)Get(engine,"retry")).Count==4&&Pending()==0,"native-disabled entries move to status-only retry set");
    writes=(long)Get(engine,"StateWrites");NewFrame();Set(engine,"ExternalDisabledChecks",0);
    foreach(var entry in entries)Set(entry,"nextStatusCheck",-1f);
    for(int i=0;i<20;i++)Consume(0x01010101);
    Check((long)Get(engine,"StateWrites")==writes&&(int)Get(engine,"ApplyOperations")==0,"repeated native-disabled entries produce no writes or apply operations");
    Check((int)Get(engine,"statusChecks")==2&&(int)Get(engine,"ExternalDisabledChecks")<=2,"status checks remain bounded across repeated same-frame callbacks");
    Set(hideBudget,"_typedValue",1);renderers[0].enabled=true;Set(entries[0],"nextStatusCheck",-1f);Set(engine,"retryCursor",((List<int>)Get(engine,"retry")).IndexOf(0));NewFrame();Call(engine,"PumpSuppression",false);
    Check(Owned(0)&&!((bool)Get(entries[0],"retry")),"native re-enable returns through suppression queue and acquires ownership");

    Reset();Set(hideBudget,"_typedValue",2);Queue(0);Queue(1);Call(engine,"PumpSuppression",false);
    Check(Owned(0)&&Owned(1),"targeted expiry setup owns two desired admitted entries");
    foreach(int index in new[]{2,3}){Call(engine,"AddDesired",index);Set(entries[index],"admitted",true);}
    Set(hideBudget,"_typedValue",1);Set(engine,"reapplyDesired",false);Set(engine,"expiryFrame",-1);NewFrame();
    var beforeExpiry=((List<int>)Get(engine,"owned")).ToArray();var expired=(List<int>)Get(engine,"expiredRequeue");
    var expectedExpired=beforeExpiry.Reverse().Take(Math.Min(beforeExpiry.Length,1)).ToArray();
    Call(engine,"ExpireHeldVisibility");
    Check(!(bool)Get(engine,"reapplyDesired"),"targeted expiry does not request a full desired requeue");
    Check(expired.SequenceEqual(expectedExpired),"targeted expiry records exactly the owned indices restored within HideBudget");
    Check(expectedExpired.All(index=>!Owned(index))&&beforeExpiry.Except(expectedExpired).All(Owned),"targeted expiry restores only its bounded owned subset");
    Set(engine,"holdNewOcclusion",false);Call(engine,"PumpSuppressionOnly",false);
    Check(expectedExpired.All(index=>(bool)Get(entries[index],"pending")||Owned(index)),"targeted expiry pump requeues or reapplies every restored index");
    Check(new[]{2,3}.All(index=>!(bool)Get(entries[index],"pending")&&!Owned(index)),"targeted expiry pump leaves unrelated desired admitted unowned entries unqueued");
    Check(expired.Count==0,"targeted expiry pump drains expiredRequeue");

    Set(engine,"expiryFrame",-1);NewFrame();Call(engine,"ExpireHeldVisibility");
    Check(expired.Count==1,"full requeue setup retains an expired index");
    Set(engine,"reapplyDesired",true);Call(engine,"PumpSuppressionOnly",false);
    Check(((List<int>)Get(engine,"desired")).All(index=>(bool)Get(entries[index],"pending")||Owned(index)),"explicit full requeue still queues every eligible desired entry");
    Check(new[]{2,3}.All(index=>(bool)Get(entries[index],"pending")||Owned(index)),"explicit full requeue includes unrelated desired admitted unowned entries");
    Check(!(bool)Get(engine,"reapplyDesired")&&expired.Count==0,"explicit full requeue clears its flag and expiredRequeue");

    Set(engine,"queryInterval",1);
    Check((int)engineType.GetProperty("EffectiveMaxAge",flags).GetValue(engine)==6,"effective age stays six frames for EveryFrame cadence with MaxAge six");
    Set(engine,"queryInterval",3);
    Check((int)engineType.GetProperty("EffectiveMaxAge",flags).GetValue(engine)==8,"effective age includes two cadence frames for queryInterval three with MaxAge six");

    Reset();Consume(0);Call(cache,"Invalidate",2);Consume(0);
    Check((int)cache.GetType().GetProperty("ChangedCount",flags).GetValue(cache)==1,"invalidating unchanged raw state re-emits one lane");
    Check(((int[])Get(cache,"ChangedIndices"))[0]==2&&((byte[])Get(cache,"CurrentStates"))[0]==0&&((byte[])Get(cache,"PreviousStates"))[0]==255,"invalidated lane carries correct index and fresh previous-state sentinel");
    var dynamicIndices=(List<int>)Get(engine,"dynamicEntries");dynamicIndices.Add(0);dynamicIndices.Add(1);
    var slot=Activator.CreateInstance(slotType,true);Set(slot,"data",new uint[]{0,0,0,0,0x01010101});
    Set(slot,"entryVersions",new[]{(int)Get(entries[0],"version"),(int)Get(entries[1],"version")-1,0,0});
    Call(engine,"ValidateCoverageResult",slot);uint masked=((uint[])Get(slot,"data"))[4];
    Check((masked&3)==1&&((masked>>8)&3)==2,"matching incarnation retained and mismatched dynamic incarnation becomes uncertain");
    Check(((masked>>16)&0xffff)==0x0101,"version masking preserves unrelated lanes");
    var result="BUDGET_QUEUE_FIXTURE_PASS checks="+checks+"; active/expired/disabled startup warm-up, live warm-up duration and ceiling-divided staged hide budgets, FIFO cancellation, stale versions/generations, debug/freeze/reset, bounded native-disabled checks, re-enable, targeted expiry and full desired requeue, cadence-adjusted effective age, forced deltas and dynamic result masking. CPU-only; no rendering or performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/budget-queue-fixture-"+assembly.GetName().Version.ToString(3)+".txt",result);return result;
}
finally{Call(engine,"RestoreAll");foreach(var go in objects)Object.DestroyImmediate(go);}
