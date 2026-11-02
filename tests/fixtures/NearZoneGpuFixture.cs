// Standalone packaged-compute fixture. All GPU work shares one ordered command buffer.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const string key="FuckThisCulling.NearZoneGpuV1";
if(AppDomain.CurrentDomain.GetData(key)!=null)throw new Exception("Inspect prior near-zone fixture before rerunning");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var bundle=AssetBundle.LoadFromFile("@@ASSETS@@/fuckthisculling");if(bundle==null)throw new Exception("Packaged bundle unavailable");
var shader=bundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");
if(shader==null){bundle.Unload(true);throw new Exception("Packaged compute unavailable");}
var boxType=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine").GetNestedType("Box",BindingFlags.NonPublic);
// Camera at (0,1.6,0) looking +Z; 60 degree vertical FOV, 65x37 aspect, so the real half-width is about 45 degrees.
var names=new[]{"near","beyondDistance","belowBand","aboveBand","belowBandEdge","aboveBandEdge","sideRight","sideLeft","behind","justInside","justBeyond"};
var centers=new[]{new Vector3(0,1.6f,4),new Vector3(0,1.6f,12),new Vector3(0,-1f,6),new Vector3(0,3.2f,6),new Vector3(0,-.5f,6),new Vector3(0,2.8f,6),new Vector3(5,1.6f,4),new Vector3(-5,1.6f,4),new Vector3(0,1.6f,-3),new Vector3(0,1.6f,7.65f),new Vector3(0,1.6f,7.85f)};
var extent=new Vector3(.25f,.25f,.25f);
int[] frustum={0,0,0,0,0,0,1,1,2,0,0}; // 0 inside the real frustum, 1 outside the real side planes but inside the 15 degree widened band, 2 behind the camera.
uint[] outsideReason={0,0,0,0,0,0,12,11,10,0,0}; // Reason from the normal Outside() path for boxes outside the real frustum.
int n=names.Length;
var eye=new Vector3(0,1.6f,0);
// Config: distance, NearZoneVP (0 widened 15 degrees, 1 unwidened, 2 NaN row 0, 3 infinite row 3), band below/above eye metres.
var cfgNames=new[]{"zone on","zone off distance 0","zone off NaN distance","unwidened NearZoneVP","NaN NearZoneVP row 0","infinite NearZoneVP row 3","narrow band 0.5/0.5"};
var cfgDistance=new[]{7.5f,0f,float.NaN,7.5f,7.5f,7.5f,7.5f};
var cfgVp=new[]{0,0,0,1,2,3,0};
var cfgBelow=new[]{2f,2f,2f,2f,2f,2f,.5f};var cfgAbove=new[]{1f,1f,1f,1f,1f,1f,.5f};
int passes=cfgNames.Length*2;
var buffers=new List<ComputeBuffer>();var failures=new List<string>();
int remaining=passes*2;
var state=new Dictionary<string,object>{{"status","pending"},{"checks",0},{"expectedChecks",passes*(5+5*n)},{"errors",0},{"callbacks",0},{"expectedCallbacks",remaining},{"version",assembly.GetName().Version.ToString()}};
AppDomain.CurrentDomain.SetData(key,state);
void Check(bool okay,string label){state["checks"]=(int)state["checks"]+1;if(!okay){state["errors"]=(int)state["errors"]+1;failures.Add(label);}}
var background=new RenderTexture(65,37,0,RenderTextureFormat.RFloat){enableRandomWrite=true};background.Create();
void Finish()
{
    state["callbacks"]=(int)state["callbacks"]+1;if(--remaining!=0)return;
    foreach(var b in buffers)b.Release();background.Release();Object.DestroyImmediate(background);bundle.Unload(true);
    if((int)state["checks"]!=(int)state["expectedChecks"]||(int)state["callbacks"]!=(int)state["expectedCallbacks"]){state["errors"]=(int)state["errors"]+1;failures.Add("completion counts expected "+state["expectedChecks"]+" checks/"+state["expectedCallbacks"]+" callbacks observed "+state["checks"]+"/"+state["callbacks"]);}
    state["failures"]=string.Join("\n",failures);state["status"]=(int)state["errors"]==0?"PASS":"FAIL";
    System.IO.Directory.CreateDirectory("@@OUT@@");
    System.IO.File.WriteAllText("@@OUT@@/near-zone-gpu-fixture.txt","NEAR_ZONE_GPU_FIXTURE status="+state["status"]+" checks="+state["checks"]+" errors="+state["errors"]+" callbacks="+state["callbacks"]+"; packaged TestBounds/TestCompact over a fully occluding synthetic depth; near-zone reason 40 inside distance/band/widened side planes, zone-off (distance 0/NaN) identical to normal evaluation, beyond-distance/out-of-band/behind-camera boxes unaffected, widened versus unwidened side band, non-finite NearZoneVP fail-open, narrow live band; both Z conventions; all resources retired. Synthetic only, no live visual or performance acceptance.\n"+state["failures"]);
}
// Query-slot projection widened horizontally by the side padding; only m00/m02 change, mirroring the production NearZoneVP construction.
Matrix4x4 Widen(Matrix4x4 q,float degrees)
{
    float m=Mathf.Abs(q.m00),half=Mathf.Atan(1/m),wide=Mathf.Min(half+degrees*Mathf.Deg2Rad,89*Mathf.Deg2Rad),scale=(1/Mathf.Tan(wide))/m;
    q.m00*=scale;q.m02*=scale;return q;
}
var array=Array.CreateInstance(boxType,n);
for(int i=0;i<n;i++)
{
    var box=Activator.CreateInstance(boxType);
    boxType.GetField("center",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,centers[i]);
    boxType.GetField("extent",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,extent);
    boxType.GetField("valid",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,1u);
    boxType.GetField("tag",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,0u);array.SetValue(box,i);
}
var input=new ComputeBuffer(n,32);input.SetData(array);buffers.Add(input);
var heldMask=new ComputeBuffer(1,4);heldMask.SetData(new uint[1]);buffers.Add(heldMask);
var boxAxes=new ComputeBuffer(n,48);buffers.Add(boxAxes);
var projection=GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60,65f/37,.1f,200),false);
var view=Matrix4x4.Scale(new Vector3(1,1,-1))*Matrix4x4.TRS(eye,Quaternion.identity,Vector3.one).inverse;
var cb=new UnityEngine.Rendering.CommandBuffer{name="HiZ near-zone fixture"};
cb.SetComputeIntParam(shader,"HeldMaskValid",0);cb.SetComputeFloatParam(shader,"HeldGlimpseMaxArea",0f);cb.SetComputeIntParam(shader,"OrientedBoxes",0);
cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",0);cb.SetComputeFloatParam(shader,"DecalMinimumDistanceMetres",50);
for(int reverse=0;reverse<2;reverse++)for(int config=0;config<cfgNames.Length;config++)
{
    int rev=reverse,cfg=config,token=40000+rev*cfgNames.Length+cfg;string label=cfgNames[cfg]+" z="+rev;
    bool zoneOn=cfgDistance[cfg]>0&&!float.IsNaN(cfgDistance[cfg])&&!float.IsInfinity(cfgDistance[cfg])&&cfgVp[cfg]<2;
    // Independent oracle of the contract predicate; `reads` is the cell-read count that a zone return must leave at zero.
    bool[] zone=new bool[n];
    for(int i=0;i<n;i++)
    {
        float distance=Vector3.Max(new Vector3(Mathf.Abs(eye.x-centers[i].x),Mathf.Abs(eye.y-centers[i].y),Mathf.Abs(eye.z-centers[i].z))-extent,Vector3.zero).magnitude;
        bool band=centers[i].y+extent.y>=eye.y-cfgBelow[cfg]&&centers[i].y-extent.y<=eye.y+cfgAbove[cfg];
        bool sides=frustum[i]==0||(frustum[i]==1&&cfgVp[cfg]==0);
        zone[i]=zoneOn&&distance<=cfgDistance[cfg]&&band&&sides;
    }
    var info=new ComputeBuffer(4,4);info.SetData(new uint[]{65,37,0,(uint)token});buffers.Add(info);
    var full=new ComputeBuffer(n,48);buffers.Add(full);var compact=new ComputeBuffer(4+(n+3)/4,4);buffers.Add(compact);
    // Fully occluding depth: the nearest possible value in this Z convention, so normal evaluation proves every in-frustum box hidden.
    cb.SetRenderTarget(background);cb.ClearRenderTarget(false,true,new Color(rev==1?1:0,0,0,0));
    var p=projection;if((rev==1)!=SystemInfo.usesReversedZBuffer)p.SetRow(2,p.GetRow(3)-p.GetRow(2));
    var zoneVP=(cfgVp[cfg]==1?projection:Widen(projection,15))*view;
    if(cfgVp[cfg]==2)zoneVP.m00=float.NaN;if(cfgVp[cfg]==3)zoneVP.m33=float.PositiveInfinity;
    cb.SetComputeIntParam(shader,"DetailMode",0);cb.SetComputeMatrixParam(shader,"VP",p*view);cb.SetComputeVectorParam(shader,"CameraPosition",eye);cb.SetComputeFloatParam(shader,"NearPlane",.1f);cb.SetComputeFloatParam(shader,"DepthBias",.00001f);
    cb.SetComputeFloatParam(shader,"NearZoneDistance",cfgDistance[cfg]);cb.SetComputeMatrixParam(shader,"NearZoneVP",zoneVP);cb.SetComputeVectorParam(shader,"NearZoneBand",new Vector4(cfgBelow[cfg],cfgAbove[cfg],0,0));
    cb.SetComputeFloatParam(shader,"SmallCullDistance",0);cb.SetComputeIntParam(shader,"Reversed",rev);cb.SetComputeIntParam(shader,"SourceToken",token);cb.SetComputeIntParam(shader,"TopOrigin",0);
    cb.SetComputeIntParams(shader,"FullSize",65,37);cb.SetComputeIntParam(shader,"BoxCount",n);cb.SetComputeIntParam(shader,"LevelCount",1);
    foreach(string kernel in new[]{"TestBounds","TestCompact"})
    {
        int k=shader.FindKernel(kernel);cb.SetComputeTextureParam(shader,k,"FullDepth",background);cb.SetComputeBufferParam(shader,k,"Boxes",input);cb.SetComputeBufferParam(shader,k,"BoxAxes",boxAxes);
        cb.SetComputeTextureParam(shader,k,"ActorMask",Texture2D.blackTexture);
        cb.SetComputeBufferParam(shader,k,"HeldMask",heldMask);
        for(int i=0;i<13;i++)cb.SetComputeTextureParam(shader,k,"H"+i,background);
        if(kernel=="TestBounds")cb.SetComputeBufferParam(shader,k,"Results",full);
        else{cb.SetComputeBufferParam(shader,k,"DepthInfo",info);cb.SetComputeBufferParam(shader,k,"Compact",compact);}
        cb.DispatchCompute(shader,k,1,1,1);
    }
    // Zone: 0/40. Otherwise the normal path: hidden 1 (reason 0 or exact 36) inside the frustum, 3 with the Outside() reason elsewhere.
    bool Expected(int i,uint s,uint r)=>zone[i]?s==0&&r==40:frustum[i]==0?s==1&&(r==0||r==36):s==3&&r==outsideReason[i];
    cb.RequestAsyncReadback(full,request=>
    {
        try
        {
            Check(!request.hasError,label+" full readback");if(request.hasError)return;var data=request.GetData<uint>();Check(data.Length==n*12,label+" full ABI");if(data.Length!=n*12)return;
            for(int i=0;i<n;i++)
            {
                uint s=data[i*12],r=data[i*12+3];
                Check(Expected(i,s,r),label+" "+names[i]+" full expected "+(zone[i]?"0/40":frustum[i]==0?"1/0|36":"3/"+outsideReason[i])+" observed "+s+"/"+r);
                Check(r!=40||zone[i],label+" "+names[i]+" full reason 40 only inside the zone");
                Check(!zone[i]||data[i*12+2]==0,label+" "+names[i]+" full zone returns before any depth read; reads="+data[i*12+2]);
            }
        }
        catch(Exception error){Check(false,label+" full exception "+error);}finally{Finish();}
    });
    cb.RequestAsyncReadback(compact,request=>
    {
        try
        {
            Check(!request.hasError,label+" compact readback");if(request.hasError)return;var data=request.GetData<uint>();Check(data.Length==4+(n+3)/4,label+" compact ABI");if(data.Length!=4+(n+3)/4)return;
            Check(data[0]==65&&data[1]==37&&data[2]==0&&data[3]==(uint)token,label+" compact metadata");
            for(int i=0;i<n;i++)
            {
                uint lane=(data[4+i/4]>>((i%4)*8))&255u,s=lane&3u,r=lane>>2;
                Check(Expected(i,s,r),label+" "+names[i]+" compact expected "+(zone[i]?"0/40":frustum[i]==0?"1/0|36":"3/"+outsideReason[i])+" observed "+s+"/"+r);
                Check(r!=40||zone[i],label+" "+names[i]+" compact reason 40 only inside the zone");
            }
        }
        catch(Exception error){Check(false,label+" compact exception "+error);}finally{Finish();}
    });
}
Graphics.ExecuteCommandBuffer(cb);cb.Release();return "Submitted near-zone GPU fixture: "+passes+" batches (zone on/off/NaN distance, unwidened and non-finite NearZoneVP, narrow band; both Z conventions); "+state["expectedCallbacks"]+" readbacks pending. Fence/status/cleanup required before another GPU fixture.";
