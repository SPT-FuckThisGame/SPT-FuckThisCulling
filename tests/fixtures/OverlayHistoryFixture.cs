// Fixed-clock history/panel tests; no game singletons, renderers or Hi-Z queries.
const string root="@@REPO@@";
@@FIXTURE_KIT@@
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var historyType=a.GetType("FuckThisCulling.Overlay.OverlayHistory",true);var inputType=historyType.GetNestedType("Input",flags);var panelType=a.GetType("FuckThisCulling.Overlay.OverlayPanel",true);
var history=Activator.CreateInstance(historyType,true);object input=Activator.CreateInstance(inputType);
void Put(string n,object v){var field=inputType.GetField(n,flags);field.SetValue(input,Convert.ChangeType(v,field.FieldType));}
object Call(string n,params object[] args)=>historyType.GetMethod(n,flags).Invoke(history,args);
double Value(object o,string n)=>Convert.ToDouble(o.GetType().GetField(n,flags).GetValue(o));
bool Bool(object o,string n)=>(bool)o.GetType().GetField(n,flags).GetValue(o);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Overlay fixture: "+why);}
bool Near(double a0,double b)=>Math.Abs(a0-b)<1e-7;
Put("Active",true);Put("GpuEnabled",true);Put("HasResult",true);Put("Age",2);Put("Eligible",100);Put("Hidden",50);
Put("Prepare",100);Put("Consume",200);Put("Callback",300);Put("Hides",10000);Put("Reveals",9000);Put("Writes",20000);
Call("Observe",0.0,1000.0,input);Check(Value(Call("Summarize",0.0,30.0),"Frames")==0,"initial snapshot is baseline, never a setup spike");
Put("Prepare",100.1);Put("Consume",200.2);Put("Callback",300.05);Put("Hides",10002);Put("Reveals",9001);Put("Writes",20003);
Call("Observe",.1,10.0,input);Call("Observe",.26,12.0,input);var sum=Call("Summarize",.26,30.0);
Check(Near(Value(sum,"CpuMs"),.35)&&Near(Value(sum,"CpuPeak"),.35),"CPU combines unique measured deltas once");
Check(Near(Value(sum,"FrameMs"),10)&&Value(sum,"Frames")==1,"frame interval samples exclude baseline");
Check(Near(Value(sum,"FramePeak"),10),"peak retains an individual frame rather than a bucket average");
Check(Near(Value(sum,"Hides"),8)&&Near(Value(sum,"Reveals"),4)&&Near(Value(sum,"Writes"),12),"activity rates use elapsed bucket seconds");
Put("Hidden",75);Call("Observe",.3,12.0,input);Put("Hidden",25);Call("Observe",.4,12.0,input);Call("Observe",.51,10.0,input);
sum=Call("Summarize",.51,30.0);Check(Near(Value(sum,"CpuMs"),.35/4),"unchanged cumulative timings are not repeated as new work");
var b=Call("Get",1);Check(Near(Value(b,"HiddenPercent")/Value(b,"Frames"),50),"coverage bins average samples rather than last-value aliasing");
Put("Gpu",.3);Put("GpuSamples",6);Put("Accepted",8);Put("Held",2);Put("Submitted",9);Put("Busy",1);Put("Errors",1);Call("Observe",.6,10.0,input);Call("Observe",.76,10.0,input);
sum=Call("Summarize",.76,30.0);Check(Near(Value(sum,"GpuPerQuery"),.05)&&Value(sum,"GpuSamples")==6,"GPU cost uses completed timestamp samples, not repeated snapshots");
Check(Near(Value(sum,"HeldPercent"),20)&&Near(Value(sum,"BusyPercent"),10)&&Value(sum,"Errors")==1,"pose holds and busy drops have separate correct denominators");
Check(Bool(sum,"HasAge")&&Near(Value(sum,"Age"),2),"age requires an actual retained result");
Put("Prepare",0);Put("Consume",0);Put("Callback",0);Put("Hides",0);Put("Reveals",0);Put("Writes",0);Put("Gpu",double.NaN);Put("GpuSamples",0);Call("Observe",.8,10.0,input);Call("Observe",1.01,10.0,input);
Check(double.IsFinite(Value(Call("Summarize",1.01,30.0),"CpuMs")),"counter reset and unavailable GPU never poison CPU history");
Call("Reset");Put("GpuEnabled",false);Put("HasResult",false);Put("Errors",0);
Call("Observe",2.0,10.0,input);Call("Observe",2.1,10.0,input);Call("Observe",2.26,10.0,input);sum=Call("Summarize",2.26,30.0);
Check(double.IsNaN(Value(sum,"GpuPerQuery"))&&!Bool(sum,"GpuEnabled")&&!Bool(sum,"HasAge"),"unavailable GPU/result is not a healthy numeric zero");
Call("Reset");Put("Gpu",0);Put("Writes",0);Put("Prepare",0);Call("Observe",0.0,10.0,input);
for(int i=1;i<=320;i++){Put("Prepare",i*.1);Put("Writes",i);Call("Observe",i*.125,10.0,input);}
sum=Call("Summarize",40.0,30.0);
Check((int)historyType.GetProperty("Count",flags).GetValue(history)==120,"history has exactly 120 fixed quarter-second bins");
Check(Near(Value(sum,"Duration"),30)&&Near(Value(sum,"Writes"),8),"rolling expiry retains 30 seconds with correct rates");
Check(Near(Value(sum,"CpuMs"),.1),"rolling mean remains per frame, not per UI refresh");
Call("Observe",80.0,40000.0,input);Check((int)historyType.GetProperty("Count",flags).GetValue(history)==0,"long gap resets without invented activity");
Call("Observe",79.0,10.0,input);Check((int)historyType.GetProperty("Count",flags).GetValue(history)==0,"backward clock resets safely");

