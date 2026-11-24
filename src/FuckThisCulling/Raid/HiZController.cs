using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.Engine;
using FuckThisCulling.PerfectCulling;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FuckThisCulling;

/// <summary>
/// Owns the A/D mode, the preparation driver, activation/handoff and the teardown chain. It is the only writer of <see cref="Mode"/> and of
/// <c>Settings.EnableHiZCulling.Value</c>.
/// </summary>
/// <remarks>
/// Interface members are public only because <see cref="IEngineHost"/> requires it; the class is internal.
/// <see cref="Tick"/> runs once per Update on Unity's main thread and a defect in it ends in <see cref="Fail"/>. Every exit, failure and cancellation path returns through
/// <see cref="Reset"/> to vanilla Perfect Culling and restores the gate's exact native state; only failures clear the saved Enable checkbox.
/// </remarks>
internal sealed class HiZController : IEngineHost
{
    private readonly StatusNotice _notice;
    private readonly BundleAssets _assets;
    private readonly StartupTimeline _timeline;
    private readonly JitAddressResolution _jit;
    private readonly Func<Benchmark> _benchmark;
    private readonly PcGeometryGate _gate = new();
    // Handles of loaded map scenes, recorded at sceneLoaded so the unload of one off /Locations/ is still recognised.
    private readonly HashSet<int> _mapSceneHandles = new();
    private VisibilityEngine _engine;
    private StartupPreparation _preparation;
    private bool _preparationReported;
    private GameWorld _engineWorld;
    private GameWorld _world;
    private Camera _camera;
    private bool _previousDebug;
    private bool _coveragePolicyChanged;

    /// <summary>
    /// Creates the controller. The coverage-policy settings (loot, movables, windows, panes and the distant-detail policy and limits) flag a preparation rebuild
    /// that the next <see cref="Tick"/> applies.
    /// </summary>
    /// <param name="settings">The bound settings.</param>
    /// <param name="notice">The on-screen notice sink.</param>
    /// <param name="assets">The compute bundle, unloaded when preparation is cancelled without an engine.</param>
    /// <param name="timeline">The startup timestamps and log lines.</param>
    /// <param name="jit">The JIT address resolution, invalidated on world and scene changes.</param>
    /// <param name="benchmark">Resolves the benchmark, which is told to abort its matched run on every <see cref="Reset"/>.</param>
    internal HiZController(PluginSettings settings, StatusNotice notice, BundleAssets assets, StartupTimeline timeline, JitAddressResolution jit, Func<Benchmark> benchmark)
    {
        Settings = settings;
        _notice = notice;
        _assets = assets;
        _timeline = timeline;
        _jit = jit;
        _benchmark = benchmark;
        Raid = new RaidState(() => _world);
        foreach (var setting in new[] { Settings.CullLoot, Settings.CullMovables, Settings.CullWindows, Settings.IncludePanes })
            setting.SettingChanged += (_, __) => _coveragePolicyChanged = true;
        Settings.DetailPolicy.SettingChanged += (_, __) => _coveragePolicyChanged = true;
        foreach (var setting in new[] { Settings.DetailDistance, Settings.DetailDiameter, Settings.DetailVisibleArea, Settings.HeldGlimpseArea })
            setting.SettingChanged += (_, __) => _coveragePolicyChanged = true;
    }

    #region Raid and engine state

    /// <summary>The bound settings.</summary>
    internal PluginSettings Settings { get; }

    /// <inheritdoc/>
    /// <remarks>Written only by <see cref="SetMode"/>, the handoff commit and the return-to-vanilla path; A while no engine is active.</remarks>
    public TestMode Mode { get; private set; }

    /// <inheritdoc/>
    /// <remarks>The <c>KeepAllResearchGeometryVisible</c> debug setting, which resets to false on every plugin start.</remarks>
    public bool DebugVisible => Settings.KeepAllResearchGeometryVisible.Value;

    /// <summary>The active Hi-Z engine; null in A and while a preparation is still pending.</summary>
    internal VisibilityEngine Engine => _engine;

    /// <summary>The Perfect Culling gate; created with the controller and shared by the preparation and the engine.</summary>
    internal PcGeometryGate Gate => _gate;

    /// <summary>Reads of EFT's raid singletons; its tracked world is <see cref="World"/>.</summary>
    internal RaidState Raid { get; }

    /// <summary>The world the controller tracks; changes in <see cref="Tick"/> trigger a reset.</summary>
    internal GameWorld World => _world;

