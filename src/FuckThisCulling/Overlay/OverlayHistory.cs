using System;

namespace FuckThisCulling.Overlay;

/// <summary>
/// UI-only, fixed storage: a ring of <see cref="Capacity"/> time bins of <see cref="Interval"/> seconds each, covering the last <see cref="Window"/> seconds.
/// Counter deltas prevent retained timings and startup ownership from being counted again on every display update.
/// </summary>
/// <remarks>
/// Fed once per frame by <c>OverlayController</c> through <see cref="Observe"/> and read by <c>OverlayPanel</c>. Main thread only; it never touches engine state,
/// only the <see cref="Input"/> samples it is handed.
/// </remarks>
internal sealed class OverlayHistory
{
    /// <summary>Seconds of history kept, which is also the span of the graphs.</summary>
    internal const double Window = 30;

    /// <summary>Seconds covered by one bin.</summary>
    internal const double Interval = .25;

    /// <summary>Number of bins in the ring: <see cref="Window"/> divided by <see cref="Interval"/>.</summary>
    internal const int Capacity = 120;

    #region Sample types

    /// <summary>
    /// One per-frame sample of the engine's cumulative counters and current figures (built by <c>EngineStatistics.OverlayInput</c>); <c>default</c> means no engine.
    /// <see cref="Observe"/> turns the cumulative fields into per-frame deltas and treats a decrease as zero.
    /// </summary>
    internal struct Input
    {
        /// <summary>Cumulative milliseconds: query submit path, gameplay-camera consume plus other-camera restore, readback callbacks, and GPU time.</summary>
        internal double Prepare, Consume, Callback, Gpu;

        /// <summary>Cumulative counts: GPU timing samples, hide transitions, reveal transitions, native state writes, accepted results, held (rejected) results, query submits, busy drops and readback errors.</summary>
        internal long GpuSamples, Hides, Reveals, Writes, Accepted, Held, Submitted, Busy, Errors;

        /// <summary>Current, not cumulative: hidden renderers (engine hides plus PC gate holds), the PC-gate subset, eligible renderers, and the retained result's age in frames.</summary>
        internal int Hidden, PcHidden, Eligible, Age;

        /// <summary>A Hi-Z engine is present; GPU timing is enabled; <see cref="Age"/> is meaningful because a retained result exists.</summary>
        internal bool Active, GpuEnabled, HasResult;
    }

    /// <summary>
    /// One time bin: sums of the per-frame values observed in <c>[Start, End)</c>. Divide by <see cref="Frames"/> (or <see cref="AgeSamples"/>, <see cref="GpuSamples"/>, <c>End - Start</c>) for averages and rates.
    /// </summary>
    internal struct Bin
    {
        /// <summary>Bin bounds in realtime-since-startup seconds; summed and peak frame interval milliseconds; summed and peak per-frame CPU milliseconds; summed GPU milliseconds; summed result age in frames (see <see cref="AgeSamples"/>).</summary>
        internal double Start, End, FrameMs, FramePeak, CpuMs, CpuPeak, GpuMs, Age;

        /// <summary>Frames in the bin and the summed counter deltas; <see cref="AgeSamples"/> counts the frames that contributed to <see cref="Age"/>.</summary>
        internal long Frames, GpuSamples, Hides, Reveals, Writes, Accepted, Held, Submitted, Busy, Errors, AgeSamples;

        /// <summary>Sum of the per-frame hidden/eligible percentages; divide by <see cref="Frames"/>.</summary>
        internal float HiddenPercent;

        /// <summary>A Hi-Z engine was active at the bin's last observed frame.</summary>
        internal bool Active;
    }

    /// <summary>
    /// Aggregate of the whole closed bins inside a requested window, as the panel's text rows show it.
    /// </summary>
    internal struct Summary
    {
        /// <summary>Covered seconds; mean frame and per-frame CPU milliseconds with their peaks; GPU milliseconds per query (NaN without samples); mean result age in frames; hides, reveals and writes per second; held and busy percentages.</summary>
        internal double Duration, FrameMs, FramePeak, CpuMs, CpuPeak, GpuPerQuery, Age, Hides, Reveals, Writes, HeldPercent, BusyPercent;

