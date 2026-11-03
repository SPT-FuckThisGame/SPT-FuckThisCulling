using System;

namespace FuckThisCulling.Diagnostics;

internal sealed class StepCostHistogram
{
    private readonly long[] _buckets = new long[32];
    private long _count;
    private double _totalMs;
    private double _maxMs;
    internal long Count => _count;
    internal double TotalMs => _totalMs;
    internal double MaxMs => _maxMs;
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
