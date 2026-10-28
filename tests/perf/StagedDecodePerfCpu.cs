// AUTHOR-ONLY CPU bridge microbenchmark. Primary runs after correctness fixtures.
// Times ONLY actual decoder calls; no GPU, renderer/classification or FPS claim.
EditorApplication.isPaused=true;
const string root="@@OUT@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
const int count=406000,snapshotCount=16,warmRounds=3,measuredRounds=9,seed=781123;
int words=(count+3)/4,groups=(words+31)/32;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
string dll="@@BIN@@/FuckThisCulling.dll";byte[] dllBytes=System.IO.File.ReadAllBytes(dll);var assembly=Assembly.Load(dllBytes);var type=assembly.GetType("FuckThisCulling.VisibilityDeltaCache",true);
string sha;using(var hash=System.Security.Cryptography.SHA256.Create())sha=BitConverter.ToString(hash.ComputeHash(dllBytes)).Replace("-","");
// Some Editor Mono builds return0 for this API. Establish availability outside
// timing with a retained allocation; unsupported0 is not an allocation result.
long probeBefore=GC.GetAllocatedBytesForCurrentThread();var allocationProbe=new byte[8192];long allocationProbeDelta=GC.GetAllocatedBytesForCurrentThread()-probeBefore;GC.KeepAlive(allocationProbe);bool allocationAvailable=allocationProbeDelta>=8192;
object Call(object cache,string name,params object[] args)=>type.GetMethod(name,flags).Invoke(cache,args);
T Field<T>(object cache,string name)=>(T)type.GetField(name,flags).GetValue(cache);
Func<int> Getter(object cache,string name)=>(Func<int>)Delegate.CreateDelegate(typeof(Func<int>),cache,type.GetProperty(name,flags).GetGetMethod(true));
// Every adapter is compiled BEFORE warmup. The timed invocation contains no
// reflection, closures created per call, allocations, CSV generation or assertions.
Func<uint[],int,int,int,int,bool> Adapter(object cache,int n,bool gpu)
{
    var p=System.Linq.Expressions.Expression.Parameter(typeof(uint[]),"packet");var f=System.Linq.Expressions.Expression.Parameter(typeof(int),"first");var c=System.Linq.Expressions.Expression.Parameter(typeof(int),"count");var m=System.Linq.Expressions.Expression.Parameter(typeof(int),"mask");var s=System.Linq.Expressions.Expression.Parameter(typeof(int),"stride");var target=System.Linq.Expressions.Expression.Constant(cache,type);System.Linq.Expressions.Expression body;
    if(n>1)body=System.Linq.Expressions.Expression.Call(target,type.GetMethod("UpdateRange",flags),p,f,c,m,s);
    else if(gpu)body=System.Linq.Expressions.Expression.Call(target,type.GetMethod("UpdateGpuMask",flags),p,m,System.Linq.Expressions.Expression.Constant(4));
    else body=System.Linq.Expressions.Expression.Block(System.Linq.Expressions.Expression.Call(target,type.GetMethod("Update",flags),p,System.Linq.Expressions.Expression.Constant(4)),System.Linq.Expressions.Expression.Constant(false));
    return System.Linq.Expressions.Expression.Lambda<Func<uint[],int,int,int,int,bool>>(body,p,f,c,m,s).Compile();
}
Action<int,int,int> Repairs(object cache,int n)
{
    var f=System.Linq.Expressions.Expression.Parameter(typeof(int),"first");var c=System.Linq.Expressions.Expression.Parameter(typeof(int),"count");var s=System.Linq.Expressions.Expression.Parameter(typeof(int),"stride");var target=System.Linq.Expressions.Expression.Constant(cache,type);var body=n==1?System.Linq.Expressions.Expression.Call(target,type.GetMethod("AdvanceGpuRepairs",flags)):System.Linq.Expressions.Expression.Call(target,type.GetMethod("AdvanceGpuRepairsRange",flags),f,c,s);return System.Linq.Expressions.Expression.Lambda<Action<int,int,int>>(body,f,c,s).Compile();
}
// Four fixed-seed disjoint 128-word sets driven by the cyclic 4-bit Gray code:
// every adjacent snapshot (including15->0) changes EXACTLY128 packed words/512
// renderer lanes, evenly scattered by ordinal rather than spatial information.
var random=new System.Random(seed);var chosen=new HashSet<int>();var cohorts=new int[4][];for(int bit=0;bit<4;bit++){cohorts[bit]=new int[128];for(int i=0;i<128;i++){int w;do{w=random.Next(words);}while(!chosen.Add(w));cohorts[bit][i]=w;}}
var raw=new uint[snapshotCount][];for(int shot=0;shot<snapshotCount;shot++){raw[shot]=new uint[words];int gray=shot^(shot>>1);for(int bit=0;bit<4;bit++)if((gray&(1<<bit))!=0)foreach(int w in cohorts[bit])raw[shot][w]=0x01010101u;}
var packets=new uint[4][][][];var firsts=new int[4][];var lengths=new int[4][];
for(int n=1;n<=4;n++)
{
    packets[n-1]=new uint[snapshotCount][][];firsts[n-1]=new int[n];lengths[n-1]=new int[n];
    for(int slice=0;slice<n;slice++){firsts[n-1][slice]=slice*32;for(int group=slice;group<groups;group+=n)lengths[n-1][slice]+=Math.Min(32,words-group*32);}
    for(int shot=0;shot<snapshotCount;shot++){packets[n-1][shot]=new uint[n][];int previous=(shot+snapshotCount-1)%snapshotCount,dirty=0;for(int w=0;w<words;w++)if(raw[shot][w]!=raw[previous][w])dirty++;if(dirty!=128)throw new Exception("Invalid fixed workload dirty count "+dirty);
        for(int slice=0;slice<n;slice++){int length=lengths[n-1][slice],maskOffset=5+length;var packet=new uint[maskOffset+(length+31)/32];for(int local=0;local<length;local++){int w=firsts[n-1][slice]+(local/32)*32*n+(local&31);packet[4+local]=raw[shot][w];if(raw[shot][w]!=raw[previous][w])packet[maskOffset+local/32]|=1u<<(local&31);}packets[n-1][shot][slice]=packet;}
    }
}
var configs=new List<(int n,bool gpu,Func<uint[],int,int,int,int,bool> decode,Action<int,int,int> repair,Func<int> changed,Func<int> rawChanged,uint[] canonical,int[] frustum,List<long> calls,List<long>[] slices,List<long> cycles,long[] gc)>();
for(int mode=0;mode<2;mode++)for(int n=1;n<=4;n++)
{
    var cache=Activator.CreateInstance(type,flags,null,new object[]{count},null);Call(cache,"EnableActionFiltering");Call(cache,"SetTinyHoleFiltering",true);var configure=(Action<int,byte,bool>)Delegate.CreateDelegate(typeof(Action<int,byte,bool>),cache,type.GetMethod("Configure",flags));for(int i=0;i<count;i++)configure(i,(byte)(i%3),true);Call(cache,"PrimeOutside");
    var decode=Adapter(cache,n,mode==1);var repair=Repairs(cache,n);var zero=new uint[4+words];Call(cache,"Update",zero,4);Call(cache,"AdvanceGpuRepairs"); // all0 baseline outside every timed span
    var perSlice=new List<long>[n];for(int slice=0;slice<n;slice++)perSlice[slice]=new List<long>(measuredRounds*snapshotCount);
    configs.Add((n,mode==1,decode,repair,Getter(cache,"ChangedCount"),Getter(cache,"RawChangedCount"),Field<uint[]>(cache,"previousWords"),Field<int[]>(cache,"FrustumCounts"),new List<long>(measuredRounds*snapshotCount*n),perSlice,new List<long>(measuredRounds*snapshotCount),new long[4]));
}
var expectedFrustum=new[]{(count+2)/3,(count+1)/3,count/3};int parityChecks=0;
for(int round=-warmRounds;round<measuredRounds;round++)for(int mode=0;mode<2;mode++)for(int position=0;position<4;position++)
{
    int n=(position+round+warmRounds)%4+1;var config=configs[mode*4+n-1];
    for(int shot=0;shot<snapshotCount;shot++)
    {
        long cycleTicks=0;int actions=0,rawActions=0;
        for(int slice=0;slice<n;slice++)
        {
            var packet=packets[n-1][shot][slice];int first=firsts[n-1][slice],length=lengths[n-1][slice],mask=config.gpu?5+length:-1;long allocated=GC.GetAllocatedBytesForCurrentThread();int gc0=GC.CollectionCount(0),gc1=GC.CollectionCount(1),gc2=GC.CollectionCount(2);
            long start=System.Diagnostics.Stopwatch.GetTimestamp();config.decode(packet,first,length,mask,n);long elapsed=System.Diagnostics.Stopwatch.GetTimestamp()-start;
            long allocationDelta=GC.GetAllocatedBytesForCurrentThread()-allocated;int d0=GC.CollectionCount(0)-gc0,d1=GC.CollectionCount(1)-gc1,d2=GC.CollectionCount(2)-gc2;
            if(round>=0){config.calls.Add(elapsed);config.slices[slice].Add(elapsed);config.gc[0]+=allocationDelta;config.gc[1]+=d0;config.gc[2]+=d1;config.gc[3]+=d2;}cycleTicks+=elapsed;actions+=config.changed();rawActions+=config.rawChanged();config.repair(first,length,n);
        }
        // End-cycle canonical/frustum/action parity is intentionally OUTSIDE
        // timing, across every word and lane represented by all decoder slices.
        for(int w=0;w<words;w++)if(config.canonical[w]!=raw[shot][w])throw new Exception("Canonical parity N="+n+" GPU="+config.gpu+" round="+round+" snapshot="+shot+" word="+w);for(int kind=0;kind<3;kind++)if(config.frustum[kind]!=expectedFrustum[kind])throw new Exception("Frustum parity N="+n+" kind="+kind);
        int expectedActions=round==-warmRounds&&shot==0?0:512;if(actions!=expectedActions||rawActions!=expectedActions)throw new Exception("Action aggregate parity N="+n+" GPU="+config.gpu+" round="+round+" snapshot="+shot+" action="+actions+" raw="+rawActions+" expected="+expectedActions);parityChecks++;if(round>=0)config.cycles.Add(cycleTicks);
    }
}
double Ms(long ticks)=>ticks*1000.0/System.Diagnostics.Stopwatch.Frequency;
string Stats(List<long> values){var sorted=values.OrderBy(x=>x).ToArray();double mean=values.Average(x=>(double)x)*1000.0/System.Diagnostics.Stopwatch.Frequency;return "samples="+values.Count+" meanMs="+mean.ToString("F6",System.Globalization.CultureInfo.InvariantCulture)+" p95Ms="+Ms(sorted[(int)Math.Ceiling(sorted.Length*.95)-1]).ToString("F6",System.Globalization.CultureInfo.InvariantCulture);}
string stamp=DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff");var lines=new List<string>{"STAGED_DECODE_PERF_CPU_COMPLETE utc="+stamp+" dllSHA256="+sha+" dllMVID="+assembly.ManifestModule.ModuleVersionId,"CPU decoder-only synthetic microbenchmark; no GPU/MainThread renderer/classification timing, no FPS or timing acceptance assertion.","count="+count+" packedWords="+words+" maskGroups="+groups+" snapshots="+snapshotCount+" changedWordsPerSnapshot=128 changedLanesPerSnapshot=512 seed="+seed+" warmRounds="+warmRounds+" measuredRounds="+measuredRounds+" parityChecks="+parityChecks,"Fixed-seed disjoint ordinal sets, cyclic Gray-code raw0/raw1 reason0 snapshots; all eligibility/kinds configured once, tiny filtering on, PrimeOutside then all0 baseline before timing; N order rotates each round; N1 full APIs, N2..4 interleaved groupStride=N; repairs advance outside timing per corresponding full/range API. GC allocations/collections accumulated only around decoder invocation; other-thread GC may contribute collections."};
lines.Add("allocationAvailable="+allocationAvailable.ToString().ToLowerInvariant()+" allocationPositiveControlBytes=8192 allocationPositiveControlDelta="+allocationProbeDelta+"; allocatedBytes=-1 means unavailable, not measured zero; GC collection deltas remain separately reported.");
foreach(var config in configs){string label="N="+config.n+" mode="+(config.gpu?"GPU_MASK":"CPU_LINEAR");lines.Add(label+" PER_CALL "+Stats(config.calls));lines.Add(label+" SUM_PER_LOGICAL_CYCLE "+Stats(config.cycles)+" allocatedBytes="+(allocationAvailable?config.gc[0]:-1)+" gc0="+config.gc[1]+" gc1="+config.gc[2]+" gc2="+config.gc[3]);for(int slice=0;slice<config.n;slice++)lines.Add(label+" cohort="+slice+" firstWord="+firsts[config.n-1][slice]+" localWords="+lengths[config.n-1][slice]+" stride="+config.n+" "+Stats(config.slices[slice]));}
System.IO.Directory.CreateDirectory(root);string evidence=root+"/staged-decode-perf-cpu-"+stamp+".txt";System.IO.File.WriteAllLines(evidence,lines);return string.Join("\n",lines)+"\nEvidence="+evidence;
