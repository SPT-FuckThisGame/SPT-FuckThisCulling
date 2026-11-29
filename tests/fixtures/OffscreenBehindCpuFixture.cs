// CPU-only reflection fixture. No rendering, GPU work or lifecycle hooks.
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var engineType=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
var slotType=KitQuerySlotType(assembly);
int checks=0;void Check(bool value,string message){checks++;if(!value)throw new Exception("Offscreen behind fixture: "+message);}
// Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the CPU paths read through a null fallback.
var settings=KitSettings(assembly,("PreservedShadowRadius",1e9f),("StableQueries",1),("CoverJitterCycle",false),("HideBudget",8),("MaxExternalStatusChecksPerFrame",2),("MaxAge",6),("StartupHideWarmupSeconds",0f),("StartupMaxNewHidesPerFrame",3),("OffscreenBehindHides",false),("OffscreenBehindHidesPerFrame",2),("DisableHiddenLodGroups",false),("DecalVisibleSharePercent",0f),("PreservedShadowMinDiameter",0f));
var host=KitHost(assembly,null,0);var engine=KitEngine(assembly,4,settings,host,null);
var behindSetting=KitGet(settings,"OffscreenBehindHides");var perFrame=KitGet(settings,"OffscreenBehindHidesPerFrame");
// The kit initializes the full registry; restore the minimal state this fixture always ran with.
KitSet(engine,"_pc",null);KitSet(KitFollowLanes(engine),"_gate",null);KitSet(KitPipeline(engine),"_mask",0);KitSet(KitRegistry(engine),"_open",false);KitSet(KitConfirmation(engine),"_admissionToken",-1);KitSet(KitPipeline(engine),"_slots",Array.CreateInstance(slotType,0));
var cache=KitGet(engine,"_deltaCache");
var objects=new List<GameObject>();var renderers=new List<MeshRenderer>();var data=new uint[5];
bool Owned(int index)=>KitOwned(engine,index);
bool BehindHide(int index)=>(bool)KitCall(KitLedger(engine),"IsBehindHide",index);
// Behind state lives in the BehindHides component (EngineCore.Behind): the queue count, the active flag and the per-slot lane flag.
int QueuedCount()=>(int)KitGet(KitBehind(engine),"QueuedCount");
bool BehindActive()=>(bool)KitGet(KitBehind(engine),"Active");
bool Lane(int index)=>(bool)KitCall(KitBehind(engine),"IsLane",index);
int HiddenCount()=>(int)KitGet(KitLedger(engine),"BehindHiddenCount");
void NewFrame()=>KitSet(KitScheduler(engine),"_budgetFrame",-1);
uint Far(int reason)=>(uint)(3|(reason<<2));
const uint Margin=3|(12<<2),Hold=3|(56<<2);
uint Word(params uint[] lanes){uint word=0;for(int i=0;i<lanes.Length;i++)word|=(lanes[i]&255u)<<(i*8);return word;}
void Consume(uint packed){NewFrame();data[4]=packed;KitConsume(engine,data,false);}
void Reset(){KitRestoreAll(engine);KitCall(KitConfirmation(engine),"ResetClassification");KitSet(engine,"_retained",null);KitSet(KitConsumer(engine),"_holdNewOcclusion",false);KitSet(KitOptic(engine),"_opticLive",false);NewFrame();foreach(var renderer in renderers)renderer.enabled=true;}
try
{
    for(int i=0;i<4;i++)
    {
        var go=new GameObject("FuckThisCulling behind CPU renderer "+i);objects.Add(go);var renderer=go.AddComponent<MeshRenderer>();renderers.Add(renderer);
        renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
        KitInjectEntry(engine,renderer,0);
    }
    // Disabled (default): behind reasons are ordinary outside state; no lanes, queue, hides or behind bit.
    Consume(Word(Far(52),Far(48),Far(55),Far(50)));
    Check(!BehindActive()&&QueuedCount()==0&&HiddenCount()==0&&Enumerable.Range(0,4).All(i=>!Owned(i)&&!Lane(i)),"disabled setting creates no lane flags, queue or hide");
    Check(Enumerable.Range(0,4).All(i=>!(bool)KitCall(cache,"IsBehindHold",i)),"disabled setting tracks no behind bit");
    Check((long)KitGetAny(engine,"BehindQueuedTotal")==0&&(long)KitGetAny(engine,"BehindAppliedTotal")==0,"disabled setting counts nothing");

    // Enabled with a budget of two: priority is directly-behind first (bucket 0), then 2, 4, 7.
    KitSet(behindSetting,"_typedValue",true);Reset();
    Consume(Word(Far(52),Far(48),Far(55),Far(50)));
    Check(BehindActive()&&QueuedCount()==2&&Owned(1)&&Owned(3)&&!Owned(0)&&!Owned(2),"budget of two applies buckets 0 and 2 first (lanes 1 and 3), leaving 4 and 7 queued");
    Check(BehindHide(1)&&BehindHide(3)&&HiddenCount()==2&&!KitDesired(engine,1)&&!KitAdmitted(engine,1),"behind hides carry the flag and no proof state (not desired/admitted)");
    Consume(Word(Far(52),Far(48),Far(55),Far(50)));
    Check(Owned(0)&&Owned(2)&&QueuedCount()==0&&HiddenCount()==4&&(long)KitGetAny(engine,"BehindAppliedTotal")==4,"next frame drains the remaining buckets 4 then 7");
    KitSet(perFrame,"_typedValue",1);

    // Radius rule: far -> hold (reason 56) keeps the hide; margin, visible and uncertain reveal immediately.
    Consume(Word(Hold,Margin,Hold,Hold));
    Check(Owned(0)&&!Owned(1)&&Owned(2)&&Owned(3)&&!BehindHide(1)&&HiddenCount()==3,"behind->within-radius keeps hidden; behind->margin reveals immediately");
    Consume(Word(Hold,Margin,2,0));
    Check(Owned(0)&&!Owned(2)&&!Owned(3)&&HiddenCount()==1,"uncertain and visible results reveal behind hides immediately");
    long revealed=(long)KitGetAny(engine,"BehindRevealedTotal");
    Check(revealed==3,"revealed counter counts every behind reveal (observed "+revealed+")");
    // Proven occluded in view: the hide becomes an ordinary hide.
    Consume(Word(1,Margin,2,0));
    Check(Owned(0)&&!BehindHide(0)&&KitDesired(engine,0)&&HiddenCount()==0,"occluded-in-view clears behindHide and keeps an ordinary desired hide");

    // A one-per-frame budget with equal buckets applies one per frame; revalidation drops stale entries.
    Reset();
    Consume(Word(Far(48),Far(48),Far(48),Far(48)));
    Check(HiddenCount()==1&&QueuedCount()==3,"one-per-frame budget applies a single hide");
    KitCall(KitRegistry(engine),"BumpVersion",1);KitCall(KitRegistry(engine),"BumpVersion",2);
    Consume(Word(Far(48),Far(48),Far(48),Far(48)));
    Check(QueuedCount()==0&&HiddenCount()==2&&!Owned(1)&&!Owned(2),"entries whose version changed after queueing are dropped, not applied");
    Reset();
    Consume(Word(Far(48),Far(48),Far(48),Far(48)));
    KitSetGeneration(engine,2);
    Consume(Word(Far(48),Far(48),Far(48),Far(48)));
    Check(HiddenCount()==1&&Enumerable.Range(0,4).Count(Owned)==1,"generation mismatch drops queued entries without a hide (only the frame-one hide exists)");
    KitSetGeneration(engine,1);

    // Holds: new occlusion hold and a live optic block application; entries stay queued.
    KitSet(perFrame,"_typedValue",8);Reset();
    KitSet(KitConsumer(engine),"_holdNewOcclusion",true);Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(QueuedCount()==4&&HiddenCount()==0,"hold-new-occlusion queues but never applies");
    KitSet(KitConsumer(engine),"_holdNewOcclusion",false);KitSet(KitOptic(engine),"_opticLive",true);Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(QueuedCount()==4&&HiddenCount()==0,"live optic never applies new behind hides");
    KitSet(KitOptic(engine),"_opticLive",false);Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(QueuedCount()==0&&HiddenCount()==4,"releasing the holds applies the queue");

    // Externally disabled renderers are not touched (ordinary Hide refusal); owned entries are never queued.
    Reset();renderers[2].enabled=false;
    Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(!Owned(2)&&Owned(0)&&Owned(1)&&Owned(3)&&!renderers[2].enabled,"an externally disabled renderer is neither hidden nor re-enabled");

    // Restore paths: RestoreAll (e.g. another camera) re-queues, then re-applies while still far-behind.
    Reset();Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(HiddenCount()==4,"setup: four behind hides");
    KitRestoreAll(engine);
    Check(Enumerable.Range(0,4).All(i=>!Owned(i)&&!BehindHide(i))&&HiddenCount()==0&&QueuedCount()==4,"RestoreAll reveals everything and re-queues far-behind candidates");
    Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(HiddenCount()==4,"re-queued candidates hide again once applying is allowed");

    // Turning the setting off reveals every behind hide immediately and clears the queue and lane flags.
    KitSet(perFrame,"_typedValue",1);Reset();Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    KitSet(behindSetting,"_typedValue",false);Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(!BehindActive()&&HiddenCount()==0&&QueuedCount()==0&&Enumerable.Range(0,4).All(i=>!Owned(i)&&!Lane(i)),"turning the setting off reveals all behind hides, clears the queue and the lane flags");
    long applied=(long)KitGetAny(engine,"BehindAppliedTotal");Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check((long)KitGetAny(engine,"BehindAppliedTotal")==applied&&QueuedCount()==0,"after turning off nothing is queued or applied again");

    // PC uncertain-detail followers: a DRAWN follower (PC desired visible) is taken over with a single owner; hidden followers and
    // startup-retained details stay with the gate. Lane 0 = armed drawn follower, 1 = armed follower hidden by PC, 2 = startup-retained, 3 = plain.
    KitSet(KitGet(settings,"PreservedShadowRadius"),"_typedValue",0f);KitSet(behindSetting,"_typedValue",true);KitSet(perFrame,"_typedValue",8);
    var gateType=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
    var retainedOwnerType=assembly.GetType("FuckThisCulling.PerfectCulling.PcRetainedDetails",true);
    var retainedType=retainedOwnerType.GetNestedType("RetainedDetail",BindingFlags.NonPublic);
    // Constructed through the production constructor: the gate builds its Retained/Lights/LodGroups owners, which KitEmpty would leave null.
    var gate=Activator.CreateInstance(gateType,true);
    var retainedDictionary=typeof(Dictionary<,>).MakeGenericType(typeof(Renderer),retainedType);
    var live=(System.Collections.IDictionary)Activator.CreateInstance(retainedDictionary);var history=(System.Collections.IDictionary)Activator.CreateInstance(retainedDictionary);
    KitSet(gate,"Retained._retainedDetails",live);KitSet(gate,"Retained._retainedHistory",history);
    KitSet(gate,"_details",new HashSet<Renderer>{renderers[0],renderers[1],renderers[2]});KitSet(gate,"_externalEnabledWriters",new HashSet<Renderer>());
    // The gate is captured at construction by the engine and its components; KitUseGate swaps every holder (engine, disabled-LOD controller, shadow policy, follow lanes, gate-hold tracker, behind, suppression).
    KitUseGate(engine,gate);
    var lanesType=KitPcFollow(engine).GetType();
    // A non-default per-consume budget replaces the lanes (production value is a constructor argument); the per-slot follow flags carry over.
    void UseFollowLanes(int perConsume)
    {
        var old=KitPcFollow(engine);var next=KitSetPcFollowBudget(engine,perConsume);
        var follow=(bool[])KitGet(old,"_follow");
        Array.Copy(follow,(bool[])KitGet(next,"_follow"),follow.Length);Array.Copy((bool[])KitGet(old,"_queued"),(bool[])KitGet(next,"_queued"),follow.Length);
    }
    foreach(int i in new[]{0,1,2}){KitCall(KitRegistry(engine),"SetPcMembership",i,true,false);((bool[])KitGet(KitPcFollow(engine),"_follow"))[i]=true;}
    object NewState(bool follower){var s=KitNew(retainedOwnerType,"RetainedDetail");KitSet(s,"Follower",follower);KitSet(s,"Uncertain",follower);KitSet(s,"ExpectedEnabled",true);KitSet(s,"ExpectedForced",false);return s;}
    void SetupFollowers()
    {
        live.Clear();history.Clear();
        var armed=NewState(true);history[renderers[0]]=armed;live[renderers[0]]=armed;
        var hiddenFollower=NewState(true);history[renderers[1]]=hiddenFollower;live[renderers[1]]=hiddenFollower;renderers[1].enabled=false;
        var startup=NewState(false);history[renderers[2]]=startup;live[renderers[2]]=startup;
        // The engine's per-slot history memos are valid only for the ledger's history epoch; the direct dictionary writes above bypass the ledger's writers.
        KitSet(gate,"Retained._historyEpoch",(int)KitGet(gate,"Retained._historyEpoch")+1);
    }
    bool Flag(object state,string name)=>(bool)KitGet(state,name);
    Reset();SetupFollowers();renderers[1].enabled=false;
    Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    var drawnFollower=history[renderers[0]];
    Check(Owned(0)&&BehindHide(0)&&(bool)KitCall(KitLedger(engine),"DisabledHide",0)&&!renderers[0].enabled&&!renderers[0].forceRenderingOff,"a drawn follower is hidden with the PC-detail flavour (enabled=false)");
    Check(Flag(drawnFollower,"Transferred")&&!Flag(drawnFollower,"Uncertain")&&!live.Contains(renderers[0])&&(long)KitGetAny(engine,"BehindFollowerTakeovers")==1,"single owner: the follower released the renderer before the engine hide (follow ended, not live, transferred)");
    Check(!Owned(1)&&!renderers[1].enabled&&Flag(history[renderers[1]],"Uncertain")&&!Flag(history[renderers[1]],"Transferred")&&live.Contains(renderers[1]),"a follower hidden by PC desired visibility is left untouched");
    Check(!Owned(2)&&renderers[2].enabled&&live.Contains(renderers[2])&&!Flag(history[renderers[2]],"Transferred"),"a startup-retained detail stays with the gate");
    Check(Owned(3)&&BehindHide(3),"a plain static renderer is hidden alongside");
    // Entering the margin reveals immediately (exact baseline flags) and the lane is handed back to the follower path.
    UseFollowLanes(1);
    Consume(Word(Margin,Far(49),Far(50),Far(51)));
    Check(!Owned(0)&&!BehindHide(0)&&renderers[0].enabled&&!renderers[0].forceRenderingOff,"margin reveals the followed detail with its exact baseline flags");
    Check((int)KitGet(KitPcFollow(engine),"_budget")==0,"the revealed follow lane is handed back to the follower immediately (consumed the single follow slot)");
    UseFollowLanes((int)KitStatic(lanesType,"DefaultPerConsume"));
    // Setting off restores the exact baseline of a taken-over follower and releases everything.
    Reset();SetupFollowers();renderers[1].enabled=false;
    Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(Owned(0)&&!renderers[0].enabled,"setup: the follower takeover repeats after a reset");
    KitSet(behindSetting,"_typedValue",false);Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(!Owned(0)&&renderers[0].enabled&&!renderers[0].forceRenderingOff&&!Owned(3)&&renderers[3].enabled&&!renderers[3].forceRenderingOff,"setting off restores every taken-over renderer to its exact baseline");
    KitSet(engine,"_pc",null);

    var result="OFFSCREEN_BEHIND_CPU_PASS checks="+checks+"; disabled = no lanes/queue/behind bit, bucket priority and per-frame budget, behind->hold keeps the hide, margin/visible/uncertain reveal immediately, occluded-in-view converts to an ordinary hide, version/generation revalidation, hold-new-occlusion and optic blocks, external disable untouched, RestoreAll re-queue, setting-off reveal, PC follower takeover (drawn follower released then PC-detail hidden with one owner; hidden follower and startup-retained detail untouched; margin reveal restores exact baseline and hands back; setting off restores baseline). CPU-only; no rendering or performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/offscreen-behind-cpu-fixture-"+assembly.GetName().Version.ToString(3)+".txt",result);return result;
}
finally{KitRestoreAll(engine);foreach(var go in objects)Object.DestroyImmediate(go);}
