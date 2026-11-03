using System;
using UnityEngine.Rendering.PostProcessing;

namespace FuckThisCulling.Engine;

/// <summary>
/// The jitter figures of the confirmation requirement, read from EFT's own temporal anti-aliasing (<c>TemporalAntialiasing.k_SampleCount</c> and
/// <c>JitterSamplesGeneratorRepeatCount</c>). Pure arithmetic over those values; the overflow clamps keep every result a positive <see cref="int"/>.
/// </summary>
internal static class JitterConfirmation
{
    /// <summary>The length in frames of the native jitter cycle: the positions times the repeat count, each at least 1, clamped to <see cref="int.MaxValue"/>.</summary>
    /// <param name="phases">The number of native jitter positions.</param>
    /// <param name="repeat">How many frames each position repeats.</param>
    internal static int NativeSpan(int phases, int repeat)
    {
        long span = (long)Math.Max(1, phases) * Math.Max(1, repeat);
        return (int)Math.Min(int.MaxValue, span);
    }
    /// <summary>The accepted samples a new proof needs: the configured count (at least 1), raised to the whole native cycle when the cycle is to be covered.</summary>
    /// <param name="configured">The configured stable-query count.</param>
    /// <param name="coverCycle">Whether the proof must span the whole native jitter cycle.</param>
    /// <param name="phases">The number of native jitter positions.</param>
    /// <param name="repeat">How many frames each position repeats.</param>
    internal static int Required(int configured, bool coverCycle, int phases, int repeat)
        => Math.Max(Math.Max(1, configured), coverCycle ? NativeSpan(phases, repeat) : 1);

    /// <summary>The requirement for the current settings (<c>StableQueries</c>, <c>CoverJitterCycle</c>) against the live native jitter policy.</summary>
    /// <param name="settings">The plugin settings.</param>
    internal static int RequiredFor(PluginSettings settings)
        => Required(settings.StableQueries.Value, settings.CoverJitterCycle.Value,
            TemporalAntialiasing.k_SampleCount, TemporalAntialiasing.JitterSamplesGeneratorRepeatCount);

    /// <summary>The native jitter cycle length in frames, as it is now.</summary>
    internal static int NativeCycleFrames()
        => NativeSpan(TemporalAntialiasing.k_SampleCount, TemporalAntialiasing.JitterSamplesGeneratorRepeatCount);

    /// <summary>The number of native jitter positions, as it is now. A different set of positions invalidates proof; a repeat-count change alone does not.</summary>
    internal static int NativePhases() => TemporalAntialiasing.k_SampleCount;
}
