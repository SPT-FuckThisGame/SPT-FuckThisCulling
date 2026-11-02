using System;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.Engine;
using UnityEngine;

namespace FuckThisCulling;

public sealed partial class Plugin
{
    internal static RuntimeMetrics ActiveRuntimeMeasurement;
    // Boundary and Sample APIs must run on Unity's main thread; callback counter methods alone are atomic.
    internal Camera MeasurementCamera => _camera;
    internal string MeasurementAaPolicy => _engine == null ? "engine unavailable; native cycle=" + NativeJitterCycleFrames : _engine.MeasurementAaPolicy;
    internal static RuntimeMetrics StartRuntimeMeasurement(string csvPath, string provenance, Plugin host = null)
    {
        if (ActiveRuntimeMeasurement != null)
            throw new InvalidOperationException("A runtime measurement is already active");
        var session = new RuntimeMetrics(csvPath, provenance, host);
        ActiveRuntimeMeasurement = session;
        if (host != null)
            session.AttachAuditEngine(host._engine);
        return session;
    }
    internal static int SampleRuntimeMeasurement(int frame, int mode, VisibilityEngine engine = null, double captureSeconds = double.NaN) =>
        ActiveRuntimeMeasurement?.Sample(frame, mode, engine, captureSeconds) ?? -1;
    internal static string StopRuntimeMeasurement(Plugin host = null)
    {
        var session = ActiveRuntimeMeasurement;
        if (session == null)
            return null;
        ActiveRuntimeMeasurement = null;
        return session.Stop(host);
    }
}
