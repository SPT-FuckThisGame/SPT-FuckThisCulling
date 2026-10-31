using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace FuckThisCulling.NativeProfile
{
    internal sealed record JitProcessIdentity(int ProcessId,DateTimeOffset? ProcessStartUtc);
    internal sealed record JitTraceIdentity(int ProcessId,string ImageName,DateTimeOffset FirstSampleUtc,DateTimeOffset LastSampleUtc);
    internal sealed record JitSymbol(ulong Address,ulong CodeStart,ulong CodeSize,string Name);

    // Offline, process-specific symbols. Exact misses deliberately mask range matches.
    internal sealed class JitSymbolMap
    {
        const string Header="address\tstatus\tcodeStart\tcodeSize\tnameBase64";
        static readonly UTF8Encoding StrictUtf8=new UTF8Encoding(false,true);
        static readonly string[] UtcFormats={"yyyy-MM-dd'T'HH:mm:ss'Z'","yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"};
        readonly JitSymbol[] ranges;
        internal string RequestId{get;}
        internal JitProcessIdentity Identity{get;}
        internal JitTraceIdentity TraceIdentity{get;}
        internal IReadOnlyDictionary<ulong,JitSymbol> Records{get;}

        JitSymbolMap(string requestId,JitProcessIdentity identity,JitTraceIdentity traceIdentity,Dictionary<ulong,JitSymbol> records,JitSymbol[] ranges)
        {
            RequestId=requestId;Identity=identity;TraceIdentity=traceIdentity;
            Records=new ReadOnlyDictionary<ulong,JitSymbol>(records);
            this.ranges=ranges;
        }

        internal void ValidateIdentity(JitTraceIdentity captured)
        {
            if(captured==null)throw new InvalidDataException("Captured JIT trace identity is absent.");
            if(captured.ProcessId!=Identity.ProcessId)
                throw new InvalidDataException("JIT sidecar process ID does not match the captured process.");
            if(!string.Equals(captured.ImageName,TraceIdentity.ImageName,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("JIT sidecar image name does not match the captured process.");
            if(captured.FirstSampleUtc!=TraceIdentity.FirstSampleUtc||captured.LastSampleUtc!=TraceIdentity.LastSampleUtc)
                throw new InvalidDataException("JIT sidecar sample interval does not match the captured trace.");
            if(!Identity.ProcessStartUtc.HasValue||Identity.ProcessStartUtc.Value>=captured.FirstSampleUtc)
                throw new InvalidDataException("JIT resolver process must have started before the trace's first sample.");
        }

        internal JitSymbol Lookup(ulong address)
        {
            if(Records.TryGetValue(address,out var exact))return exact;
            int low=0,high=ranges.Length-1;
            while(low<=high)
            {
                int middle=low+(high-low)/2;
                var symbol=ranges[middle];
                if(address<symbol.CodeStart)high=middle-1;
                else if(address-symbol.CodeStart>=symbol.CodeSize)low=middle+1;
                else return symbol;
            }
            return null;
        }

        internal static JitSymbolMap Parse(IEnumerable<string> lines)
        {
            ArgumentNullException.ThrowIfNull(lines);
            using var input=lines.GetEnumerator();
            int lineNumber=0;
            string Next()
            {
                if(!input.MoveNext())throw new InvalidDataException("Incomplete JIT symbol sidecar.");
                lineNumber++;
                return input.Current??throw new InvalidDataException("Null JIT sidecar line "+lineNumber+".");
            }
            if(Next()!="#ftc-jit-symbols-v1")throw new InvalidDataException("Expected JIT symbol sidecar v1.");
            var metadata=new Dictionary<string,string>(StringComparer.Ordinal);
            string line;
            while((line=Next())!=Header)
            {
                int separator=line.IndexOf('=');
                if(!line.StartsWith("#",StringComparison.Ordinal)||separator<=1)
                    throw new InvalidDataException("Invalid JIT sidecar metadata or header on line "+lineNumber+".");
                string key=line.Substring(1,separator-1),value=line.Substring(separator+1);
                if(key!="requestId"&&key!="processId"&&key!="processStartUtc"&&key!="capturedUtc"&&key!="domain"&&
                    key!="imageName"&&key!="firstSampleUtc"&&key!="lastSampleUtc")
                    throw new InvalidDataException("Unknown JIT sidecar metadata: "+key+".");
                if(!metadata.TryAdd(key,value))throw new InvalidDataException("Duplicate JIT sidecar metadata: "+key+".");
            }
            if(metadata.Count!=8)throw new InvalidDataException("Missing required JIT sidecar metadata.");
            string requestId=metadata["requestId"];
            if(requestId.Length!=32||!Guid.TryParseExact(requestId,"N",out _))throw new InvalidDataException("JIT sidecar requestId must be a GUID in N form.");
            if(!int.TryParse(metadata["processId"],NumberStyles.None,CultureInfo.InvariantCulture,out int pid)||pid<=0)
                throw new InvalidDataException("JIT sidecar processId must be positive.");
            var identity=new JitProcessIdentity(pid,ParseUtc(metadata["processStartUtc"],"processStartUtc"));
            string imageName=metadata["imageName"];
            if(string.IsNullOrWhiteSpace(imageName)||imageName=="."||imageName==".."||
                imageName.Any(c=>c=='/'||c=='\\'||c==':'||char.IsControl(c)))
                throw new InvalidDataException("JIT sidecar imageName must be a nonempty filename.");
            var traceIdentity=new JitTraceIdentity(pid,imageName,ParseUtc(metadata["firstSampleUtc"],"firstSampleUtc"),
                ParseUtc(metadata["lastSampleUtc"],"lastSampleUtc"));
            if(traceIdentity.FirstSampleUtc>traceIdentity.LastSampleUtc)
                throw new InvalidDataException("JIT sidecar sample interval is reversed.");
            if(identity.ProcessStartUtc.Value>=traceIdentity.FirstSampleUtc)
                throw new InvalidDataException("JIT resolver process must have started before the trace's first sample.");
            ParseUtc(metadata["capturedUtc"],"capturedUtc");
            ParseAddress(metadata["domain"],"domain");
            var records=new Dictionary<ulong,JitSymbol>();
            while(input.MoveNext())
            {
                lineNumber++;
                line=input.Current;
                if(line==null)throw new InvalidDataException("Null JIT sidecar line "+lineNumber+".");
                var fields=line.Split('\t');
                if(fields.Length!=5)throw new InvalidDataException("Expected five JIT symbol columns on line "+lineNumber+".");
                ulong address=ParseAddress(fields[0],"address");
                JitSymbol symbol=null;
                if(fields[1]=="miss")
                {
                    if(fields[2].Length!=0||fields[3].Length!=0||fields[4].Length!=0)
                        throw new InvalidDataException("JIT miss must have empty code and name fields on line "+lineNumber+".");
                }
                else if(fields[1]=="ok")
                {
                    ulong start=ParseAddress(fields[2],"codeStart");
                    if(!ulong.TryParse(fields[3],NumberStyles.None,CultureInfo.InvariantCulture,out ulong size)||size==0)
                        throw new InvalidDataException("JIT codeSize must be a positive decimal integer on line "+lineNumber+".");
                    if(size>ulong.MaxValue-start||address<start||address-start>=size)
                        throw new InvalidDataException("Invalid or noncontaining JIT code range on line "+lineNumber+".");
                    string name;
                    try
                    {
                        byte[] bytes=Convert.FromBase64String(fields[4]);
                        if(Convert.ToBase64String(bytes)!=fields[4])
                            throw new FormatException("Noncanonical base64.");
                        name=StrictUtf8.GetString(bytes);
                    }
                    catch(Exception error) when(error is FormatException||error is DecoderFallbackException)
                    {
                        throw new InvalidDataException("Invalid base64 UTF-8 JIT name on line "+lineNumber+".",error);
                    }
                    if(name.Length==0)throw new InvalidDataException("An empty JIT name must be a miss on line "+lineNumber+".");
                    symbol=new JitSymbol(address,start,size,name);
                }
                else throw new InvalidDataException("Unknown JIT symbol status on line "+lineNumber+".");
                if(!records.TryAdd(address,symbol))
                    throw new InvalidDataException("Duplicate requested JIT address on line "+lineNumber+".");
            }
            var sorted=records.Values.Where(s=>s!=null).OrderBy(s=>s.CodeStart).ThenBy(s=>s.CodeSize).ToArray();
            var ranges=new List<JitSymbol>(sorted.Length);
            foreach(var symbol in sorted)
            {
                if(ranges.Count>0)
                {
                    var previous=ranges[ranges.Count-1];
                    if(previous.CodeStart==symbol.CodeStart&&previous.CodeSize==symbol.CodeSize&&previous.Name==symbol.Name)continue;
                    if(symbol.CodeStart-previous.CodeStart<previous.CodeSize)
                        throw new InvalidDataException("Overlapping or conflicting JIT code ranges.");
                }
                ranges.Add(symbol);
            }
            return new JitSymbolMap(requestId,identity,traceIdentity,records,ranges.ToArray());
        }

        static DateTimeOffset ParseUtc(string value,string field)
        {
            bool validShape=value.Length==20||(value.Length>=22&&value.Length<=28&&value[19]=='.');
            if(!validShape||!value.EndsWith("Z",StringComparison.Ordinal)||
                !DateTimeOffset.TryParseExact(value,UtcFormats,CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var utc))
                throw new InvalidDataException("JIT sidecar "+field+" must be an ISO UTC timestamp ending in Z.");
            return utc;
        }

        static ulong ParseAddress(string value,string field)
        {
            if(value.Length!=18||!value.StartsWith("0x",StringComparison.Ordinal)||
                !ulong.TryParse(value.AsSpan(2),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out ulong address)||address==0)
                throw new InvalidDataException("JIT sidecar "+field+" must be a nonzero 0x address with 16 hex digits.");
            return address;
        }
    }

    // Pure aggregation over already-symbolized CPU samples. No TraceProcessor types, so
    // the unit tests link this file directly and the ETL adapter stays replaceable.
    internal sealed record Sample(DateTimeOffset Time,int ThreadId,double WeightMs,string[] Functions,string[] Modules);
    internal sealed record Arm(string Label,bool Completed,bool Paused,DateTimeOffset Start,DateTimeOffset? WarmupEnd,DateTimeOffset End)
    {
        internal bool Eligible=>Completed&&!Paused&&WarmupEnd.HasValue&&End>WarmupEnd.Value;
        internal double Seconds=>WarmupEnd.HasValue?(End-WarmupEnd.Value).TotalSeconds:0;
        internal bool Contains(DateTimeOffset time)=>WarmupEnd.HasValue&&time>=WarmupEnd.Value&&time<End;
        internal bool IsD=>Label.StartsWith("D",StringComparison.Ordinal);
    }
    internal sealed record Bucket(string Name,Regex Pattern);

    internal sealed class ScopeStats
    {
        internal double Seconds,TotalMs;
        internal readonly Dictionary<string,double> BucketMs=new Dictionary<string,double>(StringComparer.Ordinal);
        internal readonly Dictionary<string,double> ExclusiveMs=new Dictionary<string,double>(StringComparer.Ordinal);
        internal readonly Dictionary<string,double> InclusiveMs=new Dictionary<string,double>(StringComparer.Ordinal);
        internal double PerSecond(double ms)=>Seconds>0?ms/Seconds:double.NaN;
        internal double TotalPerSecond=>PerSecond(TotalMs);
        internal double BucketPerSecond(string bucket)=>PerSecond(BucketMs.TryGetValue(bucket,out var ms)?ms:0);
        internal double BucketShare(string bucket)=>TotalMs>0?(BucketMs.TryGetValue(bucket,out var ms)?ms:0)/TotalMs:double.NaN;
        internal double InclusivePerSecond(string function)=>PerSecond(InclusiveMs.TryGetValue(function,out var ms)?ms:0);
    }
    internal sealed class ArmStats
    {
        internal Arm Arm;
        internal ScopeStats Main=new ScopeStats(),All=new ScopeStats();
        internal ScopeStats Scope(bool main)=>main?Main:All;
    }
    internal sealed record CompareRow(string Scope,string Kind,string Name,double AMean,double DMean,double Delta,double DShare);
    internal sealed record PairRow(string Scope,string Pair,string Name,double A,double D,double Delta,int Sign);
    internal sealed class ProfileReport
    {
        internal int MainThread=-1;
        internal readonly List<ArmStats> Arms=new List<ArmStats>();
        internal readonly List<string> Warnings=new List<string>();
        internal readonly List<CompareRow> Compare=new List<CompareRow>();
        internal readonly List<PairRow> Pairs=new List<PairRow>();
    }

    internal sealed class FullTreeNode
    {
        internal readonly string Name;
        internal readonly double[] InclusiveMs=new double[2],SelfMs=new double[2];
        internal readonly Dictionary<string,FullTreeNode> Children=new Dictionary<string,FullTreeNode>(StringComparer.Ordinal);
        internal int PrunedNodes;
        internal FullTreeNode(string name){Name=name;}
    }

    internal sealed class FullBreakdownReport
    {
        internal readonly FullTreeNode Root=new FullTreeNode("(main thread)");
        internal long AFrames,DFrames;
        internal readonly Dictionary<(string Category,string Name),double[]> Leaves=new Dictionary<(string Category,string Name),double[]>();
        internal readonly Dictionary<(string Phase,string Category,string Name),double[]> PhaseLeaves=new Dictionary<(string Phase,string Category,string Name),double[]>();
        internal readonly Dictionary<string,double[]> Categories=new Dictionary<string,double[]>(StringComparer.Ordinal);
        internal readonly Dictionary<string,double[]> Phases=new Dictionary<string,double[]>(StringComparer.Ordinal);
        internal readonly double[] TotalMs=new double[2];
    }

    internal sealed class CoverageReport
    {
        internal readonly int[] Counts=new int[4];
        internal int DistinctFunctions,TailCount;
        internal double TailMs;
    }

    internal static class ProfileAggregation
    {
        internal const string UnityPlayerModule="UnityPlayer.dll";
        internal const string TotalName="(total)";
        internal const int TopFunctions=200;
        static readonly Regex PlayerLoop=new Regex("PlayerLoop",RegexOptions.CultureInvariant);
        static readonly Regex WaitOrSync=new Regex("Wait|Sleep|DelayExecution|CriticalSection|SRWLock|ConditionVariable|WakeByAddress|SignalAndWait|SetEvent|ResetEvent|PulseEvent|ReleaseSemaphore|ReleaseMutex|AcquireResource|ReleaseResource|RunOnce|YieldExecution|SwitchToThread",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);

        // Samples are leaf-first. A Unity image without a resolved function is not
        // named Unity work, and a module-less leaf is the managed/JIT category.
        internal static string ClassifyLeaf(Sample sample)
        {
            if(sample.Modules.Length==0&&sample.Functions.Length==0)return "other:unknown";
            string module=sample.Modules.Length>0?sample.Modules[0]:null;
            string function=sample.Functions.Length>0?sample.Functions[0]:null;
            if(string.IsNullOrWhiteSpace(module))return "managed-jit";
            if(string.Equals(module,UnityPlayerModule,StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrWhiteSpace(function))return "UnityPlayer";
            if(string.Equals(module,"mono-2.0-bdwgc.dll",StringComparison.OrdinalIgnoreCase))return "mono-runtime";
            if(IsKernelModule(module)||
               ((string.Equals(module,"ntdll.dll",StringComparison.OrdinalIgnoreCase)||
                 string.Equals(module,"KernelBase.dll",StringComparison.OrdinalIgnoreCase)||
                 string.Equals(module,"kernel32.dll",StringComparison.OrdinalIgnoreCase))&&
                !string.IsNullOrWhiteSpace(function)&&WaitOrSync.IsMatch(function)))return "kernel/wait";
            if(module.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)&&
               (string.Equals(module,"d3d11.dll",StringComparison.OrdinalIgnoreCase)||
                string.Equals(module,"dxgi.dll",StringComparison.OrdinalIgnoreCase)||
                module.StartsWith("nv",StringComparison.OrdinalIgnoreCase)||
                module.StartsWith("amd",StringComparison.OrdinalIgnoreCase)||
                module.StartsWith("ig",StringComparison.OrdinalIgnoreCase)))return "graphics-driver";
            return "other:"+module;
        }

        static bool IsKernelModule(string module)
            =>module.EndsWith(".sys",StringComparison.OrdinalIgnoreCase)||
              string.Equals(module,"ntoskrnl.exe",StringComparison.OrdinalIgnoreCase)||
              string.Equals(module,"ntkrnlmp.exe",StringComparison.OrdinalIgnoreCase)||
              string.Equals(module,"ntkrnlpa.exe",StringComparison.OrdinalIgnoreCase)||
              string.Equals(module,"ntkrpamp.exe",StringComparison.OrdinalIgnoreCase)||
              string.Equals(module,"hal.dll",StringComparison.OrdinalIgnoreCase);

        // Pick one phase: the innermost matching frame, then the first configured
        // regex for that frame. Mono contributes only explicitly configured GC work.
        internal static string SelectPhase(Sample sample,IReadOnlyList<Bucket> phases)
        {
            int count=Math.Min(sample.Functions.Length,sample.Modules.Length);
            for(int i=0;i<count;i++)
            {
                string function=sample.Functions[i],module=sample.Modules[i];
                if(string.IsNullOrWhiteSpace(function))continue;
                bool unity=string.Equals(module,UnityPlayerModule,StringComparison.OrdinalIgnoreCase);
                bool mono=string.Equals(module,"mono-2.0-bdwgc.dll",StringComparison.OrdinalIgnoreCase);
                if(!unity&&!mono)continue;
                foreach(var phase in phases)
                    if((unity||(mono&&string.Equals(phase.Name,"GC",StringComparison.Ordinal)))&&phase.Pattern.IsMatch(function))
                        return phase.Name;
            }
            return "unattributed";
        }

        internal static double MsPerFrame(double ms,double seconds,long frameCount)
            =>seconds>0&&!double.IsInfinity(seconds)&&frameCount>0?ms/frameCount:double.NaN;

        // Most samples carrying any PlayerLoop frame; ties choose the lower thread id.
        internal static int SelectMainThread(IEnumerable<Sample> samples)
        {
            var counts=new Dictionary<int,long>();
            foreach(var sample in samples)
                if(sample.Functions.Any(f=>f!=null&&PlayerLoop.IsMatch(f)))
                    counts[sample.ThreadId]=(counts.TryGetValue(sample.ThreadId,out var n)?n:0)+1;
            int best=-1;long bestCount=0;
            foreach(var item in counts)
                if(item.Value>bestCount||(item.Value==bestCount&&item.Key<best)){best=item.Key;bestCount=item.Value;}
            return best;
        }

        internal static ProfileReport Analyze(IReadOnlyList<Sample> samples,IReadOnlyList<Arm> arms,IReadOnlyList<Bucket> buckets)
        {
            var report=new ProfileReport();
            foreach(var arm in arms)
            {
                if(arm.Eligible){report.Arms.Add(new ArmStats{Arm=arm});continue;}
                string why=!arm.Completed?"incomplete":arm.Paused?"paused":"no warm-up end";
                report.Warnings.Add("excluded arm "+arm.Label+" ("+why+")");
            }
            report.MainThread=SelectMainThread(samples);
            if(report.MainThread<0)report.Warnings.Add("no PlayerLoop frame found; main-thread scope is empty");
            foreach(var stats in report.Arms){stats.Main.Seconds=stats.All.Seconds=stats.Arm.Seconds;}
            var matched=new HashSet<string>(StringComparer.Ordinal);
            foreach(var sample in samples)
            {
                foreach(var stats in report.Arms)
                {
                    if(!stats.Arm.Contains(sample.Time))continue;
                    Accumulate(stats.All,sample,buckets,matched);
                    if(sample.ThreadId==report.MainThread)Accumulate(stats.Main,sample,buckets,matched);
                }
            }
            if(report.Arms.Count==0)return report;
            if(!report.Arms.Any(a=>a.Arm.IsD)||report.Arms.All(a=>a.Arm.IsD))report.Warnings.Add("A/D comparison needs at least one eligible arm of each mode");
            foreach(bool main in new[]{true,false})
            {
                string scope=main?"main":"all";
                var a=report.Arms.Where(x=>!x.Arm.IsD).Select(x=>x.Scope(main)).ToList();
                var d=report.Arms.Where(x=>x.Arm.IsD).Select(x=>x.Scope(main)).ToList();
                report.Compare.Add(Row(scope,"total",TotalName,a,d,s=>s.TotalPerSecond,s=>1d));
                foreach(var bucket in buckets)report.Compare.Add(Row(scope,"bucket",bucket.Name,a,d,s=>s.BucketPerSecond(bucket.Name),s=>s.BucketShare(bucket.Name)));
                var top=report.Arms.Select(x=>x.Scope(main)).SelectMany(s=>s.InclusiveMs.Select(kv=>(kv.Key,PerSecond:s.PerSecond(kv.Value))))
                    .GroupBy(x=>x.Key,StringComparer.Ordinal).Select(g=>(g.Key,Sum:g.Sum(x=>x.PerSecond)))
                    .OrderByDescending(x=>x.Sum).ThenBy(x=>x.Key,StringComparer.Ordinal).Take(TopFunctions).Select(x=>x.Key);
                foreach(var function in top)
                    report.Compare.Add(Row(scope,"function",function,a,d,s=>s.InclusivePerSecond(function),s=>s.TotalMs>0?(s.InclusiveMs.TryGetValue(function,out var ms)?ms:0)/s.TotalMs:double.NaN));
                // Pair A<n> with D<n>: the schedule A1,D1,D2,A2,... makes each pair adjacent.
                foreach(var dArm in report.Arms.Where(x=>x.Arm.IsD))
                {
                    string number=dArm.Arm.Label.Substring(1);
                    var aArm=report.Arms.FirstOrDefault(x=>!x.Arm.IsD&&x.Arm.Label.Substring(1)==number);
                    if(aArm==null||report.Arms.First(x=>x.Arm.Label==dArm.Arm.Label)!=dArm)continue;
                    string pair="A"+number+"/D"+number;
                    AddPair(report,scope,pair,TotalName,aArm.Scope(main).TotalPerSecond,dArm.Scope(main).TotalPerSecond);
                    foreach(var bucket in buckets)AddPair(report,scope,pair,bucket.Name,aArm.Scope(main).BucketPerSecond(bucket.Name),dArm.Scope(main).BucketPerSecond(bucket.Name));
                }
            }
            return report;
        }

        // Keep sampled milliseconds intact: the report's pooled frame counts are the
        // denominators, not an unweighted average of per-arm rates.
        internal static FullBreakdownReport BuildFullBreakdown(IReadOnlyList<Sample> samples,int main,
            IReadOnlyList<Arm> arms,IReadOnlyList<Bucket> phases,IReadOnlyDictionary<string,long> frameCounts,
            Func<Sample,string> managedLeafName)
        {
            var report=new FullBreakdownReport();
            var eligible=new List<Arm>();
            foreach(var arm in arms)
            {
                if(!arm.Eligible)continue;
                if(!frameCounts.TryGetValue(arm.Label,out var count)||count<=0)
                    throw new InvalidDataException("full breakdown requires a positive frame count for eligible arm "+arm.Label);
                eligible.Add(arm);
                if(arm.IsD)report.DFrames=checked(report.DFrames+count);
                else report.AFrames=checked(report.AFrames+count);
            }
            var threadRoots=new HashSet<FullTreeNode>();
            var dispatch=new HashSet<FullTreeNode>();
            foreach(var sample in samples)
            {
                if(sample.ThreadId!=main)continue;
                // Resolve a managed name at most once for an included sample.
                string leafName=null,category=null,phase=null;
                foreach(var arm in eligible)
                {
                    if(!arm.Contains(sample.Time))continue;
                    if(leafName==null)
                    {
                        int depth=Math.Max(sample.Functions.Length,sample.Modules.Length);
                        category=ClassifyLeaf(sample);
                        leafName=depth==0?"(unknown stack)":
                            string.IsNullOrWhiteSpace(FrameModule(sample,0))?
                                managedLeafName?.Invoke(sample):NativeFrameName(sample,0);
                        if(string.IsNullOrWhiteSpace(leafName))leafName="managed-jit (unresolved)";
                        phase=SelectPhase(sample,phases);
                    }
                    int pool=arm.IsD?1:0;
                    double weight=sample.WeightMs;
                    report.TotalMs[pool]+=weight;
                    AddWeight(report.Leaves,(category,leafName),pool,weight);
                    AddWeight(report.PhaseLeaves,(phase,category,leafName),pool,weight);
                    AddWeight(report.Categories,category,pool,weight);
                    AddWeight(report.Phases,phase,pool,weight);
                    AddFullStack(report.Root,sample,leafName,pool,weight,threadRoots,dispatch);
                }
            }
            CollapseFullTree(report.Root,true,threadRoots,dispatch);
            return report;
        }

        static string FrameModule(Sample sample,int index)=>index<sample.Modules.Length?sample.Modules[index]:null;
        static string NativeFrameName(Sample sample,int index)
        {
            string function=index<sample.Functions.Length?sample.Functions[index]:null;
            return !string.IsNullOrWhiteSpace(function)?function:FrameModule(sample,index)+"!?";
        }
        static void AddWeight<TKey>(Dictionary<TKey,double[]> map,TKey key,int pool,double weight)
        {
            if(!map.TryGetValue(key,out var values)){values=new double[2];map.Add(key,values);}
            values[pool]+=weight;
        }
        static void AddFullStack(FullTreeNode root,Sample sample,string leafName,int pool,double weight,
            HashSet<FullTreeNode> threadRoots,HashSet<FullTreeNode> dispatch)
        {
            root.InclusiveMs[pool]+=weight;
            var node=root;
            int depth=Math.Max(sample.Functions.Length,sample.Modules.Length);
            if(depth==0)
            {
                node=FullChild(node,"(unknown stack)");
                node.InclusiveMs[pool]+=weight;
            }
            for(int i=depth-1;i>=0;i--)
            {
                string module=FrameModule(sample,i),name;
                bool managed=string.IsNullOrWhiteSpace(module);
                if(managed)
                {
                    while(i>0&&string.IsNullOrWhiteSpace(FrameModule(sample,i-1)))i--;
                    name="[managed] "+(i==0?leafName:"(managed code)");
                }
                else name=NativeFrameName(sample,i);
                node=FullChild(node,name);
                node.InclusiveMs[pool]+=weight;
                if(!managed)
                {
                    if(string.Equals(module,"ntdll.dll",StringComparison.OrdinalIgnoreCase)||
                       string.Equals(module,"kernel32.dll",StringComparison.OrdinalIgnoreCase)||
                       name.EndsWith("RtlUserThreadStart",StringComparison.Ordinal)||
                       name.EndsWith("BaseThreadInitThunk",StringComparison.Ordinal))
                        threadRoots.Add(node);
                    if(string.Equals(module,UnityPlayerModule,StringComparison.OrdinalIgnoreCase)&&
                       name.Contains("PlayerLoop")&&!IsCanonicalPlayerLoop(name))dispatch.Add(node);
                }
            }
            node.SelfMs[pool]+=weight;
        }
        static bool IsCanonicalPlayerLoop(string name)
        {
            int paren=name.IndexOf('(');
            string symbol=(paren<0?name:name.Substring(0,paren)).TrimEnd();
            return symbol=="PlayerLoop"||symbol.EndsWith("!PlayerLoop",StringComparison.Ordinal);
        }
        static FullTreeNode FullChild(FullTreeNode parent,string name)
        {
            if(!parent.Children.TryGetValue(name,out var child))
            {child=new FullTreeNode(name);parent.Children.Add(name,child);}
            return child;
        }
        static void CollapseFullTree(FullTreeNode node,bool rootChain,HashSet<FullTreeNode> threadRoots,HashSet<FullTreeNode> dispatch)
        {
            var children=node.Children.Values.ToArray();
            node.Children.Clear();
            foreach(var original in children)
            {
                bool threadChain=rootChain&&threadRoots.Contains(original);
                CollapseFullTree(original,threadChain,threadRoots,dispatch);
                var child=original;
                while(child.Children.Count==1&&((rootChain&&threadRoots.Contains(child))||dispatch.Contains(child)))
                {
                    var next=child.Children.Values.First();
                    for(int pool=0;pool<2;pool++)
                    {
                        next.InclusiveMs[pool]+=child.SelfMs[pool];
                        next.SelfMs[pool]+=child.SelfMs[pool];
                    }
                    child=next;
                }
                if(node.Children.TryGetValue(child.Name,out var existing))MergeFullTree(existing,child);
                else node.Children.Add(child.Name,child);
            }
        }
        static void MergeFullTree(FullTreeNode target,FullTreeNode source)
        {
            for(int pool=0;pool<2;pool++)
            {target.InclusiveMs[pool]+=source.InclusiveMs[pool];target.SelfMs[pool]+=source.SelfMs[pool];}
            target.PrunedNodes+=source.PrunedNodes;
            foreach(var child in source.Children.Values)
            {
                if(target.Children.TryGetValue(child.Name,out var existing))MergeFullTree(existing,child);
                else target.Children.Add(child.Name,child);
            }
        }

        internal static FullTreeNode PruneFullTree(FullTreeNode root,long aFrames,long dFrames,double threshold=.02)
        {
            var copy=new FullTreeNode(root.Name){PrunedNodes=root.PrunedNodes};
            Array.Copy(root.InclusiveMs,copy.InclusiveMs,2);
            Array.Copy(root.SelfMs,copy.SelfMs,2);
            int removed=0;
            var remainder=new double[2];
            foreach(var child in root.Children.Values)
            {
                double a=aFrames>0?child.InclusiveMs[0]/aFrames:0;
                double d=dFrames>0?child.InclusiveMs[1]/dFrames:0;
                if(a<threshold&&d<threshold)
                {
                    removed+=FullNodeCount(child);
                    for(int pool=0;pool<2;pool++)remainder[pool]+=child.InclusiveMs[pool];
                }
                else copy.Children.Add(child.Name,PruneFullTree(child,aFrames,dFrames,threshold));
            }
            if(removed>0)
            {
                var other=new FullTreeNode("(other, "+removed.ToString(CultureInfo.InvariantCulture)+" nodes)"){PrunedNodes=removed};
                for(int pool=0;pool<2;pool++)other.InclusiveMs[pool]=other.SelfMs[pool]=remainder[pool];
                if(copy.Children.TryGetValue(other.Name,out var existing))MergeFullTree(existing,other);
                else copy.Children.Add(other.Name,other);
            }
            return copy;
        }
        static int FullNodeCount(FullTreeNode node)
            =>node.PrunedNodes>0?node.PrunedNodes:1+node.Children.Values.Sum(FullNodeCount);

        internal static CoverageReport CumulativeCoverage(IEnumerable<double> descendingMs,double totalMs)
        {
            var weights=descendingMs.OrderByDescending(ms=>ms).ToArray();
            var report=new CoverageReport{DistinctFunctions=weights.Length};
            var fractions=new[]{.5,.8,.9,.95};
            double sum=0;
            int next=0;
            for(int i=0;i<weights.Length;i++)
            {
                double weight=weights[i];
                if(weight<.01){report.TailCount++;report.TailMs+=weight;}
                sum+=weight;
                if(totalMs>0)
                    while(next<fractions.Length&&sum>=totalMs*fractions[next])report.Counts[next++]=i+1;
            }
            if(totalMs>0)while(next<fractions.Length)report.Counts[next++]=weights.Length;
            return report;
        }

        internal static string ShortTreeName(string name)
        {
            if(name.Length<=80)return name;
            var shortened=new StringBuilder();
            int depth=0;
            foreach(char c in name)
            {
                if(c=='<'){if(depth++==0)shortened.Append("<…>");}
                else if(c=='>'&&depth>0)depth--;
                else if(depth==0)shortened.Append(c);
            }
            return shortened.ToString();
        }

        static void Accumulate(ScopeStats scope,Sample sample,IReadOnlyList<Bucket> buckets,HashSet<string> seen)
        {
            double w=sample.WeightMs;scope.TotalMs+=w;
            foreach(var bucket in buckets)
                if(sample.Functions.Any(f=>f!=null&&bucket.Pattern.IsMatch(f)))Add(scope.BucketMs,bucket.Name,w);
            if(sample.Functions.Length>0&&sample.Functions[0]!=null&&sample.Modules.Length>0&&
               string.Equals(sample.Modules[0],UnityPlayerModule,StringComparison.OrdinalIgnoreCase))
                Add(scope.ExclusiveMs,sample.Functions[0],w);
            seen.Clear();
            foreach(var function in sample.Functions)if(function!=null&&seen.Add(function))Add(scope.InclusiveMs,function,w);
        }
        static void Add(Dictionary<string,double> map,string key,double value)=>map[key]=(map.TryGetValue(key,out var old)?old:0)+value;
        static CompareRow Row(string scope,string kind,string name,List<ScopeStats> a,List<ScopeStats> d,Func<ScopeStats,double> value,Func<ScopeStats,double> share)
        {
            double am=a.Count==0?double.NaN:a.Average(value),dm=d.Count==0?double.NaN:d.Average(value);
            double ds=d.Count==0?double.NaN:d.Average(share);
            return new CompareRow(scope,kind,name,am,dm,dm-am,ds);
        }
        static void AddPair(ProfileReport report,string scope,string pair,string name,double a,double d)
        {
            double delta=d-a;report.Pairs.Add(new PairRow(scope,pair,name,a,d,delta,double.IsNaN(delta)?0:Math.Sign(delta)));
        }
    }
}
