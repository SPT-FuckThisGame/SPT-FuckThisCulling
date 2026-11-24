using System;
using Comfort.Common;
using EFT;
using FuckThisCulling.Engine;
using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling;

/// <summary>
/// The startup timestamps and their debug log lines; the lines are parsed by hand and compared across runs, so the text is fixed.
/// </summary>
/// <remarks>
/// Stamps are <c>Time.realtimeSinceStartupAsDouble</c> seconds, <c>NaN</c> until observed; offsets print relative to the Running observation.
/// Written from the main thread by <c>HiZController</c>; <see cref="ActivationWindowStart"/> feeds <c>RaidState.ActivationReady</c>.
/// </remarks>
internal sealed class StartupTimeline
{
    private readonly PluginSettings _settings;
    private readonly StatusNotice _notice;
    private double _worldSeen = double.NaN;
    private double _running = double.NaN;
    private double _prepStart = double.NaN;
    private double _lootReady = double.NaN;
    private double _cameraActive = double.NaN;
    private double _countdown = double.NaN;
    private double _started = double.NaN;
    private double _prepComplete = double.NaN;
    private double _handoffStart = double.NaN;
    private double _active = double.NaN;
    private bool _handoffLoading;
    private long _handoffClock;
    private bool _stepA;

    /// <summary>Creates the timeline.</summary>
    /// <param name="settings">Source of the Hi-Z enable flag; event lines are logged only while it is on.</param>
    /// <param name="notice">Receives the preparation-complete notice.</param>
    internal StartupTimeline(PluginSettings settings, StatusNotice notice)
    {
        _settings = settings;
        _notice = notice;
    }

    #region Stamps and formatting

    /// <summary>True once a preparation start has been stamped for the current attempt.</summary>
    internal bool HasPreparationStart => !double.IsNaN(_prepStart);

    /// <summary>True once the engine became active for the current attempt.</summary>
    internal bool HasActive => !double.IsNaN(_active);

    /// <summary>True once the first blocking preparation Update (step A) completed for the current attempt. Steps A and B are deliberately separate blocking Updates.</summary>
    internal bool StepAComplete => _stepA;

    /// <summary>
    /// Realtime-since-startup seconds at which the activation window opened: while waiting, the earliest of the countdown and Started observations;
    /// NaN while neither was observed.
    /// </summary>
    internal double ActivationWindowStart => double.IsNaN(_countdown)
        ? _started
        : double.IsNaN(_started)
            ? _countdown
            : Math.Min(_countdown, _started);

    /// <summary>Formats a stamp or duration with one decimal in the invariant culture, as the fixed log lines print it.</summary>
    /// <param name="value">Seconds or milliseconds.</param>
    internal static string StartupNumber(double value) => value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Formats a stamp as <c>+seconds</c> after the Running observation, or <c>n/a</c> when either is unobserved.</summary>
    /// <param name="value">A realtime-since-startup stamp in seconds.</param>
    internal string StartupOffset(double value) => double.IsNaN(value) || double.IsNaN(_running) ? "n/a" : "+" + StartupNumber(value - _running);

    #endregion

    #region Observation

    private void ObserveStartupEvent(ref double stamp, string name, double now)
    {
        if (!double.IsNaN(stamp))
            return;
        stamp = now;
        if (_settings.EnableHiZCulling.Value)
            Log.Debug($"Hi-Z startup event: {name} at {StartupOffset(now)} s after Running (realtime {StartupNumber(now)} s)");
    }

