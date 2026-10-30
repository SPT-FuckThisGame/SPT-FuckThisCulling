using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FuckThisCulling.NativeProfile;

namespace FuckThisCulling.UnitTests
{
    internal static class ProfileAggregationTests
    {
        static readonly DateTimeOffset T0=new DateTimeOffset(2026,10,30,0,0,0,TimeSpan.Zero);
        static DateTimeOffset At(double s)=>T0.AddSeconds(s);
        static Sample S(double s,int thread,double ms,params string[] leafFirst)
            =>new Sample(At(s),thread,ms,leafFirst,leafFirst.Select(_=>"UnityPlayer.dll").ToArray());
        static Arm A(string label,double start,double? warm,double end,bool completed=true,bool paused=false)
            =>new Arm(label,completed,paused,At(start),warm==null?null:At(warm.Value),At(end));
        static double Near(double a,double b)=>Math.Abs(a-b);

        internal static void Run()
        {
            var buckets=new List<Bucket>{new Bucket("LOD",new Regex("LODGroupManager::")),new Bucket("Cull",new Regex("^CullScene$"))};
            // Thread 1 has the most PlayerLoop samples; thread 3 has none. Ties are covered separately below.
            var arms=new List<Arm>
            {
                A("A1",0,1,11),A("D1",20,21,31),
                A("D2",40,41,51,completed:false),A("A2",60,61,71,paused:true),A("A3",80,null,90),
            };
            var samples=new List<Sample>
            {
                S(1,1,1,"LODGroupManager::CalculateLODMasks","LODGroupManager::Update","PlayerLoop"), // A1 warm-up end inclusive
                S(.999,1,1000,"CullScene","PlayerLoop"),                                             // before warm-up
                S(11,1,1000,"CullScene","PlayerLoop"),                                               // end exclusive
                S(5,1,2,"Leaf","Recurse","Recurse","CullScene","CullScene","PlayerLoop"),            // recursion counts once
                S(5,2,4,"Other","PlayerLoop"),
                S(25,1,10,"LODGroupManager::CalculateLODMasks","PlayerLoop"),
                S(25,2,6,"Other","PlayerLoop"),S(26,2,1,"Other","PlayerLoop"),
                S(26,3,5,"CullScene"),
                S(45,1,100,"CullScene","PlayerLoop"),S(65,1,100,"CullScene","PlayerLoop"),S(85,1,100,"CullScene","PlayerLoop"),
            };
            Program.Check(ProfileAggregation.SelectMainThread(samples)==1,"main thread is most PlayerLoop samples, ties to lower id");
            Program.Check(ProfileAggregation.SelectMainThread(new[]{S(0,7,1,"PlayerLoop"),S(0,4,1,"PlayerLoop")})==4,"PlayerLoop tie selects the lower thread id");
            Program.Check(ProfileAggregation.SelectMainThread(new[]{S(0,7,1,"X")})==-1,"no PlayerLoop frame selects no main thread");

            var report=ProfileAggregation.Analyze(samples,arms,buckets);
            Program.Check(report.Arms.Select(a=>a.Arm.Label).SequenceEqual(new[]{"A1","D1"}),"incomplete, paused and warm-up-less arms are excluded");
            Program.Check(report.Warnings.Count(w=>w.StartsWith("excluded arm",StringComparison.Ordinal))==3,"each excluded arm is warned");
            Program.Check(report.MainThread==1,"report records main thread");
            var a1=report.Arms[0];var d1=report.Arms[1];
            Program.Check(a1.Main.Seconds==10&&d1.All.Seconds==10,"arm seconds run from warm-up end to end");
            Program.Check(Near(a1.Main.TotalMs,3)<1e-9,"window: warm-up end inclusive, end exclusive, earlier excluded");
            Program.Check(Near(a1.Main.TotalPerSecond,.3)<1e-9,"ms/s normalization");
            Program.Check(Near(a1.All.TotalMs,7)<1e-9,"all-thread scope includes other threads");
            Program.Check(Near(a1.Main.BucketMs["Cull"],2)<1e-9,"recursive bucket frames count once per sample");
            Program.Check(Near(a1.Main.InclusiveMs["Recurse"],2)<1e-9,"recursive function counts once inclusively");
            Program.Check(Near(a1.Main.ExclusiveMs["Leaf"],2)<1e-9&&!a1.Main.ExclusiveMs.ContainsKey("Recurse"),"exclusive time goes to the UnityPlayer leaf only");
            Program.Check(Near(a1.Main.BucketMs["LOD"],1)<1e-9,"bucket counts once even with two matching frames");
            Program.Check(Near(d1.All.TotalMs,22)<1e-9&&Near(d1.Main.TotalMs,10)<1e-9,"D1 thread scopes");
            Program.Check(Near(d1.Main.BucketShare("LOD"),1)<1e-9,"bucket share of scope total");

            var lod=report.Compare.Single(r=>r.Scope=="main"&&r.Kind=="bucket"&&r.Name=="LOD");
            Program.Check(Near(lod.AMean,.1)<1e-9&&Near(lod.DMean,1)<1e-9&&Near(lod.Delta,.9)<1e-9&&Near(lod.DShare,1)<1e-9,"pooled A/D bucket compare");
            var pairs=report.Pairs.Where(r=>r.Scope=="main"&&r.Pair=="A1/D1").ToDictionary(r=>r.Name);
            Program.Check(pairs.Count==3,"pair rows: total plus every bucket");
            Program.Check(pairs["LOD"].Sign==1&&pairs["Cull"].Sign==-1&&pairs[ProfileAggregation.TotalName].Sign==1,"pair delta signs");
            Program.Check(report.Compare.Any(r=>r.Kind=="function"&&r.Name=="CullScene"),"top functions are compared");

            var empty=ProfileAggregation.Analyze(samples,new List<Arm>{A("A1",0,null,1)},buckets);
            Program.Check(empty.Arms.Count==0&&empty.Compare.Count==0,"no eligible arms produce no comparison");
        }
    }
}
