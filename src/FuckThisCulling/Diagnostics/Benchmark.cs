using System;
using System.Globalization;
using System.IO;
using Comfort.Common;
using EFT;
using FuckThisCulling.Engine;
using Unity.Profiling;
using UnityEngine;
using static FuckThisCulling.Diagnostics.DiagnosticFormat;

namespace FuckThisCulling.Diagnostics;

// Fixed recording storage. Counters, frame timing capture and disk output are
// completely inactive unless the user starts frame CSV capture in Controls.
internal sealed class Benchmark
{
    private const int Capacity = 72000;
    private struct Row
    {
        internal int frame, mode, modeAge, age, trees, meshes, panes;
        internal bool debug, overlay, frozen;
        internal double dt, cpuMain, cpuRender, gpuFrame, prep, consume, callback, hiz, query;
        internal long draws, batches, accepted, rejected, busy, errors, writes, gameplayCallbacks, otherCallbacks, otherRestorations, otherRestoredRenderers;
        internal double decode, apply, lastOtherRestore;
        internal int applyOperations;
        internal int newHides, newRestores;
        internal long hideTransitions, restoreTransitions;
        internal int changedRenderers, decodedWords, externalRetries, pendingAdmissions;
        internal int nativeJitterCycle, effectiveConfirmation;
        internal bool flipY;
        internal int pendingHides, disabledChecks, dynamicRenderers, coverageAuditChecks;
        internal double coverageMs;
        internal long coverageInvalidations, coverageRestorations, capacityDrops;
        internal int detailPolicy, detailDisplayWidth, detailDisplayHeight;
        // Held as double so the CSV keeps the widened-float text it has always had.
        internal double detailDistance, detailDiameter, detailVisibleArea;
        internal string rejection;
        internal double sourceTranslation, sourceRotation, sourceProjectionDelta;
        internal long classificationResets;
        internal long incrementalPoseResults, staleExpiryRestores;
        internal int confirmationVisits, startupSuppressed;
        internal double decodeSetup, packedScan, classification, confirmation, diagnosticDecode, restore, hideApply;
        internal int actionableRenderers, scannedWords, scanRepairWords, tinyHoleHeldVisible;
        internal long tinyHoleViewResets;
        internal int scanPath, scanForcedWords;
        internal long gpuMaskQueries;
        internal bool querySubmitted;
        internal int metricRow;
        internal string armLabel;
        internal bool armWarmup;
        internal long mainThreadKcycles, renderThreadKcycles, jobWorkerKcycles, processKcycles;
        internal bool uiOpen;
        internal int behindHidden, pcGateHidden;
        internal long behindQueued, behindApplied, behindRevealed;
    }
    // The CSV header and every row are generated from Columns, one ordered table, so they cannot drift apart.
    // Cells never write a leading delimiter; a group (recorder or metrics block) writes its own leading delimiters.
    private delegate void CellWriter(TextWriter writer, in Row row);
    private delegate void GroupWriter(Benchmark benchmark, TextWriter writer, int index, in Row row, bool header);
    private delegate int IntOf(in Row row);
    private delegate long LongOf(in Row row);
    private delegate double DoubleOf(in Row row);
    private delegate bool BoolOf(in Row row);
    private delegate string TextOf(in Row row);
    private readonly struct Column
    {
        internal readonly string Name;
        internal readonly CellWriter Cell;
        internal readonly GroupWriter Group;
        internal Column(string name, CellWriter cell, GroupWriter group)
        {
            Name = name;
            Cell = cell;
            Group = group;
        }
    }
    private static Column Int(string name, IntOf get) => new Column(name, (TextWriter writer, in Row row) => writer.Write(get(in row).ToString(CultureInfo.InvariantCulture)), null);
    private static Column Long(string name, LongOf get) => new Column(name, (TextWriter writer, in Row row) => writer.Write(get(in row).ToString(CultureInfo.InvariantCulture)), null);
    private static Column Dbl(string name, DoubleOf get) => new Column(name, (TextWriter writer, in Row row) => writer.Write(R(get(in row))), null);
    private static Column Flag(string name, BoolOf get) => new Column(name, (TextWriter writer, in Row row) => writer.Write(get(in row) ? '1' : '0'), null);
    private static Column Text(string name, TextOf get) => new Column(name, (TextWriter writer, in Row row) => writer.Write(get(in row)), null);
    private static Column Block(GroupWriter write) => new Column(null, null, write);
    private static readonly Column[] Columns = BuildColumns();
    // Everything from armLabel on: the part a matched run appends after the recorder blocks.
    private static readonly int TailStart = Array.FindIndex(Columns, column => column.Name == "armLabel");
    private static Column[] BuildColumns() => new[]
    {
        Int("frame",(in Row r)=>r.frame),
        Text("mode",(in Row r)=>((TestMode)r.mode).ToString()),
        Int("modeAgeFrames",(in Row r)=>r.modeAge),
        Dbl("frameMs",(in Row r)=>r.dt),
        Dbl("cpuMainMs",(in Row r)=>r.cpuMain),
        Dbl("cpuRenderMs",(in Row r)=>r.cpuRender),
        Dbl("gpuFrameMs",(in Row r)=>r.gpuFrame),
        Long("drawCalls",(in Row r)=>r.draws),
        Long("batches",(in Row r)=>r.batches),
        Dbl("prepMs",(in Row r)=>r.prep),
        Dbl("consumeMs",(in Row r)=>r.consume),
        Dbl("callbackMs",(in Row r)=>r.callback),
        Dbl("hizMs",(in Row r)=>r.hiz),
        Dbl("queryMs",(in Row r)=>r.query),
        Int("readbackAge",(in Row r)=>r.age),
        Int("treesSuppressed",(in Row r)=>r.trees),
        Int("meshesSuppressed",(in Row r)=>r.meshes),
        Int("panesSuppressed",(in Row r)=>r.panes),
        Long("accepted",(in Row r)=>r.accepted),
        Long("rejected",(in Row r)=>r.rejected),
        Long("busyDrops",(in Row r)=>r.busy),
        Long("readbackErrors",(in Row r)=>r.errors),
        Flag("debugVisible",(in Row r)=>r.debug),
        Flag("overlay",(in Row r)=>r.overlay),
        Dbl("decodeMs",(in Row r)=>r.decode),
        Dbl("applyMs",(in Row r)=>r.apply),
        Int("applyOperations",(in Row r)=>r.applyOperations),
        Long("stateWrites",(in Row r)=>r.writes),
        Long("gameplayCallbacks",(in Row r)=>r.gameplayCallbacks),
        Long("otherCallbacks",(in Row r)=>r.otherCallbacks),
        Long("otherRestorations",(in Row r)=>r.otherRestorations),
        Long("otherRestoredRenderers",(in Row r)=>r.otherRestoredRenderers),
        Dbl("lastOtherRestoreMs",(in Row r)=>r.lastOtherRestore),
        Flag("frozen",(in Row r)=>r.frozen),
        Int("newHides",(in Row r)=>r.newHides),
        Int("newRestores",(in Row r)=>r.newRestores),
        Long("hideTransitions",(in Row r)=>r.hideTransitions),
        Long("restoreTransitions",(in Row r)=>r.restoreTransitions),
        Int("changedRenderers",(in Row r)=>r.changedRenderers),
        Int("decodedWords",(in Row r)=>r.decodedWords),
        Int("externalRetries",(in Row r)=>r.externalRetries),
        Int("pendingAdmissions",(in Row r)=>r.pendingAdmissions),
        Int("nativeJitterCycle",(in Row r)=>r.nativeJitterCycle),
        Int("effectiveConfirmation",(in Row r)=>r.effectiveConfirmation),
        Flag("depthFlipY",(in Row r)=>r.flipY),
        Int("pendingHides",(in Row r)=>r.pendingHides),
        Int("externalDisabledChecks",(in Row r)=>r.disabledChecks),
        Int("dynamicRenderers",(in Row r)=>r.dynamicRenderers),
        Dbl("coverageSafetyMs",(in Row r)=>r.coverageMs),
        Long("coverageInvalidations",(in Row r)=>r.coverageInvalidations),
        Long("dynamicCapacityDrops",(in Row r)=>r.capacityDrops),
        Long("coverageRestorations",(in Row r)=>r.coverageRestorations),
        Int("coverageAuditChecks",(in Row r)=>r.coverageAuditChecks),
        Int("distantDetailPolicy",(in Row r)=>r.detailPolicy),
        Dbl("distantDetailMinDistance",(in Row r)=>r.detailDistance),
        Dbl("distantDetailMaxDiameterPixels",(in Row r)=>r.detailDiameter),
        Dbl("distantDetailMaxVisibleAreaPixels",(in Row r)=>r.detailVisibleArea),
        Int("detailDisplayWidth",(in Row r)=>r.detailDisplayWidth),
        Int("detailDisplayHeight",(in Row r)=>r.detailDisplayHeight),
        Text("rejectionReason",(in Row r)=>r.rejection),
        Dbl("sourceTranslationMetres",(in Row r)=>r.sourceTranslation),
        Dbl("sourceRotationDegrees",(in Row r)=>r.sourceRotation),
        Dbl("sourceProjectionDelta",(in Row r)=>r.sourceProjectionDelta),
        Long("classificationResets",(in Row r)=>r.classificationResets),
        Long("incrementalPoseResults",(in Row r)=>r.incrementalPoseResults),
        Long("staleExpiryRestores",(in Row r)=>r.staleExpiryRestores),
        Int("confirmationVisits",(in Row r)=>r.confirmationVisits),
        Int("startupSuppressed",(in Row r)=>r.startupSuppressed),
        Dbl("decodeSetupMs",(in Row r)=>r.decodeSetup),
        Dbl("packedScanMs",(in Row r)=>r.packedScan),
        Dbl("classificationMs",(in Row r)=>r.classification),
        Dbl("confirmationMs",(in Row r)=>r.confirmation),
        Dbl("diagnosticDecodeMs",(in Row r)=>r.diagnosticDecode),
        Dbl("restoreMs",(in Row r)=>r.restore),
        Dbl("hideApplyMs",(in Row r)=>r.hideApply),
        Int("actionableRenderers",(in Row r)=>r.actionableRenderers),
        Int("scannedWords",(in Row r)=>r.scannedWords),
        Int("scanPath",(in Row r)=>r.scanPath),
        Int("scanForcedWords",(in Row r)=>r.scanForcedWords),
        Long("gpuMaskQueries",(in Row r)=>r.gpuMaskQueries),
        Flag("querySubmitted",(in Row r)=>r.querySubmitted),
        Int("scanRepairWords",(in Row r)=>r.scanRepairWords),
        Int("tinyHoleHeldVisible",(in Row r)=>r.tinyHoleHeldVisible),
        Long("tinyHoleViewResets",(in Row r)=>r.tinyHoleViewResets),
        Block((Benchmark b, TextWriter w, int i, in Row r, bool header) =>
        {
            w.Write(',');
            w.Write(header ? RuntimeMetrics.CsvHeader : b._metrics.CsvRow(r.metricRow));
        }),
        Block((Benchmark b, TextWriter w, int i, in Row r, bool header) =>
        {
            if (header)
                b._shadows.WriteHeader(w);
            else
                b._shadows.WriteRow(w, i);
        }),
        Block((Benchmark b, TextWriter w, int i, in Row r, bool header) =>
        {
            if (header)
                b._render.WriteHeader(w);
            else
                b._render.WriteRow(w, i);
        }),
        Text("armLabel",(in Row r)=>r.armLabel),
        Flag("armWarmup",(in Row r)=>r.armWarmup),
        Block((Benchmark b, TextWriter w, int i, in Row r, bool header) =>
        {
            if (header)
                ThreadCpuRecorders.WriteHeader(w);
            else
                ThreadCpuRecorders.WriteRow(w, r.mainThreadKcycles, r.renderThreadKcycles, r.jobWorkerKcycles, r.processKcycles);
        }),
        Flag("uiOpen",(in Row r)=>r.uiOpen),
        Int("behindHidden",(in Row r)=>r.behindHidden),
        Long("behindQueued",(in Row r)=>r.behindQueued),
        Long("behindApplied",(in Row r)=>r.behindApplied),
        Long("behindRevealed",(in Row r)=>r.behindRevealed),
        Int("pcGateHidden",(in Row r)=>r.pcGateHidden)
    };
    private readonly HiZController _controller;
    private readonly PluginSettings _settings;
    private readonly StatusNotice _notice;
    private readonly Func<bool> _configurationMenuOpen;
    private readonly FrameTiming[] _timing = new FrameTiming[1];
    // Row storage and the recorders exist only for the duration of a capture (Start to the end of Stop).
    private Row[] _rows;
    private ShadowRecorders _shadows;
    private RenderRecorders _render;
    private ThreadCpuRecorders _cpu;
    private int _count, _lastMode = -1, _modeStart;
    private ProfilerRecorder _draws, _batches;
    private string _start;
    private RuntimeMetrics _metrics;
    private string _outputFile;
    private BenchmarkCaptureClock _captureClock;
    private double _captureStarted, _anchorRealtime, _nextProgress, _progressExpires;
    private DateTime _anchorUtc;
    private string _progressText = "", _progressPhase = "";
    private GUIStyle _progressStyle;
    private MatchedArmSchedule _matched;
    private bool _originalHiZ;
    internal bool MatchedActive => _matched != null;
    internal bool Active { get; private set; }
    internal Benchmark(HiZController controller, PluginSettings settings, StatusNotice notice, Func<bool> configurationMenuOpen)
    {
        _controller = controller;
        _settings = settings;
        _notice = notice;
        _configurationMenuOpen = configurationMenuOpen;
    }
    // Mode and the persisted checkbox are written only by the controller; the benchmark asks for A or D through it.
    private void RequestBenchmarkMode(bool enabled) => _controller.RequestMode(enabled ? TestMode.D : TestMode.A);
    internal void Toggle()
    {
        if (Active)
        {
            Stop("user stop");
            return;
        }
        Start();
    }
    internal void ToggleMatched()
    {
        if (MatchedActive)
        {
            Stop("user stop");
            return;
        }
        if (Active)
        {
            _controller.Report("Stop the current frame CSV capture before starting a matched benchmark.");
            return;
        }
        if (!_controller.RaidReady)
        {
            _controller.Report("Matched A/D benchmark requires a started, live raid.");
            return;
        }
        _originalHiZ = _controller.BenchmarkRequestedHiZ;
        _matched = new MatchedArmSchedule(_settings.MatchedArmSeconds.Value, _settings.MatchedWarmupSeconds.Value, _settings.MatchedRepeats.Value);
        try
        {
            Start();
            UpdateProgress(Time.realtimeSinceStartupAsDouble, true);
        }
        catch
        {
            if (Active)
                Stop("start failed");
            else
            {
                _matched = null;
                RequestBenchmarkMode(_originalHiZ);
            }
            throw;
        }
    }
    private void Start()
    {
        _count = 0;
        _lastMode = -1;
        _anchorRealtime = Time.realtimeSinceStartupAsDouble;
        _anchorUtc = DateTime.UtcNow;
        _start = _anchorUtc.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);
        _captureStarted = _anchorRealtime;
        _captureClock = new BenchmarkCaptureClock();
        _nextProgress = 0;
        _progressPhase = "";
        _progressExpires = 0;
        _outputFile = Path.Combine(ModPaths.EnsureCaptures(), "runtime-" + _start + ".csv");
        _metrics = RuntimeMeasurement.Start(
            _outputFile + ".metrics.csv",
            "Benchmark; classification=" + (Application.isEditor ? "editor-actual-plugin" : "normal-client") + "; LateUpdate sample; legacy last-call columns retained",
            _controller);
        _rows = new Row[Capacity];
        _shadows = new ShadowRecorders();
        _render = new RenderRecorders();
        _cpu = new ThreadCpuRecorders();
        try
        {
            _draws = ProfilerRecorders.Open(ProfilerCategory.Render, "Draw Calls Count");
            _batches = ProfilerRecorders.Open(ProfilerCategory.Render, "Batches Count");
            _shadows.Start(_outputFile);
            _render.Start();
            _cpu.Start();
            WriteMetadata();
        }
        catch (Exception error)
        {
            _cpu.Dispose();
            _draws.Dispose();
            _batches.Dispose();
            _shadows.Dispose();
            _render.Dispose();
            ReleaseStorage();
            RuntimeMeasurement.Stop(_controller);
            _metrics = null;
            _progressText = "aborted: benchmark start failed: " + error.Message;
            _progressExpires = Time.realtimeSinceStartupAsDouble + 10;
            _notice.ReportProgress(_progressText, true);
            throw;
        }
        Active = true;
        UpdateProgress(_captureStarted, true);
    }
    private void ReleaseStorage()
    {
        _rows = null;
        _shadows = null;
        _render = null;
        _cpu = null;
    }
    private bool AdvanceMatched(double now)
    {
        if (_matched == null)
            return true;
        if (!_controller.RaidReady)
        {
            Stop("raid ended");
            return false;
        }
        if (_controller.BenchmarkRequestedHiZ != (_matched.Target == TestMode.D))
        {
            Stop("mode switch failed or Enable HiZ was changed");
            return false;
        }
        bool active = _controller.BenchmarkModeActive(_matched.Target), running = _matched.Running;
        if (running && !active)
        {
            Stop("active arm lost its target mode");
            return false;
        }
        if (_matched.Tick(now, active, _captureClock.Paused))
        {
            _controller.Diagnostic("Benchmark arm " + _matched.PreviousLabel + " ended.");
            if (_matched.Complete)
            {
                Stop("matched schedule complete");
                return false;
            }
            RequestBenchmarkMode(_matched.Target == TestMode.D);
            UpdateProgress(now, true);
            return false;
        }
        if (!running && _matched.Running)
            _controller.Diagnostic("Benchmark arm " + _matched.Label + " started (" + _matched.Ordinal + "/" + _matched.Count + ").");
        // Transition/preparation frames are not attributed to either stable arm.
        return _matched.Running;
    }
    private void WriteMetadata()
    {
        var camera = _controller.MeasurementCamera;
        if (camera == null)
            camera = Camera.main;
        string map = "unavailable";
        try
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            if (world != null && !string.IsNullOrEmpty(world.LocationId))
                map = world.LocationId;
        }
        catch (Exception error)
        {
            Log.InfoOnce("benchmark-map", "Benchmark metadata: map unavailable (" + error.GetType().Name + ": " + error.Message + ")");
        }
        var censusCamera = _controller.Raid.TryPreparationCamera(out var prepared) ? prepared : _controller.MeasurementCamera;
        using (var writer = new StreamWriter(_outputFile + ".benchmark-meta.txt"))
        {
            writer.WriteLine("plugin_version=" + PluginInfo.Version);
            writer.WriteLine("assembly_mvid=" + typeof(Plugin).Assembly.ManifestModule.ModuleVersionId);
            writer.WriteLine("config_sha256=" + VisibilityEngine.CensusConfigSha256(_settings, censusCamera));
            writer.WriteLine("map=" + map);
            writer.WriteLine("camera_position=" + (camera == null ? "unavailable" : R(camera.transform.position.x) + "," + R(camera.transform.position.y) + "," + R(camera.transform.position.z)));
            writer.WriteLine("camera_rotation=" + (camera == null ? "unavailable" :
                R(camera.transform.rotation.x) + "," + R(camera.transform.rotation.y) + "," + R(camera.transform.rotation.z) + "," + R(camera.transform.rotation.w)));
            writer.WriteLine("camera_fov=" + (camera == null ? "unavailable" : R(camera.fieldOfView)));
            writer.WriteLine("screen=" + Screen.width + "x" + Screen.height);
            writer.WriteLine("matched_arm_seconds=" + (_matched == null ? "0" : _matched.ArmSeconds.ToString(CultureInfo.InvariantCulture)));
            writer.WriteLine("matched_warmup_seconds=" + (_matched == null ? "0" : _matched.WarmupSeconds.ToString(CultureInfo.InvariantCulture)));
            writer.WriteLine("matched_repeats=" + (_matched == null ? "0" : _matched.Repeats.ToString(CultureInfo.InvariantCulture)));
            writer.WriteLine("arm_schedule=" + (_matched?.Schedule ?? ""));
            writer.WriteLine("arms_sidecar=" + (_matched == null ? "" : Path.GetFileName(_outputFile + ".arms.csv")));
            writer.WriteLine("wait_for_present_marker=" + _render.WaitForPresentMarker);
            _cpu.WriteMetadata(writer);
            writer.WriteLine("arm_clock=unscaled realtime; starts only when target mode is active; transition/preparation frames omitted");
            writer.WriteLine("target_frame_rate=" + Application.targetFrameRate + "; vsync_count=" + QualitySettings.vSyncCount +
                "; refresh_rate=" + Screen.currentResolution.refreshRateRatio.value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            writer.WriteLine("config_policy=" + VisibilityEngine.CensusPolicy(_settings, censusCamera));
        }
    }
    internal void Sample(TestMode mode, VisibilityEngine engine, bool debug, bool overlay)
    {
        if (!Active)
            return;
        _cpu.Sample(out long mainThreadKcycles, out long renderThreadKcycles, out long jobWorkerKcycles, out long processKcycles);
        double now = Time.realtimeSinceStartupAsDouble;
        if (_matched != null && !_controller.RaidReady)
        {
            Stop("raid ended");
            return;
        }
        bool wasReady = _captureClock.Ready, wasPaused = _captureClock.Paused;
        _captureClock.Tick(now, _configurationMenuOpen());
        if (wasPaused != _captureClock.Paused)
            _controller.Diagnostic("Benchmark " + (_captureClock.Paused ? "paused: ConfigurationManager opened." : "resumed: ConfigurationManager closed; next 2 s flagged uiOpen."));
        if (!_captureClock.Ready)
        {
            UpdateProgress(now, false);
            return;
        }
        if (!wasReady && _matched != null)
            RequestBenchmarkMode(_matched.Target == TestMode.D);
        if (!AdvanceMatched(now))
        {
            if (Active)
                UpdateProgress(now, false);
            return;
        }
        UpdateProgress(now, false);
        if (_count == _rows.Length)
        {
            Stop("capture storage full");
            return;
        }
        if (_lastMode != (int)mode)
        {
            _lastMode = (int)mode;
            _modeStart = Time.frameCount;
        }
        FrameTimingManager.CaptureFrameTimings();
        bool frameTiming = FrameTimingManager.GetLatestTimings(1, _timing) > 0;
        var value = new Row
        {
            frame = Time.frameCount,
            mode = (int)mode,
            modeAge = Time.frameCount - _modeStart,
            dt = Time.unscaledDeltaTime * 1000.0,
            age = engine?.ResultAge ?? 0,
            debug = debug,
            overlay = overlay,
            frozen = engine?.Frozen ?? false,
            cpuMain = frameTiming && _timing[0].cpuMainThreadFrameTime > 0 ? _timing[0].cpuMainThreadFrameTime : double.NaN,
            cpuRender = frameTiming && _timing[0].cpuRenderThreadFrameTime > 0 ? _timing[0].cpuRenderThreadFrameTime : double.NaN,
            gpuFrame = frameTiming && _timing[0].gpuFrameTime > 0 ? _timing[0].gpuFrameTime : double.NaN,
            draws = _draws.Valid && _draws.Count > 0 ? _draws.LastValue : -1,
            batches = _batches.Valid && _batches.Count > 0 ? _batches.LastValue : -1,
            prep = engine?.PrepareMs ?? 0,
            consume = engine?.ConsumeMs ?? 0,
            callback = engine?.CallbackMs ?? 0,
            hiz = engine?.HiZMs ?? double.NaN,
            query = engine?.QueryMs ?? double.NaN,
            trees = engine?.SuppressedCount(1) ?? 0,
            meshes = engine?.SuppressedCount(0) ?? 0,
            panes = engine?.SuppressedCount(2) ?? 0,
            accepted = engine?.Accepted ?? 0,
            rejected = engine?.Rejected ?? 0,
            busy = engine?.BusyDrops ?? 0,
            errors = engine?.ReadbackErrors ?? 0,
            decode = engine?.DecodeMs ?? 0,
            apply = engine?.ApplyMs ?? 0,
            applyOperations = engine?.ApplyOperations ?? 0,
            writes = engine?.StateWrites ?? 0,
            gameplayCallbacks = engine?.GameplayCallbacks ?? 0,
            otherCallbacks = engine?.OtherCallbacks ?? 0,
            otherRestorations = engine?.OtherRestorations ?? 0,
            otherRestoredRenderers = engine?.OtherRestoredRenderers ?? 0,
            lastOtherRestore = engine?.OtherRestoreMs ?? 0
        };
        value.newHides = engine?.LastNewHides ?? 0;
        value.newRestores = engine?.LastNewRestores ?? 0;
        value.hideTransitions = engine?.HideTransitions ?? 0;
        value.restoreTransitions = engine?.RestoreTransitions ?? 0;
        value.changedRenderers = engine?.ChangedRenderers ?? 0;
        value.decodedWords = engine?.DecodedWords ?? 0;
        value.externalRetries = engine?.ExternalRetries ?? 0;
        value.pendingAdmissions = engine?.PendingAdmissions ?? 0;
        value.nativeJitterCycle = engine?.NativeJitterCycleFrames ?? 0;
        value.effectiveConfirmation = engine?.EffectiveConfirmationQueries ?? 0;
        value.flipY = _settings.FlipDepthY.Value;
        value.pendingHides = engine?.PendingHides ?? 0;
        value.disabledChecks = engine?.ExternalDisabledChecks ?? 0;
        value.dynamicRenderers = engine?.DynamicCount ?? 0;
        value.coverageMs = engine?.CoverageMs ?? 0;
        value.coverageInvalidations = engine?.CoverageInvalidations ?? 0;
        value.coverageRestorations = engine?.CoverageRestorations ?? 0;
        value.capacityDrops = engine?.DynamicCapacityDrops ?? 0;
        value.coverageAuditChecks = engine?.CoverageAuditChecks ?? 0;
        value.detailPolicy = engine?.ActiveDetailPolicy ?? 0;
        var display = engine?.DetailDisplayPixels ?? Vector2.zero;
        value.detailDisplayWidth = (int)display.x;
        value.detailDisplayHeight = (int)display.y;
        value.detailDistance = _settings.DetailDistance.Value;
        value.detailDiameter = _settings.DetailDiameter.Value;
        value.detailVisibleArea = _settings.DetailVisibleArea.Value;
        value.rejection = engine?.Rejection ?? "none";
        value.sourceTranslation = engine?.SourceTranslation ?? 0;
        value.sourceRotation = engine?.SourceRotation ?? 0;
        value.sourceProjectionDelta = engine?.SourceProjectionDelta ?? 0;
        value.classificationResets = engine?.ClassificationResets ?? 0;
        value.incrementalPoseResults = engine?.IncrementalPoseResults ?? 0;
        value.staleExpiryRestores = engine?.StaleExpiryRestores ?? 0;
        value.confirmationVisits = engine?.ConfirmationVisits ?? 0;
        value.startupSuppressed = engine?.StartupSuppressed ?? 0;
        value.decodeSetup = engine?.DecodeSetupMs ?? 0;
        value.packedScan = engine?.PackedScanMs ?? 0;
        value.classification = engine?.ClassificationMs ?? 0;
        value.confirmation = engine?.ConfirmationMs ?? 0;
        value.diagnosticDecode = engine?.DiagnosticDecodeMs ?? 0;
        value.restore = engine?.RestoreMs ?? 0;
        value.hideApply = engine?.HideApplyMs ?? 0;
        value.actionableRenderers = engine?.ActionableRenderers ?? 0;
        value.scannedWords = engine?.ScannedWords ?? 0;
        value.scanPath = engine?.ScanPath ?? -1;
        value.scanForcedWords = engine?.ScanForcedWords ?? 0;
        value.querySubmitted = engine?.SubmittedThisFrame ?? false;
        value.gpuMaskQueries = engine?.GpuMaskQueries ?? 0;
        value.scanRepairWords = engine?.ScanRepairWords ?? 0;
        value.tinyHoleHeldVisible = engine?.TinyHoleHeldVisible ?? 0;
        value.tinyHoleViewResets = engine?.TinyHoleViewResets ?? 0;
        _shadows.Sample(_count);
        _render.Sample(_count);
        value.armLabel = _matched?.Label ?? "";
        value.armWarmup = _matched?.Warmup(now) ?? false;
        value.mainThreadKcycles = mainThreadKcycles;
        value.renderThreadKcycles = renderThreadKcycles;
        value.jobWorkerKcycles = jobWorkerKcycles;
        value.processKcycles = processKcycles;
        value.uiOpen = _captureClock.UiOpen;
        value.behindHidden = engine?.BehindHiddenCount ?? 0;
        value.behindQueued = engine?.BehindQueuedTotal ?? 0;
        value.behindApplied = engine?.BehindAppliedTotal ?? 0;
        value.behindRevealed = engine?.BehindRevealedTotal ?? 0;
        value.pcGateHidden = engine?.PcGateHidden ?? 0;
        value.metricRow = RuntimeMeasurement.Sample(Time.frameCount, (int)mode, engine);
        _rows[_count++] = value;
    }
    internal void AbortMatched(string reason)
    {
        if (_matched != null)
            Stop(reason);
    }
    internal void Stop(string reason = "user stop")
    {
        if (!Active)
            return;
        Active = false;
        try
        {
            double now = Time.realtimeSinceStartupAsDouble;
            _cpu.Dispose();
            _draws.Dispose();
            _batches.Dispose();
            _shadows.Dispose();
            _render.Dispose();
            bool restore = _matched != null, complete = reason == "matched schedule complete" || (!restore && reason == "user stop");
            if (_matched?.Running == true)
                _controller.Diagnostic("Benchmark arm " + _matched.Label + " ended: " + reason + ".");
            _matched?.Close(now);
            var arms = _matched;
            _matched = null;
            if (restore)
                RequestBenchmarkMode(_originalHiZ);
            RuntimeMeasurement.Stop(_controller);
            string file = _outputFile;
            try
            {
                using (var writer = new StreamWriter(file + ".benchmark-meta.txt", true))
                    _cpu.WriteNotes(writer);
                if (arms != null)
                {
                    using (var writer = new StreamWriter(file + ".arms.csv"))
                    {
                        writer.WriteLine("label,completed,paused,startUtc,warmupEndUtc,endUtc");
                        foreach (var window in arms.Windows)
                            writer.WriteLine(string.Join(",", window.Label, window.Completed ? 1 : 0, window.Paused ? 1 : 0, ArmUtc(window.Start), ArmUtc(window.WarmupEnd), ArmUtc(window.End)));
                    }
                }
                using (var writer = new StreamWriter(file))
                {
                    for (int c = 0; c < Columns.Length; c++)
                        WriteColumnHeader(writer, this, c);
                    writer.WriteLine();
                    for (int i = 0; i < _count; i++)
                        WriteRow(writer, i);
                }
            }
            catch (Exception error)
            {
                _metrics = null;
                _progressText = "aborted: saving benchmark failed: " + error.Message + "; output " + file + " may be incomplete";
                _progressExpires = Time.realtimeSinceStartupAsDouble + 10;
                _notice.ReportProgress(_progressText, true);
                throw;
            }
            _metrics = null;
            _progressText = BenchmarkProgress.Finished(Time.realtimeSinceStartupAsDouble - _captureStarted, file, reason, complete);
            _progressExpires = Time.realtimeSinceStartupAsDouble + 10;
            _notice.ReportProgress(_progressText, true);
        }
        finally
        {
            ReleaseStorage();
        }
    }
    private static void WriteColumnHeader(TextWriter writer, Benchmark benchmark, int column)
    {
        var entry = Columns[column];
        if (entry.Group != null)
        {
            entry.Group(benchmark, writer, -1, default(Row), true);
            return;
        }
        if (column > 0)
            writer.Write(',');
        writer.Write(entry.Name);
    }
    private void WriteRow(TextWriter writer, int index)
    {
        ref readonly Row row = ref _rows[index];
        for (int c = 0; c < Columns.Length; c++)
        {
            var entry = Columns[c];
            if (entry.Group != null)
            {
                entry.Group(this, writer, index, in row, false);
                continue;
            }
            if (c > 0)
                writer.Write(',');
            entry.Cell(writer, in row);
        }
        writer.WriteLine();
    }
    // The columns a matched run appends after the recorder blocks, with their leading delimiter.
    internal static void WriteTailHeader(TextWriter writer)
    {
        for (int c = TailStart; c < Columns.Length; c++)
            WriteColumnHeader(writer, null, c);
    }
    private void UpdateProgress(double now, bool force)
    {
        string phase = !_captureClock.Ready ? (_captureClock.CountdownSeconds > 0 ? "countdown" : "menu")
            : _captureClock.Paused ? "paused"
            : _matched == null ? "plain"
            : !_matched.Running ? "waiting"
            : _matched.Warmup(now) ? "warmup" : "arm";
        bool changed = force || phase != _progressPhase;
        if (!changed && now < _nextProgress)
            return;
        string text;
        if (!_captureClock.Ready)
            text = _captureClock.CountdownSeconds > 0 ? BenchmarkProgress.Countdown(_captureClock.CountdownSeconds) : "Close ConfigurationManager to start benchmark";
        else if (_captureClock.Paused)
            text = "Benchmark paused: ConfigurationManager open" + (_matched == null ? "" : "; arm " + _matched.Label);
        else if (_matched == null)
            text = BenchmarkProgress.Plain(_captureClock.Elapsed(now), _count);
        else if (!_matched.Running)
            text = BenchmarkProgress.Waiting(_matched.Label);
        else
            text = BenchmarkProgress.Matched(_matched.Label, _matched.Ordinal, _matched.Count, _matched.Elapsed(now), _matched.ArmSeconds, _matched.WarmupSeconds);
        _notice.ReportProgress(text, false);
        // Phase notifications are immediate; the IMGUI string refresh stays at most once a second.
        if (now >= _nextProgress)
        {
            _progressText = text;
            _nextProgress = now + 1;
        }
        _progressPhase = phase;
    }
    internal void DrawProgress()
    {
        if (Event.current.type != EventType.Repaint || _progressText.Length == 0 || (!Active && Time.realtimeSinceStartupAsDouble >= _progressExpires))
            return;
        if (_progressStyle == null)
            _progressStyle = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter, fontSize = 16, wordWrap = true };
        float width = Math.Min(900, Screen.width - 24);
        int depth = GUI.depth;
        GUI.depth = -10000;
        try
        {
            GUI.Box(new Rect((Screen.width - width) * .5f, 12, width, 52), _progressText, _progressStyle);
        }
        finally
        {
            GUI.depth = depth;
        }
    }
    private string ArmUtc(double time) => double.IsNaN(time) ? "" : _anchorUtc.AddSeconds(time - _anchorRealtime).ToString("O", CultureInfo.InvariantCulture);
}
