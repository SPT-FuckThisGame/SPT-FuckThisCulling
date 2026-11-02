using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using FuckThisCulling.NativeProfile;

namespace FuckThisCulling.UnitTests;

internal static class ProfileAggregationTests
{
    private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 10, 30, 0, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset At(double s) => T0.AddSeconds(s);
    private static Sample S(double s, int thread, double ms, params string[] leafFirst)
        => new Sample(At(s), thread, ms, leafFirst, leafFirst.Select(_ => "UnityPlayer.dll").ToArray());
    private static Sample Stack(params (string Function, string Module)[] leafFirst)
        => new Sample(T0, 1, 1, leafFirst.Select(f => f.Function).ToArray(), leafFirst.Select(f => f.Module).ToArray());
    private static Arm A(string label, double start, double? warm, double end, bool completed = true, bool paused = false)
        => new Arm(label, completed, paused, At(start), warm == null ? null : At(warm.Value), At(end));
    private static double Near(double a, double b) => Math.Abs(a - b);

    internal static void Run()
    {
        LeafCategories();
        PhaseSelection();
        FrameNormalization();
        FullBreakdownPooling();
        FullBreakdownNames();
        FullBreakdownManagedRuns();
        FullBreakdownCollapse();
        FullBreakdownPruning();
        FullBreakdownCoverage();
        JitRangeLookup();
        JitOverlaps();
        JitIdentity();
        JitParsing();
        JitNamedJoin();
        var buckets = new List<Bucket> { new Bucket("LOD", new Regex("LODGroupManager::")), new Bucket("Cull", new Regex("^CullScene$")) };
        // Thread 1 has the most PlayerLoop samples; thread 3 has none. Ties are covered separately below.
        var arms = new List<Arm>
        {
            A("A1",0,1,11),A("D1",20,21,31),
            A("D2",40,41,51,completed:false),A("A2",60,61,71,paused:true),A("A3",80,null,90),
        };
        var samples = new List<Sample>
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
        Program.Check(ProfileAggregation.SelectMainThread(samples) == 1, "main thread is most PlayerLoop samples, ties to lower id");
        Program.Check(ProfileAggregation.SelectMainThread(new[] { S(0, 7, 1, "PlayerLoop"), S(0, 4, 1, "PlayerLoop") }) == 4, "PlayerLoop tie selects the lower thread id");
        Program.Check(ProfileAggregation.SelectMainThread(new[] { S(0, 7, 1, "X") }) == -1, "no PlayerLoop frame selects no main thread");

        var report = ProfileAggregation.Analyze(samples, arms, buckets);
        Program.Check(report.Arms.Select(a => a.Arm.Label).SequenceEqual(new[] { "A1", "D1" }), "incomplete, paused and warm-up-less arms are excluded");
        Program.Check(report.Warnings.Count(w => w.StartsWith("excluded arm", StringComparison.Ordinal)) == 3, "each excluded arm is warned");
        Program.Check(report.MainThread == 1, "report records main thread");
        var a1 = report.Arms[0];
        var d1 = report.Arms[1];
        Program.Check(a1.Main.Seconds == 10 && d1.All.Seconds == 10, "arm seconds run from warm-up end to end");
        Program.Check(Near(a1.Main.TotalMs, 3) < 1e-9, "window: warm-up end inclusive, end exclusive, earlier excluded");
        Program.Check(Near(a1.Main.TotalPerSecond, .3) < 1e-9, "ms/s normalization");
        Program.Check(Near(a1.All.TotalMs, 7) < 1e-9, "all-thread scope includes other threads");
        Program.Check(Near(a1.Main.BucketMs["Cull"], 2) < 1e-9, "recursive bucket frames count once per sample");
        Program.Check(Near(a1.Main.InclusiveMs["Recurse"], 2) < 1e-9, "recursive function counts once inclusively");
        Program.Check(Near(a1.Main.ExclusiveMs["Leaf"], 2) < 1e-9 && !a1.Main.ExclusiveMs.ContainsKey("Recurse"), "exclusive time goes to the UnityPlayer leaf only");
        Program.Check(Near(a1.Main.BucketMs["LOD"], 1) < 1e-9, "bucket counts once even with two matching frames");
        Program.Check(Near(d1.All.TotalMs, 22) < 1e-9 && Near(d1.Main.TotalMs, 10) < 1e-9, "D1 thread scopes");
        Program.Check(Near(d1.Main.BucketShare("LOD"), 1) < 1e-9, "bucket share of scope total");

        var lod = report.Compare.Single(r => r.Scope == "main" && r.Kind == "bucket" && r.Name == "LOD");
        Program.Check(Near(lod.AMean, .1) < 1e-9 && Near(lod.DMean, 1) < 1e-9 && Near(lod.Delta, .9) < 1e-9 && Near(lod.DShare, 1) < 1e-9, "pooled A/D bucket compare");
        var pairs = report.Pairs.Where(r => r.Scope == "main" && r.Pair == "A1/D1").ToDictionary(r => r.Name);
        Program.Check(pairs.Count == 3, "pair rows: total plus every bucket");
        Program.Check(pairs["LOD"].Sign == 1 && pairs["Cull"].Sign == -1 && pairs[ProfileAggregation.TotalName].Sign == 1, "pair delta signs");
        Program.Check(report.Compare.Any(r => r.Kind == "function" && r.Name == "CullScene"), "top functions are compared");

        var empty = ProfileAggregation.Analyze(samples, new List<Arm> { A("A1", 0, null, 1) }, buckets);
        Program.Check(empty.Arms.Count == 0 && empty.Compare.Count == 0, "no eligible arms produce no comparison");
    }

