using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// Render-side profiler recorders of one benchmark capture: SetPass calls, triangles, vertices, camera render time and wait-for-present time
/// (the preferred GfxThread marker, else the fallback marker). Discovery allocates only at capture start; sampling keeps raw values in fixed
/// storage. Owned by <see cref="Benchmark"/>; a recorder whose description is missing or has the wrong unit stays unavailable (-1).
/// </summary>
internal sealed class RenderRecorders
{
    private const int Width = 5;
    private const string PreferredWait = "Gfx.WaitForPresentOnGfxThread";
    private const string FallbackWait = "Gfx.WaitForPresent";
    private static readonly string[] Names = ["SetPass Calls Count", "Triangles Count", "Vertices Count", "Camera.Render"];
    private readonly ProfilerRecorder[] _recorders = new ProfilerRecorder[Width];
    private readonly long[] _values = new long[72000 * Width];
    /// <summary>Name of the wait-for-present marker whose values fill the last column, or <c>unavailable</c>; written to the benchmark metadata.</summary>
    internal string WaitForPresentMarker { get; private set; } = "unavailable";
    /// <summary>Description of one discovered profiler marker.</summary>
    private sealed class RecorderMarker
    {
        /// <summary>Marker name.</summary>
        internal string name;
        /// <summary>Unit type of the marker description, for example <c>TimeNanoseconds</c> or <c>Count</c>.</summary>
        internal string unit;
        /// <summary>Profiler category the marker belongs to.</summary>
        internal ProfilerCategory category;
    }
    private static ProfilerRecorder Open(RecorderMarker entry, bool time)
    {
        // Missing or mismatched descriptions are unavailable, never inferred from a name.
        if (entry == null || entry.unit != (time ? "TimeNanoseconds" : "Count"))
            return default;
        return ProfilerRecorders.Open(entry.category, entry.name, true);
    }
    /// <summary>Discovers the available render markers and opens their recorders. Disposes earlier recorders first; a discovery failure is logged once and leaves every column -1.</summary>
    internal void Start()
    {
        Dispose();
        WaitForPresentMarker = "unavailable";
        var handles = new List<ProfilerRecorderHandle>();
        var selected = new RecorderMarker[Width];
        try
        {
            ProfilerRecorderHandle.GetAvailable(handles);
            foreach (var handle in handles)
            {
                var description = ProfilerRecorderHandle.GetDescription(handle);
                string name = description.Name;
                int index = Array.IndexOf(Names, name);
                if (name == PreferredWait)
                    index = 4;
                else if (name == FallbackWait && (selected[4] == null || selected[4].name != PreferredWait))
                    index = 4;
                if (index < 0)
                    continue;
                selected[index] = new RecorderMarker { name = name, unit = description.UnitType.ToString(), category = description.Category };
            }
        }
        catch (Exception error)
        {
            Log.InfoOnce("render-recorders-discovery", "Render profiler recorder discovery failed (" + error.GetType().Name + ": " +
                error.Message + "); render columns stay -1");
            return;
        }
        for (int i = 0; i < Width; i++)
            _recorders[i] = Open(selected[i], i >= 3);
        if (selected[4] != null)
            WaitForPresentMarker = selected[4].name;
    }
    /// <summary>Converts a raw recorder value to its CSV value: -1 when invalid, empty or negative, milliseconds for nanosecond time markers, otherwise the raw count.</summary>
    /// <param name="valid">Whether the recorder is valid.</param>
    /// <param name="sampleCount">Number of samples the recorder holds.</param>
    /// <param name="rawValue">Raw <c>LastValue</c> of the recorder.</param>
    /// <param name="nanoseconds">Whether the marker is a nanosecond time marker.</param>
    /// <returns>The converted value, or -1 when unavailable.</returns>
    internal static double ConvertRawValue(bool valid, int sampleCount, long rawValue, bool nanoseconds)
    {
        return !valid || sampleCount <= 0 || rawValue < 0 ? -1 : nanoseconds ? rawValue * 1e-6 : rawValue;
    }
    /// <summary>Stores the latest raw value of each recorder in <paramref name="row"/>; -1 when the recorder is invalid, empty or negative.</summary>
    /// <param name="row">Benchmark row index; the storage holds 72000 rows.</param>
    internal void Sample(int row)
    {
        int offset = row * Width;
        for (int i = 0; i < Width; i++)
        {
            var recorder = _recorders[i];
            bool valid = recorder.Valid;
            int samples = valid ? recorder.Count : 0;
            long raw = samples > 0 ? recorder.LastValue : -1;
            _values[offset + i] = raw >= 0 ? raw : -1;
        }
    }
    /// <summary>Writes the comma-prefixed render column names, in the order <see cref="WriteRow"/> writes values.</summary>
    /// <param name="writer">The CSV writer.</param>
    internal void WriteHeader(TextWriter writer)
    {
        writer.Write(",setPassCalls,triangles,vertices,cameraRenderMs,waitForPresentMs");
    }
    /// <summary>Writes the comma-prefixed values of <paramref name="row"/>: counts as stored, time markers in milliseconds, -1 for unavailable.</summary>
    /// <param name="writer">The CSV writer.</param>
    /// <param name="row">Benchmark row index.</param>
    internal void WriteRow(TextWriter writer, int row)
    {
        int offset = row * Width;
        for (int i = 0; i < Width; i++)
        {
            writer.Write(',');
            long raw = _values[offset + i];
            writer.Write(i < 3 ? raw.ToString(CultureInfo.InvariantCulture) : ConvertRawValue(true, 1, raw, true).ToString(CultureInfo.InvariantCulture));
        }
    }
    /// <summary>Disposes and clears every recorder; safe to call again.</summary>
    internal void Dispose()
    {
        for (int i = 0; i < Width; i++)
        {
            _recorders[i].Dispose();
            _recorders[i] = default;
        }
    }
}