// One large old workload and unequal recent frame counts exercise the real
// 5-second consumer independently of retained 30-second graph bins.
Call("Reset");input=Activator.CreateInstance(inputType);
Put("Active",true);Put("GpuEnabled",true);Put("HasResult",true);Put("Eligible",100);Put("Hidden",50);
Call("Observe",0.0,0.0,input);
double prepare=0,gpu=0;long writes=0,hides=0,reveals=0,gpuSamples=0,accepted=0,held=0,submitted=0,busy=0,errors=0;
void Sample(double time,double frameMs,double cpuMs,long changeWrites,long changeHides,long changeReveals,double gpuMs,long queries,long accept,long hold,long submit,long busyDrops,long faults,int age)
{
    prepare+=cpuMs;writes+=changeWrites;hides+=changeHides;reveals+=changeReveals;gpu+=gpuMs;gpuSamples+=queries;
    accepted+=accept;held+=hold;submitted+=submit;busy+=busyDrops;errors+=faults;
    Put("Prepare",prepare);Put("Writes",writes);Put("Hides",hides);Put("Reveals",reveals);Put("Gpu",gpu);Put("GpuSamples",gpuSamples);
    Put("Accepted",accepted);Put("Held",held);Put("Submitted",submitted);Put("Busy",busy);Put("Errors",errors);Put("Age",age);
    Call("Observe",time,frameMs,input);
}
for(int i=1;i<=120;i++)
{
    bool old=i<=100;
    Sample((i-.5)*.25,old?1000:10,old?10:.25,old?100:2,old?80:1,old?20:1,old?20:.1,old?2:1,old?1:3,old?9:1,old?1:4,old?9:1,old?1:0,old?20:2);
    if(i>101)Sample((i-.25)*.25,20,.75,4,2,2,.9,3,1,1,1,0,0,2);
}
// This frame closes the final bin, but its deliberately huge work belongs to
// the open bucket and must not leak into either summary.
Sample(30.0,9000,9000,9000,9000,9000,9000,9000,9000,9000,9000,9000,9000,9000);
var recent=Call("Summarize",30.0,5.0);var retained=Call("Summarize",30.0,30.0);
Check(Near(Value(recent,"Duration"),5)&&Value(recent,"Frames")==39,"5-second statistics include exactly complete recent bins, excluding the open bucket");
Check(Near(Value(recent,"FrameMs"),580.0/39)&&Near(Value(recent,"CpuMs"),19.25/39),"recent means weight actual frames, not equally weighted bucket means");
Check(Near(Value(recent,"FramePeak"),20)&&Near(Value(recent,"CpuPeak"),.75),"old and current-bucket spikes do not pollute recent peaks");
Check(Near(Value(recent,"Writes"),116.0/5)&&Near(Value(recent,"Hides"),58.0/5)&&Near(Value(recent,"Reveals"),58.0/5),"recent rates divide selected counter deltas by actual complete-bin duration");
Check(Value(recent,"GpuSamples")==77&&Near(Value(recent,"GpuPerQuery"),19.1/77),"recent GPU timing divides milliseconds by queries, not frames or bins");
Check(Near(Value(recent,"HeldPercent"),3900.0/118)&&Near(Value(recent,"BusyPercent"),2000.0/119),"recent health ratios retain independent accepted/held and submitted/busy denominators");
Check(Value(recent,"Errors")==0&&Bool(recent,"HasAge")&&Near(Value(recent,"Age"),2),"old errors and query age expire from recent health");
Check(Near(Value(retained,"Duration"),30)&&Value(retained,"Frames")==139&&Near(Value(retained,"FramePeak"),1000)&&Near(Value(retained,"CpuPeak"),10),"30-second summary still retains old spikes and excludes the open bucket");
Check((int)historyType.GetProperty("Count",flags).GetValue(history)==120&&Near(Value(Call("Get",0),"FramePeak"),1000),"5-second summaries do not trim or mutate the graph ring");

