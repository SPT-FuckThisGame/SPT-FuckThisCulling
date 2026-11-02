using System;

namespace FuckThisCulling.Engine;

// The engine's only view of the plugin layer: raid liveness, the A/D mode and the notice/log sinks.
internal interface IEngineHost
{
    bool EngineLive { get; }
    TestMode Mode { get; }
    bool DebugVisible { get; }
    void Report(string message);
    void ReportFailure(string message);
    void Diagnostic(string message);
}

// fixture host
internal sealed class TestHost : IEngineHost
{
    public Func<bool> EngineLiveProbe { get; set; }
    public TestMode Mode { get; set; }
    public bool DebugVisible { get; set; }
    public string LastReport { get; private set; }
    public string LastFailure { get; private set; }
    public string LastDiagnostic { get; private set; }
    public int ReportCount { get; private set; }

    public bool EngineLive => EngineLiveProbe?.Invoke() ?? false;

    public void Report(string message)
    {
        LastReport = message;
        ReportCount++;
    }

    public void ReportFailure(string message)
    {
        LastFailure = message;
        ReportCount++;
    }

    public void Diagnostic(string message) => LastDiagnostic = message;
}
