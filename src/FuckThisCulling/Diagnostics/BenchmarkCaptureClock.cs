using System;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// Clock of one benchmark capture: a five-second countdown that starts when the configuration menu is closed, then elapsed capture time that
/// excludes the time the menu was open. Menu and capture clocks deliberately use unscaled realtime rather than frame count.
/// </summary>
/// <remarks>
/// The caller supplies <c>now</c> in realtime seconds (<c>Time.realtimeSinceStartupAsDouble</c> in <see cref="Benchmark"/>). Main-thread only.
/// </remarks>
internal sealed class BenchmarkCaptureClock
{
    private double _countdownAt = double.NaN, _startedAt, _pausedAt = double.NaN, _pausedSeconds, _uiUntil;
    /// <summary>True once the countdown has finished; elapsed time counts from that tick.</summary>
    internal bool Ready { get; private set; }
    /// <summary>True while the menu is open after <see cref="Ready"/>; elapsed time is frozen for the duration.</summary>
    internal bool Paused { get; private set; }
    /// <summary>True while the menu is open and for two seconds after it closes (the window in which the progress notice stays visible).</summary>
    internal bool UiOpen { get; private set; }
    /// <summary>Whole seconds left of the countdown; 0 while the menu is open before <see cref="Ready"/> and once the countdown is over.</summary>
    internal int CountdownSeconds { get; private set; }
    /// <summary>Seconds of unpaused capture time since <see cref="Ready"/>; 0 before it. Frozen at the pause instant while <see cref="Paused"/>.</summary>
    /// <param name="now">Current realtime in seconds.</param>
    internal double Elapsed(double now) => Ready ? Math.Max(0, (Paused ? _pausedAt : now) - _startedAt - _pausedSeconds) : 0;
    /// <summary>
    /// Advances the countdown, pause and UI-visibility state. Opening the menu before <see cref="Ready"/> restarts the countdown; after it, the menu pauses elapsed time.
    /// </summary>
    /// <param name="now">Current realtime in seconds.</param>
    /// <param name="menuOpen">Whether the configuration menu is open.</param>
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
