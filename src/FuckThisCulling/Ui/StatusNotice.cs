namespace FuckThisCulling;

/// <summary>
/// On-screen notice shown in the controls menu status block. Every write bumps <see cref="Version"/> so the overlay can refresh immediately.
/// </summary>
internal sealed class StatusNotice
{
    /// <summary>The current notice text; starts as the "Hi-Z culling off" prompt.</summary>
    internal string Text { get; private set; } = "Hi-Z culling off; enable it in the BepInEx Controls menu";

    /// <summary>Incremented on every write to <see cref="Text"/>, including repeats of the same text.</summary>
    internal int Version { get; private set; }

    /// <summary>
    /// Shows the notice; the log echo is debug-only. Failures use <see cref="ReportFailure"/> so they stay in the default log.
    /// </summary>
    /// <param name="value">The notice text.</param>
    internal void Report(string value)
    {
        Text = value;
        Log.Debug(value);
        Version++;
    }

    /// <summary>Shows the notice and echoes it as a default-log warning.</summary>
    /// <param name="value">The notice text.</param>
    internal void ReportFailure(string value)
    {
        Text = value;
        Log.Warning(value);
        Version++;
    }

    /// <summary>Shows a progress notice, optionally echoed to the debug log.</summary>
    /// <param name="value">The notice text.</param>
    /// <param name="log">True to echo the text through <see cref="Log.Debug"/>.</param>
    internal void ReportProgress(string value, bool log)
    {
        Text = value;
        if (log)
            Log.Debug(value);
        Version++;
    }

    /// <summary>Shows the notice without any log echo.</summary>
    /// <param name="value">The notice text.</param>
    internal void Set(string value)
    {
        Text = value;
        Version++;
    }
}
