using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using static FuckThisCulling.Diagnostics.DiagnosticFormat;
using Counter = FuckThisCulling.Diagnostics.RuntimeMetrics.Counter;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// Cumulative counters of one <see cref="RuntimeMetrics"/> capture and their per-sample deltas. Owned by the capture;
/// counters are atomic, the delta storage and background-audit snapshot are main-thread only.
/// </summary>
internal sealed class CounterLedger
{
    // Counter deltas are by far the largest storage (Width*8 B per sampled row, about 1.4 KB), so they are allocated in
    // ChunkRows-row chunks as the capture grows instead of up front: a capture costs memory in proportion to its length.
    // Peak at the 72000-row capacity is 71 chunks, about 105 MB.
    private const int ChunkRowsShift = 10;
    private const int ChunkRows = 1 << ChunkRowsShift;
    private const int BackgroundAuditReasonCount = (int)Counter.CoverageMovable - (int)Counter.EligibilityRetired + 1;
    private static readonly int Width = (int)Counter.Count;
    private readonly long[] _backgroundAuditReasons = new long[BackgroundAuditReasonCount];
    private readonly long[] _total = new long[Width];
    private readonly long[] _previous = new long[Width];
    private readonly List<long[]> _deltaChunks = new List<long[]>();

    /// <summary>Atomically adds <paramref name="value"/> to the cumulative total of <paramref name="counter"/>.</summary>
    internal void Add(Counter counter, long value)
    {
        Interlocked.Add(ref _total[(int)counter], value);
    }

    /// <summary>Atomic read of the cumulative total of <paramref name="counter"/>.</summary>
    internal long Read(Counter counter) => Interlocked.Read(ref _total[(int)counter]);

    /// <summary>Snapshots the global eligibility/coverage reason totals the background audit batch is measured against.</summary>
    internal void SnapshotBackgroundAuditReasons()
    {
        for (int i = 0; i < BackgroundAuditReasonCount; i++)
            _backgroundAuditReasons[i] = Interlocked.Read(ref _total[(int)Counter.EligibilityRetired + i]);
    }

    /// <summary>Adds the reason-total growth since <see cref="SnapshotBackgroundAuditReasons"/> to the BackgroundAudit* counters.</summary>
    internal void CommitBackgroundAuditReasons()
    {
        for (int i = 0; i < BackgroundAuditReasonCount; i++)
        {
            Add((Counter)((int)Counter.BackgroundAuditEligibilityRetired + i),
                Interlocked.Read(ref _total[(int)Counter.EligibilityRetired + i]) - _backgroundAuditReasons[i]);
        }
    }

    /// <summary>Allocates the delta chunk that holds <paramref name="row"/> when the capture has grown into a new one.</summary>
    internal void Reserve(int row)
    {
        while (_deltaChunks.Count <= (row >> ChunkRowsShift))
            _deltaChunks.Add(new long[ChunkRows * Width]);
    }

    /// <summary>Stores the totals growth since the previous capture as the deltas of <paramref name="row"/>; the row's chunk must be reserved.</summary>
    internal void Capture(int row)
    {
        var chunk = _deltaChunks[row >> ChunkRowsShift];
        int chunkBase = (row & (ChunkRows - 1)) * Width;
        for (int c = 0; c < Width; c++)
        {
            long value = Interlocked.Read(ref _total[c]);
            chunk[chunkBase + c] = value - _previous[c];
            _previous[c] = value;
        }
    }

    /// <summary>Appends the comma-prefixed counter deltas of <paramref name="row"/> to a CSV row.</summary>
    internal void AppendRow(StringBuilder b, int row)
    {
        var chunk = _deltaChunks[row >> ChunkRowsShift];
        int chunkBase = (row & (ChunkRows - 1)) * Width;
        for (int c = 0; c < Width; c++)
        {
            b.Append(',');
            long v = chunk[chunkBase + c];
            b.Append(((Counter)c).ToString().EndsWith("Ms", StringComparison.Ordinal) ? R(v / 1000000.0) : v.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Writes the totals sidecar, including the unsampled final interval.</summary>
    internal void WriteTotals(StreamWriter writer)
    {
        writer.WriteLine("counter,unit,cumulative,sampledCumulative,unsampledFinalDelta");
        for (int c = 0; c < Width; c++)
        {
            string name = ((Counter)c).ToString();
            bool ms = name.EndsWith("Ms", StringComparison.Ordinal);
            long value = Interlocked.Read(ref _total[c]);
            writer.WriteLine(string.Join(",", name, ms ? "ms" : "count",
                ms ? R(value / 1000000.0) : value.ToString(CultureInfo.InvariantCulture),
                ms ? R(_previous[c] / 1000000.0) : _previous[c].ToString(CultureInfo.InvariantCulture),
                ms ? R((value - _previous[c]) / 1000000.0) : (value - _previous[c]).ToString(CultureInfo.InvariantCulture)));
        }
    }
}
