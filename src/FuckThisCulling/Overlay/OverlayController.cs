using System;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.Engine;
using FuckThisCulling.Overlay;
using UnityEngine;

namespace FuckThisCulling;

internal sealed class OverlayController
{
    private readonly HiZController _controller;
    private readonly PluginSettings _settings;
    private readonly StatusNotice _notice;
    private readonly Func<Benchmark> _benchmark;
    private OverlayHistory _history;
    private OverlayPanel _panel;
    private VisibilityEngine _source;
    private TestMode _mode;
    private bool _failed;
    private float _nextRefresh;
    private int _noticeVersion;

    internal OverlayController(HiZController controller, PluginSettings settings, StatusNotice notice, Func<Benchmark> benchmark)
    {
        _controller = controller;
        _settings = settings;
        _notice = notice;
        _benchmark = benchmark;
    }

    internal void Update()
    {
        if (!_settings.Overlay.Value)
        {
            Release();
            _failed = false;
            return;
        }
        if (_failed)
            return;
        var metrics = RuntimeMeasurement.Active;
        long observeStart = metrics?.Begin() ?? 0;
        try
        {
            var engine = _controller.Engine;
            var controllerMode = _controller.Mode;
            if (_history == null)
                _history = new OverlayHistory();
            if (_source != engine || _mode != controllerMode)
            {
                _history.Reset();
                _source = engine;
                _mode = controllerMode;
                _nextRefresh = 0;
            }
            double now = Time.realtimeSinceStartup;
            _history.Observe(now, Time.unscaledDeltaTime * 1000.0, engine?.OverlayMetrics() ?? default(OverlayHistory.Input));
            if (metrics != null)
            {
                metrics.Elapsed(RuntimeMetrics.Counter.OverlayObserveMs, observeStart);
                metrics.Add(RuntimeMetrics.Counter.OverlayObserveCalls);
            }
            // Any notice write refreshes the panel immediately instead of waiting out the cadence.
            if (_noticeVersion != _notice.Version)
            {
                _noticeVersion = _notice.Version;
                _nextRefresh = 0;
            }
            if (now < _nextRefresh)
                return;
            _nextRefresh = (float)(now + .25);
            long refreshStart = metrics?.Begin() ?? 0;
            if (_panel == null)
                _panel = new OverlayPanel();
            bool frozen = engine?.Frozen == true;
            string mode = controllerMode == TestMode.A ? "Vanilla PC" : "Hi-Z culling";
            if (frozen)
                mode += " · FROZEN";
            else if (_controller.DebugVisible)
                mode += " · DEBUG VISIBLE";
            string detector = engine == null ? "No Hi-Z queries" : "GPU change mask · Every frame";
            string warning = engine?.TraceActive == true ? "Renderer trace active — timings include recording work" : "";
            if (_benchmark()?.Active == true && warning.Length == 0)
                warning = "Frame CSV recording";
            _panel.Refresh(
                _history,
                now,
                mode,
                detector + (engine != null ? _settings.KeepShadows.Value ? " · Shadows kept" : " · Shadows suppressed" : ""),
                warning,
                frozen);
            if (metrics != null)
            {
                metrics.Elapsed(RuntimeMetrics.Counter.OverlayRefreshMs, refreshStart);
                metrics.Add(RuntimeMetrics.Counter.OverlayRefreshCalls);
            }
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    internal void OnGUI()
    {
        _benchmark()?.DrawProgress();
        if (!_settings.Overlay.Value || _panel == null || Event.current.type != EventType.Repaint)
            return;
        var matrix = GUI.matrix;
        var metrics = RuntimeMeasurement.Active;
        long repaintStart = metrics?.Begin() ?? 0;
        try
        {
            var rect = OverlayPanel.Placement(Screen.width, Screen.height, _settings.OverlayScale.Value, _settings.OverlayCorner.Value, _panel.Height);
            float scale = rect.width / OverlayPanel.Width;
            GUI.matrix = Matrix4x4.TRS(new Vector3(rect.x, rect.y, 0), Quaternion.identity, new Vector3(scale, scale, 1));
            _panel.Draw();
        }
        catch (Exception error)
        {
            Fail(error);
        }
        finally
        {
            GUI.matrix = matrix;
            if (metrics != null)
            {
                metrics.Elapsed(RuntimeMetrics.Counter.OverlayRepaintMs, repaintStart);
                metrics.Add(RuntimeMetrics.Counter.OverlayRepaintCalls);
            }
        }
    }

    internal void Release()
    {
        _panel?.Dispose();
        _panel = null;
        _history = null;
        _source = null;
        _nextRefresh = 0;
    }

    private void Fail(Exception error)
    {
        _failed = true;
        Release();
        Log.Error("History overlay disabled after UI error: " + error);
    }
}
