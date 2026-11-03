using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// Shadow-related profiler recorders of one benchmark capture: 12 fixed-priority probes, reserved in order even when this player lacks them.
/// Discovery and metadata allocation happen only at capture start; sampling is fixed-storage. Owned by <see cref="Benchmark"/>.
/// </summary>
/// <remarks>
/// Values are raw <c>ProfilerRecorder.LastValue</c> units: time markers are nanoseconds, summed over all samples of the last completed frame; -1 is invalid or empty.
/// </remarks>
internal sealed class ShadowRecorders
{
    private const int Width = 12;
    private readonly ProfilerRecorder[] _recorders = new ProfilerRecorder[Width];
    private readonly long[] _values = new long[72000 * Width];
    private int _count;
    /// <summary>Description of one candidate profiler marker; <c>unit</c> and <c>data</c> stay <c>unavailable</c> for a probe missing from this player.</summary>
    private sealed class ShadowProbe
    {
        /// <summary>Marker name.</summary>
        internal string name;
        /// <summary>Unit type of the marker description.</summary>
        internal string unit = "unavailable";
        /// <summary>Data type of the marker description.</summary>
        internal string data = "unavailable";
        /// <summary>Profiler category the marker belongs to.</summary>
        internal ProfilerCategory category;
    }
    // Fixed priority: caster count, shadow-map render (main + job threads), caster culling/setup, distant-shadow draws.
    private static readonly string[] Priority =
    [
        "Shadow Casters Count", "Shadows.RenderShadowMap", "Shadows.RenderJobDir", "Shadows.RenderJobSpot", "Shadows.RenderJobPoint",
        "Shadows.CullShadowCastersDirectional", "Shadows.CullShadowCastersLocal", "Shadows.PrepareShadowmap", "Shadows.ExtractCasters",
        "Shadows.SplitAndSortCasters", "Culling", "DistantShadowObjects"
    ];
    private static int Compare(ShadowProbe a, ShadowProbe b)
    {
        int n = StringComparer.Ordinal.Compare(a.name, b.name);
        return n != 0 ? n : StringComparer.Ordinal.Compare(a.category.Name, b.category.Name);
    }
    /// <summary>
    /// Discovers markers whose name contains Shadow or Cull, opens the 12 priority probes and writes the provenance sidecar next to
    /// <paramref name="output"/>. Disposes earlier recorders first; a sidecar failure disposes them again and rethrows.
    /// </summary>
    /// <param name="output">The benchmark CSV path the sidecar name derives from.</param>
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
    /// <summary>Stores the latest raw value of each opened probe in <paramref name="row"/>; -1 when invalid or empty.</summary>
    /// <param name="row">Benchmark row index; the storage holds 72000 rows.</param>
    internal void Sample(int row)
    {
        int offset = row * Width;
        for (int i = 0; i < _count; i++)
        {
            var r = _recorders[i];
            _values[offset + i] = r.Valid && r.Count > 0 ? r.LastValue : -1;
        }
    }
    /// <summary>Writes the comma-prefixed names of the opened probe columns, in the order <see cref="WriteRow"/> writes values.</summary>
    /// <param name="writer">The CSV writer.</param>
    internal void WriteHeader(TextWriter writer)
    {
        for (int i = 0; i < _count; i++)
            writer.Write(",shadowRec" + i);
    }
    /// <summary>Writes the comma-prefixed raw values of <paramref name="row"/> for each opened probe.</summary>
    /// <param name="writer">The CSV writer.</param>
    /// <param name="row">Benchmark row index.</param>
    internal void WriteRow(TextWriter writer, int row)
    {
        for (int i = 0; i < _count; i++)
        {
            writer.Write(',');
            writer.Write(_values[row * Width + i].ToString(CultureInfo.InvariantCulture));
        }
    }
    /// <summary>Disposes every opened recorder.</summary>
    internal void Dispose()
    {
        for (int i = 0; i < _count; i++)
            _recorders[i].Dispose();
    }
}
