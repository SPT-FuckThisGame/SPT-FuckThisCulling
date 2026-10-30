using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace FuckThisCulling.NativeProfile
{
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

    internal static class ProfileAggregation
    {
        internal const string UnityPlayerModule="UnityPlayer.dll";
        internal const string TotalName="(total)";
        internal const int TopFunctions=200;
        static readonly Regex PlayerLoop=new Regex("PlayerLoop",RegexOptions.CultureInvariant);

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
