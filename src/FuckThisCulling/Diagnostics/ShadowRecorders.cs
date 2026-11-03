using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;

namespace FuckThisCulling.Diagnostics;

// Discovery and metadata allocation happen only at capture start; Sample is fixed-storage.
internal sealed class ShadowRecorders
{
    private const int Width = 12;
    private readonly ProfilerRecorder[] _recorders = new ProfilerRecorder[Width];
    private readonly long[] _values = new long[72000 * Width];
    private int _count;
    private sealed class ShadowProbe
    {
        internal string name;
        internal string unit = "unavailable";
        internal string data = "unavailable";
        internal ProfilerCategory category;
    }
    // Fixed priority: caster count, shadow-map render (main + job threads), caster culling/setup, distant-shadow draws.
    private static readonly string[] Priority =
    {
        "Shadow Casters Count", "Shadows.RenderShadowMap", "Shadows.RenderJobDir", "Shadows.RenderJobSpot", "Shadows.RenderJobPoint",
        "Shadows.CullShadowCastersDirectional", "Shadows.CullShadowCastersLocal", "Shadows.PrepareShadowmap", "Shadows.ExtractCasters",
        "Shadows.SplitAndSortCasters", "Culling", "DistantShadowObjects"
    };
    private static int Compare(ShadowProbe a, ShadowProbe b)
    {
        int n = StringComparer.Ordinal.Compare(a.name, b.name);
        return n != 0 ? n : StringComparer.Ordinal.Compare(a.category.Name, b.category.Name);
    }
    internal void Start(string output)
    {
        Dispose();
        _count = 0;
        var handles = new List<ProfilerRecorderHandle>();
        var available = new List<ShadowProbe>();
        var selected = new List<ShadowProbe>();
        string discoveryError = null;
        try
        {
            ProfilerRecorderHandle.GetAvailable(handles);
            foreach (var handle in handles)
            {
                var d = ProfilerRecorderHandle.GetDescription(handle);
                string name = d.Name;
                if (name.IndexOf("Shadow", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf("Cull", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                available.Add(new ShadowProbe { name = name, category = d.Category, unit = d.UnitType.ToString(), data = d.DataType.ToString() });
            }
        }
        catch (Exception error)
        {
            discoveryError = error.GetType().Name + ": " + error.Message;
        }
        available.Sort(Compare);
        // Reserve the priority probes in fixed order, even when absent in this player.
        foreach (string name in Priority)
        {
            var entry = available.Find(e => e.name == name);
            selected.Add(entry ?? new ShadowProbe { name = name, category = ProfilerCategory.Render });
        }
        try
        {
            using (var writer = new StreamWriter(output + ".shadow-recorders.txt"))
            {
                writer.WriteLine("Raw ProfilerRecorder.LastValue units; time markers are nanoseconds, NOT milliseconds, " +
                    "summed over all samples of the last completed frame (SumAllSamplesInFrame). -1 = invalid or empty.");
                writer.WriteLine("12 fixed priority probes in this order; probes missing from this player are listed and stay -1. Missing descriptions are unavailable, not inferred.");
                writer.WriteLine("index\tname\tcategory\tunitType\tdataType\tValidAtStart");
                foreach (var entry in selected)
                {
                    int index = _count++;
                    _recorders[index] = ProfilerRecorders.Open(entry.category, entry.name, true);
                    writer.WriteLine(index + "\t" + entry.name + "\t" + entry.category.Name + "\t" + entry.unit + "\t" + entry.data + "\t" + _recorders[index].Valid);
                }
                writer.WriteLine("ALL available handles containing Shadow or Cull (ordinal name order):");
                foreach (var entry in available)
                    writer.WriteLine(entry.name + "\t" + entry.category.Name + "\t" + entry.unit + "\t" + entry.data);
                if (discoveryError != null)
                    writer.WriteLine("Discovery error: " + discoveryError);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }
    internal void Sample(int row)
    {
        int offset = row * Width;
        for (int i = 0; i < _count; i++)
        {
            var r = _recorders[i];
            _values[offset + i] = r.Valid && r.Count > 0 ? r.LastValue : -1;
        }
    }
    internal void WriteHeader(TextWriter writer)
    {
        for (int i = 0; i < _count; i++)
            writer.Write(",shadowRec" + i);
    }
    internal void WriteRow(TextWriter writer, int row)
    {
        for (int i = 0; i < _count; i++)
        {
            writer.Write(',');
            writer.Write(_values[row * Width + i].ToString(CultureInfo.InvariantCulture));
        }
    }
    internal void Dispose()
    {
        for (int i = 0; i < _count; i++)
            _recorders[i].Dispose();
    }
}
