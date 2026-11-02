namespace FuckThisCulling.NativeProfile;

internal sealed class CoverageReport
{
    internal readonly int[] Counts = new int[4];
    internal int DistinctFunctions;
    internal int TailCount;
    internal double TailMs;
}