var partial=Call("Summarize",30.125,5.0);
Check(Near(Value(partial,"Duration"),4.75)&&Value(partial,"Frames")==38,"cutoff through a bucket excludes that entire older partial bucket");
Check(Near(Value(partial,"FrameMs"),15)&&Near(Value(partial,"CpuMs"),.5)&&Near(Value(partial,"Writes"),24),"partial-cutoff rates use 4.75 selected seconds, not a clamped 5-second denominator");
var exact=Call("Summarize",30.25,5.0);
Check(Value(exact,"Frames")==38&&Near(Value(exact,"Duration"),4.75),"a bin starting exactly at the cutoff remains eligible");
var past=Call("Summarize",29.75,5.0);
Check(Value(past,"Frames")==38&&Near(Value(past,"FramePeak"),1000),"bins ending after now are excluded while a complete old boundary bin remains");

// Exercise the actual panel consumer, not a second implementation of its
// selection logic. Cached numeric output is the text Draw presents.
var panel=Activator.CreateInstance(panelType,true);
var refresh=panelType.GetMethod("Refresh",flags);
string Text(string field)=>(string)panelType.GetField(field,flags).GetValue(panel);
try
{
    refresh.Invoke(panel,new object[]{history,30.0,"D","fixture","",false});
    Check(Text("_frame").Contains("14.9 ms avg")&&Text("_frame").Contains("20.0 peak")&&Text("_cpu").Contains("0.494 ms avg")&&Text("_cpu").Contains("0.750 peak"),"displayed frame/core CPU means and peaks use 5 seconds, not retained old spikes");
    Check(Text("_writes")=="23 writes"&&Text("_hides")=="12 hide"&&Text("_reveals")=="12 reveal","displayed activity rates use the recent counter window");
    Check(Text("_health").Contains("0.248 ms/query")&&Text("_health").Contains("Age 2.0f")&&Text("_health").Contains("Pose-held 33%")&&Text("_health").Contains("Busy 17%")&&Text("_warning")=="","displayed GPU/age/health/errors also use recent samples");
    Check(Text("_frameScale").Contains("2000")&&Text("_cpuScale").Contains("20"),"actual panel graph scales still include the old 30-second spikes");
    refresh.Invoke(panel,new object[]{history,30.0,"D","fixture","",true});
    Check(Text("_cpu").Contains("0.494 ms avg")&&Text("_health").Contains("Frozen visibility"),"frozen visibility keeps the same recent statistics boundary");
    var paused=Call("Summarize",36.0,5.0);
    Check(Value(paused,"Frames")==0&&Near(Value(paused,"Duration"),0)&&Value(paused,"CpuPeak")==0&&Value(paused,"Writes")==0&&!Bool(paused,"HasAge")&&double.IsNaN(Value(paused,"GpuPerQuery")),"paused/no recent closed bins reports empty statistics, not stale means");
    refresh.Invoke(panel,new object[]{history,36.0,"D","fixture","",false});
    Check(Text("_frame").StartsWith("Collecting")&&Text("_cpu").StartsWith("Collecting")&&Text("_writes")=="-- writes"&&Text("_health").Contains("GPU timing waiting"),"actual panel shows collecting/waiting after recent data expires");
}
finally{((IDisposable)panel).Dispose();}

