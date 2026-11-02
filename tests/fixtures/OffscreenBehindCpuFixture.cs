// CPU-only reflection fixture. No rendering, GPU work or lifecycle hooks.
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var engineType=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
var pluginType=assembly.GetType("FuckThisCulling.Plugin",true);
var entryType=engineType.GetNestedType("Entry",BindingFlags.NonPublic);
var boxType=engineType.GetNestedType("Box",BindingFlags.NonPublic);
var slotType=engineType.GetNestedType("Slot",BindingFlags.NonPublic);
object Empty(Type type)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
void Set(object obj,string name,object value)=>obj.GetType().GetField(name,flags).SetValue(obj,value);
object Get(object obj,string name)=>obj.GetType().GetField(name,flags).GetValue(obj);
object Call(object obj,string name,params object[] args)=>obj.GetType().GetMethod(name,flags).Invoke(obj,args);
int checks=0;void Check(bool value,string message){checks++;if(!value)throw new Exception("Offscreen behind fixture: "+message);}
var genericEntry=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("BepInEx.Configuration.ConfigEntry`1")).First(t=>t!=null);
var host=Empty(pluginType);var engine=Empty(engineType);
object Config<T>(string name,T value){var config=Empty(genericEntry.MakeGenericType(typeof(T)));Set(config,"_typedValue",value);Set(host,name,config);return config;}
Config("KeepShadows",true);Config("StableQueries",1);Config("CoverJitterCycle",false);
Config("HideBudget",8);Config("MaxExternalStatusChecksPerFrame",2);Config("MaxAge",6);
Config("StartupHideWarmupSeconds",0f);Config("StartupMaxNewHidesPerFrame",3);
var behindSetting=Config("OffscreenBehindHides",false);var perFrame=Config("OffscreenBehindHidesPerFrame",2);
Set(engine,"hideWarmupStartedAt",double.NaN);
Set(engine,"_host",host);Set(engine,"_pendingHead",-1);Set(engine,"_pendingTail",-1);Set(engine,"_budgetFrame",-1);
Set(engine,"_generation",1);Set(engine,"_admissionToken",-1);
foreach(string name in new[]{"_owned","_desired","_retry","_waiting","_dynamicEntries","_expiredRequeue"})Set(engine,name,new List<int>());
foreach(string name in new[]{"Suppressed","InFrustum","AlreadyDisabled"})Set(engine,name,new int[3]);
Set(engine,"_applyQueue",new int[4]);Set(engine,"_slots",Array.CreateInstance(slotType,0));
var cache=Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),flags,null,new object[]{4},null);Set(engine,"_deltaCache",cache);
var entries=(System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(entryType));Set(engine,"_entries",entries);
var boxes=Array.CreateInstance(boxType,4);Set(engine,"_boxes",boxes);
var objects=new List<GameObject>();var renderers=new List<MeshRenderer>();var data=new uint[5];
bool Owned(int index)=>(bool)Get(entries[index],"owned");
bool BehindHide(int index)=>(bool)Get(entries[index],"behindHide");
int QueuedCount()=>(int)Get(engine,"_behindQueuedCount");
int HiddenCount()=>Get(engine,"_behindHidden")==null?0:((List<int>)Get(engine,"_behindHidden")).Count;
void NewFrame()=>Set(engine,"_budgetFrame",-1);
uint Far(int reason)=>(uint)(3|(reason<<2));
const uint Margin=3|(12<<2),Hold=3|(56<<2);
uint Word(params uint[] lanes){uint word=0;for(int i=0;i<lanes.Length;i++)word|=(lanes[i]&255u)<<(i*8);return word;}
void Consume(uint packed){NewFrame();data[4]=packed;Call(engine,"ConsumeData",data,false);}
void Reset(){Call(engine,"RestoreAll");Call(engine,"ResetClassification");Set(engine,"_retained",null);Set(engine,"_holdNewOcclusion",false);Set(engine,"_opticLive",false);NewFrame();foreach(var renderer in renderers)renderer.enabled=true;}
try
{
    for(int i=0;i<4;i++)
    {
        var go=new GameObject("FuckThisCulling behind CPU renderer "+i);objects.Add(go);var renderer=go.AddComponent<MeshRenderer>();renderers.Add(renderer);
        renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
        var entry=Activator.CreateInstance(entryType,true);Set(entry,"renderer",renderer);Set(entry,"kind",(byte)0);entries.Add(entry);
        var box=Activator.CreateInstance(boxType);Set(box,"valid",1u);boxes.SetValue(box,i);
    }
    // Disabled (default): behind reasons are ordinary outside state; no lanes, queue, hides or behind bit.
    Consume(Word(Far(52),Far(48),Far(55),Far(50)));
    Check(!(bool)Get(engine,"_behindActive")&&QueuedCount()==0&&HiddenCount()==0&&Enumerable.Range(0,4).All(i=>!Owned(i)&&!(bool)Get(entries[i],"behindLane")),"disabled setting creates no lane flags, queue or hide");
    Check(Enumerable.Range(0,4).All(i=>!(bool)cache.GetType().GetMethod("IsBehindHold",flags).Invoke(cache,new object[]{i})),"disabled setting tracks no behind bit");
    Check((long)Get(engine,"BehindQueuedTotal")==0&&(long)Get(engine,"BehindAppliedTotal")==0,"disabled setting counts nothing");

    // Enabled with a budget of two: priority is directly-behind first (bucket 0), then 2, 4, 7.
    Set(behindSetting,"_typedValue",true);Reset();
    Consume(Word(Far(52),Far(48),Far(55),Far(50)));
    Check((bool)Get(engine,"_behindActive")&&QueuedCount()==2&&Owned(1)&&Owned(3)&&!Owned(0)&&!Owned(2),"budget of two applies buckets 0 and 2 first (lanes 1 and 3), leaving 4 and 7 queued");
    Check(BehindHide(1)&&BehindHide(3)&&HiddenCount()==2&&!(bool)Get(entries[1],"desired")&&!(bool)Get(entries[1],"admitted"),"behind hides carry the flag and no proof state (not desired/admitted)");
    Consume(Word(Far(52),Far(48),Far(55),Far(50)));
    Check(Owned(0)&&Owned(2)&&QueuedCount()==0&&HiddenCount()==4&&(long)Get(engine,"BehindAppliedTotal")==4,"next frame drains the remaining buckets 4 then 7");
    Set(perFrame,"_typedValue",1);

    // Radius rule: far -> hold (reason 56) keeps the hide; margin, visible and uncertain reveal immediately.
    Consume(Word(Hold,Margin,Hold,Hold));
    Check(Owned(0)&&!Owned(1)&&Owned(2)&&Owned(3)&&!BehindHide(1)&&HiddenCount()==3,"behind->within-radius keeps hidden; behind->margin reveals immediately");
    Consume(Word(Hold,Margin,2,0));
    Check(Owned(0)&&!Owned(2)&&!Owned(3)&&HiddenCount()==1,"uncertain and visible results reveal behind hides immediately");
    long revealed=(long)Get(engine,"BehindRevealedTotal");
    Check(revealed==3,"revealed counter counts every behind reveal (observed "+revealed+")");
    // Proven occluded in view: the hide becomes an ordinary hide.
    Consume(Word(1,Margin,2,0));
    Check(Owned(0)&&!BehindHide(0)&&(bool)Get(entries[0],"desired")&&HiddenCount()==0,"occluded-in-view clears behindHide and keeps an ordinary desired hide");

    // A one-per-frame budget with equal buckets applies one per frame; revalidation drops stale entries.
    Reset();
    Consume(Word(Far(48),Far(48),Far(48),Far(48)));
    Check(HiddenCount()==1&&QueuedCount()==3,"one-per-frame budget applies a single hide");
    Set(entries[1],"version",(int)Get(entries[1],"version")+1);Set(entries[2],"version",(int)Get(entries[2],"version")+1);
    Consume(Word(Far(48),Far(48),Far(48),Far(48)));
    Check(QueuedCount()==0&&HiddenCount()==2&&!Owned(1)&&!Owned(2),"entries whose version changed after queueing are dropped, not applied");
    Reset();
    Consume(Word(Far(48),Far(48),Far(48),Far(48)));
    Set(engine,"_generation",2);
    Consume(Word(Far(48),Far(48),Far(48),Far(48)));
    Check(HiddenCount()==1&&Enumerable.Range(0,4).Count(Owned)==1,"generation mismatch drops queued entries without a hide (only the frame-one hide exists)");
    Set(engine,"_generation",1);

    // Holds: new occlusion hold and a live optic block application; entries stay queued.
    Set(perFrame,"_typedValue",8);Reset();
    Set(engine,"_holdNewOcclusion",true);Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(QueuedCount()==4&&HiddenCount()==0,"hold-new-occlusion queues but never applies");
    Set(engine,"_holdNewOcclusion",false);Set(engine,"_opticLive",true);Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(QueuedCount()==4&&HiddenCount()==0,"live optic never applies new behind hides");
    Set(engine,"_opticLive",false);Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(QueuedCount()==0&&HiddenCount()==4,"releasing the holds applies the queue");

    // Externally disabled renderers are not touched (ordinary Hide refusal); owned entries are never queued.
    Reset();renderers[2].enabled=false;
    Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(!Owned(2)&&Owned(0)&&Owned(1)&&Owned(3)&&!renderers[2].enabled,"an externally disabled renderer is neither hidden nor re-enabled");

    // Restore paths: RestoreAll (e.g. another camera) re-queues, then re-applies while still far-behind.
    Reset();Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(HiddenCount()==4,"setup: four behind hides");
    Call(engine,"RestoreAll");
    Check(Enumerable.Range(0,4).All(i=>!Owned(i)&&!BehindHide(i))&&HiddenCount()==0&&QueuedCount()==4,"RestoreAll reveals everything and re-queues far-behind candidates");
    Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(HiddenCount()==4,"re-queued candidates hide again once applying is allowed");

    // Turning the setting off reveals every behind hide immediately and clears the queue and lane flags.
    Set(perFrame,"_typedValue",1);Reset();Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Set(behindSetting,"_typedValue",false);Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(!(bool)Get(engine,"_behindActive")&&HiddenCount()==0&&QueuedCount()==0&&Enumerable.Range(0,4).All(i=>!Owned(i)&&!(bool)Get(entries[i],"behindLane")),"turning the setting off reveals all behind hides, clears the queue and the lane flags");
    long applied=(long)Get(engine,"BehindAppliedTotal");Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check((long)Get(engine,"BehindAppliedTotal")==applied&&QueuedCount()==0,"after turning off nothing is queued or applied again");

    Config("_debugSetting",false);
    // PC uncertain-detail followers: a DRAWN follower (PC desired visible) is taken over with a single owner; hidden followers and
    // startup-retained details stay with the gate. Lane 0 = armed drawn follower, 1 = armed follower hidden by PC, 2 = startup-retained, 3 = plain.
    Set(Get(host,"KeepShadows"),"_typedValue",false);Set(behindSetting,"_typedValue",true);Set(perFrame,"_typedValue",8);
    var gateType=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
    var retainedType=gateType.GetNestedType("RetainedDetail",BindingFlags.NonPublic);
    var gate=Empty(gateType);
    var retainedDictionary=typeof(Dictionary<,>).MakeGenericType(typeof(Renderer),retainedType);
    var live=(System.Collections.IDictionary)Activator.CreateInstance(retainedDictionary);var history=(System.Collections.IDictionary)Activator.CreateInstance(retainedDictionary);
    Set(gate,"_retainedDetails",live);Set(gate,"_retainedHistory",history);
    Set(gate,"_details",new HashSet<Renderer>{renderers[0],renderers[1],renderers[2]});Set(gate,"_externalEnabledWriters",new HashSet<Renderer>());
    Set(engine,"_pc",gate);
    foreach(int i in new[]{0,1,2}){Set(entries[i],"pc",true);Set(entries[i],"pcFollow",true);}
    object NewState(bool follower){var s=Activator.CreateInstance(retainedType,true);Set(s,"Follower",follower);Set(s,"Uncertain",follower);Set(s,"ExpectedEnabled",true);Set(s,"ExpectedForced",false);return s;}
    void SetupFollowers()
    {
        live.Clear();history.Clear();
        var armed=NewState(true);history[renderers[0]]=armed;live[renderers[0]]=armed;
        var hiddenFollower=NewState(true);history[renderers[1]]=hiddenFollower;live[renderers[1]]=hiddenFollower;renderers[1].enabled=false;
        var startup=NewState(false);history[renderers[2]]=startup;live[renderers[2]]=startup;
    }
    bool Flag(object state,string name)=>(bool)Get(state,name);
    Reset();SetupFollowers();renderers[1].enabled=false;
    Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    var drawnFollower=history[renderers[0]];
    Check(Owned(0)&&BehindHide(0)&&(bool)Get(entries[0],"disabledHide")&&!renderers[0].enabled&&!renderers[0].forceRenderingOff,"a drawn follower is hidden with the PC-detail flavour (enabled=false)");
    Check(Flag(drawnFollower,"Transferred")&&!Flag(drawnFollower,"Uncertain")&&!live.Contains(renderers[0])&&(long)Get(engine,"BehindFollowerTakeovers")==1,"single owner: the follower released the renderer before the engine hide (follow ended, not live, transferred)");
    Check(!Owned(1)&&!renderers[1].enabled&&Flag(history[renderers[1]],"Uncertain")&&!Flag(history[renderers[1]],"Transferred")&&live.Contains(renderers[1]),"a follower hidden by PC desired visibility is left untouched");
    Check(!Owned(2)&&renderers[2].enabled&&live.Contains(renderers[2])&&!Flag(history[renderers[2]],"Transferred"),"a startup-retained detail stays with the gate");
    Check(Owned(3)&&BehindHide(3),"a plain static renderer is hidden alongside");
    // Entering the margin reveals immediately (exact baseline flags) and the lane is handed back to the follower path.
    Set(engine,"pcFollowPerConsumeOverride",1);Set(engine,"_pcFollowBudget",0);
    Consume(Word(Margin,Far(49),Far(50),Far(51)));
    Check(!Owned(0)&&!BehindHide(0)&&renderers[0].enabled&&!renderers[0].forceRenderingOff,"margin reveals the followed detail with its exact baseline flags");
    Check((int)Get(engine,"_pcFollowBudget")==0,"the revealed follow lane is handed back to the follower immediately (consumed the single follow slot)");
    Set(engine,"pcFollowPerConsumeOverride",0);
    // Setting off restores the exact baseline of a taken-over follower and releases everything.
    Reset();SetupFollowers();renderers[1].enabled=false;
    Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(Owned(0)&&!renderers[0].enabled,"setup: the follower takeover repeats after a reset");
    Set(behindSetting,"_typedValue",false);Consume(Word(Far(48),Far(49),Far(50),Far(51)));
    Check(!Owned(0)&&renderers[0].enabled&&!renderers[0].forceRenderingOff&&!Owned(3)&&renderers[3].enabled&&!renderers[3].forceRenderingOff,"setting off restores every taken-over renderer to its exact baseline");
    Set(engine,"_pc",null);

    var result="OFFSCREEN_BEHIND_CPU_PASS checks="+checks+"; disabled = no lanes/queue/behind bit, bucket priority and per-frame budget, behind->hold keeps the hide, margin/visible/uncertain reveal immediately, occluded-in-view converts to an ordinary hide, version/generation revalidation, hold-new-occlusion and optic blocks, external disable untouched, RestoreAll re-queue, setting-off reveal, PC follower takeover (drawn follower released then PC-detail hidden with one owner; hidden follower and startup-retained detail untouched; margin reveal restores exact baseline and hands back; setting off restores baseline). CPU-only; no rendering or performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/offscreen-behind-cpu-fixture-"+assembly.GetName().Version.ToString(3)+".txt",result);return result;
}
finally{Call(engine,"RestoreAll");foreach(var go in objects)Object.DestroyImmediate(go);}
