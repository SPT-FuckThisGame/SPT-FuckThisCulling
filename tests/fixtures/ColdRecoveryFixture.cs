// Unity execution bridge METHOD BODY. Primary builds Release, then evaluates this whole file.
// Paused edit-mode, native CPU paths only; no GPU dispatch, game stepping, installation or hook patching.
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
byte[] image=System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll");var assembly=Assembly.Load(image);
var measurementType=assembly.GetType("FuckThisCulling.Diagnostics.RuntimeMeasurement",true);
var scheduleType=assembly.GetType("FuckThisCulling.Engine.ColdRecoverySchedule",true);var nodeType=scheduleType.GetNestedType("Node",BindingFlags.NonPublic);
var counterType=assembly.GetType("FuckThisCulling.Diagnostics.RuntimeMetrics",true).GetNestedType("Counter",BindingFlags.NonPublic|BindingFlags.Public);
@@FIXTURE_KIT@@
// Scheduler calls need out-parameter (TryTake) support that KitCall lacks, so only the ColdRecoverySchedule tests keep this local helper.
object Call(object o,string name,params object[] args)
{
    try
    {
        var method=o.GetType().GetMethods(flags).Single(m=>m.Name==name&&m.GetParameters().Length==args.Length&&m.GetParameters().Select((p,i)=>(p.ParameterType.IsByRef?p.ParameterType.GetElementType():p.ParameterType).IsInstanceOfType(args[i])||args[i]==null).All(x=>x));
        return method.Invoke(o,args);
    }
    catch(TargetInvocationException ex){throw new Exception(name+" failed",ex.InnerException??ex);}
}
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Cold recovery fixture: "+why);}
string N(double value)=>value.ToString("R",System.Globalization.CultureInfo.InvariantCulture);
var objects=new List<GameObject>();var engines=new List<object>();
string run="@@OUT@@/cold-recovery-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff")+"-"+Guid.NewGuid().ToString("N");System.IO.Directory.CreateDirectory(run);
var samples=new System.Text.StringBuilder("round,warmup,order,arm,capture,phase,calls,actualVisits,meanMs,p95Ms,maxMs,gc0,gc1,gc2,under1us,under5us,under10us,under50us,under100us,under500us,atLeast500us\n");
var notes=new System.Text.StringBuilder();
object Schedule(int count)
{
    var s=Activator.CreateInstance(scheduleType,flags,null,new object[]{10d,10d},null);
    for(int i=0;i<count;i++)Call(s,"Add",NewNode(i));return s;
}
object NewNode(int index)=>Activator.CreateInstance(nodeType,flags,null,new object[]{index},null);
List<int> Drain(object s,double now,int cap=int.MaxValue)
{
    var result=new List<int>();while(result.Count<cap){var args=new object[]{now,-1};if(!(bool)Call(s,"TryTake",args))break;result.Add((int)args[1]);}return result;
}
GameObject Node(string name,Transform parent=null)
{
    var go=new GameObject("HiZ cold recovery "+name);objects.Add(go);go.transform.position=new Vector3(60000,20000,60000);if(parent!=null)go.transform.SetParent(parent,true);return go;
}
MeshRenderer Cube(string name,Transform parent=null,bool proxy=false)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(go);go.name="HiZ cold recovery "+name;go.transform.position=new Vector3(60000+objects.Count%64*3,20000,60000+objects.Count/64*3);if(parent!=null)go.transform.SetParent(parent,true);
    if(go.GetComponent<Collider>()!=null)Object.DestroyImmediate(go.GetComponent<Collider>());var r=go.GetComponent<MeshRenderer>();if(proxy)r.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;return r;
}
Component Driver(GameObject go,int kind)
{
    if(kind==0){var b=go.AddComponent<Rigidbody>();b.isKinematic=true;b.useGravity=false;return b;}
    return kind==1?(Component)go.AddComponent<Animator>():go.AddComponent<Animation>();
}
object Engine(int capacity,bool slow=true,int budget=128)
{
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones whose absent-value fallback differs from the shipped default.
    var settings=KitSettings(assembly,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("PreservedShadowRadius",0f),("CoverJitterCycle",false),("StableQueries",1),("BoundsScale",1.05f),("BoundsPadding",.75f),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("MaxUnownedDynamicRefreshesPerFrame",budget),("MaxDynamicAuditMilliseconds",1000f),("SlowUnsupportedRecovery",slow),("ColdRecoverySweepSeconds",10f),("ColdRecoveryPauseSeconds",10f),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("PreservedShadowMinDiameter",0f),("DecalVisibleSharePercent",0f),("StaticBoundsPadding",-1f));
    var e=KitEngine(assembly,capacity,settings,KitHost(assembly,null,"D"),null);engines.Add(e);
    KitSet(KitAudit(e),"_coldRecoveryMetricsFrame",-1);return e;
}
uint Valid(object e,int index)=>(uint)KitGet(KitBox(e,index),"valid");
string Lane(object e,int index)=>KitLaneOf(e,index);
// Proof-exclusion flags live in the hide queue (retry, pending) or in the candidate table (admitted, desired, waiting).
void SetProof(object e,int index,string state,bool on)
{
    var table=KitCandidates(e);var queue=KitHideQueue(e);
    switch(state)
    {
        case "admitted":KitCall(table,"SetAdmitted",index,on);break;
        case "desired":KitCall(table,on?"AddDesired":"RemoveDesired",index);break;
        case "waiting":if(on)KitCall(table,"EnqueueWaiting",index,1);else KitCall(table,"DequeueWaiting",index);break;
        case "retry":KitCall(queue,on?"AddRetry":"RemoveRetry",index,0);break;
        case "pending":if(on)KitCall(queue,"EnqueuePending",index,0,0);else KitCall(queue,"RemovePending",index);break;
        default:throw new ArgumentException("Unknown proof state "+state);
    }
}
bool Drawn(MeshRenderer r)=>r!=null&&r.enabled&&!r.forceRenderingOff&&r.shadowCastingMode!=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
// Suppressed shadow proxies hide with enabled=false unless another enabled writer exists, then forceRenderingOff (ShadowProxyController.WriteShadowLod).
bool ProxySuppressed(MeshRenderer r)=>r!=null&&(!r.enabled||r.forceRenderingOff);
void ResetFrame(object e)
{
    var audit=KitAudit(e);KitSet(audit,"_coverageAuditMs",0d);KitSet(audit,"_unownedRefreshes",0);KitSet(audit,"_coldRecoveryFrameVisits",0);KitSet(audit,"CoverageAuditChecks",0);KitCall(KitLifecycle(e),"BeginCoveragePass");
}
void Frame(object e,double now,bool reset=true){if(reset)ResetFrame(e);KitCall(KitAudit(e),"RunBackgroundAudit",now);Check(!(bool)KitGet(e,"_invalid"),"background audit must not fail open silently");}
void Packet(object e,int index,bool stall=false)
{
    int capacity=(int)KitGet(KitBoxes(e),"Capacity");var data=new uint[4+(capacity+3)/4];data[4+index/4]=1u<<((index&3)*8);
    KitSet(KitScheduler(e),"_budgetFrame",Time.frameCount);KitSet(KitScheduler(e),"_hideAttempts",stall?256:0);KitSet(KitConfirmation(e),"_confirmationAdmissions",0);KitConsume(e,data,false);
}
void Release(object e){KitRestoreAll(e);engines.Remove(e);}
Delegate Bind(MethodInfo method,Type signature)
{
    var invoke=signature.GetMethod("Invoke");var args=invoke.GetParameters().Select((p,i)=>System.Linq.Expressions.Expression.Parameter(p.ParameterType,"p"+i)).ToArray();
    int offset=method.IsStatic?0:1;var converted=method.GetParameters().Select((p,i)=>System.Linq.Expressions.Expression.Convert(args[i+offset],p.ParameterType)).ToArray();
    System.Linq.Expressions.Expression body=System.Linq.Expressions.Expression.Call(method.IsStatic?null:System.Linq.Expressions.Expression.Convert(args[0],method.DeclaringType),method,converted);if(invoke.ReturnType!=typeof(void))body=System.Linq.Expressions.Expression.Convert(body,invoke.ReturnType);return System.Linq.Expressions.Expression.Lambda(signature,body,args).Compile();
}
var start=(Func<string,string,object,object>)Bind(measurementType.GetMethod("Start",statics),typeof(Func<string,string,object,object>));
var stop=(Func<object,string>)Bind(measurementType.GetMethod("Stop",statics),typeof(Func<object,string>));
var sample=(Func<int,int,object,double,int>)Bind(measurementType.GetMethod("Sample",statics),typeof(Func<int,int,object,double,int>));
var active=measurementType.GetProperty("Active",statics);object capture=null;
long Total(string name)=>((long[])KitGet(capture,"_ledger._total"))[Convert.ToInt32(Enum.Parse(counterType,name))];
void BeginCapture(string name){capture=start(run+"/"+name+".csv","fixture=ColdRecoveryFixture;classification=non-live;GPU=none;timing_assertions=none",null);}
void EndCapture(object e){sample(Time.frameCount,3,e,double.NaN);stop(null);capture=null;}
bool oldPause=EditorApplication.isPaused;var previousScene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();var scene=default(UnityEngine.SceneManagement.Scene);string assetRoot="Assets/FuckThisCullingColdRecoveryFixture_"+Guid.NewGuid().ToString("N");
try
{
    Check(!Application.isPlaying,"paused edit-mode fixture only");Check(WindowsManager.Instance==null||!WindowsManager.Instance.isActiveAndEnabled,"do not alter live native glass manager");Check(active.GetValue(null)==null,"do not disturb active capture");EditorApplication.isPaused=true;
    // Actual production scheduler: floor-paced quarters, minimum active window, actual-completion pause.
    {
        var s=Schedule(100);Check((int)Call(s,"Tick",100d)==1,"start initial sweep");Check(Drain(s,100).Count==0,"no startup burst");
        var all=new List<int>();all.AddRange(Drain(s,102.5));Check(all.Count==25,"quarter paced");all.AddRange(Drain(s,105));Check(all.Count==50,"half paced");all.AddRange(Drain(s,110));Check(all.Count==100&&all.Distinct().Count()==100,"exactly once full sweep");
        Check((int)Call(s,"Tick",110d)==2&&KitGet(s,"Phase").ToString()=="Pause","completion starts pause");Check((int)Call(s,"Tick",119.999)==0&&Drain(s,119.999).Count==0,"ten second pause has no work");Check((int)Call(s,"Tick",120d)==1&&Drain(s,120).Count==0,"next sweep starts without catchup");Check(Drain(s,130).Count==100,"one more visit each next cycle");
    }
    {
        var s=Activator.CreateInstance(scheduleType,flags,null,new object[]{10d,0d},null);Call(s,"Add",NewNode(0));Call(s,"Tick",0d);Check(Drain(s,10).Count==1,"zero-pause first full check");Check((int)Call(s,"Tick",10d)==2&&(int)Call(s,"Tick",10d)==1&&Drain(s,10).Count==0,"zero pause still starts a paced new sweep");Check(Drain(s,20).Count==1,"zero pause next full sweep");
    }
    foreach(int size in new[]{0,1,3,3680,100000})
    {
        var s=Schedule(size);Call(s,"Tick",0d);Check(Drain(s,0).Count==0,"size "+size+" no burst");var got=Drain(s,10);Check(got.Count==size&&got.Distinct().Count()==size,"small/large complete "+size);Call(s,"Tick",10d);Check(Drain(s,19).Count==0,"small/large pause "+size);
    }
    {
        var s=Activator.CreateInstance(scheduleType,flags,null,new object[]{10d,10d},null);var ns=Enumerable.Range(0,8).Select(NewNode).ToArray();foreach(var n in ns)Call(s,"Add",n);Call(s,"Tick",0d);
        var first=Drain(s,2.5);Check(first.SequenceEqual(new[]{0,1}),"FIFO initial cohort");Call(s,"Remove",ns[3]);Call(s,"Remove",ns[0]);Call(s,"Add",ns[0]);var replacement=NewNode(3);Call(s,"Add",replacement);Call(s,"Add",NewNode(8));
        var rest=Drain(s,10);Check(rest.SequenceEqual(new[]{2,4,5,6,7}),"unvisited removals do not skip others; reused/promoted nodes wait");Check((int)KitGet(s,"Remaining")==0,"cohort retirement accounting");Call(s,"Tick",10d);Call(s,"Tick",20d);var next=Drain(s,30);Check(next.Count==9&&next.Distinct().Count()==9&&next.Contains(0)&&next.Contains(3)&&next.Contains(8),"new/reused entries in next sweep");
        var one=Schedule(1);Call(one,"Tick",0d);var sole=KitGet(one,"_head");Call(one,"Remove",sole);Check((int)Call(one,"Tick",9d)==0&&KitGet(one,"Phase").ToString()=="Sweep","empty removed cohort retains minimum ten seconds");Check((int)Call(one,"Tick",10d)==2,"empty completion");Call(one,"Tick",20d);Check(KitGet(one,"Phase").ToString()=="Idle","empty idle has no jobs");
        var over=Schedule(100);Call(over,"Tick",0d);Check(Drain(over,1000,32).Count==32&&(bool)Call(over,"IsOverrun",1000d),"hitch work capped and extends active sweep");Check((int)Call(over,"Tick",1000d)==0,"no next-cycle catchup while overdue");Drain(over,1001);Call(over,"Tick",1001d);Check((int)Call(over,"Tick",1010.999)==0&&(int)Call(over,"Tick",1011d)==1,"pause from actual late completion");
    }
    notes.AppendLine("scheduler=quarter/half/full,10s minimum,10s actual-completion pause,0/1/3/3680/100000,once/cohort,new/promotion/reuse/removal/retirement fairness,hitch overrun PASS");
    // Driver destruction, full checks (not old three-visit deferral), native fresh proof, direct event wake.
    for(int kind=0;kind<3;kind++)foreach(bool ancestor in new[]{false,true})
    {
        var p=ancestor?Node("driver ancestor"):null;var r=Cube("driver "+kind,p==null?null:p.transform);var driver=Driver(p??r.gameObject,kind);var e=Engine(8);int i=KitRegister(e,r);KitCall(KitAudit(e),"InitializeLanes");
        Check(Lane(e,i)=="ColdRecovery"&&Valid(e,i)==0&&Drawn(r),"unsupported initial cold visible");Frame(e,0);Frame(e,10);Check(KitColdRemaining(e,i)==0&&Lane(e,i)=="ColdRecovery","scheduled check cannot arm old three-visit backoff");
        Object.DestroyImmediate(driver);Frame(e,15);Check(Valid(e,i)==0&&Drawn(r),"destroyed driver stays conservatively visible in pause");Frame(e,20);Frame(e,30);Check(Valid(e,i)==1&&Lane(e,i)=="Fast"&&Drawn(r),"scheduled destruction recovers query and promotes immediately");Packet(e,i);Check(KitOwned(e,i)&&!Drawn(r),"fresh accepted proof alone hides recovered geometry");
        var b=r.bounds;r.bounds=new Bounds(b.center+Vector3.one*8,b.size);Frame(e,30.1);Check(Drawn(r)&&!KitOwned(e,i),"active-proof geometry change revokes hide outside slow timing");r.ResetBounds();Release(e);
    }
    {
        var r=Cube("inactive unsupported");Driver(r.gameObject,0);r.gameObject.SetActive(false);var e=Engine(4);int i=KitRegister(e,r);KitCall(KitAudit(e),"InitializeLanes");Frame(e,0);r.gameObject.SetActive(true);Frame(e,10);Check(Drawn(r)&&Valid(e,i)==0&&Lane(e,i)=="ColdRecovery","activation never enables unsupported culling");
        KitCall(KitLifecycle(e),"Invalidate",i);Check(Lane(e,i)=="Fast"&&KitColdWake(e,i),"explicit invalidation wakes immediately");Frame(e,10.1);Check(Lane(e,i)=="ColdRecovery"&&!KitColdWake(e,i),"only actual full refresh clears event wake");
        KitCallAny(e,"BeforeOwnerMutation",r.GetComponent<Rigidbody>(),false);Check(Lane(e,i)=="Fast","native bound owner pre-mutation wakes without waiting");KitCall(KitLifecycle(e),"RefreshDynamicEntryCore",i,false,false);Check(Lane(e,i)=="ColdRecovery","direct refresh bypasses slow schedule");
        foreach(string state in new[]{"retry","admitted","pending","desired","waiting"}){SetProof(e,i,state,true);KitSyncLane(e,i);Check(Lane(e,i)=="Fast","proof exclusion "+state);SetProof(e,i,state,false);KitSyncLane(e,i);Check(Lane(e,i)=="ColdRecovery","proof removal "+state);}
        var owner=Node("known window owner");owner.SetActive(false);var window=owner.AddComponent<EFT.Interactive.WindowBreaker>();window.Renderer=r;owner.SetActive(true);r.transform.SetParent(owner.transform,true);KitCallAny(e,"BeforeOwnerMutation",window,false);Check(Lane(e,i)=="Fast","known-owner adoption pre-event finds existing descendants");KitCallAny(e,"AfterOwnerMutation",window,true);KitSetAny(e,"_coverageFrame",-1);KitCallAny(e,"RefreshCoverage");i=KitSlotOf(e,r);Check(ReferenceEquals(KitCall(KitRegistry(e),"Window",i),window)&&Lane(e,i)=="None"&&Valid(e,i)==1&&Drawn(r),"native owner queue rebinds adopted renderer without slow wait");Release(e);
    }
    // Count/time ceilings shared across repeated callbacks in one game frame; fast always first.
    {
        var e=Engine(128,true,128);for(int j=0;j<100;j++){var r=Cube("cap "+j);Driver(r.gameObject,j%3);KitRegister(e,r);}KitCall(KitAudit(e),"InitializeLanes");Frame(e,0);Frame(e,10);Check((int)KitGet(KitAudit(e),"_coldRecoveryFrameVisits")==32,"cold per-frame32 cap");Frame(e,10,false);Check((int)KitGet(KitAudit(e),"_coldRecoveryFrameVisits")==32,"duplicate callback cannot get another32");Frame(e,10.1);Check((int)KitGet(KitAudit(e),"_coldRecoveryFrameVisits")==32,"overdue work remains bounded next frame");
        ResetFrame(e);KitSet(KitAudit(e),"_coverageAuditMs",1000d);KitCall(KitAudit(e),"RunBackgroundAudit",10.2);Check((int)KitGet(KitAudit(e),"_coldRecoveryFrameVisits")==0,"shared time ceiling blocks cold before visits");Release(e);
        e=Engine(16,true,2);for(int j=0;j<3;j++){var r=Cube("mixed cold "+j);Driver(r.gameObject,0);KitRegister(e,r);}var fast=Cube("fast priority");KitRegister(e,fast);KitCall(KitAudit(e),"InitializeLanes");Frame(e,0);Frame(e,10);Check((int)KitGet(KitAudit(e),"_unownedRefreshes")==2&&(int)KitGet(KitAudit(e),"_coldRecoveryFrameVisits")==1,"fast priority leaves only remaining shared count for cold");Release(e);
    }
    // Real native shadow dependencies: cold full checks discover joins/exits; stale visible pins only delay savings.
    scene=UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Additive);System.IO.Directory.CreateDirectory(assetRoot+"/Locations");Check(UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene,assetRoot+"/Locations/Fixture.unity"),"owned temporary Locations scene");
    {
        var parent=Node("shadow parent");var outside=Node("outside");var detail=Cube("shadow detail",parent.transform);var proxy=Cube("shadow proxy",parent.transform,true);var mover=Cube("cold mover",outside.transform);Driver(mover.gameObject,0);
        var e=Engine(12);int d=KitRegister(e,detail),m=KitRegister(e,mover);KitCallAny(e,"CollectSiblingShadowProxy",proxy);KitCallAny(e,"InitializeShadowLods");KitCall(KitAudit(e),"InitializeLanes");Packet(e,d);Check(ProxySuppressed(proxy)&&detail.forceRenderingOff&&Lane(e,m)=="ColdRecovery","suppressed native group starts independent of cold object");Frame(e,0);mover.transform.SetParent(parent.transform,true);Frame(e,10);Check(!ProxySuppressed(proxy)&&Lane(e,m)=="ColdRecovery"&&Drawn(mover),"scheduled parent discovery releases suppressed group while dependency stays cold");mover.transform.SetParent(outside.transform,true);Frame(e,10.1);Check(!ProxySuppressed(proxy)&&Lane(e,m)=="ColdRecovery","cold dependent exit conservatively pins old group during pause");Frame(e,20);Frame(e,30);Check(ProxySuppressed(proxy)&&Lane(e,m)=="ColdRecovery","scheduled cold full check detaches exited dependency and resumes shadow savings");
        mover.transform.SetParent(parent.transform,true);KitCall(KitLifecycle(e),"Invalidate",m);Check(Lane(e,m)=="Fast"&&KitColdWake(e,m),"explicit dependency wake immediately enters fast lane");Frame(e,30.1);Check(Lane(e,m)=="ColdRecovery"&&!ProxySuppressed(proxy)&&!KitColdWake(e,m),"explicit wake joins dependency before next slow sweep then returns cold after full refresh");var oldNode=KitColdNode(e,m);KitRetire(e,m);Check(Lane(e,m)=="None"&&ProxySuppressed(proxy)&&!(bool)KitGet(oldNode,"member"),"retirement unlinks scheduler and native dependency");var replacement=Cube("replacement");Driver(replacement.gameObject,0);int reused=KitRegister(e,replacement);Check(reused==m&&!ReferenceEquals(KitColdNode(e,m),oldNode),"slot reused with separate incarnation state");
        var slot=KitNewQuerySlot(e);KitSet(slot,"frame",Time.frameCount);KitSet(slot,"token",123);KitSet(slot,"generation",1);KitSet(e,"_retained",slot);KitSet(KitConsumer(e),"_applied",true);KitCall(e,"ToggleFreeze");Check((bool)KitGet(e,"Frozen")&&detail.forceRenderingOff,"freeze keeps owned flags");KitRestoreAll(e);Check(!(bool)KitGet(e,"Frozen")&&Drawn(detail)&&!ProxySuppressed(proxy),"A-D-style full restore thaws and restores flags");KitDispose(e);Check((bool)KitGet(e,"_disposed")&&Drawn(detail),"scene/engine teardown keeps restoration");engines.Remove(e);
    }
    {
        var parent=Node("initial dependency");var r=Cube("initial unsupported dependent",parent.transform);Driver(r.gameObject,0);var proxy=Cube("initial dependent proxy",parent.transform,true);var e=Engine(4);int i=KitRegister(e,r);KitCallAny(e,"CollectSiblingShadowProxy",proxy);KitCallAny(e,"InitializeShadowLods");KitCall(KitAudit(e),"InitializeLanes");Check(Lane(e,i)=="ColdRecovery"&&(int)KitGetAny(e,"ColdRecoveryCount")==1&&!ProxySuppressed(proxy),"preexisting cold shadow dependency pins group drawing");Frame(e,0);Check((int)KitGetAny(e,"CoverageAuditChecks")==0&&Drawn(r)&&!ProxySuppressed(proxy),"cold dependency has no startup audit burst");Frame(e,9.999);Check((int)KitGetAny(e,"CoverageAuditChecks")==0&&Drawn(r)&&!ProxySuppressed(proxy),"single cold dependency waits for full sweep deadline");Frame(e,10);Check((int)KitGetAny(e,"CoverageAuditChecks")==1&&Lane(e,i)=="ColdRecovery"&&Drawn(r)&&!ProxySuppressed(proxy),"scheduled dependent full check retains visible pin");Frame(e,15);Check((int)KitGetAny(e,"CoverageAuditChecks")==0&&Drawn(r)&&!ProxySuppressed(proxy),"cold dependency pause has no background visits");Release(e);
    }
    {
        var parent=Node("destroyed cold pin parent");var detail=Cube("destroyed pin supported detail",parent.transform);var r=Cube("destroyed cold pin",parent.transform);Driver(r.gameObject,0);var proxy=Cube("destroyed pin proxy",parent.transform,true);var e=Engine(8);int d=KitRegister(e,detail),i=KitRegister(e,r);KitCallAny(e,"CollectSiblingShadowProxy",proxy);KitCallAny(e,"InitializeShadowLods");KitCall(KitAudit(e),"InitializeLanes");Packet(e,d);var group=((System.Collections.IList)((Array)KitGet(KitShadows(e),"_slotGroups")).GetValue(i))[0];
        Check(Lane(e,i)=="ColdRecovery"&&!KitOwned(e,i)&&Drawn(r)&&detail.forceRenderingOff&&!ProxySuppressed(proxy)&&(int)KitGet(group,"visible")==1,"unowned cold dependency pins proxy despite owned supported detail");Frame(e,0);Object.DestroyImmediate(r.gameObject);Frame(e,9.999);Check(Lane(e,i)=="ColdRecovery"&&!ProxySuppressed(proxy)&&(int)KitGet(group,"visible")==1,"destroyed cold member conservatively retains stale visible pin before scheduled visit");Frame(e,10);Check(Lane(e,i)=="None"&&(int)KitGet(group,"visible")==0&&detail.forceRenderingOff&&ProxySuppressed(proxy),"scheduled retirement removes destroyed cold pin and resumes shadow savings");Release(e);
    }
    notes.AppendLine("native=all drivers/self+ancestor destruction->query->fresh hide,unsupported activation,event/direct wake,known-owner queue adoption,count32/sharedtime/fastpriority,cold shadow enter/exit/dependency/destroyed-pin/retire/reuse,geometry proof,freeze/full restore/dispose PASS; no generic AddComponent event guarantee");
    // Capture changes observation only. Pause must not open a background audit or reason snapshot.
    {
        var r=Cube("capture parity");Driver(r.gameObject,0);var e=Engine(4);int i=KitRegister(e,r);KitCall(KitAudit(e),"InitializeLanes");Frame(e,0);Frame(e,10);Check(Drawn(r)&&Lane(e,i)=="ColdRecovery","capture-off baseline");Release(e);
        e=Engine(4);i=KitRegister(e,r);KitCall(KitAudit(e),"InitializeLanes");BeginCapture("lane-accounting");sample(Time.frameCount,3,e,double.NaN);Frame(e,0);Frame(e,10);Check(Total("ColdRecoveryVisits")==1&&Total("FastAuditVisits")==0&&Total("AuditVisits")==1&&Total("AuditColdDeferred")==0,"actual lane counters and full check");long calls=Total("AuditCalls"),reasons=Total("BackgroundAuditCoverageUnknownDriver");Frame(e,11);Frame(e,15);Frame(e,19.99);Check(Total("AuditCalls")==calls&&Total("BackgroundAuditCoverageUnknownDriver")==reasons,"pause has no timed audit or reason snapshot");Check(Drawn(r)&&Valid(e,i)==0&&(int)KitGetAny(e,"AuditedDynamicCount")==1&&(int)KitGetAny(e,"ColdRecoveryCount")==1,"capture-on same visibility and union includes cold");EndCapture(e);Release(e);
    }
    // Same 3680 native objects, simulated120FPS over TWO whole20s cycles. All
    // setup/phase translation/assertions/CSV are outside the bound production call.
    // Clock fields translate synthetic elapsed time to the real unscaled clock;
    // production Tick/Due/TryTake, frame/time/count limits and native checks still run.
    Action<object> BindRefresh(object owner)=>(Action<object>)Bind(owner.GetType().GetMethod("RefreshCoverage",flags),typeof(Action<object>));
    Action<object,double> DoubleSetter(Type t,string name)
    {
        var o=System.Linq.Expressions.Expression.Parameter(typeof(object),"o");var v=System.Linq.Expressions.Expression.Parameter(typeof(double),"v");
        return System.Linq.Expressions.Expression.Lambda<Action<object,double>>(System.Linq.Expressions.Expression.Block(System.Linq.Expressions.Expression.Assign(System.Linq.Expressions.Expression.Field(System.Linq.Expressions.Expression.Convert(o,t),t.GetField(name,flags)),v),System.Linq.Expressions.Expression.Empty()),o,v).Compile();
    }
    Func<object,int> IntGetter(Type t,string name,bool property=false)
    {
        var o=System.Linq.Expressions.Expression.Parameter(typeof(object),"o");var obj=System.Linq.Expressions.Expression.Convert(o,t);
        System.Linq.Expressions.Expression member=property?(System.Linq.Expressions.Expression)System.Linq.Expressions.Expression.Property(obj,t.GetProperty(name,flags)):System.Linq.Expressions.Expression.Field(obj,t.GetField(name,flags));
        return System.Linq.Expressions.Expression.Lambda<Func<object,int>>(System.Linq.Expressions.Expression.Convert(member,typeof(int)),o).Compile();
    }
    // _coverageFrame is looked up by name on its owner; _coldRecoveryMetricsFrame lives on the CoverageAudit (EngineCore.Audit), so the compiled reset takes both.
    var auditType=assembly.GetType("FuckThisCulling.Engine.CoverageAudit",true);
    Action<object,object> BindReset(object frameOwner)
    {
        var frameType=frameOwner.GetType();var eo=System.Linq.Expressions.Expression.Parameter(typeof(object),"e");var ao=System.Linq.Expressions.Expression.Parameter(typeof(object),"a");
        return System.Linq.Expressions.Expression.Lambda<Action<object,object>>(System.Linq.Expressions.Expression.Block(
            System.Linq.Expressions.Expression.Assign(System.Linq.Expressions.Expression.Field(System.Linq.Expressions.Expression.Convert(eo,frameType),frameType.GetField("_coverageFrame",flags)),System.Linq.Expressions.Expression.Constant(-1)),
            System.Linq.Expressions.Expression.Assign(System.Linq.Expressions.Expression.Field(System.Linq.Expressions.Expression.Convert(ao,auditType),auditType.GetField("_coldRecoveryMetricsFrame",flags)),System.Linq.Expressions.Expression.Constant(-1)),
            System.Linq.Expressions.Expression.Empty()),eo,ao).Compile();
    }
    // CoverageAuditChecks is read from whichever component declares it (resolved per arm through KitOwner).
    var setStarted=DoubleSetter(scheduleType,"_started");var setPause=DoubleSetter(scheduleType,"_pauseUntil");var phaseOf=IntGetter(scheduleType,"Phase",true);
    var world=new MeshRenderer[3680];for(int j=0;j<world.Length;j++){world[j]=Cube("perf "+j);Driver(world[j].gameObject,j%3);}
    const int perfFrames=4800;
    var costs=new double[perfFrames];var visitCounts=new int[perfFrames];var phases=new int[perfFrames];var garbage=new int[perfFrames,3];
    string[] arms={"slow-disabled-fast","slow-recovery"};
    var provenance=new System.Text.StringBuilder("fixture=ColdRecoveryFixture;classification=non-live Editor;world=3680 same visible unsupported native objects;drivers=round-robin Rigidbody/Animator/Animation;anchors=self;simulatedHz=120;frames=4800;cycles=2;warmRounds=1;measuredRounds=3;ceilingMs=1000(nonbinding fixture only);countBudget=128;coldCap=32;GPU=none;actualMethod=RefreshCoverage;captureClock=actual Stopwatch not synthetic schedule;GC=collection deltas not allocated bytes;no forced GC;no timing assertions;phase translation+frame reset outside timed span;no generic AddComponent event guarantee\n");
    using(var hash=System.Security.Cryptography.SHA256.Create())provenance.AppendLine("dll.sha256="+BitConverter.ToString(hash.ComputeHash(image)).Replace("-","").ToLowerInvariant()+";mvid="+assembly.ManifestModule.ModuleVersionId);
    foreach(var path in System.IO.Directory.EnumerateFiles(root+"/src/FuckThisCulling","*.cs",System.IO.SearchOption.AllDirectories).Where(p=>!p.Replace((char)92,(char)47).Contains("/obj/")&&!p.Replace((char)92,(char)47).Contains("/bin/")).OrderBy(x=>x,StringComparer.Ordinal))using(var hash=System.Security.Cryptography.SHA256.Create())provenance.AppendLine("source.sha256="+BitConverter.ToString(hash.ComputeHash(System.IO.File.ReadAllBytes(path))).Replace("-","").ToLowerInvariant()+" "+System.IO.Path.GetFileName(path));
    System.IO.File.WriteAllText(run+"/provenance.txt",provenance.ToString());
    for(int round=0;round<4;round++)for(int order=0;order<4;order++)
    {
        int arm=(round+order)%4;bool slow=(arm&1)!=0,record=arm>=2;var e=Engine(world.Length,slow);foreach(var r in world)KitRegister(e,r);var audit=KitAudit(e);KitCall(audit,"InitializeLanes");var schedule=KitColdSchedule(e);
        var refreshOwner=KitOwner(e,"RefreshCoverage");var refresh=BindRefresh(refreshOwner);var frameOwner=KitOwner(e,"_coverageFrame");var resetFrame=BindReset(frameOwner);var checksOwner=KitOwner(e,"CoverageAuditChecks");var visitsOf=IntGetter(checksOwner.GetType(),"CoverageAuditChecks",true);
        // Warm the same bound production path, then restart only the scheduler for
        // the measured40synthetic seconds. This is fixture state, not runtime API.
        for(int w=0;w<16;w++){resetFrame(frameOwner,audit);refresh(refreshOwner);}
        KitSet(schedule,"<Phase>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.Engine.ColdRecoveryPhase"),"Idle"));
        double syntheticStarted=0,syntheticPauseUntil=0;int beforePhase=0;
        if(record){BeginCapture("perf-"+round+"-"+arm);sample(Time.frameCount,3,e,double.NaN);}
        for(int f=0;f<perfFrames;f++)
        {
            double syntheticNow=f/120d,realNow=Time.unscaledTimeAsDouble;
            beforePhase=phaseOf(schedule);
            if(beforePhase==1)setStarted(schedule,realNow-(syntheticNow-syntheticStarted));
            else if(beforePhase==2)setPause(schedule,realNow+(syntheticPauseUntil-syntheticNow));
            resetFrame(frameOwner,audit);int a=GC.CollectionCount(0),b=GC.CollectionCount(1),c=GC.CollectionCount(2);
            long began=System.Diagnostics.Stopwatch.GetTimestamp();refresh(refreshOwner);long ended=System.Diagnostics.Stopwatch.GetTimestamp();
            costs[f]=(ended-began)*1000d/System.Diagnostics.Stopwatch.Frequency;visitCounts[f]=visitsOf(checksOwner);garbage[f,0]=GC.CollectionCount(0)-a;garbage[f,1]=GC.CollectionCount(1)-b;garbage[f,2]=GC.CollectionCount(2)-c;
            int afterPhase=phaseOf(schedule);phases[f]=slow?(beforePhase==2?2:1):((f%2400)<1200?1:2);
            if(afterPhase!=beforePhase){if(afterPhase==1)syntheticStarted=syntheticNow;else if(afterPhase==2)syntheticPauseUntil=syntheticNow+10d;}
            if(record)sample(Time.frameCount+f+1,3,e,double.NaN);
        }
        long actualVisits=visitCounts.Sum(v=>(long)v);
        Check(actualVisits==(slow?7360L:614400L),"two whole cycles actual visit accounting "+arms[slow?1:0]+" got="+actualVisits);
        if(record){Check(Total("AuditVisits")==actualVisits&&Total("ColdRecoveryVisits")==(slow?actualVisits:0)&&Total("FastAuditVisits")==(slow?0:actualVisits),"capture sums agree with real production visits");EndCapture(e);}
        foreach(var r in world)Check(Drawn(r),"same unsupported native world remains visible in every arm");
        foreach(int phase in new[]{1,2})
        {
            var selected=Enumerable.Range(0,perfFrames).Where(f=>phases[f]==phase).ToArray();if(selected.Length==0)continue;
            var sorted=selected.Select(f=>costs[f]).OrderBy(x=>x).ToArray();var histogram=new int[7];foreach(double x in sorted){int bucket=x<.001?0:x<.005?1:x<.01?2:x<.05?3:x<.1?4:x<.5?5:6;histogram[bucket]++;}
            samples.AppendLine(string.Join(",",round,round==0?1:0,order,arms[slow?1:0],record?1:0,phase==1?"active":"pause",selected.Length,selected.Sum(f=>(long)visitCounts[f]),N(sorted.Average()),N(sorted[(int)Math.Ceiling(sorted.Length*.95)-1]),N(sorted[sorted.Length-1]),selected.Sum(f=>garbage[f,0]),selected.Sum(f=>garbage[f,1]),selected.Sum(f=>garbage[f,2]),string.Join(",",histogram)));
        }
        Release(e);
    }
    notes.AppendLine("timing=3680 SAME native objects;bound FULL RefreshCoverage;capture-off/on;120Hz synthetic scheduling,4800calls/two cycles;1warm+3measured rotating rounds;actual mean/p95/max/7bucket histogram+GC in samples.csv;1000ms nonbinding ceiling only;no timing assertions/live saving/allocation-zero claim;GC counts not allocated bytes");
    System.IO.File.WriteAllText(run+"/behavior.txt",notes.ToString());System.IO.File.WriteAllText(run+"/samples.csv",samples.ToString());string result="COLD_RECOVERY_PASS checks="+checks+"; artifacts="+run+"; classification=non-live; deterministic production scheduler/native CPU paths; no GPU/live saving claim";System.IO.File.WriteAllText(run+"/result.txt",result);return result;
}
catch(Exception ex){System.IO.File.WriteAllText(run+"/failure.txt",ex.ToString());System.IO.File.WriteAllText(run+"/behavior.txt",notes.ToString());System.IO.File.WriteAllText(run+"/samples.csv",samples.ToString());throw;}
finally
{
    try{foreach(var e in engines)try{KitRestoreAll(e);}catch{}}
    finally
    {
        try{if(capture!=null&&ReferenceEquals(active.GetValue(null),capture))stop(null);}
        finally
        {
            foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);
            if(previousScene.IsValid()&&previousScene.isLoaded)UnityEngine.SceneManagement.SceneManager.SetActiveScene(previousScene);
            if(scene.IsValid()&&scene.isLoaded)UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene,true);
            if(System.IO.Directory.Exists(assetRoot)){AssetDatabase.Refresh();AssetDatabase.DeleteAsset(assetRoot);}EditorApplication.isPaused=oldPause;
        }
    }
}
