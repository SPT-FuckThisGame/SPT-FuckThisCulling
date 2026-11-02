using System;
using System.Collections.Generic;

namespace FuckThisCulling.NativeProfile;

internal sealed class FullTreeNode
{
    internal readonly string Name;
    internal readonly double[] InclusiveMs = new double[2];
    internal readonly double[] SelfMs = new double[2];
    internal readonly Dictionary<string, FullTreeNode> Children = new Dictionary<string, FullTreeNode>(StringComparer.Ordinal);
    internal int PrunedNodes;
    internal FullTreeNode(string name)
    {
        Name = name;
    }
}
