// Unity execution bridge METHOD BODY. Primary builds Release, then evaluates this whole file.
// Paused edit-mode, native CPU paths only; no GPU dispatch, game stepping, installation or hook patching.
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
byte[] image=System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll");var assembly=Assembly.Load(image);
var engineType=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var pluginType=assembly.GetType("FuckThisCulling.Plugin",true);
var scheduleType=assembly.GetType("FuckThisCulling.Engine.ColdRecoverySchedule",true);var nodeType=scheduleType.GetNestedType("Node",BindingFlags.NonPublic);
var counterType=assembly.GetType("FuckThisCulling.Diagnostics.RuntimeMetrics",true).GetNestedType("Counter",BindingFlags.NonPublic|BindingFlags.Public);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string name,object value)=>o.GetType().GetField(name,flags).SetValue(o,value);
object Get(object o,string name)=>o.GetType().GetField(name,flags).GetValue(o);
object Prop(object o,string name)=>o.GetType().GetProperty(name,flags).GetValue(o);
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
var generic=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("BepInEx.Configuration.ConfigEntry`1")).First(t=>t!=null);
object Config<T>(T value){var c=Empty(generic.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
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
    var h=Empty(pluginType);Set(h,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode"),"D"));
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(h,n,Config(true));
    Set(h,"KeepShadows",Config(false));Set(h,"CoverJitterCycle",Config(false));Set(h,"StableQueries",Config(1));Set(h,"BoundsScale",Config(1.05f));Set(h,"BoundsPadding",Config(.75f));Set(h,"HideBudget",Config(256));Set(h,"MaxExternalStatusChecksPerFrame",Config(32));Set(h,"MaxUnownedDynamicRefreshesPerFrame",Config(budget));Set(h,"MaxDynamicAuditMilliseconds",Config(1000f));Set(h,"SlowUnsupportedRecovery",Config(slow));Set(h,"ColdRecoverySweepSeconds",Config(10f));Set(h,"ColdRecoveryPauseSeconds",Config(10f));
    var e=Empty(engineType);engines.Add(e);Set(e,"_host",h);Set(e,"_pc",Activator.CreateInstance(assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate"),true));Set(e,"_mask",-1);Set(e,"_registryReady",true);Set(e,"_generation",1);Set(e,"_pendingHead",-1);Set(e,"_pendingTail",-1);Set(e,"_confirmationHead",-1);Set(e,"_confirmationTail",-1);Set(e,"_budgetFrame",-1);Set(e,"_coverageFrame",-1);Set(e,"_coldRecoveryMetricsFrame",-1);
    foreach(string n in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_coverageAuditEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline"}){var f=engineType.GetField(n,flags);if(f!=null)f.SetValue(e,Activator.CreateInstance(f.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(e,n,new int[3]);
    Set(e,"_boxes",Array.CreateInstance(engineType.GetNestedType("Box",BindingFlags.NonPublic),capacity));Set(e,"_applyQueue",new int[capacity]);Set(e,"_slots",Array.CreateInstance(engineType.GetNestedType("Slot",BindingFlags.NonPublic),3));Set(e,"_deltaCache",Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),flags,null,new object[]{capacity},null));return e;
}
int Register(object e,MeshRenderer r){Call(e,"AddCandidate",r,r.GetComponent<MeshFilter>(),r.sharedMaterials);return ((Dictionary<MeshRenderer,int>)Get(e,"_rendererIndex"))[r];}
object Entry(object e,int index)=>((System.Collections.IList)Get(e,"_entries"))[index];
uint Valid(object e,int index)=>(uint)Get(((Array)Get(e,"_boxes")).GetValue(index),"valid");
string Lane(object e,int index)=>Call(e,"AuditLaneFor",index).ToString();
bool Drawn(MeshRenderer r)=>r!=null&&r.enabled&&!r.forceRenderingOff&&r.shadowCastingMode!=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
void ResetFrame(object e)
{
    Set(e,"_coverageAuditMs",0d);Set(e,"_unownedRefreshes",0);Set(e,"_coldRecoveryFrameVisits",0);Set(e,"CoverageAuditChecks",0);Set(e,"_coveragePass",(int)Get(e,"_coveragePass")+1);
}
void Frame(object e,double now,bool reset=true){if(reset)ResetFrame(e);Call(e,"RunBackgroundAudit",now);Check(!(bool)Get(e,"_invalid"),"background audit must not fail open silently");}
void Packet(object e,int index,bool stall=false)
{
    int capacity=((Array)Get(e,"_boxes")).Length;var data=new uint[4+(capacity+3)/4];data[4+index/4]=1u<<((index&3)*8);
    Set(e,"_budgetFrame",Time.frameCount);Set(e,"_hideAttempts",stall?256:0);Set(e,"_confirmationAdmissions",0);Call(e,"ConsumeData",data,false);
}
void Release(object e){Call(e,"RestoreAll");engines.Remove(e);}
Delegate Bind(MethodInfo method,Type signature)
{
    var invoke=signature.GetMethod("Invoke");var args=invoke.GetParameters().Select((p,i)=>System.Linq.Expressions.Expression.Parameter(p.ParameterType,"p"+i)).ToArray();
    int offset=method.IsStatic?0:1;var converted=method.GetParameters().Select((p,i)=>System.Linq.Expressions.Expression.Convert(args[i+offset],p.ParameterType)).ToArray();
    System.Linq.Expressions.Expression body=System.Linq.Expressions.Expression.Call(method.IsStatic?null:System.Linq.Expressions.Expression.Convert(args[0],method.DeclaringType),method,converted);if(invoke.ReturnType!=typeof(void))body=System.Linq.Expressions.Expression.Convert(body,invoke.ReturnType);return System.Linq.Expressions.Expression.Lambda(signature,body,args).Compile();
}
var start=(Func<string,string,object,object>)Bind(pluginType.GetMethod("StartRuntimeMeasurement",statics),typeof(Func<string,string,object,object>));
var stop=(Func<object,string>)Bind(pluginType.GetMethod("StopRuntimeMeasurement",statics),typeof(Func<object,string>));
var sample=(Func<int,int,object,double,int>)Bind(pluginType.GetMethod("SampleRuntimeMeasurement",statics),typeof(Func<int,int,object,double,int>));
var active=pluginType.GetField("ActiveRuntimeMeasurement",statics);object capture=null;
long Total(string name)=>((long[])Get(capture,"_total"))[Convert.ToInt32(Enum.Parse(counterType,name))];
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
        Check((int)Call(s,"Tick",110d)==2&&Prop(s,"Phase").ToString()=="Pause","completion starts pause");Check((int)Call(s,"Tick",119.999)==0&&Drain(s,119.999).Count==0,"ten second pause has no work");Check((int)Call(s,"Tick",120d)==1&&Drain(s,120).Count==0,"next sweep starts without catchup");Check(Drain(s,130).Count==100,"one more visit each next cycle");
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
        var rest=Drain(s,10);Check(rest.SequenceEqual(new[]{2,4,5,6,7}),"unvisited removals do not skip others; reused/promoted nodes wait");Check((int)Prop(s,"Remaining")==0,"cohort retirement accounting");Call(s,"Tick",10d);Call(s,"Tick",20d);var next=Drain(s,30);Check(next.Count==9&&next.Distinct().Count()==9&&next.Contains(0)&&next.Contains(3)&&next.Contains(8),"new/reused entries in next sweep");
        var one=Schedule(1);Call(one,"Tick",0d);var sole=Get(one,"_head");Call(one,"Remove",sole);Check((int)Call(one,"Tick",9d)==0&&Prop(one,"Phase").ToString()=="Sweep","empty removed cohort retains minimum ten seconds");Check((int)Call(one,"Tick",10d)==2,"empty completion");Call(one,"Tick",20d);Check(Prop(one,"Phase").ToString()=="Idle","empty idle has no jobs");
        var over=Schedule(100);Call(over,"Tick",0d);Check(Drain(over,1000,32).Count==32&&(bool)Call(over,"IsOverrun",1000d),"hitch work capped and extends active sweep");Check((int)Call(over,"Tick",1000d)==0,"no next-cycle catchup while overdue");Drain(over,1001);Call(over,"Tick",1001d);Check((int)Call(over,"Tick",1010.999)==0&&(int)Call(over,"Tick",1011d)==1,"pause from actual late completion");
    }
    notes.AppendLine("scheduler=quarter/half/full,10s minimum,10s actual-completion pause,0/1/3/3680/100000,once/cohort,new/promotion/reuse/removal/retirement fairness,hitch overrun PASS");
    // Driver destruction, full checks (not old three-visit deferral), native fresh proof, direct event wake.
    for(int kind=0;kind<3;kind++)foreach(bool ancestor in new[]{false,true})
    {
        var p=ancestor?Node("driver ancestor"):null;var r=Cube("driver "+kind,p==null?null:p.transform);var driver=Driver(p??r.gameObject,kind);var e=Engine(8);int i=Register(e,r);Call(e,"InitializeAuditLanes");
        Check(Lane(e,i)=="ColdRecovery"&&Valid(e,i)==0&&Drawn(r),"unsupported initial cold visible");Frame(e,0);Frame(e,10);Check((byte)Get(Entry(e,i),"coldAuditRemaining")==0&&Lane(e,i)=="ColdRecovery","scheduled check cannot arm old three-visit backoff");
        Object.DestroyImmediate(driver);Frame(e,15);Check(Valid(e,i)==0&&Drawn(r),"destroyed driver stays conservatively visible in pause");Frame(e,20);Frame(e,30);Check(Valid(e,i)==1&&Lane(e,i)=="Fast"&&Drawn(r),"scheduled destruction recovers query and promotes immediately");Packet(e,i);Check((bool)Get(Entry(e,i),"owned")&&!Drawn(r),"fresh accepted proof alone hides recovered geometry");
        var b=r.bounds;r.bounds=new Bounds(b.center+Vector3.one*8,b.size);Frame(e,30.1);Check(Drawn(r)&&!(bool)Get(Entry(e,i),"owned"),"active-proof geometry change revokes hide outside slow timing");r.ResetBounds();Release(e);
    }
    {
        var r=Cube("inactive unsupported");Driver(r.gameObject,0);r.gameObject.SetActive(false);var e=Engine(4);int i=Register(e,r);Call(e,"InitializeAuditLanes");Frame(e,0);r.gameObject.SetActive(true);Frame(e,10);Check(Drawn(r)&&Valid(e,i)==0&&Lane(e,i)=="ColdRecovery","activation never enables unsupported culling");
        Call(e,"InvalidateEntry",i);Check(Lane(e,i)=="Fast"&&(bool)Get(Entry(e,i),"coldRecoveryWake"),"explicit invalidation wakes immediately");Frame(e,10.1);Check(Lane(e,i)=="ColdRecovery"&&!(bool)Get(Entry(e,i),"coldRecoveryWake"),"only actual full refresh clears event wake");
        Call(e,"BeforeOwnerMutation",r.GetComponent<Rigidbody>(),false);Check(Lane(e,i)=="Fast","native bound owner pre-mutation wakes without waiting");Call(e,"RefreshDynamicEntry",i);Check(Lane(e,i)=="ColdRecovery","direct refresh bypasses slow schedule");
        foreach(string state in new[]{"retry","admitted","pending","desired","waiting"}){Set(Entry(e,i),state,true);Call(e,"SyncAuditLane",i);Check(Lane(e,i)=="Fast","proof exclusion "+state);Set(Entry(e,i),state,false);Call(e,"SyncAuditLane",i);Check(Lane(e,i)=="ColdRecovery","proof removal "+state);}
        var owner=Node("known window owner");owner.SetActive(false);var window=owner.AddComponent<EFT.Interactive.WindowBreaker>();window.Renderer=r;owner.SetActive(true);r.transform.SetParent(owner.transform,true);Call(e,"BeforeOwnerMutation",window,false);Check(Lane(e,i)=="Fast","known-owner adoption pre-event finds existing descendants");Call(e,"AfterOwnerMutation",window,true);Set(e,"_coverageFrame",-1);Call(e,"RefreshCoverage");i=((Dictionary<MeshRenderer,int>)Get(e,"_rendererIndex"))[r];Check(ReferenceEquals(Get(Entry(e,i),"window"),window)&&Lane(e,i)=="None"&&Valid(e,i)==1&&Drawn(r),"native owner queue rebinds adopted renderer without slow wait");Release(e);
    }
    // Count/time ceilings shared across repeated callbacks in one game frame; fast always first.
    {
        var e=Engine(128,true,128);for(int j=0;j<100;j++){var r=Cube("cap "+j);Driver(r.gameObject,j%3);Register(e,r);}Call(e,"InitializeAuditLanes");Frame(e,0);Frame(e,10);Check((int)Get(e,"_coldRecoveryFrameVisits")==32,"cold per-frame32 cap");Frame(e,10,false);Check((int)Get(e,"_coldRecoveryFrameVisits")==32,"duplicate callback cannot get another32");Frame(e,10.1);Check((int)Get(e,"_coldRecoveryFrameVisits")==32,"overdue work remains bounded next frame");
        ResetFrame(e);Set(e,"_coverageAuditMs",1000d);Call(e,"RunBackgroundAudit",10.2);Check((int)Get(e,"_coldRecoveryFrameVisits")==0,"shared time ceiling blocks cold before visits");Release(e);
        e=Engine(16,true,2);for(int j=0;j<3;j++){var r=Cube("mixed cold "+j);Driver(r.gameObject,0);Register(e,r);}var fast=Cube("fast priority");Register(e,fast);Call(e,"InitializeAuditLanes");Frame(e,0);Frame(e,10);Check((int)Get(e,"_unownedRefreshes")==2&&(int)Get(e,"_coldRecoveryFrameVisits")==1,"fast priority leaves only remaining shared count for cold");Release(e);
    }
    // Real native shadow dependencies: cold full checks discover joins/exits; stale visible pins only delay savings.
    scene=UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,UnityEditor.SceneManagement.NewSceneMode.Additive);System.IO.Directory.CreateDirectory(assetRoot+"/Locations");Check(UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene,assetRoot+"/Locations/Fixture.unity"),"owned temporary Locations scene");
    {
        var parent=Node("shadow parent");var outside=Node("outside");var detail=Cube("shadow detail",parent.transform);var proxy=Cube("shadow proxy",parent.transform,true);var mover=Cube("cold mover",outside.transform);Driver(mover.gameObject,0);
        var e=Engine(12);int d=Register(e,detail),m=Register(e,mover);Call(e,"CollectSiblingShadowProxy",proxy);Call(e,"InitializeShadowLods");Call(e,"InitializeAuditLanes");Packet(e,d);Check(proxy.forceRenderingOff&&detail.forceRenderingOff&&Lane(e,m)=="ColdRecovery","suppressed native group starts independent of cold object");Frame(e,0);mover.transform.SetParent(parent.transform,true);Frame(e,10);Check(!proxy.forceRenderingOff&&Lane(e,m)=="ColdRecovery"&&Drawn(mover),"scheduled parent discovery releases suppressed group while dependency stays cold");mover.transform.SetParent(outside.transform,true);Frame(e,10.1);Check(!proxy.forceRenderingOff&&Lane(e,m)=="ColdRecovery","cold dependent exit conservatively pins old group during pause");Frame(e,20);Frame(e,30);Check(proxy.forceRenderingOff&&Lane(e,m)=="ColdRecovery","scheduled cold full check detaches exited dependency and resumes shadow savings");
        mover.transform.SetParent(parent.transform,true);Call(e,"InvalidateEntry",m);Check(Lane(e,m)=="Fast"&&(bool)Get(Entry(e,m),"coldRecoveryWake"),"explicit dependency wake immediately enters fast lane");Frame(e,30.1);Check(Lane(e,m)=="ColdRecovery"&&!proxy.forceRenderingOff&&!(bool)Get(Entry(e,m),"coldRecoveryWake"),"explicit wake joins dependency before next slow sweep then returns cold after full refresh");var oldNode=Get(Entry(e,m),"coldRecoveryNode");Call(e,"RetireEntry",m);Check(Lane(e,m)=="None"&&proxy.forceRenderingOff&&!(bool)Get(oldNode,"member"),"retirement unlinks scheduler and native dependency");var replacement=Cube("replacement");Driver(replacement.gameObject,0);int reused=Register(e,replacement);Check(reused==m&&!ReferenceEquals(Get(Entry(e,m),"coldRecoveryNode"),oldNode),"slot reused with separate incarnation state");
        var slot=Activator.CreateInstance(engineType.GetNestedType("Slot",BindingFlags.NonPublic),true);Set(slot,"frame",Time.frameCount);Set(slot,"token",123);Set(slot,"generation",1);Set(e,"_retained",slot);Set(e,"_applied",true);Call(e,"ToggleFreeze");Check((bool)Prop(e,"Frozen")&&detail.forceRenderingOff,"freeze keeps owned flags");Call(e,"RestoreAll");Check(!(bool)Prop(e,"Frozen")&&Drawn(detail)&&!proxy.forceRenderingOff,"A-D-style full restore thaws and restores flags");Call(e,"Dispose");Check((bool)Get(e,"_disposed")&&Drawn(detail),"scene/engine teardown keeps restoration");engines.Remove(e);
    }
    {
        var parent=Node("initial dependency");var r=Cube("initial unsupported dependent",parent.transform);Driver(r.gameObject,0);var proxy=Cube("initial dependent proxy",parent.transform,true);var e=Engine(4);int i=Register(e,r);Call(e,"CollectSiblingShadowProxy",proxy);Call(e,"InitializeShadowLods");Call(e,"InitializeAuditLanes");Check(Lane(e,i)=="ColdRecovery"&&(int)Prop(e,"ColdRecoveryCount")==1&&!proxy.forceRenderingOff,"preexisting cold shadow dependency pins group drawing");Frame(e,0);Check((int)Get(e,"CoverageAuditChecks")==0&&Drawn(r)&&!proxy.forceRenderingOff,"cold dependency has no startup audit burst");Frame(e,9.999);Check((int)Get(e,"CoverageAuditChecks")==0&&Drawn(r)&&!proxy.forceRenderingOff,"single cold dependency waits for full sweep deadline");Frame(e,10);Check((int)Get(e,"CoverageAuditChecks")==1&&Lane(e,i)=="ColdRecovery"&&Drawn(r)&&!proxy.forceRenderingOff,"scheduled dependent full check retains visible pin");Frame(e,15);Check((int)Get(e,"CoverageAuditChecks")==0&&Drawn(r)&&!proxy.forceRenderingOff,"cold dependency pause has no background visits");Release(e);
    }
    {
        var parent=Node("destroyed cold pin parent");var detail=Cube("destroyed pin supported detail",parent.transform);var r=Cube("destroyed cold pin",parent.transform);Driver(r.gameObject,0);var proxy=Cube("destroyed pin proxy",parent.transform,true);var e=Engine(8);int d=Register(e,detail),i=Register(e,r);Call(e,"CollectSiblingShadowProxy",proxy);Call(e,"InitializeShadowLods");Call(e,"InitializeAuditLanes");Packet(e,d);var group=((System.Collections.IList)Get(Entry(e,i),"shadowGroups"))[0];
        Check(Lane(e,i)=="ColdRecovery"&&!(bool)Get(Entry(e,i),"owned")&&Drawn(r)&&detail.forceRenderingOff&&!proxy.forceRenderingOff&&(int)Get(group,"visible")==1,"unowned cold dependency pins proxy despite owned supported detail");Frame(e,0);Object.DestroyImmediate(r.gameObject);Frame(e,9.999);Check(Lane(e,i)=="ColdRecovery"&&!proxy.forceRenderingOff&&(int)Get(group,"visible")==1,"destroyed cold member conservatively retains stale visible pin before scheduled visit");Frame(e,10);Check(Lane(e,i)=="None"&&(int)Get(group,"visible")==0&&detail.forceRenderingOff&&proxy.forceRenderingOff,"scheduled retirement removes destroyed cold pin and resumes shadow savings");Release(e);
    }
    notes.AppendLine("native=all drivers/self+ancestor destruction->query->fresh hide,unsupported activation,event/direct wake,known-owner queue adoption,count32/sharedtime/fastpriority,cold shadow enter/exit/dependency/destroyed-pin/retire/reuse,geometry proof,freeze/full restore/dispose PASS; no generic AddComponent event guarantee");
    // Capture changes observation only. Pause must not open a background audit or reason snapshot.
    {
        var r=Cube("capture parity");Driver(r.gameObject,0);var e=Engine(4);int i=Register(e,r);Call(e,"InitializeAuditLanes");Frame(e,0);Frame(e,10);Check(Drawn(r)&&Lane(e,i)=="ColdRecovery","capture-off baseline");Release(e);
        e=Engine(4);i=Register(e,r);Call(e,"InitializeAuditLanes");BeginCapture("lane-accounting");sample(Time.frameCount,3,e,double.NaN);Frame(e,0);Frame(e,10);Check(Total("ColdRecoveryVisits")==1&&Total("FastAuditVisits")==0&&Total("AuditVisits")==1&&Total("AuditColdDeferred")==0,"actual lane counters and full check");long calls=Total("AuditCalls"),reasons=Total("BackgroundAuditCoverageUnknownDriver");Frame(e,11);Frame(e,15);Frame(e,19.99);Check(Total("AuditCalls")==calls&&Total("BackgroundAuditCoverageUnknownDriver")==reasons,"pause has no timed audit or reason snapshot");Check(Drawn(r)&&Valid(e,i)==0&&(int)Prop(e,"AuditedDynamicCount")==1&&(int)Prop(e,"ColdRecoveryCount")==1,"capture-on same visibility and union includes cold");EndCapture(e);Release(e);
    }
    // Same 3680 native objects, simulated120FPS over TWO whole20s cycles. All
    // setup/phase translation/assertions/CSV are outside the bound production call.
    // Clock fields translate synthetic elapsed time to the real unscaled clock;
    // production Tick/Due/TryTake, frame/time/count limits and native checks still run.
    var refresh=(Action<object>)Bind(engineType.GetMethod("RefreshCoverage",flags),typeof(Action<object>));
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
    var eo=System.Linq.Expressions.Expression.Parameter(typeof(object),"e");var cast=System.Linq.Expressions.Expression.Convert(eo,engineType);
    var resetFrame=System.Linq.Expressions.Expression.Lambda<Action<object>>(System.Linq.Expressions.Expression.Block(
        System.Linq.Expressions.Expression.Assign(System.Linq.Expressions.Expression.Field(cast,engineType.GetField("_coverageFrame",flags)),System.Linq.Expressions.Expression.Constant(-1)),
        System.Linq.Expressions.Expression.Assign(System.Linq.Expressions.Expression.Field(cast,engineType.GetField("_coldRecoveryMetricsFrame",flags)),System.Linq.Expressions.Expression.Constant(-1)),
        System.Linq.Expressions.Expression.Empty()),eo).Compile();
    var setStarted=DoubleSetter(scheduleType,"_started");var setPause=DoubleSetter(scheduleType,"_pauseUntil");var phaseOf=IntGetter(scheduleType,"Phase",true);var visitsOf=IntGetter(engineType,"CoverageAuditChecks");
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
        int arm=(round+order)%4;bool slow=(arm&1)!=0,record=arm>=2;var e=Engine(world.Length,slow);foreach(var r in world)Register(e,r);Call(e,"InitializeAuditLanes");var schedule=Get(e,"_coldRecovery");
        // Warm the same bound production path, then restart only the scheduler for
        // the measured40synthetic seconds. This is fixture state, not runtime API.
        for(int w=0;w<16;w++){resetFrame(e);refresh(e);}
        Set(schedule,"<Phase>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.Engine.ColdRecoveryPhase"),"Idle"));
        double syntheticStarted=0,syntheticPauseUntil=0;int beforePhase=0;
        if(record){BeginCapture("perf-"+round+"-"+arm);sample(Time.frameCount,3,e,double.NaN);}
        for(int f=0;f<perfFrames;f++)
        {
            double syntheticNow=f/120d,realNow=Time.unscaledTimeAsDouble;
            beforePhase=phaseOf(schedule);
            if(beforePhase==1)setStarted(schedule,realNow-(syntheticNow-syntheticStarted));
            else if(beforePhase==2)setPause(schedule,realNow+(syntheticPauseUntil-syntheticNow));
            resetFrame(e);int a=GC.CollectionCount(0),b=GC.CollectionCount(1),c=GC.CollectionCount(2);
            long began=System.Diagnostics.Stopwatch.GetTimestamp();refresh(e);long ended=System.Diagnostics.Stopwatch.GetTimestamp();
            costs[f]=(ended-began)*1000d/System.Diagnostics.Stopwatch.Frequency;visitCounts[f]=visitsOf(e);garbage[f,0]=GC.CollectionCount(0)-a;garbage[f,1]=GC.CollectionCount(1)-b;garbage[f,2]=GC.CollectionCount(2)-c;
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
    try{foreach(var e in engines)try{Call(e,"RestoreAll");}catch{}}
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
