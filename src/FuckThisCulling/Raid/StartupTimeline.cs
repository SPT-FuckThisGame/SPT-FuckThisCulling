using System;
using Comfort.Common;
using EFT;
using FuckThisCulling.Engine;
using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling;

// The startup timestamps and their debug log lines; the lines are parsed by hand and compared across runs, so the text is fixed.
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

    internal StartupTimeline(PluginSettings settings, StatusNotice notice)
    {
        _settings = settings;
        _notice = notice;
    }

    internal bool HasPreparationStart => !double.IsNaN(_prepStart);

    internal bool HasActive => !double.IsNaN(_active);

    internal bool StepAComplete => _stepA;

    // While waiting, the earliest of the countdown and Started observations opens the activation window.
    internal double ActivationWindowStart => double.IsNaN(_countdown)
        ? _started
        : double.IsNaN(_started)
            ? _countdown
            : Math.Min(_countdown, _started);

    internal static string StartupNumber(double value) => value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);

    internal string StartupOffset(double value) => double.IsNaN(value) || double.IsNaN(_running) ? "n/a" : "+" + StartupNumber(value - _running);

    private void ObserveStartupEvent(ref double stamp, string name, double now)
    {
        if (!double.IsNaN(stamp))
            return;
        stamp = now;
        if (_settings.EnableHiZCulling.Value)
            Log.Debug($"Hi-Z startup event: {name} at {StartupOffset(now)} s after Running (realtime {StartupNumber(now)} s)");
    }

    internal void ObserveStartup(GameWorld current, RaidState raid, PcGeometryGate gate, bool engineExists)
    {
        if (current == null)
            return;
        double now = Time.realtimeSinceStartupAsDouble;
        ObserveStartupEvent(ref _worldSeen, "GameWorld seen", now);
        if ((double.IsNaN(_running) || double.IsNaN(_started)) &&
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
            if (_settings.EnableHiZCulling.Value && !engineExists && raid.TryPreparationCamera(out var gameplay))
                gate.ObserveGameplayCamera(gameplay);
        }
        if (double.IsNaN(_countdown))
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

    internal void ClearStartupAttempt()
    {
        _prepStart = _prepComplete = _handoffStart = _active = double.NaN;
        _handoffLoading = false;
        _handoffClock = 0;
        _stepA = false;
    }

    internal void ResetStartupTimeline()
    {
        ClearStartupAttempt();
        _worldSeen = _running = _lootReady = _cameraActive = _countdown = _started = double.NaN;
    }

    internal void BeginPreparation()
    {
        _prepStart = Time.realtimeSinceStartupAsDouble;
        Log.Debug($"Hi-Z startup event: preparation start at {StartupOffset(_prepStart)} s after Running (realtime {StartupNumber(_prepStart)} s)");
    }

    internal void MarkStepAComplete() => _stepA = true;

    // The handoff is blocking; the clock times it in wall milliseconds for step C.
    internal void BeginHandoff(bool loading)
    {
        _handoffStart = Time.realtimeSinceStartupAsDouble;
        _handoffClock = System.Diagnostics.Stopwatch.GetTimestamp();
        _handoffLoading = loading;
        Log.Debug($"Hi-Z startup event: handoff start at {StartupOffset(_handoffStart)} s after Running ({(_handoffLoading ? "loading" : "raid")}, blocking)");
    }

    internal double HandoffElapsedMs() => (System.Diagnostics.Stopwatch.GetTimestamp() - _handoffClock) * 1000d / System.Diagnostics.Stopwatch.Frequency;

    // The caller clears its own "preparation reported" flag, which belongs to the preparation owner.
    internal void LogStartupRestart(string reason, StartupPreparation preparation)
    {
        Log.Debug(
            $"Hi-Z startup restart: {reason}; redoing phases [all]; progress before restart {preparation?.Phase ?? "inactive"} " +
            $"{StartupNumber(preparation?.Timings.TotalMs ?? 0)} ms; elapsed since Running {StartupOffset(Time.realtimeSinceStartupAsDouble)} s");
        _prepComplete = double.NaN;
    }

    internal void LogStartupPhaseRestart(string source, string detail, string phases, string phase, double milliseconds)
    {
        Log.Debug($"Hi-Z startup restart: {source} ({detail}); redoing phases [{phases}]; progress before restart {phase} {StartupNumber(milliseconds)} ms");
    }

    internal void LogStartupStep(string step, double milliseconds, string phases)
    {
        Log.Debug($"Hi-Z startup step {step}: {StartupNumber(milliseconds)} ms [{phases}] at {StartupOffset(Time.realtimeSinceStartupAsDouble)} s after Running");
    }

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

    internal void LogStartupActive(StartupPreparation pending)
    {
        _active = Time.realtimeSinceStartupAsDouble;
        string relative = double.IsNaN(_started) ? "before raid start" : StartupNumber(_active - _started) + " s after raid start";
        Log.Debug($"Hi-Z startup timeline: running={StartupOffset(_running)} s, prepStart={StartupOffset(_prepStart)}, lootReady={StartupOffset(_lootReady)}, " +
            $"cameraActive={StartupOffset(_cameraActive)}, countdown={StartupOffset(_countdown)}, prepComplete={StartupOffset(_prepComplete)}, " +
            $"handoffStart={StartupOffset(_handoffStart)} ({(_handoffLoading ? "loading" : "raid")}), started={StartupOffset(_started)}, active={StartupOffset(_active)}; " +
            $"Hi-Z active {relative}; handoff {StartupNumber(_active - _handoffStart)} s wall, {pending.Timings.HandoffFrames} cursor advances, {StartupNumber(pending.Timings.HandoffCpuMs)} ms CPU");
    }
}
