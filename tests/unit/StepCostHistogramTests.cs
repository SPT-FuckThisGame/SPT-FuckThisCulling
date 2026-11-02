using System;
using System.Reflection;
using FuckThisCulling.Diagnostics;

namespace FuckThisCulling.UnitTests;

internal static class StepCostHistogramTests
{
    internal static void Run()
    {
        var empty = new StepCostHistogram();
        Program.Check(double.IsNaN(empty.PercentileMs(.5)), "Histogram empty p50 must be NaN");
        Program.Check(double.IsNaN(empty.PercentileMs(.99)), "Histogram empty p99 must be NaN");
        Program.Check(empty.Count == 0 && empty.TotalMs == 0 && empty.MaxMs == 0, "Histogram empty aggregates");

        var single = new StepCostHistogram();
        single.Add(3d);
        Program.Check(single.PercentileMs(.5) == 3d, "Histogram single 3 ms p50 must clamp to MaxMs");
        Program.Check(single.PercentileMs(.99) == 3d, "Histogram single 3 ms p99 must clamp to MaxMs");
        Program.Check(single.Count == 1 && single.TotalMs == 3d && single.MaxMs == 3d, "Histogram single aggregates");

        var tail = new StepCostHistogram();
        for (int i = 0; i < 99; i++)
            tail.Add(.01d);
        tail.Add(20d);
        Program.Check(tail.PercentileMs(.5) <= .016d, "Histogram 99 fast samples p50 must be at most 16 us");
        Program.Check(tail.PercentileMs(.99) <= .016d, "Histogram 99 fast samples p99 must be at most 16 us");
        Program.Check(tail.PercentileMs(1d) == 20d, "Histogram p100 must include 20 ms tail");
        Program.Check(tail.Count == 100 && Math.Abs(tail.TotalMs - 20.99d) < 1e-10 && tail.MaxMs == 20d, "Histogram mixed aggregates");

        var subMicrosecond = new StepCostHistogram();
        subMicrosecond.Add(0d);
        subMicrosecond.Add(.0005d);
        subMicrosecond.Add(.000999d);
        long[] subBuckets = Buckets(subMicrosecond);
        Program.Check(subBuckets.Length == 32, "Histogram must use 32 buckets");
        Program.Check(subBuckets[0] == 3, "Histogram zero and sub-us samples must land in bucket 0");
        for (int i = 1; i < subBuckets.Length; i++)
            Program.Check(subBuckets[i] == 0, "Histogram sub-us samples must not populate bucket " + i);

        var boundaries = new StepCostHistogram();
        for (int i = 0; i < 31; i++)
            boundaries.Add(Math.Pow(2d, i) / 1000d);
        long[] boundaryBuckets = Buckets(boundaries);
        Program.Check(boundaryBuckets[0] == 0, "Histogram 1 us lower boundary must not land in bucket 0");
        for (int i = 1; i < boundaryBuckets.Length; i++)
            Program.Check(boundaryBuckets[i] == 1, "Histogram power-of-two lower boundary for bucket " + i);

        var oversized = new StepCostHistogram();
        double oversizedMs = Math.Pow(2d, 32) / 1000d;
        oversized.Add(oversizedMs);
        long[] oversizedBuckets = Buckets(oversized);
        Program.Check(oversizedBuckets[31] == 1, "Histogram sample above 2^31 us must clamp to bucket 31");
        for (int i = 0; i < 31; i++)
            Program.Check(oversizedBuckets[i] == 0, "Histogram oversized sample must not populate bucket " + i);
        Program.Check(oversized.Count == 1 && oversized.TotalMs == oversizedMs && oversized.MaxMs == oversizedMs, "Histogram oversized aggregates");
        Program.Check(oversized.PercentileMs(1d) == Math.Pow(2d, 31) / 1000d, "Histogram clamped bucket percentile must retain its specified upper bound");
    }
    private static long[] Buckets(StepCostHistogram histogram) =>
        (long[])typeof(StepCostHistogram).GetField("_buckets", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(histogram);
}
