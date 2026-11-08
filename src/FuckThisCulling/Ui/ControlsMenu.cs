using System;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.Engine;
using UnityEngine;

namespace FuckThisCulling;

/// <summary>
/// The BepInEx controls-menu drawers record at most one pending action; <see cref="Process"/> runs it from ordinary Update.
/// </summary>
/// <remarks>
/// The drawers run inside ConfigurationManager's layout traversal, so they never perform actions, persistence or mode changes themselves.
/// Main-thread only.
/// </remarks>
internal sealed class ControlsMenu
{
    /// <summary>The action a menu button queued for the next <see cref="Process"/>; a later click in the same frame replaces an earlier one.</summary>
    private enum ControlAction
    {
        /// <summary>No pending action.</summary>
        None,

        /// <summary>Freeze or resume the engine's visibility.</summary>
        Freeze,

        /// <summary>Start or stop the frame CSV capture.</summary>
        Csv,

        /// <summary>Capture, cancel or save the renderer churn trace.</summary>
        Trace,

        /// <summary>Export the culling census.</summary>
        Census,

        /// <summary>Start or stop the matched A/D benchmark.</summary>
        MatchedBenchmark,

        /// <summary>Request the JIT address resolution diagnostic.</summary>
        ResolveJitAddresses,
    }

    private readonly HiZController _controller;
    private readonly PluginSettings _settings;
    private readonly StatusNotice _notice;
    private readonly Func<Benchmark> _benchmark;
    private readonly JitAddressResolution _jit;
    private ControlAction _pendingAction;
    private Func<bool> _configurationMenuOpen;
    private bool _configurationMenuResolved;
    private bool _traceAwaitingMenuClose;

    /// <summary>Creates the menu over the plugin's shared state.</summary>
    /// <param name="controller">Supplies the engine, the mode and the raid state.</param>
    /// <param name="settings">The bound settings read by the status drawer.</param>
    /// <param name="notice">Receives action results and supplies the status text.</param>
    /// <param name="benchmark">Resolves the benchmark, which may be unavailable.</param>
    /// <param name="jit">The JIT address resolution diagnostic.</param>
    internal ControlsMenu(HiZController controller, PluginSettings settings, StatusNotice notice, Func<Benchmark> benchmark, JitAddressResolution jit)
    {
        _controller = controller;
        _settings = settings;
        _notice = notice;
        _benchmark = benchmark;
        _jit = jit;
    }

    #region Drawers

    /// <summary>Draws the Actions buttons; a click only records the pending action for <see cref="Process"/>.</summary>
    internal void Draw()
    {
        var benchmark = _benchmark();
        var engine = _controller.Engine;
        GUILayout.BeginVertical();
        if (GUILayout.Button(engine?.Frozen == true ? "Resume Hi-Z evaluation" : "Freeze current Hi-Z visibility"))
            _pendingAction = ControlAction.Freeze;
        if (GUILayout.Button(benchmark?.Active == true ? "Stop and save frame CSV" : "Start frame CSV capture"))
            _pendingAction = ControlAction.Csv;
        if (GUILayout.Button(benchmark?.MatchedActive == true ? "Stop matched A/D benchmark" : "Matched A/D benchmark"))
            _pendingAction = ControlAction.MatchedBenchmark;
        if (GUILayout.Button(engine?.TraceActive == true ? "Save renderer trace now" : _traceAwaitingMenuClose ? "Cancel churn capture (starts when this menu closes)" : "Capture renderer churn (128 queries)"))
            _pendingAction = ControlAction.Trace;
        if (GUILayout.Button("Export culling census"))
            _pendingAction = ControlAction.Census;
        if (GUILayout.Button("Resolve JIT addresses (diagnostic)"))
            _pendingAction = ControlAction.ResolveJitAddresses;
        GUILayout.EndVertical();
    }

    /// <summary>Draws the Status block: Hi-Z state (on, enabled and waiting for a started raid, or off), the depth Y line only while the diagnostic flip is on, and the current <see cref="StatusNotice.Text"/>.</summary>
    internal void DrawStatus() => GUILayout.Label(
        "Hi-Z culling: " + (_controller.Mode == TestMode.D ? "on" : _settings.EnableHiZCulling.Value ? "enabled; waiting for a started raid" : "off")
        + (_settings.FlipDepthY.Value ? "\nDepth Y: flipped (test)" : "")
        + "\n" + _notice.Text);

