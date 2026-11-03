using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

namespace FuckThisCulling.Engine;

internal sealed class GpuTiming : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Record
    {
        internal int token, reserved;
        internal double hizMs, queryMs;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string file);

    [DllImport("FuckThisCullingTiming", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ftfx25_gpu_init(IntPtr texture);

    [DllImport("FuckThisCullingTiming", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr ftfx25_gpu_event();

    [DllImport("FuckThisCullingTiming", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ftfx25_gpu_take([Out] Record[] records, int capacity, out int drops, out int invalid);

    [DllImport("FuckThisCullingTiming", CallingConvention = CallingConvention.Cdecl)]
    private static extern void ftfx25_gpu_shutdown();

    private readonly Record[] _records = new Record[128];
    private static IntPtr _module;

    internal IntPtr Callback { get; private set; }

    private double _hiZ;
    private double _query;
    private double _totalMs;
    private int _drops;
    private int _invalid;
    private int _samples;

    /// <summary>The last GPU Hi-Z pass time in milliseconds.</summary>
    internal double HiZ => _hiZ;

    /// <summary>The last GPU query pass time in milliseconds.</summary>
    internal double Query => _query;

    /// <summary>The accumulated GPU time of both passes in milliseconds.</summary>
    internal double TotalMs => _totalMs;

    /// <summary>Timestamp records the native helper dropped in the last drain.</summary>
    internal int Drops => _drops;

    /// <summary>Timestamp records the native helper reported invalid in the last drain.</summary>
    internal int Invalid => _invalid;

    /// <summary>The number of completed timing samples.</summary>
    internal int Samples => _samples;

    internal GpuTiming(string directory, RenderTexture texture)
    {
        if (Marshal.SizeOf<Record>() != 24)
            throw new InvalidOperationException("GPU timing ABI mismatch");
        if (_module == IntPtr.Zero)
            _module = LoadLibrary(Path.Combine(directory, "FuckThisCullingTiming.dll"));
        if (_module == IntPtr.Zero)
            throw new InvalidOperationException("Cannot load native timing helper");
        int result = ftfx25_gpu_init(texture.GetNativeTexturePtr());
        if (result != 0)
            throw new InvalidOperationException("GPU timing initialization failed: " + result);
        Callback = ftfx25_gpu_event();
        if (Callback == IntPtr.Zero)
        {
            ftfx25_gpu_shutdown();
            throw new InvalidOperationException("Missing GPU event");
        }
    }

    internal void Drain()
    {
        int count = ftfx25_gpu_take(_records, _records.Length, out _drops, out _invalid);
        for (int i = 0; i < count; i++)
        {
            _hiZ = _records[i].hizMs;
            _query = _records[i].queryMs;
            _totalMs += _hiZ + _query;
            _samples++;
        }
    }

    public void Dispose()
    {
        if (Callback != IntPtr.Zero)
        {
            ftfx25_gpu_shutdown();
            Callback = IntPtr.Zero;
        }
    }
}
