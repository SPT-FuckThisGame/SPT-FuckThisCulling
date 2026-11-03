// Unity bridge method body. Evaluate the entire file with the normal C# execution bridge.
// No GameObjects, rendering, GPU dispatch, scene stepping or game singletons.
// Build Release first. Each invocation creates a unique artifact directory; nothing historical is replaced.
const string root="@@REPO@@";
@@FIXTURE_KIT@@
const BindingFlags instance=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
string dll="@@BIN@@/FuckThisCulling.dll";
string recorderSource=root+"/src/FuckThisCulling/Diagnostics/RuntimeMetrics.cs";
int checks=0;
void Check(bool value,string reason){checks++;if(!value)throw new Exception("Runtime metrics fixture: "+reason);}
bool Near(double left,double right)=>Math.Abs(left-right)<1e-8;
string Hash(byte[] bytes){using(var sha=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
Check(System.IO.File.Exists(dll),"Release DLL exists");
Check(System.IO.File.GetLastWriteTimeUtc(dll)>=System.IO.File.GetLastWriteTimeUtc(recorderSource),"Release DLL is not older than recorder source; rebuild before fixture");
var newerSources=System.IO.Directory.EnumerateFiles(root+"/src/FuckThisCulling","*.cs",System.IO.SearchOption.AllDirectories).Where(p=>!p.Replace((char)92,(char)47).Contains("/obj/")&&!p.Replace((char)92,(char)47).Contains("/bin/")).Concat(System.IO.Directory.EnumerateFiles(root,"*.cs",System.IO.SearchOption.TopDirectoryOnly)).Where(p=>System.IO.File.GetLastWriteTimeUtc(p)>System.IO.File.GetLastWriteTimeUtc(dll)).ToArray();
Check(newerSources.Length==0,"Release DLL is current against project C# sources: "+string.Join(";",newerSources));
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
byte[] image=System.IO.File.ReadAllBytes(dll);string dllHash=Hash(image);
var assembly=Assembly.Load(image);
var debugAttribute=assembly.GetCustomAttributes(typeof(System.Diagnostics.DebuggableAttribute),false).Cast<System.Diagnostics.DebuggableAttribute>().FirstOrDefault();
Check(debugAttribute==null||!debugAttribute.IsJITOptimizerDisabled,"verified Release image is not a JIT-optimization-disabled debug build");
var measurement=assembly.GetType("FuckThisCulling.Diagnostics.RuntimeMeasurement",true);
var metrics=assembly.GetType("FuckThisCulling.Diagnostics.RuntimeMetrics",true);
var engineType=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
var counterType=metrics.GetNestedType("Counter",BindingFlags.Public|BindingFlags.NonPublic);
Check(counterType!=null,"recorder counter contract exists");
var active=measurement.GetProperty("Active",statics);
Check(active!=null&&active.GetValue(null)==null,"do not disturb another active capture");
// Compile reflection adapters once. All timeline operations below call the actual
// recorder through bound delegates, not repeated MethodInfo.Invoke or a model recorder.
Delegate Bind(MethodInfo method,Type delegateType)
{
    Check(method!=null,"required recorder method exists for "+delegateType);
    var signature=delegateType.GetMethod("Invoke");
    var args=signature.GetParameters().Select((p,i)=>System.Linq.Expressions.Expression.Parameter(p.ParameterType,"p"+i)).ToArray();
    var parameters=method.GetParameters();int offset=method.IsStatic?0:1;
    Check(args.Length==parameters.Length+offset,"delegate arity matches "+method.Name);
    var converted=parameters.Select((p,i)=>System.Linq.Expressions.Expression.Convert(args[i+offset],p.ParameterType)).ToArray();
    System.Linq.Expressions.Expression call=System.Linq.Expressions.Expression.Call(method.IsStatic?null:System.Linq.Expressions.Expression.Convert(args[0],method.DeclaringType),method,converted);
    if(signature.ReturnType!=typeof(void))call=System.Linq.Expressions.Expression.Convert(call,signature.ReturnType);
    return System.Linq.Expressions.Expression.Lambda(delegateType,call,args).Compile();
}
var start=(Func<string,string,object,object>)Bind(measurement.GetMethod("Start",statics),typeof(Func<string,string,object,object>));
var sample=(Func<int,int,object,double,int>)Bind(measurement.GetMethod("Sample",statics),typeof(Func<int,int,object,double,int>));
var stop=(Func<object,string>)Bind(measurement.GetMethod("Stop",statics),typeof(Func<object,string>));
var add=(Action<object,int,long>)Bind(metrics.GetMethod("Add",instance),typeof(Action<object,int,long>));
var duration=(Action<object,int,double>)Bind(metrics.GetMethod("Duration",instance),typeof(Action<object,int,double>));
var callback=(Func<object,bool>)Bind(metrics.GetMethod("CallbackThread",instance),typeof(Func<object,bool>));
var csvRow=(Func<object,int,string>)Bind(metrics.GetMethod("CsvRow",instance),typeof(Func<object,int,string>));
var count=(Func<object,int>)Bind(metrics.GetProperty("Count",instance).GetGetMethod(true),typeof(Func<object,int>));
var header=(Func<string>)Bind(metrics.GetProperty("CsvHeader",statics).GetGetMethod(true),typeof(Func<string>));
var renderType=assembly.GetType("FuckThisCulling.Diagnostics.RenderRecorders",true);
var renderSample=(Action<object,int>)Bind(renderType.GetMethod("Sample",instance),typeof(Action<object,int>));
var renderHeader=(Action<object,System.IO.TextWriter>)Bind(renderType.GetMethod("WriteHeader",instance),typeof(Action<object,System.IO.TextWriter>));
var renderRow=(Action<object,System.IO.TextWriter,int>)Bind(renderType.GetMethod("WriteRow",instance),typeof(Action<object,System.IO.TextWriter,int>));
var renderDispose=(Action<object>)Bind(renderType.GetMethod("Dispose",instance),typeof(Action<object>));
var renderWait=(Func<object,string>)Bind(renderType.GetProperty("WaitForPresentMarker",instance).GetGetMethod(true),typeof(Func<object,string>));
var renderConvert=(Func<bool,int,long,bool,double>)Bind(renderType.GetMethod("ConvertRawValue",statics),typeof(Func<bool,int,long,bool,double>));
string[] columns=header().Split(',');
Check(columns.Distinct(StringComparer.OrdinalIgnoreCase).Count()==columns.Length,"unambiguous header");
var indices=columns.Select((name,i)=>new{name,i}).ToDictionary(x=>x.name,x=>x.i);
int Counter(string name)=>Convert.ToInt32(Enum.Parse(counterType,name));
foreach(string name in Enum.GetNames(counterType).Where(n=>n!="Count"))Check(indices.ContainsKey("delta"+name),"every counter has an aligned CSV column: "+name);
string[] Row(object session,int row)
{
    var cells=csvRow(session,row).Split(',');Check(cells.Length==columns.Length,"CSV row/header alignment");
    foreach(string cell in cells){double parsed;Check(double.TryParse(cell,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out parsed),"invariant numeric CSV cell "+cell);}
    return cells;
}
double Value(string[] cells,string name)=>double.Parse(cells[indices[name]],System.Globalization.CultureInfo.InvariantCulture);
double Core(string[] cells)=>new[]{"PrepareMs","ConsumeMs","CallbackMs","OtherCameraMs"}.Sum(n=>Value(cells,"delta"+n));
void Idle(string[] cells,string reason)
{
    foreach(string name in columns.Where(n=>n.StartsWith("delta",StringComparison.Ordinal)))Check(Value(cells,name)==0,reason+": no retained "+name);
    Check(Value(cells,"callbackThreadId")==-1,reason+": no stale callback thread");
}
string run="@@OUT@@/cpu-runtime-followup-20261027/recorder-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff",System.Globalization.CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N");
System.IO.Directory.CreateDirectory(run);
var savedCulture=System.Threading.Thread.CurrentThread.CurrentCulture;
var savedUiCulture=System.Threading.Thread.CurrentThread.CurrentUICulture;
object owned=null;
string provenance="classification=non-live; fixture=RuntimeMetricsRecorderFixture; modeled CPU recorder timeline only; no engine/GPU/gameplay path claim; dll.sha256="+dllHash+"; mvid="+assembly.ManifestModule.ModuleVersionId+"; source.sha256="+Hash(System.IO.File.ReadAllBytes(recorderSource));
try
{
    System.Threading.Thread.CurrentThread.CurrentCulture=new System.Globalization.CultureInfo("fr-FR");
    System.Threading.Thread.CurrentThread.CurrentUICulture=new System.Globalization.CultureInfo("fr-FR");
    // Never start native render probes in this CPU-only fixture. Default/disposed
    // recorders exercise actual unavailable sampling/export, without source-text checks.
    var render=Activator.CreateInstance(renderType,true);
    try
    {
        Check(renderWait(render)=="unavailable","no invented wait-for-present marker before discovery");
        using(var writer=new System.IO.StringWriter())
        {
            renderHeader(render,writer);
            Check(writer.ToString()==",setPassCalls,triangles,vertices,cameraRenderMs,waitForPresentMs","render recorder column order and leading delimiter");
        }
        foreach(int row in new[]{0,71999})
        {
            renderSample(render,row);
            using(var writer=new System.IO.StringWriter())
            {
                renderRow(render,writer,row);
                Check(writer.ToString()==",-1,-1,-1,-1,-1","unavailable render probes stay -1 at fixed-storage row "+row);
            }
        }
        foreach(bool nanoseconds in new[]{false,true})
        {
            Check(renderConvert(false,1,2500000,nanoseconds)==-1,"invalid render probe is unavailable");
            Check(renderConvert(true,0,2500000,nanoseconds)==-1,"empty render probe is unavailable");
            Check(renderConvert(true,-1,2500000,nanoseconds)==-1,"nonpositive sample count is unavailable");
            Check(renderConvert(true,1,-1,nanoseconds)==-1,"negative unavailable sentinel is not rescaled");
            Check(renderConvert(true,1,0,nanoseconds)==0,"real sampled zero is preserved");
        }
        Check(renderConvert(true,1,4294967297L,false)==4294967297d,"render counts are not narrowed or time-scaled");
        Check(Near(renderConvert(true,3,1234567,true),1.234567),"summed nanoseconds convert to milliseconds without averaging sample count");
        renderDispose(render);renderDispose(render);renderSample(render,1);
        using(var writer=new System.IO.StringWriter())
        {
            renderRow(render,writer,1);
            Check(writer.ToString()==",-1,-1,-1,-1,-1","disposed render probes stay unavailable and disposal is repeatable");
        }
        Check(renderWait(render)=="unavailable","unavailable metadata remains explicit after disposal");
    }
    finally{renderDispose(render);}
    // Bare owner tokens for the recorder's engine-attach path; attaching snapshots the audit budget (from the settings) and the audit lanes' policy and counts (from the core).
    var auditSettings=KitSettings(assembly);
    var engineA=KitEmpty(engineType);KitSet(engineA,"_settings",auditSettings);KitAttachCore(engineA,assembly,auditSettings);
    var engineB=KitEmpty(engineType);KitSet(engineB,"_settings",auditSettings);KitAttachCore(engineB,assembly,auditSettings);
    string first=run+"/timeline.csv";
    owned=start(first,provenance,null);var session=owned;
    Check(count(session)==0,"new session has no implicit baseline sample");
    void Work(string name,double ms,long calls=1){duration(session,Counter(name+"Ms"),ms);add(session,Counter(name+"Calls"),calls);}
    void Callbacks(params double[] spans)
    {
        foreach(double ms in spans){Check(callback(session),"main-thread callback accepted");Work("Callback",ms);Work("Copy",ms/2);add(session,Counter("CopyBytes"),64);}
    }
    // Work before the very first sample must not be swallowed as a baseline.
    Work("Prepare",1.25);Work("Consume",2.5);Callbacks(.25,.75);
    Check(sample(100,0,engineA,.25)==0,"initial sample index");
    var initial=Row(session,0);
    Check(Near(Core(initial),4.75)&&Value(initial,"deltaCallbackCalls")==2,"initial interval includes complete pre-sample work, with nested Copy excluded from envelope");
    Check(Value(initial,"captureSeconds")==.25&&Value(initial,"engineEpoch")==1,"explicit timestamp and initial epoch");
    Check(sample(101,0,engineA,.5)==1,"idle sample index");Idle(Row(session,1),"idle after initial work");
    Work("Prepare",.5);Work("Consume",1);Callbacks(.2,.2,.2);Work("OtherCamera",.4);
    add(session,Counter("AuditVisits"),10);add(session,Counter("AuditColdVisits"),6);add(session,Counter("AuditActiveProofVisits"),4);
    Check(sample(102,0,engineA,.75)==2,"burst sample index");
    var burst=Row(session,2);
    Check(Near(Core(burst),2.5)&&Value(burst,"deltaCallbackCalls")==3&&Value(burst,"deltaCopyBytes")==192,"burst sums every callback and nested byte traffic exactly once");
    Check(Value(burst,"deltaAuditVisits")==Value(burst,"deltaAuditColdVisits")+Value(burst,"deltaAuditActiveProofVisits"),"modeled audit partition conserved over a multi-event interval");
    Check(sample(103,1,engineA,1)==3,"mode transition sample");Idle(Row(session,3),"mode transition without work");
    Work("Prepare",.75);Check(sample(104,1,engineB,1.25)==4,"engine replacement sample");
    Check(sample(105,1,null,1.5)==5,"engine removal sample");Idle(Row(session,5),"engine removal without work");
    Check(sample(106,1,null,1.75)==6,"same null engine sample");Idle(Row(session,6),"idle null engine");
    int[] epochs={1,1,1,2,3,4,4};double sampledCore=0;long sampledCallbacks=0;
    for(int i=0;i<epochs.Length;i++)
    {
        var cells=Row(session,i);Check(Value(cells,"engineEpoch")==epochs[i],"epoch tracks mode and reference identity, row "+i);
        Check(Near(Value(cells,"captureSeconds"),(i+1)*.25),"strict timeline timestamp, row "+i);
        Check(Value(cells,"metricFrame")==100+i&&Value(cells,"metricMode")== (i<3?0:1),"frame/mode metadata alignment");
        Check(Value(cells,"aggregationValid")==1,"main-thread timeline valid");
        Check(Value(cells,"threadAllocatedBytes")==-1&&Value(cells,"rawPacketLaneChanges")==-1,"unsupported observations stay unavailable rather than zero");
        foreach(string name in new[]{"profilerMainMs","profilerRenderMs","profilerGcMs"}){double v=Value(cells,name);Check(double.IsNaN(v)||v>=0,"profiler absence is NaN or a real nonnegative sample");}
        sampledCore+=Core(cells);sampledCallbacks+=(long)Value(cells,"deltaCallbackCalls");
    }
    Check(Near(sampledCore,8)&&sampledCallbacks==5,"full timeline conservation across initial, idle, burst and epoch boundaries");
    // Preserve unsampled tail separately. It must never be smeared into prior rows.
    Callbacks(.33);Check(stop(null)==first,"stop returns exact output path");owned=null;
    Check(active.GetValue(null)==null&&sample(999,0,null,2)==-1,"stop detaches session; no active sample succeeds");
    Check(count(session)==7&&Near(Core(Row(session,6)),0),"stopping does not retain tail timing in idle row");
    var exported=System.IO.File.ReadAllLines(first);
    Check(exported.Length==8&&exported[0]==header(),"export includes exactly one header and every sampled row");
    for(int i=0;i<7;i++)Check(exported[i+1]==csvRow(session,i),"delayed export matches sampled interval "+i);
    var totals=System.IO.File.ReadAllLines(first+".totals.csv").Skip(1).Select(s=>s.Split(',')).ToDictionary(c=>c[0]);
    double Total(string name,int index)=>double.Parse(totals[name][index],System.Globalization.CultureInfo.InvariantCulture);
    Check(Near(Total("CallbackMs",2),1.93)&&Near(Total("CallbackMs",3),1.6)&&Near(Total("CallbackMs",4),.33),"sampled plus unsampled duration conservation");
    Check(Total("CallbackCalls",2)==6&&Total("CallbackCalls",3)==5&&Total("CallbackCalls",4)==1,"sampled plus unsampled callback count conservation");
    Check(System.IO.File.ReadAllText(first+".provenance.txt").Contains("classification=non-live"),"caller non-live provenance preserved");
    Check(System.IO.File.ReadAllLines(first+".cameras.csv").Length==1,"no synthetic camera events or GameObjects");
    // A fresh recorder must not borrow old epoch, timing, thread or unsampled tail.
    string second=run+"/restart.csv";owned=start(second,provenance,null);var restarted=owned;
    Check(sample(1,7,engineA,.125)==0,"restart sample index resets");var restartRow=Row(restarted,0);Idle(restartRow,"restart isolation");
    Check(Value(restartRow,"engineEpoch")==1&&Value(restartRow,"aggregationValid")==1,"restart has fresh epoch and validity");
    Check(stop(null)==second,"restart stop path");owned=null;
    // Off-main-thread callbacks poison the entire capture, including already sampled rows.
    string third=run+"/thread-invalid.csv";owned=start(third,provenance+"; expected-invalid-thread-capture=true",null);var invalid=owned;
    Check(sample(10,0,null,.1)==0,"pre-mismatch sample");
    bool accepted=true;Exception workerError=null;
    var worker=new System.Threading.Thread(()=>{try{accepted=callback(invalid);}catch(Exception ex){workerError=ex;}});
    worker.Start();worker.Join();Check(workerError==null&&!accepted,"foreign-thread callback rejected and recorded");
    Check(sample(11,0,null,.2)==1,"mismatch interval sample");Check(sample(12,0,null,.3)==2,"post-mismatch idle sample");
    Check(stop(null)==third,"invalid capture still exports evidence");owned=null;
    for(int i=0;i<3;i++)Check(Value(Row(invalid,i),"aggregationValid")==0,"entire capture invalidated, including earlier rows");
    var mismatch=Row(invalid,1);Check(Value(mismatch,"deltaThreadMismatch")==1&&Value(mismatch,"callbackThreadId")!=Value(mismatch,"captureMainThreadId"),"thread mismatch explicitly identified in its interval");
    Idle(Row(invalid,2),"idle after thread mismatch");
    string fourth=run+"/after-thread-restart.csv";var clock=System.Diagnostics.Stopwatch.StartNew();
    owned=start(fourth,provenance,null);var healthy=owned;
    Check(sample(1,0,null,double.NaN)==0,"automatic-clock restart sample");var healthyRow=Row(healthy,0);
    Idle(healthyRow,"restart after invalid capture");
    double automaticSeconds=Value(healthyRow,"captureSeconds");
    Check(!double.IsNaN(automaticSeconds)&&automaticSeconds>=0&&automaticSeconds<=clock.Elapsed.TotalSeconds,"default timestamp uses real elapsed capture time");
    Check(Value(healthyRow,"aggregationValid")==1&&Value(healthyRow,"engineEpoch")==1,"invalid thread state cannot contaminate a fresh session");
    Check(stop(null)==fourth,"healthy restart stop path");owned=null;
    Check(Hash(System.IO.File.ReadAllBytes(dll))==dllHash,"Release DLL did not change during fixture");
    string result="RUNTIME_METRICS_RECORDER_PASS checks="+checks+"; classification=non-live; modeled recorder timeline only; initial/idle/burst conservation, epoch identity/mode, invariant CSV, unsampled tail, restart isolation, unavailable values, render-probe unavailable fixed storage and raw-unit conversion, capture-wide thread invalidation; dll.sha256="+dllHash+"; mvid="+assembly.ManifestModule.ModuleVersionId+"; artifacts="+run+". No engine-path, GPU, live-gameplay, FPS or improvement claim.";
    System.IO.File.WriteAllText(run+"/result.txt",result);return result;
}
finally
{
    // Never leave an active recorder/profiler behind, even when a Check or export throws.
    try{if(owned!=null&&ReferenceEquals(active.GetValue(null),owned))stop(null);}
    finally
    {
        try{if(owned!=null)((IDisposable)owned).Dispose();}
        finally
        {
            System.Threading.Thread.CurrentThread.CurrentCulture=savedCulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture=savedUiCulture;
        }
    }
}
