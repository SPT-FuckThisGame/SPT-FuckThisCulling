using System;
using System.Text;
using static FuckThisCulling.Diagnostics.DiagnosticFormat;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// Fixed-capacity per-sample columns of one <see cref="RuntimeMetrics"/> capture (about 5 MB at capacity): frame, mode, engine epoch,
/// capture seconds, GC collection deltas, callback thread and profiler values. Main-thread only; the counter deltas live in <see cref="CounterLedger"/>.
/// </summary>
internal sealed class SampleRows
{
    /// <summary>Maximum sampled rows per capture; <see cref="RuntimeMetrics.Sample"/> returns -1 beyond it.</summary>
    internal const int Capacity = 72000;
    private readonly double[] _seconds = new double[Capacity];
    private readonly int[] _frames = new int[Capacity];
    private readonly int[] _modes = new int[Capacity];
    private readonly int[] _epochs = new int[Capacity];
    private readonly int[] _gc0 = new int[Capacity];
    private readonly int[] _gc1 = new int[Capacity];
    private readonly int[] _gc2 = new int[Capacity];
    private readonly long[] _profilerMain = new long[Capacity];
    private readonly long[] _profilerRender = new long[Capacity];
    private readonly long[] _profilerGc = new long[Capacity];
    private readonly long[] _profilerAllocated = new long[Capacity];
    private readonly int[] _callbackThreads = new int[Capacity];
    private int _count;
    private int _lastGc0;
    private int _lastGc1;
    private int _lastGc2;

    /// <summary>Number of rows sampled so far.</summary>
    internal int Count => _count;

    /// <summary>True once <see cref="Capacity"/> rows were sampled.</summary>
    internal bool Full => _count == Capacity;

    /// <summary>Records the GC collection counts that the first row's deltas are measured against.</summary>
    internal void CaptureGcBaseline()
    {
        _lastGc0 = GC.CollectionCount(0);
        _lastGc1 = GC.CollectionCount(1);
        _lastGc2 = GC.CollectionCount(2);
    }

    /// <summary>Appends a row and stores its frame, mode, epoch and capture seconds. Returns the row index.</summary>
    internal int Open(int frame, int mode, int epoch, double seconds)
    {
        int row = _count++;
        _frames[row] = frame;
        _modes[row] = mode;
        _epochs[row] = epoch;
        _seconds[row] = seconds;
        return row;
    }

    /// <summary>Stores the GC collection deltas since the previous row plus the callback thread and profiler values of <paramref name="row"/>.</summary>
    internal void Record(int row, int callbackThread, ProfilerRecorderSet profilers)
    {
        int n = GC.CollectionCount(0);
        _gc0[row] = n - _lastGc0;
        _lastGc0 = n;
        n = GC.CollectionCount(1);
        _gc1[row] = n - _lastGc1;
        _lastGc1 = n;
        n = GC.CollectionCount(2);
        _gc2[row] = n - _lastGc2;
        _lastGc2 = n;
        _callbackThreads[row] = callbackThread;
        _profilerMain[row] = profilers.ReadMain();
        _profilerRender[row] = profilers.ReadRender();
        _profilerGc[row] = profilers.ReadGc();
        _profilerAllocated[row] = profilers.ReadAllocated();
    }

    /// <summary>Appends the fixed leading columns of the CSV row of <paramref name="row"/>, up to and including aggregationValid.</summary>
    internal void AppendLeading(StringBuilder b, int row, int mainThread, bool aggregationValid)
    {
        b.Append(R(_seconds[row])).Append(',').Append(_epochs[row]).Append(',').Append(_frames[row]).Append(',').Append(_modes[row])
            .Append(',').Append(_gc0[row]).Append(',').Append(_gc1[row]).Append(',').Append(_gc2[row]);
        b.Append(',').Append(_profilerMain[row] < 0 ? "NaN" : R(_profilerMain[row] / 1000000.0))
            .Append(',').Append(_profilerRender[row] < 0 ? "NaN" : R(_profilerRender[row] / 1000000.0))
            .Append(',').Append(_profilerGc[row] < 0 ? "NaN" : R(_profilerGc[row] / 1000000.0))
            .Append(',').Append(_profilerAllocated[row]);
        b.Append(",-1,-1,").Append(_callbackThreads[row]).Append(',').Append(mainThread).Append(',').Append(aggregationValid ? 1 : 0);
    }
}