Call("Reset");input=Activator.CreateInstance(inputType);Put("Active",true);Put("GpuEnabled",true);
var empty=Call("Summarize",50.0,5.0);
Check(Value(empty,"Frames")==0&&Value(empty,"Duration")==0&&double.IsNaN(Value(empty,"GpuPerQuery"))&&(int)historyType.GetProperty("Count",flags).GetValue(history)==0,"reset clears recent statistics and all graph bins");
Call("Observe",50.0,9999.0,input);Put("Prepare",.2);Put("Writes",1);Call("Observe",50.125,8.0,input);
Check(Value(Call("Summarize",50.2,5.0),"Frames")==0,"warmup does not expose the baseline or an unfinished bin");
Call("Observe",50.25,12.0,input);var warm=Call("Summarize",50.25,5.0);
Check(Near(Value(warm,"Duration"),.25)&&Value(warm,"Frames")==1&&Near(Value(warm,"FrameMs"),8)&&Near(Value(warm,"CpuMs"),.2)&&Near(Value(warm,"Writes"),4),"initial warmup uses actual available complete duration, not five padded seconds");
Check(Bool(warm,"GpuEnabled")&&Value(warm,"GpuSamples")==0&&double.IsNaN(Value(warm,"GpuPerQuery")),"enabled but sampleless GPU timing remains missing rather than zero");
var corner=a.GetType("FuckThisCulling.Overlay.OverlayCorner");var placement=panelType.GetMethod("Placement",BindingFlags.Static|BindingFlags.NonPublic);
foreach(var size in new[]{new Vector2Int(800,450),new Vector2Int(1280,720),new Vector2Int(1920,1080),new Vector2Int(3840,2160)})foreach(var c in Enum.GetValues(corner))foreach(float scale in new[]{.65f,1f,1.75f})
{
    var rect=(Rect)placement.Invoke(null,new object[]{size.x,size.y,scale,c,390});
    Check(rect.xMin>=11.9f&&rect.yMin>=11.9f&&rect.xMax<=size.x-11.9f&&rect.yMax<=size.y-11.9f,"all panel corners/scales fit "+size+" "+c+" "+scale);
}
var engineType=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
var engine=KitEmpty(engineType);
// The uninitialized engine has no composition root; the eligible counts live in the registry of an EngineCore built through its constructor (KitAttachCore).
KitAttachCore(engine,a,null);
KitSet(KitRegistry(engine),"_eligible",new int[]{20,30,10});
// No engine method produces a bare suppressed count, so seed the ledger through the private writer inside RendererSuppression.
{var ledgerWriter=KitLedgerWriter(engine);int[] seedSuppressed={10,20,5};for(int kind=0;kind<seedSuppressed.Length;kind++)for(int n=0;n<seedSuppressed[kind];n++)KitCall(ledgerWriter,"IncrementSuppressed",kind);}
KitSet(engine,"OverlayPrepareMs",1.25);KitSet(engine,"OverlayConsumeMs",2.5);KitSet(engine,"OverlayOtherMs",3.0);KitSet(engine,"OverlayCallbackMs",.75);
{var suppression=KitSuppression(engine);KitSet(suppression,"_stateWrites",100L);KitSet(suppression,"_hideTransitions",80L);KitSet(suppression,"_restoreTransitions",10L);}
var metrics=KitCall(engine,"OverlayMetrics");
Check(Near(Value(metrics,"Prepare")+Value(metrics,"Consume")+Value(metrics,"Callback"),7.5),"measured CPU includes other-camera restores");
Check(Value(metrics,"Writes")==100&&Value(metrics,"Hides")==80&&Value(metrics,"Reveals")==10,"all native writes remain distinct from hide/reveal counts, including shadow work");
Check(Value(metrics,"Hidden")==35&&Value(metrics,"Eligible")==60&&!Bool(metrics,"GpuEnabled"),"global count scope and absent GPU timing are explicit");
string result="OVERLAY_HISTORY_PASS checks="+checks+"; baseline/delta de-duplication, 5-second statistics/30-second graph independence, complete-bin boundaries, actual panel numeric output, sample-weighted means/rates, GPU query semantics, health expiry, warmup/reset/gaps and screen fit. No gameplay/performance claim.";
System.IO.File.WriteAllText("@@OUT@@/overlay-history-0.1.25.txt",result);return result;