        /// <summary>Frames and GPU timing samples in the window, and readback errors seen in it.</summary>
        internal long Frames, GpuSamples, Errors;

        /// <summary>The latest sample's current hidden, PC-gate-hidden and eligible renderer counts.</summary>
        internal int Hidden, PcHidden, Eligible;

        /// <summary>The latest sample's engine-active and GPU-timing flags; whether any result age was sampled in the window.</summary>
        internal bool Active, GpuEnabled, HasAge;
    }

    #endregion

    private readonly Bin[] _bins = new Bin[Capacity];
    private int _head;
    private int _count;
    private bool _started;
    private double _lastTime;
    private double _bucketEnd;
    private Bin _bucket;
    private Input _previous;
    private Input _latest;

    #region Ring storage

    /// <summary>Number of closed bins currently stored, at most <see cref="Capacity"/>.</summary>
    internal int Count => _count;

    /// <summary>A closed bin by age: index 0 is the oldest, <c><see cref="Count"/> - 1</c> the newest. The index is not bounds-checked.</summary>
    /// <param name="index">Position from the oldest stored bin.</param>
    internal Bin Get(int index) => _bins[(_head - _count + index + Capacity) % Capacity];

    private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private static double Delta(double value, double prior) => Finite(value) && Finite(prior) && value >= prior ? value - prior : 0;

    private static long Delta(long value, long prior) => value >= prior ? value - prior : 0;

    /// <summary>Drops all bins and the open bucket; the next <see cref="Observe"/> starts a fresh baseline.</summary>
    internal void Reset()
    {
        _head = _count = 0;
        _started = false;
        _bucket = default;
        _previous = _latest = default;
    }

    #endregion

    #region Observation

    /// <summary>
    /// Adds one frame: closes elapsed bins, then accumulates the frame's counter deltas into the open bucket. A non-finite time is ignored.
    /// The first sample, a time that goes backwards or a gap longer than <see cref="Window"/> restarts the history with <paramref name="input"/> as the baseline,
    /// so a new engine's counters are not counted as one huge delta.
    /// </summary>
    /// <param name="now">Realtime-since-startup seconds.</param>
    /// <param name="frameMilliseconds">The frame interval; a negative or non-finite value counts as zero.</param>
    /// <param name="input">The engine sample for this frame.</param>
    internal void Observe(double now, double frameMilliseconds, Input input)
    {
        if (!Finite(now))
            return;
        if (!_started || now < _lastTime || now - _lastTime > Window)
        {
            Reset();
            _started = true;
            _bucketEnd = now + Interval;
            _bucket.Start = now;
            _previous = _latest = input;
            _lastTime = now;
            return;
        }
        while (now >= _bucketEnd)
        {
            _bucket.End = _bucketEnd;
            _bins[_head] = _bucket;
            _head = (_head + 1) % Capacity;
            _count = Math.Min(Capacity, _count + 1);
            _bucket = new Bin { Start = _bucketEnd };
            _bucketEnd += Interval;
        }
        double cpu = Delta(input.Prepare, _previous.Prepare) + Delta(input.Consume, _previous.Consume) + Delta(input.Callback, _previous.Callback);
        _bucket.Frames++;
        double frame = Finite(frameMilliseconds) && frameMilliseconds >= 0 ? frameMilliseconds : 0;
        _bucket.FrameMs += frame;
        _bucket.FramePeak = Math.Max(_bucket.FramePeak, frame);
        _bucket.CpuMs += cpu;
        _bucket.CpuPeak = Math.Max(_bucket.CpuPeak, cpu);
        if (input.GpuEnabled && Finite(input.Gpu) && Finite(_previous.Gpu))
        {
            _bucket.GpuMs += Delta(input.Gpu, _previous.Gpu);
            _bucket.GpuSamples += Delta(input.GpuSamples, _previous.GpuSamples);
        }

        _bucket.Hides += Delta(input.Hides, _previous.Hides);
        _bucket.Reveals += Delta(input.Reveals, _previous.Reveals);
        _bucket.Writes += Delta(input.Writes, _previous.Writes);
        _bucket.Accepted += Delta(input.Accepted, _previous.Accepted);
        _bucket.Held += Delta(input.Held, _previous.Held);
        _bucket.Submitted += Delta(input.Submitted, _previous.Submitted);
        _bucket.Busy += Delta(input.Busy, _previous.Busy);
        _bucket.Errors += Delta(input.Errors, _previous.Errors);
        if (input.HasResult && input.Age >= 0)
        {
            _bucket.Age += input.Age;
            _bucket.AgeSamples++;
        }

        _bucket.Active = input.Active;
        _bucket.HiddenPercent += input.Eligible > 0 ? (float)Math.Max(0, Math.Min(100, 100.0 * input.Hidden / input.Eligible)) : 0;
        _previous = _latest = input;
        _lastTime = now;
    }

