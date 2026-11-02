using System;

namespace FuckThisCulling.Diagnostics;

// Menu and capture clocks deliberately use unscaled realtime rather than frame count.
internal sealed class BenchmarkCaptureClock
{
    private double _countdownAt = double.NaN, _startedAt, _pausedAt = double.NaN, _pausedSeconds, _uiUntil;
    internal bool Ready { get; private set; }
    internal bool Paused { get; private set; }
    internal bool UiOpen { get; private set; }
    internal int CountdownSeconds { get; private set; }
    internal double Elapsed(double now) => Ready ? Math.Max(0, (Paused ? _pausedAt : now) - _startedAt - _pausedSeconds) : 0;
    internal void Tick(double now, bool menuOpen)
    {
        if (!Ready)
        {
            if (menuOpen)
            {
                _countdownAt = double.NaN;
                CountdownSeconds = 0;
                return;
            }
            if (double.IsNaN(_countdownAt))
                _countdownAt = now;
            CountdownSeconds = (int)Math.Max(0, Math.Ceiling(5 - (now - _countdownAt)));
            if (CountdownSeconds > 0)
                return;
            Ready = true;
            _startedAt = now;
        }
        if (menuOpen && !Paused)
        {
            _pausedAt = now;
            Paused = true;
        }
        else if (!menuOpen && Paused)
        {
            _pausedSeconds += now - _pausedAt;
            Paused = false;
            _uiUntil = now + 2;
        }
        UiOpen = menuOpen || now < _uiUntil;
    }
}
