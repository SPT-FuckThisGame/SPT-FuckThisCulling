using System;
using BepInEx.Configuration;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.Engine;
using FuckThisCulling.Overlay;
using UnityEngine;

namespace FuckThisCulling;

public sealed partial class Plugin
{
    private ConfigEntry<OverlayCorner> _overlayCorner;
    private ConfigEntry<float> _overlayScale;
    private OverlayHistory _overlayHistory;
    private OverlayPanel _overlayPanel;
    private VisibilityEngine _overlaySource;
    private TestMode _overlayMode;
    private bool _overlayFailed;

    private void UpdateOverlay()
    {
        if (!_overlaySetting.Value)
        {
            ReleaseOverlay();
            _overlayFailed = false;
            return;
        }
        if (_overlayFailed)
            return;
        var metrics = ActiveRuntimeMeasurement;
        long observeStart = metrics?.Begin() ?? 0;
        try
        {
            if (_overlayHistory == null)
                _overlayHistory = new OverlayHistory();
            if (_overlaySource != _engine || _overlayMode != Mode)
            {
                _overlayHistory.Reset();
                _overlaySource = _engine;
                _overlayMode = Mode;
                _nextOverlay = 0;
            }
            double now = Time.realtimeSinceStartup;
            _overlayHistory.Observe(now, Time.unscaledDeltaTime * 1000.0, _engine?.OverlayMetrics() ?? default(OverlayHistory.Input));
            if (metrics != null)
            {
                metrics.Elapsed(RuntimeMetrics.Counter.OverlayObserveMs, observeStart);
                metrics.Add(RuntimeMetrics.Counter.OverlayObserveCalls);
            }
            if (now < _nextOverlay)
                return;
            _nextOverlay = (float)(now + .25);
            long refreshStart = metrics?.Begin() ?? 0;
            if (_overlayPanel == null)
                _overlayPanel = new OverlayPanel();
            bool frozen = _engine?.Frozen == true;
            string mode = Mode == TestMode.A ? "Vanilla PC" : "Hi-Z culling";
            if (frozen)
                mode += " · FROZEN";
            else if (DebugVisible)
                mode += " · DEBUG VISIBLE";
            string detector = _engine == null ? "No Hi-Z queries" : "GPU change mask · Every frame";
            string warning = _engine?.TraceActive == true ? "Renderer trace active — timings include recording work" : "";
            if (_benchmark?.Active == true && warning.Length == 0)
                warning = "Frame CSV recording";
            _overlayPanel.Refresh(
                _overlayHistory,
                now,
                mode,
                detector + (_engine != null ? KeepShadows.Value ? " · Shadows kept" : " · Shadows suppressed" : ""),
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
            FailOverlay(error);
        }
    }

    private void FailOverlay(Exception error)
    {
        _overlayFailed = true;
        ReleaseOverlay();
        Log.Error("History overlay disabled after UI error: " + error);
    }

    private void ReleaseOverlay()
    {
        _overlayPanel?.Dispose();
        _overlayPanel = null;
        _overlayHistory = null;
        _overlaySource = null;
        _nextOverlay = 0;
    }

    private void OnGUI()
    {
        _benchmark?.DrawProgress();
        if (!_overlaySetting.Value || _overlayPanel == null || Event.current.type != EventType.Repaint)
            return;
        var matrix = GUI.matrix;
        var metrics = ActiveRuntimeMeasurement;
        long repaintStart = metrics?.Begin() ?? 0;
        try
        {
            var rect = OverlayPanel.Placement(Screen.width, Screen.height, _overlayScale.Value, _overlayCorner.Value, _overlayPanel.Height);
            float scale = rect.width / OverlayPanel.Width;
            GUI.matrix = Matrix4x4.TRS(new Vector3(rect.x, rect.y, 0), Quaternion.identity, new Vector3(scale, scale, 1));
            _overlayPanel.Draw();
        }
        catch (Exception error)
        {
            FailOverlay(error);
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
}
