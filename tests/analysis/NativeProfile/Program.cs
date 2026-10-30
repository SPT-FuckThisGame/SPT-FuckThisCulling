using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Windows.EventTracing;
using Microsoft.Windows.EventTracing.Cpu;
using Microsoft.Windows.EventTracing.Symbols;

namespace FuckThisCulling.NativeProfile
{
    // Attributes sampled native CPU time in matched A/D arms to named UnityPlayer functions.
    // Thin TraceProcessor adapter; all policy lives in ProfileAggregation.
    internal static class Program
    {
        const string Usage="usage: NativeProfile --etl <file.etl> --arms <runtime-*.csv.arms.csv> --buckets <buckets.json> --out <dir> [--process EscapeFromTarkov.exe] [--symbols <symbol path>]";
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;

        static int Main(string[] args)
        {
            var options=ParseArgs(args);
            if(options==null||!options.ContainsKey("etl")||!options.ContainsKey("arms")||!options.ContainsKey("buckets")||!options.ContainsKey("out"))
            {Console.Error.WriteLine(Usage);return 2;}
            if(!File.Exists(options["arms"])){Console.Error.WriteLine("arms sidecar not found: "+options["arms"]);return 2;}
            if(!File.Exists(options["etl"])){Console.Error.WriteLine("ETL trace not found: "+options["etl"]);return 2;}
            var arms=ReadArms(options["arms"]);
            if(!arms.Any(a=>a.Eligible)){Console.Error.WriteLine("no eligible arms (completed, unpaused, with warm-up end) in "+options["arms"]);return 2;}
            var buckets=ReadBuckets(options["buckets"]);
            string process=options.TryGetValue("process",out var p)?p:"EscapeFromTarkov.exe";
            string repo=FindRepo();
            string symbols=options.TryGetValue("symbols",out var s)?s:
                "srv*"+Path.Combine(repo,"artifacts","symbols")+"*https://symbolserver.unity3d.com/;srv*"+Path.Combine(repo,"artifacts","symbols")+"*https://msdl.microsoft.com/download/symbols";
            List<Sample> samples;
            try{samples=ReadSamples(options["etl"],process,symbols,Path.Combine(repo,"artifacts","symcache"),arms);}
            catch(SymbolsMissingException error){Console.Error.WriteLine(error.Message);return 3;}
            var report=ProfileAggregation.Analyze(samples,arms,buckets);
            Write(report,buckets,options["out"]);
            return 0;
        }

        sealed class SymbolsMissingException:Exception{internal SymbolsMissingException(string m):base(m){}}

        static Dictionary<string,string> ParseArgs(string[] args)
        {
            var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<args.Length;i++)
            {
                if(!args[i].StartsWith("--",StringComparison.Ordinal)||i+1>=args.Length)return null;
                result[args[i].Substring(2)]=args[++i];
            }
            return result;
        }
        static string FindRepo()
        {
            for(var dir=new DirectoryInfo(AppContext.BaseDirectory);dir!=null;dir=dir.Parent)
                if(File.Exists(Path.Combine(dir.FullName,"Directory.Build.props")))return dir.FullName;
            return Directory.GetCurrentDirectory();
        }

        // Header written by Benchmark: label,completed,paused,startUtc,warmupEndUtc,endUtc (flags 1/0, ISO "O", empty = missing).
        internal static List<Arm> ReadArms(string path)
        {
            var lines=File.ReadAllLines(path);
            if(lines.Length==0||lines[0].Trim()!="label,completed,paused,startUtc,warmupEndUtc,endUtc")throw new InvalidDataException("unexpected arms header in "+path);
            var arms=new List<Arm>();
            foreach(var line in lines.Skip(1))
            {
                if(line.Trim().Length==0)continue;
                var f=line.Split(',');
                if(f.Length!=6)throw new InvalidDataException("bad arms row: "+line);
                DateTimeOffset? Time(string v)=>v.Length==0?null:DateTimeOffset.Parse(v,Inv,DateTimeStyles.RoundtripKind);
                var start=Time(f[3]);var end=Time(f[5]);
                if(start==null||end==null)throw new InvalidDataException("arm row missing start/end: "+line);
                arms.Add(new Arm(f[0],f[1]=="1",f[2]=="1",start.Value,Time(f[4]),end.Value));
            }
            return arms;
        }
        internal static List<Bucket> ReadBuckets(string path)
        {
            using var doc=JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.EnumerateArray().Select(e=>new Bucket(e.GetProperty("name").GetString(),
                new Regex(e.GetProperty("pattern").GetString(),RegexOptions.CultureInvariant|RegexOptions.Compiled))).ToList();
        }

