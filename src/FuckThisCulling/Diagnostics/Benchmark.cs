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

/// <summary>
/// The frame CSV benchmark: fixed recording storage (72000 rows) that samples one row per frame, optionally driven by a matched A/D arm schedule.
/// Counters, frame timing capture and disk output are completely inactive unless the user starts frame CSV capture in Controls.
/// </summary>
/// <remarks>
/// Row storage and the recorders exist only from Start to the end of Stop. Output goes to the captures folder: the frame CSV (header and rows from one ordered
/// column table), the <c>.metrics.csv</c> capture, <c>.benchmark-meta.txt</c>, shadow recorder data and, for matched runs, <c>.arms.csv</c>. Unavailable probes read -1 or NaN.
/// Mode and the persisted checkbox are written only by the controller; a matched run asks it for A or D and restores the original request when it ends. Main-thread only.
/// </remarks>
internal sealed class Benchmark
{
    private const int Capacity = 72000;

    #region Row storage

    /// <summary>One sampled frame. Each field feeds the ordered <c>Columns</c> table, whose names are the persisted CSV headers.</summary>
    private struct Row
    {
        /// <summary>Frame number, metric mode, frames spent in the current mode, readback age in frames, and the suppressed tree, mesh and pane counts.</summary>
        internal int frame, mode, modeAge, age, trees, meshes, panes;
        /// <summary>Debug-visible toggle, overlay shown, and engine frozen.</summary>
        internal bool debug, overlay, frozen;
        /// <summary>Milliseconds: unscaled frame time; Unity frame-timing CPU main, CPU render and GPU time (NaN when unavailable); engine prepare, consume, callback, Hi-Z and query time (Hi-Z and query NaN without an engine or timing).</summary>
        internal double dt, cpuMain, cpuRender, gpuFrame, prep, consume, callback, hiz, query;
        /// <summary>Draw calls and batches from profiler recorders (-1 when unavailable), then engine counters: accepted and rejected packets, busy drops, readback errors, native state writes, gameplay and other-camera callbacks, other-camera restorations and the renderers they restored.</summary>
        internal long draws, batches, accepted, rejected, busy, errors, writes, gameplayCallbacks, otherCallbacks, otherRestorations, otherRestoredRenderers;
        /// <summary>Milliseconds of the latest decode, apply and other-camera restore.</summary>
        internal double decode, apply, lastOtherRestore;
        /// <summary>Operations of the latest apply.</summary>
        internal int applyOperations;
        /// <summary>Hides and restores of the latest consume.</summary>
        internal int newHides, newRestores;
        /// <summary>Cumulative hide and restore transitions.</summary>
        internal long hideTransitions, restoreTransitions;
        /// <summary>Engine counters: changed renderers, decoded words, external retries and pending confirmation admissions.</summary>
        internal int changedRenderers, decodedWords, externalRetries, pendingAdmissions;
        /// <summary>Native jitter cycle length in frames and the effective confirmation query count.</summary>
        internal int nativeJitterCycle, effectiveConfirmation;
        /// <summary>The depth Y-flip setting.</summary>
        internal bool flipY;
        /// <summary>Engine counters: pending hides, external-disabled checks, dynamic renderers and coverage audit checks.</summary>
        internal int pendingHides, disabledChecks, dynamicRenderers, coverageAuditChecks;
        /// <summary>Coverage safety time in milliseconds.</summary>
        internal double coverageMs;
        /// <summary>Cumulative coverage invalidations and restorations, and dynamic capacity drops.</summary>
        internal long coverageInvalidations, coverageRestorations, capacityDrops;
        /// <summary>Active distant-detail policy and the detail display size in pixels.</summary>
        internal int detailPolicy, detailDisplayWidth, detailDisplayHeight;
        /// <summary>The distant-detail minimum distance, maximum diameter and maximum visible area settings. Held as double so the CSV keeps the widened-float text it has always had.</summary>
        internal double detailDistance, detailDiameter, detailVisibleArea;
        /// <summary>Rejection reason of the latest result; <c>none</c> without an engine.</summary>
        internal string rejection;
        /// <summary>Pose change between the query source and the consumed pose: translation in metres, rotation in degrees and the projection delta.</summary>
        internal double sourceTranslation, sourceRotation, sourceProjectionDelta;
        /// <summary>Cumulative classification resets.</summary>
        internal long classificationResets;
        /// <summary>Cumulative incremental-pose results and stale-expiry restores.</summary>
        internal long incrementalPoseResults, staleExpiryRestores;
        /// <summary>Confirmation visits and startup-suppressed renderers.</summary>
        internal int confirmationVisits, startupSuppressed;
        /// <summary>Milliseconds of the decode phases: setup, packed scan, classification, confirmation, diagnostic decode, restore and hide apply.</summary>
        internal double decodeSetup, packedScan, classification, confirmation, diagnosticDecode, restore, hideApply;
        /// <summary>Actionable renderers, scanned words, scan repair words and tiny-hole held-visible renderers.</summary>
        internal int actionableRenderers, scannedWords, scanRepairWords, tinyHoleHeldVisible;
        /// <summary>Cumulative tiny-hole view resets.</summary>
        internal long tinyHoleViewResets;
        /// <summary>Scan path of the latest decode (-1 without an engine) and its forced words.</summary>
        internal int scanPath, scanForcedWords;
        /// <summary>Cumulative queries served by the GPU change mask.</summary>
        internal long gpuMaskQueries;
        /// <summary>Whether a query was submitted this frame.</summary>
        internal bool querySubmitted;
        /// <summary>Row of this frame in the <see cref="RuntimeMetrics"/> capture, selecting its metrics block.</summary>
        internal int metricRow;
        /// <summary>Matched arm label; empty outside matched runs.</summary>
        internal string armLabel;
        /// <summary>Whether the matched arm is still in its warm-up.</summary>
        internal bool armWarmup;
        /// <summary>CPU busy kilocycles of the main thread, render thread, job workers and the process since the previous sample; see <see cref="ThreadCpuRecorders"/>.</summary>
        internal long mainThreadKcycles, renderThreadKcycles, jobWorkerKcycles, processKcycles;
        /// <summary>Whether the configuration menu is open or closed within the last two seconds.</summary>
        internal bool uiOpen;
        /// <summary>Off-screen behind hides currently held and renderers hidden by the PC gate.</summary>
        internal int behindHidden, pcGateHidden;
        /// <summary>Cumulative off-screen behind hide queued, applied and revealed counts.</summary>
        internal long behindQueued, behindApplied, behindRevealed;
    }