    /// <summary>
    /// Stamps each first-seen startup event (world, Running, loot ready, gameplay camera, countdown screen, Started) and feeds the first gameplay camera to the gate
    /// while no engine exists. Missing optional camera or UI contracts retain the timeout/Started path.
    /// </summary>
    /// <param name="current">The current world; nothing is observed while it is null.</param>
    /// <param name="raid">Raid state reads.</param>
    /// <param name="gate">Receives the gameplay camera observation.</param>
    /// <param name="engineExists">True once an engine is active; the gate camera observation is then skipped.</param>
    internal void ObserveStartup(GameWorld current, RaidState raid, PcGeometryGate gate, bool engineExists)
    {
        if (current == null)
            return;
        double now = Time.realtimeSinceStartupAsDouble;
        ObserveStartupEvent(ref _worldSeen, "GameWorld seen", now);
        // Once Started is stamped the Running/Started reads and the countdown probe can no longer change an answer: after a mid-raid Reset the countdown
        // stamp never comes, so skipping on Started keeps the per-frame probes off for the rest of the raid.
        if (double.IsNaN(_started) &&
            Singleton<AbstractGame>.Instantiated && Singleton<AbstractGame>.Instance != null)
        {
            var status = Singleton<AbstractGame>.Instance.Status;
            if (status == GameStatus.Running)
                ObserveStartupEvent(ref _running, "Status Running", now);
            if (status == GameStatus.Started)
                ObserveStartupEvent(ref _started, "Status Started", now);
        }
        if (double.IsNaN(_lootReady) && raid.LootPreparationReady)
            ObserveStartupEvent(ref _lootReady, "loot ready", now);
        // ActiveRaidCamera only stamps _cameraActive and gates the gate camera feed; once stamped it is only needed while the gate still wants the camera.
        bool feedGate = _settings.EnableHiZCulling.Value && !engineExists;
        if (double.IsNaN(_cameraActive) || feedGate)
        {
            bool gameplayActive = false;
            try
            {
                gameplayActive = RaidState.ActiveRaidCamera(current);
            }
            catch
            {
                // Optional camera contracts retain the timeout/Started path.
            }
            if (gameplayActive)
            {
                ObserveStartupEvent(ref _cameraActive, "gameplay camera active", now);
                if (feedGate && raid.TryPreparationCamera(out var gameplay))
                    gate.ObserveGameplayCamera(gameplay);
            }
        }
        if (double.IsNaN(_countdown) && double.IsNaN(_started))
        {
            try
            {
                if (raid.TryPreparationCamera(out var main) && RaidState.CountdownReady(current, main))
                    ObserveStartupEvent(ref _countdown, "countdown screen", now);
            }
            catch
            {
                // Missing optional UI contracts retain the Started path.
            }
        }
    }

    #endregion

    #region Attempt lifecycle

    /// <summary>Forgets the preparation, handoff and active stamps of one attempt (the raid-level stamps stay).</summary>
    internal void ClearStartupAttempt()
    {
        _prepStart = _prepComplete = _handoffStart = _active = double.NaN;
        _handoffLoading = false;
        _handoffClock = 0;
        _stepA = false;
    }

    /// <summary>Forgets every stamp, including the raid-level ones, when the plugin returns to vanilla.</summary>
    internal void ResetStartupTimeline()
    {
        ClearStartupAttempt();
        _worldSeen = _running = _lootReady = _cameraActive = _countdown = _started = double.NaN;
    }

    /// <summary>Stamps the preparation start.</summary>
    internal void BeginPreparation()
    {
        _prepStart = Time.realtimeSinceStartupAsDouble;
        Log.Debug($"Hi-Z startup event: preparation start at {StartupOffset(_prepStart)} s after Running (realtime {StartupNumber(_prepStart)} s)");
    }

    /// <summary>Marks the first blocking preparation Update (step A) complete.</summary>
    internal void MarkStepAComplete() => _stepA = true;

    /// <summary>
    /// Stamps the handoff start and starts its wall clock. The handoff is blocking; the clock times it in wall milliseconds for step C.
    /// </summary>
    /// <param name="loading">True while the raid is still Running (loading) rather than Started.</param>
    internal void BeginHandoff(bool loading)
    {
        _handoffStart = Time.realtimeSinceStartupAsDouble;
        _handoffClock = System.Diagnostics.Stopwatch.GetTimestamp();
        _handoffLoading = loading;
        Log.Debug($"Hi-Z startup event: handoff start at {StartupOffset(_handoffStart)} s after Running ({(_handoffLoading ? "loading" : "raid")}, blocking)");
    }

    /// <summary>Wall milliseconds since <see cref="BeginHandoff"/>.</summary>
    internal double HandoffElapsedMs() => (System.Diagnostics.Stopwatch.GetTimestamp() - _handoffClock) * 1000d / System.Diagnostics.Stopwatch.Frequency;

    #endregion

    #region Log lines

