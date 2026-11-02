using System;
using BepInEx.Configuration;
using FuckThisCulling.Engine;
using UnityEngine;

namespace FuckThisCulling;

public sealed partial class Plugin
{
    // ConfigurationManager consumes tag fields by name. No dependency on its
    // assembly: the plugin and overlay still work if that menu is absent.
    private sealed class ConfigurationManagerAttributes
    {
        public Action<ConfigEntryBase> CustomDrawer;
        public bool HideDefaultButton;
        public bool HideSettingName;
        public string Category;
        public string DispName;
        public string Description;
        public bool? IsAdvanced;
        public int Order;
    }

    private enum ControlAction
    {
        None,
        Freeze,
        Csv,
        Trace,
        Census,
        MatchedBenchmark,
        ResolveJitAddresses,
    }

    private ConfigEntry<bool> _hiZSetting;
    private ConfigEntry<bool> _debugSetting;
    private bool _previousDebug;
    private bool _coveragePolicyChanged;
    private ControlAction _pendingAction;

    private void DrawActionMenu()
    {
        GUILayout.BeginVertical();
        if (GUILayout.Button(_engine?.Frozen == true ? "Resume Hi-Z evaluation" : "Freeze current Hi-Z visibility"))
            _pendingAction = ControlAction.Freeze;
        if (GUILayout.Button(_benchmark?.Active == true ? "Stop and save frame CSV" : "Start frame CSV capture"))
            _pendingAction = ControlAction.Csv;
        if (GUILayout.Button(_benchmark?.MatchedActive == true ? "Stop matched A/D benchmark" : "Matched A/D benchmark"))
            _pendingAction = ControlAction.MatchedBenchmark;
        if (GUILayout.Button(_engine?.TraceActive == true ? "Save renderer trace now" : "Capture renderer churn (128 queries)"))
            _pendingAction = ControlAction.Trace;
        if (GUILayout.Button("Export culling census"))
            _pendingAction = ControlAction.Census;
        if (GUILayout.Button("Resolve JIT addresses (diagnostic)"))
            _pendingAction = ControlAction.ResolveJitAddresses;
        GUILayout.EndVertical();
    }

    private void SetDebugVisible(bool value)
    {
        _debugSetting.Value = value;
        if (_previousDebug == value)
            return;
        _previousDebug = value;
        _engine?.RestoreAll();
        Report(value ? "Visibility debug ON: queries active; research suppression bypassed" : "Visibility debug OFF: research suppression active");
    }

    private void ProcessControls()
    {
        // Config drawers run inside ConfigurationManager's layout traversal.
        // Keep persistence and mode teardown out of OnGUI.
        if (_previousDebug != DebugVisible)
            SetDebugVisible(DebugVisible);
        if (_coveragePolicyChanged)
        {
            _coveragePolicyChanged = false;
            // Hook-covered entries are intentionally not polled. Rebuild
            // their cached eligibility once after a family setting changes.
            if (SuppressionMode)
                Reset("Hi-Z policy changed; preparing replacement with vanilla Perfect Culling", false);
            else if (_preparation != null)
                CancelPreparation("Hi-Z policy changed; preparing replacement");
        }
        // Countdown is an activation-only gate. Once committed, same-world
        // Running/Started liveness does not depend on the UI screen.
        if (!_hiZSetting.Value)
        {
            CancelPreparation("Hi-Z disabled");
            if (Mode != TestMode.A)
                SetMode(TestMode.A);
        }
        else if (Mode != TestMode.D && _preparation?.Complete == true && ActivationReady)
            SetMode(TestMode.D);
        var action = _pendingAction;
        _pendingAction = ControlAction.None;
        switch (action)
        {
            case ControlAction.Freeze:
                Report(
                    _engine == null
                        ? "Freeze requires Hi-Z culling enabled"
                        : DebugVisible
                            ? "Turn off KeepAllResearchGeometryVisible before freezing suppression"
                            : _engine.ToggleFreeze());
                break;
            case ControlAction.Csv:
                RunBenchmarkAction("Frame CSV capture", true);
                break;
            case ControlAction.MatchedBenchmark:
                RunBenchmarkAction("Matched benchmark", false);
                break;
            case ControlAction.Trace:
                Report(
                    _engine == null || _engine.Frozen
                        ? "Renderer trace requires Hi-Z culling enabled and unfrozen"
                        : _engine.TraceActive
                            ? _engine.ExportTrace()
                            : _engine.StartTrace("churn-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"), 128));
                break;
            case ControlAction.Census:
                if (_engine != null)
                    Report(_engine.ExportCullingCensus());
                else
                    Report(
                        TryPreparationCamera(out var censusCamera)
                            ? VisibilityEngine.ExportCullingCensus(this, _gate, censusCamera)
                            : "Culling census needs an active FPS camera");
                break;
            case ControlAction.ResolveJitAddresses:
                _jitResolveRequested = true;
                break;
        }
        AdvanceJitAddressResolution();
    }

    // A benchmark failure (capture I/O and the like) must not escalate to Update's catch, which would disable Hi-Z.
    private void RunBenchmarkAction(string what, bool plain)
    {
        if (_benchmark == null)
            return;
        try
        {
            if (plain)
                _benchmark.Toggle();
            else
                _benchmark.ToggleMatched();
        }
        catch (Exception error)
        {
            Log.Error(what + " failed: " + error);
            Report(what + " failed: " + error.Message);
        }
    }

    // The matched driver changes the saved checkbox, leaving preparation,
    // handoff and restoration on the exact same path as the normal toggle.
    internal bool BenchmarkRequestedHiZ => _hiZSetting.Value;

    internal void RequestBenchmarkMode(bool enabled)
    {
        _hiZSetting.Value = enabled;
    }

    internal bool BenchmarkModeActive(TestMode target) =>
        Mode == target && (target == TestMode.A ? _engine == null : SuppressionMode && _engine != null && !_engine.Invalid);

    private Func<bool> _benchmarkMenuOpen;
    private bool _benchmarkMenuResolved;

    internal bool BenchmarkUiOpen
    {
        get
        {
            if (!_benchmarkMenuResolved)
            {
                _benchmarkMenuResolved = true;
                foreach (var info in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                {
                    var menu = info.Instance;
                    if (menu == null || menu.GetType().FullName != "ConfigurationManager.ConfigurationManager")
                        continue;
                    var getter = menu.GetType().GetProperty("DisplayingWindow")?.GetGetMethod();
                    if (getter != null && getter.ReturnType == typeof(bool))
                        _benchmarkMenuOpen = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), menu, getter);
                    break;
                }
            }
            return _benchmarkMenuOpen != null && _benchmarkMenuOpen();
        }
    }

    private void LogConfigurationMenuState(string trigger)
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
}
