using System;
using System.Collections.Generic;
using System.Globalization;

namespace FuckThisCulling.Diagnostics;

// Pure clock/state model: labels are allocated once, never by the frame sampler.
internal sealed class MatchedArmSchedule
{
    internal readonly struct ArmWindow
    {
        internal readonly string Label;
        internal readonly double Start, WarmupEnd, End;
        internal readonly bool Completed, Paused;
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
    internal readonly List<ArmWindow> Windows;
    private readonly string[] _labels;
    private int _index;
    private double _startedAt, _pausedAt = double.NaN;
    private double _openStart, _openWarmupEnd = double.NaN;
    private bool _openPaused;
    internal int ArmSeconds { get; }
    internal int WarmupSeconds { get; }
    internal int Repeats { get; }
    internal string Schedule { get; }
    internal bool Running { get; private set; }
    internal bool Complete => _index == _labels.Length;
    internal TestMode Target => Complete || _index % 4 == 0 || _index % 4 == 3 ? TestMode.A : TestMode.D;
    internal string Label => Complete ? "" : _labels[_index];
    internal string PreviousLabel => _index == 0 ? "" : _labels[_index - 1];
    internal int Ordinal => _index + 1;
    internal int Count => _labels.Length;
    internal MatchedArmSchedule(int armSeconds, int warmupSeconds, int repeats)
    {
        ArmSeconds = Math.Max(10, Math.Min(600, armSeconds));
        WarmupSeconds = Math.Max(0, Math.Min(ArmSeconds, Math.Min(120, warmupSeconds)));
        Repeats = Math.Max(1, Math.Min(10, repeats));
        _labels = new string[Repeats * 4];
        Windows = new List<ArmWindow>(_labels.Length * 2);
        for (int i = 0; i < _labels.Length; i++)
            _labels[i] = (i % 4 == 0 || i % 4 == 3 ? "A" : "D") + (i / 4 * 2 + (i % 4 == 0 || i % 4 == 1 ? 1 : 2)).ToString(CultureInfo.InvariantCulture);
        Schedule = string.Join(",", _labels);
    }
    internal double Elapsed(double now) => Running ? Math.Max(0, (double.IsNaN(_pausedAt) ? now : _pausedAt) - _startedAt) : 0;
    internal bool Warmup(double now) => Running && Elapsed(now) < WarmupSeconds;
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
