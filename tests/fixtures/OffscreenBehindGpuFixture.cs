// Standalone packaged-compute fixture. All GPU work shares one ordered command buffer.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const string key="FuckThisCulling.OffscreenBehindGpuV1";
if(AppDomain.CurrentDomain.GetData(key)!=null)throw new Exception("Inspect prior behind fixture before rerunning");
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var bundle=AssetBundle.LoadFromFile("@@ASSETS@@/fuckthisculling");if(bundle==null)throw new Exception("Packaged bundle unavailable");
var shader=bundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");
if(shader==null){bundle.Unload(true);throw new Exception("Packaged compute unavailable");}
var behindType=assembly.GetType("FuckThisCulling.Engine.BehindHides",true);
var boxType=assembly.GetType("FuckThisCulling.Engine.QueryBoxes",true).GetNestedType("Box",BindingFlags.NonPublic);
var coneMethod=behindType.GetMethod("TryBehindCone",BindingFlags.NonPublic|BindingFlags.Static)??throw new MissingMethodException(behindType.FullName,"TryBehindCone");
// Camera at (0,1.6,0) looking +Z; 60 degree vertical FOV, 65x37 aspect: real half-width about 45.4 degrees, cone half = that + 30.
var eye=new Vector3(0,1.6f,0);
var perspective=Matrix4x4.Perspective(60,65f/37,.1f,200);
object[] ConeArgs(Quaternion rotation){return new object[]{rotation,perspective,null,null};}
bool Cone(Quaternion rotation,out Vector4 cone,out float scale){var args=ConeArgs(rotation);bool ok=(bool)coneMethod.Invoke(null,args);cone=ok?(Vector4)args[2]:Vector4.zero;scale=ok?(float)args[3]:0;return ok;}
bool flatOk=Cone(Quaternion.identity,out var flatCone,out var flatScale);
bool pitchedOk=Cone(Quaternion.Euler(40,0,0),out var pitchedCone,out _);
bool steepOk=Cone(Quaternion.Euler(75,0,0),out _,out _);
bool verticalOk=Cone(Quaternion.Euler(-80,0,0),out _,out _);
float halfDegrees=Mathf.Acos(flatCone.z)*Mathf.Rad2Deg;
var names=new[]{"inView","margin","behindFar","behindSide","behindNear","justInsideCone","justOutsideCone","behindAbove"};
Vector3 Polar(float degreesFromForward,float distance,float y){float r=degreesFromForward*Mathf.Deg2Rad;return new Vector3(distance*Mathf.Sin(r),y,distance*Mathf.Cos(r));}
var centers=new[]{new Vector3(0,1.6f,10),Polar(60,20,1.6f),new Vector3(0,1.6f,-60),Polar(120,60,1.6f),new Vector3(0,1.6f,-20),Polar(70,60,1.6f),Polar(82,60,1.6f),new Vector3(0,40,-80)};
var extent=new Vector3(.25f,.25f,.25f);
int n=names.Length;
// kind: 0 in frustum (hidden by the synthetic depth), 1 outside the frustum but inside the cone (margin), 2 behind (reason from the oracle below).
int[] kind={0,1,2,2,2,1,2,2};
// Config: enabled, BehindCone source (0 flat, 1 disabled by steep pitch), minimum distance.
var cfgNames=new[]{"behind on min 50","behind on min 0","behind disabled","steep pitch disables behind"};
var cfgEnabled=new[]{true,true,false,false};var cfgMin=new[]{50f,0f,0f,50f};
int passes=cfgNames.Length*2;
var buffers=new List<ComputeBuffer>();var failures=new List<string>();
int remaining=passes*2;
var state=new Dictionary<string,object>{{"status","pending"},{"checks",0},{"expectedChecks",passes*(5+2*n)+6},{"errors",0},{"callbacks",0},{"expectedCallbacks",remaining},{"version",assembly.GetName().Version.ToString()}};
AppDomain.CurrentDomain.SetData(key,state);
void Check(bool okay,string label){state["checks"]=(int)state["checks"]+1;if(!okay){state["errors"]=(int)state["errors"]+1;failures.Add(label);}}
// CPU contract of the cone: pitch widens the yaw extent; a frustum that can contain the vertical disables behind.
Check(flatOk&&Mathf.Abs(halfDegrees-(Mathf.Atan(Mathf.Tan(30*Mathf.Deg2Rad)*65f/37)*Mathf.Rad2Deg+30))<.05f,"flat cone half = horizontal half FOV + 30 (observed "+halfDegrees+")");
Check(pitchedOk&&pitchedCone.z<flatCone.z,"pitched frustum widens the yaw half-extent");
Check(!steepOk,"frustum containing the vertical (pitch 75, vertical FOV 60) disables behind");
Check(!verticalOk,"looking nearly straight up disables behind");
Check(flatCone.x==0&&Mathf.Abs(flatCone.y-1)<1e-5f,"flat cone axis is world +Z");
Check(flatScale>0,"bucket scale positive");
// Independent oracle of the contract: reason for a behind box.
uint BehindReason(int i,float minimum)
{
    float fromBehind=Vector3.Angle(new Vector3(centers[i].x-eye.x,0,centers[i].z-eye.z),new Vector3(0,0,-1));
    float distance=Vector3.Max(new Vector3(Mathf.Abs(eye.x-centers[i].x),Mathf.Abs(eye.y-centers[i].y),Mathf.Abs(eye.z-centers[i].z))-extent,Vector3.zero).magnitude;
    if(distance<minimum)return 56;
    return 48u+(uint)Mathf.Min(7,(int)(8*fromBehind/(180-halfDegrees)));
}
var background=new RenderTexture(65,37,0,RenderTextureFormat.RFloat){enableRandomWrite=true};background.Create();
void Finish()
{
    state["callbacks"]=(int)state["callbacks"]+1;if(--remaining!=0)return;
    foreach(var b in buffers)b.Release();background.Release();Object.DestroyImmediate(background);bundle.Unload(true);
    if((int)state["checks"]!=(int)state["expectedChecks"]||(int)state["callbacks"]!=(int)state["expectedCallbacks"]){state["errors"]=(int)state["errors"]+1;failures.Add("completion counts expected "+state["expectedChecks"]+" checks/"+state["expectedCallbacks"]+" callbacks observed "+state["checks"]+"/"+state["callbacks"]);}
    state["failures"]=string.Join("\n",failures);state["status"]=(int)state["errors"]==0?"PASS":"FAIL";
    System.IO.Directory.CreateDirectory("@@OUT@@");
    System.IO.File.WriteAllText("@@OUT@@/offscreen-behind-gpu-fixture.txt","OFFSCREEN_BEHIND_GPU_FIXTURE status="+state["status"]+" checks="+state["checks"]+" errors="+state["errors"]+" callbacks="+state["callbacks"]+"; packaged TestBounds/TestCompact over a fully occluding synthetic depth; reasons 48..55 far behind (bucket by angle from directly behind), 56 behind inside the minimum radius, margin boxes (outside the frustum, inside frustum yaw + 30 degrees) keep their Outside reason, disabled/steep-pitch dispatches emit no behind reason; CPU cone contract (pitch widening, vertical disable); both Z conventions; all resources retired. Synthetic only, no live visual or performance acceptance.\n"+state["failures"]);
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
var projection=GL.GetGPUProjectionMatrix(perspective,false);
var view=Matrix4x4.Scale(new Vector3(1,1,-1))*Matrix4x4.TRS(eye,Quaternion.identity,Vector3.one).inverse;
var cb=new UnityEngine.Rendering.CommandBuffer{name="HiZ behind fixture"};
cb.SetComputeIntParam(shader,"HeldMaskValid",0);cb.SetComputeFloatParam(shader,"HeldGlimpseMaxArea",0f);cb.SetComputeIntParam(shader,"OrientedBoxes",0);
cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",0);cb.SetComputeFloatParam(shader,"DecalMinimumDistanceMetres",50);
for(int reverse=0;reverse<2;reverse++)for(int config=0;config<cfgNames.Length;config++)
{
    int rev=reverse,cfg=config,token=41000+rev*cfgNames.Length+cfg;string label=cfgNames[cfg]+" z="+rev;
    // Expected state/reason per box under this configuration.
    var expectedState=new uint[n];var expectedReason=new uint[n];var behind=new bool[n];
    for(int i=0;i<n;i++)
    {
        expectedState[i]=kind[i]==0?1u:3u;
        behind[i]=kind[i]==2&&cfgEnabled[cfg];
        if(behind[i])expectedReason[i]=BehindReason(i,cfgMin[cfg]);
    }
    var info=new ComputeBuffer(4,4);info.SetData(new uint[]{65,37,0,(uint)token});buffers.Add(info);
    var full=new ComputeBuffer(n,48);buffers.Add(full);var compact=new ComputeBuffer(4+(n+3)/4,4);buffers.Add(compact);
    cb.SetRenderTarget(background);cb.ClearRenderTarget(false,true,new Color(rev==1?1:0,0,0,0));
    var p=projection;if((rev==1)!=SystemInfo.usesReversedZBuffer)p.SetRow(2,p.GetRow(3)-p.GetRow(2));
    cb.SetComputeIntParam(shader,"DetailMode",0);cb.SetComputeMatrixParam(shader,"VP",p*view);cb.SetComputeVectorParam(shader,"CameraPosition",eye);cb.SetComputeFloatParam(shader,"NearPlane",.1f);cb.SetComputeFloatParam(shader,"DepthBias",.00001f);
    cb.SetComputeFloatParam(shader,"NearZoneDistance",0);cb.SetComputeMatrixParam(shader,"NearZoneVP",Matrix4x4.identity);cb.SetComputeVectorParam(shader,"NearZoneBand",Vector4.zero);
    // The steep-pitch configuration binds exactly what the engine binds when TryBehindCone refuses: disabled.
    cb.SetComputeIntParam(shader,"BehindEnabled",cfgEnabled[cfg]?1:0);cb.SetComputeVectorParam(shader,"BehindCone",cfgEnabled[cfg]?flatCone:Vector4.zero);
    cb.SetComputeVectorParam(shader,"BehindParams",new Vector4(cfgEnabled[cfg]?flatScale:0,cfgMin[cfg],0,0));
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
    // Every non-behind outside box must keep a plain Outside() reason (< 48); behind boxes carry the oracle reason; in-view boxes are hidden.
    void Verify(string source,int i,uint s,uint r)
    {
        Check(s==expectedState[i]&&(kind[i]==0?r==0||r==36:behind[i]?r==expectedReason[i]:r>=10&&r<48),label+" "+names[i]+" "+source+" expected "+expectedState[i]+"/"+(kind[i]==0?"0|36":behind[i]?expectedReason[i].ToString():"10..47")+" observed "+s+"/"+r);
    }
    cb.RequestAsyncReadback(full,request=>
    {
        try
        {
            Check(!request.hasError,label+" full readback");if(request.hasError)return;var data=request.GetData<uint>();Check(data.Length==n*12,label+" full ABI");if(data.Length!=n*12)return;
            for(int i=0;i<n;i++)Verify("full",i,data[i*12],data[i*12+3]);
        }
        catch(Exception error){Check(false,label+" full exception "+error);}finally{Finish();}
    });
    cb.RequestAsyncReadback(compact,request=>
    {
        try
        {
            Check(!request.hasError,label+" compact readback");if(request.hasError)return;var data=request.GetData<uint>();Check(data.Length==4+(n+3)/4,label+" compact ABI");if(data.Length!=4+(n+3)/4)return;
            Check(data[0]==65&&data[1]==37&&data[2]==0&&data[3]==(uint)token,label+" compact metadata");
            for(int i=0;i<n;i++){uint lane=(data[4+i/4]>>((i%4)*8))&255u;Verify("compact",i,lane&3u,lane>>2);}
        }
        catch(Exception error){Check(false,label+" compact exception "+error);}finally{Finish();}
    });
}
Graphics.ExecuteCommandBuffer(cb);cb.Release();return "Submitted behind GPU fixture: "+passes+" batches (behind on/min radius 50 and 0/off/steep pitch; both Z conventions); "+state["expectedCallbacks"]+" readbacks pending. Fence/status/cleanup required before another GPU fixture.";
