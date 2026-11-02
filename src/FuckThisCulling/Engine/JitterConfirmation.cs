using System;
using UnityEngine.Rendering.PostProcessing;

namespace FuckThisCulling.Engine;

internal static class JitterConfirmation
{
    internal static int NativeSpan(int phases, int repeat)
    {
        long span = (long)Math.Max(1, phases) * Math.Max(1, repeat);
        return (int)Math.Min(int.MaxValue, span);
    }
    internal static int Required(int configured, bool coverCycle, int phases, int repeat)
        => Math.Max(Math.Max(1, configured), coverCycle ? NativeSpan(phases, repeat) : 1);

    internal static int RequiredFor(PluginSettings settings)
        => Required(settings.StableQueries.Value, settings.CoverJitterCycle.Value,
            TemporalAntialiasing.k_SampleCount, TemporalAntialiasing.JitterSamplesGeneratorRepeatCount);

    internal static int NativeCycleFrames()
        => NativeSpan(TemporalAntialiasing.k_SampleCount, TemporalAntialiasing.JitterSamplesGeneratorRepeatCount);

    internal static int NativePhases() => TemporalAntialiasing.k_SampleCount;
}
