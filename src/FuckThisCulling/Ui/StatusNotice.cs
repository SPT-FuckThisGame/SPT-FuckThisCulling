namespace FuckThisCulling;

// On-screen notice shown in the controls menu status block. Every write bumps Version so the overlay can refresh immediately.
internal sealed class StatusNotice
{
    internal string Text { get; private set; } = "Hi-Z culling off; enable it in the BepInEx Controls menu";

    internal int Version { get; private set; }

    // The log echo is debug-only. Failures use ReportFailure so they stay in the default log.
    internal void Report(string value)
    {
        Text = value;
        Log.Debug(value);
        Version++;
    }

    internal void ReportFailure(string value)
    {
        Text = value;
        Log.Warning(value);
        Version++;
    }

    internal void ReportProgress(string value, bool log)
    {
        Text = value;
        if (log)
            Log.Debug(value);
        Version++;
    }

    internal void Set(string value)
    {
        Text = value;
        Version++;
    }
}
