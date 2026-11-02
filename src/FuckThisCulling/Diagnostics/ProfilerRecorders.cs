using System;
using Unity.Profiling;

namespace FuckThisCulling.Diagnostics;

// The one place a diagnostic ProfilerRecorder is opened. A failed open keeps the capture running: the recorder
// stays default (invalid) and its column reads unavailable. The first failure per recorder name is logged.
internal static class ProfilerRecorders
{
    internal static ProfilerRecorder Open(ProfilerCategory category, string name, bool sumAllSamplesInFrame = false)
    {
        try
        {
            return sumAllSamplesInFrame
                ? ProfilerRecorder.StartNew(category, name, 1, ProfilerRecorderOptions.Default | ProfilerRecorderOptions.SumAllSamplesInFrame)
                : ProfilerRecorder.StartNew(category, name, 1);
        }
        catch (Exception error)
        {
            Log.InfoOnce("recorder:" + name, "Profiler recorder '" + name + "' is unavailable: " + error.GetType().Name + ": " + error.Message);
            return default;
        }
    }
}
