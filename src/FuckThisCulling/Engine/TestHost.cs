using System;

namespace FuckThisCulling.Engine;

/// <summary>
/// Fixture-only <see cref="IEngineHost"/> that records the last message of each sink instead of reporting it.
/// Editor fixtures construct it through reflection; its type and member names are fixture contracts.
/// </summary>
internal sealed class TestHost : IEngineHost
{
    /// <summary>Probe backing <see cref="EngineLive"/>; a null probe reads as not live.</summary>
    public Func<bool> EngineLiveProbe { get; set; }

    /// <inheritdoc/>
    public TestMode Mode { get; set; }

    /// <inheritdoc/>
    public bool DebugVisible { get; set; }

    /// <summary>The last message passed to <see cref="Report"/>.</summary>
    public string LastReport { get; private set; }

    /// <summary>The last message passed to <see cref="ReportFailure"/>.</summary>
    public string LastFailure { get; private set; }

    /// <summary>The last message passed to <see cref="Diagnostic"/>.</summary>
    public string LastDiagnostic { get; private set; }

    /// <summary>The number of <see cref="Report"/> and <see cref="ReportFailure"/> calls.</summary>
    public int ReportCount { get; private set; }

    /// <inheritdoc/>
    public bool EngineLive => EngineLiveProbe?.Invoke() ?? false;

    /// <inheritdoc/>
    public void Report(string message)
    {
        LastReport = message;
        ReportCount++;
    }

    /// <inheritdoc/>
    public void ReportFailure(string message)
    {
        LastFailure = message;
        ReportCount++;
    }

    /// <inheritdoc/>
    public void Diagnostic(string message) => LastDiagnostic = message;
}
