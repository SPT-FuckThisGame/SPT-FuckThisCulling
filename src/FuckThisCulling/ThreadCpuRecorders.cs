using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEngine;

namespace FuckThisCulling
{
    // Handles and names are discovered once. Sampling performs only counter reads
    // and arithmetic; busy cycles do not include time spent waiting for presentation.
    internal sealed class ThreadCpuRecorders : IDisposable
    {
        const uint QueryLimitedInformation=0x0800;
        const uint SnapshotThreads=0x00000004;
        const int NoMoreFiles=18;
        [StructLayout(LayoutKind.Sequential)]
        struct ThreadEntry
        {
            internal uint size,usage,id,processId;
            internal int basePriority,deltaPriority;
            internal uint flags;
        }
        struct ThreadCounter
        {
            internal IntPtr handle;
            internal uint id;
            internal string name;
            internal ulong previous;
            internal bool live,dropped,regressed;
        }
        ThreadCounter[] main=Array.Empty<ThreadCounter>(),render=Array.Empty<ThreadCounter>(),jobs=Array.Empty<ThreadCounter>();
        readonly Func<IntPtr,ulong?> threadReader;
        readonly Func<ulong?> processReader;
        IntPtr processHandle;
        ulong processPrevious;
        bool active,processAvailable,processDropped;
        int tscMhz=-1;
        string discoveryNote="not started";
        internal ThreadCpuRecorders(){}
        internal ThreadCpuRecorders(Func<IntPtr,ulong?> threadReader,Func<ulong?> processReader)
        {this.threadReader=threadReader??throw new ArgumentNullException(nameof(threadReader));this.processReader=processReader??throw new ArgumentNullException(nameof(processReader));}

