using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;

namespace FuckThisCulling
{
    // Discovery allocates only at capture start; sampling keeps raw values in fixed storage.
    internal sealed class RenderRecorders
    {
        const int Width=5;
        const string PreferredWait="Gfx.WaitForPresentOnGfxThread",FallbackWait="Gfx.WaitForPresent";
        static readonly string[] Names={"SetPass Calls Count","Triangles Count","Vertices Count","Camera.Render"};
        readonly ProfilerRecorder[] recorders=new ProfilerRecorder[Width];
        readonly long[] values=new long[72000*Width];
        internal string WaitForPresentMarker {get;private set;}="unavailable";
        sealed class Entry
        {
            internal string name,unit;
            internal ProfilerCategory category;
        }
        static ProfilerRecorder Open(Entry entry,bool time)
        {
            // Missing or mismatched descriptions are unavailable, never inferred from a name.
            if(entry==null||entry.unit!=(time?"TimeNanoseconds":"Count"))return default(ProfilerRecorder);
            return ProfilerRecorders.Open(entry.category,entry.name,true);
        }
        internal void Start()
        {
            Dispose();WaitForPresentMarker="unavailable";
            var handles=new List<ProfilerRecorderHandle>();var selected=new Entry[Width];
            try
            {
                ProfilerRecorderHandle.GetAvailable(handles);
                foreach(var handle in handles)
                {
                    var description=ProfilerRecorderHandle.GetDescription(handle);
                    string name=description.Name;int index=Array.IndexOf(Names,name);
                    if(name==PreferredWait)index=4;
                    else if(name==FallbackWait&&(selected[4]==null||selected[4].name!=PreferredWait))index=4;
                    if(index<0)continue;
                    selected[index]=new Entry{name=name,unit=description.UnitType.ToString(),category=description.Category};
                }
            }
            catch(Exception error){Log.InfoOnce("render-recorders-discovery","Render profiler recorder discovery failed ("+error.GetType().Name+": "+error.Message+"); render columns stay -1");return;}
            for(int i=0;i<Width;i++)recorders[i]=Open(selected[i],i>=3);
            if(selected[4]!=null)WaitForPresentMarker=selected[4].name;
        }
        internal static double ConvertRawValue(bool valid,int sampleCount,long rawValue,bool nanoseconds)
        {return !valid||sampleCount<=0||rawValue<0?-1:nanoseconds?rawValue*1e-6:rawValue;}
        internal void Sample(int row)
        {
            int offset=row*Width;
            for(int i=0;i<Width;i++)
            {
                var recorder=recorders[i];bool valid=recorder.Valid;int samples=valid?recorder.Count:0;
                long raw=samples>0?recorder.LastValue:-1;values[offset+i]=raw>=0?raw:-1;
            }
        }
        internal void WriteHeader(TextWriter writer)
        {writer.Write(",setPassCalls,triangles,vertices,cameraRenderMs,waitForPresentMs");}
        internal void WriteRow(TextWriter writer,int row)
        {
            int offset=row*Width;
            for(int i=0;i<Width;i++)
            {
                writer.Write(',');long raw=values[offset+i];
                writer.Write(i<3?raw.ToString(CultureInfo.InvariantCulture):ConvertRawValue(true,1,raw,true).ToString(CultureInfo.InvariantCulture));
            }
        }
        internal void Dispose()
        {
            for(int i=0;i<Width;i++){recorders[i].Dispose();recorders[i]=default(ProfilerRecorder);}
        }
    }
}
