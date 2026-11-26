using System;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.Engine;
using FuckThisCulling.Overlay;
using UnityEngine;

namespace FuckThisCulling;

/// <summary>
/// Per-frame driver of the read-only history overlay: feeds <see cref="OverlayHistory"/> from the engine's counters, refreshes <see cref="OverlayPanel"/>
/// every 0.25 s (immediately after any <see cref="StatusNotice"/> write) and paints it from <c>OnGUI</c>.
/// </summary>
/// <remarks>
/// Owns the history and the panel. The history resets when the engine or mode changes; both are released when the overlay setting is off.
/// A UI error releases them, is logged once and disables the overlay for the rest of the session until the setting is switched off and on again.
/// Main thread only (Unity <c>LateUpdate</c> and <c>OnGUI</c>).
/// </remarks>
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

    /// <summary>Creates the driver; the history and panel are created lazily while the overlay setting is on.</summary>
    /// <param name="controller">Supplies the engine and the mode.</param>
    /// <param name="settings">Overlay, corner, scale and shadow-policy settings.</param>
    /// <param name="notice">Its <see cref="StatusNotice.Version"/> triggers an immediate refresh.</param>
    /// <param name="benchmark">Resolves the benchmark, whose progress is drawn in <see cref="OnGUI"/>.</param>
    internal OverlayController(HiZController controller, PluginSettings settings, StatusNotice notice, Func<Benchmark> benchmark)
    {
        _controller = controller;
        _settings = settings;
        _notice = notice;
        _benchmark = benchmark;
    }

    #region Observe and refresh

    /// <summary>
    /// Observes one frame into the history and, on the refresh cadence, rebuilds the panel. With the overlay setting off it releases everything and clears a previous failure.
    /// Any exception disables the overlay.
    /// </summary>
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
            _history ??= new OverlayHistory();
            if (_source != engine || _mode != controllerMode)
            {
                _history.Reset();
                _source = engine;
                _mode = controllerMode;
                _nextRefresh = 0;
            }
            double now = Time.realtimeSinceStartup;
            _history.Observe(now, Time.unscaledDeltaTime * 1000.0, engine?.OverlayMetrics() ?? default);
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
            _panel ??= new OverlayPanel();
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
                detector + (engine != null ? _settings.PreservedShadowRadius.Value > 0f ? " · Shadows kept " + _settings.PreservedShadowRadius.Value.ToString("0") + " m" : " · Shadows suppressed" : ""),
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

    #endregion

    #region Paint and release

    /// <summary>
    /// Draws the benchmark progress, then on Repaint events only the panel in the configured corner and scale, restoring the GUI matrix afterwards.
    /// Any exception disables the overlay.
    /// </summary>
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

    /// <summary>Disposes the panel and drops the history and engine reference; the next <see cref="Update"/> rebuilds them while the overlay is on.</summary>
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

    #endregion
}