    private static void LeafCategories()
    {
        Program.Check(ProfileAggregation.ClassifyLeaf(Stack(("PlayerLoop", "UnityPlayer.dll"))) == "UnityPlayer", "named Unity leaf category");
        Program.Check(ProfileAggregation.ClassifyLeaf(Stack(("PlayerLoop", "UNITYPLAYER.DLL"))) == "UnityPlayer", "Unity module comparison is case insensitive");
        foreach (var unnamed in new string[] { null, "", " " })
            Program.Check(ProfileAggregation.ClassifyLeaf(Stack((unnamed, "UnityPlayer.dll"))) == "other:UnityPlayer.dll", "unnamed Unity image is not named Unity work");
        Program.Check(ProfileAggregation.ClassifyLeaf(new Sample(T0, 1, 1, Array.Empty<string>(), new[] { "UnityPlayer.dll" })) == "other:UnityPlayer.dll", "module-only Unity leaf is unnamed");
        foreach (var missingModule in new string[] { null, "", " " })
            Program.Check(ProfileAggregation.ClassifyLeaf(Stack(("ManagedMethod", missingModule))) == "managed-jit", "module-less leaf is managed/JIT");
        Program.Check(ProfileAggregation.ClassifyLeaf(Stack((null, null))) == "managed-jit", "unresolved present frame without a module is managed/JIT");
        Program.Check(
            ProfileAggregation.ClassifyLeaf(new Sample(T0, 1, 1, new[] { "ManagedMethod" }, Array.Empty<string>())) == "managed-jit",
            "present function without a module entry is managed/JIT");
        Program.Check(ProfileAggregation.ClassifyLeaf(Stack()) == "other:unknown", "empty stack is not evidence of managed/JIT work");
        Program.Check(ProfileAggregation.ClassifyLeaf(Stack((null, "mono-2.0-bdwgc.dll"))) == "mono-runtime", "unnamed Mono runtime leaf category");
        Program.Check(ProfileAggregation.ClassifyLeaf(Stack(("mono_runtime_invoke", "MONO-2.0-BDWGC.DLL"))) == "mono-runtime", "Mono runtime category is case insensitive");

        foreach (var module in new[] { "ntoskrnl.exe", "NTKRNLMP.EXE", "ntkrnlpa.exe", "ntkrpamp.exe", "hal.dll", "win32kfull.sys", "NVLDDMKM.SYS" })
            Program.Check(ProfileAggregation.ClassifyLeaf(Stack((null, module))) == "kernel/wait", "kernel image leaf category: " + module);
        foreach (var module in new[] { "ntdll.dll", "KERNELBASE.DLL", "kernel32.dll" })
        {
            foreach (var function in new[]
            {
                "NtWaitForSingleObject", "ZwWaitForMultipleObjects", "RtlEnterCriticalSection", "AcquireSRWLockExclusive", "SleepEx",
                "NtDelayExecution", "SleepConditionVariableSRW", "WaitOnAddress", "ReleaseSemaphore"
            })
                Program.Check(ProfileAggregation.ClassifyLeaf(Stack((function, module))) == "kernel/wait", "named wait/sync leaf: " + module + "!" + function);
            Program.Check(ProfileAggregation.ClassifyLeaf(Stack(("RtlAllocateHeap", module))) == "other:" + module, "nonwait user-mode system function is not kernel/wait");
            Program.Check(ProfileAggregation.ClassifyLeaf(Stack((null, module))) == "other:" + module, "unnamed user-mode system image is not evidence of wait/sync");
        }
        foreach (var module in new[] { "d3d11.dll", "DXGI.DLL", "nvwgf2umx.dll", "NVAPI64.DLL", "amdxx64.dll", "AMDAGS_X64.DLL", "igd10iumd64.dll", "IGD12UM64XE.DLL" })
            Program.Check(ProfileAggregation.ClassifyLeaf(Stack((null, module))) == "graphics-driver", "graphics image category: " + module);
        foreach (var module in new[] { "plugin.dll", "d3d12.dll", "dxgi.exe", "nvtool.exe", "amdtool.exe", "igtool.exe" })
            Program.Check(
                ProfileAggregation.ClassifyLeaf(Stack(("WaitForSingleObject", module))) == "other:" + module,
                "other images retain their module and do not borrow name-based categories: " + module);
        Program.Check(ProfileAggregation.ClassifyLeaf(Stack(("Leaf", "plugin.dll"), ("PlayerLoop", "UnityPlayer.dll"), ("NtWaitForSingleObject", "ntdll.dll"))) ==
            "other:plugin.dll", "leaf classification does not borrow a caller's category");
        Program.Check(ProfileAggregation.ClassifyLeaf(Stack(("Leaf", "UnityPlayer.dll"), (null, "ntoskrnl.exe"))) == "UnityPlayer", "nonleaf kernel frame does not change leaf category");
    }

