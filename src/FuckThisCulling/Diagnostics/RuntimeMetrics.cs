using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Comfort.Common;
using EFT;
using FuckThisCulling.Engine;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SceneManagement;
using static FuckThisCulling.Diagnostics.DiagnosticFormat;

namespace FuckThisCulling.Diagnostics;

// All storage and profiler recorders belong to an explicit capture. No renderer metadata lookup in hooks.
internal sealed class RuntimeMetrics : IDisposable
{
    internal enum Counter
    {
        PrepareMs, PrepareCalls, ConsumeMs, ConsumeCalls, CallbackMs, CallbackCalls, CopyMs, CopyCalls, CopyBytes,
        OtherCameraMs, OtherCameraCalls, OtherRestoreMs, OtherRestoreCalls, DecodeMs, DecodeCalls, SetupMs, SetupCalls, ScanMs, ScanCalls,
        ClassificationMs, ClassificationCalls, ConfirmationMs, ConfirmationCalls, DiagnosticDecodeMs, DiagnosticDecodeCalls,
        RestoreMs, RestoreCalls, HideApplyMs, HideApplyCalls, RetryMs, RetryPasses,
        CoverageMs, CoverageCalls, CoverageNoRegistry, AuditMs, AuditCalls, AuditVisits, AuditColdVisits, AuditActiveProofVisits, AuditBudgetExhausted,
        AuditRetired, AuditAlreadyChecked, AuditMissingRenderer, AuditPlayer, AuditIneligibleOrDisabled, AuditIneligible, AuditExternalDisabled,
        AuditBoundsRead, AuditColdBoundsRead, AuditActiveProofBoundsRead, AuditWithinProof, AuditRebuilt, AuditUnchanged, BoundsReads,
        EligibilityRetired, EligibilityMissingRenderer, EligibilityProxy, EligibilitySky, EligibilityCoverage, EligibilityInactive, EligibilityLayer, EligibilityPolicy, EligibilityAccepted,
        CoveragePlayer, CoverageUnknownDriver, CoverageNativeGlass, CoverageWindow, CoverageLoot, CoverageMovable,
        OwnerInspections, OwnerDeferred, DirtyBoundsEntries, BoundsUploadRanges, BoundsUploadElements,
        ShadowOwnershipTransitions, ShadowOwnershipFanout, ShadowGroupTransitions, ShadowGroupFanout, ShadowRendererTransitions, ShadowWrites,
        DesiredRequeuePasses, DesiredRequeueVisits, HideQueued, HideCancelled, HideDequeued, HideInvalidDequeued, HideApplied,
        QueueAdmissionAgeFrames, QueueAdmissionAgeSamples, QueueApplicationAgeFrames, QueueApplicationAgeSamples, QueueAgeUnknown,
        ProofAdmissionAgeFrames, ProofAdmissionAgeSamples, ProofAdmissionAgeUnknown,
        ConfirmationAdmissions, CanonicalStateTransitions, ActionableChanges,
        ScanTokenGapFallback, ScanInitialFallback, ScanDenseFallback, ScanGpuSparse, DecoderTokenGapEvents, DecoderSkippedTokens,
        ReadySuperseded, ReadyRejected, Submissions, Completions, CompletionIgnored, CompletionErrors,
        CompletionSourceAgeFrames, CompletionAgeSamples, CompletionAgeUnknown, ConsumedSourceAgeFrames, ConsumedAgeSamples,
        ConsumedCompletionAgeFrames, ConsumedCompletionAgeSamples, ConsumedCompletionAgeUnknown,
        OverlayObserveMs, OverlayObserveCalls, OverlayRefreshMs, OverlayRefreshCalls, OverlayRepaintMs, OverlayRepaintCalls,
        CameraEventDrops, CameraIdentityDrops, CallbackThreadIdentityDrops, ThreadMismatch, ConsumeFrozen, ConsumeCoverageInvalid,
        ConsumeInactive, ConsumeAwaitingResult, OtherNonGame, OtherNoOwned, OtherMaskExcluded,
        PrepareWrongCamera, PrepareDisposed, PrepareInvalid, PrepareFrozen, PrepareRaidInactive, PrepareModeInactive, PrepareDuplicateFrame,
        BackgroundAuditEligibilityRetired, BackgroundAuditEligibilityMissingRenderer, BackgroundAuditEligibilityProxy,
        BackgroundAuditEligibilitySky, BackgroundAuditEligibilityCoverage, BackgroundAuditEligibilityInactive,
        BackgroundAuditEligibilityLayer, BackgroundAuditEligibilityPolicy, BackgroundAuditEligibilityAccepted,
        BackgroundAuditCoveragePlayer, BackgroundAuditCoverageUnknownDriver, BackgroundAuditCoverageNativeGlass,
        BackgroundAuditCoverageWindow, BackgroundAuditCoverageLoot, BackgroundAuditCoverageMovable,
        AuditColdDeferred,
        SnapshotBuilds,
        FullQuerySubmissions, FullQueryConsumes,
        FastAuditVisits, ColdRecoveryVisits, ColdRecoverySweepsStarted, ColdRecoverySweepsCompleted, ColdRecoveryPauseFrames, ColdRecoveryOverrunFrames, ColdRecoveryPromotions,
        OpticCameraCalls, OpticPyramidAttach, OpticMergedQueries, OpticHoldConsumes, OpticTransitions, OpticUnsupported,
        DisabledLodApplied, DisabledLodReleased, DisabledLodAuditReleased, DisabledLodRelinquished,
        BehindQueued, BehindApplied, BehindRevealed,
        Count
    }
    // Counter deltas are by far the largest storage (Width*8 B per sampled row, about 1.4 KB), so they are allocated in
    // ChunkRows-row chunks as the capture grows instead of up front: a capture costs memory in proportion to its length.
    // Peak at the 72000-row capacity is 71 chunks, about 105 MB; the fixed per-row arrays below add about 5 MB.
    private const int Capacity = 72000;
    private const int EventCapacity = 32768;
    private const int CameraCapacity = 64;
    private const int ChunkRowsShift = 10;
    private const int ChunkRows = 1 << ChunkRowsShift;
    private static readonly int Width = (int)Counter.Count;
    private const int BackgroundAuditReasonCount = (int)Counter.CoverageMovable - (int)Counter.EligibilityRetired + 1;
    private readonly long[] _backgroundAuditReasons = new long[BackgroundAuditReasonCount];
    private readonly long[] _total = new long[Width];
    private readonly long[] _previous = new long[Width];
    private readonly List<long[]> _deltaChunks = new List<long[]>();
    private readonly double[] _seconds = new double[Capacity];
    private readonly int[] _frames = new int[Capacity];
    private readonly int[] _modes = new int[Capacity];
    private readonly int[] _epochs = new int[Capacity];
    private readonly int[] _gc0 = new int[Capacity];
    private readonly int[] _gc1 = new int[Capacity];
    private readonly int[] _gc2 = new int[Capacity];
    private readonly long[] _profilerMain = new long[Capacity];
    private readonly long[] _profilerRender = new long[Capacity];
    private readonly long[] _profilerGc = new long[Capacity];
    private readonly long[] _profilerAllocated = new long[Capacity];
    private readonly int[] _callbackThreads = new int[Capacity];
    private readonly bool _mainUnit;
    private readonly bool _renderUnit;
    private readonly bool _gcUnit;
    private readonly bool _allocatedUnit;
    private readonly Camera[] _cameras = new Camera[CameraCapacity];
    private readonly int[] _callbackIdentities = new int[16];
    private struct CameraEvent
    {
        internal int frame;
        internal int identity;
        internal int stage;
        internal int owned;
        internal int order;
        internal int thread;
    }
    private readonly CameraEvent[] _events = new CameraEvent[EventCapacity];
    private readonly string _output;
    private readonly string _provenance;
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly int _mainThread = Thread.CurrentThread.ManagedThreadId;
    private ProfilerRecorder _main;
    private ProfilerRecorder _render;
    private ProfilerRecorder _gc;
    private ProfilerRecorder _allocated;
    private int _count;
    private int _eventCount;
    private int _cameraCount;
    private int _epoch;
    private int _lastGc0;
    private int _lastGc1;
    private int _lastGc2;
    private int _lastMode = int.MinValue;
    private object _lastEngine;
    private bool _sampled;
    private bool _disposed;
    private int _callbackThread = -1;
    internal readonly int Id = Interlocked.Increment(ref _nextId);
    private static int _nextId;
    internal int Count => _count;
    internal int CurrentFrame { get; private set; }
    internal void ObserveFrame(int frame)
    {
        CurrentFrame = frame;
    }
    internal string OutputPath => _output;
    private readonly List<VisibilityEngine.AuditPopulationStudy> _auditStudies = new List<VisibilityEngine.AuditPopulationStudy>();
    private VisibilityEngine _auditEngine;
    private int _auditEpoch;
    private long _auditSubjects;
    private string _auditExportError = "";
    private bool _auditPolicyKnown;
    private bool _auditPolicyEnabled;
    private double _auditSweepSeconds;
    private double _auditPauseSeconds;
    private int _auditFastCount;
    private int _auditColdCount;
    private string _auditPhase = "unavailable";
    private double _stoppedSeconds = -1;
    private double _auditBudgetMilliseconds = double.NaN;
    private void SnapshotAuditPolicy(VisibilityEngine engine)
    {
        _auditPolicyKnown = engine.ColdRecoveryPolicyInitialized;
        _auditBudgetMilliseconds = engine.DynamicAuditBudgetMilliseconds;
        if (_auditPolicyKnown)
        {
            _auditPolicyEnabled = engine.ColdRecoveryEnabled;
            _auditSweepSeconds = engine.ColdRecoverySweepSeconds;
            _auditPauseSeconds = engine.ColdRecoveryPauseSeconds;
        }
        _auditFastCount = engine.FastAuditCount;
        _auditColdCount = engine.ColdRecoveryCount;
        _auditPhase = _auditPolicyKnown ? engine.ColdRecoveryPhase.ToString() : "unavailable";
    }
    internal double AuditSeconds => (Stopwatch.GetTimestamp() - _started) / (double)Stopwatch.Frequency;
    internal long NextAuditSubject() => ++_auditSubjects;
    internal void AttachAuditEngine(VisibilityEngine engine)
    {
        if (_disposed || ReferenceEquals(_auditEngine, engine))
            return;
        _auditEngine?.EndAuditPopulation("engine-cutover");
        _auditEngine = engine;
        if (engine != null)
        {
            SnapshotAuditPolicy(engine);
            _auditStudies.Add(engine.BeginAuditPopulation(this, ++_auditEpoch));
        }
    }
    internal void DetachAuditEngine(VisibilityEngine engine)
    {
        if (ReferenceEquals(_auditEngine, engine))
        {
            SnapshotAuditPolicy(engine);
            _auditEngine = null;
        }
    }
    private void CloseAudit(string status)
    {
        _auditEngine?.EndAuditPopulation(status);
        _auditEngine = null;
    }
    private void WriteAudit()
    {
        using (var writer = new StreamWriter(_output + ".audit-population.csv"))
        {
            writer.WriteLine(VisibilityEngine.AuditPopulationStudy.PopulationHeader);
            foreach (var study in _auditStudies)
                study.WritePopulation(writer);
        }
        using (var writer = new StreamWriter(_output + ".audit-summary.csv"))
        {
            writer.WriteLine(VisibilityEngine.AuditPopulationStudy.SummaryHeader);
            if (_auditStudies.Count == 0)
                writer.WriteLine("0,__capture__,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0," + R(AuditSeconds) + ",0,-1,complete,,no-engine");
            foreach (var study in _auditStudies)
                study.WriteSummary(writer);
        }
    }
    // settings and host are both null for harness captures. host stays the controller for the raid/camera/AA-policy probes that IEngineHost does not carry.
    internal RuntimeMetrics(string path, string source, PluginSettings settings, HiZController host)
    {
        _output = path;
        _provenance = source ?? "unspecified caller source";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        if (File.Exists(_output) || File.Exists(_output + ".provenance.txt") || File.Exists(_output + ".cameras.csv") ||
            File.Exists(_output + ".totals.csv") || File.Exists(_output + ".audit-population.csv") || File.Exists(_output + ".audit-summary.csv"))
            throw new IOException("Measurement output already exists: " + _output);
        _lastGc0 = GC.CollectionCount(0);
        _lastGc1 = GC.CollectionCount(1);
        _lastGc2 = GC.CollectionCount(2);
        CurrentFrame = Time.frameCount;
        _main = ProfilerRecorders.Open(ProfilerCategory.Internal, "Main Thread");
        _render = ProfilerRecorders.Open(ProfilerCategory.Internal, "Render Thread");
        try
        {
            _gc = ProfilerRecorders.Open(ProfilerCategory.Memory, "GC.Collect");
            _allocated = ProfilerRecorders.Open(ProfilerCategory.Memory, "GC Allocated In Frame");
            _mainUnit = _main.Valid && _main.UnitType.ToString() == "TimeNanoseconds";
            _renderUnit = _render.Valid && _render.UnitType.ToString() == "TimeNanoseconds";
            _gcUnit = _gc.Valid && _gc.UnitType.ToString() == "TimeNanoseconds";
            _allocatedUnit = _allocated.Valid && _allocated.UnitType.ToString() == "Bytes";
            File.WriteAllText(_output + ".provenance.txt", Metadata(settings, host, "start"));
        }
        catch
        {
            Dispose();
            throw;
        }
    }
    private static long ReadProfiler(ProfilerRecorder r, bool unit) => unit && r.Valid && r.Count > 0 ? r.LastValue : -1;
    internal void Add(Counter counter, long value = 1)
    {
        Interlocked.Add(ref _total[(int)counter], value);
    }
    internal void Duration(Counter counter, double ms)
    {
        Add(counter, (long)(ms * 1000000.0));
    }
    internal void Elapsed(Counter counter, long start)
    {
        Add(counter, (long)((Stopwatch.GetTimestamp() - start) * (1000000000.0 / Stopwatch.Frequency)));
    }
    internal long Begin() => Stopwatch.GetTimestamp();
    // Capture-only batch snapshots; serial main-thread eligibility checks, not a renderer partition.
    internal void BeginBackgroundAudit()
    {
        if (Thread.CurrentThread.ManagedThreadId != _mainThread)
        {
            Add(Counter.ThreadMismatch);
            return;
        }
        for (int i = 0; i < BackgroundAuditReasonCount; i++)
            _backgroundAuditReasons[i] = Interlocked.Read(ref _total[(int)Counter.EligibilityRetired + i]);
    }
    internal void EndBackgroundAudit()
    {
        if (Thread.CurrentThread.ManagedThreadId != _mainThread)
        {
            Add(Counter.ThreadMismatch);
            return;
        }
        for (int i = 0; i < BackgroundAuditReasonCount; i++)
        {
            Add((Counter)((int)Counter.BackgroundAuditEligibilityRetired + i),
                Interlocked.Read(ref _total[(int)Counter.EligibilityRetired + i]) - _backgroundAuditReasons[i]);
        }
    }
    internal bool CallbackThread()
    {
        int id = Thread.CurrentThread.ManagedThreadId;
        Interlocked.Exchange(ref _callbackThread, id);
        bool retained = false;
        for (int i = 0; i < _callbackIdentities.Length; i++)
        {
            int previousId = Interlocked.CompareExchange(ref _callbackIdentities[i], id, 0);
            if (previousId == 0 || previousId == id)
            {
                retained = true;
                break;
            }
        }
        if (!retained)
            Add(Counter.CallbackThreadIdentityDrops);
        if (id != _mainThread)
            Add(Counter.ThreadMismatch);
        return id == _mainThread;
    }
    internal void CameraVisit(Camera camera, int stage, int owned)
    {
        int frame = Time.frameCount;
        CurrentFrame = frame;
        int identity = -1;
        for (int i = 0; i < _cameraCount; i++)
            if (ReferenceEquals(_cameras[i], camera))
            {
                identity = i;
                break;
            }
        if (identity < 0)
        {
            if (_cameraCount < CameraCapacity)
            {
                identity = _cameraCount;
                _cameras[_cameraCount++] = camera;
            }
            else
                Add(Counter.CameraIdentityDrops);
        }
        if (_eventCount == EventCapacity)
        {
            Add(Counter.CameraEventDrops);
            return;
        }
        _events[_eventCount] = new CameraEvent
        {
            frame = frame,
            identity = identity,
            stage = stage,
            owned = owned,
            order = _eventCount,
            thread = Thread.CurrentThread.ManagedThreadId
        };
        _eventCount++;
    }
    // First sample includes work since Start; later samples are intervals since the preceding sample, not last-call values.
    internal int Sample(int frame, int mode, VisibilityEngine engine, double captureSeconds = double.NaN)
    {
        if (_disposed || _count == Capacity)
            return -1;
        if (!_sampled || !ReferenceEquals(_lastEngine, engine) || _lastMode != mode)
        {
            _epoch++;
            _lastEngine = engine;
            _lastMode = mode;
            _sampled = true;
        }
        int row = _count++;
        _frames[row] = frame;
        _modes[row] = mode;
        _epochs[row] = _epoch;
        _seconds[row] = double.IsNaN(captureSeconds) ? (Stopwatch.GetTimestamp() - _started) / (double)Stopwatch.Frequency : captureSeconds;
        while (_deltaChunks.Count <= (row >> ChunkRowsShift))
            _deltaChunks.Add(new long[ChunkRows * Width]);
        CurrentFrame = frame;
        AttachAuditEngine(engine);
        var chunk = _deltaChunks[row >> ChunkRowsShift];
        int chunkBase = (row & (ChunkRows - 1)) * Width;
        for (int c = 0; c < Width; c++)
        {
            long value = Interlocked.Read(ref _total[c]);
            chunk[chunkBase + c] = value - _previous[c];
            _previous[c] = value;
        }
        int n = GC.CollectionCount(0);
        _gc0[row] = n - _lastGc0;
        _lastGc0 = n;
        n = GC.CollectionCount(1);
        _gc1[row] = n - _lastGc1;
        _lastGc1 = n;
        n = GC.CollectionCount(2);
        _gc2[row] = n - _lastGc2;
        _lastGc2 = n;
        _callbackThreads[row] = Interlocked.Exchange(ref _callbackThread, -1);
        _profilerMain[row] = ReadProfiler(_main, _mainUnit);
        _profilerRender[row] = ReadProfiler(_render, _renderUnit);
        _profilerGc[row] = ReadProfiler(_gc, _gcUnit);
        _profilerAllocated[row] = ReadProfiler(_allocated, _allocatedUnit);
        return row;
    }
    internal static string CsvHeader
    {
        get
        {
            var b = new StringBuilder("captureSeconds,engineEpoch,metricFrame,metricMode,gc0Delta,gc1Delta,gc2Delta," +
                "profilerMainMs,profilerRenderMs,profilerGcMs,profilerAllocatedBytes,threadAllocatedBytes,rawPacketLaneChanges," +
                "callbackThreadId,captureMainThreadId,aggregationValid");
            foreach (string name in Enum.GetNames(typeof(Counter)))
                if (name != "Count")
                    b.Append(',').Append("delta").Append(name);
            return b.ToString();
        }
    }
    internal string CsvRow(int row)
    {
        if (row < 0 || row >= _count)
            return "";
        var b = new StringBuilder();
        b.Append(R(_seconds[row])).Append(',').Append(_epochs[row]).Append(',').Append(_frames[row]).Append(',').Append(_modes[row])
            .Append(',').Append(_gc0[row]).Append(',').Append(_gc1[row]).Append(',').Append(_gc2[row]);
        b.Append(',').Append(_profilerMain[row] < 0 ? "NaN" : R(_profilerMain[row] / 1000000.0))
            .Append(',').Append(_profilerRender[row] < 0 ? "NaN" : R(_profilerRender[row] / 1000000.0))
            .Append(',').Append(_profilerGc[row] < 0 ? "NaN" : R(_profilerGc[row] / 1000000.0))
            .Append(',').Append(_profilerAllocated[row]);
        b.Append(",-1,-1,").Append(_callbackThreads[row]).Append(',').Append(_mainThread).Append(',').Append(Interlocked.Read(ref _total[(int)Counter.ThreadMismatch]) == 0 ? 1 : 0);
        var chunk = _deltaChunks[row >> ChunkRowsShift];
        int chunkBase = (row & (ChunkRows - 1)) * Width;
        for (int c = 0; c < Width; c++)
        {
            b.Append(',');
            long v = chunk[chunkBase + c];
            b.Append(((Counter)c).ToString().EndsWith("Ms", StringComparison.Ordinal) ? R(v / 1000000.0) : v.ToString(CultureInfo.InvariantCulture));
        }
        return b.ToString();
    }
    private string Metadata(PluginSettings settings, HiZController host, string boundary)
    {
        var b = new StringBuilder();
        var assembly = typeof(Plugin).Assembly;
        b.AppendLine("schema=runtime-metrics-1").AppendLine("boundary=" + boundary).AppendLine("utc=" + DateTime.UtcNow.ToString("O"))
            .AppendLine("caller=" + _provenance).AppendLine("dll=" + assembly.Location)
            .AppendLine("mvid=" + assembly.ManifestModule.ModuleVersionId);
        b.AppendLine("application.isEditor=" + Application.isEditor + "; source=UnityEngine.Application.isEditor");
        try
        {
            using (var process = Process.GetCurrentProcess())
            {
                b.AppendLine("process.name=" + process.ProcessName + ";process.id=" + process.Id.ToString(CultureInfo.InvariantCulture) +
                    ";source=System.Diagnostics.Process.GetCurrentProcess");
            }
        }
        catch (Exception ex)
        {
            b.AppendLine("process=unavailable;source=System.Diagnostics.Process.GetCurrentProcess;reason=" + ex.GetType().Name);
        }
        b.AppendLine("clock.source=System.Diagnostics.Stopwatch.GetTimestamp; on Windows high-resolution Stopwatch uses QueryPerformanceCounter");
        b.AppendLine("clock.startedTicks=" + _started.ToString(CultureInfo.InvariantCulture))
            .AppendLine("clock.frequency=" + Stopwatch.Frequency.ToString(CultureInfo.InvariantCulture))
            .AppendLine("clock.highResolution=" + Stopwatch.IsHighResolution);
        b.AppendLine("clock.startedQpcMilliseconds=" + R(_started * (1000.0 / Stopwatch.Frequency)))
            .AppendLine("clock.alignment=default captureSeconds + startedTicks/frequency is absolute stopwatch seconds; " +
                "explicit captureSeconds supplied by a harness must use that same origin for PresentMon --qpc_time_ms alignment");
        try
        {
            using (var sha = SHA256.Create())
            using (var file = File.OpenRead(assembly.Location))
                b.AppendLine("sha256=" + BitConverter.ToString(sha.ComputeHash(file)).Replace("-", ""));
        }
        catch (Exception ex)
        {
            b.AppendLine("sha256=unavailable: " + ex.GetType().Name);
        }
        b.AppendLine("unity=" + Application.unityVersion).AppendLine("graphics=" + SystemInfo.graphicsDeviceType)
            .AppendLine("display=Screen.width/height:" + Screen.width + "x" + Screen.height + ";currentResolution:" + Screen.currentResolution);
        b.AppendLine("aa.qualityAntiAliasing=" + QualitySettings.antiAliasing + "; source=Unity QualitySettings; native AA policy only available with host/engine");
        b.AppendLine("config.source=live Plugin ConfigEntry.Value via reflection at capture boundaries; " +
            "aa.native.source=VisibilityEngine.MeasurementAaPolicy; map.source=GameWorld.LocationId when available; " +
            "scene paths/names are separate observations");
        try
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            b.AppendLine("raid.locationId=" + (world == null ? "unavailable" : string.IsNullOrEmpty(world.LocationId) ? "unavailable (empty)" : world.LocationId) +
                ";source=Comfort.Common.Singleton<EFT.GameWorld>.Instance.LocationId");
        }
        catch (Exception ex)
        {
            b.AppendLine("raid.locationId=unavailable;source=Comfort.Common.Singleton<EFT.GameWorld>.Instance.LocationId;reason=" + ex.GetType().Name);
        }
        try
        {
            var game = Singleton<AbstractGame>.Instantiated ? Singleton<AbstractGame>.Instance : null;
            b.AppendLine("raid.gameStatus=" + (game == null ? "unavailable" : game.Status.ToString()) + ";source=Comfort.Common.Singleton<EFT.AbstractGame>.Instance.Status");
        }
        catch (Exception ex)
        {
            b.AppendLine("raid.gameStatus=unavailable;source=Comfort.Common.Singleton<EFT.AbstractGame>.Instance.Status;reason=" + ex.GetType().Name);
        }
        try
        {
            b.AppendLine("raid.ready=" + (host == null ? "unavailable" : host.RaidReady.ToString()) +
                ";source=Plugin.RaidReady (GameWorld.MainPlayer.HealthController.IsAlive and AbstractGame.Status Started; requires Plugin)");
        }
        catch (Exception ex)
        {
            b.AppendLine("raid.ready=unavailable;source=Plugin.RaidReady;reason=" + ex.GetType().Name);
        }
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            var scene = SceneManager.GetSceneAt(i);
            b.AppendLine("scene.source=SceneManager;path=" + scene.path + ";name=" + scene.name + ";loaded=" + scene.isLoaded);
        }
        var camera = host == null ? Camera.main : host.MeasurementCamera;
        b.AppendLine(camera == null
            ? "camera=unavailable"
            : "camera.source=" + (host == null ? "Camera.main" : "Plugin.camera") + ";id=" + camera.GetInstanceID() + ";name=" + camera.name +
                ";pixels=" + camera.pixelWidth + "x" + camera.pixelHeight + ";targetDisplay=" + camera.targetDisplay);
        if (host != null)
        {
            foreach (var entry in ConfigDump.Entries)
                b.AppendLine("config." + entry.Name + "=" + entry.Read(settings));
            try
            {
                b.AppendLine("aa.native=" + host.MeasurementAaPolicy);
            }
            catch (Exception ex)
            {
                b.AppendLine("aa.native=unavailable:" + ex.GetType().Name);
            }
        }
        else
            b.AppendLine("config=unavailable without Plugin; harness must supply exact fixture policy in caller provenance; " +
                "raid identity is only the directly observed GameWorld.LocationId above, never inferred from scene paths");
        b.AppendLine("coldRecovery.policySource=last attached VisibilityEngine boundary snapshot; " +
            "enabled/sweep/pause known only after recovery-policy initialization and fixed per engine; " +
            "shared audit budget is live host config at this boundary or last attached engine boundary when host absent");
        b.AppendLine("coldRecovery.enabled=" + (_auditPolicyKnown ? _auditPolicyEnabled.ToString() : "unavailable"));
        b.AppendLine("coldRecovery.sweepSeconds=" + (_auditPolicyKnown ? R(_auditSweepSeconds) : "unavailable"));
        b.AppendLine("coldRecovery.pauseSeconds=" + (_auditPolicyKnown ? R(_auditPauseSeconds) : "unavailable"));
        b.AppendLine("coldRecovery.fastAuditCount=" + (_auditPolicyKnown ? _auditFastCount.ToString(CultureInfo.InvariantCulture) : "unavailable"));
        b.AppendLine("coldRecovery.coldRecoveryCount=" + (_auditPolicyKnown ? _auditColdCount.ToString(CultureInfo.InvariantCulture) : "unavailable"));
        b.AppendLine("coldRecovery.captureSeconds=" + R(_stoppedSeconds < 0 ? AuditSeconds : _stoppedSeconds));
        b.AppendLine("coldRecovery.captureClock=System.Diagnostics.Stopwatch capture duration; not controlled/synthetic scheduler time");
        b.AppendLine("coldRecovery.captureContext=" + (host == null ? "harness/no-plugin" : "plugin"));
        b.AppendLine("coldRecovery.phase=" + _auditPhase);
        double budgetMs = host == null ? _auditBudgetMilliseconds : settings.MaxDynamicAuditMilliseconds.Value;
        b.AppendLine("coldRecovery.perFrameCap=" + ColdRecoverySchedule.PerFrameCap);
        b.AppendLine("coldRecovery.sharedAuditBudgetMs=" + (double.IsNaN(budgetMs) || double.IsInfinity(budgetMs) ? "unavailable" : R(budgetMs)));
        b.AppendLine("coldRecovery.sharedAuditBudgetSource=" + (host == null
            ? "last attached engine boundary snapshot; unavailable without engine host"
            : "live Plugin.MaxDynamicAuditMilliseconds at provenance boundary (engine fallback .15f when ConfigEntry absent)"));
        b.AppendLine("coldRecovery.schedule=unscaled wallclock; paced sweep then pause from actual completion; " +
            "start-cohort only, additions wait next sweep; count/time limits can extend sweep, no catchup burst; " +
            "empty/no-fast pause skips timed audit and reason snapshots");
        b.AppendLine("coldRecovery.safety=query-invalid unsupported-driver dynamic entries without ownership/proof/retry state only; " +
            "unowned shadow-group members are admitted because they pin linked groups drawing; fast lane has priority; " +
            "explicit invalidations/native owner hooks/direct geometry validation bypass slow timing; " +
            "each scheduled cold visit requests full refresh, not legacy three-visit deferral");
        b.AppendLine("semantics=delta counters; nested spans are NOT additive. Consume includes coverage/decode/apply; " +
            "Decode includes setup/scan/classify/confirm/diagnostic; HideApply includes retry and queued geometry; " +
            "OtherCamera includes OtherRestore. First delta starts at capture start. Engine epoch changes on mode or engine identity. " +
            "Frame interval is LateUpdate-to-LateUpdate; render callbacks later in a frame appear in next interval.");
        b.AppendLine("rawPacketLaneChanges=-1: reason/raw-lane flips not observed by existing packed algorithm; " +
            "CanonicalStateTransitions excludes forced metadata revisits and is post-filter, not raw packet flips.");
        b.AppendLine("staging=Submissions/Completions/Accepted/Rejected are physical packets, not temporal observations. " +
            "SnapshotBuilds counts actual hierarchy builds. FullQuerySubmissions/Consumes count whole-packet queries; " +
            "every frame is the only query cadence.");
        b.AppendLine("threadAllocatedBytes=-1: allocation API failed positive control; profilerAllocatedBytes is independently validity/unit checked. " +
            "Profiler values are latest Unity samples, not callback-span deltas; NaN/-1 means unsupported/no sample. " +
            "ThreadMismatch invalidates aggregation for the entire capture; counter updates are atomic but cross-thread snapshots are not transactional.");
        b.AppendLine("queueAge=frames since actual QueueHide during this capture; preexisting or replaced entries unknown. " +
            "QueueAdmissionAge sampled at dequeue, application age only successful hide; " +
            "ProofAdmissionAge measures AddWaiting to actual confirmation admission. No always-on enqueue metadata.");
        b.AppendLine("callbackThreadId=last callback thread since preceding sample, -1 means no callback; " +
            "aggregationValid is capture-wide and invalidates every row after ANY non-capture-thread callback. " +
            "Audit early-return counters describe all RefreshDynamicEntryCore invocations (audit plus pending geometry checks), " +
            "while AuditVisits/Cold/ActiveProof are fallback-audit-only.");
        b.AppendLine("BackgroundAuditEligibility*/BackgroundAuditCoverage*=global eligibility/coverage reason-counter differences scoped to " +
            "the serial main-thread fallback audit batch only, including partial work on failure; excludes outside pending-geometry/static checks. " +
            "Counts are eligibility CHECK occurrences, not necessarily one per renderer or an exhaustive AuditVisits partition; " +
            "Coverage reasons overlap EligibilityCoverage. Capture-session snapshots only; no per-item snapshots or new native queries.");
        b.AppendLine("AuditColdDeferred=legacy fast-lane backoff only: actual audit visits that defer full eligibility refresh under existing safety guards. " +
            "ColdRecoveryVisits bypass that old three-visit deferral and request a full refresh. " +
            "AuditColdVisits describes no-active-proof state, not scheduler lane; it can overlap either FastAuditVisits or ColdRecoveryVisits.");
        b.AppendLine("AuditVisits=FastAuditVisits+ColdRecoveryVisits for actual fallback audit visits. " +
            "AuditMs is their shared inclusive audit envelope; cold work skipped during pacing/pause is neither visited nor deferred. " +
            "Sweep/pause/overrun counters describe scheduler activity, not time attributed to subjects; " +
            "fullChecks can also include existing direct validation outside audits.");
        b.AppendLine("storage=up to 72000 samples (counter deltas allocated in 1024-row chunks as the capture grows),32768 camera events," +
            "64 camera identities; event/identity overflow explicitly counted; Sample returns -1 at sample capacity. " +
            "Totals sidecar includes unsampled final interval. Counter names ending Ms are milliseconds, others event/count/frame sums; " +
            "age means require matching Samples denominator.");
        b.AppendLine("auditPopulation.schema=1; capture-only actual coverageAuditEntries census at start/engine attach and end plus membership events; " +
            "not all renderers, retry entries, visits, or lifetime statistics. " +
            "EngineEpoch here is a separate monotonic per-engine attachment identity. " +
            "Subject id is capture-unique Entry object incarnation; slots/renderer IDs can be reused.");
        b.AppendLine("auditPopulation.exposure=first/last visits use frame/clock cached at coverage batch; " +
            "fullChecks counts actual shared eligibility evaluations, including ordinary validations outside fallback audits. " +
            "Unvisited/only-deferred entries cannot be neverObservedChange; observed-only does not prove physical immutability. " +
            "Boundary recoveries are separate, never attributed to audits. " +
            "Normal-runtime recoveries include audit and existing direct validation paths. " +
            "ever flags apply only initial cold ineligible/query-invalid cohorts, never already eligible at start; " +
            "suppression is actual subsequent Hide ownership.");
        b.AppendLine("auditPopulation.cost=nonzero capture-only dictionaries/counters at existing hooks, " +
            "boundary shared non-counting eligibility/native flags/path queries and retained rows; " +
            "boundaryMs measures census cost, auditTicks=-1 (per-subject timing unavailable; do not apportion global audit time). " +
            "No per-visit strings/disk I/O; native flags and identity paths are boundary-only. " +
            "Sidecars include status/error and __capture__ sentinel even empty. " +
            "Census membership is total fast+cold fallback union, independent of scheduler policy. " +
            "Exit engine-cutover/engine-disposed/retired/removed are censored exposure, not unchanged evidence.");
        b.AppendLine("auditPopulation.exportStatus=" + (_auditExportError.Length == 0 ? "ok" : "incomplete")).AppendLine("auditPopulation.exportError=" + _auditExportError);
        b.AppendLine("auditPopulation.storage=capture-grown one row per actual unique Entry; no intentional population/transition drops or per-visit rows; " +
            "any census error marks its epoch incomplete (unknown missing population is not a zero census). " +
            "auditRemovalSeconds is the first cached-batch audit exit time; " +
            "observations may continue outside the audit until observationEndSeconds. Retired subjects end at retirement. " +
            "Metadata/path/native-flag snapshots are initial and final only, not per-visit samples.");
        b.AppendLine("auditPopulation.lanes=optional trailing initialAuditLane,currentAuditLane,fastVisits,coldRecoveryVisits; " +
            "lane snapshots are boundary observations, not residence time. fastVisits+coldRecoveryVisits=visits. " +
            "InitialCold/coldVisits retain no-active-proof meaning and are not ColdRecovery lane identity. " +
            "Missing lane fields in older captures are unavailable, never assumed zero.");
        for (int i = 0; i < _auditStudies.Count; i++)
            b.AppendLine("auditPopulation.study." + i + ".status=" + _auditStudies[i].Status + ";error=" + _auditStudies[i].Error +
                ";boundaryMs=" + R(_auditStudies[i].BoundaryMs) + ";baselineBoundaryMs=" + R(_auditStudies[i].BaselineBoundaryMs) +
                ";finalBoundaryMs=" + R(_auditStudies[i].FinalBoundaryMs));
        return b.ToString();
    }
    internal string Stop(PluginSettings settings, HiZController host)
    {
        if (_disposed)
            return _output;
        _stoppedSeconds = AuditSeconds; // Freeze before boundary/export I/O; totals include the unsampled runtime tail.
        CloseAudit("capture-stop");
        try
        {
            WriteAudit();
        }
        catch (Exception ex)
        {
            _auditExportError = ex.GetType().Name + ": " + ex.Message;
            foreach (var study in _auditStudies)
                study.Failed(ex);
        }
        Dispose();
        using (var writer = new StreamWriter(_output))
        {
            writer.WriteLine(CsvHeader);
            for (int i = 0; i < _count; i++)
                writer.WriteLine(CsvRow(i));
        }
        using (var writer = new StreamWriter(_output + ".totals.csv"))
        {
            writer.WriteLine("counter,unit,cumulative,sampledCumulative,unsampledFinalDelta");
            for (int c = 0; c < Width; c++)
            {
                string name = ((Counter)c).ToString();
                bool ms = name.EndsWith("Ms", StringComparison.Ordinal);
                long value = Interlocked.Read(ref _total[c]);
                writer.WriteLine(string.Join(",", name, ms ? "ms" : "count",
                    ms ? R(value / 1000000.0) : value.ToString(CultureInfo.InvariantCulture),
                    ms ? R(_previous[c] / 1000000.0) : _previous[c].ToString(CultureInfo.InvariantCulture),
                    ms ? R((value - _previous[c]) / 1000000.0) : (value - _previous[c]).ToString(CultureInfo.InvariantCulture)));
            }
        }
        using (var writer = new StreamWriter(_output + ".cameras.csv"))
        {
            writer.WriteLine("order,frame,cameraIdentity,stage,ownedBefore,threadId");
            for (int i = 0; i < _eventCount; i++)
            {
                var e = _events[i];
                writer.WriteLine(string.Join(",", e.order, e.frame, e.identity, e.stage, e.owned, e.thread));
            }
        }
        var text = new StringBuilder(Metadata(settings, host, "stop"));
        text.AppendLine("camera stages=0 gameplay preCull;1 other preCull;2 gameplay preRender;3 gameplay postRender");
        for (int i = 0; i < _callbackIdentities.Length; i++)
        {
            int id = Volatile.Read(ref _callbackIdentities[i]);
            if (id != 0)
                text.AppendLine("callbackThreadSeen=" + id);
        }
        for (int i = 0; i < _cameraCount; i++)
        {
            var c = _cameras[i];
            text.AppendLine("cameraIdentity." + i + "=" +
                (c == null ? "destroyed/unavailable" : c.GetInstanceID() + ";" + c.name + ";type=" + c.cameraType + ";mask=" + c.cullingMask));
        }
        File.AppendAllText(_output + ".provenance.txt", text.ToString());
        return _output;
    }
    public void Dispose()
    {
        if (_disposed)
            return;
        CloseAudit("capture-disposed");
        _disposed = true;
        _main.Dispose();
        _render.Dispose();
        _gc.Dispose();
        _allocated.Dispose();
    }
}
