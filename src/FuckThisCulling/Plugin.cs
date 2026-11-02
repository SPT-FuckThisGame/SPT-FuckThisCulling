using System;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.Engine;
using FuckThisCulling.Interop;
using FuckThisCulling.Native;
using FuckThisCulling.PerfectCulling;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FuckThisCulling;

[BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
[BepInDependency(FtfxActorMask.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
public sealed partial class Plugin : BaseUnityPlugin
{
    internal ConfigEntry<bool> IncludePanes;
    internal ConfigEntry<bool> KeepShadows;
    internal ConfigEntry<bool> GpuTimers;
    internal ConfigEntry<bool> CoverJitterCycle;
    internal ConfigEntry<bool> FlipDepthY;
    internal ConfigEntry<bool> OrientedBounds;
    internal ConfigEntry<float> BoundsScale;
    internal ConfigEntry<float> BoundsPadding;
    internal ConfigEntry<float> StaticBoundsPadding;
    internal ConfigEntry<float> PreservedShadowMinDiameter;
    internal ConfigEntry<float> MotionDistance;
    internal ConfigEntry<float> MotionAngle;
    internal ConfigEntry<float> DepthBias;
    internal ConfigEntry<float> DepthBiasMaxMetres;
    internal ConfigEntry<int> MaxAge;
    internal ConfigEntry<int> StableQueries;
    internal ConfigEntry<int> HideBudget;
    internal ConfigEntry<int> HideQueueVisitBudget;
    internal ConfigEntry<int> StartupMaxNewHidesPerFrame;
    internal ConfigEntry<int> MaxExternalStatusChecksPerFrame;
    internal ConfigEntry<float> StartupHideWarmupSeconds;
    internal ConfigEntry<bool> CullLoot;
    internal ConfigEntry<bool> CullMovables;
    internal ConfigEntry<bool> CullWindows;
    internal ConfigEntry<bool> SmallObjectDistanceCull;
    internal ConfigEntry<int> DynamicReserve;
    internal ConfigEntry<int> MaxUnownedDynamicRefreshesPerFrame;
    internal ConfigEntry<float> MaxDynamicAuditMilliseconds;
    internal ConfigEntry<bool> SlowUnsupportedRecovery;
    internal ConfigEntry<float> ColdRecoverySweepSeconds;
    internal ConfigEntry<float> ColdRecoveryPauseSeconds;
    internal ConfigEntry<float> SmallObjectDiameter;
    internal ConfigEntry<float> SmallObjectDistance;
    internal ConfigEntry<DistantDetailPolicy> DetailPolicy;
    internal ConfigEntry<float> DetailDistance;
    internal ConfigEntry<float> DetailDiameter;
    internal ConfigEntry<float> DetailVisibleArea;
    internal ConfigEntry<float> HeldGlimpseArea;
    internal ConfigEntry<float> DecalVisibleSharePercent;
    internal ConfigEntry<float> DecalMinimumDistanceMetres;
    internal ConfigEntry<float> NearZoneDistance;
    internal ConfigEntry<float> NearZoneSidePadding;
    internal ConfigEntry<float> NearZoneBandBelow;
    internal ConfigEntry<float> NearZoneBandAbove;
    internal ConfigEntry<float> NearIgnoreDepth;
    internal ConfigEntry<float> NearIgnoreWidth;
    internal ConfigEntry<float> NearIgnoreHeight;
    internal ConfigEntry<bool> IgnoreActors;
    internal ConfigEntry<bool> StabilizeTinyHoles;
    internal ConfigEntry<bool> DisableHiddenLodGroups;
    internal ConfigEntry<bool> OffscreenBehindHides;
    internal ConfigEntry<int> OffscreenBehindHidesPerFrame;
    internal ConfigEntry<float> OffscreenBehindMinDistanceMetres;
    private ConfigEntry<bool> _overlaySetting;

    internal TestMode Mode { get; private set; }
    internal bool DebugVisible => _debugSetting.Value;
    internal bool SuppressionMode => Mode == TestMode.D;
    internal int NativeJitterPhases => UnityEngine.Rendering.PostProcessing.TemporalAntialiasing.k_SampleCount;

    internal int NativeJitterCycleFrames =>
        JitterConfirmation.NativeSpan(UnityEngine.Rendering.PostProcessing.TemporalAntialiasing.k_SampleCount,
            UnityEngine.Rendering.PostProcessing.TemporalAntialiasing.JitterSamplesGeneratorRepeatCount);

    internal int RequiredConfirmation =>
        JitterConfirmation.Required(StableQueries.Value, CoverJitterCycle.Value,
            UnityEngine.Rendering.PostProcessing.TemporalAntialiasing.k_SampleCount,
            UnityEngine.Rendering.PostProcessing.TemporalAntialiasing.JitterSamplesGeneratorRepeatCount);

    internal bool RaidReady => TryLiveRaid(out _, out var status) && status == GameStatus.Started;

    private GameWorld _engineWorld;

    internal bool EngineLive
    {
        get
        {
            return TryLiveRaid(out var current, out var status) && ReferenceEquals(current, _engineWorld) &&
                (status == GameStatus.Running || status == GameStatus.Started) && _gate.TopologyValid;
        }
    }

    private bool TryLiveRaid(out GameWorld current, out GameStatus status)
    {
        current = null;
        status = default;
        try
        {
            if (!Singleton<GameWorld>.Instantiated || !Singleton<AbstractGame>.Instantiated)
                return false;
            current = Singleton<GameWorld>.Instance;
            var game = Singleton<AbstractGame>.Instance;
            if (current == null || game == null || current.MainPlayer == null || current.MainPlayer.HealthController?.IsAlive != true)
                return false;
            status = game.Status;
            return true;
        }
        catch (Exception error)
        {
            Log.InfoOnce("plugin.live-raid", "Live raid state probe failed; treating the raid as not live: " + error.Message);
            return false;
        }
    }

    internal static bool ActivationWindow(bool started, bool running, bool countdownAvailable, bool countdown)
        => started || running && countdownAvailable && countdown;

    internal bool ActivationReady
    {
        get
        {
            if (!TryLiveRaid(out var current, out var status) || !ReferenceEquals(current, _world) || !TryPreparationCamera(out var main))
                return false;
            bool window;
            if (status == GameStatus.Started)
                window = ActivationWindow(true, false, false, false);
            else
            {
                if (status != GameStatus.Running)
                    return false;
                bool available = true;
                bool countdown = false;
                try
                {
                    countdown = CountdownReady(current, main);
                }
                catch
                {
                    available = false; // Missing optional contracts retain the Started path.
                }
                window = ActivationWindow(false, true, available, countdown);
            }
            // While waiting, vanilla samplers and renderer queues continue normally between Updates.
            double windowStart = double.IsNaN(_startupCountdown)
                ? _startupStarted
                : double.IsNaN(_startupStarted)
                    ? _startupCountdown
                    : Math.Min(_startupCountdown, _startupStarted);
            return window && _gate.SeedReady(Time.realtimeSinceStartupAsDouble, main, windowStart);
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static bool CountdownReady(GameWorld current, Camera main)
    {
        if (!Singleton<AbstractGame>.Instantiated ||
            !EFT.CameraControl.CameraManager.Exist || !Singleton<EFT.CameraControl.PlayerCameraController>.Instantiated)
            return false;
        var manager = EFT.CameraControl.CameraManager.Instance;
        var controller = Singleton<EFT.CameraControl.PlayerCameraController>.Instance;
        var screens = EFT.UI.Screens.EftScreenManager.Instance;
        return manager != null && manager.IsActive && manager.Camera != null && manager.Camera == main && controller != null &&
            controller.Player == current.MainPlayer && controller.Camera == main && screens != null &&
            screens.CheckCurrentScreen(EFT.UI.Screens.EEftScreenType.FinalCountdown);
    }

    internal bool TryPreparationCamera(out Camera gameplay)
    {
        gameplay = null;
        try
        {
            // Camera.main can briefly select an optic/menu camera. Prefer the
            // controller/manager agreement used by both LocalGame and Fika CoopGame.
            Camera main = null;
            if (EFT.CameraControl.CameraManager.Exist && Singleton<EFT.CameraControl.PlayerCameraController>.Instantiated)
            {
                var manager = EFT.CameraControl.CameraManager.Instance;
                var controller = Singleton<EFT.CameraControl.PlayerCameraController>.Instance;
                if (manager != null && controller != null && manager.Camera == controller.Camera &&
                    _world != null && controller.Player == _world.MainPlayer)
                    main = manager.Camera;
            }
            if (main == null)
                main = Camera.main;
            if (main == null || main.name != "FPS Camera" || !main.isActiveAndEnabled)
                return false;
            gameplay = main;
            return true;
        }
        catch (Exception error)
        {
            Log.InfoOnce("plugin.preparation-camera", "Gameplay camera probe failed; treating it as unavailable: " + error.Message);
            return false;
        }
    }

    internal bool LootPreparationReady
    {
        get
        {
            if (!TryLiveRaid(out var current, out var status) || !ReferenceEquals(current, _world))
                return false;
            if (status == GameStatus.Started)
                return true;
            try
            {
                return ActiveRaidCamera(current);
            }
            catch (Exception error)
            {
                Log.InfoOnce("plugin.loot-camera", "Raid camera probe failed; loot preparation waits for the Started path: " + error.Message);
                return false;
            }
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static bool ActiveRaidCamera(GameWorld current)
    {
        if (!EFT.CameraControl.CameraManager.Exist || !Singleton<EFT.CameraControl.PlayerCameraController>.Instantiated)
            return false;
        var manager = EFT.CameraControl.CameraManager.Instance;
        var controller = Singleton<EFT.CameraControl.PlayerCameraController>.Instance;
        return manager != null && manager.IsActive && manager.Camera != null && manager.Camera.gameObject.activeInHierarchy &&
            controller != null && controller.Player == current.MainPlayer && controller.Camera == manager.Camera && Camera.main == manager.Camera;
    }

    internal ComputeShader PrepareShader()
    {
        if (_shader != null)
            return _shader;
        if (_bundle == null)
            _bundle = AssetBundle.LoadFromFile(Path.Combine(Directory, "fuckthisculling"));
        if (_bundle == null)
            throw new InvalidOperationException("Cannot load fuckthisculling compute bundle");
        _shader = _bundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");
        if (_shader == null)
            throw new InvalidOperationException("Compute shader absent from runtime bundle");
        return _shader;
    }

    // Optional: a missing or unsupported actor mask shader only disables the IgnoreActors feature (fail-open to today's behaviour); logged once.
    internal Shader ActorMaskShader
    {
        get
        {
            if (_actorMaskShaderResolved)
                return _actorMaskShader;
            _actorMaskShaderResolved = true;
            if (!TryStart("Actor mask shader", ResolveActorMaskShader))
                _actorMaskShader = null;
            return _actorMaskShader;
        }
    }

    // An unsupported CullingManager layout is an expected outcome (Install has already marked it unsupported); anything else is a defect and reaches TryStart.
    private static void StartNativeCullingManager()
    {
        try
        {
            NativeCullingManager.Install();
        }
        catch (NotSupportedException error)
        {
            Log.Warning("Native CullingManager interception unavailable; leaving native Update untouched: " + error.Message);
        }
    }

    private void ResolveActorMaskShader()
    {
        PrepareShader();
        _actorMaskShader = _bundle.LoadAsset<Shader>("Assets/Editor/FuckThisCullingBuild/ActorMask.shader");
        if (_actorMaskShader == null)
            Log.Warning("Actor mask shader absent from the runtime bundle; IgnoreActors has no effect. Rebuild assets.");
        else if (!_actorMaskShader.isSupported)
        {
            Log.Warning("Actor mask shader unsupported on this device; IgnoreActors has no effect.");
            _actorMaskShader = null;
        }
    }

    internal string Directory { get; private set; }
    private readonly PcGeometryGate _gate = new PcGeometryGate();
    private VisibilityEngine _engine;
    private GameWorld _world;
    private Camera _camera;
    private AssetBundle _bundle;
    private ComputeShader _shader;
    private Shader _actorMaskShader;
    private bool _actorMaskShaderResolved;
    private string _notice = "Hi-Z culling off; enable it in the BepInEx Controls menu";
    private float _nextOverlay;
    private bool _shuttingDown;
    private Benchmark _benchmark;
    private double _startupWorldSeen = double.NaN;
    private double _startupRunning = double.NaN;
    private double _startupPrepStart = double.NaN;
    private double _startupLootReady = double.NaN;
    private double _startupCameraActive = double.NaN;
    private double _startupCountdown = double.NaN;
    private double _startupStarted = double.NaN;
    private double _startupPrepComplete = double.NaN;
    private double _startupHandoffStart = double.NaN;
    private double _startupActive = double.NaN;
    private bool _startupHandoffLoading;
    private long _startupHandoffClock;
    private bool _startupStepA;

    internal static string StartupNumber(double value) => value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);

    private string StartupOffset(double value) => double.IsNaN(value) || double.IsNaN(_startupRunning) ? "n/a" : "+" + StartupNumber(value - _startupRunning);

    private void ObserveStartupEvent(ref double stamp, string name, double now)
    {
        if (!double.IsNaN(stamp))
            return;
        stamp = now;
        if (_hiZSetting.Value)
            Log.Debug($"Hi-Z startup event: {name} at {StartupOffset(now)} s after Running (realtime {StartupNumber(now)} s)");
    }

    private void ObserveStartup(GameWorld current)
    {
        if (current == null)
            return;
        double now = Time.realtimeSinceStartupAsDouble;
        ObserveStartupEvent(ref _startupWorldSeen, "GameWorld seen", now);
        if ((double.IsNaN(_startupRunning) || double.IsNaN(_startupStarted)) &&
            Singleton<AbstractGame>.Instantiated && Singleton<AbstractGame>.Instance != null)
        {
            var status = Singleton<AbstractGame>.Instance.Status;
            if (status == GameStatus.Running)
                ObserveStartupEvent(ref _startupRunning, "Status Running", now);
            if (status == GameStatus.Started)
                ObserveStartupEvent(ref _startupStarted, "Status Started", now);
        }
        if (double.IsNaN(_startupLootReady) && LootPreparationReady)
            ObserveStartupEvent(ref _startupLootReady, "loot ready", now);
        bool gameplayActive = false;
        try
        {
            gameplayActive = ActiveRaidCamera(current);
        }
        catch
        {
            // Optional camera contracts retain the timeout/Started path.
        }
        if (gameplayActive)
        {
            ObserveStartupEvent(ref _startupCameraActive, "gameplay camera active", now);
            if (_hiZSetting.Value && _engine == null && TryPreparationCamera(out var gameplay))
                _gate.ObserveGameplayCamera(gameplay);
        }
        if (double.IsNaN(_startupCountdown))
        {
            try
            {
                if (TryPreparationCamera(out var main) && CountdownReady(current, main))
                    ObserveStartupEvent(ref _startupCountdown, "countdown screen", now);
            }
            catch
            {
                // Missing optional UI contracts retain the Started path.
            }
        }
    }

    private void ClearStartupAttempt()
    {
        _startupPrepStart = _startupPrepComplete = _startupHandoffStart = _startupActive = double.NaN;
        _startupHandoffLoading = false;
        _startupHandoffClock = 0;
        _startupStepA = false;
    }

    private void ResetStartupTimeline()
    {
        ClearStartupAttempt();
        _startupWorldSeen = _startupRunning = _startupLootReady = _startupCameraActive = _startupCountdown = _startupStarted = double.NaN;
    }

    internal void LogStartupRestart(string reason)
    {
        Log.Debug(
            $"Hi-Z startup restart: {reason}; redoing phases [all]; progress before restart {_preparation?.Phase ?? "inactive"} " +
            $"{StartupNumber(_preparation?.TotalMs ?? 0)} ms; elapsed since Running {StartupOffset(Time.realtimeSinceStartupAsDouble)} s");
        _startupPrepComplete = double.NaN;
        _preparationReported = false;
    }

    internal void LogStartupPhaseRestart(string source, string detail, string phases, string phase, double milliseconds)
    {
        Log.Debug($"Hi-Z startup restart: {source} ({detail}); redoing phases [{phases}]; progress before restart {phase} {StartupNumber(milliseconds)} ms");
    }

    private void LogStartupStep(string step, double milliseconds, string phases)
    {
        Log.Debug($"Hi-Z startup step {step}: {StartupNumber(milliseconds)} ms [{phases}] at {StartupOffset(Time.realtimeSinceStartupAsDouble)} s after Running");
    }

    private void LogStartupPreparationComplete()
    {
        _startupPrepComplete = Time.realtimeSinceStartupAsDouble;
        string countdown = double.IsNaN(_startupCountdown) ? "not seen yet" : "seen at " + StartupOffset(_startupCountdown) + " s";
        string started = double.IsNaN(_startupStarted) ? "not yet" : "at " + StartupOffset(_startupStarted) + " s";
        Report($"Hi-Z startup: preparation complete at {StartupOffset(_startupPrepComplete)} s after Running " +
            $"({StartupNumber(_startupPrepComplete - _startupPrepStart)} s wall, {StartupNumber(_preparation.TotalMs)} ms CPU, {_preparation.Frames} frames, " +
            $"avg {StartupNumber(_preparation.TotalMs / Math.Max(1, _preparation.Frames))} ms/frame); phases [{_preparation.PhaseTimeline}]; countdown {countdown}; started {started}");
        Log.Debug($"Hi-Z startup step costs: [{_preparation.StepCostSummary}]");
    }

    private void LogStartupActive(VisibilityEngine.StartupPreparation pending)
    {
        _startupActive = Time.realtimeSinceStartupAsDouble;
        string relative = double.IsNaN(_startupStarted) ? "before raid start" : StartupNumber(_startupActive - _startupStarted) + " s after raid start";
        Log.Debug($"Hi-Z startup timeline: running={StartupOffset(_startupRunning)} s, prepStart={StartupOffset(_startupPrepStart)}, lootReady={StartupOffset(_startupLootReady)}, " +
            $"cameraActive={StartupOffset(_startupCameraActive)}, countdown={StartupOffset(_startupCountdown)}, prepComplete={StartupOffset(_startupPrepComplete)}, " +
            $"handoffStart={StartupOffset(_startupHandoffStart)} ({(_startupHandoffLoading ? "loading" : "raid")}), started={StartupOffset(_startupStarted)}, active={StartupOffset(_startupActive)}; " +
            $"Hi-Z active {relative}; handoff {StartupNumber(_startupActive - _startupHandoffStart)} s wall, {pending.HandoffFrames} cursor advances, {StartupNumber(pending.HandoffCpuMs)} ms CPU");
    }

    private VisibilityEngine.StartupPreparation _preparation;
    private bool _preparationReported;

    private void CancelPreparation(string reason = "startup preparation cancelled")
    {
        var pending = _preparation;
        if (pending != null)
        {
            LogStartupRestart(reason);
            ClearStartupAttempt();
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
            if (_engine == null && _bundle != null)
            {
                var saved = _bundle;
                _bundle = null;
                _shader = null;
                saved.Unload(true);
            }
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
        while (active == null && !pending.Cancelled && pending.Phase != "WaitCamera");
        if (active == null)
            return;
        _engine = active;
        _preparation = null;
        _preparationReported = false;
        Mode = TestMode.D;
        double elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - _startupHandoffClock) * 1000d / System.Diagnostics.Stopwatch.Frequency;
        LogStartupStep("C", elapsed, pending.HandoffTotals);
        LogStartupActive(pending);
        Log.Info($"Hi-Z activation: preparation={pending.TotalMs:F1} ms, candidates={pending.HandoffCandidateCount} [{pending.PhaseTotals}]; switch [{pending.HandoffTotals}] ms");
        Report("Hi-Z culling on; PC static geometry writers suppressed; PC dynamic grid kept live for bot/player culling; " + _gate.Status + _engine.DisabledLodStatus);
        LogConfigurationMenuState("Hi-Z culling on");
    }

    private void AdvancePreparation()
    {
        if (!_hiZSetting.Value)
        {
            if (_preparation != null)
            {
                CancelPreparation("Hi-Z disabled");
                _notice = "Hi-Z culling off; vanilla Perfect Culling";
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
        if (status != GameStatus.Running && status != GameStatus.Started)
        {
            CancelPreparation("raid status left Running/Started");
            return;
        }
        if (_preparation == null)
        {
            bool locations = false;
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (VisibilityEngine.StartupPreparation.LocationScene(SceneManager.GetSceneAt(i)))
                {
                    locations = true;
                    break;
                }
            if (!locations)
                return;
            ClearStartupAttempt();
            _startupPrepStart = Time.realtimeSinceStartupAsDouble;
            Log.Debug($"Hi-Z startup event: preparation start at {StartupOffset(_startupPrepStart)} s after Running (realtime {StartupNumber(_startupPrepStart)} s)");
            _preparation = new VisibilityEngine.StartupPreparation(this, _gate);
            for (int i = 0; i < SceneManager.sceneCount; i++)
                _preparation.AddScene(SceneManager.GetSceneAt(i));
            Report("Hi-Z preparing: vanilla Perfect Culling remains active");
        }
        _preparation.ObserveMutations();
        if (_startupStepA && _preparation.Phase == "WaitLoot" && (!LootPreparationReady || !TryPreparationCamera(out _)))
            return;
        var stepClock = System.Diagnostics.Stopwatch.StartNew();
        _preparation.Advance(double.PositiveInfinity);
        if (!_startupStepA)
        {
            _startupStepA = true;
            LogStartupStep("A", stepClock.Elapsed.TotalMilliseconds, _preparation.TakeStepPhaseTotals());
            return; // A and B are deliberately separate blocking Updates.
        }
        if (_preparation.Complete && !_preparationReported)
        {
            _preparationReported = true;
            LogStartupStep("B", stepClock.Elapsed.TotalMilliseconds, _preparation.TakeStepPhaseTotals());
            LogStartupPreparationComplete();
        }
    }

    private void Awake()
    {
        Directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        BindSettings();
        Log.Init(Logger, () => DebugLogging.Value);
        TryStart("Native CullingManager interception", StartNativeCullingManager);
        TryStart("Benchmark", () => _benchmark = new Benchmark(this));
        foreach (var setting in new[] { CullLoot, CullMovables, CullWindows, IncludePanes })
            setting.SettingChanged += (_, __) => _coveragePolicyChanged = true;
        DetailPolicy.SettingChanged += (_, __) => _coveragePolicyChanged = true;
        foreach (var setting in new[] { DetailDistance, DetailDiameter, DetailVisibleArea, HeldGlimpseArea })
            setting.SettingChanged += (_, __) => _coveragePolicyChanged = true;
        SceneManager.sceneUnloaded += SceneUnloaded;
        SceneManager.sceneLoaded += SceneLoaded;
        Log.Info(PluginInfo.Name + " " + PluginInfo.Version + " loaded; Hi-Z culling " + (_hiZSetting.Value ? "enabled" : "off") + ".");
        Report(PluginInfo.Name + " " + PluginInfo.Version + " loaded; Hi-Z culling " +
            (_hiZSetting.Value
                ? "enabled: registers the map while the raid loads, adds loot when it is spawned, switches on at the deployment countdown from Perfect Culling's computed visibility"
                : "off") +
            ". Toggle in BepInEx ConfigurationManager → " + PluginInfo.Name + " → 1. General → Enable HiZ culling.");
    }

    // On-screen notice; the log echo is debug-only. Failures use ReportFailure so they stay in the default log.
    internal void Report(string value)
    {
        _notice = value;
        Log.Debug(value);
        _nextOverlay = 0;
    }

    internal void ReportFailure(string value)
    {
        _notice = value;
        Log.Warning(value);
        _nextOverlay = 0;
    }

    internal void ReportBenchmarkProgress(string value, bool log)
    {
        _notice = value;
        if (log)
            Log.Debug(value);
        _nextOverlay = 0;
    }

    internal void Diagnostic(string value) => Log.Debug(value);

    // Runs one feature's start. A failure logs one error and leaves only that feature off; the plugin keeps running.
    internal static bool TryStart(string feature, Action start)
    {
        try
        {
            start();
            return true;
        }
        catch (Exception error)
        {
            Log.Error("Feature '" + feature + "' failed to start and is disabled: " + error);
            return false;
        }
    }

    private void Update()
    {
        try
        {
            var current = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            bool dead = current != null && current.MainPlayer?.HealthController?.IsAlive == false;
            if (_engine != null && !_gate.TopologyValid)
            {
                LogStartupPhaseRestart("map bake topology", PcGeometryGate.TopologyMutationSource, "GateTopology, ShadowTopology", "active", 0);
                _engine.RestoreAll();
                do
                {
                    DrainStartup(_gate.PrepareTopology());
                }
                while (!_gate.TopologyValid);
                DrainStartup(_gate.SnapshotSteps());
                DrainStartup(_gate.LightSteps());
                DrainStartup(_gate.ReconcileSteps(false));
                DrainStartup(_engine.RefreshPcMembershipSteps());
                DrainStartup(_engine.ShadowFinalizeSteps());
            }
            // Raid/world transitions, not absorbable topology mutations, own teardown.
            bool ended = !TryLiveRaid(out _, out var raidStatus) || (raidStatus != GameStatus.Running && raidStatus != GameStatus.Started);
            if (current != _world || dead && _preparation != null || ended && (_engine != null || _gate.IsOff || _gate.HasCensusHandoffHistory))
            {
                InvalidateJitResolution();
                Reset("World/raid ended; vanilla until the next raid", false);
                _gate.ClearCensusHandoffHistory();
                _world = current;
            }
            if (_engine != null && (!_engine.Invalid || _engine.CameraLayoutInvalid) && TryPreparationCamera(out var gameplay) && !_engine.PreparedCameraMatches(gameplay))
            {
                LogStartupPhaseRestart(_engine.PreparedCameraObjectMatches(gameplay) ? "gameplay camera layout" : "gameplay camera replacement",
                    CoverageLifecycle.Describe(gameplay), "GPU", "active", 0);
                DrainStartup(_engine.RefreshPreparedCameraSteps(gameplay));
                _camera = gameplay;
            }
            if (_engine != null && _engine.Invalid)
            {
                Log.Warning("Hi-Z invalidated: " + _engine.Rejection);
                Reset("Validation failure; Hi-Z culling disabled. See log.", true);
            }
            ObserveStartup(current);
            _engine?.SyncDepthMapping();
            if (_engine?.TraceComplete == true)
                Report(_engine.ExportTrace());
            AdvancePreparation();
            ProcessControls();
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            Reset("Failure: " + ex.Message + "; Hi-Z culling disabled", true);
        }
    }

    private void LateUpdate()
    {
        if (_benchmark != null)
            _benchmark.Sample(Mode, _engine, DebugVisible, _overlaySetting.Value);
        UpdateOverlay();
    }

    internal void SetMode(TestMode next)
    {
        // Never synchronously catch up a loading registry at the ownership switch.
        if (next == TestMode.D && (_preparation == null || !_preparation.Complete))
            return;
        _coveragePolicyChanged = false;
        _hiZSetting.Value = next == TestMode.D;
        // Full teardown on transitions deliberately keeps camera readbacks and PC state
        // from crossing ownership generations; cold registration is separately reported.
        _engine?.Dispose();
        _engine = null;
        _engineWorld = null;
        try
        {
            if (next == TestMode.A)
            {
                if (_preparation == null && !double.IsNaN(_startupActive))
                {
                    LogStartupRestart("Hi-Z switched off");
                    ClearStartupAttempt();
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
            TryPreparationCamera(out _camera);
            _engineWorld = _world;
            // C owns the complete native pause/drain, reconciliation and commit Update.
            _startupHandoffStart = Time.realtimeSinceStartupAsDouble;
            _startupHandoffClock = System.Diagnostics.Stopwatch.GetTimestamp();
            _startupHandoffLoading = Singleton<AbstractGame>.Instance.Status == GameStatus.Running;
            Log.Debug($"Hi-Z startup event: handoff start at {StartupOffset(_startupHandoffStart)} s after Running ({(_startupHandoffLoading ? "loading" : "raid")}, blocking)");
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

    // Only failures clear the saved checkbox, so a broken state cannot retry every frame.
    private void Reset(string message, bool disable)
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
        _benchmark?.AbortMatched(message);
    }

    private void ReturnToVanilla(bool disable, string reason = "return to vanilla / lifecycle reset")
    {
        _engine = null;
        _engineWorld = null;
        try
        {
            if (_preparation == null && (!double.IsNaN(_startupPrepStart) || !double.IsNaN(_startupActive)))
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
                        _hiZSetting.Value = false;
                }
                finally
                {
                    ResetStartupTimeline();
                }
            }
        }
    }

    private static bool LocationScenePath(Scene scene) => scene.path.Replace('\\', '/').IndexOf("/Locations/", StringComparison.OrdinalIgnoreCase) >= 0;

    private void SceneUnloaded(Scene scene)
    {
        if (LocationScenePath(scene))
        {
            InvalidateJitResolution();
            Reset("Locations scene unloaded: " + scene.path, false);
            _gate.ClearCensusHandoffHistory();
        }
    }

    private void SceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (!LocationScenePath(scene))
            return;
        InvalidateJitResolution();
        Reset("Locations scene loaded: " + scene.path, false);
        _gate.ClearCensusHandoffHistory();
        PcGeometryGate.TopologyChanged();
    }

    private void OnDisable()
    {
        InvalidateJitResolution();
        ReleaseOverlay();
        _benchmark?.Stop();
        Reset("Plugin disabled; vanilla Perfect Culling", false);
    }

    private void OnDestroy()
    {
        if (_shuttingDown)
            return;
        _shuttingDown = true;
        ReleaseOverlay();
        InvalidateJitResolution();
        try
        {
            NativeCullingManager.Uninstall();
        }
        catch (Exception error)
        {
            Log.Warning("Native CullingManager unpatch failed: " + error.Message);
        }
        SceneManager.sceneUnloaded -= SceneUnloaded;
        SceneManager.sceneLoaded -= SceneLoaded;
        _benchmark?.Stop();
        Reset("Plugin destroyed; vanilla Perfect Culling", false);
        if (_bundle != null)
            _bundle.Unload(true);
    }
}
