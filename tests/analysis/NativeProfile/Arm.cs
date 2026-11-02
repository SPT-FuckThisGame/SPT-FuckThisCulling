using System;

namespace FuckThisCulling.NativeProfile;

internal sealed record Arm(string Label, bool Completed, bool Paused, DateTimeOffset Start, DateTimeOffset? WarmupEnd, DateTimeOffset End)
{
    internal bool Eligible => Completed && !Paused && WarmupEnd.HasValue && End > WarmupEnd.Value;
    internal double Seconds => WarmupEnd.HasValue ? (End - WarmupEnd.Value).TotalSeconds : 0;
    internal bool Contains(DateTimeOffset time) => WarmupEnd.HasValue && time >= WarmupEnd.Value && time < End;
    internal bool IsD => Label.StartsWith("D", StringComparison.Ordinal);
}
