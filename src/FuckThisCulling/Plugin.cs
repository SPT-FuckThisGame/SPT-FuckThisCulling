using System;
using BepInEx;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.Interop;
using FuckThisCulling.Native;
using UnityEngine.SceneManagement;

namespace FuckThisCulling;

/// <summary>
/// BepInEx entry point: binds the settings, builds the feature objects and wires them to Unity's update, GUI and scene callbacks.
/// </summary>
/// <remarks>
/// Soft dependency on FuckTheseFX (<see cref="FtfxActorMask.PluginGuid"/>) for the actor mask interop. Every feature starts in its own <see cref="TryStart"/>,
/// so a failing start leaves only that feature off. A defect in <c>Update</c> disables Hi-Z and restores vanilla through <c>HiZController.Fail</c>.
/// Runs on Unity's main thread.
/// </remarks>
[BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
[BepInDependency(FtfxActorMask.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
public sealed class Plugin : BaseUnityPlugin
{
    /// <summary>Every config entry of the plugin, bound in <c>Awake</c>.</summary>
    internal PluginSettings Settings { get; private set; }

    private HiZController _controller;
    private Benchmark _benchmark;
    private ControlsMenu _menu;
    private readonly SettingsNotes _notes = new(new SmoothieCullingFixes());
    private OverlayController _overlay;
    private JitAddressResolution _jit;
    private StatusNotice _notice;
    private BundleAssets _assets;
    private StartupTimeline _timeline;
    private bool _shuttingDown;

    #region Startup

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

    private void Awake()
    {
        // OnGUI only paints with GUI.* on Repaint (overlay panel, benchmark progress; no GUILayout). Without a layout pass Unity skips this behaviour's
        // Layout event (and its per-event allocations); the config drawers run in ConfigurationManager's own OnGUI, which keeps its own layout.
        useGUILayout = false;
        Settings = PluginSettings.Bind(Config, _ => _notes.Draw(), _ => _menu?.DrawStatus(), _ => _menu?.Draw());
        Settings.ConfigureNativeCullingManager();
        Log.Init(Logger, () => Settings.DebugLogging.Value);
        TryStart("Native CullingManager interception", StartNativeCullingManager);
        _notice = new StatusNotice();
        _assets = new BundleAssets();
        _timeline = new StartupTimeline(Settings, _notice);
        _jit = new JitAddressResolution(() => _benchmark, _notice);
        _controller = new HiZController(Settings, _notice, _assets, _timeline, _jit, () => _benchmark);
        _menu = new ControlsMenu(_controller, Settings, _notice, () => _benchmark, _jit);
        _overlay = new OverlayController(_controller, Settings, _notice, () => _benchmark);
        TryStart("Benchmark", () => _benchmark = new Benchmark(_controller, Settings, _notice, () => _menu.ConfigurationMenuOpen));
        SceneManager.sceneUnloaded += SceneUnloaded;
        SceneManager.sceneLoaded += SceneLoaded;
        Log.Info(PluginInfo.Name + " " + PluginInfo.Version + " loaded; Hi-Z culling " + (Settings.EnableHiZCulling.Value ? "enabled" : "off") + ".");
        _notice.Report(PluginInfo.Name + " " + PluginInfo.Version + " loaded; Hi-Z culling " +
            (Settings.EnableHiZCulling.Value
                ? "enabled: registers the map while the raid loads, adds loot when it is spawned, switches on at the deployment countdown from Perfect Culling's computed visibility"
                : "off") +
            ". Toggle in BepInEx ConfigurationManager → " + PluginInfo.Name + " → 1. General → Enable HiZ culling.");
    }

    /// <summary>
    /// Runs one feature's start. A failure logs one error and leaves only that feature off; the plugin keeps running.
    /// </summary>
    /// <param name="feature">Feature name used in the failure log line.</param>
    /// <param name="start">The feature's start action.</param>
    /// <returns>True when <paramref name="start"/> completed; false when it threw and the feature stays disabled.</returns>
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

    #endregion

    #region Unity callbacks

    private void Update()
    {
        try
        {
            _controller.Tick();
            _menu.Process();
            _jit.Advance(_controller.World, _controller.Raid);
        }
        catch (Exception ex)
        {
            _controller.Fail(ex);
        }
    }

    private void LateUpdate()
    {
        if (_benchmark != null)
            _benchmark.Sample(_controller.Mode, _controller.Engine, _controller.DebugVisible, Settings.Overlay.Value);
        _overlay.Update();
    }

    private void OnGUI() => _overlay.OnGUI();

    private void SceneUnloaded(Scene scene) => _controller.SceneUnloaded(scene);

    private void SceneLoaded(Scene scene, LoadSceneMode mode) => _controller.SceneLoaded(scene);

    private void OnDisable()
    {
        _jit.Invalidate();
        _overlay.Release();
        _benchmark?.Stop();
        _controller.Reset("Plugin disabled; vanilla Perfect Culling", false);
    }

    private void OnDestroy()
    {
        if (_shuttingDown)
            return;
        _shuttingDown = true;
        _overlay.Release();
        _jit.Invalidate();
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
        _controller.Reset("Plugin destroyed; vanilla Perfect Culling", false);
        _assets.UnloadOnDestroy();
    }

    #endregion
}