    #endregion

    #region Action processing

    /// <summary>
    /// Runs the pending action, if any, and arms a requested churn trace once the configuration menu has closed. Called from <c>Plugin.Update</c>;
    /// benchmark failures are contained here so they do not reach Update's catch and disable Hi-Z.
    /// </summary>
    internal void Process()
    {
        var action = _pendingAction;
        _pendingAction = ControlAction.None;
        var engine = _controller.Engine;
        StartTraceAfterMenuClose(engine);
        switch (action)
        {
            case ControlAction.Freeze:
                _notice.Report(
                    engine == null
                        ? "Freeze requires Hi-Z culling enabled"
                        : _controller.DebugVisible
                            ? "Turn off KeepAllResearchGeometryVisible before freezing suppression"
                            : engine.ToggleFreeze());
                break;
            case ControlAction.Csv:
                RunBenchmarkAction("Frame CSV capture", true);
                break;
            case ControlAction.MatchedBenchmark:
                RunBenchmarkAction("Matched benchmark", false);
                break;
            case ControlAction.Trace:
                if (engine != null && engine.TraceActive)
                {
                    _notice.Report(engine.ExportTrace());
                }
                else if (_traceAwaitingMenuClose)
                {
                    _traceAwaitingMenuClose = false;
                    _notice.Report("Churn capture cancelled");
                }
                else if (engine == null || engine.Frozen)
                {
                    _notice.Report("Renderer trace requires Hi-Z culling enabled and unfrozen");
                }
                else
                {
                    // Recording while the menu is open would spend the 128 queries on a still camera; start once the player can move again.
                    _traceAwaitingMenuClose = true;
                    _notice.Report("Churn capture starts when ConfigurationManager closes");
                }
                break;
            case ControlAction.Census:
                if (engine != null)
                    _notice.Report(engine.ExportCullingCensus());
                else
                {
                    _notice.Report(
                        _controller.Raid.TryPreparationCamera(out var censusCamera)
                            ? VisibilityEngine.ExportCullingCensus(_settings, _controller, _controller.Gate, censusCamera)
                            : "Culling census needs an active FPS camera");
                }

                break;
            case ControlAction.ResolveJitAddresses:
                _jit.Request();
                break;
        }
    }

    // Arms the requested churn trace on the first Update with the menu closed (immediately when no ConfigurationManager is loaded).
    private void StartTraceAfterMenuClose(VisibilityEngine engine)
    {
        if (!_traceAwaitingMenuClose || ConfigurationMenuOpen)
            return;
        _traceAwaitingMenuClose = false;
        _notice.Report(
            engine == null || engine.Frozen
                ? "Renderer trace requires Hi-Z culling enabled and unfrozen"
                : engine.TraceActive
                    ? "A renderer trace is already armed"
                    : engine.StartTrace("churn-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"), 128));
    }

    // A benchmark failure (capture I/O and the like) must not escalate to Update's catch, which would disable Hi-Z.
    private void RunBenchmarkAction(string what, bool plain)
    {
        var benchmark = _benchmark();
        if (benchmark == null)
            return;
        try
        {
            if (plain)
                benchmark.Toggle();
            else
                benchmark.ToggleMatched();
        }
        catch (Exception error)
        {
            Log.Error(what + " failed: " + error);
            _notice.Report(what + " failed: " + error.Message);
        }
    }

    #endregion

    #region Configuration menu state

    /// <summary>
    /// True while ConfigurationManager's window is displaying. The <c>DisplayingWindow</c> accessor is resolved by reflection once; false when the manager is not loaded
    /// or its layout differs.
    /// </summary>
    internal bool ConfigurationMenuOpen
    {
        get
        {
            if (!_configurationMenuResolved)
            {
                _configurationMenuResolved = true;
                foreach (var info in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                {
                    var menu = info.Instance;
                    if (menu == null || menu.GetType().FullName != "ConfigurationManager.ConfigurationManager")
                        continue;
                    var getter = menu.GetType().GetProperty("DisplayingWindow")?.GetGetMethod();
                    if (getter != null && getter.ReturnType == typeof(bool))
                        _configurationMenuOpen = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), menu, getter);
                    break;
                }
            }
            return _configurationMenuOpen != null && _configurationMenuOpen();
        }
    }

    #endregion
}
