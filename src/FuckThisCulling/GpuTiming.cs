using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

namespace FuckThisCulling
{
    internal sealed class GpuTiming : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Record { internal int token,reserved; internal double hizMs,queryMs; }
        [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr LoadLibrary(string file);
        [DllImport("FuckThisCullingTiming",CallingConvention=CallingConvention.Cdecl)] static extern int ftfx25_gpu_init(IntPtr texture);
        [DllImport("FuckThisCullingTiming",CallingConvention=CallingConvention.Cdecl)] static extern IntPtr ftfx25_gpu_event();
        [DllImport("FuckThisCullingTiming",CallingConvention=CallingConvention.Cdecl)] static extern int ftfx25_gpu_take([Out] Record[] records,int capacity,out int drops,out int invalid);
        [DllImport("FuckThisCullingTiming",CallingConvention=CallingConvention.Cdecl)] static extern void ftfx25_gpu_shutdown();
        readonly Record[] records=new Record[128];
        static IntPtr module;
        internal IntPtr Callback { get; private set; }
        internal double HiZ,Query,TotalMs;
        internal int Drops,Invalid,Samples;
        internal GpuTiming(string directory,RenderTexture texture)
        {
            if(Marshal.SizeOf<Record>()!=24)throw new InvalidOperationException("GPU timing ABI mismatch");
            if(module==IntPtr.Zero)module=LoadLibrary(Path.Combine(directory,"FuckThisCullingTiming.dll"));
            if(module==IntPtr.Zero)throw new InvalidOperationException("Cannot load native timing helper");
            int result=ftfx25_gpu_init(texture.GetNativeTexturePtr());
            if(result!=0)throw new InvalidOperationException("GPU timing initialization failed: "+result);
            Callback=ftfx25_gpu_event();
            if(Callback==IntPtr.Zero){ftfx25_gpu_shutdown();throw new InvalidOperationException("Missing GPU event");}
        }
        internal void Drain()
        {
            int count=ftfx25_gpu_take(records,records.Length,out Drops,out Invalid);
            for(int i=0;i<count;i++){HiZ=records[i].hizMs;Query=records[i].queryMs;TotalMs+=HiZ+Query;Samples++;}
        }
        public void Dispose(){if(Callback!=IntPtr.Zero){ftfx25_gpu_shutdown();Callback=IntPtr.Zero;}}
    }
}
