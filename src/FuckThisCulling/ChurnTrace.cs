using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine
    {
        sealed class TraceSession
        {
            internal struct Change { internal int frame,token,index,rendererId,incarnation,version,testedVersion;internal byte before,after; }
            internal struct Frame { internal int frame,token,source,cycle,confirmation;internal bool flipY,debug;internal Vector3 position;internal Quaternion rotation;internal Matrix4x4 projection,query; }
            internal byte[] previous;internal int[] flips,identities,incarnations;internal bool[] mixed;internal Change[] changes=new Change[300000];
            internal List<Frame> frames=new List<Frame>(256);internal int count,dropped,target,token,frame;internal string label;
            internal bool Complete=>frames.Count>=target;
        }
        TraceSession trace;
        internal bool TraceActive=>trace!=null;
        internal bool TraceComplete=>trace!=null&&trace.Complete;
        internal string StartTrace(string label,int frames=64)
        {
            if(trace!=null)throw new InvalidOperationException("Export existing trace first");
            trace=new TraceSession{previous=Enumerable.Repeat((byte)255,boxes.Length).ToArray(),flips=new int[boxes.Length],identities=new int[boxes.Length],incarnations=new int[boxes.Length],mixed=new bool[boxes.Length],label=label,target=Math.Min(256,Math.Max(8,frames))};
            return "Churn trace armed for "+trace.target+" consumed queries";
        }
        void TraceFrameBegin(Slot slot)
        {
            var t=trace;if(t==null||t.Complete)return;
            t.token=slot.token;t.frame=Time.frameCount;
            t.frames.Add(new TraceSession.Frame{frame=t.frame,token=slot.token,source=slot.frame,position=slot.position,rotation=slot.rotation,projection=slot.projection,query=slot.queryProjection,flipY=slot.flipY,debug=host.DebugVisible,cycle=NativeJitterCycleFrames,confirmation=EffectiveConfirmationQueries});
        }
        void TraceClassification(int index,byte value)
        {
            var t=trace;if(t==null||t.frames.Count==0||t.frames.Count>t.target||t.token!=retained?.token)return;
            var e=entries[index];
            if(t.identities[index]!=e.rendererId||t.incarnations[index]!=e.incarnation)
            {if(t.identities[index]!=0)t.mixed[index]=true;t.identities[index]=e.rendererId;t.incarnations[index]=e.incarnation;t.previous[index]=255;}
            byte previous=t.previous[index];t.previous[index]=value;
            if(previous==255||(previous&3)==(value&3))return;
            t.flips[index]++;
            if(t.count<t.changes.Length)t.changes[t.count++]=new TraceSession.Change{frame=t.frame,token=t.token,index=index,before=previous,after=value,rendererId=e.rendererId,incarnation=e.incarnation,version=e.version,testedVersion=e.dynamic&&retained.entryVersions!=null&&(!retained.coverageRecorded||retained.versionSnapshotValid)?retained.entryVersions[index]:0};else t.dropped++;
        }
        static string Csv(string text)=>"\""+(text??"").Replace("\"","\"\"")+"\"";
        static string F(float x)=>x.ToString("R",CultureInfo.InvariantCulture);
        internal string ExportTrace()
        {
            var t=trace;if(t==null)return "No trace";
            string directory=Path.Combine(host.Directory,"captures",t.label);Directory.CreateDirectory(directory);
            using(var writer=new StreamWriter(Path.Combine(directory,"frames.csv")))
            {
                writer.WriteLine("frame,token,sourceFrame,x,y,z,qx,qy,qz,qw,m00,m11,m02,m12,nativeJitterCycle,effectiveConfirmation,depthFlipY,debugVisible,queryM00,queryM11,queryM02,queryM12");
                foreach(var f in t.frames)writer.WriteLine(string.Join(",",f.frame,f.token,f.source,F(f.position.x),F(f.position.y),F(f.position.z),F(f.rotation.x),F(f.rotation.y),F(f.rotation.z),F(f.rotation.w),F(f.projection.m00),F(f.projection.m11),F(f.projection.m02),F(f.projection.m12),f.cycle,f.confirmation,f.flipY?1:0,f.debug?1:0,F(f.query.m00),F(f.query.m11),F(f.query.m02),F(f.query.m12)));
            }
            using(var writer=new StreamWriter(Path.Combine(directory,"changes.csv")))
            {
                writer.WriteLine("frame,token,index,fromState,toState,fromReason,toReason,rendererId,geometryVersion,testedVersion,incarnation");
                for(int i=0;i<t.count;i++){var c=t.changes[i];writer.WriteLine(string.Join(",",c.frame,c.token,c.index,c.before&3,c.after&3,c.before>>2,c.after>>2,c.rendererId,c.version,c.testedVersion,c.incarnation));}
            }
            using(var writer=new StreamWriter(Path.Combine(directory,"renderers.csv")))
            {
                writer.WriteLine("index,flips,kind,pcOwned,name,path,shader,mesh,active,enabled,forceOff,shadowMode,matrixChanged,centerX,centerY,centerZ,extentX,extentY,extentZ,dynamic,version,loot,interactive,window,rendererId,identityChangedDuringTrace,incarnation");
                foreach(int i in Enumerable.Range(0,entries.Count).Where(i=>t.flips[i]>0).OrderByDescending(i=>t.flips[i]))
                {
                    var e=entries[i];var r=e.renderer;if(e.retired||r==null)continue;
                    var path=new List<string>();for(var p=r.transform;p!=null;p=p.parent)path.Add(p.name);path.Reverse();
                    writer.WriteLine(string.Join(",",i,t.flips[i],e.kind,e.pc?1:0,Csv(r.name),Csv(string.Join("/",path)),Csv(string.Join(";",r.sharedMaterials.Select(m=>m==null||m.shader==null?"null":m.shader.name))),Csv(r.GetComponent<MeshFilter>()?.sharedMesh?.name),r.gameObject.activeInHierarchy?1:0,r.enabled?1:0,r.forceRenderingOff?1:0,r.shadowCastingMode,e.matrix!=r.localToWorldMatrix?1:0,F(boxes[i].center.x),F(boxes[i].center.y),F(boxes[i].center.z),F(boxes[i].extent.x),F(boxes[i].extent.y),F(boxes[i].extent.z),e.dynamic?1:0,e.version,e.loot!=null?1:0,e.interactive!=null?1:0,e.window!=null?1:0,e.rendererId,t.mixed[i]?1:0,e.incarnation));
                }
            }
            string summary=$"frames={t.frames.Count} uniqueFlippers={t.flips.Count(x=>x>0)} stateFlips={t.flips.Sum()} recorded={t.count} dropped={t.dropped} identityChangedSlots={t.mixed.Count(x=>x)} directory={directory}";
            File.WriteAllText(Path.Combine(directory,"summary.txt"),summary);trace=null;return summary;
        }
    }
}