    #endregion

    #region Summary

    /// <summary>
    /// Aggregates the whole closed bins inside the last <paramref name="seconds"/> seconds. The ring remains <see cref="Window"/> seconds; text windows select only whole closed bins.
    /// </summary>
    /// <param name="now">Realtime-since-startup seconds, as passed to <see cref="Observe"/>.</param>
    /// <param name="seconds">The window length.</param>
    internal Summary Summarize(double now, double seconds)
    {
        var summary = new Summary
        {
            Active = _latest.Active,
            GpuEnabled = _latest.GpuEnabled,
            Hidden = _latest.Hidden,
            PcHidden = _latest.PcHidden,
            Eligible = _latest.Eligible,
        };
        double cutoff = now - seconds, frame = 0, cpu = 0, gpu = 0, age = 0;
        long hides = 0, reveals = 0, writes = 0, accepted = 0, held = 0, submitted = 0, busy = 0, ages = 0;
        // The ring remains 30 seconds; text windows select only whole closed bins.
        for (int i = _count - 1; i >= 0; i--)
        {
            var b = Get(i);
            if (b.Start < cutoff)
                break;
            if (b.End > now)
                continue;
            summary.Duration += b.End - b.Start;
            summary.Frames += b.Frames;
            frame += b.FrameMs;
            summary.FramePeak = Math.Max(summary.FramePeak, b.FramePeak);
            cpu += b.CpuMs;
            summary.CpuPeak = Math.Max(summary.CpuPeak, b.CpuPeak);
            gpu += b.GpuMs;
            summary.GpuSamples += b.GpuSamples;
            hides += b.Hides;
            reveals += b.Reveals;
            writes += b.Writes;
            accepted += b.Accepted;
            held += b.Held;
            submitted += b.Submitted;
            busy += b.Busy;
            summary.Errors += b.Errors;
            age += b.Age;
            ages += b.AgeSamples;
        }
        if (summary.Frames > 0)
        {
            summary.FrameMs = frame / summary.Frames;
            summary.CpuMs = cpu / summary.Frames;
        }

        if (summary.Duration > 0)
        {
            summary.Hides = hides / summary.Duration;
            summary.Reveals = reveals / summary.Duration;
            summary.Writes = writes / summary.Duration;
        }

        summary.GpuPerQuery = summary.GpuSamples > 0 ? gpu / summary.GpuSamples : double.NaN;
        summary.HasAge = ages > 0;
        summary.Age = ages > 0 ? age / ages : 0;
        summary.HeldPercent = accepted + held > 0 ? 100.0 * held / (accepted + held) : 0;
        summary.BusyPercent = submitted + busy > 0 ? 100.0 * busy / (submitted + busy) : 0;
        return summary;
    }

    #endregion
}