    #endregion

    #region CSV columns

    // The CSV header and every row are generated from Columns, one ordered table, so they cannot drift apart.
    // Cells never write a leading delimiter; a group (recorder or metrics block) writes its own leading delimiters.
    /// <summary>Writes one cell of a row, without a leading delimiter.</summary>
    private delegate void CellWriter(TextWriter writer, in Row row);
    /// <summary>Writes a block of columns: the block's header names when <c>header</c>, otherwise its values for row <c>index</c>. The block writes its own leading delimiters.</summary>
    private delegate void GroupWriter(Benchmark benchmark, TextWriter writer, int index, in Row row, bool header);
    /// <summary>Reads an int column value from a row.</summary>
    private delegate int IntOf(in Row row);
    /// <summary>Reads a long column value from a row.</summary>
    private delegate long LongOf(in Row row);
    /// <summary>Reads a double column value from a row.</summary>
    private delegate double DoubleOf(in Row row);
    /// <summary>Reads a flag column value from a row.</summary>
    private delegate bool BoolOf(in Row row);
    /// <summary>Reads a text column value from a row.</summary>
    private delegate string TextOf(in Row row);
    /// <summary>One entry of the column table: a named cell, or a group of columns written by a <see cref="GroupWriter"/>.</summary>
    private readonly struct Column
    {
        /// <summary>Column name, the persisted CSV header; null for a group.</summary>
        internal readonly string Name;
        /// <summary>Cell writer; null for a group.</summary>
        internal readonly CellWriter Cell;
        /// <summary>Group writer; null for a single-cell column.</summary>
        internal readonly GroupWriter Group;
        /// <summary>Builds a single-cell column or, with a null name and cell, a group.</summary>
        internal Column(string name, CellWriter cell, GroupWriter group)
        {
            Name = name;
            Cell = cell;
            Group = group;
        }
    }
    private static Column Int(string name, IntOf get) => new(name, (writer, in row) => writer.Write(get(in row).ToString(CultureInfo.InvariantCulture)), null);
    private static Column Long(string name, LongOf get) => new(name, (writer, in row) => writer.Write(get(in row).ToString(CultureInfo.InvariantCulture)), null);
    private static Column Dbl(string name, DoubleOf get) => new(name, (writer, in row) => writer.Write(R(get(in row))), null);
    private static Column Flag(string name, BoolOf get) => new(name, (writer, in row) => writer.Write(get(in row) ? '1' : '0'), null);
    private static Column Text(string name, TextOf get) => new(name, (writer, in row) => writer.Write(get(in row)), null);
    private static Column Block(GroupWriter write) => new(null, null, write);
    private static readonly Column[] Columns = BuildColumns();
    // Everything from armLabel on: the part a matched run appends after the recorder blocks.
    private static readonly int TailStart = Array.FindIndex(Columns, column => column.Name == "armLabel");
    private static Column[] BuildColumns() =>
    [
        Int("frame",(in r)=>r.frame),
        Text("mode",(in r)=>((TestMode)r.mode).ToString()),
        Int("modeAgeFrames",(in r)=>r.modeAge),
        Dbl("frameMs",(in r)=>r.dt),
        Dbl("cpuMainMs",(in r)=>r.cpuMain),
        Dbl("cpuRenderMs",(in r)=>r.cpuRender),
        Dbl("gpuFrameMs",(in r)=>r.gpuFrame),
        Long("drawCalls",(in r)=>r.draws),
        Long("batches",(in r)=>r.batches),
        Dbl("prepMs",(in r)=>r.prep),
        Dbl("consumeMs",(in r)=>r.consume),
        Dbl("callbackMs",(in r)=>r.callback),
        Dbl("hizMs",(in r)=>r.hiz),
        Dbl("queryMs",(in r)=>r.query),
        Int("readbackAge",(in r)=>r.age),
        Int("treesSuppressed",(in r)=>r.trees),
        Int("meshesSuppressed",(in r)=>r.meshes),
        Int("panesSuppressed",(in r)=>r.panes),
        Long("accepted",(in r)=>r.accepted),
        Long("rejected",(in r)=>r.rejected),
        Long("busyDrops",(in r)=>r.busy),
        Long("readbackErrors",(in r)=>r.errors),
        Flag("debugVisible",(in r)=>r.debug),
        Flag("overlay",(in r)=>r.overlay),
        Dbl("decodeMs",(in r)=>r.decode),
        Dbl("applyMs",(in r)=>r.apply),
        Int("applyOperations",(in r)=>r.applyOperations),
        Long("stateWrites",(in r)=>r.writes),
        Long("gameplayCallbacks",(in r)=>r.gameplayCallbacks),
        Long("otherCallbacks",(in r)=>r.otherCallbacks),
        Long("otherRestorations",(in r)=>r.otherRestorations),
        Long("otherRestoredRenderers",(in r)=>r.otherRestoredRenderers),
        Dbl("lastOtherRestoreMs",(in r)=>r.lastOtherRestore),
        Flag("frozen",(in r)=>r.frozen),
        Int("newHides",(in r)=>r.newHides),
        Int("newRestores",(in r)=>r.newRestores),
        Long("hideTransitions",(in r)=>r.hideTransitions),
        Long("restoreTransitions",(in r)=>r.restoreTransitions),
        Int("changedRenderers",(in r)=>r.changedRenderers),
        Int("decodedWords",(in r)=>r.decodedWords),
        Int("externalRetries",(in r)=>r.externalRetries),
        Int("pendingAdmissions",(in r)=>r.pendingAdmissions),
        Int("nativeJitterCycle",(in r)=>r.nativeJitterCycle),
        Int("effectiveConfirmation",(in r)=>r.effectiveConfirmation),
        Flag("depthFlipY",(in r)=>r.flipY),
        Int("pendingHides",(in r)=>r.pendingHides),
        Int("externalDisabledChecks",(in r)=>r.disabledChecks),
        Int("dynamicRenderers",(in r)=>r.dynamicRenderers),
        Dbl("coverageSafetyMs",(in r)=>r.coverageMs),
        Long("coverageInvalidations",(in r)=>r.coverageInvalidations),
        Long("dynamicCapacityDrops",(in r)=>r.capacityDrops),
        Long("coverageRestorations",(in r)=>r.coverageRestorations),
        Int("coverageAuditChecks",(in r)=>r.coverageAuditChecks),
        Int("distantDetailPolicy",(in r)=>r.detailPolicy),
        Dbl("distantDetailMinDistance",(in r)=>r.detailDistance),
        Dbl("distantDetailMaxDiameterPixels",(in r)=>r.detailDiameter),
        Dbl("distantDetailMaxVisibleAreaPixels",(in r)=>r.detailVisibleArea),
        Int("detailDisplayWidth",(in r)=>r.detailDisplayWidth),
        Int("detailDisplayHeight",(in r)=>r.detailDisplayHeight),
        Text("rejectionReason",(in r)=>r.rejection),
        Dbl("sourceTranslationMetres",(in r)=>r.sourceTranslation),
        Dbl("sourceRotationDegrees",(in r)=>r.sourceRotation),
        Dbl("sourceProjectionDelta",(in r)=>r.sourceProjectionDelta),
        Long("classificationResets",(in r)=>r.classificationResets),
        Long("incrementalPoseResults",(in r)=>r.incrementalPoseResults),
        Long("staleExpiryRestores",(in r)=>r.staleExpiryRestores),
        Int("confirmationVisits",(in r)=>r.confirmationVisits),
        Int("startupSuppressed",(in r)=>r.startupSuppressed),
        Dbl("decodeSetupMs",(in r)=>r.decodeSetup),
        Dbl("packedScanMs",(in r)=>r.packedScan),
        Dbl("classificationMs",(in r)=>r.classification),
        Dbl("confirmationMs",(in r)=>r.confirmation),
        Dbl("diagnosticDecodeMs",(in r)=>r.diagnosticDecode),
        Dbl("restoreMs",(in r)=>r.restore),
        Dbl("hideApplyMs",(in r)=>r.hideApply),
        Int("actionableRenderers",(in r)=>r.actionableRenderers),
        Int("scannedWords",(in r)=>r.scannedWords),
        Int("scanPath",(in r)=>r.scanPath),
        Int("scanForcedWords",(in r)=>r.scanForcedWords),
        Long("gpuMaskQueries",(in r)=>r.gpuMaskQueries),
        Flag("querySubmitted",(in r)=>r.querySubmitted),
        Int("scanRepairWords",(in r)=>r.scanRepairWords),
        Int("tinyHoleHeldVisible",(in r)=>r.tinyHoleHeldVisible),
        Long("tinyHoleViewResets",(in r)=>r.tinyHoleViewResets),
        Block((b, w, i, in r, header) =>
        {
            w.Write(',');
            w.Write(header ? RuntimeMetrics.CsvHeader : b._metrics.CsvRow(r.metricRow));
        }),
        Block((b, w, i, in r, header) =>
        {
            if (header)
                b._shadows.WriteHeader(w);
            else
                b._shadows.WriteRow(w, i);
        }),
        Block((b, w, i, in r, header) =>
        {
            if (header)
                b._render.WriteHeader(w);
            else
                b._render.WriteRow(w, i);
        }),
        Text("armLabel",(in r)=>r.armLabel),
        Flag("armWarmup",(in r)=>r.armWarmup),
        Block((b, w, i, in r, header) =>
        {
            if (header)
                ThreadCpuRecorders.WriteHeader(w);
            else
                ThreadCpuRecorders.WriteRow(w, r.mainThreadKcycles, r.renderThreadKcycles, r.jobWorkerKcycles, r.processKcycles);
        }),
        Flag("uiOpen",(in r)=>r.uiOpen),
        Int("behindHidden",(in r)=>r.behindHidden),
        Long("behindQueued",(in r)=>r.behindQueued),
        Long("behindApplied",(in r)=>r.behindApplied),
        Long("behindRevealed",(in r)=>r.behindRevealed),
        Int("pcGateHidden",(in r)=>r.pcGateHidden)
    ];

