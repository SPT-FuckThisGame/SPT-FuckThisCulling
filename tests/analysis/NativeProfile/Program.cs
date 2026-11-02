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

namespace FuckThisCulling.NativeProfile;

// Attributes sampled native CPU time in matched A/D arms to named UnityPlayer functions.
// Thin TraceProcessor adapter; all policy lives in ProfileAggregation.
internal static class Program
{
    private const string Usage =
        "usage: NativeProfile --etl <file.etl> --arms <runtime-*.csv.arms.csv> --buckets <buckets.json> --out <dir> " +
        "[--phases <phases.json> --benchmark <runtime.csv>] [--dump-frames N] [--arm-mode A|D] [--process EscapeFromTarkov.exe] " +
        "[--symbols <symbol path>] [--export-jit-addresses <request.tsv>] [--jit-symbols <symbols.tsv>] [--full-breakdown]";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static int Main(string[] args)
    {
        var options = ParseArgs(args);
        if (options == null || !options.ContainsKey("etl") || !options.ContainsKey("arms") || !options.ContainsKey("buckets") || !options.ContainsKey("out"))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        if (!File.Exists(options["arms"]))
        {
            Console.Error.WriteLine("arms sidecar not found: " + options["arms"]);
            return 2;
        }
        if (!File.Exists(options["etl"]))
        {
            Console.Error.WriteLine("ETL trace not found: " + options["etl"]);
            return 2;
        }
        var arms = ReadArms(options["arms"]);
        if (options.TryGetValue("arm-mode", out var mode))
            arms = arms.Where(a => mode == "D" ? a.IsD : !a.IsD).ToList();
        if (!arms.Any(a => a.Eligible))
        {
            Console.Error.WriteLine("no eligible arms (completed, unpaused, with warm-up end) in " + options["arms"]);
            return 2;
        }
        var buckets = ReadBuckets(options["buckets"]);
        string process = options.TryGetValue("process", out var p) ? p : "EscapeFromTarkov.exe";
        string repo = FindRepo();
        string symbols = options.TryGetValue("symbols", out var s) ? s :
            "srv*" + Path.Combine(repo, "artifacts", "symbols") + "*https://symbolserver.unity3d.com/;srv*" +
            Path.Combine(repo, "artifacts", "symbols") + "*https://msdl.microsoft.com/download/symbols";
        bool jitRequested = options.ContainsKey("export-jit-addresses") || options.ContainsKey("jit-symbols");
        TraceSamples captured;
        JitSymbolMap jit = null;
        try
        {
            if (options.TryGetValue("jit-symbols", out var jitPath))
                jit = JitSymbolMap.Parse(File.ReadLines(jitPath));
            captured = ReadSamples(options["etl"], process, symbols, Path.Combine(repo, "artifacts", "symcache"), arms, jitRequested);
            jit?.ValidateIdentity(captured.TraceIdentity);
        }
        catch (SymbolsMissingException error)
        {
            Console.Error.WriteLine(error.Message);
            return 3;
        }
        catch (Exception error) when (jitRequested && (error is InvalidDataException || error is IOException || error is FormatException || error is UnauthorizedAccessException))
        {
            Console.Error.WriteLine("JIT address workflow refused: " + error.Message);
            return 4;
        }
        var samples = captured.Samples;
        var report = ProfileAggregation.Analyze(samples, arms, buckets);
        if (jitRequested && report.MainThread < 0)
        {
            Console.Error.WriteLine("JIT address workflow refused: no PlayerLoop main thread found");
            return 4;
        }
        if (jitRequested)
            Console.WriteLine("JIT naming: leaf-only, using sampled InstructionPointer; no raw private-stack bridge or inclusive managed-stack naming.");
        if (options.TryGetValue("export-jit-addresses", out var requestPath))
            ExportJitAddresses(captured, report.MainThread, arms, requestPath);
        if (options.TryGetValue("dump-frames", out var dump))
            DumpFrames(samples, report.MainThread, arms, int.Parse(dump, Inv), options["out"]);
        if (options.TryGetValue("phases", out var phasePath))
        {
            string benchmark = options.TryGetValue("benchmark", out var csv) ? csv : options["arms"].Replace(".arms.csv", "");
            WritePhases(samples, report.MainThread, arms, ReadBuckets(phasePath), ReadFrameCounts(benchmark), options["out"]);
        }
        Write(report, buckets, options["out"]);
        if (jit != null)
        {
            string benchmark = options.TryGetValue("benchmark", out var csv) ? csv : options["arms"].Replace(".arms.csv", "");
            var phases = options.TryGetValue("phases", out var managedPhasePath) ? ReadBuckets(managedPhasePath) : new List<Bucket>();
            WriteManagedMethods(captured, report.MainThread, arms, phases, ReadFrameCounts(benchmark), jit, options["out"]);
        }
        if (options.ContainsKey("full-breakdown"))
        {
            string benchmark = options.TryGetValue("benchmark", out var csv) ? csv : options["arms"].Replace(".arms.csv", "");
            var phases = ReadBuckets(options.TryGetValue("phases", out var fullPhasePath) ? fullPhasePath : Path.Combine(repo, "tests", "analysis", "NativeProfile", "phases.json"));
            WriteFullBreakdown(captured, report.MainThread, arms, phases, ReadFrameCounts(benchmark), jit, options["out"]);
        }
        return 0;
    }

