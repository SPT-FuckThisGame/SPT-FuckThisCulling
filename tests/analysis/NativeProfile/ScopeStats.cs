using System;
using System.Collections.Generic;

namespace FuckThisCulling.NativeProfile;

internal sealed class ScopeStats
{
    internal double Seconds;
    internal double TotalMs;
    internal readonly Dictionary<string, double> BucketMs = new Dictionary<string, double>(StringComparer.Ordinal);
    internal readonly Dictionary<string, double> ExclusiveMs = new Dictionary<string, double>(StringComparer.Ordinal);
    internal readonly Dictionary<string, double> InclusiveMs = new Dictionary<string, double>(StringComparer.Ordinal);
    internal double PerSecond(double ms) => Seconds > 0 ? ms / Seconds : double.NaN;
    internal double TotalPerSecond => PerSecond(TotalMs);
    internal double BucketPerSecond(string bucket) => PerSecond(BucketMs.TryGetValue(bucket, out var ms) ? ms : 0);
    internal double BucketShare(string bucket) => TotalMs > 0 ? (BucketMs.TryGetValue(bucket, out var ms) ? ms : 0) / TotalMs : double.NaN;
    internal double InclusivePerSecond(string function) => PerSecond(InclusiveMs.TryGetValue(function, out var ms) ? ms : 0);
}