    /// <summary>
    /// Logs a whole-preparation restart and clears the preparation-complete stamp. The caller clears its own "preparation reported" flag, which belongs to the preparation owner.
    /// </summary>
    /// <param name="reason">Why the preparation restarts.</param>
    /// <param name="preparation">The preparation being abandoned; null prints it as inactive.</param>
    internal void LogStartupRestart(string reason, StartupPreparation preparation)
    {
        Log.Debug(
            $"Hi-Z startup restart: {reason}; redoing phases [all]; progress before restart {preparation?.Phase ?? "inactive"} " +
            $"{StartupNumber(preparation?.Timings.TotalMs ?? 0)} ms; elapsed since Running {StartupOffset(Time.realtimeSinceStartupAsDouble)} s");
        _prepComplete = double.NaN;
    }

    /// <summary>Logs a restart of only the named preparation phases.</summary>
    /// <param name="source">What triggered the restart.</param>
    /// <param name="detail">Trigger detail.</param>
    /// <param name="phases">The phases that are redone.</param>
    /// <param name="phase">The phase in progress before the restart.</param>
    /// <param name="milliseconds">Preparation progress before the restart.</param>
    internal void LogStartupPhaseRestart(string source, string detail, string phases, string phase, double milliseconds)
    {
        Log.Debug($"Hi-Z startup restart: {source} ({detail}); redoing phases [{phases}]; progress before restart {phase} {StartupNumber(milliseconds)} ms");
    }

    /// <summary>Logs the cost of one blocking startup step (A, B or C).</summary>
    /// <param name="step">The step name.</param>
    /// <param name="milliseconds">Wall milliseconds of the step.</param>
    /// <param name="phases">Per-phase totals of the step.</param>
    internal void LogStartupStep(string step, double milliseconds, string phases)
    {
        Log.Debug($"Hi-Z startup step {step}: {StartupNumber(milliseconds)} ms [{phases}] at {StartupOffset(Time.realtimeSinceStartupAsDouble)} s after Running");
    }

    /// <summary>Stamps the preparation-complete time, shows the preparation summary notice and logs the step costs.</summary>
    /// <param name="preparation">The completed preparation; supplies the timings.</param>
    internal void LogStartupPreparationComplete(StartupPreparation preparation)
    {
        _prepComplete = Time.realtimeSinceStartupAsDouble;
        string countdown = double.IsNaN(_countdown) ? "not seen yet" : "seen at " + StartupOffset(_countdown) + " s";
        string started = double.IsNaN(_started) ? "not yet" : "at " + StartupOffset(_started) + " s";
        _notice.Report($"Hi-Z startup: preparation complete at {StartupOffset(_prepComplete)} s after Running " +
            $"({StartupNumber(_prepComplete - _prepStart)} s wall, {StartupNumber(preparation.Timings.TotalMs)} ms CPU, {preparation.Timings.Frames} frames, " +
            $"avg {StartupNumber(preparation.Timings.TotalMs / Math.Max(1, preparation.Timings.Frames))} ms/frame); phases [{preparation.Timings.PhaseTimeline}]; countdown {countdown}; started {started}");
        Log.Debug($"Hi-Z startup step costs: [{preparation.Timings.StepCostSummary}]");
    }

    /// <summary>Stamps the engine-active time and logs the whole startup timeline with the handoff cost.</summary>
    /// <param name="pending">The preparation that was handed off; supplies the handoff timings.</param>
    internal void LogStartupActive(StartupPreparation pending)
    {
        _active = Time.realtimeSinceStartupAsDouble;
        string relative = double.IsNaN(_started) ? "before raid start" : StartupNumber(_active - _started) + " s after raid start";
        Log.Debug($"Hi-Z startup timeline: running={StartupOffset(_running)} s, prepStart={StartupOffset(_prepStart)}, lootReady={StartupOffset(_lootReady)}, " +
            $"cameraActive={StartupOffset(_cameraActive)}, countdown={StartupOffset(_countdown)}, prepComplete={StartupOffset(_prepComplete)}, " +
            $"handoffStart={StartupOffset(_handoffStart)} ({(_handoffLoading ? "loading" : "raid")}), started={StartupOffset(_started)}, active={StartupOffset(_active)}; " +
            $"Hi-Z active {relative}; handoff {StartupNumber(_active - _handoffStart)} s wall, {pending.Timings.HandoffFrames} cursor advances, {StartupNumber(pending.Timings.HandoffCpuMs)} ms CPU");
    }

    #endregion
}
