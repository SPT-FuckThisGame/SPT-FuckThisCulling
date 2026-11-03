using System;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// Log2-bucketed histogram of step costs in milliseconds: 32 buckets of microseconds, bucket 0 below one microsecond and bucket <c>b</c> up to
/// 2^b microseconds (the last bucket is open-ended), plus exact count, total and maximum.
/// </summary>
internal sealed class StepCostHistogram
{
    private readonly long[] _buckets = new long[32];
    private long _count;
    private double _totalMs;
    private double _maxMs;
    /// <summary>Number of recorded steps.</summary>
    internal long Count => _count;
    /// <summary>Sum of all recorded costs in milliseconds.</summary>
    internal double TotalMs => _totalMs;
    /// <summary>Largest recorded cost in milliseconds.</summary>
    internal double MaxMs => _maxMs;
    /// <summary>Records one step cost.</summary>
    /// <param name="ms">The cost in milliseconds.</param>
    internal void Add(double ms)
    {
        double microseconds = ms * 1000d;
        int bucket = 0;
        while (bucket < 31 && microseconds >= 1d)
        {
            bucket++;
            microseconds *= .5d;
        }
        _buckets[bucket]++;
        _count++;
        _totalMs += ms;
        if (ms > _maxMs)
            _maxMs = ms;
    }
    /// <summary>Upper bound of the bucket that holds the requested percentile, capped at <see cref="MaxMs"/>; NaN while empty.</summary>
    /// <param name="p">Fraction in 0 to 1, for example 0.95.</param>
    internal double PercentileMs(double p)
    {
        if (_count == 0)
            return double.NaN;
        double target = Math.Ceiling(p * _count);
        long cumulative = 0;
        for (int bucket = 0; bucket < _buckets.Length; bucket++)
        {
            cumulative += _buckets[bucket];
            if (cumulative >= target)
                return Math.Min(_maxMs, Math.Pow(2d, bucket) / 1000d);
        }
        return _maxMs;
    }
}
