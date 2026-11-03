using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using FuckThisCulling.Diagnostics;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// Phase, step and handoff timings of one <see cref="StartupPreparation"/>. The preparation owns the phase name and is the only writer;
/// the controller, the startup timeline and the engine commit read the totals and formatted summaries. Nothing here touches the engine:
/// the registration total the engine reports at commit is returned by <see cref="RegistrationMs"/> and passed in, never written into engine fields.
/// Main thread only.
/// </summary>
internal sealed class PreparationTimings
{
    /// <summary>One phase entry of the timeline: wall-clock span, accumulated CPU time and the preparation frames it was open in.</summary>
    private sealed class PhaseTiming
    {
        /// <summary>The phase name, the key of the per-phase totals.</summary>
        internal string Name;

        /// <summary>The <c>Time.realtimeSinceStartupAsDouble</c> second the entry opened.</summary>
        internal double Started;

        /// <summary>The <c>Time.realtimeSinceStartupAsDouble</c> second the entry closed; equal to <see cref="Started"/> while open.</summary>
        internal double Ended;

        /// <summary>CPU milliseconds charged to this entry.</summary>
        internal double CpuMs;

        /// <summary>Distinct preparation frames this entry was open in.</summary>
        internal int Frames;

        /// <summary>The <see cref="PreparationTimings.Frames"/> value last counted into <see cref="Frames"/>, so a frame is charged once; -1 before the first.</summary>
        internal int LastFrame = -1;
    }

    private readonly List<PhaseTiming> _phaseTimeline = [];
    private readonly Dictionary<string, double> _phaseTimes = [];
    private readonly Dictionary<string, double> _reportedPhaseTimes = [];
    private readonly Dictionary<string, StepCostHistogram> _stepCosts = [];
    private readonly List<string> _stepCostOrder = [];
    private readonly Dictionary<string, double> _handoffTimes = [];
    private PhaseTiming _currentTiming;
    private long _phaseCpuStart;

    #region Counters

    /// <summary>The current phase name. Starts at <c>Map</c>.</summary>
    internal string Phase { get; private set; } = "Map";

    /// <summary>Preparation frames advanced so far.</summary>
    internal int Frames { get; private set; }

    /// <summary>Total CPU milliseconds spent inside <see cref="StartupPreparation.Advance"/>.</summary>
    internal double TotalMs { get; private set; }

    /// <summary>Handoff cursor advances, including the blocking pause/drain frame.</summary>
    internal int HandoffFrames { get; private set; }

    /// <summary>The candidate count captured when the handoff began.</summary>
    internal int HandoffCandidateCount { get; private set; }

    /// <summary>Total CPU milliseconds of all handoff frames.</summary>
    internal double HandoffCpuMs { get; private set; }

    /// <summary>The longest single handoff frame in milliseconds.</summary>
    internal double HandoffMaxFrameMs { get; private set; }

    #endregion

    #region Phase accounting

    /// <summary>
    /// Switches the current phase. Closes the running phase entry, and opens a new timeline entry unless a handoff is running
    /// (handoff phases are accounted by <see cref="AddHandoffTime"/> instead). Re-entering the current phase is a no-op while its entry is open.
    /// </summary>
    /// <param name="value">The phase to enter.</param>
    /// <param name="handoff">True while the handoff runs; the new phase then gets no timeline entry.</param>
    internal void EnterPhase(string value, bool handoff)
    {
        if (Phase == value && _currentTiming != null)
            return;
        double now = Time.realtimeSinceStartupAsDouble;
        FinishPhase(now);
        Phase = value;
        if (handoff)
            return;
        _currentTiming = new PhaseTiming { Name = value, Started = now, Ended = now };
        _phaseTimeline.Add(_currentTiming);
        CountPhaseFrame();
    }

    /// <summary>Starts one preparation frame at the given timestamp. Returns whether a phase entry is open and has been charged the frame.</summary>
    internal bool BeginFrame(long start)
    {
        Frames++;
        _phaseCpuStart = start;
        if (_currentTiming == null)
            return false;
        CountPhaseFrame();
        return true;
    }

    /// <summary>Records one finished step: its cost into the current phase's histogram, then the CPU accounting of the current phase.</summary>
    internal void EndStep(long stepStart)
    {
        double stepMs = (Stopwatch.GetTimestamp() - stepStart) * 1000d / Stopwatch.Frequency;
        if (!_stepCosts.TryGetValue(Phase, out var cost))
        {
            cost = new StepCostHistogram();
            _stepCosts.Add(Phase, cost);
            _stepCostOrder.Add(Phase);
        }
        cost.Add(stepMs);
        AccountPhaseCpu();
    }

