// CPU microbenchmark of the engine-root retained-result consume (refactor plan, Phase 3 root-side code): the same VisibilityEngine.ConsumeRetained path on the frozen baseline DLL and the current DLL (current: the root's forwarder, which builds the ConsumeContext and calls RetainedConsumeEntry.ConsumeRetained).
// Per consume, on the engine root: the stale-reason diagnostic bookkeeping, the retained-slot reads, ResultConsumer.BeginRetained (baseline: the inlined equivalent), PacketGuards.Validate (baseline: ValidateCoverageResult) over a recorded packet,
// TraceFrameBegin, SampleOf + the ConsumeContext copy (current), then the consumer's decode and apply. Workload and statistics are those of RefactorConsumerPerf: 20,000 owned lanes, a deterministic 5% of lanes (40 clusters x 25 lanes)
// change state per consume, 2,000 timed consumes per run (40 contiguous batches of 50, one Stopwatch pair per batch, per-consume time = batch ticks / 50; packets are prepared untimed), 9 runs alternating baseline/current order.
// Synthetic packed visibility through the GPU word-mask path; no rendering, no native writes.
// NOT covered: Camera.onPreCull's VisibilityEngine.PreCull itself. Driving it needs a live gameplay camera and raid state that no Edit-mode fixture builds for the engine's own camera (EFT TemporalAntialiasing statics for the
// jitter policy, RefreshCoverage, the optic view, the ring slots' readback state, a camera pose matching the packet for Stale), and the baseline's ring selection is inline in its PreCull, so a ring-selection comparison would not be like for like. Excluded
// from the timed path: the PreCull gate/metrics/timer wrapper, the pre-consume policy syncs (decal policy, behind setting, confirmation-policy refresh), ring selection (TakeNewest in the current layout) and the swap into _retained, and the Stale
// check (the stale reason is "" in both arms, the up-to-date result path). The retained slot is installed once; each consume sets its token and data (compiled field setters) and calls the private ConsumeRetained(string) directly.
// Run: pwsh ./scripts/Invoke-Bridge.ps1 -Snippet tests/perf/RootConsumePerf.cs -Baseline artifacts/baseline/aac2d6a/FuckThisCulling.dll
// Result line 1: ROOT_CONSUME_PERF ratio=<current/baseline median> baselineMedianUs=<..> currentMedianUs=<..> gc0Delta=<..> monoGrowth=<..> result=<PASS|FAIL>
// PASS iff ratio <= 1.05, the current runs' GC.CollectionCount(0) never changes inside a timed loop and Profiler.GetMonoUsedSizeLong()
// does not grow across it (after a pre-loop GC.Collect; an indicative allocation probe, not a precise one). Later lines: per-run detail.
// Editor CPU microbenchmark on synthetic data: not a frame-time or client-performance claim.
if(EditorApplication.isPlaying||!EditorApplication.isPaused)throw new Exception("Root consume perf requires already-paused Edit mode.");
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
const int lanes=20000,consumes=2000,batchSize=50,batches=consumes/batchSize,warmupConsumes=64,runs=9,clusters=40,clusterLength=25,clusterSpan=lanes/clusters; // clusters*clusterLength = 1000 lanes = 5%
const double limit=1.05,budgetSeconds=125;
var invariant=System.Globalization.CultureInfo.InvariantCulture;
var wall=System.Diagnostics.Stopwatch.StartNew();
string Sha(byte[] bytes){using(var sha=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
string Number(double value,string format)=>value.ToString(format,invariant);
double MedianOf(IEnumerable<double> values){var sorted=values.OrderBy(x=>x).ToArray();return sorted.Length%2==1?sorted[sorted.Length/2]:(sorted[sorted.Length/2-1]+sorted[sorted.Length/2])/2;}

// ---- baseline identity: the receipt guards against an omitted -Baseline (Invoke-Bridge then defaults it to the current DLL) ----------
const string receiptPath="@@REPO@@/artifacts/baseline/aac2d6a/receipt.txt";
if(!System.IO.File.Exists(receiptPath))throw new Exception("Root consume perf: baseline receipt missing");
string receiptSha=System.IO.File.ReadAllLines(receiptPath).Select(l=>l.Trim()).Where(l=>l.StartsWith("sha256=")).Select(l=>l.Substring(7)).FirstOrDefault();
byte[] baselineBytes=System.IO.File.ReadAllBytes("@@BASELINE_DLL@@"),currentBytes=System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll");
string baselineSha=Sha(baselineBytes),currentSha=Sha(currentBytes);bool identical=baselineSha==currentSha;
if(receiptSha!=baselineSha)throw new Exception("Root consume perf: baseline DLL does not match frozen receipt");
var baselineAssembly=Assembly.Load(baselineBytes);var currentAssembly=Assembly.Load(currentBytes);
if(!identical&&ReferenceEquals(baselineAssembly,currentAssembly))throw new Exception("Root consume perf: assembly isolation");

// Both worlds read the same settings: real defaults plus these pins (the ones ConsumeData and the registry read).
var overrides=new (string name,object value)[]{("PreservedShadowRadius",1e9f),("StableQueries",18),("CoverJitterCycle",false),("HideBudget",256),("MaxExternalStatusChecksPerFrame",0),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f)};

// Allocation-free field writer: the timed loop must not allocate (KitSet boxes and reflects on every call).
Action<T> FieldSetter<T>(object owner,string field)
{
    FieldInfo info=null;
    for(var t=owner.GetType();t!=null&&info==null;t=t.BaseType)info=t.GetField(field,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly);
    if(info==null)throw new MissingFieldException(owner.GetType().FullName,field);
    var value=System.Linq.Expressions.Expression.Parameter(typeof(T),"value");
    return System.Linq.Expressions.Expression.Lambda<Action<T>>(System.Linq.Expressions.Expression.Assign(System.Linq.Expressions.Expression.Field(System.Linq.Expressions.Expression.Constant(owner,info.DeclaringType),info),value),value).Compile();
}
// The frozen block names the int-only writer IntSetter (as in RefactorConsumerPerf); it is FieldSetter<int> here.
Action<int> IntSetter(object owner,string field)=>FieldSetter<int>(owner,field);

// FROZEN: aac2d6a baseline; never edit
// Engine as DisabledLodCpuFixture.Engine(...) built it at aac2d6a, with real settings bound by that commit's Plugin.BindSettings (the same
// binding KitSettings performed at that commit), 20,000 owned lanes and the GPU word-mask packet layout. Kit use: KitEmpty/KitGet/KitSet/KitCall/KitNew only.
(object engine,Action<uint[],bool> consume,Action<int> begin,Action resetChain,Func<long[]> probe) BuildBaseline(Assembly asm,(string name,object value)[] pins)
{
    var all=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    var bep=Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
    bep.GetType("BepInEx.Paths",true).GetMethod("SetExecutablePath",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{"@@SPT@@/EscapeFromTarkov.exe","@@OUT@@/kit/BepInEx",null,null});
    var config=Activator.CreateInstance(bep.GetType("BepInEx.Configuration.ConfigFile",true),new object[]{"@@OUT@@/baseline-perf-"+Guid.NewGuid().ToString("N")+".cfg",false,null});
    KitSet(config,"SaveOnConfigSet",false);
    var et=asm.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var ht=asm.GetType("FuckThisCulling.Plugin",true);var gt=asm.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
    var host=KitEmpty(ht);KitSet(host,"<Config>k__BackingField",config);KitCall(host,"BindSettings");
    foreach(var (pinName,pinValue) in pins)
    {
        var entry=KitGet(host,pinName);KitSet(entry,"Value",pinValue);
        var wanted=Convert.ChangeType(pinValue,KitGet(entry,"Value").GetType());
        if(!Equals(KitGet(entry,"Value"),wanted))KitSet(entry,"_typedValue",wanted);
    }
    KitSet(host,"<Mode>k__BackingField",Enum.Parse(asm.GetType("FuckThisCulling.TestMode",true),"D"));
    var engine=KitEmpty(et);KitSet(engine,"_host",host);KitSet(engine,"_pc",Activator.CreateInstance(gt,true));
    foreach(string n in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_coverageAuditEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline","_lodGroups","_disabledLodQueue","_disabledLodActive","_disabledLodRenderers","_disabledLodMembers","_disabledLodShadowMembers"})
    {var field=et.GetField(n,all)??throw new Exception("Missing engine field "+n);field.SetValue(engine,Activator.CreateInstance(field.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})KitSet(engine,n,new int[3]);
    KitSet(engine,"_mask",-1);KitSet(engine,"_registryReady",true);KitSet(engine,"_generation",1);KitSet(engine,"_pendingHead",-1);KitSet(engine,"_pendingTail",-1);
    KitSet(engine,"_budgetFrame",-1);KitSet(engine,"_coverageFrame",-1);KitSet(engine,"hideWarmupStartedAt",double.NaN);
    KitSet(engine,"_boxes",Array.CreateInstance(et.GetNestedType("Box",BindingFlags.NonPublic),lanes));KitSet(engine,"_applyQueue",new int[lanes]);KitSet(engine,"_slots",Array.CreateInstance(et.GetNestedType("Slot",BindingFlags.NonPublic),3));
    KitSet(engine,"_deltaCache",Activator.CreateInstance(asm.GetType("FuckThisCulling.Engine.VisibilityDeltaCache",true),all,null,new object[]{lanes},null));
    KitSet(engine,"_disableLods",false);KitSet(engine,"_disabledLodBudgetFrame",-1);
    KitSet(engine,"_heldBits",new uint[(lanes+15)/16]);KitSet(engine,"_heldDirtyMin",int.MaxValue);KitSet(engine,"_heldDirtyMax",-1);
    KitCall(engine,"CaptureShadowPolicy");KitCall(engine,"BindPcDetailHooks");
    // Lanes: every lane owned (held hidden), kind cycling mesh/tree/pane, valid box; no renderer, so any native write would throw.
    var entries=(System.Collections.IList)KitGet(engine,"_entries");var boxes=(Array)KitGet(engine,"_boxes");var ownedList=(System.Collections.IList)KitGet(engine,"_owned");
    var validBox=KitNew(engine,"Box");KitSet(validBox,"valid",1u);var suppressed=new int[3];
    for(int lane=0;lane<lanes;lane++)
    {
        var e=KitNew(engine,"Entry");KitSet(e,"kind",lane%3);KitSet(e,"owned",true);KitSet(e,"ownedIndex",lane);
        entries.Add(e);boxes.SetValue(validBox,lane);ownedList.Add(lane);suppressed[lane%3]++;
    }
    KitSet(engine,"Suppressed",suppressed);
    var slot=KitNew(engine,"Slot");KitSet(slot,"queryProjection",Matrix4x4.identity);KitSet(engine,"_retained",slot);
    int compactWords=4+(lanes+3)/4,maskWords=(compactWords-4+31)/32;
    KitSet(engine,"_compactWords",compactWords);KitSet(engine,"_dirtyMaskWords",maskWords);KitSet(engine,"_words",compactWords+1+maskWords);KitSet(engine,"_lastDecodedToken",-1);KitSet(engine,"_admissionToken",-1);
    var consumeData=(Action<uint[],bool>)Delegate.CreateDelegate(typeof(Action<uint[],bool>),engine,et.GetMethod("ConsumeData",all));
    var setToken=IntSetter(slot,"token");var setBudget=IntSetter(engine,"_budgetFrame");var setLastDecoded=IntSetter(engine,"_lastDecodedToken");
    return (engine,consumeData,token=>{setToken(token);setBudget(-1);},()=>setLastDecoded(-1),()=>new[]{Convert.ToInt64(KitGet(engine,"ChangedRenderers")),Convert.ToInt64(KitGet(engine,"ScanPath")),Convert.ToInt64(KitGet(engine,"StateWrites")),((System.Collections.IList)KitGet(engine,"_owned")).Count});
}
// ---- END FROZEN ------------------------------------------------------------------------------------------------------------------

// Root-consume arm shape: begin(token, packet) installs the next result into the retained slot and opens a fresh hide-budget frame; consume("") is VisibilityEngine.ConsumeRetained with the up-to-date stale reason.
// The retained slot is a recorded packet (SnapshotCoverage/Snapshot), as a ring slot is at submit, so the guards' recorded branch (an empty invalidated set) runs, not the legacy versions branch.

// Baseline world: the frozen engine, whose retained slot (_retained) the block installed. ConsumeRetained at aac2d6a holds the whole sequence inline (reason bookkeeping, hold/apply token rules, ValidateCoverageResult, TraceFrameBegin, ConsumeData).
(object engine,Action<string> consume,Action<int,uint[]> begin,Action resetChain,Func<long[]> probe) BuildBaselineRoot(Assembly asm,(string name,object value)[] pins)
{
    var world=BuildBaseline(asm,pins);var engine=world.engine;var engineType=engine.GetType();
    var slot=KitGet(engine,"_retained");KitSnapshotCoverage(engine,slot);
    var consumeRetained=(Action<string>)Delegate.CreateDelegate(typeof(Action<string>),engine,engineType.GetMethod("ConsumeRetained",KitInstance)??throw new MissingMethodException(engineType.FullName,"ConsumeRetained"));
    var setData=FieldSetter<uint[]>(slot,"data");var worldBegin=world.begin;
    return (engine,consumeRetained,(token,packet)=>{worldBegin(token);setData(packet);},world.resetChain,world.probe);
}

// Current world: the kit builds settings, host and engine (its EngineCore registry opened and sealed at 20,000 slots); every lane is registered through the registry API
// (KitInjectEntry places a renderer-less candidate of kind lane%3 with a valid query box) and the ledger records it as owned, matching the baseline's lanes. The timed loop reads nothing through the kit.
(object engine,Action<string> consume,Action<int,uint[]> begin,Action resetChain,Func<long[]> probe) BuildCurrentRoot(Assembly asm,(string name,object value)[] pins)
{
    var settings=KitSettings(asm,pins);
    var engine=KitEngine(asm,lanes,settings,KitHost(asm,null,"D"),null);
    // No engine method owns 20,000 renderers without proof traffic, so the lanes are seeded through the ledger writer private to RendererSuppression (methods resolved once).
    var writer=KitLedgerWriter(engine);var writerType=writer.GetType();
    var setOwned=writerType.GetMethod("SetOwned",KitAll)??throw new MissingMethodException(writerType.FullName,"SetOwned");var addOwned=writerType.GetMethod("AddOwned",KitAll)??throw new MissingMethodException(writerType.FullName,"AddOwned");var incrementSuppressed=writerType.GetMethod("IncrementSuppressed",KitAll)??throw new MissingMethodException(writerType.FullName,"IncrementSuppressed");
    for(int lane=0;lane<lanes;lane++)
    {
        int slotIndex=KitInjectEntry(engine,null,lane%3);
        if(slotIndex!=lane)throw new Exception("Root consume perf: unexpected slot "+slotIndex+" for lane "+lane);
        setOwned.Invoke(writer,new object[]{slotIndex,true});addOwned.Invoke(writer,new object[]{slotIndex});incrementSuppressed.Invoke(writer,new object[]{lane%3});
    }
    var slot=KitNewQuerySlot(engine);KitSet(slot,"queryProjection",Matrix4x4.identity);KitSnapshotCoverage(engine,slot);KitSet(engine,"_retained",slot);
    int compactWords=4+(lanes+3)/4,maskWords=(compactWords-4+31)/32;
    KitSet(KitPipeline(engine),"_compactWords",compactWords);KitSet(KitPipeline(engine),"_dirtyMaskWords",maskWords);KitSet(KitPipeline(engine),"_words",compactWords+1+maskWords);KitSet(KitDecoder(engine),"_lastDecodedToken",-1);KitSet(KitConfirmation(engine),"_admissionToken",-1);
    // The ConsumeRetained owner, bound once as a delegate (no reflection or allocation per call).
    var consumeOwner=KitOwner(engine,"ConsumeRetained");
    var consumeRetained=(Action<string>)Delegate.CreateDelegate(typeof(Action<string>),consumeOwner,KitOwnerMethod(consumeOwner,"ConsumeRetained"));
    var setToken=FieldSetter<int>(slot,"token");var setData=FieldSetter<uint[]>(slot,"data");var setBudget=FieldSetter<int>(KitScheduler(engine),"_budgetFrame");var setLastDecoded=FieldSetter<int>(KitDecoder(engine),"_lastDecodedToken");
    return (engine,consumeRetained,(token,packet)=>{setToken(token);setData(packet);setBudget(-1);},()=>setLastDecoded(-1),()=>new[]{KitStat(KitOwner(engine,"ChangedRenderers"),"ChangedRenderers"),KitStat(KitOwner(engine,"ScanPath"),"ScanPath"),KitStat(KitOwner(engine,"StateWrites"),"StateWrites"),(long)KitOwnedCount(engine)});
}

// ---- timed harness (shared) ------------------------------------------------------------------------------------------------------
int compact=4+(lanes+3)/4,masks=(compact-4+31)/32,words=compact+1+masks;
double ticksToMicroseconds=1e6/System.Diagnostics.Stopwatch.Frequency;
// One consume's packet: flip lanes 1<->3 (occluded <-> outside, held either way, so no native write) in 40 clusters and mark their words in the GPU mask.
void Advance(uint[] data,int step)
{
    Array.Clear(data,compact+1,masks);
    int jitter=step*37%(clusterSpan-clusterLength);
    for(int cluster=0;cluster<clusters;cluster++)
    {
        int first=cluster*clusterSpan+jitter;
        for(int lane=first;lane<first+clusterLength;lane++)
        {
            int word=lane>>2;
            data[4+word]^=2u<<((lane&3)*8);
            data[compact+1+(word>>5)]|=1u<<(word&31);
        }
    }
}
// Prepares one consume's packet outside the timer: advances the working state, chains the previous token, and (for a batch) snapshots it into its own
// packet array so a batch of consumes can be timed back to back. Returns the token begin() must install for that consume.
int Prepare(uint[] data,int[] counter,int step,uint[] packet)
{
    Advance(data,step);
    data[compact]=(uint)counter[0]; // the previous token: the chain the engine verifies before it trusts the mask
    counter[0]++;
    if(!ReferenceEquals(packet,data))Array.Copy(data,packet,words);
    return counter[0];
}
// Returns {median us, mean us, gc0 delta, mono growth bytes} of one run; times are per consume (contiguous batch of batchSize consumes: ticks / batchSize).
// Setup, packet preparation, sorting and result formatting sit outside the timer; preparation is allocation-free and sits inside the GC window.
double[] RunOnce(Action<string> consume,Action<int,uint[]> begin,Action resetChain,uint[] data,uint[][] packets,int[] tokens,long[] ticks,int[] counter)
{
    for(int w=4;w<compact;w++)data[w]=0x01010101u;
    Array.Clear(data,compact,masks+1);
    resetChain(); // the first consume of every run is a full resync, identical for both worlds
    for(int step=0;step<warmupConsumes;step++){begin(Prepare(data,counter,step,data),data);consume("");}
    GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
    int gc0Before=GC.CollectionCount(0);long monoBefore=UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong();
    long total=0;
    for(int batch=0;batch<batches;batch++)
    {
        for(int k=0;k<batchSize;k++)tokens[k]=Prepare(data,counter,warmupConsumes+batch*batchSize+k,packets[k]);
        long start=System.Diagnostics.Stopwatch.GetTimestamp();
        for(int k=0;k<batchSize;k++){begin(tokens[k],packets[k]);consume("");}
        long elapsed=System.Diagnostics.Stopwatch.GetTimestamp()-start;
        ticks[batch]=elapsed;total+=elapsed;
    }
    int gc0Delta=GC.CollectionCount(0)-gc0Before;long monoGrowth=UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong()-monoBefore;
    Array.Sort(ticks);
    return new double[]{(ticks[batches/2-1]+ticks[batches/2])*.5/batchSize*ticksToMicroseconds,(double)total/consumes*ticksToMicroseconds,gc0Delta,monoGrowth};
}

var baseline=BuildBaselineRoot(baselineAssembly,overrides);var current=BuildCurrentRoot(currentAssembly,overrides);
if(baseline.engine.GetType().Assembly!=baselineAssembly||KitGet(baseline.engine,"_host").GetType().Assembly!=baselineAssembly||current.engine.GetType().Assembly!=currentAssembly||KitGet(current.engine,"_host").GetType().Assembly!=currentAssembly)throw new Exception("Root consume perf: assembly isolation");
var baselineData=new uint[words];var currentData=new uint[words];var baselineTicks=new long[batches];var currentTicks=new long[batches];var baselineCounter=new int[1];var currentCounter=new int[1];
var baselinePackets=new uint[batchSize][];var currentPackets=new uint[batchSize][];for(int k=0;k<batchSize;k++){baselinePackets[k]=new uint[words];currentPackets[k]=new uint[words];}
var baselineTokens=new int[batchSize];var currentTokens=new int[batchSize];
var baselineMedians=new List<double>();var currentMedians=new List<double>();var baselineMeans=new List<double>();var currentMeans=new List<double>();
var detail=new List<string>();long baselineGc0=0,currentGc0=0,baselineMono=long.MinValue,currentMono=long.MinValue;long[] baselineProbe=null,currentProbe=null;
double loopStart=wall.Elapsed.TotalSeconds;
for(int run=0;run<runs;run++)
{
    bool baselineFirst=run%2==0;double[] baselineRun=null,currentRun=null;
    for(int turn=0;turn<2;turn++)
    {
        if((turn==0)==baselineFirst)baselineRun=RunOnce(baseline.consume,baseline.begin,baseline.resetChain,baselineData,baselinePackets,baselineTokens,baselineTicks,baselineCounter);
        else currentRun=RunOnce(current.consume,current.begin,current.resetChain,currentData,currentPackets,currentTokens,currentTicks,currentCounter);
    }
    if(run==0)
    {
        baselineProbe=baseline.probe();currentProbe=current.probe();
        // The workload must be the intended one: lanes changed, the same scan path (2 = sparse GPU mask) and the same change count in both worlds.
        if(baselineProbe[0]<=0||currentProbe[0]<=0||baselineProbe[0]!=currentProbe[0])throw new Exception("Root consume perf: changed lanes per consume differ or are zero (baseline "+baselineProbe[0]+", current "+currentProbe[0]+")");
        if(baselineProbe[1]!=currentProbe[1])throw new Exception("Root consume perf: scan path differs (baseline "+baselineProbe[1]+", current "+currentProbe[1]+")");
        // The bridge call times out at 140 s: stop early, with the measured pace, instead of being cut off mid-run.
        double pair=wall.Elapsed.TotalSeconds-loopStart,projected=wall.Elapsed.TotalSeconds+pair*(runs-1);
        if(projected>budgetSeconds)throw new Exception("Root consume perf: projected "+Number(projected,"F0")+" s exceeds the "+Number(budgetSeconds,"F0")+" s bridge budget (one baseline+current pair took "+Number(pair,"F1")+" s); split into a submit/status pair");
    }
    baselineMedians.Add(baselineRun[0]);currentMedians.Add(currentRun[0]);baselineMeans.Add(baselineRun[1]);currentMeans.Add(currentRun[1]);
    baselineGc0+=(long)baselineRun[2];currentGc0+=(long)currentRun[2];baselineMono=Math.Max(baselineMono,(long)baselineRun[3]);currentMono=Math.Max(currentMono,(long)currentRun[3]);
    detail.Add("run "+(run+1)+" order="+(baselineFirst?"baseline,current":"current,baseline")+" baselineMedianUs="+Number(baselineRun[0],"F3")+" baselineMeanUs="+Number(baselineRun[1],"F3")+" baselineGc0="+baselineRun[2]+" baselineMonoGrowth="+baselineRun[3]+" currentMedianUs="+Number(currentRun[0],"F3")+" currentMeanUs="+Number(currentRun[1],"F3")+" currentGc0="+currentRun[2]+" currentMonoGrowth="+currentRun[3]);
}
// Synthetic lanes are renderer-less and owned: any native write would have thrown, and ownership must be exactly what was set up.
baselineProbe=baseline.probe();currentProbe=current.probe();
if(baselineProbe[2]!=0||currentProbe[2]!=0||baselineProbe[3]!=lanes||currentProbe[3]!=lanes)throw new Exception("Root consume perf: workload changed native writes or ownership (StateWrites baseline "+baselineProbe[2]+", current "+currentProbe[2]+"; owned baseline "+baselineProbe[3]+", current "+currentProbe[3]+")");
double baselineMedian=MedianOf(baselineMedians),currentMedian=MedianOf(currentMedians),ratio=currentMedian/baselineMedian,meanRatio=MedianOf(currentMeans)/MedianOf(baselineMeans);
bool pass=ratio<=limit&&currentGc0==0&&currentMono<=0;
var result="ROOT_CONSUME_PERF ratio="+Number(ratio,"F4")+" baselineMedianUs="+Number(baselineMedian,"F3")+" currentMedianUs="+Number(currentMedian,"F3")+" gc0Delta="+currentGc0+" monoGrowth="+currentMono+" result="+(pass?"PASS":"FAIL")
    +"\nentry=VisibilityEngine.ConsumeRetained (not PreCull: no camera wrapper, policy syncs, ring selection or Stale check) lanes="+lanes+" changedLanesPerConsume="+(clusters*clusterLength)+" consumes="+consumes+" runs="+runs+" warmupConsumes="+warmupConsumes+" limit="+Number(limit,"F2")+" changedRenderers="+currentProbe[0]+" scanPath="+currentProbe[1]+" identical="+(identical?1:0)+" baseline="+baselineSha.Substring(0,8)+" current="+currentSha.Substring(0,8)
    +"\n"+string.Join("\n",detail)
    +"\nmedianOfMeansRatio="+Number(meanRatio,"F4")+" baselineGc0Delta="+baselineGc0+" baselineMonoGrowth="+baselineMono+" seconds="+Number(wall.Elapsed.TotalSeconds,"F1")
    +"\nratio is the median over "+runs+" per-run medians (per-consume time = contiguous batch ticks / "+batchSize+", current/baseline; one sample per "+batchSize+" consumes, "+batches+" samples per run); gc0Delta sums and monoGrowth maxes over the current runs only. identical=1 validates the harness only and is not equivalence or performance evidence. Editor CPU microbenchmark on synthetic packed data: no frame-time or client-performance claim.";
System.IO.File.WriteAllText("@@OUT@@/root-consume-perf.txt",result);
return result;
