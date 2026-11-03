namespace FuckThisCulling.Engine;

/// <summary>
/// The engine's only view of the plugin layer: raid liveness, the A/D mode and the notice and log sinks. The controller implements it; fixtures substitute
/// <see cref="TestHost"/>.
/// </summary>
internal interface IEngineHost
{
    /// <summary>Whether the raid the engine belongs to is live: the running world is the engine's, the game is running or started and the Perfect Culling topology is valid.</summary>
    bool EngineLive { get; }
    /// <summary>The current A/D test mode; only the controller changes it. The engine acts only in <see cref="TestMode.D"/>, and in A it restores what it applied.</summary>
    TestMode Mode { get; }
    /// <summary>Whether the debug <c>KeepAllResearchGeometryVisible</c> control is on; while it is, the engine restores its owned set instead of keeping hides applied.</summary>
    bool DebugVisible { get; }
    /// <summary>Posts a user notice (on-screen; its log echo is debug-only).</summary>
    /// <param name="message">The notice text.</param>
    void Report(string message);
    /// <summary>Posts a failure notice; unlike <see cref="Report"/> it also stays in the default log.</summary>
    /// <param name="message">The failure text.</param>
    void ReportFailure(string message);
    /// <summary>Writes one diagnostic line to the plugin log (debug output).</summary>
    /// <param name="message">The line.</param>
    void Diagnostic(string message);
}