    #endregion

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

    #region State and construction

    /// <summary>True while a matched A/D schedule is attached; cleared when the capture ends.</summary>
    internal bool MatchedActive => _matched != null;
    /// <summary>True from a successful start until <see cref="Stop"/>.</summary>
    internal bool Active { get; private set; }
    /// <summary>Builds the benchmark; it stays inert until a capture is started.</summary>
    /// <param name="controller">The only writer of the mode and the persisted checkbox; also the source of raid state and the measurement camera.</param>
    /// <param name="settings">Plugin settings read for matched-run timing and the detail policy columns.</param>
    /// <param name="notice">Receives the progress text.</param>
    /// <param name="configurationMenuOpen">Reports whether the configuration menu is open; a capture pauses while it is.</param>
    internal Benchmark(HiZController controller, PluginSettings settings, StatusNotice notice, Func<bool> configurationMenuOpen)
    {
        _controller = controller;
        _settings = settings;
        _notice = notice;
        _configurationMenuOpen = configurationMenuOpen;
    }

    #endregion

    #region Capture start

    // Mode and the persisted checkbox are written only by the controller; the benchmark asks for A or D through it.
    private void RequestBenchmarkMode(bool enabled) => _controller.RequestMode(enabled ? TestMode.D : TestMode.A);
    /// <summary>Starts a plain frame CSV capture, or stops the active one. A failed start propagates.</summary>
    internal void Toggle()
    {
        if (Active)
        {
            Stop("user stop");
            return;
        }
        Start();
    }
    /// <summary>
    /// Starts a matched A/D benchmark, or stops the active one. Refuses, with a report, while a plain capture runs or the raid is not started and live.
    /// A failed start stops the capture or, when none began, restores the original Hi-Z request, and rethrows.
    /// </summary>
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
            {
                Stop("start failed");
            }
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