    private static void PhaseSelection()
    {
        IReadOnlyList<Bucket> phases = new List<Bucket>
        {
            new Bucket("Render",new Regex("Render|Shared")),
            new Bucket("Cull",new Regex("Cull|Shared")),
            new Bucket("GC",new Regex("mono_gc_|sgen_")),
            new Bucket("Runtime",new Regex("mono_runtime_invoke")),
        };
        Program.Check(
            ProfileAggregation.SelectPhase(Stack(("CullLeaf", "UnityPlayer.dll"), ("RenderCaller", "UnityPlayer.dll")), phases) == "Cull",
            "innermost Unity match beats earlier regex on a caller");
        Program.Check(
            ProfileAggregation.SelectPhase(Stack(("RenderLeaf", "UnityPlayer.dll"), ("CullCaller", "UnityPlayer.dll")), phases) == "Render",
            "phase precedence follows leaf-first frame order");
        Program.Check(ProfileAggregation.SelectPhase(Stack(("Shared", "UnityPlayer.dll")), phases) == "Render", "first matching regex wins for the same frame");
        Program.Check(ProfileAggregation.SelectPhase(Stack(("Shared", "UnityPlayer.dll")), phases.Reverse().ToArray()) == "Cull", "configured regex order breaks same-frame ties");
        Program.Check(
            ProfileAggregation.SelectPhase(Stack(("UnknownLeaf", "UnityPlayer.dll"), ("CullCaller", "UNITYPLAYER.DLL")), phases) == "Cull",
            "unmatched leaf permits a matching Unity caller");
        Program.Check(ProfileAggregation.SelectPhase(Stack(("RenderLeaf", "plugin.dll"), ("CullCaller", "UnityPlayer.dll")), phases) == "Cull", "non-Unity render names cannot override Unity phase");
        Program.Check(ProfileAggregation.SelectPhase(Stack(("Shared", null), ("CullCaller", "UnityPlayer.dll")), phases) == "Cull", "module-less managed frame cannot select a phase");
        Program.Check(
            ProfileAggregation.SelectPhase(Stack(("mono_gc_collect", "mono-2.0-bdwgc.dll"), ("RenderCaller", "UnityPlayer.dll")), phases) == "GC",
            "innermost Mono GC beats an outer Unity phase");
        Program.Check(
            ProfileAggregation.SelectPhase(Stack(("CullLeaf", "UnityPlayer.dll"), ("sgen_perform_collection", "mono-2.0-bdwgc.dll")), phases) == "Cull",
            "outer Mono GC cannot override an inner Unity match");
        Program.Check(ProfileAggregation.SelectPhase(Stack(("sgen_perform_collection", "MONO-2.0-BDWGC.DLL")), phases) == "GC", "Mono GC image matching is case insensitive");
        Program.Check(
            ProfileAggregation.SelectPhase(Stack(("mono_runtime_invoke", "mono-2.0-bdwgc.dll"), ("RenderCaller", "UnityPlayer.dll")), phases) == "Render",
            "non-GC Mono bucket cannot override Unity phase");
        Program.Check(ProfileAggregation.SelectPhase(Stack(("mono_runtime_invoke", "mono-2.0-bdwgc.dll")), phases) == "unattributed", "only GC is a runtime special case");
        Program.Check(ProfileAggregation.SelectPhase(Stack(("mono_gc_collect", "plugin.dll")), phases) == "unattributed", "GC function name in another image is not the runtime exception");
        Program.Check(ProfileAggregation.SelectPhase(Stack(("mono_gc_collect", null)), phases) == "unattributed", "module-less GC-looking function cannot select runtime GC");
        Program.Check(
            ProfileAggregation.SelectPhase(Stack(("mono_gc_collect", "mono-2.0-bdwgc.dll")), phases.Where(p => p.Name != "GC").ToArray()) == "unattributed",
            "Mono GC needs a configured matching GC bucket");
        Program.Check(
            ProfileAggregation.SelectPhase(Stack(("mono_gc_collect", "mono-2.0-bdwgc.dll")), new[] { new Bucket("GC", new Regex("^NoMatch$")) }) == "unattributed",
            "GC bucket must match the actual runtime function");
        Program.Check(ProfileAggregation.SelectPhase(Stack(("Shared", "mono-2.0-bdwgc.dll")), phases) == "unattributed", "matching ordinary phase regex does not attribute Mono runtime");
        Program.Check(ProfileAggregation.SelectPhase(Stack(("Shared", "UnityPlayer.dll")), Array.Empty<Bucket>()) == "unattributed", "empty phase list is unattributed");
        Program.Check(ProfileAggregation.SelectPhase(Stack(), phases) == "unattributed", "empty stack is unattributed");
        Program.Check(
            ProfileAggregation.SelectPhase(Stack((null, "UnityPlayer.dll"), ("", "UnityPlayer.dll"), (" ", "UnityPlayer.dll")), new[] { new Bucket("Any", new Regex(".*")) }) == "unattributed",
            "unnamed Unity frames cannot match even a catch-all phase regex");
        Program.Check(ProfileAggregation.SelectPhase(Stack(("NoMatch", "UnityPlayer.dll")), phases) == "unattributed", "named Unity frame with no phase regex match is unattributed");
        Program.Check(
            ProfileAggregation.SelectPhase(new Sample(T0, 1, 1, new[] { "Unknown", "Render" }, new[] { "UnityPlayer.dll" }), phases) == "unattributed",
            "function without a corresponding module cannot select a phase");
        Program.Check(
            ProfileAggregation.SelectPhase(new Sample(T0, 1, 1, Array.Empty<string>(), new[] { "UnityPlayer.dll" }), phases) == "unattributed",
            "module without a function cannot select a phase");
    }