    private sealed class SymbolsMissingException : Exception
    {
        internal SymbolsMissingException(string m) : base(m)
        {
        }
    }

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
                return null;
            string key = args[i].Substring(2);
            if (key.Equals("full-breakdown", StringComparison.OrdinalIgnoreCase))
            {
                result[key] = "true";
                continue;
            }
            if (i + 1 >= args.Length)
                return null;
            result[key] = args[++i];
        }
        return result;
    }
    private static string FindRepo()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
                return dir.FullName;
        return Directory.GetCurrentDirectory();
    }

    // Header written by Benchmark: label,completed,paused,startUtc,warmupEndUtc,endUtc (flags 1/0, ISO "O", empty = missing).
    internal static List<Arm> ReadArms(string path)
    {
        var lines = File.ReadAllLines(path);
        if (lines.Length == 0 || lines[0].Trim() != "label,completed,paused,startUtc,warmupEndUtc,endUtc")
            throw new InvalidDataException("unexpected arms header in " + path);
        var arms = new List<Arm>();
        foreach (var line in lines.Skip(1))
        {
            if (line.Trim().Length == 0)
                continue;
            var f = line.Split(',');
            if (f.Length != 6)
                throw new InvalidDataException("bad arms row: " + line);
            DateTimeOffset? Time(string v) => v.Length == 0 ? null : DateTimeOffset.Parse(v, Inv, DateTimeStyles.RoundtripKind);
            var start = Time(f[3]);
            var end = Time(f[5]);
            if (start == null || end == null)
                throw new InvalidDataException("arm row missing start/end: " + line);
            arms.Add(new Arm(f[0], f[1] == "1", f[2] == "1", start.Value, Time(f[4]), end.Value));
        }
        return arms;
    }
    internal static List<Bucket> ReadBuckets(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.EnumerateArray().Select(e => new Bucket(e.GetProperty("name").GetString(),
            new Regex(e.GetProperty("pattern").GetString(), RegexOptions.CultureInvariant | RegexOptions.Compiled))).ToList();
    }

    private static readonly HashSet<string> SymbolizedImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ProfileAggregation.UnityPlayerModule, "ntdll.dll", "kernel32.dll", "KernelBase.dll", "mono-2.0-bdwgc.dll"
    };
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static void Log(string message) => Console.Error.WriteLine("[" + Clock.Elapsed.TotalSeconds.ToString("F0", Inv) + " s] " + message);
    private sealed class TraceSamples
    {
        internal readonly List<Sample> Samples = new();
        internal readonly Dictionary<Sample, ulong> LeafAddresses = new();
        internal JitProcessIdentity Identity;
        internal string ImageName;
        internal DateTimeOffset FirstSampleUtc = DateTimeOffset.MaxValue;
        internal DateTimeOffset LastSampleUtc = DateTimeOffset.MinValue;
        internal JitTraceIdentity TraceIdentity => Identity == null ? null : new JitTraceIdentity(Identity.ProcessId, ImageName, FirstSampleUtc, LastSampleUtc);
    }
    private static TraceSamples ReadSamples(string etl, string process, string symbolPath, string symCache, List<Arm> arms, bool jitRequested)
    {
        var eligible = arms.Where(a => a.Eligible).ToList();
        var first = eligible.Min(a => a.WarmupEnd.Value);
        var last = eligible.Max(a => a.End);
        var captured = new TraceSamples();
        var samples = captured.Samples;
        using (var trace = TraceProcessor.Create(etl, new TraceProcessorSettings { AllowLostEvents = true }))
        {
            var pendingCpu = trace.UseCpuSamplingData();
            var pendingSymbols = trace.UseSymbols();
            var pendingProcesses = trace.UseProcesses();
            Log("processing trace");
            trace.Process();
            var symbols = pendingSymbols.Result;
            Directory.CreateDirectory(symCache);
            // Symbolize only Unity, Mono (when symbols are available), and Windows wait/start
            // thunks. Graphics APIs/drivers and all unrelated images remain explicitly excluded.
            string processName = Path.GetFileNameWithoutExtension(process);
            var excluded = pendingProcesses.Result.Processes
                .Where(p => string.Equals(p.ImageName, process, StringComparison.OrdinalIgnoreCase))
                .SelectMany(p => p.Images).Select(i => i.FileName).Where(n => n != null && !SymbolizedImages.Contains(n))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            Log("loading symbols for " + string.Join(", ", SymbolizedImages) + " (" + excluded.Length + " other images excluded)");
            symbols.LoadSymbolsAsync(new SymCachePath(symCache), new RawSymbolPath(symbolPath), null, new[] { process, processName }, excluded).GetAwaiter().GetResult();
            Log("reading samples");
            bool unityPlayerSeen = false;
            bool unityPlayerSymbolized = false;
            foreach (var sample in pendingCpu.Result.Samples)
            {
                if (sample.Process == null || !string.Equals(sample.Process.ImageName, process, StringComparison.OrdinalIgnoreCase))
                    continue;
                var time = sample.Timestamp.DateTimeOffset;
                if (time < first || time >= last)
                    continue;
                if (jitRequested)
                {
                    var identity = new JitProcessIdentity(sample.Process.Id, sample.Process.CreateTime?.DateTimeOffset.ToUniversalTime());
                    if (captured.Identity == null)
                        captured.Identity = identity;
                    else if (captured.Identity != identity)
                        throw new InvalidDataException("eligible trace arms contain multiple process identities; split the trace/arms before JIT naming");
                    captured.ImageName = sample.Process.ImageName;
                    if (time < captured.FirstSampleUtc)
                        captured.FirstSampleUtc = time.ToUniversalTime();
                    if (time > captured.LastSampleUtc)
                        captured.LastSampleUtc = time.ToUniversalTime();
                }
                var frames = sample.Stack?.Frames;
                int count = frames?.Count ?? 0;
                var functions = new string[count];
                var modules = new string[count];
                for (int i = 0; i < count; i++)
                {
                    var frame = frames[i];
                    modules[i] = frame.Image?.FileName;
                    functions[i] = frame.Symbol?.FunctionName;
                    if (string.Equals(modules[i], ProfileAggregation.UnityPlayerModule, StringComparison.OrdinalIgnoreCase))
                    {
                        unityPlayerSeen = true;
                        if (functions[i] != null)
                            unityPlayerSymbolized = true;
                    }
                }
                var item = new Sample(time, sample.Thread?.Id ?? -1, (double)sample.Weight.TotalMilliseconds, functions, modules);
                samples.Add(item);
                if (jitRequested)
                    captured.LeafAddresses.Add(item, unchecked((ulong)sample.InstructionPointer.Value));
            }
            if (unityPlayerSeen && !unityPlayerSymbolized)
                throw new SymbolsMissingException("UnityPlayer.dll symbols did not load (symbol path: " + symbolPath + ")");
            // Aggregation needs leaf-first frames. Thread-start thunks sit at the root, so
            // they reveal the actual order without relying on undocumented API ordering.
            int rootLast = samples.Count(x => x.Functions.Length > 1 && IsThreadStart(x.Functions[x.Functions.Length - 1]));
            int rootFirst = samples.Count(x => x.Functions.Length > 1 && IsThreadStart(x.Functions[0]));
            if (rootFirst > rootLast)
            {
                foreach (var x in samples)
                {
                    Array.Reverse(x.Functions);
                    Array.Reverse(x.Modules);
                }
            }
        }
        return captured;
    }
    private static bool IsThreadStart(string function) =>
        function != null &&
        (function.EndsWith("RtlUserThreadStart", StringComparison.Ordinal) || function.EndsWith("BaseThreadInitThunk", StringComparison.Ordinal));

    private static Dictionary<string, long> ReadFrameCounts(string path)
    {
        using var reader = new StreamReader(path);
        var header = reader.ReadLine()?.Split(',') ?? Array.Empty<string>();
        int label = Array.IndexOf(header, "armLabel");
        int warmup = Array.IndexOf(header, "armWarmup");
        if (label < 0 || warmup < 0)
            throw new InvalidDataException("benchmark requires armLabel and armWarmup: " + path);
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        string line;
        while ((line = reader.ReadLine()) != null)
        {
            var row = line.Split(',');
            if (row.Length > Math.Max(label, warmup) && row[warmup] == "0" && row[label].Length > 0)
                counts[row[label]] = counts.GetValueOrDefault(row[label]) + 1;
        }
        return counts;
    }

    private static void DumpFrames(List<Sample> samples, int main, List<Arm> arms, int count, string outDir)
    {
        var frames = new Dictionary<string, (long Count, double Ms)>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sample in samples.Where(s => s.ThreadId == main && arms.Any(a => a.Eligible && a.Contains(s.Time))))
        {
            seen.Clear();
            for (int i = 0; i < sample.Functions.Length; i++)
                if (sample.Functions[i] != null && string.Equals(sample.Modules[i], ProfileAggregation.UnityPlayerModule, StringComparison.OrdinalIgnoreCase) && seen.Add(sample.Functions[i]))
                {
                    var old = frames.GetValueOrDefault(sample.Functions[i]);
                    frames[sample.Functions[i]] = (old.Count + 1, old.Ms + sample.WeightMs);
                }
        }
        var text = new StringBuilder("function,samples,inclusiveMs\n");
        foreach (var frame in frames.OrderByDescending(f => f.Value.Count).ThenBy(f => f.Key, StringComparer.Ordinal).Take(count))
            text.Append(Csv(frame.Key)).Append(',').Append(frame.Value.Count).Append(',').Append(N(frame.Value.Ms)).Append('\n');
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "frame-names.csv"), text.ToString());
        Console.Write(text);
    }

    private sealed class PhaseStats
    {
        internal string Label;
        internal double Seconds;
        internal double TotalMs;
        internal long Frames;
        internal readonly Dictionary<(string Phase, string Category), double> Matrix = new();
        internal readonly Dictionary<string, double> Native = new(StringComparer.Ordinal);
        internal double PerFrame(double ms) => ProfileAggregation.MsPerFrame(ms, Seconds, Frames);
        internal void Add(Sample sample, List<Bucket> phases)
        {
            string category = ProfileAggregation.ClassifyLeaf(sample);
            string phase = ProfileAggregation.SelectPhase(sample, phases);
            var key = (phase, category);
            Matrix[key] = Matrix.GetValueOrDefault(key) + sample.WeightMs;
            TotalMs += sample.WeightMs;
            if (category == "UnityPlayer")
                Native[sample.Functions[0]] = Native.GetValueOrDefault(sample.Functions[0]) + sample.WeightMs;
        }
    }

    private static void WritePhases(List<Sample> samples, int main, List<Arm> arms, List<Bucket> phases, Dictionary<string, long> frameCounts, string outDir)
    {
        var perArm = arms.Where(a => a.Eligible).Select(a => new PhaseStats { Label = a.Label, Seconds = a.Seconds, Frames = frameCounts.GetValueOrDefault(a.Label) }).ToList();
        if (perArm.Any(a => a.Frames == 0))
            throw new InvalidDataException("eligible arm missing non-warmup benchmark frames");
        foreach (var sample in samples.Where(s => s.ThreadId == main))
            for (int i = 0; i < perArm.Count; i++)
                if (arms.First(a => a.Label == perArm[i].Label).Contains(sample.Time))
                    perArm[i].Add(sample, phases);
        var all = new List<PhaseStats>(perArm);
        foreach (string mode in new[] { "A", "D" })
        {
            var group = perArm.Where(a => a.Label.StartsWith(mode, StringComparison.Ordinal)).ToList();
            if (group.Count == 0)
                continue;
            var pooled = new PhaseStats { Label = "pooled-" + mode, Seconds = group.Sum(a => a.Seconds), Frames = group.Sum(a => a.Frames), TotalMs = group.Sum(a => a.TotalMs) };
            foreach (var arm in group)
            {
                foreach (var cell in arm.Matrix)
                    pooled.Matrix[cell.Key] = pooled.Matrix.GetValueOrDefault(cell.Key) + cell.Value;
                foreach (var fn in arm.Native)
                    pooled.Native[fn.Key] = pooled.Native.GetValueOrDefault(fn.Key) + fn.Value;
            }
            all.Add(pooled);
        }
        var matrix = new StringBuilder("label,phase,leafCategory,msPerFrame,sampledMs\n");
        var managed = new StringBuilder("label,rank,phase,managedJitMsPerFrame,phaseMsPerFrame\n");
        var native = new StringBuilder("label,rank,function,exclusiveMsPerFrame\n");
        var totals = new StringBuilder("label,seconds,frames,framesPerSecond,mainMsPerFrame,waitMsPerFrame,waitShare\n");
        var unassigned = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var sample in samples.Where(s => s.ThreadId == main && arms.Any(a => a.Eligible && a.Contains(s.Time)) && ProfileAggregation.SelectPhase(s, phases) == "unattributed"))
        {
            string stack = string.Join(" <- ", sample.Functions.Select((f, i) => f ?? "[" + sample.Modules[i] + "]"));
            unassigned[stack] = unassigned.GetValueOrDefault(stack) + sample.WeightMs;
        }
        foreach (var stats in all)
        {
            foreach (var cell in stats.Matrix.OrderByDescending(c => c.Value))
                matrix.Append(Csv(stats.Label)).Append(',').Append(Csv(cell.Key.Phase)).Append(',').Append(Csv(cell.Key.Category)).Append(',')
                    .Append(N(stats.PerFrame(cell.Value))).Append(',').Append(N(cell.Value)).Append('\n');
            int rank = 0;
            foreach (var cell in stats.Matrix.Where(c => c.Key.Category == "managed-jit").OrderByDescending(c => c.Value).Take(40))
                managed.Append(Csv(stats.Label)).Append(',').Append(++rank).Append(',').Append(Csv(cell.Key.Phase)).Append(',')
                    .Append(N(stats.PerFrame(cell.Value))).Append(',')
                    .Append(N(stats.PerFrame(stats.Matrix.Where(c => c.Key.Phase == cell.Key.Phase).Sum(c => c.Value)))).Append('\n');
            rank = 0;
            foreach (var fn in stats.Native.OrderByDescending(c => c.Value).Take(40))
                native.Append(Csv(stats.Label)).Append(',').Append(++rank).Append(',').Append(Csv(fn.Key)).Append(',').Append(N(stats.PerFrame(fn.Value))).Append('\n');
            double wait = stats.Matrix.Where(c => c.Key.Category == "kernel/wait").Sum(c => c.Value);
            totals.Append(Csv(stats.Label)).Append(',').Append(N(stats.Seconds)).Append(',').Append(stats.Frames).Append(',')
                .Append(N(stats.Frames / stats.Seconds)).Append(',').Append(N(stats.PerFrame(stats.TotalMs))).Append(',')
                .Append(N(stats.PerFrame(wait))).Append(',').Append(N(wait / stats.TotalMs)).Append('\n');
        }
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "phase-matrix.csv"), matrix.ToString());
        File.WriteAllText(Path.Combine(outDir, "managed-phases.csv"), managed.ToString());
        File.WriteAllText(Path.Combine(outDir, "native-exclusive.csv"), native.ToString());
        File.WriteAllText(Path.Combine(outDir, "main-totals.csv"), totals.ToString());
        File.WriteAllText(
            Path.Combine(outDir, "unattributed-stacks.csv"),
            "sampledMs,stack\n" + string.Join("\n", unassigned.OrderByDescending(s => s.Value).Take(100).Select(s => N(s.Value) + "," + Csv(s.Key))));
    }

    private static IEnumerable<Sample> ManagedLeaves(TraceSamples captured, int main, List<Arm> arms)
        => captured.Samples.Where(
            s => s.ThreadId == main && ProfileAggregation.ClassifyLeaf(s) == "managed-jit" && arms.Any(a => a.Eligible && a.Contains(s.Time)));

    private static void ExportJitAddresses(TraceSamples captured, int main, List<Arm> arms, string path)
    {
        var weights = new Dictionary<ulong, (long Samples, double Ms)>();
        double totalMs = 0;
        double exportedMs = 0;
        foreach (var sample in ManagedLeaves(captured, main, arms))
        {
            totalMs += sample.WeightMs;
            ulong address = captured.LeafAddresses[sample];
            if (address == 0)
                continue;
            var old = weights.GetValueOrDefault(address);
            weights[address] = (old.Samples + 1, old.Ms + sample.WeightMs);
            exportedMs += sample.WeightMs;
        }
        string requestId = Guid.NewGuid().ToString("N");
        var text = new StringBuilder("#ftc-jit-request-v1\n#requestId=").Append(requestId)
            .Append("\n#processId=").Append(captured.Identity.ProcessId)
            .Append("\n#imageName=").Append(captured.ImageName)
            .Append("\n#firstSampleUtc=").Append(captured.FirstSampleUtc.UtcDateTime.ToString("O", Inv))
            .Append("\n#lastSampleUtc=").Append(captured.LastSampleUtc.UtcDateTime.ToString("O", Inv)).Append("\naddress\n");
        var weighted = new StringBuilder("address,samples,exclusiveSampledMs\n");
        foreach (var item in weights.OrderBy(w => w.Key))
        {
            string address = "0x" + item.Key.ToString("X16", Inv);
            text.Append(address).Append('\n');
            weighted.Append(address).Append(',').Append(item.Value.Samples).Append(',').Append(N(item.Value.Ms)).Append('\n');
        }
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
        // The exact one-column request schema is shared with the plugin;
        // sample weights belong in a companion CSV, never extra TSV columns.
        File.WriteAllText(fullPath + ".weights.csv", weighted.ToString(), new UTF8Encoding(false));
        Console.WriteLine("JIT leaf candidates: " + weights.Count + " distinct addresses; " + N(exportedMs) + " / " + N(totalMs) +
            " managed-jit sampled ms covered (" + (totalMs > 0 ? exportedMs / totalMs : 0).ToString("P2", Inv) + "). Weights: " + fullPath + ".weights.csv");
        string temporary = fullPath + "." + requestId + ".tmp";
        try
        {
            File.WriteAllText(temporary, text.ToString(), new UTF8Encoding(false));
            File.Move(temporary, fullPath, true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
        Console.WriteLine("JIT request " + requestId + ": " + fullPath + ". Leaf/exclusive only; no inclusive managed stacks.");
        Console.WriteLine(
            "Identity proof requires the live resolver's matching PID/image and process StartTimeUtc strictly before " +
            captured.FirstSampleUtc.UtcDateTime.ToString("O", Inv) + ". Keep the same raid/domain alive.");
    }

    private sealed class ManagedStats
    {
        internal string Label;
        internal double Seconds;
        internal long Frames;
        internal readonly Dictionary<(string Method, string Phase), double> Methods = new();
        internal double PerFrame(double ms) => ProfileAggregation.MsPerFrame(ms, Seconds, Frames);
    }

    private static void WriteManagedMethods(
        TraceSamples captured, int main, List<Arm> arms, List<Bucket> phases, Dictionary<string, long> frameCounts, JitSymbolMap symbols, string outDir)
    {
        var eligible = arms.Where(a => a.Eligible).ToList();
        var perArm = eligible.Select(a => new ManagedStats { Label = a.Label, Seconds = a.Seconds, Frames = frameCounts.GetValueOrDefault(a.Label) }).ToList();
        if (perArm.Any(a => a.Frames == 0))
            throw new InvalidDataException("eligible arm missing non-warmup benchmark frames");
        var mappedAddresses = new HashSet<ulong>();
        var missedAddresses = new HashSet<ulong>();
        double mappedMs = 0;
        double totalMs = 0;
        foreach (var sample in ManagedLeaves(captured, main, arms))
        {
            ulong address = captured.LeafAddresses[sample];
            var symbol = symbols.Lookup(address);
            string method = symbol?.Name ?? "managed-jit (unresolved)";
            string phase = ProfileAggregation.SelectPhase(sample, phases);
            totalMs += sample.WeightMs;
            if (symbol != null)
            {
                mappedMs += sample.WeightMs;
                mappedAddresses.Add(address);
            }
            else
                missedAddresses.Add(address);
            for (int i = 0; i < eligible.Count; i++)
                if (eligible[i].Contains(sample.Time))
                {
                    var key = (method, phase);
                    perArm[i].Methods[key] = perArm[i].Methods.GetValueOrDefault(key) + sample.WeightMs;
                }
        }
        var all = new List<ManagedStats>(perArm);
        foreach (bool isD in new[] { false, true })
        {
            var group = perArm.Where((_, i) => eligible[i].IsD == isD).ToList();
            if (group.Count == 0)
                continue;
            var pooled = new ManagedStats { Label = isD ? "pooled-D" : "pooled-A", Seconds = group.Sum(a => a.Seconds), Frames = group.Sum(a => a.Frames) };
            foreach (var arm in group)
                foreach (var method in arm.Methods)
                    pooled.Methods[method.Key] = pooled.Methods.GetValueOrDefault(method.Key) + method.Value;
            all.Add(pooled);
        }
        var csv = new StringBuilder("label,method,module,phase,exclusiveMsPerFrame,exclusiveSampledMs,frames\n");
        foreach (var stats in all)
            foreach (var method in stats.Methods.OrderByDescending(m => m.Value).ThenBy(m => m.Key.Method, StringComparer.Ordinal).ThenBy(m => m.Key.Phase, StringComparer.Ordinal))
                csv.Append(Csv(stats.Label)).Append(',').Append(Csv(method.Key.Method)).Append(",[Mono JIT],").Append(Csv(method.Key.Phase)).Append(',')
                    .Append(N(stats.PerFrame(method.Value))).Append(',').Append(N(method.Value)).Append(',').Append(stats.Frames).Append('\n');
        var a = all.FirstOrDefault(s => s.Label == "pooled-A");
        var d = all.FirstOrDefault(s => s.Label == "pooled-D");
        var top = all.Where(s => s.Label == "pooled-A" || s.Label == "pooled-D").SelectMany(s => s.Methods)
            .GroupBy(m => m.Key.Method, StringComparer.Ordinal).OrderByDescending(g => g.Sum(m => m.Value)).ThenBy(g => g.Key, StringComparer.Ordinal).Take(40);
        double MethodMs(ManagedStats stats, string name) => stats == null ? 0 : stats.Methods.Where(m => m.Key.Method == name).Sum(m => m.Value);
        string Cell(ManagedStats stats, string name) => stats == null ? "" : stats.PerFrame(MethodMs(stats, name)).ToString("F4", Inv);
        var markdown = new StringBuilder(
            "# Managed leaf-exclusive methods\n\nLeaf-only sampled InstructionPointer names; synthetic module `[Mono JIT]`. " +
            "Native report totals are unchanged. No managed caller/inclusive naming is claimed.\n\n")
            .Append("Sidecar request `").Append(symbols.RequestId).Append("`; mapped ").Append(mappedAddresses.Count).Append(" distinct addresses, missed ").Append(missedAddresses.Count)
            .Append("; mapped weight ").Append(N(mappedMs)).Append(" / ").Append(N(totalMs)).Append(" ms (").Append((totalMs > 0 ? mappedMs / totalMs : 0).ToString("P2", Inv)).Append(").\n\n")
            .Append("Top 40 by combined A/D exclusive sampled main-thread time. Columns pool non-warmup frame counts, not arm means.\n\n" +
                "| method | A exclusive ms/frame | D exclusive ms/frame |\n|---|---:|---:|\n");
        foreach (var method in top)
            markdown.Append("| ").Append(method.Key.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ")).Append(" | ").Append(Cell(a, method.Key))
                .Append(" | ").Append(Cell(d, method.Key)).Append(" |\n");
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "managed-methods.csv"), csv.ToString(), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(outDir, "managed-methods.md"), markdown.ToString(), new UTF8Encoding(false));
        Console.WriteLine(markdown);
    }

    private static void WriteFullBreakdown(
        TraceSamples captured, int main, List<Arm> arms, List<Bucket> phases, Dictionary<string, long> frameCounts, JitSymbolMap symbols, string outDir)
    {
        if (main < 0)
            throw new InvalidDataException("full breakdown requires a PlayerLoop main thread");
        string ManagedName(Sample sample) => symbols != null && captured.LeafAddresses.TryGetValue(sample, out var address) ? symbols.Lookup(address)?.Name : null;
        var report = ProfileAggregation.BuildFullBreakdown(captured.Samples, main, arms, phases, frameCounts, ManagedName);
        double PerFrame(double ms, int pool) => ms / (pool == 0 ? report.AFrames : report.DFrames);
        string F(double ms, int pool) => PerFrame(ms, pool).ToString("F4", Inv);
        string Pair(double[] ms) => F(ms[0], 0) + " | " + F(ms[1], 1);
        string Text(string value) => value.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
        var leaves = new StringBuilder("pool,rank,category,function,exclusiveMsPerFrame,cumulativeMsPerFrame,cumulativePercentOfMain,sampledMs,frames\n");
        var summary = new StringBuilder("# Full main-thread breakdown\n\n")
            .Append("Pooled eligible A and D arms; sampled CPU weight divided by measured non-warmup benchmark frames (A: ").Append(report.AFrames).Append("; D: ").Append(report.DFrames)
            .Append("). These are sampled CPU attributions, not whole-frame timings. Managed names identify only the sampled leaf; " +
                "interior managed runs remain `(managed code)`. Non-symbolized image leaves are grouped as `module!?`.\n\n")
            .Append("## Reconciliation\n\n| partition (ms/frame) | A | D |\n|---|---:|---:|\n")
            .Append("| Total main thread | ").Append(Pair(report.TotalMs)).Append(" |\n")
            .Append("| Sum of exclusive phases | ").Append(F(report.Phases.Values.Sum(v => v[0]), 0)).Append(" | ").Append(F(report.Phases.Values.Sum(v => v[1]), 1)).Append(" |\n")
            .Append("| Sum of exclusive leaf categories | ").Append(F(report.Categories.Values.Sum(v => v[0]), 0)).Append(" | ")
            .Append(F(report.Categories.Values.Sum(v => v[1]), 1)).Append(" |\n")
            .Append("| Call-tree root inclusive | ").Append(Pair(report.Root.InclusiveMs)).Append(" |\n\n")
            .Append("| Exclusive leaf category | A ms/frame | D ms/frame |\n|---|---:|---:|\n");
        foreach (var item in report.Categories.OrderByDescending(c => PerFrame(c.Value[1], 1)).ThenBy(c => c.Key, StringComparer.Ordinal))
            summary.Append("| ").Append(Text(item.Key)).Append(" | ").Append(Pair(item.Value)).Append(" |\n");
        summary.Append("\n## Complete leaf coverage\n\nCoverage is relative to **all main-thread time**, not only Unity native time. " +
                "Distinct rows include unresolved managed and non-symbolized-module groups; they are not a claim that every underlying function was symbolized.\n\n")
            .Append("| pool | functions for 50% | 80% | 90% | 95% | distinct leaf rows | tail rows below 0.01 ms/frame | tail ms/frame | tail % of main |\n" +
                "|---|---:|---:|---:|---:|---:|---:|---:|---:|\n");
        for (int pool = 0; pool < 2; pool++)
        {
            int p = pool;
            int rank = 0;
            double cumulative = 0;
            var ordered = report.Leaves.Where(l => l.Value[p] > 0).OrderByDescending(l => l.Value[p])
                .ThenBy(l => l.Key.Category, StringComparer.Ordinal).ThenBy(l => l.Key.Name, StringComparer.Ordinal).ToList();
            foreach (var leaf in ordered)
            {
                cumulative += leaf.Value[p];
                leaves.Append(p == 0 ? "A" : "D").Append(',').Append(++rank).Append(',').Append(Csv(leaf.Key.Category)).Append(',').Append(Csv(leaf.Key.Name)).Append(',')
                    .Append(N(PerFrame(leaf.Value[p], p))).Append(',').Append(N(PerFrame(cumulative, p))).Append(',').Append(N(cumulative / report.TotalMs[p] * 100)).Append(',')
                    .Append(N(leaf.Value[p])).Append(',').Append(p == 0 ? report.AFrames : report.DFrames).Append('\n');
            }
            var coverage = ProfileAggregation.CumulativeCoverage(ordered.Select(l => PerFrame(l.Value[p], p)), PerFrame(report.TotalMs[p], p));
            summary.Append("| ").Append(p == 0 ? "A" : "D").Append(" | ").Append(string.Join(" | ", coverage.Counts)).Append(" | ").Append(coverage.DistinctFunctions).Append(" | ")
                .Append(coverage.TailCount).Append(" | ").Append(coverage.TailMs.ToString("F4", Inv)).Append(" | ")
                .Append((coverage.TailMs / PerFrame(report.TotalMs[p], p) * 100).ToString("F2", Inv)).Append("% |\n");
        }
        var pruned = ProfileAggregation.PruneFullTree(report.Root, report.AFrames, report.DFrames);
        var treeCsv = new StringBuilder("id,parentId,depth,name,aInclusiveMsPerFrame,dInclusiveMsPerFrame,deltaMsPerFrame,aSelfMsPerFrame,dSelfMsPerFrame,prunedNodes\n");
        var treeMd = new StringBuilder("# Main-thread call tree (D-ordered)\n\n")
            .Append("Outermost-first full sampled stacks; pooled benchmark-frame denominators. All times are ms/frame. " +
                "Self columns are exclusive to that node. " +
                "Consecutive module-less frames are one managed node; only a run containing the leaf can have a managed method name. " +
                "Single-child start/dispatch wrappers are collapsed without discarding sampled self time.\n\n")
            .Append("Children below 0.02 ms/frame inclusive in **both** pools become `(other, N nodes)`; its self is the removed inclusive weight. " +
                "Markdown stops at depth 12, showing deeper descendants as a remainder; CSV retains the complete pruned tree. " +
                "C++ template displays longer than 80 characters are shortened; CSV names are unchanged.\n\n")
            .Append("| D call tree | A inclusive | D inclusive | D-A | A self | D self |\n|---|---:|---:|---:|---:|---:|\n");
        int nextId = 0;
        IEnumerable<FullTreeNode> Children(FullTreeNode node) =>
            node.Children.Values.OrderByDescending(c => PerFrame(c.InclusiveMs[1], 1)).ThenByDescending(c => PerFrame(c.InclusiveMs[0], 0))
                .ThenBy(c => c.Name, StringComparer.Ordinal);
        void MarkdownNode(FullTreeNode node, int depth)
        {
            treeMd.Append("| ").Append(string.Concat(Enumerable.Repeat("&nbsp;&nbsp;", depth))).Append(depth == 0 ? "" : "↳ ")
                .Append(Text(ProfileAggregation.ShortTreeName(node.Name)))
                .Append(" | ").Append(Pair(node.InclusiveMs)).Append(" | ")
                .Append((PerFrame(node.InclusiveMs[1], 1) - PerFrame(node.InclusiveMs[0], 0)).ToString("F4", Inv))
                .Append(" | ").Append(Pair(node.SelfMs)).Append(" |\n");
        }
        void WriteNode(FullTreeNode node, int parentId, int depth)
        {
            int id = ++nextId;
            treeCsv.Append(id).Append(',').Append(parentId == 0 ? "" : parentId.ToString(Inv)).Append(',').Append(depth).Append(',').Append(Csv(node.Name)).Append(',')
                .Append(N(PerFrame(node.InclusiveMs[0], 0))).Append(',').Append(N(PerFrame(node.InclusiveMs[1], 1))).Append(',')
                .Append(N(PerFrame(node.InclusiveMs[1], 1) - PerFrame(node.InclusiveMs[0], 0))).Append(',').Append(N(PerFrame(node.SelfMs[0], 0))).Append(',')
                .Append(N(PerFrame(node.SelfMs[1], 1))).Append(',').Append(node.PrunedNodes).Append('\n');
            if (depth <= 12)
                MarkdownNode(node, depth);
            foreach (var child in Children(node))
                WriteNode(child, id, depth + 1);
            if (depth == 12 && node.Children.Count > 0)
            {
                // Keep the display within depth 12 while making hidden descendants explicit.
                treeMd.Append("| ").Append(string.Concat(Enumerable.Repeat("&nbsp;&nbsp;", 12))).Append("… descendants included above (")
                    .Append(node.Children.Count).Append(" child branches) | ")
                    .Append(F(node.Children.Values.Sum(c => c.InclusiveMs[0]), 0)).Append(" | ").Append(F(node.Children.Values.Sum(c => c.InclusiveMs[1]), 1)).Append(" | — | — | — |\n");
            }
        }
        WriteNode(pruned, 0, 0);
        summary.Append("\n## Top two levels below PlayerLoop\n\nInclusive branch timings overlap their descendants; " +
                "only siblings partition a parent (plus its self time). Paths outside PlayerLoop, if any, remain in the complete call tree.\n\n")
            .Append("| PlayerLoop branch | A inclusive ms/frame | D inclusive ms/frame |\n|---|---:|---:|\n");
        var playerLoops = new List<FullTreeNode>();
        void FindPlayerLoops(FullTreeNode node)
        {
            if (node.Name == "PlayerLoop" || node.Name.EndsWith("!PlayerLoop", StringComparison.Ordinal))
            {
                playerLoops.Add(node);
                return;
            }
            foreach (var child in node.Children.Values)
                FindPlayerLoops(child);
        }
        FindPlayerLoops(pruned);
        foreach (var loop in playerLoops)
        {
            summary.Append("| **PlayerLoop total** | ").Append(Pair(loop.InclusiveMs)).Append(" |\n");
            foreach (var child in Children(loop))
            {
                summary.Append("| ").Append(Text(ProfileAggregation.ShortTreeName(child.Name))).Append(" | ").Append(Pair(child.InclusiveMs)).Append(" |\n");
                foreach (var grandchild in Children(child))
                    summary.Append("| ↳ ").Append(Text(ProfileAggregation.ShortTreeName(grandchild.Name))).Append(" | ").Append(Pair(grandchild.InclusiveMs)).Append(" |\n");
            }
        }
        if (playerLoops.Count == 0)
            summary.Append("| No exact PlayerLoop node (see calltree.md) | — | — |\n");
        summary.Append("\n## Where Unity native leaf time goes\n\nExclusive phase attribution uses the existing innermost matching Unity/GC frame rules. " +
                "This table partitions UnityPlayer leaf time, not phase-inclusive cost.\n\n")
            .Append("| Phase | A native ms/frame | D native ms/frame | D % of native |\n|---|---:|---:|---:|\n");
        var phaseNames = phases.Select(p => p.Name).Append("unattributed").Distinct(StringComparer.Ordinal).ToList();
        double nativeD = report.Categories.GetValueOrDefault("UnityPlayer")?[1] ?? 0;
        var nativeByPhase = phaseNames.Select(phase => (Phase: phase, Weight: new[]
        {
            report.PhaseLeaves.Where(l => l.Key.Phase == phase && l.Key.Category == "UnityPlayer").Sum(l => l.Value[0]),
            report.PhaseLeaves.Where(l => l.Key.Phase == phase && l.Key.Category == "UnityPlayer").Sum(l => l.Value[1])
        })).OrderByDescending(p => p.Weight[1]).ToList();
        foreach (var phase in nativeByPhase)
            summary.Append("| ").Append(Text(phase.Phase)).Append(" | ").Append(Pair(phase.Weight)).Append(" | ")
                .Append((nativeD > 0 ? phase.Weight[1] / nativeD * 100 : 0).ToString("F2", Inv)).Append("% |\n");
        var nativeTotals = report.Categories.GetValueOrDefault("UnityPlayer") ?? new double[2];
        summary.Append("| **UnityPlayer total** | ").Append(Pair(nativeTotals)).Append(" | 100.00% |\n");
        var phaseMd = new StringBuilder(
            "# Top leaf functions by phase\n\nTop 25 by pooled D exclusive ms/frame, with A alongside. " +
            "Each phase includes every leaf category; remainder includes every omitted leaf. " +
            "A phase with no D samples has no ranked D rows. Attribution is the existing innermost matching Unity/GC frame rule.\n");
        foreach (string phase in phaseNames)
        {
            var total = report.Phases.GetValueOrDefault(phase) ?? new double[2];
            var top = report.PhaseLeaves.Where(l => l.Key.Phase == phase && l.Value[1] > 0).OrderByDescending(l => l.Value[1])
                .ThenBy(l => l.Key.Category, StringComparer.Ordinal).ThenBy(l => l.Key.Name, StringComparer.Ordinal).Take(25).ToList();
            phaseMd.Append("\n## ").Append(phase).Append("\n\n| rank | category | leaf | A ms/frame | D ms/frame |\n|---:|---|---|---:|---:|\n");
            int rank = 0;
            foreach (var leaf in top)
                phaseMd.Append("| ").Append(++rank).Append(" | ").Append(Text(leaf.Key.Category)).Append(" | ").Append(Text(leaf.Key.Name))
                    .Append(" | ").Append(Pair(leaf.Value)).Append(" |\n");
            phaseMd.Append("| | | (remainder) | ").Append(F(total[0] - top.Sum(l => l.Value[0]), 0)).Append(" | ").Append(F(total[1] - top.Sum(l => l.Value[1]), 1)).Append(" |\n")
                .Append("| | | **Phase total** | ").Append(Pair(total)).Append(" |\n");
        }
        summary.Append("\nOutputs: `leaf-all.csv` (every exclusive leaf row), `calltree.{md,csv}` (inclusive tree), " +
                "`phase-top.md` (top 25 D leaves per phase plus remainder), and this `breakdown.md`. " +
                "With `--phases`, existing `phase-matrix.csv` and `main-totals.csv` provide independently emitted partition totals. Full paths are under `")
            .Append(outDir.Replace('\\', '/').TrimEnd('/')).Append("/`.\n");
        Directory.CreateDirectory(outDir);
        foreach (var file in new[]
        {
            ("leaf-all.csv", leaves), ("calltree.csv", treeCsv), ("calltree.md", treeMd), ("phase-top.md", phaseMd), ("breakdown.md", summary)
        })
            File.WriteAllText(Path.Combine(outDir, file.Item1), file.Item2.ToString(), new UTF8Encoding(false));
    }

    private static string N(double v) => double.IsNaN(v) ? "" : v.ToString("R", Inv);
    private static string Csv(string v) => v == null ? "" : v.IndexOfAny(new[] { ',', '"', '\n' }) < 0 ? v : "\"" + v.Replace("\"", "\"\"") + "\"";
    private static void Write(ProfileReport report, List<Bucket> buckets, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var armsCsv = new StringBuilder("label,seconds,scope,totalMsPerSecond\n");
        var bucketsCsv = new StringBuilder("label,scope,bucket,msPerSecond,share\n");
        var functionsCsv = new StringBuilder("label,scope,function,exclusiveMsPerSecond,inclusiveMsPerSecond\n");
        foreach (var arm in report.Arms)
            foreach (bool main in new[] { true, false })
            {
                var s = arm.Scope(main);
                string scope = main ? "main" : "all";
                armsCsv.Append(Csv(arm.Arm.Label)).Append(',').Append(N(s.Seconds)).Append(',').Append(scope).Append(',').Append(N(s.TotalPerSecond)).Append('\n');
                foreach (var b in buckets)
                    bucketsCsv.Append(Csv(arm.Arm.Label)).Append(',').Append(scope).Append(',').Append(Csv(b.Name)).Append(',')
                        .Append(N(s.BucketPerSecond(b.Name))).Append(',').Append(N(s.BucketShare(b.Name))).Append('\n');
                foreach (var f in s.InclusiveMs.OrderByDescending(kv => kv.Value).Take(ProfileAggregation.TopFunctions))
                    functionsCsv.Append(Csv(arm.Arm.Label)).Append(',').Append(scope).Append(',').Append(Csv(f.Key)).Append(',')
                        .Append(N(s.PerSecond(s.ExclusiveMs.TryGetValue(f.Key, out var ex) ? ex : 0))).Append(',').Append(N(s.PerSecond(f.Value))).Append('\n');
            }
        var compareCsv = new StringBuilder("scope,kind,name,aMeanMsPerSecond,dMeanMsPerSecond,deltaMsPerSecond,dShare\n");
        foreach (var r in report.Compare)
            compareCsv.Append(r.Scope).Append(',').Append(r.Kind).Append(',').Append(Csv(r.Name)).Append(',').Append(N(r.AMean)).Append(',')
                .Append(N(r.DMean)).Append(',').Append(N(r.Delta)).Append(',').Append(N(r.DShare)).Append('\n');
        compareCsv.Append("\nscope,pair,name,aMsPerSecond,dMsPerSecond,deltaMsPerSecond,sign\n");
        foreach (var r in report.Pairs)
            compareCsv.Append(r.Scope).Append(',').Append(r.Pair).Append(',').Append(Csv(r.Name)).Append(',').Append(N(r.A)).Append(',')
                .Append(N(r.D)).Append(',').Append(N(r.Delta)).Append(',').Append(r.Sign).Append('\n');
        File.WriteAllText(Path.Combine(outDir, "arms.csv"), armsCsv.ToString());
        File.WriteAllText(Path.Combine(outDir, "buckets.csv"), bucketsCsv.ToString());
        File.WriteAllText(Path.Combine(outDir, "functions.csv"), functionsCsv.ToString());
        File.WriteAllText(Path.Combine(outDir, "compare.csv"), compareCsv.ToString());
        Console.WriteLine("# Native profile (" + report.Arms.Count + " eligible arms, main thread " + report.MainThread + ")");
        Console.WriteLine();
        Console.WriteLine("| scope | bucket | A ms/s | D ms/s | D-A | D share |");
        Console.WriteLine("|---|---|---|---|---|---|");
        foreach (var r in report.Compare.Where(r => r.Kind != "function"))
            Console.WriteLine($"| {r.Scope} | {r.Name} | {r.AMean.ToString("F3", Inv)} | {r.DMean.ToString("F3", Inv)} | {r.Delta.ToString("F3", Inv)} | {r.DShare.ToString("P2", Inv)} |");
        foreach (var w in report.Warnings)
            Console.WriteLine("- warning: " + w);
        Console.WriteLine("Measured sampled CPU attribution only; not whole-frame or presentation evidence.");
    }
}
