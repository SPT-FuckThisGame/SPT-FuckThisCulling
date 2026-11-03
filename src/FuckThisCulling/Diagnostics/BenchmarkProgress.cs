using System;
using System.Globalization;

namespace FuckThisCulling.Diagnostics;

/// <summary>Status-line text of the benchmark progress notice. Pure formatting: whole seconds, invariant culture.</summary>
internal static class BenchmarkProgress
{
    private static string Seconds(double seconds) => Math.Max(0, (int)Math.Floor(seconds)).ToString(CultureInfo.InvariantCulture);
    /// <summary>Progress of one arm of a matched run: warm-up seconds against the warm-up length, then arm seconds against the arm length.</summary>
    /// <param name="label">Arm label, for example <c>A1</c>.</param>
    /// <param name="ordinal">One-based position of the arm in the schedule.</param>
    /// <param name="total">Number of arms in the schedule.</param>
    /// <param name="elapsed">Seconds elapsed in the arm.</param>
    /// <param name="duration">Arm length in seconds.</param>
    /// <param name="warmup">Warm-up length in seconds.</param>
    internal static string Matched(string label, int ordinal, int total, double elapsed, int duration, int warmup)
    {
        bool warming = elapsed < warmup;
        return "arm " + label + " (" + ordinal.ToString(CultureInfo.InvariantCulture) + "/" + total.ToString(CultureInfo.InvariantCulture) + ") " +
            (warming ? "warm-up " : "") + Seconds(Math.Min(elapsed, warming ? warmup : duration)) + "/" +
            (warming ? warmup : duration).ToString(CultureInfo.InvariantCulture) + " s";
    }
    /// <summary>Progress of an unscheduled capture.</summary>
    /// <param name="elapsed">Seconds elapsed since capture start.</param>
    /// <param name="rows">Number of sampled rows.</param>
    internal static string Plain(double elapsed, int rows) => "Capturing: " + Seconds(elapsed) + " s, " + rows.ToString(CultureInfo.InvariantCulture) + " rows";
    /// <summary>Notice shown while a matched arm waits for its target mode to become active (Hi-Z for D arms, vanilla otherwise).</summary>
    internal static string Waiting(string label) => "waiting for " + (label.StartsWith("D", StringComparison.Ordinal) ? "Hi-Z" : "vanilla") + " activation for " + label;
    /// <summary>Notice shown while the countdown to capture start runs.</summary>
    internal static string Countdown(int seconds) => "closing menu detected, starting in " + seconds.ToString(CultureInfo.InvariantCulture) + "…";
    /// <summary>Final notice: elapsed minutes and seconds when complete, otherwise the abort reason, followed by the saved file.</summary>
    /// <param name="elapsed">Seconds elapsed since capture start.</param>
    /// <param name="file">Saved output file name.</param>
    /// <param name="reason">Abort reason; ignored when <paramref name="complete"/>.</param>
    /// <param name="complete">Whether the capture ran to completion.</param>
    internal static string Finished(double elapsed, string file, string reason, bool complete)
    {
        int seconds = Math.Max(0, (int)Math.Floor(elapsed));
        return (complete
            ? "done in " + (seconds / 60).ToString(CultureInfo.InvariantCulture) + "m" + (seconds % 60).ToString("D2", CultureInfo.InvariantCulture) + "s"
            : "aborted: " + reason) + "; saved " + file;
    }
}
