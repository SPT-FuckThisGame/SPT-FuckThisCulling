using System.Collections.Generic;

namespace FuckThisCulling.NativeProfile;

internal sealed class ProfileReport
{
    internal int MainThread = -1;
    internal readonly List<ArmStats> Arms = new List<ArmStats>();
    internal readonly List<string> Warnings = new List<string>();
    internal readonly List<CompareRow> Compare = new List<CompareRow>();
    internal readonly List<PairRow> Pairs = new List<PairRow>();
}
