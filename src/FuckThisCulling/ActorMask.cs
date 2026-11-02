using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine
    {
        enum ActorMaskSource{None,Own,FuckTheseFX}
        static readonly int ignoreActorsId=Shader.PropertyToID("IgnoreActors"),actorMaskId=Shader.PropertyToID("ActorMask"),actorChainId=Shader.PropertyToID("ActorChain");
        // Allocated lazily on the first masked query; reflection-built engines skip field initializers.
        Material actorMaskMaterial;RenderTexture ownActorMask,boundActorMask;FtfxActorMask ftfxActorMask;
        bool actorMaskUnavailable;ActorMaskSource actorMaskSource;int actorMaskLogs;
        // True while the Hi-Z pyramid (and staged SnapshotDepth) built by the last snapshot build carries the actor flag the hidden-only hold reads; staged slices after the first reuse it without a mask.
        bool actorChainBuilt;
        // Diagnostics: the mask the last masked query bound (own pass or FuckTheseFX's, read-only); null while disabled. An Editor snippet may dump it; no runtime readback.
        internal RenderTexture ActorMaskTexture=>boundActorMask;
        internal string ActorMaskSourceName=>actorMaskSource==ActorMaskSource.FuckTheseFX?"FuckTheseFX":actorMaskSource==ActorMaskSource.Own?"own":"none";
        // Shader scalars and kernel textures are global to the compute shader, so every dispatch set binds both: IgnoreActors 0 plus the built-in black texture (never read at 0) disables the feature.
        // ActorChain 0 is part of the disabled binding: the optic pyramid, optic merge and every unmasked build read and write plain depths.
        void BindNoActorMask(CommandBuffer cb,int kernel)
        {
            cb.SetComputeIntParam(shader,ignoreActorsId,0);cb.SetComputeIntParam(shader,actorChainId,0);cb.SetComputeTextureParam(shader,kernel,actorMaskId,Texture2D.blackTexture);
        }
        // useMask is false for ranged slices that reuse an already masked snapshot. Records the mask pass (own source only) before the level-0 copy and binds the mask to the copy and query kernels.
        // A snapshot build with a mask writes the actor-flagged pyramid (ActorChain=1); later slices bind no mask but keep reading that pyramid with the same ActorChain.
        void BindActorMask(CommandBuffer cb,bool useMask,int level0Kernel,int queryKernel)
        {
            RenderTexture texture=null;
            if(host.Mode==TestMode.D&&(host.IgnoreActors?.Value??false)&&!actorMaskUnavailable)
            {
                if(useMask)texture=AcquireActorMask(cb);
            }
            else
            {
                ReleaseOwnActorMask();boundActorMask=null;actorMaskSource=ActorMaskSource.None;
            }
            if(texture==null)
            {
                BindNoActorMask(cb,level0Kernel);BindNoActorMask(cb,queryKernel);
                if(useMask)actorChainBuilt=false;else if(actorChainBuilt)cb.SetComputeIntParam(shader,actorChainId,1);
                return;
            }
            boundActorMask=texture;actorChainBuilt=true;
            cb.SetComputeIntParam(shader,ignoreActorsId,1);cb.SetComputeIntParam(shader,actorChainId,1);
            cb.SetComputeTextureParam(shader,level0Kernel,actorMaskId,texture);cb.SetComputeTextureParam(shader,queryKernel,actorMaskId,texture);
        }
        RenderTexture AcquireActorMask(CommandBuffer cb)
        {
            if(ftfxActorMask==null)ftfxActorMask=new FtfxActorMask(camera);
            var shared=ftfxActorMask.Acquire(width,height);
            if(shared!=null){ReleaseOwnActorMask();NoteActorMaskSource(ActorMaskSource.FuckTheseFX,null);return shared;}
            if(!EnsureOwnActorMask())return null;
            // Same capture as FuckTheseFX CameraOcclusion.Record: colour = R8 mask, depth-stencil = the camera target, colour-only clear, fullscreen draw of the stencil pass.
            // Our event is BeforeReflections (after its AfterGBuffer capture), so the camera target's stencil bits 0-1 are already complete. Like FuckTheseFX the target is returned to the camera target afterwards; depth/stencil are never cleared or written.
            cb.BeginSample("FuckThisCulling.ActorMask");
            cb.SetRenderTarget(ownActorMask,BuiltinRenderTextureType.CameraTarget);
            cb.ClearRenderTarget(false,true,Color.black);
            cb.DrawProcedural(Matrix4x4.identity,actorMaskMaterial,0,MeshTopology.Triangles,3);
            cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            cb.EndSample("FuckThisCulling.ActorMask");
            NoteActorMaskSource(ActorMaskSource.Own,ftfxActorMask.Reason);
            return ownActorMask;
        }
        bool EnsureOwnActorMask()
        {
            try
            {
                if(actorMaskMaterial==null)
                {
                    var asset=host.ActorMaskShader;
                    if(asset==null||!asset.isSupported){MarkActorMaskUnavailable("shader missing or unsupported");return false;}
                    if(!SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm,FormatUsage.Render)){MarkActorMaskUnavailable("R8 render targets unsupported");return false;}
                    var material=new Material(asset){hideFlags=HideFlags.HideAndDontSave};
                    if(material.passCount<1){UnityEngine.Object.Destroy(material);MarkActorMaskUnavailable("stencil pass missing");return false;}
                    actorMaskMaterial=material;
                }
                if(ownActorMask!=null&&ownActorMask.width==width&&ownActorMask.height==height&&ownActorMask.IsCreated())return true;
                ReleaseOwnActorMask();
                // Same descriptor as FuckTheseFX GpuAssets.Target: R8_UNorm, no depth, no MSAA, linear, point/clamp.
                var descriptor=new RenderTextureDescriptor(width,height){graphicsFormat=GraphicsFormat.R8_UNorm,depthBufferBits=0,msaaSamples=1,sRGB=false};
                var target=new RenderTexture(descriptor){name="FuckThisCulling actor mask",hideFlags=HideFlags.HideAndDontSave,filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp};
                if(!target.Create()){UnityEngine.Object.Destroy(target);MarkActorMaskUnavailable("allocation failed");return false;}
                ownActorMask=target;
                return true;
            }
            catch(Exception error){MarkActorMaskUnavailable(error.GetType().Name+": "+error.Message);return false;}
        }
        void MarkActorMaskUnavailable(string reason)
        {
            actorMaskUnavailable=true;boundActorMask=null;actorMaskSource=ActorMaskSource.None;
            host.Diagnostic("Hi-Z actor mask unavailable ("+reason+"); IgnoreActors has no effect, depth is used as before.");
        }
        // One line per source change, capped so a flapping source cannot spam the log.
        void NoteActorMaskSource(ActorMaskSource source,string fallbackReason)
        {
            if(source==actorMaskSource)return;
            actorMaskSource=source;
            if(actorMaskLogs++>=8)return;
            host.Diagnostic("Hi-Z actor mask source: "+(source==ActorMaskSource.FuckTheseFX?"FuckTheseFX stencil mask (shared, read-only)":"own stencil pass"+(string.IsNullOrEmpty(fallbackReason)?"":" (FuckTheseFX: "+fallbackReason+")")));
        }
        // A replaced camera has a new size and a new FuckTheseFX effect: drop the own target (lazily reallocated at the new size) and the cached bridge.
        void ResetActorMaskForCamera()
        {
            ReleaseOwnActorMask();ftfxActorMask=null;boundActorMask=null;actorMaskSource=ActorMaskSource.None;actorChainBuilt=false;
        }
        void ReleaseOwnActorMask()
        {
            if(boundActorMask!=null&&ReferenceEquals(boundActorMask,ownActorMask))boundActorMask=null;
            if(ownActorMask!=null){ownActorMask.Release();UnityEngine.Object.Destroy(ownActorMask);ownActorMask=null;}
        }
        void ReleaseActorMask()
        {
            ReleaseOwnActorMask();
            if(actorMaskMaterial!=null){UnityEngine.Object.Destroy(actorMaskMaterial);actorMaskMaterial=null;}
            ftfxActorMask=null;boundActorMask=null;actorMaskSource=ActorMaskSource.None;actorChainBuilt=false;
        }
    }
}
