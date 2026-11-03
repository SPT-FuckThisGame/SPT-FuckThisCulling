using System;
using Unity.Profiling;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// The one place a diagnostic <see cref="ProfilerRecorder"/> is opened. A failed open keeps the capture running: the recorder
/// stays default (invalid) and its column reads unavailable. The first failure per recorder name is logged.
/// </summary>
internal static class ProfilerRecorders
{
    /// <summary>Starts a recorder with a one-sample capacity, or returns a default (invalid) recorder when the start fails.</summary>
    /// <param name="category">Profiler category of the marker.</param>
    /// <param name="name">Marker name; also the once-per-name log key on failure.</param>
    /// <param name="sumAllSamplesInFrame">Whether the recorder sums every sample of a frame instead of keeping the last one.</param>
    /// <returns>The started recorder, or default on failure.</returns>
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
