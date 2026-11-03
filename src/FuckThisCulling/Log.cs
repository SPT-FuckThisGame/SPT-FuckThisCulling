using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using BepInEx.Logging;

namespace FuckThisCulling;

/// <summary>
/// The only place that writes to the BepInEx log. Default output is minimal: the init line, errors, real
/// misconfiguration warnings and the one-shot activation summary. Everything else goes through <see cref="Debug"/>, which
/// is gated on the <c>9. Debug</c> logging toggle and rate-limited.
/// </summary>
/// <remarks>
/// Every method is a no-op before <see cref="Init"/> and never throws.
/// </remarks>
internal static class Log
{
    private const double DebugLinesPerSecond = 20d;
    private const double DebugBurstLines = 20d;

    private static readonly object DebugGate = new();
    private static readonly ConcurrentDictionary<string, byte> OnceKeys = new();

    private static ManualLogSource _source;
    private static Func<bool> _debugEnabled;
    private static double _debugTokens = DebugBurstLines;
    private static long _debugLastTicks;
    private static int _debugDropped;

    #region Setup

    /// <summary>
    /// Binds the log source and the debug-toggle probe. Called once from <c>Plugin.Awake</c> after the settings are bound.
    /// </summary>
    /// <param name="source">The plugin's BepInEx log source.</param>
    /// <param name="debugEnabled">Reads the live <c>9. Debug</c> logging toggle; a throwing probe counts as off.</param>
    internal static void Init(ManualLogSource source, Func<bool> debugEnabled)
    {
        _debugEnabled = debugEnabled;
        _source = source;
    }

    /// <summary>
    /// True while <see cref="Debug"/> lines are emitted; lets callers skip building an expensive message. False before <see cref="Init"/>
    /// and when the toggle probe throws.
    /// </summary>
    internal static bool DebugEnabled
    {
        get
        {
            try
            {
                return _source != null && _debugEnabled != null && _debugEnabled();
            }
            catch
            {
                return false;
            }
        }
    }

    #endregion

    #region Levels

    /// <summary>Default-level line; reserve for the init line and the one-shot activation summary.</summary>
    /// <param name="message">The line to write.</param>
    internal static void Info(string message) => Write(LogLevel.Info, message);

    /// <summary>Real-misconfiguration warning; always written, not rate-limited.</summary>
    /// <param name="message">The line to write.</param>
    internal static void Warning(string message) => Write(LogLevel.Warning, message);

    /// <summary>Error line; always written, not rate-limited.</summary>
    /// <param name="message">The line to write.</param>
    internal static void Error(string message) => Write(LogLevel.Error, message);

    /// <summary>Error line carrying the full exception text, stack trace included.</summary>
    /// <param name="exception">The exception to log.</param>
    internal static void Error(Exception exception) => Write(LogLevel.Error, exception?.ToString());

    /// <summary>
    /// Info line emitted once per key per process; for silent-catch fallbacks. Use <see cref="Warning"/> only for real misconfiguration.
    /// </summary>
    /// <param name="key">Process-wide identity of the line; a null key never emits.</param>
    /// <param name="message">The line to write on the first call for <paramref name="key"/>.</param>
    internal static void InfoOnce(string key, string message)
    {
        if (FirstTime(key))
        {
            Write(LogLevel.Info, message);
        }
    }

    /// <summary>Warning line emitted once per key per process.</summary>
    /// <param name="key">Process-wide identity of the line; a null key never emits.</param>
    /// <param name="message">The line to write on the first call for <paramref name="key"/>.</param>
    internal static void WarningOnce(string key, string message)
    {
        if (FirstTime(key))
        {
            Write(LogLevel.Warning, message);
        }
    }

    #endregion

    #region Debug output

    /// <summary>
    /// Emitted only while <see cref="DebugEnabled"/>; a global token bucket (20 lines/s, burst 20) drops the excess
    /// and reports the dropped count on the next emitted line. Safe from worker threads.
    /// </summary>
    /// <param name="message">The line to write; a null message is ignored.</param>
    internal static void Debug(string message)
    {
        try
        {
            var source = _source;
            if (source == null || message == null || !DebugEnabled)
            {
                return;
            }

            int dropped;
            lock (DebugGate)
            {
                var now = Stopwatch.GetTimestamp();
                if (_debugLastTicks != 0)
                {
                    var refill = (now - _debugLastTicks) * DebugLinesPerSecond / Stopwatch.Frequency;
                    _debugTokens = Math.Min(DebugBurstLines, _debugTokens + refill);
                }

                _debugLastTicks = now;
                if (_debugTokens < 1d)
                {
                    _debugDropped++;
                    return;
                }

                _debugTokens -= 1d;
                dropped = _debugDropped;
                _debugDropped = 0;
            }

            if (dropped > 0)
            {
                source.LogInfo("[debug] (" + dropped + " debug lines dropped by the rate limit)");
            }

            source.LogInfo("[debug] " + message);
        }
        catch
        {
            // Logging must never take the plugin down.
        }
    }

    #endregion

    #region Writing

    private static bool FirstTime(string key)
    {
        try
        {
            return key != null && OnceKeys.TryAdd(key, 0);
        }
        catch
        {
            return false;
        }
    }

    private static void Write(LogLevel level, string message)
    {
        try
        {
            _source?.Log(level, message);
        }
        catch
        {
            // Logging must never take the plugin down.
        }
    }

    #endregion
}
