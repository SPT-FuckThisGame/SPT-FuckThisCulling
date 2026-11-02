using System;

namespace FuckThisCulling.Overlay;

// UI-only, fixed storage. Counter deltas prevent retained timings and startup
// ownership from being counted again on every display update.
internal sealed class OverlayHistory
{
    internal const double Window = 30;
    internal const double Interval = .25;
    internal const int Capacity = 120;

    internal struct Input
    {
        internal double Prepare, Consume, Callback, Gpu;
        internal long GpuSamples, Hides, Reveals, Writes, Accepted, Held, Submitted, Busy, Errors;
        internal int Hidden, PcHidden, Eligible, Age;
        internal bool Active, GpuEnabled, HasResult;
    }

    internal struct Bin
    {
        internal double Start, End, FrameMs, FramePeak, CpuMs, CpuPeak, GpuMs, Age;
        internal long Frames, GpuSamples, Hides, Reveals, Writes, Accepted, Held, Submitted, Busy, Errors, AgeSamples;
        internal float HiddenPercent;
        internal bool Active;
    }

    internal struct Summary
    {
        internal double Duration, FrameMs, FramePeak, CpuMs, CpuPeak, GpuPerQuery, Age, Hides, Reveals, Writes, HeldPercent, BusyPercent;
        internal long Frames, GpuSamples, Errors;
        internal int Hidden, PcHidden, Eligible;
        internal bool Active, GpuEnabled, HasAge;
    }

    private readonly Bin[] _bins = new Bin[Capacity];
    private int _head;
    private int _count;
    private bool _started;
    private double _lastTime;
    private double _bucketEnd;
    private Bin _bucket;
    private Input _previous;
    private Input _latest;

    internal int Count => _count;

    internal Bin Get(int index) => _bins[(_head - _count + index + Capacity) % Capacity];

    private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private static double Delta(double value, double prior) => Finite(value) && Finite(prior) && value >= prior ? value - prior : 0;

    private static long Delta(long value, long prior) => value >= prior ? value - prior : 0;

    internal void Reset()
    {
        _head = _count = 0;
        _started = false;
        _bucket = default(Bin);
        _previous = _latest = default(Input);
    }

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
}