        static readonly HashSet<string> SymbolizedImages=new HashSet<string>(StringComparer.OrdinalIgnoreCase){ProfileAggregation.UnityPlayerModule,"ntdll.dll","kernel32.dll"};
        static readonly System.Diagnostics.Stopwatch Clock=System.Diagnostics.Stopwatch.StartNew();
        static void Log(string message)=>Console.Error.WriteLine("["+Clock.Elapsed.TotalSeconds.ToString("F0",Inv)+" s] "+message);
        static List<Sample> ReadSamples(string etl,string process,string symbolPath,string symCache,List<Arm> arms)
        {
            var eligible=arms.Where(a=>a.Eligible).ToList();
            var first=eligible.Min(a=>a.WarmupEnd.Value);var last=eligible.Max(a=>a.End);
            var samples=new List<Sample>();
            using(var trace=TraceProcessor.Create(etl,new TraceProcessorSettings{AllowLostEvents=true}))
            {
                var pendingCpu=trace.UseCpuSamplingData();
                var pendingSymbols=trace.UseSymbols();
                var pendingProcesses=trace.UseProcesses();
                Log("processing trace");
                trace.Process();
                var symbols=pendingSymbols.Result;
                Directory.CreateDirectory(symCache);
                // Unfiltered loading fetches and converts a PDB for every module of every process in
                // the trace (thousands). Only UnityPlayer names matter, plus ntdll/kernel32 so the
                // thread-start frame-order check works; every other image in the game process is excluded.
                string processName=Path.GetFileNameWithoutExtension(process);
                var excluded=pendingProcesses.Result.Processes
                    .Where(p=>string.Equals(p.ImageName,process,StringComparison.OrdinalIgnoreCase))
                    .SelectMany(p=>p.Images).Select(i=>i.FileName).Where(n=>n!=null&&!SymbolizedImages.Contains(n))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                Log("loading symbols for "+string.Join(", ",SymbolizedImages)+" ("+excluded.Length+" other images excluded)");
                symbols.LoadSymbolsAsync(new SymCachePath(symCache),new RawSymbolPath(symbolPath),null,new[]{process,processName},excluded).GetAwaiter().GetResult();
                Log("reading samples");
                bool unityPlayerSeen=false,unityPlayerSymbolized=false;
                foreach(var sample in pendingCpu.Result.Samples)
                {
                    if(sample.Process==null||!string.Equals(sample.Process.ImageName,process,StringComparison.OrdinalIgnoreCase))continue;
                    var time=sample.Timestamp.DateTimeOffset;
                    if(time<first||time>=last)continue;
                    var frames=sample.Stack?.Frames;
                    int count=frames?.Count??0;
                    var functions=new string[count];var modules=new string[count];
                    for(int i=0;i<count;i++)
                    {
                        var frame=frames[i];
                        modules[i]=frame.Image?.FileName;
                        functions[i]=frame.Symbol?.FunctionName;
                        if(string.Equals(modules[i],ProfileAggregation.UnityPlayerModule,StringComparison.OrdinalIgnoreCase))
                        {unityPlayerSeen=true;if(functions[i]!=null)unityPlayerSymbolized=true;}
                    }
                    samples.Add(new Sample(time,sample.Thread?.Id??-1,(double)sample.Weight.TotalMilliseconds,functions,modules));
                }
                if(unityPlayerSeen&&!unityPlayerSymbolized)throw new SymbolsMissingException("UnityPlayer.dll symbols did not load (symbol path: "+symbolPath+")");
                // Aggregation needs leaf-first frames. Thread-start thunks sit at the root, so
                // they reveal the actual order without relying on undocumented API ordering.
                int rootLast=samples.Count(x=>x.Functions.Length>1&&IsThreadStart(x.Functions[x.Functions.Length-1]));
                int rootFirst=samples.Count(x=>x.Functions.Length>1&&IsThreadStart(x.Functions[0]));
                if(rootFirst>rootLast)foreach(var x in samples){Array.Reverse(x.Functions);Array.Reverse(x.Modules);}
            }
            return samples;
        }
        static bool IsThreadStart(string function)=>function!=null&&(function.EndsWith("RtlUserThreadStart",StringComparison.Ordinal)||function.EndsWith("BaseThreadInitThunk",StringComparison.Ordinal));

