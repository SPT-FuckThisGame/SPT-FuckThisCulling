using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using BepInEx.Logging;

namespace FuckThisCulling;

// The only place that writes to the BepInEx log. Default output is minimal: the init line, errors, real
// misconfiguration warnings and the one-shot activation summary. Everything else goes through Debug, which
// is gated on the `9. Debug` logging toggle and rate-limited. Every method is a no-op before Init and never throws.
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

    // Called once from Plugin.Awake after the settings are bound.
    internal static void Init(ManualLogSource source, Func<bool> debugEnabled)
    {
        _debugEnabled = debugEnabled;
        _source = source;
    }

    // True while Debug lines are emitted; lets callers skip building an expensive message.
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

    internal static void Info(string message) => Write(LogLevel.Info, message);

    internal static void Warning(string message) => Write(LogLevel.Warning, message);

    internal static void Error(string message) => Write(LogLevel.Error, message);

    internal static void Error(Exception exception) => Write(LogLevel.Error, exception?.ToString());

    // Once per key per process; for silent-catch fallbacks. Use Warning only for real misconfiguration.
    internal static void InfoOnce(string key, string message)
    {
        if (FirstTime(key))
        {
            Write(LogLevel.Info, message);
        }
    }

    internal static void WarningOnce(string key, string message)
    {
        if (FirstTime(key))
        {
            Write(LogLevel.Warning, message);
        }
    }

    // Emitted only while Debug/Logging is on; a global token bucket (20 lines/s, burst 20) drops the excess
    // and reports the dropped count on the next emitted line. Safe from worker threads.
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
}
