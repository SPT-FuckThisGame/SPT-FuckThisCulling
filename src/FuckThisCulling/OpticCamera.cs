using System;
using System.Collections.Generic;
using EFT.CameraControl;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine
    {
        const float OpticMarginFovScale=1.15f,OpticLensMarginScale=1.1f,OpticExitHoldSeconds=.4f;
        static readonly int opticMarginVpId=Shader.PropertyToID("OpticMarginVP");
        static readonly int opticRingHoldId=Shader.PropertyToID("OpticRingHold");
        readonly List<RenderTexture> opticLevels=new List<RenderTexture>(13);
        CameraManager opticManager;
        Camera opticCamera;
        CommandBuffer opticCommands;
        ComputeBuffer opticInfo;
        OpticDepthProbe opticProbe;CommandBuffer opticProbeCommands;
        int opticProbeAttachedFrame=-1,opticProbeGeneration,opticProbeLines;
        bool opticProbeInFlight,opticProbeUnavailable;double opticProbeNext;float opticProbeFov;int opticProbeWidth,opticProbeHeight;
        int opticWidth,opticHeight,opticFrame=-1,opticBuiltFrame=-1,opticMergeKernel,opticRangeMergeKernel;
        bool opticKernelsChecked,opticKernelsReady,opticResourceFailed,opticUnsupportedLogged,opticLive,wasOpticLive;
        int diagnosticOpticAttachId,diagnosticOpticAttachWidth,diagnosticOpticAttachHeight,diagnosticOpticAttachLevels;
        RenderingPath diagnosticOpticAttachPath;
        Matrix4x4 opticQueryVP,opticRasterVP,opticMarginVP;
        Vector4 opticDepthProjection;
        Vector3 opticPosition;
        Vector3 opticRingAnchor;bool opticRingAnchorValid;
        Vector4 opticOutputSize;
        float opticNear,opticFov,opticExitHoldUntil=-1;
        internal long OpticCallbacks,OpticMergedQueries,OpticHoldConsumes;
        internal long OpticRingHoldMerges,OpticRingRevealMerges;

        bool IsOpticCamera(Camera c)
        {
            var manager=CameraManager.Exist?CameraManager.Instance:null;
            if(!ReferenceEquals(manager,opticManager)||opticCamera==null)
            {
                var next=manager==null||manager.OpticCameraManager==null?null:manager.OpticCameraManager.Camera;
                if(!ReferenceEquals(next,opticCamera))
                {
                    ReleaseOpticResources();opticCamera=next;opticResourceFailed=false;
                    if(DiagnosticAvailable)ReportDiagnostic("IsOpticCamera resolved: "+DiagnosticCameraIdentity(next));
                }
                opticManager=manager;
            }
            return c!=null&&c==opticCamera;
        }
        static string DiagnosticCameraIdentity(Camera c)=>c==null?"none":c.name+" id="+c.GetInstanceID();
        void ReportOtherCameraRestore(Camera c,int count)
        {
            var manager=CameraManager.Exist?CameraManager.Instance:null;
            var resolved=manager==null||manager.OpticCameraManager==null?null:manager.OpticCameraManager.Camera;
            var target=c.targetTexture;
            ReportDiagnostic("OtherCamera legacy RestoreAll: "+DiagnosticCameraIdentity(c)+" cameraType="+c.cameraType+" depth="+c.depth+
                " cullingMask=0x"+c.cullingMask.ToString("X8")+" target="+(target==null?"screen":target.name+" "+target.width+"x"+target.height)+
                " enabled="+c.enabled+" activeInHierarchy="+c.gameObject.activeInHierarchy+" resolvedOptic="+DiagnosticCameraIdentity(resolved)+
                " CameraManager.Exist="+CameraManager.Exist+" ownedRestored="+count);
        }
        bool PrepareOpticCamera(Camera c)
        {
            if(disposed||invalid||!IsOpticCamera(c))return false;
            DetachOpticDepthProbe();
            if(opticFrame<Time.frameCount-1)opticProbeNext=0;
            OpticCallbacks++;Metrics?.Add(RuntimeMetrics.Counter.OpticCameraCalls);opticFrame=Time.frameCount;
            if(EnsureOpticResources())return true;
            Metrics?.Add(RuntimeMetrics.Counter.OpticUnsupported);
            if(!opticUnsupportedLogged){opticUnsupportedLogged=true;host.Report("Optic Hi-Z unavailable; restoring geometry for the optic camera (unsupported camera, compute bundle or depth resources)");}
            return false;
        }
        bool EnsureOpticResources()
        {
            if(disposed||invalid||opticCamera==null)return false;
            if(!opticKernelsChecked)
            {
                opticKernelsChecked=true;
                try
                {
                    opticKernelsReady=shader.HasKernel("MergeOptic")&&shader.HasKernel("MergeOpticRange");
                    if(opticKernelsReady){opticMergeKernel=shader.FindKernel("MergeOptic");opticRangeMergeKernel=shader.FindKernel("MergeOpticRange");}
                }
                catch{opticKernelsReady=false;}
            }
            int w=opticCamera.pixelWidth,h=opticCamera.pixelHeight;
            if(!opticKernelsReady||opticCamera.cameraType!=CameraType.Game||opticCamera.orthographic||opticCamera.actualRenderingPath!=RenderingPath.DeferredShading||w<=0||h<=0)
            {ReleaseOpticResources();return false;}
            if(w!=opticWidth||h!=opticHeight){ReleaseOpticResources();opticWidth=w;opticHeight=h;opticResourceFailed=false;}
            if(opticResourceFailed)return false;
            if(opticCommands!=null)return true;
            try
            {
                do
                {
                    w=(w+1)/2;h=(h+1)/2;
                    if(opticLevels.Count==13)throw new InvalidOperationException("Optic viewport exceeds hierarchy capacity");
                    var rt=new RenderTexture(w,h,0,RenderTextureFormat.RFloat,RenderTextureReadWrite.Linear){name="FuckThisCulling optic",enableRandomWrite=true,filterMode=FilterMode.Point};
                    opticLevels.Add(rt);if(!rt.Create())throw new InvalidOperationException("Optic HiZ allocation failed");
                }while(w>1||h>1);
                opticInfo=new ComputeBuffer(4,4);opticOutputSize=new Vector4(opticWidth,opticHeight,0,0);
                opticCommands=new CommandBuffer{name="Tarkov HiZ optic"};
                RecordOpticPyramid();AttachOpticCommands();Metrics?.Add(RuntimeMetrics.Counter.OpticPyramidAttach);
                if(DiagnosticAvailable)
                {
                    int id=opticCamera.GetInstanceID();var path=opticCamera.actualRenderingPath;
                    if(id!=diagnosticOpticAttachId||opticWidth!=diagnosticOpticAttachWidth||opticHeight!=diagnosticOpticAttachHeight||opticLevels.Count!=diagnosticOpticAttachLevels||path!=diagnosticOpticAttachPath)
                    {
                        diagnosticOpticAttachId=id;diagnosticOpticAttachWidth=opticWidth;diagnosticOpticAttachHeight=opticHeight;diagnosticOpticAttachLevels=opticLevels.Count;diagnosticOpticAttachPath=path;
                        ReportDiagnostic("Optic Hi-Z attached: "+DiagnosticCameraIdentity(opticCamera)+" "+opticWidth+"x"+opticHeight+" levels="+opticLevels.Count+" path="+path);
                    }
                }
                return true;
            }
            catch
            {
                ReleaseOpticResources();opticResourceFailed=true;return false;
            }
        }
        void RecordOpticPyramid()
        {
            var cb=opticCommands;
            cb.SetComputeIntParam(shader,reversedId,SystemInfo.usesReversedZBuffer?1:0);cb.SetComputeIntParam(shader,sourceTokenId,0);
            // The optic pyramid is built from the optic's own depth; the FPS near-ignore box must never reach it.
            BindNearIgnore(cb,null,true);BindNoActorMask(cb,copyKernel);
            cb.BeginSample("FuckThisCulling.OpticHiZ");
            for(int i=0;i<opticLevels.Count;i++)
            {
                int k=i==0?copyKernel:reduceKernel;var dst=opticLevels[i];
                sourceSize[0]=i==0?opticWidth:opticLevels[i-1].width;sourceSize[1]=i==0?opticHeight:opticLevels[i-1].height;destSize[0]=dst.width;destSize[1]=dst.height;
                cb.SetComputeIntParams(shader,sourceSizeId,sourceSize);cb.SetComputeIntParams(shader,destinationSizeId,destSize);cb.SetComputeIntParam(shader,recordSourceId,i==0?1:0);
                cb.SetComputeBufferParam(shader,k,depthInfoId,opticInfo);cb.SetComputeTextureParam(shader,k,sourceId,i==0?new RenderTargetIdentifier(BuiltinRenderTextureType.ResolvedDepth):new RenderTargetIdentifier(opticLevels[i-1]));
                cb.SetComputeTextureParam(shader,k,destinationId,dst);cb.DispatchCompute(shader,k,(dst.width+7)/8,(dst.height+7)/8,1);
            }
            cb.EndSample("FuckThisCulling.OpticHiZ");
        }
        void AttachOpticCommands()
        {
            var original=opticCamera.GetCommandBuffers(CameraEvent.BeforeReflections);bool attached=false;
            try
            {
                foreach(var cb in original)opticCamera.RemoveCommandBuffer(CameraEvent.BeforeReflections,cb);
                opticCamera.AddCommandBuffer(CameraEvent.BeforeReflections,opticCommands);
                foreach(var cb in original)opticCamera.AddCommandBuffer(CameraEvent.BeforeReflections,cb);
                attached=true;
            }
            finally
            {
                if(!attached&&opticCamera!=null)
                {
                    opticCamera.RemoveCommandBuffer(CameraEvent.BeforeReflections,opticCommands);
                    foreach(var cb in original)opticCamera.RemoveCommandBuffer(CameraEvent.BeforeReflections,cb);
                    foreach(var cb in original)opticCamera.AddCommandBuffer(CameraEvent.BeforeReflections,cb);
                }
            }
        }
        void CaptureOpticView()
        {
            DetachOpticDepthProbe();
            if(disposed||invalid||Frozen||!host.EngineLive||!host.SuppressionMode||!EnsureOpticResources())return;
            var projection=opticCamera.projectionMatrix;var view=opticCamera.worldToCameraMatrix;
            var query=StableQueryProjection(projection,opticCamera.nonJitteredProjectionMatrix,opticWidth,opticHeight);
            var gpuProjection=GL.GetGPUProjectionMatrix(query,false);
            opticDepthProjection=DepthProjectionTerms(ref gpuProjection);
            opticQueryVP=gpuProjection*view;opticRasterVP=GL.GetGPUProjectionMatrix(projection,false)*view;
            opticPosition=opticCamera.transform.position;opticNear=opticCamera.nearClipPlane;opticFov=opticCamera.fieldOfView;
            // The margin covers the optic view and lens footprint where FPS depth cannot vouch
            // for geometry. Ring results hold existing state near the scope-in position
            // instead of revealing geometry behind the eyepiece.
            var eye=camera.transform.position;var rotation=opticCamera.transform.rotation;
            float marginHalf=opticFov*.5f*OpticMarginFovScale;
            var sight=opticManager!=null&&opticManager.OpticCameraManager!=null?opticManager.OpticCameraManager.CurrentOpticSight:null;
            var lens=sight!=null?sight.LensRenderer:null;
            if(lens!=null)
            {
                var b=lens.bounds;var toLens=b.center-eye;float d=toLens.magnitude;
                if(d>.001f)marginHalf=Mathf.Max(marginHalf,(Vector3.Angle(rotation*Vector3.forward,toLens)+Mathf.Atan(b.extents.magnitude/d)*Mathf.Rad2Deg)*OpticLensMarginScale);
            }
            marginHalf=Mathf.Min(marginHalf,75f);
            var marginView=Matrix4x4.Inverse(Matrix4x4.TRS(eye,rotation,new Vector3(1,1,-1)));
            opticMarginVP=GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(marginHalf*2,1,opticNear,opticCamera.farClipPlane),false)*marginView;
            opticBuiltFrame=Time.frameCount;
            ScheduleOpticDepthProbe();
        }
        void DetachOpticDepthProbe()
        {
            try
            {
                if(opticProbeAttachedFrame<0||opticProbeAttachedFrame==Time.frameCount)return;
                if(opticCamera!=null&&opticProbeCommands!=null)opticCamera.RemoveCommandBuffer(CameraEvent.BeforeReflections,opticProbeCommands);
                opticProbeAttachedFrame=-1;
            }
            catch(Exception error){host.Diagnostic("Hi-Z optic depth probe failed: "+error);}
        }
        void ScheduleOpticDepthProbe()
        {
            try
            {
                if(host.OpticDepthProbe==null||!host.OpticDepthProbe.Value||opticCommands==null||opticProbeInFlight||opticProbeUnavailable)return;
                if(Time.unscaledTime<opticProbeNext&&Math.Abs(opticFov-opticProbeFov)<=.5f&&opticWidth==opticProbeWidth&&opticHeight==opticProbeHeight)return;
                if(opticProbe==null)
                {
                    if(!OpticDepthProbe.TryCreate(shader,out opticProbe))
                    {opticProbeUnavailable=true;host.Diagnostic("Hi-Z optic depth probe unavailable: ProbeOrientation kernel missing");return;}
                    opticProbe.ReadbackCompleted=()=>opticProbeInFlight=false;
                    opticProbe.ReadbackFailed=error=>host.Diagnostic("Hi-Z optic depth probe failed: "+error);
                }
                int generation=opticProbeGeneration,token=Time.frameCount,width=opticWidth,height=opticHeight;float fov=opticFov;
                string identity=DiagnosticCameraIdentity(opticCamera);
                int points=opticProbe.BuildPoints(opticCamera);
                opticProbeFov=fov;opticProbeWidth=width;opticProbeHeight=height;opticProbeNext=Time.unscaledTime+.5;
                if(points<OpticDepthProbe.MinValidPoints)
                {LogOpticDepthProbe(new OpticDepthProbeResult(token,0,0,points,0,0,float.NaN,"inconclusive"),identity,width,height,fov);return;}
                if(opticProbeCommands==null)opticProbeCommands=new CommandBuffer{name="Tarkov HiZ optic probe"};
                opticProbeCommands.Clear();
                opticProbe.Record(opticProbeCommands,new RenderTargetIdentifier(BuiltinRenderTextureType.ResolvedDepth),GL.GetGPUProjectionMatrix(opticCamera.projectionMatrix,false),SystemInfo.usesReversedZBuffer,token,result=>
                {
                    try
                    {
                        if(generation!=opticProbeGeneration)return;
                        opticProbeInFlight=false;LogOpticDepthProbe(result,identity,width,height,fov);
                    }
                    catch(Exception error){host.Diagnostic("Hi-Z optic depth probe failed: "+error);}
                });
                opticCamera.AddCommandBuffer(CameraEvent.BeforeReflections,opticProbeCommands);
                opticProbeAttachedFrame=Time.frameCount;opticProbeInFlight=true;
            }
            catch(Exception error){opticProbeInFlight=false;host.Diagnostic("Hi-Z optic depth probe failed: "+error);}
        }
        void LogOpticDepthProbe(OpticDepthProbeResult result,string identity,int width,int height,float fov)
        {
            if(opticProbeLines>=500)return;
            host.Diagnostic($"Hi-Z optic depth probe: token={result.Token} camera={identity} pixel={width}x{height} source={result.SourceWidth}x{result.SourceHeight} fov={fov:F2} points={result.Points} matchTop={result.MatchTop:F2} matchFlipped={result.MatchFlipped:F2} medianRelError={result.MedianRelativeError:F3} verdict={result.Verdict}");
            if(++opticProbeLines==500)host.Diagnostic("Hi-Z optic depth probe: further lines suppressed");
        }
        void ObserveOpticLive()
        {
            opticLive=opticFrame==Time.frameCount;
            if(opticLive&&!wasOpticLive){opticRingAnchorValid=camera!=null;if(opticRingAnchorValid)opticRingAnchor=camera.transform.position;ClearPendingHides();Metrics?.Add(RuntimeMetrics.Counter.OpticTransitions);}
            // Leaving ADS: the weapon/housing still sweeps across FPS depth for a moment.
            if(!opticLive&&wasOpticLive){ClearPendingHides();opticExitHoldUntil=Time.unscaledTime+OpticExitHoldSeconds;}
            wasOpticLive=opticLive;
        }
        bool OpticHoldActive=>opticLive||Time.unscaledTime<opticExitHoldUntil;
        void RecordOpticMerge(Slot slot,int groups)
        {
            slot.opticMerged=false;
            if(disposed||invalid||!opticKernelsReady||opticCommands==null||opticBuiltFrame!=Time.frameCount)return;
            var cb=renderCommands;int kernel=slot.ranged?opticRangeMergeKernel:opticMergeKernel;
            fullSize[0]=opticWidth;fullSize[1]=opticHeight;cb.SetComputeIntParams(shader,fullSizeId,fullSize);
            cb.SetComputeMatrixParam(shader,vpId,opticQueryVP);cb.SetComputeMatrixParam(shader,rasterVpId,opticRasterVP);cb.SetComputeMatrixParam(shader,opticMarginVpId,opticMarginVP);
            cb.SetComputeVectorParam(shader,cameraPositionId,opticPosition);cb.SetComputeFloatParam(shader,nearPlaneId,opticNear);cb.SetComputeFloatParam(shader,depthBiasId,slot.sourceBias);
            cb.SetComputeFloatParam(shader,depthBiasMaxMetresId,depthBiasMaxMetres);cb.SetComputeVectorParam(shader,depthProjectionId,opticDepthProjection);
            cb.SetComputeIntParam(shader,boxCountId,slot.sourceBoxCount);cb.SetComputeIntParam(shader,levelCountId,opticLevels.Count);cb.SetComputeIntParam(shader,topOriginId,slot.flipY?1:0);
            cb.SetComputeFloatParam(shader,smallCullDistanceId,smallDistanceEnabled?smallDistance*Mathf.Tan(camera.fieldOfView*Mathf.Deg2Rad*.5f)/Mathf.Tan(opticFov*Mathf.Deg2Rad*.5f):0);
            cb.SetComputeIntParam(shader,detailModeId,Math.Min(detailMode,1));cb.SetComputeVectorParam(shader,detailOutputSizeId,opticOutputSize);
            cb.SetComputeFloatParam(shader,detailMinDistanceId,detailDistance);cb.SetComputeFloatParam(shader,detailMaxDiameterId,detailDiameter);cb.SetComputeFloatParam(shader,detailMaxVisibleAreaId,detailVisibleArea);
            cb.SetComputeFloatParam(shader,detailBoundsScaleId,boxScale);cb.SetComputeFloatParam(shader,detailBoundsPaddingId,boxPadding);cb.SetComputeFloatParam(shader,detailStaticBoundsPaddingId,staticBoxPadding);
            cb.SetComputeTextureParam(shader,kernel,fullDepthId,opticLevels[0]);cb.SetComputeBufferParam(shader,kernel,depthInfoId,opticInfo);cb.SetComputeBufferParam(shader,kernel,boxesId,bounds);cb.SetComputeBufferParam(shader,kernel,compactId,slot.buffer);
            BindBoxAxes(cb,kernel);
            for(int i=0;i<13;i++)cb.SetComputeTextureParam(shader,kernel,hizIds[i],opticLevels[Math.Min(i,opticLevels.Count-1)]);
            if(slot.ranged){cb.SetComputeIntParam(shader,rangeFirstId,slot.firstWord);cb.SetComputeIntParam(shader,rangeCountId,slot.wordCount);cb.SetComputeIntParam(shader,rangeStrideId,slot.groupStride);}
            // Occlusion from an unchanged eye position is independent of view direction:
            // pre-ADS proof stays valid behind the eyepiece; farther movement falls back to reveal.
            bool ringHold=opticRingAnchorValid&&Vector3.Distance(slot.position,opticRingAnchor)<=host.MotionDistance.Value;
            cb.SetComputeIntParam(shader,opticRingHoldId,ringHold?1:0);
            BindDecalPolicy(cb,true);BindNearZone(cb,slot,true);BindBehind(cb,slot,true);BindNearIgnore(cb,slot,true);BindNoActorMask(cb,kernel);
            FlushHeldMask(cb);cb.SetComputeBufferParam(shader,kernel,heldMaskId,heldMask);cb.SetComputeFloatParam(shader,heldGlimpseMaxAreaId,0);
            cb.DispatchCompute(shader,kernel,groups,1,1);slot.opticMerged=true;OpticMergedQueries++;Metrics?.Add(RuntimeMetrics.Counter.OpticMergedQueries);
            if(ringHold)OpticRingHoldMerges++;else OpticRingRevealMerges++;
        }
        void ReleaseOpticResources()
        {
            opticBuiltFrame=-1;
            opticProbeGeneration++;opticProbeInFlight=false;opticProbeNext=0;opticProbeWidth=opticProbeHeight=0;
            var probeCommands=opticProbeCommands;var probe=opticProbe;
            opticProbeAttachedFrame=-1;opticProbeCommands=null;opticProbe=null;
            try{if(probeCommands!=null&&opticCamera!=null)opticCamera.RemoveCommandBuffer(CameraEvent.BeforeReflections,probeCommands);}
            catch(Exception error){host.Diagnostic("Hi-Z optic depth probe failed: "+error);}
            try{probeCommands?.Release();}catch(Exception error){host.Diagnostic("Hi-Z optic depth probe failed: "+error);}
            try{probe?.Dispose();}catch(Exception error){host.Diagnostic("Hi-Z optic depth probe failed: "+error);}
            if(opticCommands!=null&&opticCamera!=null)opticCamera.RemoveCommandBuffer(CameraEvent.BeforeReflections,opticCommands);
            opticCommands?.Release();opticCommands=null;
            opticInfo?.Release();opticInfo=null;
            if(opticLevels!=null){foreach(var rt in opticLevels){rt.Release();UnityEngine.Object.Destroy(rt);}opticLevels.Clear();}
        }
    }
}
