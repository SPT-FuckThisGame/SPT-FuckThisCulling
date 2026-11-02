using System;
using FuckThisCulling.Engine;

namespace FuckThisCulling.Diagnostics;

internal static class RuntimeMeasurement
{
    // Boundary and Sample APIs must run on Unity's main thread; callback counter methods alone are atomic.
    internal static RuntimeMetrics Active { get; private set; }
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
    internal static int Sample(int frame, int mode, VisibilityEngine engine = null, double captureSeconds = double.NaN) =>
        Active?.Sample(frame, mode, engine, captureSeconds) ?? -1;
    internal static string Stop(HiZController host = null)
    {
        var session = Active;
        if (session == null)
            return null;
        Active = null;
        return session.Stop(host?.Settings, host);
    }
}
