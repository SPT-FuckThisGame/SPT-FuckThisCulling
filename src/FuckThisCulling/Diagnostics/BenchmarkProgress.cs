using System;
using System.Globalization;

namespace FuckThisCulling.Diagnostics;

internal static class BenchmarkProgress
{
    private static string Seconds(double seconds) => Math.Max(0, (int)Math.Floor(seconds)).ToString(CultureInfo.InvariantCulture);
    internal static string Matched(string label, int ordinal, int total, double elapsed, int duration, int warmup)
    {
        bool warming = elapsed < warmup;
        return "arm " + label + " (" + ordinal.ToString(CultureInfo.InvariantCulture) + "/" + total.ToString(CultureInfo.InvariantCulture) + ") " +
            (warming ? "warm-up " : "") + Seconds(Math.Min(elapsed, warming ? warmup : duration)) + "/" +
            (warming ? warmup : duration).ToString(CultureInfo.InvariantCulture) + " s";
    }
    internal static string Plain(double elapsed, int rows) => "Capturing: " + Seconds(elapsed) + " s, " + rows.ToString(CultureInfo.InvariantCulture) + " rows";
    internal static string Waiting(string label) => "waiting for " + (label.StartsWith("D", StringComparison.Ordinal) ? "Hi-Z" : "vanilla") + " activation for " + label;
    internal static string Countdown(int seconds) => "closing menu detected, starting in " + seconds.ToString(CultureInfo.InvariantCulture) + "…";
    internal static string Finished(double elapsed, string file, string reason, bool complete)
    {
        int seconds = Math.Max(0, (int)Math.Floor(elapsed));
        return (complete
            ? "done in " + (seconds / 60).ToString(CultureInfo.InvariantCulture) + "m" + (seconds % 60).ToString("D2", CultureInfo.InvariantCulture) + "s"
            : "aborted: " + reason) + "; saved " + file;
    }
}
