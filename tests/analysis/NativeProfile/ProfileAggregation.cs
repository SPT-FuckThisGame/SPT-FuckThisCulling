using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace FuckThisCulling.NativeProfile;

// Pure aggregation over already-symbolized CPU samples. No TraceProcessor types, so
// the unit tests link this file (and the sample/report types it uses) directly and the ETL adapter stays replaceable.
internal static class ProfileAggregation
{
    internal const string UnityPlayerModule = "UnityPlayer.dll";
    internal const string TotalName = "(total)";
    internal const int TopFunctions = 200;
    private static readonly Regex PlayerLoop = new Regex("PlayerLoop", RegexOptions.CultureInvariant);
    private static readonly Regex WaitOrSync = new Regex(
        "Wait|Sleep|DelayExecution|CriticalSection|SRWLock|ConditionVariable|WakeByAddress|SignalAndWait|SetEvent|ResetEvent|PulseEvent|" +
        "ReleaseSemaphore|ReleaseMutex|AcquireResource|ReleaseResource|RunOnce|YieldExecution|SwitchToThread",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    // Samples are leaf-first. A Unity image without a resolved function is not
    // named Unity work, and a module-less leaf is the managed/JIT category.
    internal static string ClassifyLeaf(Sample sample)
    {
        if (sample.Modules.Length == 0 && sample.Functions.Length == 0)
            return "other:unknown";
        string module = sample.Modules.Length > 0 ? sample.Modules[0] : null;
        string function = sample.Functions.Length > 0 ? sample.Functions[0] : null;
        if (string.IsNullOrWhiteSpace(module))
            return "managed-jit";
        if (string.Equals(module, UnityPlayerModule, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(function))
            return "UnityPlayer";
        if (string.Equals(module, "mono-2.0-bdwgc.dll", StringComparison.OrdinalIgnoreCase))
            return "mono-runtime";
        if (IsKernelModule(module) ||
           ((string.Equals(module, "ntdll.dll", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(module, "KernelBase.dll", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(module, "kernel32.dll", StringComparison.OrdinalIgnoreCase)) &&
            !string.IsNullOrWhiteSpace(function) && WaitOrSync.IsMatch(function)))
            return "kernel/wait";
        if (module.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
           (string.Equals(module, "d3d11.dll", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(module, "dxgi.dll", StringComparison.OrdinalIgnoreCase) ||
            module.StartsWith("nv", StringComparison.OrdinalIgnoreCase) ||
            module.StartsWith("amd", StringComparison.OrdinalIgnoreCase) ||
            module.StartsWith("ig", StringComparison.OrdinalIgnoreCase)))
            return "graphics-driver";
        return "other:" + module;
    }

    private static bool IsKernelModule(string module)
        => module.EndsWith(".sys", StringComparison.OrdinalIgnoreCase) ||
          string.Equals(module, "ntoskrnl.exe", StringComparison.OrdinalIgnoreCase) ||
          string.Equals(module, "ntkrnlmp.exe", StringComparison.OrdinalIgnoreCase) ||
          string.Equals(module, "ntkrnlpa.exe", StringComparison.OrdinalIgnoreCase) ||
          string.Equals(module, "ntkrpamp.exe", StringComparison.OrdinalIgnoreCase) ||
          string.Equals(module, "hal.dll", StringComparison.OrdinalIgnoreCase);

    // Pick one phase: the innermost matching frame, then the first configured
    // regex for that frame. Mono contributes only explicitly configured GC work.
    internal static string SelectPhase(Sample sample, IReadOnlyList<Bucket> phases)
    {
        int count = Math.Min(sample.Functions.Length, sample.Modules.Length);
        for (int i = 0; i < count; i++)
        {
            string function = sample.Functions[i];
            string module = sample.Modules[i];
            if (string.IsNullOrWhiteSpace(function))
                continue;
            bool unity = string.Equals(module, UnityPlayerModule, StringComparison.OrdinalIgnoreCase);
            bool mono = string.Equals(module, "mono-2.0-bdwgc.dll", StringComparison.OrdinalIgnoreCase);
            if (!unity && !mono)
                continue;
            foreach (var phase in phases)
                if ((unity || (mono && string.Equals(phase.Name, "GC", StringComparison.Ordinal))) && phase.Pattern.IsMatch(function))
                    return phase.Name;
        }
        return "unattributed";
    }

    internal static double MsPerFrame(double ms, double seconds, long frameCount)
        => seconds > 0 && !double.IsInfinity(seconds) && frameCount > 0 ? ms / frameCount : double.NaN;

    // Most samples carrying any PlayerLoop frame; ties choose the lower thread id.
    internal static int SelectMainThread(IEnumerable<Sample> samples)
    {
        var counts = new Dictionary<int, long>();
        foreach (var sample in samples)
            if (sample.Functions.Any(f => f != null && PlayerLoop.IsMatch(f)))
                counts[sample.ThreadId] = (counts.TryGetValue(sample.ThreadId, out var n) ? n : 0) + 1;
        int best = -1;
        long bestCount = 0;
        foreach (var item in counts)
            if (item.Value > bestCount || (item.Value == bestCount && item.Key < best))
            {
                best = item.Key;
                bestCount = item.Value;
            }
        return best;
    }

    internal static ProfileReport Analyze(IReadOnlyList<Sample> samples, IReadOnlyList<Arm> arms, IReadOnlyList<Bucket> buckets)
    {
        var report = new ProfileReport();
        foreach (var arm in arms)
        {
            if (arm.Eligible)
            {
                report.Arms.Add(new ArmStats { Arm = arm });
                continue;
            }
            string why = !arm.Completed ? "incomplete" : arm.Paused ? "paused" : "no warm-up end";
            report.Warnings.Add("excluded arm " + arm.Label + " (" + why + ")");
        }
        report.MainThread = SelectMainThread(samples);
        if (report.MainThread < 0)
            report.Warnings.Add("no PlayerLoop frame found; main-thread scope is empty");
        foreach (var stats in report.Arms)
        {
            stats.Main.Seconds = stats.All.Seconds = stats.Arm.Seconds;
        }
        var matched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sample in samples)
        {
            foreach (var stats in report.Arms)
            {
                if (!stats.Arm.Contains(sample.Time))
                    continue;
                Accumulate(stats.All, sample, buckets, matched);
                if (sample.ThreadId == report.MainThread)
                    Accumulate(stats.Main, sample, buckets, matched);
            }
        }
        if (report.Arms.Count == 0)
            return report;
        if (!report.Arms.Any(a => a.Arm.IsD) || report.Arms.All(a => a.Arm.IsD))
            report.Warnings.Add("A/D comparison needs at least one eligible arm of each mode");
        foreach (bool main in new[] { true, false })
        {
            string scope = main ? "main" : "all";
            var a = report.Arms.Where(x => !x.Arm.IsD).Select(x => x.Scope(main)).ToList();
            var d = report.Arms.Where(x => x.Arm.IsD).Select(x => x.Scope(main)).ToList();
            report.Compare.Add(Row(scope, "total", TotalName, a, d, s => s.TotalPerSecond, s => 1d));
            foreach (var bucket in buckets)
                report.Compare.Add(Row(scope, "bucket", bucket.Name, a, d, s => s.BucketPerSecond(bucket.Name), s => s.BucketShare(bucket.Name)));
            var top = report.Arms.Select(x => x.Scope(main)).SelectMany(s => s.InclusiveMs.Select(kv => (kv.Key, PerSecond: s.PerSecond(kv.Value))))
                .GroupBy(x => x.Key, StringComparer.Ordinal).Select(g => (g.Key, Sum: g.Sum(x => x.PerSecond)))
                .OrderByDescending(x => x.Sum).ThenBy(x => x.Key, StringComparer.Ordinal).Take(TopFunctions).Select(x => x.Key);
            foreach (var function in top)
                report.Compare.Add(Row(scope, "function", function, a, d, s => s.InclusivePerSecond(function),
                    s => s.TotalMs > 0 ? (s.InclusiveMs.TryGetValue(function, out var ms) ? ms : 0) / s.TotalMs : double.NaN));
            // Pair A<n> with D<n>: the schedule A1,D1,D2,A2,... makes each pair adjacent.
            foreach (var dArm in report.Arms.Where(x => x.Arm.IsD))
            {
                string number = dArm.Arm.Label.Substring(1);
                var aArm = report.Arms.FirstOrDefault(x => !x.Arm.IsD && x.Arm.Label.Substring(1) == number);
                if (aArm == null || report.Arms.First(x => x.Arm.Label == dArm.Arm.Label) != dArm)
                    continue;
                string pair = "A" + number + "/D" + number;
                AddPair(report, scope, pair, TotalName, aArm.Scope(main).TotalPerSecond, dArm.Scope(main).TotalPerSecond);
                foreach (var bucket in buckets)
                    AddPair(report, scope, pair, bucket.Name, aArm.Scope(main).BucketPerSecond(bucket.Name), dArm.Scope(main).BucketPerSecond(bucket.Name));
            }
        }
        return report;
    }

    // Keep sampled milliseconds intact: the report's pooled frame counts are the
    // denominators, not an unweighted average of per-arm rates.
    internal static FullBreakdownReport BuildFullBreakdown(IReadOnlyList<Sample> samples, int main,
        IReadOnlyList<Arm> arms, IReadOnlyList<Bucket> phases, IReadOnlyDictionary<string, long> frameCounts,
        Func<Sample, string> managedLeafName)
    {
        var report = new FullBreakdownReport();
        var eligible = new List<Arm>();
        foreach (var arm in arms)
        {
            if (!arm.Eligible)
                continue;
            if (!frameCounts.TryGetValue(arm.Label, out var count) || count <= 0)
                throw new InvalidDataException("full breakdown requires a positive frame count for eligible arm " + arm.Label);
            eligible.Add(arm);
            if (arm.IsD)
                report.DFrames = checked(report.DFrames + count);
            else
                report.AFrames = checked(report.AFrames + count);
        }
        var threadRoots = new HashSet<FullTreeNode>();
        var dispatch = new HashSet<FullTreeNode>();
        foreach (var sample in samples)
        {
            if (sample.ThreadId != main)
                continue;
            // Resolve a managed name at most once for an included sample.
            string leafName = null;
            string category = null;
            string phase = null;
            foreach (var arm in eligible)
            {
                if (!arm.Contains(sample.Time))
                    continue;
                if (leafName == null)
                {
                    int depth = Math.Max(sample.Functions.Length, sample.Modules.Length);
                    category = ClassifyLeaf(sample);
                    leafName = depth == 0 ? "(unknown stack)" :
                        string.IsNullOrWhiteSpace(FrameModule(sample, 0)) ?
                            managedLeafName?.Invoke(sample) : NativeFrameName(sample, 0);
                    if (string.IsNullOrWhiteSpace(leafName))
                        leafName = "managed-jit (unresolved)";
                    phase = SelectPhase(sample, phases);
                }
                int pool = arm.IsD ? 1 : 0;
                double weight = sample.WeightMs;
                report.TotalMs[pool] += weight;
                AddWeight(report.Leaves, (category, leafName), pool, weight);
                AddWeight(report.PhaseLeaves, (phase, category, leafName), pool, weight);
                AddWeight(report.Categories, category, pool, weight);
                AddWeight(report.Phases, phase, pool, weight);
                AddFullStack(report.Root, sample, leafName, pool, weight, threadRoots, dispatch);
            }
        }
        CollapseFullTree(report.Root, true, threadRoots, dispatch);
        return report;
    }

    private static string FrameModule(Sample sample, int index) => index < sample.Modules.Length ? sample.Modules[index] : null;
    private static string NativeFrameName(Sample sample, int index)
    {
        string function = index < sample.Functions.Length ? sample.Functions[index] : null;
        return !string.IsNullOrWhiteSpace(function) ? function : FrameModule(sample, index) + "!?";
    }
    private static void AddWeight<TKey>(Dictionary<TKey, double[]> map, TKey key, int pool, double weight)
    {
        if (!map.TryGetValue(key, out var values))
        {
            values = new double[2];
            map.Add(key, values);
        }
        values[pool] += weight;
    }
    private static void AddFullStack(FullTreeNode root, Sample sample, string leafName, int pool, double weight,
        HashSet<FullTreeNode> threadRoots, HashSet<FullTreeNode> dispatch)
    {
        root.InclusiveMs[pool] += weight;
        var node = root;
        int depth = Math.Max(sample.Functions.Length, sample.Modules.Length);
        if (depth == 0)
        {
            node = FullChild(node, "(unknown stack)");
            node.InclusiveMs[pool] += weight;
        }
        for (int i = depth - 1; i >= 0; i--)
        {
            string module = FrameModule(sample, i);
            string name;
            bool managed = string.IsNullOrWhiteSpace(module);
            if (managed)
            {
                while (i > 0 && string.IsNullOrWhiteSpace(FrameModule(sample, i - 1)))
                    i--;
                name = "[managed] " + (i == 0 ? leafName : "(managed code)");
            }
            else
                name = NativeFrameName(sample, i);
            node = FullChild(node, name);
            node.InclusiveMs[pool] += weight;
            if (!managed)
            {
                if (string.Equals(module, "ntdll.dll", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(module, "kernel32.dll", StringComparison.OrdinalIgnoreCase) ||
                   name.EndsWith("RtlUserThreadStart", StringComparison.Ordinal) ||
                   name.EndsWith("BaseThreadInitThunk", StringComparison.Ordinal))
                    threadRoots.Add(node);
                if (string.Equals(module, UnityPlayerModule, StringComparison.OrdinalIgnoreCase) &&
                   name.Contains("PlayerLoop") && !IsCanonicalPlayerLoop(name))
                    dispatch.Add(node);
            }
        }
        node.SelfMs[pool] += weight;
    }
    private static bool IsCanonicalPlayerLoop(string name)
    {
        int paren = name.IndexOf('(');
        string symbol = (paren < 0 ? name : name.Substring(0, paren)).TrimEnd();
        return symbol == "PlayerLoop" || symbol.EndsWith("!PlayerLoop", StringComparison.Ordinal);
    }
    private static FullTreeNode FullChild(FullTreeNode parent, string name)
    {
        if (!parent.Children.TryGetValue(name, out var child))
        {
            child = new FullTreeNode(name);
            parent.Children.Add(name, child);
        }
        return child;
    }
    private static void CollapseFullTree(FullTreeNode node, bool rootChain, HashSet<FullTreeNode> threadRoots, HashSet<FullTreeNode> dispatch)
    {
        var children = node.Children.Values.ToArray();
        node.Children.Clear();
        foreach (var original in children)
        {
            bool threadChain = rootChain && threadRoots.Contains(original);
            CollapseFullTree(original, threadChain, threadRoots, dispatch);
            var child = original;
            while (child.Children.Count == 1 && ((rootChain && threadRoots.Contains(child)) || dispatch.Contains(child)))
            {
                var next = child.Children.Values.First();
                for (int pool = 0; pool < 2; pool++)
                {
                    next.InclusiveMs[pool] += child.SelfMs[pool];
                    next.SelfMs[pool] += child.SelfMs[pool];
                }
                child = next;
            }
            if (node.Children.TryGetValue(child.Name, out var existing))
                MergeFullTree(existing, child);
            else
                node.Children.Add(child.Name, child);
        }
    }
    private static void MergeFullTree(FullTreeNode target, FullTreeNode source)
    {
        for (int pool = 0; pool < 2; pool++)
        {
            target.InclusiveMs[pool] += source.InclusiveMs[pool];
            target.SelfMs[pool] += source.SelfMs[pool];
        }
        target.PrunedNodes += source.PrunedNodes;
        foreach (var child in source.Children.Values)
        {
            if (target.Children.TryGetValue(child.Name, out var existing))
                MergeFullTree(existing, child);
            else
                target.Children.Add(child.Name, child);
        }
    }

    internal static FullTreeNode PruneFullTree(FullTreeNode root, long aFrames, long dFrames, double threshold = .02)
    {
        var copy = new FullTreeNode(root.Name) { PrunedNodes = root.PrunedNodes };
        Array.Copy(root.InclusiveMs, copy.InclusiveMs, 2);
        Array.Copy(root.SelfMs, copy.SelfMs, 2);
        int removed = 0;
        var remainder = new double[2];
        foreach (var child in root.Children.Values)
        {
            double a = aFrames > 0 ? child.InclusiveMs[0] / aFrames : 0;
            double d = dFrames > 0 ? child.InclusiveMs[1] / dFrames : 0;
            if (a < threshold && d < threshold)
            {
                removed += FullNodeCount(child);
                for (int pool = 0; pool < 2; pool++)
                    remainder[pool] += child.InclusiveMs[pool];
            }
            else
                copy.Children.Add(child.Name, PruneFullTree(child, aFrames, dFrames, threshold));
        }
        if (removed > 0)
        {
            var other = new FullTreeNode("(other, " + removed.ToString(CultureInfo.InvariantCulture) + " nodes)") { PrunedNodes = removed };
            for (int pool = 0; pool < 2; pool++)
                other.InclusiveMs[pool] = other.SelfMs[pool] = remainder[pool];
            if (copy.Children.TryGetValue(other.Name, out var existing))
                MergeFullTree(existing, other);
            else
                copy.Children.Add(other.Name, other);
        }
        return copy;
    }
    private static int FullNodeCount(FullTreeNode node)
        => node.PrunedNodes > 0 ? node.PrunedNodes : 1 + node.Children.Values.Sum(FullNodeCount);

    internal static CoverageReport CumulativeCoverage(IEnumerable<double> descendingMs, double totalMs)
    {
        var weights = descendingMs.OrderByDescending(ms => ms).ToArray();
        var report = new CoverageReport { DistinctFunctions = weights.Length };
        var fractions = new[] { .5, .8, .9, .95 };
        double sum = 0;
        int next = 0;
        for (int i = 0; i < weights.Length; i++)
        {
            double weight = weights[i];
            if (weight < .01)
            {
                report.TailCount++;
                report.TailMs += weight;
            }
            sum += weight;
            if (totalMs > 0)
                while (next < fractions.Length && sum >= totalMs * fractions[next])
                    report.Counts[next++] = i + 1;
        }
        if (totalMs > 0)
            while (next < fractions.Length)
                report.Counts[next++] = weights.Length;
        return report;
    }

    internal static string ShortTreeName(string name)
    {
        if (name.Length <= 80)
            return name;
        var shortened = new StringBuilder();
        int depth = 0;
        foreach (char c in name)
        {
            if (c == '<')
            {
                if (depth++ == 0)
                    shortened.Append("<…>");
            }
            else if (c == '>' && depth > 0)
                depth--;
            else if (depth == 0)
                shortened.Append(c);
        }
        return shortened.ToString();
    }

    private static void Accumulate(ScopeStats scope, Sample sample, IReadOnlyList<Bucket> buckets, HashSet<string> seen)
    {
        double w = sample.WeightMs;
        scope.TotalMs += w;
        foreach (var bucket in buckets)
            if (sample.Functions.Any(f => f != null && bucket.Pattern.IsMatch(f)))
                Add(scope.BucketMs, bucket.Name, w);
        if (sample.Functions.Length > 0 && sample.Functions[0] != null && sample.Modules.Length > 0 &&
           string.Equals(sample.Modules[0], UnityPlayerModule, StringComparison.OrdinalIgnoreCase))
            Add(scope.ExclusiveMs, sample.Functions[0], w);
        seen.Clear();
        foreach (var function in sample.Functions)
            if (function != null && seen.Add(function))
                Add(scope.InclusiveMs, function, w);
    }
    private static void Add(Dictionary<string, double> map, string key, double value) => map[key] = (map.TryGetValue(key, out var old) ? old : 0) + value;
    private static CompareRow Row(
        string scope, string kind, string name, List<ScopeStats> a, List<ScopeStats> d, Func<ScopeStats, double> value, Func<ScopeStats, double> share)
    {
        double am = a.Count == 0 ? double.NaN : a.Average(value);
        double dm = d.Count == 0 ? double.NaN : d.Average(value);
        double ds = d.Count == 0 ? double.NaN : d.Average(share);
        return new CompareRow(scope, kind, name, am, dm, dm - am, ds);
    }
    private static void AddPair(ProfileReport report, string scope, string pair, string name, double a, double d)
    {
        double delta = d - a;
        report.Pairs.Add(new PairRow(scope, pair, name, a, d, delta, double.IsNaN(delta) ? 0 : Math.Sign(delta)));
    }
}