        [DllImport("kernel32",SetLastError=true)] static extern IntPtr OpenThread(uint access,[MarshalAs(UnmanagedType.Bool)] bool inherit,uint id);
        [DllImport("kernel32",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool QueryThreadCycleTime(IntPtr thread,out ulong cycles);
        [DllImport("kernel32",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool QueryProcessCycleTime(IntPtr process,out ulong cycles);
        [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32")] static extern uint GetCurrentProcessId();
        [DllImport("kernel32",SetLastError=true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags,uint processId);
        [DllImport("kernel32",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool Thread32First(IntPtr snapshot,ref ThreadEntry entry);
        [DllImport("kernel32",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool Thread32Next(IntPtr snapshot,ref ThreadEntry entry);
        [DllImport("kernel32",CharSet=CharSet.Unicode)] static extern int GetThreadDescription(IntPtr thread,out IntPtr description);
        [DllImport("kernel32")] static extern IntPtr LocalFree(IntPtr memory);
        [DllImport("kernel32",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool CloseHandle(IntPtr handle);

        bool ReadThread(IntPtr handle,out ulong cycles)
        {
            if(threadReader!=null){var value=threadReader(handle);cycles=value.GetValueOrDefault();return value.HasValue;}
            try{return QueryThreadCycleTime(handle,out cycles);}catch(Exception error){Note("thread cycle query",error);cycles=0;return false;}
        }
        bool ReadProcess(out ulong cycles)
        {
            if(processReader!=null){var value=processReader();cycles=value.GetValueOrDefault();return value.HasValue;}
            try{return QueryProcessCycleTime(processHandle,out cycles);}catch(Exception error){Note("process cycle query",error);cycles=0;return false;}
        }
        // Every fallback keeps its capture running; the column group reads unavailable. One line per failure kind per process.
        static void Note(string what,Exception error)
        {Log.InfoOnce("cpu-cycles:"+what,"CPU cycle recorders: "+what+" failed ("+error.GetType().Name+": "+error.Message+"); affected columns stay -1");}
        void Close(ref ThreadCounter counter)
        {
            if(counter.handle!=IntPtr.Zero&&threadReader==null)CloseHandle(counter.handle);
            counter.handle=IntPtr.Zero;counter.live=false;
        }
        void Release(ThreadCounter[] counters)
        {for(int i=0;i<counters.Length;i++)Close(ref counters[i]);}
        static bool Description(IntPtr handle,out string name)
        {
            IntPtr text=IntPtr.Zero;name=null;
            try
            {
                if(GetThreadDescription(handle,out text)<0)return false;
                name=Marshal.PtrToStringUni(text)??"";return true;
            }
            finally{if(text!=IntPtr.Zero)LocalFree(text);}
        }
        void Baseline(ThreadCounter[] counters)
        {
            bool valid=counters.Length>0;
            for(int i=0;i<counters.Length;i++)
            {
                ulong cycles;
                if(counters[i].handle==IntPtr.Zero||!ReadThread(counters[i].handle,out cycles)){valid=false;continue;}
                counters[i].previous=cycles;counters[i].live=true;
            }
            // A partial initial worker sum would silently undercount this capture.
            if(!valid)Release(counters);
        }
        void Reset()
        {
            Dispose();main=Array.Empty<ThreadCounter>();render=Array.Empty<ThreadCounter>();jobs=Array.Empty<ThreadCounter>();
            processDropped=false;tscMhz=-1;discoveryNote="unavailable";
        }
        internal void Start()
        {
            Reset();
            if(Application.isEditor||Application.platform!=RuntimePlatform.WindowsPlayer){discoveryNote="unsupported platform or Editor";return;}
            uint id=0;int jobCount=0,renderCount=0;bool discovered=true;
            try
            {
                id=GetCurrentThreadId();
                main=new[]{new ThreadCounter{id=id,name="capture main thread",handle=OpenThread(QueryLimitedInformation,false,id)}};
                Baseline(main);
            }
            catch(Exception error){Note("main thread open",error);Release(main);}
            try{processHandle=GetCurrentProcess();processAvailable=ReadProcess(out processPrevious);}
            catch(Exception error){Note("process handle",error);processAvailable=false;}
            IntPtr snapshot=IntPtr.Zero;
            try
            {
                uint processId=GetCurrentProcessId();
                // Unity Mono's Process.Threads returns null entries. Toolhelp
                // provides one stable startup snapshot without managed wrappers.
                snapshot=CreateToolhelp32Snapshot(SnapshotThreads,0);
                if(snapshot==IntPtr.Zero||snapshot==new IntPtr(-1))discovered=false;
                else
                {
                    uint entrySize=(uint)Marshal.SizeOf<ThreadEntry>();var entry=new ThreadEntry{size=entrySize};int threadCount=0;
                    bool found=Thread32First(snapshot,ref entry);
                    if(!found)discovered=false;
                    while(found)
                    {
                        if(entry.processId==processId)threadCount++;
                        entry.size=entrySize;found=Thread32Next(snapshot,ref entry);
                    }
                    if(Marshal.GetLastWin32Error()!=NoMoreFiles||threadCount==0)discovered=false;
                    if(discovered)
                    {
                        render=new ThreadCounter[1];jobs=new ThreadCounter[threadCount];
                        entry.size=entrySize;found=Thread32First(snapshot,ref entry);
                        if(!found)discovered=false;
                        while(found)
                        {
                            if(entry.processId==processId)
                            {
                                IntPtr handle=IntPtr.Zero;
                                try
                                {
                                    uint threadId=entry.id;handle=OpenThread(QueryLimitedInformation,false,threadId);
                                    string name;
                                    if(handle==IntPtr.Zero||!Description(handle,out name))discovered=false;
                                    else
                                    {
                                        if(threadId==id&&main.Length>0)main[0].name=name.Length==0?"capture main thread":name;
                                        if(name=="UnityGfxDeviceWorker")
                                        {
                                            if(renderCount!=0)discovered=false;
                                            else{render[renderCount++]=new ThreadCounter{handle=handle,id=threadId,name=name};handle=IntPtr.Zero;}
                                        }
                                        else if(name.StartsWith("Job.Worker",StringComparison.Ordinal)||name.StartsWith("Background Job.Worker",StringComparison.Ordinal))
                                        {jobs[jobCount++]=new ThreadCounter{handle=handle,id=threadId,name=name};handle=IntPtr.Zero;}
                                    }
                                }
                                catch(Exception error){Note("thread description",error);discovered=false;}
                                finally{if(handle!=IntPtr.Zero)CloseHandle(handle);}
                            }
                            entry.size=entrySize;found=Thread32Next(snapshot,ref entry);
                        }
                        if(Marshal.GetLastWin32Error()!=NoMoreFiles)discovered=false;
                    }
                }
            }
            catch(Exception error){Note("thread enumeration",error);discovered=false;}
            finally{if(snapshot!=IntPtr.Zero&&snapshot!=new IntPtr(-1))CloseHandle(snapshot);}
            Array.Resize(ref render,renderCount);Array.Resize(ref jobs,jobCount);
            if(discovered){Baseline(render);Baseline(jobs);discoveryNote="startup snapshot; no rediscovery";}
            else{Release(render);Release(jobs);discoveryNote="thread enumeration/open/description failed; render and job categories unavailable";}
            tscMhz=ReadTscMhz();active=true;
        }
        static int ReadTscMhz()
        {
            // Registry lives in mscorlib on Unity Mono and a separate assembly on
            // other runtimes. Startup-only reflection avoids another runtime dependency.
            try
            {
                var type=Type.GetType("Microsoft.Win32.Registry, mscorlib",false)??Type.GetType("Microsoft.Win32.Registry, Microsoft.Win32.Registry",false);
                if(type==null)return -1;
                var machine=type.GetField("LocalMachine",BindingFlags.Public|BindingFlags.Static)?.GetValue(null);
                if(machine==null)return -1;
                using(var key=(IDisposable)machine.GetType().GetMethod("OpenSubKey",new[]{typeof(string)}).Invoke(machine,new object[]{@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"}))
                {
                    if(key==null)return -1;
                    object value=key.GetType().GetMethod("GetValue",new[]{typeof(string)}).Invoke(key,new object[]{"~MHz"});
                    int mhz=value is int?(int)value:-1;return mhz>0?mhz:-1;
                }
            }
            catch(Exception error){Note("TSC frequency read",error);return -1;}
        }
        ThreadCounter[] TestThreads(IntPtr[] handles,string name)
        {
            if(handles==null)return Array.Empty<ThreadCounter>();
            var counters=new ThreadCounter[handles.Length];
            for(int i=0;i<handles.Length;i++)counters[i]=new ThreadCounter{handle=handles[i],id=(uint)handles[i].ToInt64(),name=name};
            return counters;
        }
        internal void StartForTesting(IntPtr mainThread,IntPtr[] renderThreads,IntPtr[] jobThreads)
        {
            if(threadReader==null)throw new InvalidOperationException("Injected readers required");
            Reset();main=TestThreads(mainThread==IntPtr.Zero?null:new[]{mainThread},"capture main thread");
            render=TestThreads(renderThreads,"UnityGfxDeviceWorker");jobs=TestThreads(jobThreads,"Job.Worker fixture");
            Baseline(main);Baseline(render);Baseline(jobs);processAvailable=ReadProcess(out processPrevious);
            discoveryNote="injected readers; non-live fixture";active=true;
        }
        long Delta(ThreadCounter[] counters)
        {
            bool any=false;ulong total=0;
            for(int i=0;i<counters.Length;i++)
            {
                if(!counters[i].live)continue;
                ulong cycles;bool read=ReadThread(counters[i].handle,out cycles);
                if(!read||cycles<counters[i].previous)
                {
                    counters[i].dropped=true;counters[i].regressed=read&&cycles<counters[i].previous;Close(ref counters[i]);continue;
                }
                total+=cycles-counters[i].previous;counters[i].previous=cycles;any=true;
            }
            return any?(long)(total/1000):-1;
        }
        internal void Sample(out long mainThreadKcycles,out long renderThreadKcycles,out long jobWorkerKcycles,out long processKcycles)
        {
            mainThreadKcycles=renderThreadKcycles=jobWorkerKcycles=processKcycles=-1;
            if(!active)return;
            mainThreadKcycles=Delta(main);renderThreadKcycles=Delta(render);jobWorkerKcycles=Delta(jobs);
            if(!processAvailable)return;
            ulong cycles;
            if(!ReadProcess(out cycles)||cycles<processPrevious){processAvailable=false;processDropped=true;return;}
            processKcycles=(long)((cycles-processPrevious)/1000);processPrevious=cycles;
        }
        internal static void WriteHeader(TextWriter writer)
        {writer.Write(",mainThreadKcycles,renderThreadKcycles,jobWorkerKcycles,processKcycles");}
        internal static void WriteRow(TextWriter writer,long mainThreadKcycles,long renderThreadKcycles,long jobWorkerKcycles,long processKcycles)
        {
            writer.Write(',');writer.Write(mainThreadKcycles.ToString(CultureInfo.InvariantCulture));
            writer.Write(',');writer.Write(renderThreadKcycles.ToString(CultureInfo.InvariantCulture));
            writer.Write(',');writer.Write(jobWorkerKcycles.ToString(CultureInfo.InvariantCulture));
            writer.Write(',');writer.Write(processKcycles.ToString(CultureInfo.InvariantCulture));
        }
        static void WriteThreads(TextWriter writer,string category,ThreadCounter[] counters)
        {
            writer.Write(category);writer.Write('[');
            for(int i=0;i<counters.Length;i++)
            {
                if(i>0)writer.Write(';');writer.Write(counters[i].id.ToString(CultureInfo.InvariantCulture));writer.Write(':');
                writer.Write((counters[i].name??"").Replace('\r',' ').Replace('\n',' '));
            }
            writer.Write(']');
        }
        internal void WriteMetadata(TextWriter writer)
        {
            writer.WriteLine("tsc_mhz="+tscMhz.ToString(CultureInfo.InvariantCulture));
            writer.WriteLine("tsc_mhz_note=registry ~MHz; nominal TSC rate on invariant-TSC CPUs, not measured effective core frequency");
            writer.WriteLine("logical_processors="+Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture));
            writer.Write("cpu_threads=");WriteThreads(writer,"main",main);writer.Write(' ');WriteThreads(writer,"render",render);writer.Write(' ');WriteThreads(writer,"jobs",jobs);writer.WriteLine();
            writer.WriteLine("cpu_thread_discovery="+discoveryNote);
        }
        internal void WriteNotes(TextWriter writer)
        {
            writer.Write("cpu_thread_notes=");bool any=false;
            foreach(var counters in new[]{main,render,jobs})
                for(int i=0;i<counters.Length;i++)if(counters[i].dropped)
                {
                    if(any)writer.Write(';');any=true;writer.Write(counters[i].id.ToString(CultureInfo.InvariantCulture));
                    writer.Write(counters[i].regressed?":cycle counter decreased; dropped":":QueryThreadCycleTime failed (thread may have exited); dropped");
                }
            if(processDropped){if(any)writer.Write(';');any=true;writer.Write("QueryProcessCycleTime failed or decreased; unavailable thereafter");}
            if(!any)writer.Write("none");writer.WriteLine();
        }
        public void Dispose()
        {active=false;Release(main);Release(render);Release(jobs);processHandle=IntPtr.Zero;processAvailable=false;}
    }
}