    /// <summary>Ends one preparation frame: adds its CPU time to <see cref="TotalMs"/> and stops phase CPU accounting.</summary>
    internal void EndFrame(long start)
    {
        TotalMs += (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
        _phaseCpuStart = 0;
    }

    /// <summary>Closes the open phase entry at <paramref name="now"/> after charging its pending CPU time.</summary>
    internal void FinishPhase(double now)
    {
        AccountPhaseCpu();
        if (_currentTiming != null)
        {
            _currentTiming.Ended = now;
            _currentTiming = null;
        }
    }

    /// <summary>Closes the open phase entry and stops CPU accounting (cancel and commit).</summary>
    internal void Stop()
    {
        FinishPhase(Time.realtimeSinceStartupAsDouble);
        _phaseCpuStart = 0;
    }

    private void CountPhaseFrame()
    {
        if (_currentTiming != null && _currentTiming.LastFrame != Frames)
        {
            _currentTiming.LastFrame = Frames;
            _currentTiming.Frames++;
        }
    }

    private void AccountPhaseCpu()
    {
        long now = Stopwatch.GetTimestamp();
        if (_phaseCpuStart != 0 && _currentTiming != null)
        {
            double elapsed = (now - _phaseCpuStart) * 1000d / Stopwatch.Frequency;
            _currentTiming.CpuMs += elapsed;
            _phaseTimes.TryGetValue(_currentTiming.Name, out double previous);
            _phaseTimes[_currentTiming.Name] = previous + elapsed;
        }
        if (_phaseCpuStart != 0)
            _phaseCpuStart = now;
    }

    private double PhaseMs(string phase) => _phaseTimes.TryGetValue(phase, out double elapsed) ? elapsed : 0d;

    /// <summary>
    /// The registration total the engine reports at commit: the CPU time of the discovery, coverage, storage, shadow-topology, audit and GPU phases.
    /// The caller snapshots it at the point the engine finished building, and hands it to the engine commit.
    /// </summary>
    internal double RegistrationMs()
    {
        double discovery = PhaseMs("Ambient") + PhaseMs("Candidates");
        double coverage = PhaseMs("Coverage");
        double bounds = PhaseMs("Storage");
        double shadow = PhaseMs("ShadowTopology");
        double audit = PhaseMs("Audit");
        double gpu = PhaseMs("GPU");
        return discovery + coverage + bounds + shadow + audit + gpu;
    }

    #endregion

    #region Handoff accounting

    /// <summary>Starts handoff accounting for <paramref name="candidates"/> prepared candidates.</summary>
    internal void BeginHandoff(int candidates)
    {
        HandoffCandidateCount = candidates;
        HandoffFrames = 1;
    }

    /// <summary>Counts one more handoff cursor advance.</summary>
    internal void CountHandoffFrame() => HandoffFrames++;

    /// <summary>Charges one finished handoff frame. <paramref name="atomic"/> names the blocking step the frame consisted of, or null.</summary>
    internal void AccountHandoffFrame(long start, string atomic)
    {
        double elapsed = (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
        HandoffCpuMs += elapsed;
        HandoffMaxFrameMs = Math.Max(HandoffMaxFrameMs, elapsed);
        if (atomic != null)
            AddHandoffTime(atomic, elapsed);
    }

    /// <summary>Adds <paramref name="elapsed"/> milliseconds to a handoff step's total.</summary>
    internal void AddHandoffTime(string step, double elapsed) => _handoffTimes[step] = HandoffMs(step) + elapsed;

    private double HandoffMs(string step) => _handoffTimes.TryGetValue(step, out double value) ? value : 0d;

    #endregion

    #region Formatted summaries

    /// <summary>The handoff step totals, in fixed step order.</summary>
    internal string HandoffTotals
    {
        get
        {
            var text = new StringBuilder();
            foreach (string step in new[] { "PauseDrain", "GateTopology", "GPU", "Snapshot", "Lights", "ReconcileSeed", "ShadowTopology", "ShadowFinalize", "Commit" })
            {
                if (text.Length > 0)
                    text.Append(", ");
                text.Append(step).Append('=').Append(HandoffMs(step).ToString("F1"));
            }
            return text.ToString();
        }
    }

    /// <summary>Every phase entry as wall seconds, CPU milliseconds and frames, in the order the phases ran.</summary>
    internal string PhaseTimeline
    {
        get
        {
            var text = new StringBuilder();
            foreach (var item in _phaseTimeline)
            {
                if (text.Length > 0)
                    text.Append(", ");
                double end = ReferenceEquals(item, _currentTiming) ? Time.realtimeSinceStartupAsDouble : item.Ended;
                text.Append(item.Name).Append('=').Append(StartupTimeline.StartupNumber(end - item.Started)).Append(" s/")
                    .Append(StartupTimeline.StartupNumber(item.CpuMs)).Append(" ms/").Append(item.Frames).Append('f');
            }
            return text.ToString();
        }
    }

    /// <summary>The per-phase CPU time accumulated since the previous call, then marks it reported.</summary>
    internal string TakeStepPhaseTotals()
    {
        var text = new StringBuilder();
        foreach (var item in _phaseTimes)
        {
            _reportedPhaseTimes.TryGetValue(item.Key, out double previous);
            double delta = item.Value - previous;
            _reportedPhaseTimes[item.Key] = item.Value;
            if (delta <= 0)
                continue;
            if (text.Length > 0)
                text.Append(", ");
            text.Append(item.Key).Append('=').Append(StartupTimeline.StartupNumber(delta));
        }
        return text.ToString();
    }

    /// <summary>The cumulative per-phase CPU milliseconds.</summary>
    internal string PhaseTotals
    {
        get
        {
            var text = new StringBuilder();
            foreach (var item in _phaseTimes)
            {
                if (text.Length > 0)
                    text.Append(", ");
                text.Append(item.Key).Append('=').Append(item.Value.ToString("F1"));
            }
            return text.ToString();
        }
    }

    /// <summary>Per-phase step cost distribution: count, total, p50/p95/p99 and maximum.</summary>
    internal string StepCostSummary
    {
        get
        {
            var text = new StringBuilder();
            foreach (string phase in _stepCostOrder)
            {
                var cost = _stepCosts[phase];
                if (text.Length > 0)
                    text.Append("; ");
                text.Append(phase).Append("=n:").Append(cost.Count).Append(" total:").Append(cost.TotalMs.ToString("F1"))
                    .Append(" p50:").Append(cost.PercentileMs(.5d).ToString("F3")).Append(" p95:").Append(cost.PercentileMs(.95d).ToString("F3"))
                    .Append(" p99:").Append(cost.PercentileMs(.99d).ToString("F3")).Append(" max:").Append(cost.MaxMs.ToString("F3"));
            }
            return text.ToString();
        }
    }

    #endregion
}