    /// <summary>
    /// The gameplay camera tracked for measurement. Boundary and Sample APIs must run on Unity's main thread; callback counter methods alone are atomic.
    /// </summary>
    internal Camera MeasurementCamera => _camera;

    /// <summary>The anti-aliasing policy text recorded with measurements; names the native jitter cycle when no engine exists.</summary>
    internal string MeasurementAaPolicy => _engine == null ? "engine unavailable; native cycle=" + JitterConfirmation.NativeCycleFrames() : _engine.MeasurementAaPolicy;

    /// <summary>True while a live raid has reached Started.</summary>
    internal bool RaidReady => Raid.RaidReady;

    /// <summary>True when the activation window is open and the gate's seed is ready (see <see cref="RaidState.ActivationReady"/>).</summary>
    internal bool ActivationReady => Raid.ActivationReady(_timeline.ActivationWindowStart, _gate);

    /// <inheritdoc/>
    /// <remarks>True while the engine's world is still the raid, the status is Running or Started and the gate's topology is valid. A dead local player keeps it live.</remarks>
    public bool EngineLive
    {
        get
        {
            return Raid.TryRunningRaid(out var current, out var status) && ReferenceEquals(current, _engineWorld) &&
                (status == GameStatus.Running || status == GameStatus.Started) && _gate.TopologyValid;
        }
    }

    #endregion

    #region Engine host sinks

    /// <summary>On-screen notice; the log echo is debug-only. Failures use <see cref="ReportFailure"/> so they stay in the default log.</summary>
    /// <param name="message">The notice text.</param>
    public void Report(string message) => _notice.Report(message);

    /// <summary>Failure notice, also written to the default log as a warning.</summary>
    /// <param name="message">The notice text.</param>
    public void ReportFailure(string message) => _notice.ReportFailure(message);

    /// <summary>Debug-gated, rate-limited log line.</summary>
    /// <param name="message">The line to log.</param>
    public void Diagnostic(string message) => Log.Debug(message);

    #endregion

    #region Benchmark driver

    /// <summary>
    /// True when the saved Enable checkbox requests Hi-Z. The matched driver changes the saved checkbox, leaving preparation,
    /// handoff and restoration on the exact same path as the normal toggle.
    /// </summary>
    internal bool BenchmarkRequestedHiZ => Settings.EnableHiZCulling.Value;

    /// <summary>Requests a mode by writing the saved Enable checkbox; the next <see cref="Tick"/> performs the switch through the normal path.</summary>
    /// <param name="mode">D enables Hi-Z, anything else disables it.</param>
    internal void RequestMode(TestMode mode)
    {
        Settings.EnableHiZCulling.Value = mode == TestMode.D;
    }

    /// <summary>
    /// True when the live state matches <paramref name="target"/>: A has no engine; D has a valid engine.
    /// </summary>
    /// <param name="target">The mode a benchmark arm is waiting for.</param>
    internal bool BenchmarkModeActive(TestMode target) =>
        Mode == target && (target == TestMode.A ? _engine == null : Mode == TestMode.D && _engine != null && !_engine.Invalid);

    #endregion

    #region State machine

