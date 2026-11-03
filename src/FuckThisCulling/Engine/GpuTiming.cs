using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The managed side of the native D3D11 timing helper (<c>FuckThisCullingTiming.dll</c>, built from <c>native/GpuTiming.cpp</c>): GPU timestamps of the Hi-Z and query
/// passes. The helper's plugin event (<see cref="Callback"/>) is issued from the query command buffer; <see cref="Drain"/> takes the finished records on the main thread.
/// </summary>
/// <remarks>
/// Optional instrumentation behind the <c>GpuTimers</c> setting. The constructor throws when the helper cannot be used; the owner logs once and runs without timing.
/// The native module is loaded once per process and stays loaded.
/// </remarks>
internal sealed class GpuTiming : IDisposable
{
    /// <summary>One native timestamp record, filled by the helper on <see cref="Drain"/>. The layout is the native struct's: 24 bytes, checked by the constructor.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Record
    {
        /// <summary>The token of the query whose packet the plugin events carried, and a reserved field the managed side never reads.</summary>
        internal int token, reserved;
        /// <summary>The GPU time of the Hi-Z pass and of the query pass, in milliseconds.</summary>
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

    /// <summary>The native plugin-event function pointer for <c>CommandBuffer.IssuePluginEventAndData</c>; zero after <see cref="Dispose"/>.</summary>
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

    /// <summary>Loads the native helper (once per process) and initializes it for a texture.</summary>
    /// <param name="directory">The folder that contains <c>FuckThisCullingTiming.dll</c>.</param>
    /// <param name="texture">The Hi-Z texture whose native pointer initializes the helper.</param>
    /// <exception cref="InvalidOperationException">The record layout differs from the native one, the module cannot be loaded, the initialization fails or the helper exposes no plugin event.</exception>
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

    /// <summary>Takes the finished records from the helper: the last pass times, the accumulated total and the sample count advance per record; the drop and invalid counts are those of this drain.</summary>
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

    /// <summary>Shuts the helper down; repeated calls do nothing.</summary>
    public void Dispose()
    {
        if (Callback != IntPtr.Zero)
        {
            ftfx25_gpu_shutdown();
            Callback = IntPtr.Zero;
        }
    }
}
