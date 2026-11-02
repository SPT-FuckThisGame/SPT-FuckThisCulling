using FuckThisCulling.Diagnostics;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private RuntimeMetrics Metrics => Plugin.ActiveRuntimeMeasurement;
    internal string MeasurementAaPolicy => CensusAaPolicy(_camera);
    private sealed partial class Slot
    {
        internal int metricReadSession;
        internal int metricReadFrame;
    }
    private sealed partial class Entry
    {
        internal int metricSession;
        internal int metricEnqueueFrame;
        internal int metricProofSession;
        internal int metricProofFrame;
    }
    private void MetricQueueAge(Entry e, bool applied)
    {
        var m = Metrics;
        if (m == null)
            return;
        if (e.metricSession != m.Id)
        {
            m.Add(RuntimeMetrics.Counter.QueueAgeUnknown);
            return;
        }
        m.Add(applied ? RuntimeMetrics.Counter.QueueApplicationAgeFrames : RuntimeMetrics.Counter.QueueAdmissionAgeFrames, m.CurrentFrame - e.metricEnqueueFrame);
        m.Add(applied ? RuntimeMetrics.Counter.QueueApplicationAgeSamples : RuntimeMetrics.Counter.QueueAdmissionAgeSamples);
    }
}