        static string N(double v)=>double.IsNaN(v)?"":v.ToString("R",Inv);
        static string Csv(string v)=>v==null?"":v.IndexOfAny(new[]{',','"','\n'})<0?v:"\""+v.Replace("\"","\"\"")+"\"";
        static void Write(ProfileReport report,List<Bucket> buckets,string outDir)
        {
            Directory.CreateDirectory(outDir);
            var armsCsv=new StringBuilder("label,seconds,scope,totalMsPerSecond\n");
            var bucketsCsv=new StringBuilder("label,scope,bucket,msPerSecond,share\n");
            var functionsCsv=new StringBuilder("label,scope,function,exclusiveMsPerSecond,inclusiveMsPerSecond\n");
            foreach(var arm in report.Arms)
                foreach(bool main in new[]{true,false})
                {
                    var s=arm.Scope(main);string scope=main?"main":"all";
                    armsCsv.Append(Csv(arm.Arm.Label)).Append(',').Append(N(s.Seconds)).Append(',').Append(scope).Append(',').Append(N(s.TotalPerSecond)).Append('\n');
                    foreach(var b in buckets)bucketsCsv.Append(Csv(arm.Arm.Label)).Append(',').Append(scope).Append(',').Append(Csv(b.Name)).Append(',').Append(N(s.BucketPerSecond(b.Name))).Append(',').Append(N(s.BucketShare(b.Name))).Append('\n');
                    foreach(var f in s.InclusiveMs.OrderByDescending(kv=>kv.Value).Take(ProfileAggregation.TopFunctions))
                        functionsCsv.Append(Csv(arm.Arm.Label)).Append(',').Append(scope).Append(',').Append(Csv(f.Key)).Append(',')
                            .Append(N(s.PerSecond(s.ExclusiveMs.TryGetValue(f.Key,out var ex)?ex:0))).Append(',').Append(N(s.PerSecond(f.Value))).Append('\n');
                }
            var compareCsv=new StringBuilder("scope,kind,name,aMeanMsPerSecond,dMeanMsPerSecond,deltaMsPerSecond,dShare\n");
            foreach(var r in report.Compare)compareCsv.Append(r.Scope).Append(',').Append(r.Kind).Append(',').Append(Csv(r.Name)).Append(',').Append(N(r.AMean)).Append(',').Append(N(r.DMean)).Append(',').Append(N(r.Delta)).Append(',').Append(N(r.DShare)).Append('\n');
            compareCsv.Append("\nscope,pair,name,aMsPerSecond,dMsPerSecond,deltaMsPerSecond,sign\n");
            foreach(var r in report.Pairs)compareCsv.Append(r.Scope).Append(',').Append(r.Pair).Append(',').Append(Csv(r.Name)).Append(',').Append(N(r.A)).Append(',').Append(N(r.D)).Append(',').Append(N(r.Delta)).Append(',').Append(r.Sign).Append('\n');
            File.WriteAllText(Path.Combine(outDir,"arms.csv"),armsCsv.ToString());
            File.WriteAllText(Path.Combine(outDir,"buckets.csv"),bucketsCsv.ToString());
            File.WriteAllText(Path.Combine(outDir,"functions.csv"),functionsCsv.ToString());
            File.WriteAllText(Path.Combine(outDir,"compare.csv"),compareCsv.ToString());
            Console.WriteLine("# Native profile ("+report.Arms.Count+" eligible arms, main thread "+report.MainThread+")");
            Console.WriteLine();
            Console.WriteLine("| scope | bucket | A ms/s | D ms/s | D-A | D share |");
            Console.WriteLine("|---|---|---|---|---|---|");
            foreach(var r in report.Compare.Where(r=>r.Kind!="function"))
                Console.WriteLine($"| {r.Scope} | {r.Name} | {r.AMean.ToString("F3",Inv)} | {r.DMean.ToString("F3",Inv)} | {r.Delta.ToString("F3",Inv)} | {r.DShare.ToString("P2",Inv)} |");
            foreach(var w in report.Warnings)Console.WriteLine("- warning: "+w);
            Console.WriteLine("Measured sampled CPU attribution only; not whole-frame or presentation evidence.");
        }
    }
}
