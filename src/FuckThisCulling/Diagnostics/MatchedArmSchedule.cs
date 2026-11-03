using System;
using System.Collections.Generic;
using System.Globalization;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// Clock/state model of a matched benchmark run: <see cref="Repeats"/> blocks of four arms in the fixed order A, D, D, A, labelled
/// A1, D1, D2, A2, A3, D3, D4, A4 and so on. Pure clock/state: labels are allocated once, never by the frame sampler.
/// </summary>
/// <remarks>
/// The caller supplies <c>now</c> in realtime seconds. Ended arm windows, completed or aborted, are kept in <see cref="Windows"/> for the arms sidecar. Main-thread only.
/// </remarks>
internal sealed class MatchedArmSchedule
{
    /// <summary>One ended arm: its label, start, warm-up end (NaN when the warm-up never ended), end, whether it ran its full length and whether it was ever paused.</summary>
    internal readonly struct ArmWindow
    {
        /// <summary>Arm label, for example <c>D1</c>.</summary>
        internal readonly string Label;
        /// <summary>Start, warm-up end (NaN when never reached) and end of the window in the caller's realtime seconds.</summary>
        internal readonly double Start, WarmupEnd, End;
        /// <summary><c>Completed</c> is true when the arm ran its full length; <c>Paused</c> is true when it was paused at any point.</summary>
        internal readonly bool Completed, Paused;
        /// <summary>Records one ended arm window.</summary>
        internal ArmWindow(string label, double start, double warmupEnd, double end, bool completed, bool paused)
        {
            Label = label;
            Start = start;
            WarmupEnd = warmupEnd;
            End = end;
            Completed = completed;
            Paused = paused;
        }
    }
    /// <summary>Every arm window ended so far, in order, completed or aborted.</summary>
    internal readonly List<ArmWindow> Windows;
    private readonly string[] _labels;
    private int _index;
    private double _startedAt, _pausedAt = double.NaN;
    private double _openStart, _openWarmupEnd = double.NaN;
    private bool _openPaused;
    /// <summary>Length of each arm in seconds, clamped to 10-600.</summary>
    internal int ArmSeconds { get; }
    /// <summary>Warm-up at the start of each arm in seconds, clamped to 0 to the smaller of <see cref="ArmSeconds"/> and 120.</summary>
    internal int WarmupSeconds { get; }
    /// <summary>Number of four-arm blocks, clamped to 1-10.</summary>
    internal int Repeats { get; }
    /// <summary>Comma-joined arm labels in schedule order, written to the benchmark metadata.</summary>
    internal string Schedule { get; }
    /// <summary>True while an arm window is open.</summary>
    internal bool Running { get; private set; }
    /// <summary>True once every arm has ended.</summary>
    internal bool Complete => _index == _labels.Length;
    /// <summary>Mode the current arm needs: A for the first and last arm of each block, D for the middle two, and A once <see cref="Complete"/>.</summary>
    internal TestMode Target => Complete || _index % 4 == 0 || _index % 4 == 3 ? TestMode.A : TestMode.D;
    /// <summary>Label of the current arm; empty once <see cref="Complete"/>.</summary>
    internal string Label => Complete ? "" : _labels[_index];
    /// <summary>Label of the arm before the current one; empty at the first arm.</summary>
    internal string PreviousLabel => _index == 0 ? "" : _labels[_index - 1];
    /// <summary>One-based position of the current arm.</summary>
    internal int Ordinal => _index + 1;
    /// <summary>Number of arms in the schedule (<see cref="Repeats"/> times four).</summary>
    internal int Count => _labels.Length;
    /// <summary>Builds the schedule; every argument is clamped into the range documented on its property.</summary>
    /// <param name="armSeconds">Arm length, see <see cref="ArmSeconds"/>.</param>
    /// <param name="warmupSeconds">Warm-up length, see <see cref="WarmupSeconds"/>.</param>
    /// <param name="repeats">Block count, see <see cref="Repeats"/>.</param>
    internal MatchedArmSchedule(int armSeconds, int warmupSeconds, int repeats)
    {
        ArmSeconds = Math.Max(10, Math.Min(600, armSeconds));
        WarmupSeconds = Math.Max(0, Math.Min(ArmSeconds, Math.Min(120, warmupSeconds)));
        Repeats = Math.Max(1, Math.Min(10, repeats));
        _labels = new string[Repeats * 4];
        Windows = new List<ArmWindow>(_labels.Length * 2);
        for (int i = 0; i < _labels.Length; i++)
            _labels[i] = (i % 4 is 0 or 3 ? "A" : "D") + (i / 4 * 2 + (i % 4 is 0 or 1 ? 1 : 2)).ToString(CultureInfo.InvariantCulture);
        Schedule = string.Join(",", _labels);
    }
    /// <summary>Seconds of unpaused time in the open arm; 0 when none is open. Frozen at the pause instant while paused.</summary>
    /// <param name="now">Current realtime in seconds.</param>
    internal double Elapsed(double now) => Running ? Math.Max(0, (double.IsNaN(_pausedAt) ? now : _pausedAt) - _startedAt) : 0;
    /// <summary>True while the open arm is still inside its warm-up.</summary>
    /// <param name="now">Current realtime in seconds.</param>
    internal bool Warmup(double now) => Running && Elapsed(now) < WarmupSeconds;
    /// <summary>
    /// Advances the open arm. An arm opens on the first tick with its target active and not paused; losing the target ends it incomplete;
    /// pausing freezes its elapsed time and marks the window paused; reaching <see cref="ArmSeconds"/> ends it complete and moves to the next arm.
    /// </summary>
    /// <param name="now">Current realtime in seconds.</param>
    /// <param name="targetActive">Whether the mode required by <see cref="Target"/> is currently active.</param>
    /// <param name="paused">Whether the capture is paused (configuration menu open).</param>
    /// <returns>True when the arm completed on this tick and <see cref="Label"/> now names the next arm.</returns>
    internal bool Tick(double now, bool targetActive, bool paused)
    {
        if (Complete)
            return false;
        if (!targetActive)
        {
            Close(now);
            return false;
        }
        if (!Running)
        {
            if (paused)
                return false;
            _startedAt = now;
            Running = true;
            _pausedAt = double.NaN;
            _openStart = now;
            _openWarmupEnd = double.NaN;
            _openPaused = false;
        }
        if (paused)
        {
            _openPaused = true;
            if (double.IsNaN(_pausedAt))
                _pausedAt = now;
            return false;
        }
        if (!double.IsNaN(_pausedAt))
        {
            _startedAt += now - _pausedAt;
            _pausedAt = double.NaN;
        }
        if (double.IsNaN(_openWarmupEnd) && Elapsed(now) >= WarmupSeconds)
            _openWarmupEnd = now;
        if (Elapsed(now) < ArmSeconds)
            return false;
        EndWindow(now, true);
        _index++;
        return true;
    }
    /// <summary>Ends the open arm, if any, as incomplete.</summary>
    /// <param name="now">Current realtime in seconds.</param>
    internal void Close(double now)
    {
        if (Running)
            EndWindow(now, false);
    }
    private void EndWindow(double now, bool completed)
    {
        Windows.Add(new ArmWindow(Label, _openStart, _openWarmupEnd, now, completed, _openPaused));
        Running = false;
        _pausedAt = double.NaN;
    }
}