    #endregion

    #region Matched arms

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

    #endregion

    #region Metadata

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
            writer.WriteLine("config_sha256=" + CullingCensus.CensusConfigSha256(_settings, censusCamera));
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
            writer.WriteLine("config_policy=" + CullingCensus.CensusPolicy(_settings, censusCamera));
        }
    }

    #endregion

    #region Sampling

    /// <summary>
    /// Records one frame row from the LateUpdate sampler; does nothing while inactive. Advances the capture clock and a matched schedule first: frames before the countdown ends,
    /// while paused, and transition or preparation frames outside a running arm are not recorded. Stops the capture when the raid ended in a matched run or storage is full.
    /// </summary>
    /// <param name="mode">Metric mode of the frame.</param>
    /// <param name="engine">The engine, or null in vanilla mode; its columns then read their unavailable values.</param>
    /// <param name="debug">Whether the debug-visible toggle is on.</param>
    /// <param name="overlay">Whether the overlay is shown.</param>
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
            lastOtherRestore = engine?.OtherRestoreMs ?? 0,
            newHides = engine?.LastNewHides ?? 0,
            newRestores = engine?.LastNewRestores ?? 0,
            hideTransitions = engine?.HideTransitions ?? 0,
            restoreTransitions = engine?.RestoreTransitions ?? 0,
            changedRenderers = engine?.ChangedRenderers ?? 0,
            decodedWords = engine?.DecodedWords ?? 0,
            externalRetries = engine?.ExternalRetries ?? 0,
            pendingAdmissions = engine?.PendingAdmissions ?? 0,
            nativeJitterCycle = engine?.NativeJitterCycleFrames ?? 0,
            effectiveConfirmation = engine?.EffectiveConfirmationQueries ?? 0,
            flipY = _settings.FlipDepthY.Value,
            pendingHides = engine?.PendingHides ?? 0,
            disabledChecks = engine?.ExternalDisabledChecks ?? 0,
            dynamicRenderers = engine?.DynamicCount ?? 0,
            coverageMs = engine?.CoverageMs ?? 0,
            coverageInvalidations = engine?.CoverageInvalidations ?? 0,
            coverageRestorations = engine?.CoverageRestorations ?? 0,
            capacityDrops = engine?.DynamicCapacityDrops ?? 0,
            coverageAuditChecks = engine?.CoverageAuditChecks ?? 0,
            detailPolicy = engine?.ActiveDetailPolicy ?? 0
        };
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

    #endregion

    #region Capture stop

    /// <summary>Stops the capture with <paramref name="reason"/> when a matched run is attached; does nothing otherwise.</summary>
    /// <param name="reason">Abort reason shown in the final notice.</param>
    internal void AbortMatched(string reason)
    {
        if (_matched != null)
            Stop(reason);
    }
    /// <summary>
    /// Ends the capture: disposes the recorders, closes the open arm window, restores the original Hi-Z request after a matched run, stops the metrics capture and writes the thread
    /// notes, the arms sidecar and the frame CSV. A completed matched schedule or a user stop of a plain capture reports as done, anything else as aborted. A failed save is reported and rethrown;
    /// storage is released in every case.
    /// </summary>
    /// <param name="reason">Why the capture ended; shown in the final notice.</param>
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

    #endregion

    #region CSV output

    private static void WriteColumnHeader(TextWriter writer, Benchmark benchmark, int column)
    {
        var entry = Columns[column];
        if (entry.Group != null)
        {
            entry.Group(benchmark, writer, -1, default, true);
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
    /// <summary>Writes the column names a matched run appends after the recorder blocks (from the arm label on), each with its leading delimiter.</summary>
    /// <param name="writer">The CSV writer.</param>
    internal static void WriteTailHeader(TextWriter writer)
    {
        for (int c = TailStart; c < Columns.Length; c++)
            WriteColumnHeader(writer, null, c);
    }

    #endregion

    #region Progress notice and timestamps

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
    /// <summary>Draws the progress notice during repaint while a capture is active and for ten seconds after it ends.</summary>
    internal void DrawProgress()
    {
        if (Event.current.type != EventType.Repaint || _progressText.Length == 0 || (!Active && Time.realtimeSinceStartupAsDouble >= _progressExpires))
            return;
        _progressStyle ??= new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter, fontSize = 16, wordWrap = true };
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

    #endregion
}