    /// <summary>
    /// One Update's worth of state-machine work: raid/world transitions, topology and camera refresh, preparation, then the controls.
    /// Raid and world transitions, not absorbable topology mutations, own teardown. A defect propagates to the caller, which routes it to <see cref="Fail"/>.
    /// </summary>
    internal void Tick()
    {
        var current = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
        bool dead = current != null && current.MainPlayer?.HealthController?.IsAlive == false;
        if (_engine != null && !_gate.TopologyValid)
        {
            _timeline.LogStartupPhaseRestart("map bake topology", PcGeometryGate.TopologyMutationSource, "GateTopology, ShadowTopology", "active", 0);
            _engine.RestoreAll();
            TopologyRefresh.Steps(_gate, _engine);
        }
        // Raid/world transitions, not absorbable topology mutations, own teardown. Local death is not one: an active engine keeps running on the
        // same FPS camera through Fika spectating; only an unfinished preparation is dropped.
        bool ended = !Raid.TryRunningRaid(out _, out var raidStatus) || (raidStatus != GameStatus.Running && raidStatus != GameStatus.Started);
        if (current != _world || dead && _preparation != null || ended && (_engine != null || _gate.IsOff || _gate.HasCensusHandoffHistory))
        {
            _jit.Invalidate();
            Reset("World/raid ended; vanilla until the next raid", false);
            _gate.ClearCensusHandoffHistory();
            _world = current;
        }
        if (_engine != null && (!_engine.Invalid || _engine.CameraLayoutInvalid) && Raid.TryPreparationCamera(out var gameplay) && !_engine.PreparedCameraMatches(gameplay))
        {
            _timeline.LogStartupPhaseRestart(_engine.PreparedCameraObjectMatches(gameplay) ? "gameplay camera layout" : "gameplay camera replacement",
                CoverageLifecycle.Describe(gameplay), "GPU", "active", 0);
            DrainStartup(_engine.RefreshPreparedCameraSteps(gameplay));
            _camera = gameplay;
        }
        if (_engine != null && _engine.Invalid)
        {
            Log.Warning("Hi-Z invalidated: " + _engine.Rejection);
            Reset("Validation failure; Hi-Z culling disabled. See log.", true);
        }
        _timeline.ObserveStartup(current, Raid, _gate, _engine != null);
        _engine?.SyncDepthMapping();
        if (_engine?.TraceComplete == true)
            Report(_engine.ExportTrace());
        AdvancePreparation();
        // Config drawers run inside ConfigurationManager's layout traversal.
        // Keep persistence and mode teardown out of OnGUI.
        if (_previousDebug != DebugVisible)
            SetDebugVisible(DebugVisible);
        if (_coveragePolicyChanged)
        {
            _coveragePolicyChanged = false;
            // Hook-covered entries are intentionally not polled. Rebuild
            // their cached eligibility once after a family setting changes.
            if (Mode == TestMode.D)
                Reset("Hi-Z policy changed; preparing replacement with vanilla Perfect Culling", false);
            else if (_preparation != null)
                CancelPreparation("Hi-Z policy changed; preparing replacement");
        }
        // Countdown is an activation-only gate. Once committed, same-world
        // Running/Started liveness does not depend on the UI screen.
        if (!Settings.EnableHiZCulling.Value)
        {
            CancelPreparation("Hi-Z disabled");
            if (Mode != TestMode.A)
                SetMode(TestMode.A);
        }
        else if (Mode != TestMode.D && _preparation?.Complete == true && ActivationReady)
        {
            SetMode(TestMode.D);
        }
    }

    /// <summary>Update's catch: a defect in the state machine disables Hi-Z and restores vanilla.</summary>
    /// <param name="error">The exception that escaped the update.</param>
    internal void Fail(Exception error)
    {
        Log.Error(error);
        Reset("Failure: " + error.Message + "; Hi-Z culling disabled", true);
    }

    private void SetDebugVisible(bool value)
    {
        Settings.KeepAllResearchGeometryVisible.Value = value;
        if (_previousDebug == value)
            return;
        _previousDebug = value;
        _engine?.RestoreAll();
        Report(value ? "Visibility debug ON: queries active; research suppression bypassed" : "Visibility debug OFF: research suppression active");
    }

    #endregion

    #region Preparation and handoff

    private void LogStartupRestart(string reason)
    {
        _timeline.LogStartupRestart(reason, _preparation);
        _preparationReported = false;
    }

    private void CancelPreparation(string reason = "startup preparation cancelled")
    {
        var pending = _preparation;
        if (pending != null)
        {
            LogStartupRestart(reason);
            _timeline.ClearStartupAttempt();
        }
        _preparation = null;
        _preparationReported = false;
        try
        {
            pending?.Cancel();
        }
        finally
        {
            if (_engine == null)
                _engineWorld = null;
            if (_engine == null && _assets.Loaded)
                _assets.Unload();
        }
    }

    private static void DrainStartup(System.Collections.IEnumerator work)
    {
        try
        {
            while (work.MoveNext())
            {
            }
        }
        finally
        {
            (work as IDisposable)?.Dispose();
        }
    }

    private void FinishStartupHandoff()
    {
        var pending = _preparation;
        VisibilityEngine active;
        do
        {
            active = pending.AdvanceHandoff(double.PositiveInfinity);
        }
        while (active == null && !pending.Committed && !pending.Cancelled && pending.Phase != "WaitCamera");
        if (active == null)
            return;
        _engine = active;
        _preparation = null;
        _preparationReported = false;
        Mode = TestMode.D;
        _timeline.LogStartupStep("C", _timeline.HandoffElapsedMs(), pending.Timings.HandoffTotals);
        _timeline.LogStartupActive(pending);
        Log.Info($"Hi-Z activation: preparation={pending.Timings.TotalMs:F1} ms, candidates={pending.Timings.HandoffCandidateCount} [{pending.Timings.PhaseTotals}]; switch [{pending.Timings.HandoffTotals}] ms");
        Report("Hi-Z culling on; PC static geometry writers suppressed; PC dynamic grid kept live for bot/player culling; " + _gate.Status + _engine.DisabledLodStatus);
        LogConfigurationMenuState("Hi-Z culling on");
    }

