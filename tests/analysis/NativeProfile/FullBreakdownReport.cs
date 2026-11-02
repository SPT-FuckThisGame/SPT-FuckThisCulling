using System;
using System.Collections.Generic;

namespace FuckThisCulling.NativeProfile;

internal sealed class FullBreakdownReport
{
    internal readonly FullTreeNode Root = new FullTreeNode("(main thread)");
    internal long AFrames;
    internal long DFrames;
    internal readonly Dictionary<(string Category, string Name), double[]> Leaves = new Dictionary<(string Category, string Name), double[]>();
    internal readonly Dictionary<(string Phase, string Category, string Name), double[]> PhaseLeaves = new Dictionary<(string Phase, string Category, string Name), double[]>();
    internal readonly Dictionary<string, double[]> Categories = new Dictionary<string, double[]>(StringComparer.Ordinal);
    internal readonly Dictionary<string, double[]> Phases = new Dictionary<string, double[]>(StringComparer.Ordinal);
    internal readonly double[] TotalMs = new double[2];
}
