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

    internal double HiZ;
    internal double Query;
    internal double TotalMs;
    internal int Drops;
    internal int Invalid;
    internal int Samples;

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
        int count = ftfx25_gpu_take(_records, _records.Length, out Drops, out Invalid);
        for (int i = 0; i < count; i++)
        {
            HiZ = _records[i].hizMs;
            Query = _records[i].queryMs;
            TotalMs += HiZ + Query;
            Samples++;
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
