using System;
using FuckThisCulling.Engine;

namespace FuckThisCulling.Diagnostics;

/// <summary>The one active <see cref="RuntimeMetrics"/> capture of the process: harness and plugin callers start, sample and stop it here.</summary>
internal static class RuntimeMeasurement
{
    /// <summary>
    /// The active capture, or null. Boundary and Sample APIs must run on Unity's main thread; callback counter methods alone are atomic.
    /// </summary>
    internal static RuntimeMetrics Active { get; private set; }
    /// <summary>Starts the capture. Throws <see cref="InvalidOperationException"/> when one is already active; attaches the host's engine for the audit study when a host is given.</summary>
    /// <param name="csvPath">Output CSV path; the sidecars derive from it.</param>
    /// <param name="provenance">Caller provenance text recorded in the metadata.</param>
    /// <param name="host">The plugin controller, or null for a harness capture without settings.</param>
    /// <returns>The new capture.</returns>
    internal static RuntimeMetrics Start(string csvPath, string provenance, HiZController host = null)
    {
        if (Active != null)
            throw new InvalidOperationException("A runtime measurement is already active");
        var session = new RuntimeMetrics(csvPath, provenance, host?.Settings, host);
        Active = session;
        if (host != null)
            session.AttachAuditEngine(host.Engine);
        return session;
    }
    /// <summary>Samples one row of the active capture.</summary>
    /// <param name="frame">Frame number recorded in the row.</param>
    /// <param name="mode">Metric mode value recorded in the row.</param>
    /// <param name="engine">The engine whose attachment defines the engine epoch; null before one exists.</param>
    /// <param name="captureSeconds">Capture time of the row, or NaN to use the capture's own stopwatch.</param>
    /// <returns>The row index, or -1 without an active capture or when the capture cannot take another row.</returns>
    internal static int Sample(int frame, int mode, VisibilityEngine engine = null, double captureSeconds = double.NaN) =>
        Active?.Sample(frame, mode, engine, captureSeconds) ?? -1;
    /// <summary>Stops the active capture, writes its outputs and clears <see cref="Active"/>.</summary>
    /// <param name="host">The plugin controller supplying settings for the closing metadata, or null for a harness capture.</param>
    /// <returns>The CSV output path, or null when no capture was active.</returns>
    internal static string Stop(HiZController host = null)
    {
        var session = Active;
        if (session == null)
            return null;
        Active = null;
        return session.Stop(host?.Settings, host);
    }
}
