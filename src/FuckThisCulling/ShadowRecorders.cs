using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;

namespace FuckThisCulling
{
    // Discovery and metadata allocation happen only at capture start; Sample is fixed-storage.
    internal sealed class ShadowRecorders
    {
        const int Width=12;
        readonly ProfilerRecorder[] recorders=new ProfilerRecorder[Width];
        readonly long[] values=new long[72000*Width];
        int count;
        sealed class Entry
        {
            internal string name,unit="unavailable",data="unavailable";
            internal ProfilerCategory category;
        }
        // Fixed priority: caster count, shadow-map render (main + job threads), caster culling/setup, distant-shadow draws.
        static readonly string[] Priority={"Shadow Casters Count","Shadows.RenderShadowMap","Shadows.RenderJobDir","Shadows.RenderJobSpot","Shadows.RenderJobPoint",
            "Shadows.CullShadowCastersDirectional","Shadows.CullShadowCastersLocal","Shadows.PrepareShadowmap","Shadows.ExtractCasters","Shadows.SplitAndSortCasters","Culling","DistantShadowObjects"};
        static int Compare(Entry a,Entry b)
        {int n=StringComparer.Ordinal.Compare(a.name,b.name);return n!=0?n:StringComparer.Ordinal.Compare(a.category.Name,b.category.Name);}
        static ProfilerRecorder Open(Entry entry)
        {try{return ProfilerRecorder.StartNew(entry.category,entry.name,1,ProfilerRecorderOptions.Default|ProfilerRecorderOptions.SumAllSamplesInFrame);}catch{return default(ProfilerRecorder);}}
        internal void Start(string output)
        {
            Dispose();count=0;
            var handles=new List<ProfilerRecorderHandle>();var available=new List<Entry>();var selected=new List<Entry>();
            string discoveryError=null;
            try
            {
                ProfilerRecorderHandle.GetAvailable(handles);
                foreach(var handle in handles)
                {
                    var d=ProfilerRecorderHandle.GetDescription(handle);string name=d.Name;
                    if(name.IndexOf("Shadow",StringComparison.OrdinalIgnoreCase)<0&&name.IndexOf("Cull",StringComparison.OrdinalIgnoreCase)<0)continue;
                    available.Add(new Entry{name=name,category=d.Category,unit=d.UnitType.ToString(),data=d.DataType.ToString()});
                }
            }
            catch(Exception error){discoveryError=error.GetType().Name+": "+error.Message;}
            available.Sort(Compare);
            // Reserve the priority probes in fixed order, even when absent in this player.
            foreach(string name in Priority)
            {
                var entry=available.Find(e=>e.name==name);
                selected.Add(entry??new Entry{name=name,category=ProfilerCategory.Render});
            }
            try
            {
                using(var writer=new StreamWriter(output+".shadow-recorders.txt"))
                {
                    writer.WriteLine("Raw ProfilerRecorder.LastValue units; time markers are nanoseconds, NOT milliseconds, summed over all samples of the last completed frame (SumAllSamplesInFrame). -1 = invalid or empty.");
                    writer.WriteLine("12 fixed priority probes in this order; probes missing from this player are listed and stay -1. Missing descriptions are unavailable, not inferred.");
                    writer.WriteLine("index\tname\tcategory\tunitType\tdataType\tValidAtStart");
                    foreach(var entry in selected)
                    {
                        int index=count++;recorders[index]=Open(entry);
                        writer.WriteLine(index+"\t"+entry.name+"\t"+entry.category.Name+"\t"+entry.unit+"\t"+entry.data+"\t"+recorders[index].Valid);
                    }
                    writer.WriteLine("ALL available handles containing Shadow or Cull (ordinal name order):");
                    foreach(var entry in available)writer.WriteLine(entry.name+"\t"+entry.category.Name+"\t"+entry.unit+"\t"+entry.data);
                    if(discoveryError!=null)writer.WriteLine("Discovery error: "+discoveryError);
                }
            }
            catch{Dispose();throw;}
        }
        internal void Sample(int row)
        {
            int offset=row*Width;
            for(int i=0;i<count;i++){var r=recorders[i];values[offset+i]=r.Valid&&r.Count>0?r.LastValue:-1;}
        }
        internal void WriteHeader(TextWriter writer)
        {for(int i=0;i<count;i++)writer.Write(",shadowRec"+i);}
        internal void WriteRow(TextWriter writer,int row)
        {for(int i=0;i<count;i++){writer.Write(',');writer.Write(values[row*Width+i].ToString(CultureInfo.InvariantCulture));}}
        internal void Dispose(){for(int i=0;i<count;i++)recorders[i].Dispose();}
    }
}
