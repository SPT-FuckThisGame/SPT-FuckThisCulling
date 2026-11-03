using FuckThisCulling.Diagnostics;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private RuntimeMetrics Metrics => RuntimeMeasurement.Active;
    internal string MeasurementAaPolicy => CensusAaPolicy(_camera);
    private sealed partial class Slot
    {
        internal int metricReadSession;
        internal int metricReadFrame;
    }
}
