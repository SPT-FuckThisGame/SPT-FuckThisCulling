// Method-body snippet. Execute only on explicit request through Invoke-Bridge.ps1 -Snippet <this path>.
// Rotation-churn sweep for an Editor-hosted raid with the measurement plugin loaded (LoadMeasurementPlugin.cs) and Hi-Z in D.
// Places the player on the Customs hill (camera ~ (139.905, 4.772, -111.743), yaw 165.8), waits until the hidden count settles,
// then runs three 20 s rotation patterns, each followed by an 8 s still settle, all from the same start yaw:
//   stepped: seeded 30..45 deg yaw steps over 2 frames, 4..8 still frames between, mostly one direction with occasional reversals
//   fast:    continuous 360 deg/s (frame-time based)
//   slow:    continuous 45 deg/s
// One row per frame to @@OUT@@/measurement/spin-<stamp>/frames.csv. Poll SpinSweepStatus.cs; the run removes its own callback.
// Optional args file @@OUT@@/measurement/spin-sweep.args (key=value): label, seed, patterns (comma list), patternSeconds, settleSeconds.
@@FIXTURE_KIT@@
const string root="@@OUT@@/measurement";
const string key="FuckThisCulling.SpinSweep";
const BindingFlags F=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
var prior=AppDomain.CurrentDomain.GetData(key) as Dictionary<string,object>;
if(prior!=null&&(bool)prior["active"])throw new InvalidOperationException("Spin sweep already active");
if(!EditorApplication.isPlaying)throw new InvalidOperationException("Play Mode raid required");
var loader=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementPlugin") as Dictionary<string,object>;
if(loader==null)throw new InvalidOperationException("LoadMeasurementPlugin.cs first");
var plugin=loader["plugin"];var pt=plugin.GetType();
var api=KitPluginApi(pt.Assembly);var readEngine=KitApiGet<Func<object,Func<object>>>(api,"readEngine")(plugin);var settings=KitApiGet<Func<object,object>>(api,"settings")(plugin);
var args=new Dictionary<string,string>();
if(System.IO.File.Exists(root+"/spin-sweep.args"))foreach(var line in System.IO.File.ReadAllLines(root+"/spin-sweep.args")){var l=line.Trim();if(l.Length==0||l[0]=='#')continue;int eq=l.IndexOf('=');if(eq>0)args[l.Substring(0,eq).Trim()]=l.Substring(eq+1).Trim();}
string Arg(string k,string d)=>args.TryGetValue(k,out var v)?v:d;
var inv=System.Globalization.CultureInfo.InvariantCulture;
string label=Arg("label","spin-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));
int seed=int.Parse(Arg("seed","1"));float patternSeconds=float.Parse(Arg("patternSeconds","20"),inv),settleSeconds=float.Parse(Arg("settleSeconds","8"),inv);
var patterns=Arg("patterns","stepped,fast,slow").Split(',').Select(s=>s.Trim()).Where(s=>s.Length>0).ToArray();
bool census=Arg("census","false")=="true",traces=Arg("trace","false")=="true";
float fastSpeed=float.Parse(Arg("fastDegreesPerSecond","360"),inv),slowSpeed=float.Parse(Arg("slowDegreesPerSecond","45"),inv);
// swing: sweep swingDegrees clockwise, then back counter-clockwise, once per swingSeconds (default 360 deg each way per second, 720 deg of motion).
float swingDegrees=float.Parse(Arg("swingDegrees","360"),inv),swingSeconds=float.Parse(Arg("swingSeconds","1"),inv);
// override.<setting name>=<value>: a PluginSettings entry (a Plugin ConfigEntry field on the aac2d6a baseline), set live for the run, restored on finish (installed config is never saved).
var restores=new List<Action>();
foreach(var kv in args.Where(a=>a.Key.StartsWith("override.")))
{
    var entry=KitSettingEntryOrNull(settings,kv.Key.Substring(9))??throw new ArgumentException("No config field "+kv.Key);var vp=entry.GetType().GetProperty("Value");
    var old=vp.GetValue(entry);vp.SetValue(entry,Convert.ChangeType(kv.Value,vp.PropertyType,inv));restores.Add(()=>vp.SetValue(entry,old));
}
var notes=new System.Text.StringBuilder();
foreach(var p in patterns)if(p!="stepped"&&p!="fast"&&p!="slow"&&p!="swing")throw new ArgumentException("Unknown pattern "+p);
var target=new Vector3(139.905457f,4.77195168f,-111.74305f);const float baseYaw=165.802f;
var gw=Comfort.Common.Singleton<EFT.GameWorld>.Instance;var player=gw?.MainPlayer;if(player==null)throw new InvalidOperationException("No main player");
var dir=root+"/"+label;System.IO.Directory.CreateDirectory(dir);
var rows=new System.Text.StringBuilder(1<<20);
// Per-frame CPU breakdown: the engine's last-span timings (consume phases are cleared at every consume) and the decode counters; a name the loaded build lacks writes an empty cell.
var cpuColumns=new[]{"PrepareMs","CallbackMs","CoverageMs","DecodeSetupMs","PackedScanMs","ClassificationMs","ConfirmationMs","RestoreMs","HideApplyMs","ScanPath","ScannedWords","DecodedWords","Accepted","Rejected"};
rows.AppendLine("frame,t,dt,phase,pattern,yaw,camYaw,camX,camY,camZ,engine,hidden,eligible,hideTransitions,restoreTransitions,stateWrites,lastNewHides,lastNewRestores,pending,behindHidden,behindQueued,resultAge,consumeMs,changedRenderers,actionableRenderers,gpuHizMs,gpuQueryMs,gpuSamples,"+string.Join(",",cpuColumns));
// GPU timestamps exist only when [Instrumentation] GpuTimestamps was on when Hi-Z started; columns stay empty otherwise.
// The aac2d6a layout keeps these as fields; later builds expose get-only properties.
object GpuMember(object owner,string name){var t=owner.GetType();var f=t.GetField(name,F);return f!=null?f.GetValue(owner):t.GetProperty(name,F).GetValue(owner);}
string Gpu(object timing){if(timing==null)return ",,";return V(GpuMember(timing,"HiZ"))+","+V(GpuMember(timing,"Query"))+","+V(GpuMember(timing,"Samples"));}
var state=new Dictionary<string,object>{{"active",true},{"status","placing"},{"phase",""},{"frames",0},{"dir",dir},{"error",""}};
AppDomain.CurrentDomain.SetData(key,state);
// Cached reflection: resolved once per engine instance.
object cachedEngine=null;Func<string,object> get=null,pipelineGet=null;Func<int> eligibleTotal=null,hiddenTotal=null;
// Field/property reader over one owner object, cached per name.
Func<string,object> Reader(object owner)
{
    var ot=owner.GetType();var cache=new Dictionary<string,Func<object>>();
    return n=>{if(!cache.TryGetValue(n,out var f)){var fi=ot.GetField(n,F);var pi=fi==null?ot.GetProperty(n,F):null;f=fi!=null?(Func<object>)(()=>fi.GetValue(owner)):pi!=null?(()=>pi.GetValue(owner)):(Func<object>)(()=>null);cache[n]=f;}return f();};
}
// Engine member reader, cached per name: each name is read from the object KitOwner resolves for it. A name nothing declares reads null (the aac2d6a-only probes below).
Func<string,object> EngineReader(object engine)
{
    var cache=new Dictionary<string,Func<object>>();
    return n=>{if(!cache.TryGetValue(n,out var f)){Func<object> read=()=>null;try{var owner=KitOwner(engine,n);var member=KitMember(owner.GetType(),n);read=member is FieldInfo fi?(Func<object>)(()=>fi.GetValue(owner)):member is PropertyInfo pi?(Func<object>)(()=>pi.GetValue(owner,null)):read;}catch(MissingMemberException){}f=read;cache[n]=f;}return f();};
}
void Bind(object e)
{
    cachedEngine=e;if(e==null){get=null;pipelineGet=null;eligibleTotal=null;hiddenTotal=null;return;}
    get=EngineReader(e);
    // The query pipeline owns _timing on later builds; KitPipeline returns the engine itself on the aac2d6a layout. Resolved once per engine instance.
    pipelineGet=Reader(KitPipeline(e));
    // Eligible total: the aac2d6a engine keeps per-kind counters in "Eligible"; later builds keep them in the registry of the engine's EngineCore (_core.Registry.EligibleCount(kind)).
    eligibleTotal=null;
    if(get("Eligible") is int[])eligibleTotal=()=>{var legacyEligible=(int[])get("Eligible");return legacyEligible[0]+legacyEligible[1]+legacyEligible[2];};
    else
    {
        var core=get("_core");
        if(core!=null)
        {
            var registry=core.GetType().GetProperty("Registry",F).GetValue(core,null);var eligibleCount=registry.GetType().GetMethod("EligibleCount",F);
            eligibleTotal=()=>(int)eligibleCount.Invoke(registry,new object[]{0})+(int)eligibleCount.Invoke(registry,new object[]{1})+(int)eligibleCount.Invoke(registry,new object[]{2});
        }
    }
    // Hidden total: the aac2d6a engine keeps the per-kind counters in "Suppressed"; later builds keep them in the SuppressionLedger and forward SuppressedCount(kind) on the engine.
    hiddenTotal=null;
    if(get("Suppressed") is int[])hiddenTotal=()=>{var legacySuppressed=(int[])get("Suppressed");return legacySuppressed[0]+legacySuppressed[1]+legacySuppressed[2];};
    else
    {
        object suppressedOwner=null;try{suppressedOwner=KitOwner(e,"SuppressedCount");}catch(MissingMemberException){}
        var suppressedCount=suppressedOwner?.GetType().GetMethod("SuppressedCount",F,null,new[]{typeof(int)},null);
        if(suppressedCount!=null)hiddenTotal=()=>(int)suppressedCount.Invoke(suppressedOwner,new object[]{0})+(int)suppressedCount.Invoke(suppressedOwner,new object[]{1})+(int)suppressedCount.Invoke(suppressedOwner,new object[]{2});
    }
}
string V(object o)=>o==null?"":Convert.ToString(o,inv);
var rng=new System.Random(seed);
string phase="place";int phaseFrame=0;float phaseTime=0f;int patternIndex=-1;int placeTries=0;
float yaw=baseYaw;int stepFramesLeft=0,holdFramesLeft=0;float stepPerFrame=0f;int stepDir=1;
var history=new List<int>();int lastFrame=-1;
// EFT stops applying accumulated yaw beyond a few turns (camera froze after ~1500 deg in the first run), so always pass a wrapped angle.
void SetYaw(float y){player.Rotation=new Vector2(Mathf.Repeat(y,360f),0f);}
void Begin(string p){phase=p;phaseFrame=0;phaseTime=0f;state["phase"]=p;}
// Every settle (and the census at its end) faces the baseline direction, so recovery is compared at the same view; the snap back is one step.
void Settle(){yaw=baseYaw;SetYaw(yaw);Begin(patterns[patternIndex]+"-settle");}
// Diagnostics on demand: census (renderer-state snapshot) at the settled baseline and the end of every settle; a churn trace from each pattern start.
void Census(string tag){if(!census||cachedEngine==null)return;var r=cachedEngine.GetType().GetMethod("ExportCullingCensus",F,null,Type.EmptyTypes,null).Invoke(cachedEngine,null);notes.Append("census."+tag+"="+r+"\n");}
void Trace(string tag){if(!traces||cachedEngine==null)return;try{cachedEngine.GetType().GetMethod("StartTrace",F).Invoke(cachedEngine,new object[]{label+"-"+tag,256});notes.Append("trace."+tag+"=armed\n");}catch(Exception ex){notes.Append("trace."+tag+"=failed "+(ex.InnerException??ex).Message+"\n");}}
void TracePump(){if(!traces||cachedEngine==null)return;var et=cachedEngine.GetType();if(KitGetAny(cachedEngine,"_trace")!=null&&(bool)et.GetProperty("TraceComplete",F).GetValue(cachedEngine))notes.Append("trace.export="+et.GetMethod("ExportTrace",F).Invoke(cachedEngine,null)+"\n");}
void NextPattern()
{
    if(patternIndex<0)Census("baseline");else Census(patterns[patternIndex]+"-settle");
    patternIndex++;
    if(patternIndex>=patterns.Length){Finish("complete");return;}
    yaw=baseYaw;SetYaw(yaw);stepFramesLeft=0;holdFramesLeft=0;Begin(patterns[patternIndex]);Trace(patterns[patternIndex]);
}
EditorApplication.CallbackFunction tick=null;
void Finish(string status)
{
    EditorApplication.update-=tick;foreach(var r in restores)r();
    try{System.IO.File.WriteAllText(dir+"/frames.csv",rows.ToString());
        System.IO.File.WriteAllText(dir+"/meta.txt","label="+label+"\nseed="+seed+"\npatterns="+string.Join(",",patterns)+"\npatternSeconds="+patternSeconds.ToString(inv)+"\nsettleSeconds="+settleSeconds.ToString(inv)+"\ntarget="+target.ToString("F3")+"\nbaseYaw="+baseYaw.ToString(inv)+"\nassembly="+plugin.GetType().Assembly.ManifestModule.ModuleVersionId+"\noverrides="+string.Join(";",args.Where(a=>a.Key.StartsWith("override.")).Select(a=>a.Key+"="+a.Value))+"\nstatus="+status+"\n"+notes);}
    catch(Exception ex){state["error"]=ex.Message;}
    state["status"]=status;state["active"]=false;
}
tick=()=>
{
    try
    {
        if(EditorApplication.isPaused||Time.frameCount==lastFrame)return;
        // Census exports stall several seconds; clamp the drive step so a hitch can neither jump the yaw nor eat the pattern time.
        lastFrame=Time.frameCount;float dt=Time.unscaledDeltaTime,step=Mathf.Min(dt,0.1f);
        if(!EditorApplication.isPlaying||player==null){Finish("aborted: play/player lost");return;}
        if(state.ContainsKey("stop")){Finish("stopped");return;}
        var e=readEngine();if(!ReferenceEquals(e,cachedEngine))Bind(e);TracePump();
        var cam=Camera.main!=null?Camera.main.transform:null;
        int hidden=-1,eligible=-1;
        if(get!=null){if(hiddenTotal!=null)hidden=hiddenTotal();if(eligibleTotal!=null)eligible=eligibleTotal();}
        phaseFrame++;phaseTime+=step;
        switch(phase)
        {
            case "place":
            {
                player.ActiveHealthController?.RestoreFullHealth();
                if(cam==null)return;
                var offset=cam.position-player.Transform.position;
                if(Vector3.Distance(cam.position,target)>0.15f||phaseFrame==1){if(placeTries++>40){Finish("error: placement failed at "+cam.position.ToString("F2"));return;}player.Teleport(target-offset);SetYaw(baseYaw);phaseFrame=1;return;}
                if(phaseFrame<10)return;
                state["placed"]=cam.position.ToString("F3");Begin("warmup");break;
            }
            case "warmup":
            {
                SetYaw(baseYaw);
                if(e==null||hidden<0){if(phaseTime>120f)Finish("error: engine not live");return;}
                history.Add(hidden);if(history.Count>180)history.RemoveAt(0);
                if(phaseTime>10f&&history.Count==180&&history.Max()-history.Min()<=Math.Max(8,history.Max()/100)){NextPattern();break;}
                if(phaseTime>60f)NextPattern();
                break;
            }
            case "stepped":
            {
                if(phaseTime>=patternSeconds){Settle();break;}
                if(stepFramesLeft>0){yaw+=stepPerFrame;stepFramesLeft--;if(stepFramesLeft==0)holdFramesLeft=rng.Next(4,9);}
                else if(holdFramesLeft>0)holdFramesLeft--;
                else{if(rng.NextDouble()<0.15)stepDir=-stepDir;float stepDeg=30f+(float)rng.NextDouble()*15f;stepPerFrame=stepDir*stepDeg/2f;stepFramesLeft=2;yaw+=stepPerFrame;stepFramesLeft--;}
                SetYaw(yaw);break;
            }
            case "fast":if(phaseTime>=patternSeconds){Settle();break;}yaw+=fastSpeed*step;SetYaw(yaw);break;
            case "slow":if(phaseTime>=patternSeconds){Settle();break;}yaw+=slowSpeed*step;SetYaw(yaw);break;
            case "swing":
            {
                if(phaseTime>=patternSeconds){Settle();break;}
                float cycle=phaseTime%swingSeconds,half=swingSeconds*0.5f;
                yaw=baseYaw+(cycle<half?cycle:swingSeconds-cycle)/half*swingDegrees;SetYaw(yaw);break;
            }
            default:
                if(phase.EndsWith("-settle")){if(phaseTime>=settleSeconds)NextPattern();}
                break;
        }
        if(phase=="place"||phase=="")return;
        var p=cam!=null?cam.position:Vector3.zero;
        rows.Append(Time.frameCount).Append(',').Append(Time.realtimeSinceStartup.ToString("F4",inv)).Append(',').Append(dt.ToString("F5",inv)).Append(',').Append(phase).Append(',').Append(patternIndex>=0&&patternIndex<patterns.Length?patterns[patternIndex]:"").Append(',')
            .Append(yaw.ToString("F2",inv)).Append(',').Append((cam!=null?cam.eulerAngles.y:-1f).ToString("F2",inv)).Append(',').Append(p.x.ToString("F3",inv)).Append(',').Append(p.y.ToString("F3",inv)).Append(',').Append(p.z.ToString("F3",inv)).Append(',').Append(e!=null?1:0).Append(',')
            .Append(hidden).Append(',').Append(eligible).Append(',').Append(V(get?.Invoke("HideTransitions"))).Append(',').Append(V(get?.Invoke("RestoreTransitions"))).Append(',').Append(V(get?.Invoke("StateWrites"))).Append(',')
            .Append(V(get?.Invoke("LastNewHides"))).Append(',').Append(V(get?.Invoke("LastNewRestores"))).Append(',').Append(V(get?.Invoke("PendingHides"))).Append(',').Append(V(get?.Invoke("BehindHiddenCount"))).Append(',').Append(V(get?.Invoke("BehindQueuedCount"))).Append(',')
            .Append(V(get?.Invoke("ResultAge"))).Append(',').Append(V(get?.Invoke("ConsumeMs"))).Append(',').Append(V(get?.Invoke("ChangedRenderers"))).Append(',').Append(V(get?.Invoke("ActionableRenderers"))).Append(',').Append(Gpu(pipelineGet?.Invoke("_timing")));
        foreach(var column in cpuColumns)rows.Append(',').Append(V(get?.Invoke(column)));
        rows.AppendLine();
        state["frames"]=(int)state["frames"]+1;
    }
    catch(Exception ex){state["error"]=ex.ToString();Finish("error");}
};
EditorApplication.update+=tick;
if(EditorApplication.isPaused)EditorApplication.isPaused=false;
return "Spin sweep armed: label="+label+" patterns="+string.Join(",",patterns)+" "+patternSeconds+"s + "+settleSeconds+"s settle each; output "+dir;