    private static void FrameNormalization()
    {
        Program.Check(Near(ProfileAggregation.MsPerFrame(1200, 10, 600), 2) < 1e-9, "ms/s divided by frames/s yields ms per frame");
        Program.Check(ProfileAggregation.MsPerFrame(1200, 20, 600) == ProfileAggregation.MsPerFrame(1200, 10, 600), "duration cancels after frame-rate normalization");
        Program.Check(ProfileAggregation.MsPerFrame(0, 1, 1) == 0, "zero sampled time is zero ms per frame");
        Program.Check(ProfileAggregation.MsPerFrame(-1200, 10, 600) == -2, "signed time deltas retain their sign");
        Program.Check(ProfileAggregation.MsPerFrame(1200, 1, 1) == 1200, "single frame retains all sampled time");
        Program.Check(ProfileAggregation.MsPerFrame(1, double.Epsilon, 1) == 1, "valid tiny duration does not overflow intermediate frame rate");
        Program.Check(ProfileAggregation.MsPerFrame(double.MaxValue, double.Epsilon, 1) == double.MaxValue, "normalization avoids avoidable intermediate overflow");
        Program.Check(ProfileAggregation.MsPerFrame(1, double.MaxValue, long.MaxValue) == 1d / long.MaxValue, "valid large duration and frame count normalize directly");
        foreach (var seconds in new[] { 0d, -1d, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            Program.Check(double.IsNaN(ProfileAggregation.MsPerFrame(1200, seconds, 600)), "invalid duration yields NaN: " + seconds);
        foreach (var frameCount in new[] { 0L, -1L, long.MinValue })
            Program.Check(double.IsNaN(ProfileAggregation.MsPerFrame(1200, 10, frameCount)), "invalid frame count yields NaN: " + frameCount);
        Program.Check(double.IsNaN(ProfileAggregation.MsPerFrame(double.NaN, 10, 600)), "NaN sampled time remains NaN");
    }

    private static FullBreakdownReport Full(IReadOnlyList<Sample> samples, Func<Sample, string> managed = null)
        => ProfileAggregation.BuildFullBreakdown(samples, 1, new[] { A("A1", 0, 1, 11), A("D1", 20, 21, 31) },
            new[] { new Bucket("Render", new Regex("Render")) },
            new Dictionary<string, long> { { "A1", 100 }, { "D1", 200 } }, managed);
    private static void Conserved(FullTreeNode node)
    {
        for (int pool = 0; pool < 2; pool++)
            Program.Check(Near(node.InclusiveMs[pool], node.SelfMs[pool] + node.Children.Values.Sum(c => c.InclusiveMs[pool])) < 1e-9,
                "inclusive time equals self plus children for " + node.Name + " pool " + pool);
        foreach (var child in node.Children.Values)
            Conserved(child);
    }
    private static int TreeNodes(FullTreeNode node) => 1 + node.Children.Values.Sum(TreeNodes);
    private static FullTreeNode Node(string name, double a, double d, params FullTreeNode[] children)
    {
        var node = new FullTreeNode(name);
        node.SelfMs[0] = a;
        node.SelfMs[1] = d;
        node.InclusiveMs[0] = a;
        node.InclusiveMs[1] = d;
        foreach (var child in children)
        {
            node.Children.Add(child.Name, child);
            for (int pool = 0; pool < 2; pool++)
                node.InclusiveMs[pool] += child.InclusiveMs[pool];
        }
        return node;
    }

    private static void FullBreakdownPooling()
    {
        var arms = new[]{A("A1",0,1,11),A("A2",20,21,31),A("D1",40,41,51),
            A("D2",60,61,71,completed:false),A("A3",80,81,91,paused:true),A("A4",100,null,111)};
        var counts = new Dictionary<string, long> { { "A1", 10 }, { "A2", 30 }, { "D1", 20 } };
        var samples = new[]{S(1,1,40,"RenderLeaf","PlayerLoop"),S(21,1,60,"RenderLeaf","PlayerLoop"),
            S(41,1,60,"RenderLeaf","PlayerLoop"),S(.999,1,900,"Before"),S(11,1,900,"End"),
            S(2,2,900,"Worker"),S(61,1,900,"Incomplete"),S(81,1,900,"Paused"),S(101,1,900,"NoWarmup")};
        var report = ProfileAggregation.BuildFullBreakdown(samples, 1, arms,
            new[] { new Bucket("Render", new Regex("Render")) }, counts, null);
        Program.Check(report.AFrames == 40 && report.DFrames == 20, "full breakdown pools only eligible arm frame counts");
        Program.Check(report.TotalMs.SequenceEqual(new[] { 100d, 60d }), "full breakdown uses main-thread eligible half-open sample windows");
        Program.Check(report.TotalMs[0] / report.AFrames == 2.5 && report.TotalMs[1] / report.DFrames == 3,
            "full breakdown normalizes pooled weights, not the average of per-arm rates");
        Program.Check(report.Leaves[("UnityPlayer", "RenderLeaf")].SequenceEqual(report.TotalMs), "leaf weights pool A and D separately");
        Program.Check(report.Categories["UnityPlayer"].SequenceEqual(report.TotalMs) && report.Phases["Render"].SequenceEqual(report.TotalMs),
            "category and phase weights partition pooled totals");
        Program.Check(report.PhaseLeaves[("Render", "UnityPlayer", "RenderLeaf")].SequenceEqual(report.TotalMs), "phase leaf cross-product retains pooled weights");
        Program.Check(report.Root.Name == "(main thread)" && report.Root.InclusiveMs.SequenceEqual(report.TotalMs), "full tree has the main-thread root and all sampled weight");
        Conserved(report.Root);
        foreach (long invalid in new[] { 0L, -1L })
        {
            counts["A2"] = invalid;
            bool threw = false;
            try
            {
                ProfileAggregation.BuildFullBreakdown(Array.Empty<Sample>(), 1, arms, Array.Empty<Bucket>(), counts, null);
            }
            catch (InvalidDataException)
            {
                threw = true;
            }
            Program.Check(threw, "eligible arms require positive counts even when they contain no samples");
        }
        counts.Remove("A2");
        bool missing = false;
        try
        {
            ProfileAggregation.BuildFullBreakdown(samples, 1, arms, Array.Empty<Bucket>(), counts, null);
        }
        catch (InvalidDataException)
        {
            missing = true;
        }
        Program.Check(missing, "missing eligible frame count is rejected");
        var empty = ProfileAggregation.BuildFullBreakdown(samples, 1, Array.Empty<Arm>(), Array.Empty<Bucket>(), counts, null);
        Program.Check(empty.AFrames == 0 && empty.DFrames == 0 && empty.Root.Children.Count == 0 && empty.TotalMs.All(w => w == 0),
            "no eligible arms produce an empty full breakdown");
    }

    private static void FullBreakdownNames()
    {
        var samples = new[]
        {
            Stack(("NativeSymbol","plugin.dll")) with {Time=At(2),WeightMs=2},
            Stack((null,"plugin.dll")) with {Time=At(3),WeightMs=3},
            Stack() with {Time=At(4),WeightMs=4},
            Stack((null,null)) with {Time=At(5),WeightMs=5},
            new Sample(At(6),1,6,Array.Empty<string>(),new[]{"UnityPlayer.dll"}),
            new Sample(At(7),1,7,new[]{"MisleadingNativeName"},Array.Empty<string>()),
        };
        int calls = 0;
        var report = Full(samples, s =>
        {
            calls++;
            return s.WeightMs == 5 ? "Game.Player:Tick ()" : null;
        });
        Program.Check(calls == 2, "managed callback is only used for module-less included leaves");
        Program.Check(report.Leaves[("other:plugin.dll", "NativeSymbol")][0] == 2, "native leaf uses its resolved symbol");
        Program.Check(report.Leaves[("other:plugin.dll", "plugin.dll!?")][0] == 3, "unresolved native leaf retains its actual module");
        Program.Check(report.Leaves[("other:unknown", "(unknown stack)")][0] == 4, "empty stack is explicit unknown rather than managed");
        Program.Check(report.Leaves[("managed-jit", "Game.Player:Tick ()")][0] == 5, "managed leaf uses callback name");
        Program.Check(report.Leaves[("other:UnityPlayer.dll", "UnityPlayer.dll!?")][0] == 6, "module-only stack is retained");
        Program.Check(report.Leaves[("managed-jit", "managed-jit (unresolved)")][0] == 7, "unresolved callback does not borrow a module-less function name");
        Program.Check(report.Phases["unattributed"][0] == 27 && report.Leaves.Values.Sum(w => w[0]) == 27 && report.Categories.Values.Sum(w => w[0]) == 27,
            "unknown and managed samples remain in every exclusive partition");
        Program.Check(Full(new[] { samples[3] }).Leaves.ContainsKey(("managed-jit", "managed-jit (unresolved)")), "missing managed callback has an explicit unresolved name");
        Program.Check(Full(new[] { samples[3] }, _ => " ").Leaves.ContainsKey(("managed-jit", "managed-jit (unresolved)")), "blank managed callback has an explicit unresolved name");
        Conserved(report.Root);
    }

    private static void FullBreakdownManagedRuns()
    {
        var sample = Stack(("JitLeaf", null), ("JitCaller", null), ("NativeBridge", "mono-2.0-bdwgc.dll"),
            ("OuterManaged", null), (null, null), ("PlayerLoop", "UnityPlayer.dll")) with
        { Time = At(2), WeightMs = 3 };
        var native = Stack(("RenderLeaf", "UnityPlayer.dll"), ("JitCaller", null), ("JitOuter", null),
            ("PlayerLoop", "UnityPlayer.dll")) with
        { Time = At(22), WeightMs = 5 };
        var report = Full(new[] { sample, native }, _ => "Game.Player:Tick ()");
        var loop = report.Root.Children["PlayerLoop"];
        var managed = loop.Children["[managed] (managed code)"];
        var bridge = managed.Children["NativeBridge"];
        var leaf = bridge.Children["[managed] Game.Player:Tick ()"];
        Program.Check(leaf.SelfMs[0] == 3 && leaf.Children.Count == 0, "managed leaf run collapses to one resolved managed node");
        Program.Check(managed.Children["RenderLeaf"].SelfMs[1] == 5, "nonleaf managed run is generic even when the sample has a native leaf");
        Program.Check(TreeNodes(report.Root) == 6, "each consecutive managed run becomes exactly one outermost-first tree node");
        Program.Check(report.Leaves[("managed-jit", "Game.Player:Tick ()")][0] == 3 && report.Phases["Render"][1] == 5,
            "managed tree compression does not alter existing leaf classification or phase selection");
        Conserved(report.Root);
    }

    private static void FullBreakdownCollapse()
    {
        var samples = new[]
        {
            Stack(("RenderLeaf","UnityPlayer.dll"),("ExecutePlayerLoop","UnityPlayer.dll"),("PlayerLoop","UnityPlayer.dll"),
                ("BaseThreadInitThunk","kernel32.dll"),("RtlUserThreadStart","ntdll.dll")) with {Time=At(2),WeightMs=5},
            Stack(("ExecutePlayerLoop","UnityPlayer.dll"),("PlayerLoop","UnityPlayer.dll"),
                ("BaseThreadInitThunk","kernel32.dll"),("RtlUserThreadStart","ntdll.dll")) with {Time=At(3),WeightMs=3},
            Stack(("PlayerLoop","UnityPlayer.dll"),("BaseThreadInitThunk","kernel32.dll"),
                ("RtlUserThreadStart","ntdll.dll")) with {Time=At(4),WeightMs=2},
            Stack(("RtlUserThreadStart","ntdll.dll")) with {Time=At(5),WeightMs=7},
            Stack(("RenderLeaf","UnityPlayer.dll"),("PlayerLoop","UnityPlayer.dll")) with {Time=At(22),WeightMs=11},
        };
        var report = Full(samples);
        var loop = report.Root.Children["PlayerLoop"];
        Program.Check(report.Root.Children.Count == 1 && loop.Children.Count == 1 && loop.Children.ContainsKey("RenderLeaf"),
            "single-child Windows roots and dispatch thunks collapse while canonical PlayerLoop remains and matching promoted paths merge");
        Program.Check(loop.InclusiveMs.SequenceEqual(new[] { 17d, 11d }) && loop.SelfMs.SequenceEqual(new[] { 9d, 0d }),
            "collapsed Windows-root self weights are retained on the promoted canonical node");
        Program.Check(loop.Children["RenderLeaf"].InclusiveMs.SequenceEqual(new[] { 8d, 11d }) && loop.Children["RenderLeaf"].SelfMs[0] == 8,
            "dispatch collapse transfers sampled dispatch self weight to its promoted child in both pools");
        Conserved(report.Root);
        var branch = Full(new[]
        {
            Stack(("One","UnityPlayer.dll"),("ExecutePlayerLoop","UnityPlayer.dll"),("PlayerLoop","UnityPlayer.dll")) with {Time=At(2)},
            Stack(("Two","UnityPlayer.dll"),("ExecutePlayerLoop","UnityPlayer.dll"),("PlayerLoop","UnityPlayer.dll")) with {Time=At(3)},
        });
        Program.Check(branch.Root.Children["PlayerLoop"].Children["ExecutePlayerLoop"].Children.Count == 2,
            "branching dispatch nodes remain instead of erasing call structure");
        var namedRoot = Full(new[] { Stack(("RenderLeaf", "UnityPlayer.dll"), (null, "ntdll.dll")) with { Time = At(2) } });
        Program.Check(namedRoot.Root.Children.ContainsKey("RenderLeaf"), "unnamed single-child ntdll root also collapses by module");
        var canonical = Full(new[] { Stack(("RenderLeaf", "UnityPlayer.dll"), ("PlayerLoop(void)", "UnityPlayer.dll")) with { Time = At(2) } });
        Program.Check(canonical.Root.Children.ContainsKey("PlayerLoop(void)"), "canonical PlayerLoop with a signature remains");
        var repeated = Full(new[]
        {
            Stack(("Leaf","UnityPlayer.dll"),("ExecutePlayerLoop","UnityPlayer.dll"),("ExecutePlayerLoop","UnityPlayer.dll"),
                ("PlayerLoop","UnityPlayer.dll"),(null,"EscapeFromTarkov.exe"),("BaseThreadInitThunk","kernel32.dll"),
                ("RtlUserThreadStart","ntdll.dll")) with {Time=At(2),WeightMs=5},
            Stack(("ExecutePlayerLoop","UnityPlayer.dll"),("ExecutePlayerLoop","UnityPlayer.dll"),("PlayerLoop","UnityPlayer.dll"),
                (null,"EscapeFromTarkov.exe"),("BaseThreadInitThunk","kernel32.dll"),("RtlUserThreadStart","ntdll.dll")) with {Time=At(3),WeightMs=2},
            Stack(("Leaf","UnityPlayer.dll"),("`InitPlayerLoopCallbacks'::`2'::EarlyUpdatePlayerCleanupCachedDataRegistrator::Forward","UnityPlayer.dll"),
                ("PlayerLoop","UnityPlayer.dll"),(null,"EscapeFromTarkov.exe"),("BaseThreadInitThunk","kernel32.dll"),
                ("RtlUserThreadStart","ntdll.dll")) with {Time=At(4),WeightMs=3},
        });
        var exe = repeated.Root.Children["EscapeFromTarkov.exe!?"];
        Program.Check(repeated.Root.Children.Count == 1 && exe.Children["PlayerLoop"].Children["Leaf"].SelfMs[0] == 10 && TreeNodes(repeated.Root) == 4,
            "observed repeated dispatch and callback-forwarder thunks collapse but unresolved executable root remains");
        Conserved(repeated.Root);
    }

    private static void FullBreakdownPruning()
    {
        var tiny = Node("tiny", .2, .1, Node("nested", .3, .1, Node("deep", .5, .1)));
        var root = Node("(main thread)", 1, 2, Node("keep", 3, 4, Node("inside tiny", .1, .1)), tiny,
            Node("tiny sibling", .5, .8), Node("D visible", 0, 4), Node("threshold equality", 2, 0));
        var pruned = ProfileAggregation.PruneFullTree(root, 100, 200);
        Program.Check(!ReferenceEquals(root, pruned) && !ReferenceEquals(root.Children["keep"], pruned.Children["keep"]), "pruning copies even retained nodes");
        Program.Check(root.Children.Count == 5 && tiny.Children["nested"].Children.Count == 1 && root.Children["keep"].Children.ContainsKey("inside tiny"),
            "pruning never mutates the full raw tree");
        var other = pruned.Children["(other, 4 nodes)"];
        Program.Check(other.PrunedNodes == 4 && other.Children.Count == 0, "prune label counts all removed descendants, not only direct children");
        Program.Check(Near(other.InclusiveMs[0], 1.5) < 1e-9 && Near(other.InclusiveMs[1], 1.1) < 1e-9 && other.SelfMs.SequenceEqual(other.InclusiveMs),
            "pruned remainder is the sum of removed inclusive weights and all remainder weight is self");
        Program.Check(pruned.Children.ContainsKey("D visible") && pruned.Children.ContainsKey("threshold equality"),
            "retain a node meeting the threshold in either pool, including exact equality");
        Program.Check(pruned.Children["keep"].Children["(other, 1 nodes)"].PrunedNodes == 1, "pruning groups independently at each parent");
        Program.Check(pruned.InclusiveMs.SequenceEqual(root.InclusiveMs) && pruned.SelfMs.SequenceEqual(root.SelfMs),
            "pruning preserves root inclusive totals and original self weight");
        Conserved(pruned);
        var all = ProfileAggregation.PruneFullTree(root, 100, 200, 1);
        Program.Check(all.Children.Single().Value.PrunedNodes == 8, "a fully pruned subtree counts all original nodes");
        Conserved(all);
        var none = ProfileAggregation.PruneFullTree(root, 100, 200, 0);
        Program.Check(TreeNodes(none) == TreeNodes(root) && none.Children.Values.All(c => c.PrunedNodes == 0), "zero threshold retains the whole tree");
        var noD = ProfileAggregation.PruneFullTree(Node("root", 0, 0, Node("small", .1, 0)), 100, 0);
        Program.Check(noD.Children.Single().Value.PrunedNodes == 1, "an absent pool does not prevent pruning in the populated pool");
    }

    private static void FullBreakdownCoverage()
    {
        var report = ProfileAggregation.CumulativeCoverage(new[] { 5d, 40d, 10d, 30d, 15d }, 100);
        Program.Check(report.Counts.SequenceEqual(new[] { 2, 3, 4, 4 }) && report.DistinctFunctions == 5,
            "coverage sorts internally and counts exact 50/80/90/95 percent crossings");
        var exact = ProfileAggregation.CumulativeCoverage(new[] { 50d, 30d, 10d, 5d, 5d }, 100);
        Program.Check(exact.Counts.SequenceEqual(new[] { 1, 2, 3, 4 }), "coverage includes exact threshold equality without rounding percentages");
        var tail = ProfileAggregation.CumulativeCoverage(new[] { .009, .01, .001, 0d, 1d }, 1.02);
        Program.Check(tail.TailCount == 3 && Near(tail.TailMs, .01) < 1e-12 && tail.DistinctFunctions == 5,
            "tail contains only weights strictly below .01 ms per frame and retains exact summed weight");
        Program.Check(ProfileAggregation.CumulativeCoverage(new[] { 1d, 1d, 1d, 1d }, 4).Counts.SequenceEqual(new[] { 2, 4, 4, 4 }),
            "equal-weight coverage is deterministic");
        var empty = ProfileAggregation.CumulativeCoverage(Array.Empty<double>(), 0);
        Program.Check(empty.Counts.All(n => n == 0) && empty.DistinctFunctions == 0 && empty.TailCount == 0 && empty.TailMs == 0, "empty coverage is zero");
        Program.Check(ProfileAggregation.CumulativeCoverage(new[] { 0d, 0d }, 0).Counts.All(n => n == 0), "zero total needs zero functions for coverage");
        string longTemplate = "Outer<" + new string('x', 90) + "<Nested>>::Tick";
        Program.Check(ProfileAggregation.ShortTreeName("PlayerLoop") == "PlayerLoop" && ProfileAggregation.ShortTreeName(longTemplate) == "Outer<…>::Tick",
            "tree display shortening leaves ordinary symbols intact and elides long nested templates");
    }

    private const string RequestId = "44fa9b08ac6a4ec691fc03a04028f311";
    private static string Hex(ulong address) => "0x" + address.ToString("X16", CultureInfo.InvariantCulture);
    private static string Ok(ulong address, ulong start, ulong size, string name = "Game.Type:Update ()")
        => Hex(address) + "\tok\t" + Hex(start) + "\t" + size.ToString(CultureInfo.InvariantCulture) + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(name));
    private static string Miss(ulong address) => Hex(address) + "\tmiss\t\t\t";
    private static JitTraceIdentity CapturedJitTrace() => new JitTraceIdentity(1234, "EscapeFromTarkov.exe", At(1), At(10));
    private static string[] Sidecar(params string[] rows) => new[]
    {
        "#ftc-jit-symbols-v1",
        "#requestId="+RequestId,
        "#processId=1234",
        "#processStartUtc="+T0.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'",CultureInfo.InvariantCulture),
        "#capturedUtc=2026-10-30T00:10:00.0000000Z",
        "#domain=0x000001ABC0000000",
        "#imageName=EscapeFromTarkov.exe",
        "#firstSampleUtc=2026-10-30T00:00:01.0000000Z",
        "#lastSampleUtc=2026-10-30T00:00:10.0000000Z",
        "address\tstatus\tcodeStart\tcodeSize\tnameBase64",
    }.Concat(rows).ToArray();
    private static void InvalidJit(Action action, string message)
    {
        try
        {
            action();
        }
        catch (InvalidDataException)
        {
            Program.Check(true, message);
            return;
        }
        throw new InvalidOperationException("Expected InvalidDataException: " + message);
    }
    private static void InvalidSidecar(string[] lines, string message) => InvalidJit(() => JitSymbolMap.Parse(lines), message);

    private static void JitRangeLookup()
    {
        // Deliberately reverse the ranges; two requested addresses name one body.
        var map = JitSymbolMap.Parse(Sidecar(Ok(0x305, 0x300, 0x10, "Late"), Ok(0x108, 0x100, 0x10, "First"),
            Ok(0x105, 0x100, 0x10, "First"), Ok(0x115, 0x110, 0x10, "Adjacent"), Miss(0x10a)));
        Program.Check(map.Records.Count == 5 && map.Records[0x10a] == null, "exact misses are retained as null records");
        Program.Check(map.Lookup(0x105) == map.Records[0x105] && map.Lookup(0x105).Address == 0x105, "exact requested hit takes precedence over deduplicated ranges");
        Program.Check(map.Lookup(0x108).Address == 0x108, "distinct exact addresses sharing one code range remain distinct records");
        Program.Check(map.Lookup(0x100)?.Name == "First" && map.Lookup(0x10f)?.Name == "First", "range start and final byte are included after unsorted input is sorted");
        Program.Check(map.Lookup(0x110)?.Name == "Adjacent" && map.Lookup(0x11f)?.Name == "Adjacent", "adjacent range starts at the previous exclusive end");
        Program.Check(map.Lookup(0x10a) == null, "exact miss masks a containing range");
        Program.Check(map.Lookup(0x300)?.Name == "Late" && map.Lookup(0x30f)?.Name == "Late", "binary search finds the high range boundaries");
        foreach (ulong address in new ulong[] { 0, 0xff, 0x120, 0x2ff, 0x310, ulong.MaxValue })
            Program.Check(map.Lookup(address) == null, "outside/gap address is unresolved: " + Hex(address));
        var empty = JitSymbolMap.Parse(Sidecar());
        Program.Check(empty.Records.Count == 0 && empty.Lookup(1) == null, "empty response has no range match");
        var misses = JitSymbolMap.Parse(Sidecar(Miss(1)));
        Program.Check(misses.Records.ContainsKey(1) && misses.Lookup(1) == null && misses.Lookup(2) == null, "miss-only response has no range match");
        var last = JitSymbolMap.Parse(Sidecar(Ok(ulong.MaxValue - 1, ulong.MaxValue - 15, 15, "End")));
        Program.Check(
            last.Lookup(ulong.MaxValue - 15)?.Name == "End" && last.Lookup(ulong.MaxValue - 1)?.Name == "End" && last.Lookup(ulong.MaxValue) == null,
            "highest representable range end remains exclusive");
    }

    private static void JitOverlaps()
    {
        foreach (var rows in new[]
        {
            new[]{Ok(0x101,0x100,0x20),Ok(0x119,0x118,0x20)},
            new[]{Ok(0x101,0x100,0x40),Ok(0x111,0x110,0x10)},
            new[]{Ok(0x101,0x100,0x20,"One"),Ok(0x102,0x100,0x20,"Other")},
            new[]{Ok(0x101,0x100,0x20),Ok(0x102,0x100,0x10)},
            new[]{Ok(0x101,0x100,0x20),Ok(0x121,0x120,0x20),Ok(0x119,0x118,0x10)},
        })
            InvalidSidecar(Sidecar(rows), "non-identical partial, contained, same-start or conflicting overlap is rejected");
        var adjacent = JitSymbolMap.Parse(Sidecar(Ok(0x111, 0x110, 16, "Two"), Ok(0x101, 0x100, 16, "One")));
        Program.Check(adjacent.Lookup(0x10f)?.Name == "One" && adjacent.Lookup(0x110)?.Name == "Two", "touching ranges are legal");
    }

    private static void JitIdentity()
    {
        var map = JitSymbolMap.Parse(Sidecar(Miss(1)));
        Program.Check(map.RequestId == RequestId && map.Identity == new JitProcessIdentity(1234, T0), "request and process identity metadata is preserved");
        var captured = CapturedJitTrace();
        Program.Check(map.TraceIdentity == captured, "trace image name and first/last sample identity metadata is preserved");
        // ETW process creation time is deliberately not needed by the live-process proof.
        map.ValidateIdentity(captured);
        map.ValidateIdentity(captured with { ImageName = "ESCAPEFROMTARKOV.EXE", FirstSampleUtc = At(1).ToOffset(TimeSpan.FromHours(3)) });
        InvalidJit(() => map.ValidateIdentity(captured with { ProcessId = 4321 }), "PID mismatch is rejected");
        InvalidJit(() => map.ValidateIdentity(captured with { ImageName = "Other.exe" }), "image name mismatch is rejected");
        InvalidJit(() => map.ValidateIdentity(captured with { FirstSampleUtc = At(1).AddTicks(1) }), "first sample mismatch by one tick is rejected");
        InvalidJit(() => map.ValidateIdentity(captured with { LastSampleUtc = At(10).AddTicks(1) }), "last sample mismatch by one tick is rejected");
        InvalidJit(() => map.ValidateIdentity(null), "missing captured trace identity is rejected");
        foreach (string start in new[] { "2026-10-30T00:00:01.0000000Z", "2026-10-30T00:00:01.0000001Z" })
        {
            var lines = Sidecar(Miss(1));
            lines[3] = "#processStartUtc=" + start;
            InvalidSidecar(lines, "resolver start equal to or later than the trace's first sample is rejected");
        }
        var justBefore = Sidecar(Miss(1));
        justBefore[3] = "#processStartUtc=2026-10-30T00:00:00.9999999Z";
        JitSymbolMap.Parse(justBefore).ValidateIdentity(captured);
        var singleInstant = Sidecar(Miss(1));
        singleInstant[8] = "#lastSampleUtc=2026-10-30T00:00:01Z";
        JitSymbolMap.Parse(singleInstant).ValidateIdentity(captured with { LastSampleUtc = At(1) });
    }

    private static void JitParsing()
    {
        const string name = "Namespace.类型:Method\t(arg)\nλ";
        var valid = JitSymbolMap.Parse(Sidecar(Ok(0x105, 0x100, 16, name), Miss(0x500)));
        Program.Check(valid.Lookup(0x105).Name == name, "base64 decodes tabs, newlines and non-ASCII UTF-8 names exactly");
        var reordered = Sidecar(Miss(1));
        Array.Reverse(reordered, 1, 8);
        Program.Check(JitSymbolMap.Parse(reordered).RequestId == RequestId, "all required metadata may precede the header in any order");
        var noFraction = Sidecar(Miss(1));
        noFraction[3] = "#processStartUtc=2026-10-30T00:00:00Z";
        Program.Check(JitSymbolMap.Parse(noFraction).Identity.ProcessStartUtc == T0, "ISO UTC timestamp without fractional seconds is valid");
        foreach (var replacement in new (int Index, string Value)[]
        {
            (0,"#ftc-jit-symbols-v2"),(0,"#ftc-jit-request-v1"),(0,""),
            (1,"#requestId=44fa9b08-ac6a-4ec6-91fc-03a04028f311"),(1,"#requestId=not-a-guid"),
            (1,"#requestId= "+RequestId),(1,"#requestId="+RequestId+" "),
            (2,"#processId=0"),(2,"#processId=-1"),(2,"#processId=+1234"),(2,"#processId= 1234"),(2,"#processId=2147483648"),
            (3,"#processStartUtc="),(3,"#processStartUtc=2026-10-30T00:00:00+00:00"),(3,"#processStartUtc=2026-10-30T03:00:00+03:00"),
            (3,"#processStartUtc=2026-10-30T00:00:00"),(3,"#processStartUtc=2026-02-30T00:00:00Z"),
            (3,"#processStartUtc=2026-10-30T00:00:00.Z"),(3,"#processStartUtc=2026-10-30T00:00:00.12345678Z"),
            (3,"#processStartUtc=2026-10-30T00:00:00z"),(3,"#processStartUtc=2026-10-30T00:00:00Z "),
            (4,"#capturedUtc=invalid"),(4,"#capturedUtc=2026-10-30T00:10:00+00:00"),
            (5,"#domain=0x1"),(5,"#domain=0x0000000000000000"),(5,"#unknown=value"),
            (6,"#imageName="),(6,"#imageName= "),(6,"#imageName=C:\\Game\\EscapeFromTarkov.exe"),
            (6,"#imageName=Game/EscapeFromTarkov.exe"),(6,"#imageName=Escape\tFromTarkov.exe"),
            (7,"#firstSampleUtc=invalid"),(7,"#firstSampleUtc=2026-10-30T00:00:11.0000000Z"),
            (8,"#lastSampleUtc=invalid"),(8,"#lastSampleUtc=2026-10-30T00:00:00.5000000Z"),
            (9,"address status codeStart codeSize nameBase64"),(9,"address\tstatus\tcodeStart\tcodeSize\tnameBase64\t"),
        })
        {
            var lines = Sidecar(Miss(1));
            lines[replacement.Index] = replacement.Value;
            InvalidSidecar(lines, "strict metadata/header rejects " + replacement.Value);
        }
        var complete = Sidecar(Miss(1));
        InvalidSidecar(Array.Empty<string>(), "missing magic/version");
        InvalidSidecar(complete.Take(9).ToArray(), "missing header");
        for (int index = 1; index <= 8; index++)
            InvalidSidecar(complete.Where((_, i) => i != index).ToArray(), "missing required identity/diagnostic metadata");
        InvalidSidecar(complete.Take(6).Concat(new[] { complete[1] }).Concat(complete.Skip(6)).ToArray(), "duplicate metadata");
        InvalidSidecar(complete.Take(6).Concat(new[] { "#extra=unexpected" }).Concat(complete.Skip(6)).ToArray(), "unknown extra metadata");
        InvalidSidecar(Sidecar(Miss(1), "#capturedUtc=2026-10-30T00:10:00Z"), "metadata after header");
        foreach (string row in new[]
        {
            "",null,"0x0000000000000001\tmiss","0x0000000000000001\tmiss\t\t\t\t",
            "0x0000000000000001\tMISS\t\t\t","0x0000000000000001\tunknown\t\t\t",
            "0x0000000000000001\tmiss\t0x0000000000000001\t\t",
            "0x0000000000000001\tmiss\t\t1\t","0x0000000000000001\tmiss\t\t\tQQ==",
            "0x1\tmiss\t\t\t","0X0000000000000001\tmiss\t\t\t","0x000000000000000g\tmiss\t\t\t",
            "0x0000000000000000\tmiss\t\t\t"," 0x0000000000000001\tmiss\t\t\t",
            "0x0000000000000100\tok\t0x100\t16\tQQ==",
            "0x0000000000000100\tok\t0x0000000000000000\t512\tQQ==",
            "0x0000000000000100\tok\t0x0000000000000100\t0\tQQ==",
            "0x0000000000000100\tok\t0x0000000000000100\t-1\tQQ==",
            "0x0000000000000100\tok\t0x0000000000000100\t+1\tQQ==",
            "0x0000000000000100\tok\t0x0000000000000100\t 1\tQQ==",
            "0x0000000000000100\tok\t0x0000000000000100\t0x10\tQQ==",
            "0x0000000000000100\tok\t0x0000000000000100\t18446744073709551616\tQQ==",
            Ok(0xff,0x100,16),Ok(0x110,0x100,16),Ok(ulong.MaxValue,ulong.MaxValue-1,2),
            "0x0000000000000100\tok\t0x0000000000000100\t16\t",
            "0x0000000000000100\tok\t0x0000000000000100\t16\tnot-base64",
            "0x0000000000000100\tok\t0x0000000000000100\t16\tQ Q==",
            "0x0000000000000100\tok\t0x0000000000000100\t16\tQR==",
            "0x0000000000000100\tok\t0x0000000000000100\t16\t/w==",
            "0x0000000000000100\tok\t0x0000000000000100\t16\twK8=",
        })
            InvalidSidecar(Sidecar(row), "strict TSV rejects malformed row: " + row);
        foreach (var rows in new[]
        {
            new[]{Miss(1),Miss(1)},new[]{Ok(0x101,0x100,16),Ok(0x101,0x100,16)},
            new[]{Ok(0x101,0x100,16,"One"),Ok(0x101,0x100,16,"Other")},
            new[]{Ok(0x101,0x100,16),Miss(0x101)},new[]{Miss(0x101),Ok(0x101,0x100,16)},
        })
            InvalidSidecar(Sidecar(rows), "duplicate requested addresses are rejected, identical or conflicting");
    }

    private static void JitNamedJoin()
    {
        const string managed = "Game.Player:Tick ()";
        var map = JitSymbolMap.Parse(Sidecar(Ok(0x101, 0x100, 16, managed), Miss(0x500)));
        map.ValidateIdentity(CapturedJitTrace());
        // Independently exercise decoded-name compatibility with pure aggregation,
        // without asserting how Program's separate managed report joins frames.
        var sample = new Sample(At(2), 1, 3, new[] { map.Lookup(0x101).Name, "NativeLeaf", "PlayerLoop" },
            new[] { "[Mono JIT]", "UnityPlayer.dll", "UnityPlayer.dll" });
        var caller = new Sample(At(3), 1, 2, new[] { "NativeLeaf", map.Lookup(0x102).Name, "PlayerLoop" },
            new[] { "UnityPlayer.dll", "[Mono JIT]", "UnityPlayer.dll" });
        var report = ProfileAggregation.Analyze(new[] { sample, caller }, new[] { A("A1", 0, 1, 11) }, Array.Empty<Bucket>());
        var stats = report.Arms.Single().Main;
        Program.Check(stats.TotalMs == 5 && stats.InclusiveMs[managed] == 5, "synthetic named sidecar join preserves sample weights and inclusive managed ancestry");
        Program.Check(stats.ExclusiveMs["NativeLeaf"] == 2 && !stats.ExclusiveMs.ContainsKey(managed), "managed name does not convert managed leaf time into native exclusive CPU");
        Program.Check(sample.Functions[1] == "NativeLeaf" && caller.Functions[0] == "NativeLeaf", "native image-backed names remain unchanged by the synthetic join");
        Program.Check(map.Lookup(0x500) == null && map.Lookup(0x600) == null, "explicit misses and unknown addresses remain unresolved");
        Program.Check(report.Compare.Any(r => r.Kind == "function" && r.Name == managed), "joined managed method appears in named inclusive reports");
    }
}