    private void AdvancePreparation()
    {
        if (!Settings.EnableHiZCulling.Value)
        {
            if (_preparation != null)
            {
                CancelPreparation("Hi-Z disabled");
                _notice.Set("Hi-Z culling off; vanilla Perfect Culling");
            }
            return;
        }
        if (_engine != null)
            return;
        if (_preparation?.IsHandoff == true)
        {
            FinishStartupHandoff();
            return;
        }
        // Running starts before SpawnLoot; the preparation's loot phase waits
        // for the activated gameplay camera before scanning spawned owners.
        if (_world == null || !Singleton<AbstractGame>.Instantiated || _world.MainPlayer?.HealthController?.IsAlive == false)
            return;
        var game = Singleton<AbstractGame>.Instance;
        if (game == null)
            return;
        var status = game.Status;
        if (status is not GameStatus.Running and not GameStatus.Started)
        {
            CancelPreparation("raid status left Running/Started");
            return;
        }
        if (_preparation == null)
        {
            bool locations = false;
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                if (StartupPreparation.MapScene(SceneManager.GetSceneAt(i)))
                {
                    locations = true;
                    break;
                }
            }

            if (!locations)
                return;
            _timeline.ClearStartupAttempt();
            _timeline.BeginPreparation();
            _preparation = new StartupPreparation(this, Settings, Raid, _assets, _timeline, _gate);
            for (int i = 0; i < SceneManager.sceneCount; i++)
                _preparation.AddScene(SceneManager.GetSceneAt(i));
            Report("Hi-Z preparing: vanilla Perfect Culling remains active");
        }
        _preparation.ObserveMutations();
        if (_timeline.StepAComplete && _preparation.Phase == "WaitLoot" && (!Raid.LootPreparationReady || !Raid.TryPreparationCamera(out _)))
            return;
        var stepClock = System.Diagnostics.Stopwatch.StartNew();
        _preparation.Advance(double.PositiveInfinity);
        if (!_timeline.StepAComplete)
        {
            _timeline.MarkStepAComplete();
            _timeline.LogStartupStep("A", stepClock.Elapsed.TotalMilliseconds, _preparation.Timings.TakeStepPhaseTotals());
            return; // A and B are deliberately separate blocking Updates.
        }
        if (_preparation.Complete && !_preparationReported)
        {
            _preparationReported = true;
            _timeline.LogStartupStep("B", stepClock.Elapsed.TotalMilliseconds, _preparation.Timings.TakeStepPhaseTotals());
            _timeline.LogStartupPreparationComplete(_preparation);
        }
    }

    /// <summary>
    /// Immediate A/D switch; the <see cref="Tick"/> checkbox-vs-Mode section is the only production caller. Switching to D requires a complete preparation and an
    /// open activation window; a failed handoff returns to vanilla with the Enable checkbox cleared and rethrows.
    /// Full teardown on transitions keeps camera readbacks and PC state from crossing ownership generations.
    /// </summary>
    /// <param name="next">The mode to enter; D is ignored while the preparation is incomplete.</param>
    internal void SetMode(TestMode next)
    {
        // Never synchronously catch up a loading registry at the ownership switch.
        if (next == TestMode.D && (_preparation == null || !_preparation.Complete))
            return;
        _coveragePolicyChanged = false;
        Settings.EnableHiZCulling.Value = next == TestMode.D;
        // Full teardown on transitions deliberately keeps camera readbacks and PC state
        // from crossing ownership generations; cold registration is separately reported.
        _engine?.Dispose();
        _engine = null;
        _engineWorld = null;
        try
        {
            if (next == TestMode.A)
            {
                if (_preparation == null && _timeline.HasActive)
                {
                    LogStartupRestart("Hi-Z switched off");
                    _timeline.ClearStartupAttempt();
                }
                CancelPreparation("Hi-Z switched off");
                _gate.Restore();
                _gate.ForgetTopology();
                Mode = next;
                Report("Hi-Z culling off; vanilla Perfect Culling; " + _gate.Status);
                LogConfigurationMenuState("Hi-Z culling off");
                return;
            }
            if (!ActivationReady)
                throw new InvalidOperationException("A live deployment countdown or started raid is required");
            _world = Singleton<GameWorld>.Instance;
            Raid.TryPreparationCamera(out _camera);
            _engineWorld = _world;
            // C owns the complete native pause/drain, reconciliation and commit Update.
            _timeline.BeginHandoff(Singleton<AbstractGame>.Instance.Status == GameStatus.Running);
            _preparation.BeginHandoff();
            FinishStartupHandoff();
        }
        catch
        {
            try
            {
                _engine?.Dispose();
            }
            finally
            {
                ReturnToVanilla(true, "handoff failed");
            }
            throw;
        }
    }

    #endregion

    #region Reset and return to vanilla

    /// <summary>
    /// Disposes the engine and returns to vanilla Perfect Culling with the gate restored, then reports the reason and aborts any matched benchmark.
    /// Only failures clear the saved checkbox, so a broken state cannot retry every frame.
    /// </summary>
    /// <param name="message">The notice shown with the gate status.</param>
    /// <param name="disable">True for failures: clears the saved Enable checkbox and reports through <see cref="ReportFailure"/>.</param>
    internal void Reset(string message, bool disable)
    {
        try
        {
            _engine?.Dispose();
        }
        finally
        {
            ReturnToVanilla(disable, message);
        }
        if (disable)
            ReportFailure(message + "; " + _gate.Status);
        else
            Report(message + "; " + _gate.Status);
        _benchmark()?.AbortMatched(message);
    }

    private void ReturnToVanilla(bool disable, string reason = "return to vanilla / lifecycle reset")
    {
        _engine = null;
        _engineWorld = null;
        try
        {
            if (_preparation == null && (_timeline.HasPreparationStart || _timeline.HasActive))
                LogStartupRestart(reason);
            CancelPreparation(reason);
        }
        finally
        {
            try
            {
                _gate.Restore();
            }
            finally
            {
                try
                {
                    _gate.ForgetTopology();
                    Mode = TestMode.A;
                    if (disable)
                        Settings.EnableHiZCulling.Value = false;
                }
                finally
                {
                    _timeline.ResetStartupTimeline();
                }
            }
        }
    }

    #endregion

    #region Scene and menu hooks

    /// <summary>Resets to vanilla when a map scene unloads.</summary>
    /// <param name="scene">The unloaded scene.</param>
    internal void SceneUnloaded(Scene scene)
    {
        // LocationScene.OnDestroy has already run, so a map scene off /Locations/ is known only by the handle recorded when it loaded.
        if (_mapSceneHandles.Remove(scene.handle) | StartupPreparation.LocationsPath(scene))
        {
            _jit.Invalidate();
            Reset("Map scene unloaded: " + scene.path, false);
            _gate.ClearCensusHandoffHistory();
        }
    }

    /// <summary>Resets to vanilla and marks the Perfect Culling topology changed when a map scene loads.</summary>
    /// <param name="scene">The loaded scene.</param>
    internal void SceneLoaded(Scene scene)
    {
        if (!StartupPreparation.MapScene(scene))
            return;
        _mapSceneHandles.Add(scene.handle);
        _jit.Invalidate();
        Reset("Map scene loaded: " + scene.path, false);
        _gate.ClearCensusHandoffHistory();
        PcGeometryGate.TopologyChanged();
    }

    /// <summary>
    /// Optional, on-demand diagnostics only: logs ConfigurationManager's enabled, active, window, hotkey-override and cursor state when debug logging is on.
    /// It does not take ownership of the menu's hotkey, cursor, enabled state or window state.
    /// </summary>
    /// <param name="trigger">What caused the dump, included in the line.</param>
    internal void LogConfigurationMenuState(string trigger)
    {
        if (!Log.DebugEnabled)
            return;
        // Optional, on-demand diagnostics only. This does not take ownership of
        // the menu's hotkey, cursor, enabled state or window state.
        try
        {
            foreach (var info in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
            {
                var menu = info.Instance;
                if (menu == null || menu.GetType().FullName != "ConfigurationManager.ConfigurationManager")
                    continue;
                var type = menu.GetType();
                var displaying = type.GetProperty("DisplayingWindow")?.GetValue(menu, null);
                var overrideHotkey = type.GetField("OverrideHotkey")?.GetValue(menu);
                Log.Debug(
                    "ConfigurationManager [" + trigger + "]: enabled=" + menu.enabled + ", active=" + menu.gameObject.activeInHierarchy
                    + ", displaying=" + displaying + ", overrideHotkey=" + overrideHotkey + ", cursor=" + Cursor.lockState + "/" + Cursor.visible);
                return;
            }
            Log.Debug("ConfigurationManager [" + trigger + "]: no loaded manager instance");
        }
        catch (Exception error)
        {
            Log.Debug("ConfigurationManager diagnostic: " + error.Message);
        }
    }

    #endregion
}
