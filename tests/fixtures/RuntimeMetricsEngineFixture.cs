// Unity C# execution bridge METHOD BODY: evaluate this entire file after the primary builds Release.
// CPU/native-renderer fixture only. Never render, dispatch, step Play, patch hooks, or construct ConfigFile.
// Returns RUNTIME_METRICS_ENGINE_PASS with checks, exact artifact directory and isolated audit summaries.
// Artifacts: provenance.txt (images/source/config/scope), core-events.csv, core-on.csv + recorder sidecars,
// audit-frames.csv, audit-samples.csv, audit-summary.csv, audit-on-*.csv + sidecars, result.txt.
// Installed baseline/current-off/current-on share the SAME fixture renderers and rotate execution order.
const string root="@@REPO@@";
const string installed="@@BASELINE_DLL@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
const int count=384,budget=128,frames=24,warmupRounds=3,sampleRounds=9;
string dll="@@BIN@@/FuckThisCulling.dll";
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Runtime metrics engine fixture: "+why);}
string N(double v)=>v.ToString("R",System.Globalization.CultureInfo.InvariantCulture);
string Hash(byte[] b){using(var s=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(s.ComputeHash(b)).Replace("-","").ToLowerInvariant();}
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
// The installed baseline image can predate the key-matching field names; set whichever name the image has.
void SetEither(object o,string n,string baselineName,object v){var f=o.GetType().GetField(n,flags)??o.GetType().GetField(baselineName,flags);if(f==null)throw new Exception("Missing field "+n+" ("+baselineName+") on "+o.GetType().FullName);f.SetValue(o,v);}
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
object Call(object o,string n,params object[] args){try{return o.GetType().GetMethod(n,flags).Invoke(o,args);}catch(TargetInvocationException e){throw new Exception(n+" failed",e.InnerException??e);}}
Delegate Bind(MethodInfo m,Type d)
{
    Check(m!=null,"required method for "+d);var sig=d.GetMethod("Invoke");
    var args=sig.GetParameters().Select((p,i)=>System.Linq.Expressions.Expression.Parameter(p.ParameterType,"p"+i)).ToArray();
    int offset=m.IsStatic?0:1;var converted=m.GetParameters().Select((p,i)=>System.Linq.Expressions.Expression.Convert(args[i+offset],p.ParameterType)).ToArray();
    System.Linq.Expressions.Expression body=System.Linq.Expressions.Expression.Call(m.IsStatic?null:System.Linq.Expressions.Expression.Convert(args[0],m.DeclaringType),m,converted);
    if(sig.ReturnType!=typeof(void))body=System.Linq.Expressions.Expression.Convert(body,sig.ReturnType);
    return System.Linq.Expressions.Expression.Lambda(d,body,args).Compile();
}
Action<object,int> IntSetter(Type t,string name)
{
    var o=System.Linq.Expressions.Expression.Parameter(typeof(object),"o");var v=System.Linq.Expressions.Expression.Parameter(typeof(int),"v");
    var field=System.Linq.Expressions.Expression.Field(System.Linq.Expressions.Expression.Convert(o,t),t.GetField(name,flags));
    return System.Linq.Expressions.Expression.Lambda<Action<object,int>>(System.Linq.Expressions.Expression.Block(System.Linq.Expressions.Expression.Assign(field,v),System.Linq.Expressions.Expression.Empty()),o,v).Compile();
}
Func<object,double> DoubleGetter(Type t,string name)
{
    var o=System.Linq.Expressions.Expression.Parameter(typeof(object),"o");return System.Linq.Expressions.Expression.Lambda<Func<object,double>>(System.Linq.Expressions.Expression.Field(System.Linq.Expressions.Expression.Convert(o,t),t.GetField(name,flags)),o).Compile();
}
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
byte[] baselineImage=System.IO.File.ReadAllBytes(installed),currentImage=System.IO.File.ReadAllBytes(dll);
var sourceFiles=System.IO.Directory.EnumerateFiles(root+"/src/FuckThisCulling","*.cs",System.IO.SearchOption.AllDirectories).Where(p=>!p.Replace((char)92,(char)47).Contains("/obj/")&&!p.Replace((char)92,(char)47).Contains("/bin/")).Concat(System.IO.Directory.EnumerateFiles(root,"*.cs",System.IO.SearchOption.TopDirectoryOnly)).OrderBy(p=>p,StringComparer.Ordinal).ToArray();
Check(sourceFiles.All(p=>System.IO.File.GetLastWriteTimeUtc(p)<=System.IO.File.GetLastWriteTimeUtc(dll)),"build Release after all production source changes");
var baseline=Assembly.Load(baselineImage);var current=Assembly.Load(currentImage);
Check(!ReferenceEquals(baseline,current),"byte-loaded assemblies are isolated");
foreach(var a in new[]{baseline,current})
{
    var debug=a.GetCustomAttributes(typeof(System.Diagnostics.DebuggableAttribute),false).Cast<System.Diagnostics.DebuggableAttribute>().FirstOrDefault();
    Check(debug==null||!debug.IsJITOptimizerDisabled,"timed image is not JIT-optimization-disabled: "+a.FullName);
}
var plugin=current.GetType("FuckThisCulling.Plugin",true);var metrics=current.GetType("FuckThisCulling.Diagnostics.RuntimeMetrics",true);var currentEngine=current.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
var active=plugin.GetField("ActiveRuntimeMeasurement",statics);Check(active.GetValue(null)==null,"refuse to disturb another capture in this assembly");
// Also refuse an active capture in another loaded copy; never overwrite another session's static pointer.
foreach(var a in AppDomain.CurrentDomain.GetAssemblies()){var f=a.GetType("FuckThisCulling.Plugin")?.GetField("ActiveRuntimeMeasurement",statics);if(f!=null)Check(f.GetValue(null)==null,"no existing capture in loaded "+a.FullName);}
var start=(Func<string,string,object,object>)Bind(plugin.GetMethod("StartRuntimeMeasurement",statics),typeof(Func<string,string,object,object>));
var stop=(Func<object,string>)Bind(plugin.GetMethod("StopRuntimeMeasurement",statics),typeof(Func<object,string>));
var sample=(Func<int,int,object,double,int>)Bind(plugin.GetMethod("SampleRuntimeMeasurement",statics),typeof(Func<int,int,object,double,int>));
var observe=(Action<object,int>)Bind(metrics.GetMethod("ObserveFrame",flags),typeof(Action<object,int>));
var counterType=metrics.GetNestedType("Counter",BindingFlags.NonPublic|BindingFlags.Public);
long Total(object session,string name)=>((long[])Get(session,"_total"))[Convert.ToInt32(Enum.Parse(counterType,name))];
var generic=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("BepInEx.Configuration.ConfigEntry`1")).First(t=>t!=null);
object Config<T>(T v){var c=Empty(generic.MakeGenericType(typeof(T)));Set(c,"_typedValue",v);return c;}
string run="@@OUT@@/cpu-runtime-followup-20261027/engine-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff",System.Globalization.CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N");
System.IO.Directory.CreateDirectory(run);
var objects=new List<GameObject>();var renderers=new List<MeshRenderer>();var savedEnabled=new List<bool>();var savedForced=new List<bool>();var savedShadows=new List<UnityEngine.Rendering.ShadowCastingMode>();var engines=new List<object>();
var oldCulture=System.Threading.Thread.CurrentThread.CurrentCulture;var oldUi=System.Threading.Thread.CurrentThread.CurrentUICulture;bool oldPause=EditorApplication.isPaused;object ownedCapture=null;
string policy="Mode=D;KeepShadows=false;PreservedShadowMinDiameter=0;CullLoot/CullMovables/CullWindows/IncludePanes=true;CoverJitterCycle=false;StableQueries=core:2,audit:1;BoundsScale=1.05;BoundsPadding=0.75;HideBudget=256;MaxExternalStatusChecksPerFrame=32;MaxUnownedDynamicRefreshesPerFrame=128;MaxDynamicAuditMilliseconds=1000(nonbinding fixture only);SlowUnsupportedRecovery=false(explicit fast A/B arm; absent in installed baseline);optional engine policies remain uninitialized/disabled; no production config edited";
string provenance="classification=non-live;fixture=RuntimeMetricsEngineFixture;ordinary temporary native MeshRenderer flags/actual packed consumer and fallback audit;installed.sha256="+Hash(baselineImage)+";current.sha256="+Hash(currentImage)+";"+policy;
MeshRenderer Cube(string name)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(go);go.name="HiZ metrics fixture "+name;go.transform.position=new Vector3(30000,10000,0);
    var collider=go.GetComponent<Collider>();if(collider!=null)Object.DestroyImmediate(collider);
    var r=go.GetComponent<MeshRenderer>();renderers.Add(r);savedEnabled.Add(r.enabled);savedForced.Add(r.forceRenderingOff);savedShadows.Add(r.shadowCastingMode);return r;
}
object Engine(Assembly a,int capacity,int stable)
{
    // Resolve types by the arm's own assembly name so a legacy TarkovHiZCulling baseline image can be compared.
    var ns=a.GetName().Name+".";var et=a.GetType(ns+"Engine.VisibilityEngine",true);var host=Empty(a.GetType(ns+"Plugin",true));
    Set(host,"<Mode>k__BackingField",Enum.Parse(a.GetType(ns+"TestMode"),"D"));
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(host,n,Config(true));
    Set(host,"KeepShadows",Config(false));Set(host,"CoverJitterCycle",Config(false));Set(host,"StableQueries",Config(stable));Set(host,"BoundsScale",Config(1.05f));Set(host,"BoundsPadding",Config(.75f));Set(host,"HideBudget",Config(256));SetEither(host,"MaxExternalStatusChecksPerFrame","DisabledCheckBudget",Config(32));SetEither(host,"MaxUnownedDynamicRefreshesPerFrame","DynamicRefreshBudget",Config(budget));SetEither(host,"MaxDynamicAuditMilliseconds","DynamicAuditMs",Config(1000f));
    // Baseline images predate this setting; current image explicitly measures the same fast A/B policy.
    var recoveryPolicy=host.GetType().GetField("SlowUnsupportedRecovery",flags);if(recoveryPolicy!=null)recoveryPolicy.SetValue(host,Config(false));
    var e=Empty(et);engines.Add(e);Set(e,"_host",host);Set(e,"_pc",Activator.CreateInstance(a.GetType(ns+"PerfectCulling.PcGeometryGate"),true));Set(e,"_mask",-1);Set(e,"_registryReady",true);Set(e,"_generation",1);Set(e,"_pendingHead",-1);Set(e,"_pendingTail",-1);Set(e,"_budgetFrame",-1);Set(e,"_coverageFrame",-1);
    foreach(string n in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_coverageAuditEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline"}){var f=et.GetField(n,flags);if(f!=null)f.SetValue(e,Activator.CreateInstance(f.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(e,n,new int[3]);
    Set(e,"_boxes",Array.CreateInstance(et.GetNestedType("Box",BindingFlags.NonPublic),capacity));Set(e,"_applyQueue",new int[capacity]);Set(e,"_slots",Array.CreateInstance(et.GetNestedType("Slot",BindingFlags.NonPublic),3));Set(e,"_deltaCache",Activator.CreateInstance(a.GetType(ns+"Engine.VisibilityDeltaCache"),flags,null,new object[]{capacity},null));return e;
}
void Register(object e,MeshRenderer r)=>Call(e,"AddCandidate",r,r.GetComponent<MeshFilter>(),r.sharedMaterials);
void Release(object e){Call(e,"RestoreAll");engines.Remove(e);}
var coreEvents=new System.Text.StringBuilder("capture,step,forced,shadowHidden,owned,pending,waiting,desired,hides,restores,stateWrites\n");
var auditFrames=new System.Text.StringBuilder("round,warmup,order,arm,frame,envelopeMs,auditPhaseMs,visits,cheap,bounds,invalidations,restorations,gc0,gc1,gc2,trace\n");
var auditSamples=new System.Text.StringBuilder("round,warmup,order,arm,envelopeMs,auditPhaseMs,gc0,gc1,gc2\n");
var measurements=new Dictionary<string,List<double[]>>();foreach(string arm in new[]{"installed-baseline","current-off","current-on"})measurements.Add(arm,new List<double[]>());
try
{
    EditorApplication.isPaused=true;System.Threading.Thread.CurrentThread.CurrentCulture=new System.Globalization.CultureInfo("fr-FR");System.Threading.Thread.CurrentThread.CurrentUICulture=new System.Globalization.CultureInfo("fr-FR");
    var meta=new System.Text.StringBuilder(provenance+"\ninvocation=evaluate entire tests/fixtures/RuntimeMetricsEngineFixture.cs as Unity bridge method body after Release build; no runs performed by script author\n");
    meta.AppendLine("scope=paused Editor CPU/native property fixture; no camera render, GPU dispatch, game hooks, live frames, allocation-byte API or savings claim; no plugin/ConfigFile constructor; isolated engines populated via actual AddCandidate");
    meta.AppendLine("timing=precompiled delegates only in timed audit section; envelope includes reset of fixture frame guard and actual RefreshCoverage with recorder hook overhead; excludes setup, mutation, assertions, sample/export; nested auditPhaseMs is coverageAuditMs and NOT additive; GC.CollectionCount deltas cover timed section only, not allocated bytes");
    meta.AppendLine("design=384 same-world objects; 128 visits/call; 24 calls/batch; 3 warmup rounds plus 9 measured rounds; arm order rotates; 1000ms nonbinding ceiling checked by exact visit counts, no wall-clock-equalization; no forced GC");
    meta.AppendLine("installed.path="+installed+"\ninstalled.mvid="+baseline.ManifestModule.ModuleVersionId+"\ncurrent.path="+dll+"\ncurrent.mvid="+current.ManifestModule.ModuleVersionId+"\nfixture.sha256="+Hash(System.IO.File.ReadAllBytes(root+"/tests/fixtures/RuntimeMetricsEngineFixture.cs")));
    foreach(string p in sourceFiles)meta.AppendLine("source.sha256="+Hash(System.IO.File.ReadAllBytes(p))+" "+p.Substring(root.Length+1));
    System.IO.File.WriteAllText(run+"/provenance.txt",meta.ToString());
    var detail=Cube("core detail");var shadow=Cube("core shadow");shadow.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
    string[] offTrace=null;
    for(int enabled=0;enabled<2;enabled++)
    {
        var e=Engine(current,4,2);Register(e,detail);var entries=(System.Collections.IList)Get(e,"_entries");var entry=entries[0];var gate=Get(e,"_pc");
        // Match ShadowPolicyCpuFixture's post-discovery group pattern; no PC worker/static mutation.
        var group=Activator.CreateInstance(gate.GetType().GetNestedType("ShadowLodGroup",BindingFlags.NonPublic),true);((HashSet<Renderer>)Get(group,"Details")).Add(detail);((HashSet<Renderer>)Get(group,"Shadows")).Add(shadow);((System.Collections.IList)Get(gate,"ShadowGroups")).Add(group);Call(e,"InitializeShadowLods");
        var consume=(Action<object,uint[],bool>)Bind(currentEngine.GetMethod("ConsumeData",flags),typeof(Action<object,uint[],bool>));var pump=(Action<object,bool>)Bind(currentEngine.GetMethod("PumpSuppression",flags),typeof(Action<object,bool>));
        var trace=new List<string>();var data=new uint[5];object session=null;int queued=0,cancelled=0,dequeued=0,applied=0,admissions=0;long ageSum=0;
        if(enabled!=0){ownedCapture=start(run+"/core-on.csv",provenance+";scope=core actual consumer/confirmation/queue/shadow",null);session=ownedCapture;}
        void Event(string step)
        {
            string state=string.Join(",",detail.forceRenderingOff?1:0,(!shadow.enabled||shadow.forceRenderingOff)?1:0,(bool)Get(entry,"owned")?1:0,Get(e,"_pendingCount"),((List<int>)Get(e,"_waiting")).Count,((List<int>)Get(e,"_desired")).Count,Get(e,"HideTransitions"),Get(e,"RestoreTransitions"),Get(e,"StateWrites"));trace.Add(step+":"+state);coreEvents.AppendLine(enabled+","+step+","+state);
        }
        void Packet(uint lane,bool stall)
        {
            // Exhaust only the APPLY budget, not confirmation admissions, to observe a real queued hide.
            Set(e,"_budgetFrame",Time.frameCount);Set(e,"_hideAttempts",stall?256:0);Set(e,"_confirmationAdmissions",0);data[4]=lane;consume(e,data,false);
        }
        Packet(0,false);Event("visible");Check(!detail.forceRenderingOff,"initial visible renderer");
        Packet(1,true);Event("confirmation-one");Check((bool)Get(entry,"waiting")&&!(bool)Get(entry,"admitted")&&!detail.forceRenderingOff,"first sample must wait");
        Packet(1,true);queued++;admissions++;Event("queued-cancel-target");Check((bool)Get(entry,"pending")&&!detail.forceRenderingOff,"second sample queues without native write when apply budget exhausted");
        Packet(0,true);cancelled++;Event("cancelled-visible");Check(!(bool)Get(entry,"pending")&&!(bool)Get(entry,"desired")&&!detail.forceRenderingOff,"visible packet cancels queued hide without ownership");
        Packet(1,true);Packet(1,true);queued++;admissions++;Event("queued-apply-target");
        int queuedFrame=Time.frameCount;const int configuredAge=7;if(session!=null)observe(session,queuedFrame+configuredAge);Set(e,"_hideAttempts",0);pump(e,false);dequeued++;applied++;ageSum+=configuredAge;Event("native-hide");
        // ObserveFrame supplies deliberately configured age metadata only; Unity does not advance.
        // These 7/3-frame age assertions are not measured latency or a claim about real frame cadence.
        // Fixture gate has no Owned/details membership (detail is only in the shadow group) so the detail keeps forceRenderingOff;
        // the linked ShadowsOnly proxy has a gate and no external enabled writer so it hides via enabled=false, forceRenderingOff untouched.
        Check(detail.forceRenderingOff&&detail.enabled&&!shadow.enabled&&!shadow.forceRenderingOff&&(bool)Get(entry,"owned"),"actual Pump writes detail (forceRenderingOff) and linked shadow (enabled=false) only after confirmation and dequeue");
        // RestoreAll preserves desired proof; Pump itself must count and perform the desired requeue.
        Call(e,"RestoreAll");Event("restore-all");Check(!detail.forceRenderingOff&&detail.enabled&&shadow.enabled&&!shadow.forceRenderingOff,"restore-all reveals native flags (detail forceRenderingOff cleared, shadow enabled restored)");
        int desiredBefore=((List<int>)Get(e,"_desired")).Count;Check(desiredBefore==1,"desired membership retained for real reapply");
        long visits=session==null?0:Total(session,"DesiredRequeueVisits"),passes=session==null?0:Total(session,"DesiredRequeuePasses");
        if(session!=null)observe(session,queuedFrame+10);Set(e,"_hideAttempts",256);pump(e,false);queued++;Event("desired-requeued");Check((bool)Get(entry,"pending")&&!detail.forceRenderingOff,"Pump requeues desired proof with no direct QueueHide call");
        if(session!=null)Check(Total(session,"DesiredRequeueVisits")-visits==desiredBefore&&Total(session,"DesiredRequeuePasses")-passes==1,"desired requeue counters equal observed list visit/pass");
        if(session!=null)observe(session,queuedFrame+13);Set(e,"_hideAttempts",0);pump(e,false);dequeued++;applied++;ageSum+=3;Event("desired-native-hide");
        Packet(0,false);Event("visible-restored");Check(!detail.forceRenderingOff&&detail.enabled&&shadow.enabled&&!shadow.forceRenderingOff&&!(bool)Get(entry,"owned"),"visible packed lane restores detail and shadow immediately");
        Check((long)Get(e,"HideTransitions")==applied&&(long)Get(e,"RestoreTransitions")==applied,"native ownership events independently conserve hide/restore");
        if(session!=null)
        {
            Check(Total(session,"HideQueued")==queued&&Total(session,"HideCancelled")==cancelled&&Total(session,"HideDequeued")==dequeued&&queued==cancelled+dequeued+(int)Get(e,"_pendingCount"),"queue event conservation from observed enqueue/cancel/dequeue states");
            Check(Total(session,"HideApplied")==applied&&Total(session,"HideInvalidDequeued")==0,"successful native writes equal applied counters");
            Check(Total(session,"QueueAdmissionAgeFrames")==ageSum&&Total(session,"QueueApplicationAgeFrames")==ageSum&&Total(session,"QueueAdmissionAgeSamples")==dequeued&&Total(session,"QueueApplicationAgeSamples")==applied&&Total(session,"QueueAgeUnknown")==0,"configured 7/3 frame ages count at actual Pump admission/application");
            Check(Total(session,"ConfirmationAdmissions")==admissions&&Total(session,"ProofAdmissionAgeSamples")==admissions&&Total(session,"ProofAdmissionAgeFrames")==0&&Total(session,"ProofAdmissionAgeUnknown")==0,"actual confirmations have two paused-Editor zero-frame proofs, not fabricated live-frame latency");
            long transitions=(long)Get(e,"HideTransitions")+(long)Get(e,"RestoreTransitions");
            Check(Total(session,"ShadowOwnershipTransitions")==transitions&&Total(session,"ShadowOwnershipFanout")==transitions&&Total(session,"ShadowGroupTransitions")==transitions&&Total(session,"ShadowGroupFanout")==transitions&&Total(session,"ShadowRendererTransitions")==transitions&&Total(session,"ShadowWrites")==transitions&&transitions==(long)Get(e,"ShadowLodWrites"),"one actual linked detail/shadow membership conserves ownership/group/renderer/fanout/native-write events");
            sample(Time.frameCount,3,e,double.NaN);stop(null);ownedCapture=null;
        }
        if(enabled==0)offTrace=trace.ToArray();else Check(offTrace.SequenceEqual(trace),"recorder on/off has identical every-step native flags, queues, proof membership and ownership/write counts");
        Release(e);
    }
    var world=new MeshRenderer[count];var positions=new Vector3[count];var originalBounds=new Bounds[count];
    for(int i=0;i<count;i++){world[i]=Cube("audit "+i);positions[i]=new Vector3(30000+i%32*3,10000,i/32*3);world[i].transform.position=positions[i];originalBounds[i]=world[i].bounds;}
    var body=world[6].gameObject.AddComponent<Rigidbody>();body.isKinematic=true;body.useGravity=false;world[7].gameObject.AddComponent<Animator>();
    string[] arms={"installed-baseline","current-off","current-on"};
    var auditAssemblies=new[]{baseline,current,current};var refresh=new Action<object>[3];var resetFrame=new Action<object,int>[3];var auditMs=new Func<object,double>[3];
    for(int arm=0;arm<3;arm++){var et=auditAssemblies[arm].GetType(auditAssemblies[arm].GetName().Name+".Engine.VisibilityEngine",true);refresh[arm]=(Action<object>)Bind(et.GetMethod("RefreshCoverage",flags),typeof(Action<object>));resetFrame[arm]=IntSetter(et,"_coverageFrame");auditMs[arm]=DoubleGetter(et,"_coverageAuditMs");}
    // Untimed scope controls use actual eligibility/native pending validation, never counter injection.
    {
        var inactive=Cube("scoped inactive");var accepted=Cube("scoped accepted");var e=Engine(current,4,1);
        foreach(var r in new[]{world[6],world[7],inactive,accepted})Register(e,r);
        inactive.gameObject.SetActive(false);var entries=(System.Collections.IList)Get(e,"_entries");
        Check(ReferenceEquals(Get(entries[0],"body"),body)&&ReferenceEquals(Get(entries[1],"animator"),world[7].GetComponent<Animator>())&&!inactive.gameObject.activeInHierarchy,"scoped reasons derive from real Rigidbody/Animator/inactive native fixture objects");
        string[] scopedNames=Enum.GetNames(counterType).Where(n=>n.StartsWith("BackgroundAudit",StringComparison.Ordinal)).ToArray();
        long ExpectedScoped(string name)=>name=="BackgroundAuditEligibilityCoverage"||name=="BackgroundAuditCoverageUnknownDriver"?2:name=="BackgroundAuditEligibilityInactive"||name=="BackgroundAuditEligibilityAccepted"?1:0;
        ownedCapture=start(run+"/audit-scoped-controls.csv",provenance+";scope=real outside eligibility/pending controls then background-only batches;untimed",null);var session=ownedCapture;
        void OutsideEligibility()
        {
            for(int i=0;i<4;i++)Check((bool)Call(e,"EligibleNow",entries[i])==(i==3),"real outside eligibility reflects native object "+i);
        }
        OutsideEligibility();Check(!(bool)Call(e,"ValidatePendingGeometry",0),"real outside pending validation rejects unknown Rigidbody");
        Check(Total(session,"CoverageUnknownDriver")==3&&Total(session,"EligibilityCoverage")==3&&Total(session,"EligibilityInactive")==1&&Total(session,"EligibilityAccepted")==1&&Total(session,"AuditIneligible")==1,"outside native eligibility and pending work advance only ordinary global reasons");
        foreach(string name in scopedNames)Check(Total(session,name)==0,"outside calls excluded before any background audit: "+name);
        for(int batch=1;batch<=2;batch++)
        {
            long deferredBefore=Total(session,"AuditColdDeferred");
            resetFrame[1](e,-1);refresh[1](e);
            Check(!(bool)Get(e,"_invalid")&&(int)Get(e,"CoverageAuditChecks")==4&&(int)Get(e,"CoverageAuditCheapChecks")==3&&(int)Get(e,"CoverageAuditBoundsReads")==1,"real scoped RefreshCoverage visits two unknown drivers, one inactive and one accepted cold renderer");
            Check(Total(session,"AuditVisits")==batch*4&&Total(session,"AuditColdVisits")==batch*4&&Total(session,"AuditActiveProofVisits")==0,"scoped control batches are entirely cold native fixture visits");
            Check(Total(session,"AuditColdDeferred")-deferredBefore==(batch==1?0:2),"only the second background visit defers the two native unknown drivers");
            foreach(string name in scopedNames)Check(Total(session,name)==batch*ExpectedScoped(name)-(name=="BackgroundAuditEligibilityCoverage"||name=="BackgroundAuditCoverageUnknownDriver"?Total(session,"AuditColdDeferred"):0),"background reasons count actual full evaluations, not deferred cheap visits: "+name);
            OutsideEligibility();
            foreach(string name in scopedNames)Check(Total(session,name)==batch*ExpectedScoped(name)-(name=="BackgroundAuditEligibilityCoverage"||name=="BackgroundAuditCoverageUnknownDriver"?Total(session,"AuditColdDeferred"):0),"outside checks after batch do not leak into scoped totals: "+name);
        }
        Check(Total(session,"CoverageUnknownDriver")==9&&Total(session,"EligibilityCoverage")==9&&Total(session,"EligibilityInactive")==5&&Total(session,"EligibilityAccepted")==5,"ordinary reasons retain all actual outside and full background eligibility checks");
        sample(Time.frameCount,3,e,double.NaN);stop(null);ownedCapture=null;Release(e);inactive.gameObject.SetActive(true);
    }
    for(int round=0;round<warmupRounds+sampleRounds;round++)
    {
        string[] reference=null;
        for(int order=0;order<3;order++)
        {
            int arm=(round+order)%3;string label=arms[arm];var a=auditAssemblies[arm];
            for(int i=0;i<count;i++){world[i].enabled=true;world[i].forceRenderingOff=false;world[i].transform.position=positions[i];world[i].ResetBounds();world[i].ResetLocalBounds();}
            var e=Engine(a,count,1);for(int i=0;i<count;i++)Register(e,world[i]);
            var entries=(System.Collections.IList)Get(e,"_entries");var boxes=(Array)Get(e,"_boxes");var versions=new int[count];for(int i=0;i<count;i++)versions[i]=(int)Get(entries[i],"version");
            Check((uint)Get(boxes.GetValue(6),"valid")==0&&(uint)Get(boxes.GetValue(7),"valid")==0,"unknown Rigidbody and Animator are natively ineligible before packet admission");
            var packet=new uint[4+(count+3)/4];packet[4]=1u|1u<<8;
            var consume=(Action<object,uint[],bool>)Bind(e.GetType().GetMethod("ConsumeData",flags),typeof(Action<object,uint[],bool>));consume(e,packet,false);
            Check(world[0].forceRenderingOff&&world[1].forceRenderingOff&&!world[6].forceRenderingOff&&!world[7].forceRenderingOff,"actual packed consumer sets two active proofs and keeps unknown drivers drawn");
            // Clear cold bookkeeping-only reapply before recording. No direct ownership or metric injection.
            var expectedOwned=new bool[count];expectedOwned[0]=expectedOwned[1]=true;var dirty=new bool[count];var expectedValid=Enumerable.Repeat(1u,count).ToArray();expectedValid[6]=expectedValid[7]=0;
            long invalidations=0,restorations=0,expectedCold=0,expectedActive=0,expectedBounds=0,expectedColdBounds=0,expectedActiveBounds=0,expectedIneligible=0,expectedDeferred=0,expectedExternal=0,expectedUnchanged=0,expectedWithin=0,expectedRebuilt=0;var unknownVisits=new int[count];
            object session=null;if(arm==2){ownedCapture=start(run+"/audit-on-"+round+".csv",provenance+";scope=isolated fallback audit;round="+round+";warmup="+(round<warmupRounds),null);session=ownedCapture;}
            double envelopeSum=0,phaseSum=0;int gcSum0=0,gcSum1=0,gcSum2=0;var trace=new List<string>();
            for(int frame=0;frame<frames;frame++)
            {
                if(frame==6){world[0].transform.position+=Vector3.right*10;world[1].transform.position+=Vector3.right*.1f;world[2].enabled=false;var b=world[3].bounds;b.center+=Vector3.up*10;world[3].bounds=b;dirty[0]=dirty[1]=dirty[2]=dirty[3]=true;}
                if(frame==15){world[2].enabled=true;dirty[2]=true;}
                int cheap=0;for(int n=0;n<budget;n++)
                {
                    int index=(frame*budget+n)%count;bool proofActive=expectedOwned[index];if(proofActive)expectedActive++;else expectedCold++;
                    if(index==6||index==7){cheap++;if(arm!=0&&unknownVisits[index]++%4!=0)expectedDeferred++;else expectedIneligible++;continue;}
                    if(index==2&&frame>=6&&frame<15){cheap++;expectedExternal++;if(dirty[index]){dirty[index]=false;versions[index]++;invalidations++;expectedValid[index]=0;}continue;}
                    expectedBounds++;if(proofActive)expectedActiveBounds++;else expectedColdBounds++;
                    if(!dirty[index]){expectedUnchanged++;continue;}dirty[index]=false;
                    if(index==1){expectedWithin++;continue;}
                    expectedRebuilt++;versions[index]++;invalidations++;expectedValid[index]=1;if(proofActive){expectedOwned[index]=false;restorations++;}
                }
                // ONLY bound delegates and clocks/GC counts here. No reflection, CSV, assertion or mutation cost.
                int gc0=GC.CollectionCount(0),gc1=GC.CollectionCount(1),gc2=GC.CollectionCount(2);long started=System.Diagnostics.Stopwatch.GetTimestamp();
                resetFrame[arm](e,-1);refresh[arm](e);
                double elapsed=(System.Diagnostics.Stopwatch.GetTimestamp()-started)*(1000.0/System.Diagnostics.Stopwatch.Frequency);
                gc0=GC.CollectionCount(0)-gc0;gc1=GC.CollectionCount(1)-gc1;gc2=GC.CollectionCount(2)-gc2;
                double phase=auditMs[arm](e);envelopeSum+=elapsed;phaseSum+=phase;gcSum0+=gc0;gcSum1+=gc1;gcSum2+=gc2;
                Check(!(bool)Get(e,"_invalid")&&(int)Get(e,"CoverageAuditChecks")==budget,label+" fixed visit count; nonbinding ceiling must not truncate");
                Check((int)Get(e,"CoverageAuditCheapChecks")==cheap&&(int)Get(e,"CoverageAuditBoundsReads")==budget-cheap,label+" native cheap/bounds visit oracle");
                Check((long)Get(e,"CoverageInvalidations")==invalidations&&(long)Get(e,"CoverageRestorations")==restorations,label+" actual invalidation/restoration outcomes");
                for(int i=0;i<count;i++)Check((int)Get(entries[i],"version")==versions[i]&&(bool)Get(entries[i],"owned")==expectedOwned[i]&&world[i].forceRenderingOff==expectedOwned[i]&&(uint)Get(boxes.GetValue(i),"valid")==expectedValid[i],label+" exact renderer/version/validity oracle at "+frame+"/"+i);
                string state=string.Join(";",invalidations,restorations,Get(e,"_refreshCursor"),Get(e,"StateWrites"),Get(e,"HideTransitions"),Get(e,"RestoreTransitions"),string.Join("",Enumerable.Range(0,8).Select(i=>world[i].forceRenderingOff?"1":"0")));trace.Add(state);
                auditFrames.AppendLine(string.Join(",",round,round<warmupRounds?1:0,order,label,frame,N(elapsed),N(phase),budget,cheap,budget-cheap,invalidations,restorations,gc0,gc1,gc2,state));
            }
            Check(invalidations==4&&restorations==1&&world[1].forceRenderingOff,"out-of-proof move/custom bounds/disable/re-enable rebuild; within-proof move retains native ownership");
            if(session!=null)
            {
                Check(Total(session,"AuditVisits")==frames*budget&&Total(session,"AuditColdVisits")==expectedCold&&Total(session,"AuditActiveProofVisits")==expectedActive&&expectedCold+expectedActive==frames*budget,"fallback cold/active partition derives from actual before-visit ownership");
                Check(Total(session,"AuditBoundsRead")==expectedBounds&&Total(session,"AuditColdBoundsRead")==expectedColdBounds&&Total(session,"AuditActiveProofBoundsRead")==expectedActiveBounds&&expectedBounds==expectedColdBounds+expectedActiveBounds&&Total(session,"BoundsReads")==expectedBounds,"eligible native bounds reads conserve cold/active reason split");
                Check(Total(session,"AuditColdDeferred")==expectedDeferred&&Total(session,"AuditIneligible")==expectedIneligible&&Total(session,"CoverageUnknownDriver")==expectedIneligible&&Total(session,"AuditExternalDisabled")==expectedExternal&&Total(session,"AuditIneligibleOrDisabled")==expectedIneligible+expectedExternal,"Rigidbody/Animator full ineligible evaluations exclude deferred expensive refreshes but preserve cheap visits");
                Check(Total(session,"BackgroundAuditCoverageUnknownDriver")==expectedIneligible&&Total(session,"BackgroundAuditEligibilityCoverage")==expectedIneligible&&Total(session,"BackgroundAuditEligibilityAccepted")==frames*budget-expectedIneligible-expectedDeferred+expectedRebuilt,"background-scoped reasons include actual full eligibility checks and real MakeBox rebuild rechecks only");
                Check(expectedRebuilt>0&&Total(session,"BackgroundAuditEligibilityAccepted")+Total(session,"BackgroundAuditEligibilityCoverage")==Total(session,"AuditVisits")-expectedDeferred+expectedRebuilt,"deferred visits have liveness/parent checks without full eligibility reason occurrences");
                foreach(string name in new[]{"BackgroundAuditEligibilityRetired","BackgroundAuditEligibilityMissingRenderer","BackgroundAuditEligibilityProxy","BackgroundAuditEligibilitySky","BackgroundAuditEligibilityInactive","BackgroundAuditEligibilityLayer","BackgroundAuditEligibilityPolicy","BackgroundAuditCoveragePlayer","BackgroundAuditCoverageNativeGlass","BackgroundAuditCoverageWindow","BackgroundAuditCoverageLoot","BackgroundAuditCoverageMovable"})Check(Total(session,name)==0,"isolated audit cannot invent absent native reasons: "+name);
                Check(Total(session,"AuditUnchanged")==expectedUnchanged&&Total(session,"AuditWithinProof")==expectedWithin&&Total(session,"AuditRebuilt")==expectedRebuilt&&expectedBounds==expectedUnchanged+expectedWithin+expectedRebuilt,"native bounds-read outcome algebra matches deterministic mutations");
                Check(Total(session,"AuditAlreadyChecked")==0&&Total(session,"AuditBudgetExhausted")==0&&Total(session,"AuditCalls")==frames&&Total(session,"CoverageCalls")==frames,"isolated audit has one actual phase per fixed-count call without pending-geometry contamination");
                sample(Time.frameCount,3,e,double.NaN);stop(null);ownedCapture=null;
            }
            if(reference==null)reference=trace.ToArray();else Check(reference.SequenceEqual(trace),"installed/current-off/current-on identical actual culling outcome trace round "+round);
            auditSamples.AppendLine(string.Join(",",round,round<warmupRounds?1:0,order,label,N(envelopeSum),N(phaseSum),gcSum0,gcSum1,gcSum2));
            if(round>=warmupRounds)measurements[label].Add(new[]{envelopeSum,phaseSum,(double)gcSum0,(double)gcSum1,(double)gcSum2});
            Release(e);
        }
    }
    var summary=new System.Text.StringBuilder("arm,samples,envelopeMeanMs,envelopeP50Ms,envelopeP95Ms,auditPhaseMeanMs,auditPhaseP50Ms,auditPhaseP95Ms,gc0,gc1,gc2\n");var summaries=new List<string>();
    foreach(string arm in arms)
    {
        var values=measurements[arm];var envelope=values.Select(v=>v[0]).OrderBy(v=>v).ToArray();var phase=values.Select(v=>v[1]).OrderBy(v=>v).ToArray();int p50=(int)Math.Ceiling(values.Count*.5)-1,p95=(int)Math.Ceiling(values.Count*.95)-1;
        summary.AppendLine(string.Join(",",arm,values.Count,N(envelope.Average()),N(envelope[p50]),N(envelope[p95]),N(phase.Average()),N(phase[p50]),N(phase[p95]),values.Sum(v=>v[2]),values.Sum(v=>v[3]),values.Sum(v=>v[4])));summaries.Add(arm+" auditBatchEnvelopeMeanMs="+N(envelope.Average()));
    }
    Check(Hash(System.IO.File.ReadAllBytes(dll))==Hash(currentImage)&&Hash(System.IO.File.ReadAllBytes(installed))==Hash(baselineImage),"image files unchanged throughout fixture");
    System.IO.File.WriteAllText(run+"/core-events.csv",coreEvents.ToString());System.IO.File.WriteAllText(run+"/audit-frames.csv",auditFrames.ToString());System.IO.File.WriteAllText(run+"/audit-samples.csv",auditSamples.ToString());System.IO.File.WriteAllText(run+"/audit-summary.csv",summary.ToString());
    string result="RUNTIME_METRICS_ENGINE_PASS checks="+checks+"; classification=non-live; actual packed confirmation/queued cancellation/native hide/visible restore/desired Pump requeue/shadow fanout and audit reason/outcome algebra; same-world installed/current-off/current-on outcome equivalence; "+string.Join("; ",summaries)+"; artifacts="+run+"; scope=isolated paused-Editor CPU audit only; no live/frame/GPU savings or zero-allocation claim";
    System.IO.File.WriteAllText(run+"/result.txt",result);return result;
}
catch(Exception ex)
{
    System.IO.File.WriteAllText(run+"/failure.txt",ex.ToString());System.IO.File.WriteAllText(run+"/core-events.csv",coreEvents.ToString());System.IO.File.WriteAllText(run+"/audit-frames.csv",auditFrames.ToString());System.IO.File.WriteAllText(run+"/audit-samples.csv",auditSamples.ToString());throw;
}
finally
{
    try{foreach(var e in engines)try{Call(e,"RestoreAll");}catch{}}
    finally
    {
        try{if(ownedCapture!=null&&ReferenceEquals(active.GetValue(null),ownedCapture))stop(null);}
        finally
        {
            try{if(ownedCapture!=null)((IDisposable)ownedCapture).Dispose();}
            finally
            {
                try{for(int i=0;i<renderers.Count;i++)if(renderers[i]!=null){renderers[i].enabled=savedEnabled[i];renderers[i].forceRenderingOff=savedForced[i];renderers[i].shadowCastingMode=savedShadows[i];}}
                finally
                {
                    try{foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);}
                    finally{System.Threading.Thread.CurrentThread.CurrentCulture=oldCulture;System.Threading.Thread.CurrentThread.CurrentUICulture=oldUi;EditorApplication.isPaused=oldPause;}
                }
            }
        }
    }
}
