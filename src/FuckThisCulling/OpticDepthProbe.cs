using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling
{
    internal readonly struct OpticDepthProbeResult
    {
        internal readonly int Token,SourceWidth,SourceHeight,Points;
        internal readonly float MatchTop,MatchFlipped,MedianRelativeError;
        internal readonly string Verdict;
        internal OpticDepthProbeResult(int token,int width,int height,int points,float top,float flipped,float median,string verdict)
        {Token=token;SourceWidth=width;SourceHeight=height;Points=points;MatchTop=top;MatchFlipped=flipped;MedianRelativeError=median;Verdict=verdict;}
    }
    internal sealed class OpticDepthProbe : IDisposable
    {
        internal const int GridSize=6,MinValidPoints=8;
        internal const float RelativeTolerance=.03f,AbsoluteToleranceMetres=.05f;
        const int Capacity=GridSize*GridSize;
        static readonly int sourceId=Shader.PropertyToID("Source"),pointsId=Shader.PropertyToID("OrientationPoints"),samplesId=Shader.PropertyToID("OrientationSamples");
        static readonly int countId=Shader.PropertyToID("OrientationCount"),tokenId=Shader.PropertyToID("SourceToken"),reversedId=Shader.PropertyToID("Reversed");
        readonly ComputeShader shader;readonly int kernel;
        readonly ComputeBuffer points,samples;
        readonly Vector4[] pointData=new Vector4[Capacity],sampleData=new Vector4[1+Capacity*9];
        readonly Vector2[] uv=new Vector2[Capacity];readonly float[] expected=new float[Capacity];
        readonly RaycastHit[] hits=new RaycastHit[16];
        int count,generation;bool disposed;
        internal Action ReadbackCompleted;internal Action<Exception> ReadbackFailed;
        OpticDepthProbe(ComputeShader shader)
        {
            this.shader=shader;kernel=shader.FindKernel("ProbeOrientation");
            points=new ComputeBuffer(Capacity,16);
            try{samples=new ComputeBuffer(1+Capacity*9,16);}catch{points.Release();throw;}
        }
        internal static bool TryCreate(ComputeShader shader,out OpticDepthProbe probe)
        {
            probe=null;if(shader==null||!shader.HasKernel("ProbeOrientation"))return false;
            probe=new OpticDepthProbe(shader);return true;
        }
        internal int BuildPoints(Camera camera)
        {
            int n=0;var position=camera.transform.position;var forward=camera.transform.forward;
            for(int y=0;y<GridSize;y++)for(int x=0;x<GridSize;x++)
            {
                var point=new Vector2(.1f+.8f*(x+.5f)/GridSize,.1f+.8f*(y+.5f)/GridSize);
                var ray=camera.ViewportPointToRay(new Vector3(point.x,point.y,0));
                int found=Physics.RaycastNonAlloc(ray,hits,camera.farClipPlane,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore);
                float nearest=float.PositiveInfinity,depth=0;
                for(int i=0;i<found;i++)
                {
                    var hit=hits[i];if(hit.distance<camera.nearClipPlane||hit.distance>camera.farClipPlane||hit.distance>=nearest||hit.collider==null||hit.collider.GetComponentInParent<EFT.Player>(true)!=null)continue;
                    nearest=hit.distance;depth=Vector3.Dot(hit.point-position,forward);
                }
                if(float.IsPositiveInfinity(nearest))continue;
                uv[n]=point;expected[n]=depth;n++;
            }
            SetPoints(uv,expected,n);return n;
        }
        internal void SetPoints(Vector2[] uv,float[] eyeDepth,int count)
        {
            if(disposed)throw new ObjectDisposedException(nameof(OpticDepthProbe));
            if(count<0||count>Capacity||uv==null||eyeDepth==null||count>uv.Length||count>eyeDepth.Length)throw new ArgumentException("Invalid optic probe points");
            this.count=count;
            for(int i=0;i<count;i++){this.uv[i]=uv[i];expected[i]=eyeDepth[i];pointData[i]=new Vector4(uv[i].x,uv[i].y,0,0);}
            if(count>0)points.SetData(pointData,0,0,count);
        }
        internal void Record(CommandBuffer cb,RenderTargetIdentifier source,Matrix4x4 gpuProjection,bool reversed,int token,Action<OpticDepthProbeResult> done)
        {
            if(disposed)throw new ObjectDisposedException(nameof(OpticDepthProbe));
            if(count==0)throw new InvalidOperationException("Optic probe has no points");
            int capturedGeneration=generation,capturedCount=count;
            cb.SetComputeTextureParam(shader,kernel,sourceId,source);cb.SetComputeBufferParam(shader,kernel,pointsId,points);cb.SetComputeBufferParam(shader,kernel,samplesId,samples);
            cb.SetComputeIntParam(shader,countId,count);cb.SetComputeIntParam(shader,tokenId,token);cb.SetComputeIntParam(shader,reversedId,reversed?1:0);
            cb.DispatchCompute(shader,kernel,(count+63)/64,1,1);
            cb.RequestAsyncReadback(samples,request=>
            {
                if(disposed||generation!=capturedGeneration)return;
                try
                {
                    if(request.hasError)return;
                    request.GetData<Vector4>().CopyTo(sampleData);
                    done(Decode(sampleData,uv,expected,capturedCount,gpuProjection));
                }
                catch(Exception error){ReadbackFailed?.Invoke(error);}
                finally{if(!disposed&&generation==capturedGeneration)ReadbackCompleted?.Invoke();}
            });
        }
        internal static OpticDepthProbeResult Decode(Vector4[] samples,Vector2[] uv,float[] expected,int count,Matrix4x4 gpuProjection)
        {
            Span<float> topErrors=stackalloc float[Capacity];Span<float> flippedErrors=stackalloc float[Capacity];
            int top=0,flipped=0;
            for(int i=0;i<count;i++)
            {
                float bestTop=float.PositiveInfinity,bestFlipped=float.PositiveInfinity,want=expected[i];
                for(int j=0;j<9;j++)
                {
                    var sample=samples[1+i*9+j];
                    float a=gpuProjection[2,3]/(sample.x+gpuProjection[2,2]),b=gpuProjection[2,3]/(sample.y+gpuProjection[2,2]);
                    if(sample.x>=0&&sample.x<=1&&a>0&&!float.IsInfinity(a))bestTop=Math.Min(bestTop,Math.Abs(a-want));
                    if(sample.y>=0&&sample.y<=1&&b>0&&!float.IsInfinity(b))bestFlipped=Math.Min(bestFlipped,Math.Abs(b-want));
                }
                float tolerance=Math.Max(AbsoluteToleranceMetres,RelativeTolerance*want);
                if(bestTop<=tolerance)top++;if(bestFlipped<=tolerance)flipped++;
                topErrors[i]=bestTop/want;flippedErrors[i]=bestFlipped/want;
            }
            float matchTop=count==0?0:(float)top/count,matchFlipped=count==0?0:(float)flipped/count;
            float topMedian=Median(topErrors,count),flippedMedian=Median(flippedErrors,count),best=Math.Max(matchTop,matchFlipped);
            float median=top>flipped?topMedian:flipped>top?flippedMedian:Math.Min(topMedian,flippedMedian);
            string verdict=count<MinValidPoints?"inconclusive":best>=.7f?"consistent":best<=.3f?"inconsistent":"mixed";
            var header=samples[0];return new OpticDepthProbeResult((int)header.z,(int)header.x,(int)header.y,count,matchTop,matchFlipped,median,verdict);
        }
        static float Median(Span<float> values,int count)
        {
            if(count==0)return float.NaN;
            for(int i=1;i<count;i++){float value=values[i];int j=i-1;while(j>=0&&values[j]>value){values[j+1]=values[j];j--;}values[j+1]=value;}
            return count%2==0?(values[count/2-1]+values[count/2])*.5f:values[count/2];
        }
        public void Dispose(){if(disposed)return;disposed=true;generation++;points.Release();samples.Release();}
    }
}
