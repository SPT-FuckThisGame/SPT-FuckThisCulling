// Parent-coordinated only: close EFT, pause any playing Editor, and build the matching new bundle first.
// Synchronized CPU + driver + GPU wall envelope; NOT isolated GPU timing or client FPS.
const string root="@@OUT@@";
const int size=64,count=100000,repeats=16,rounds=6,token=28901;
if(Application.isPlaying&&!EditorApplication.isPaused)throw new Exception("Pause the playing Editor before this isolated fixture.");
if(SystemInfo.graphicsDeviceType!=UnityEngine.Rendering.GraphicsDeviceType.Direct3D11||!SystemInfo.supportsAsyncGPUReadback)throw new Exception("D3D11 + async readback required.");
string Hash(string file){using(var h=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(h.ComputeHash(System.IO.File.ReadAllBytes(file))).Replace("-","");}
var receipt=System.IO.File.ReadAllText("@@ASSETS@@/bundle-receipt.json");
string ReceiptHash(string key)=>System.Text.RegularExpressions.Regex.Match(receipt,"\""+key+"\"\\s*:\\s*\"([A-Fa-f0-9]+)\"").Groups[1].Value;
if(!string.Equals(Hash("@@ASSETS@@/Visibility.compute"),ReceiptHash("computeSha256"),StringComparison.OrdinalIgnoreCase)||!string.Equals(Hash("@@ASSETS@@/fuckthisculling"),ReceiptHash("bundleSha256"),StringComparison.OrdinalIgnoreCase))throw new Exception("Build matching new shader assets/receipt before executing; do not test a stale bundle.");
if(!System.IO.File.ReadAllText("@@ASSETS@@/Visibility.compute").Contains("RefineDetailHoles"))throw new Exception("Distant-detail shader contract is not ready; do not execute yet.");
AssetBundle bundle=null;Texture2D source=null;var levels=new List<RenderTexture>();var buffers=new List<ComputeBuffer>();var commands=new List<UnityEngine.Rendering.CommandBuffer>();
var rows=new List<string>{"round,warmup,detailMode,boxes,queriesPerBatch,compactPayloadBytes,batchWallMs,normalizedWallMsPerQuery"};
int checks=0,fences=0;string failure=null;double measuredWall=0;var measured=new double[rounds,3];
void Check(bool ok,string why){checks++;if(!ok)throw new Exception("Distant detail envelope fixture: "+why);}
try
{
    bundle=AssetBundle.LoadFromFile("@@ASSETS@@/fuckthisculling");Check(bundle!=null,"bundle load");
    var shader=bundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");Check(shader!=null&&shader.HasKernel("TestCompact"),"new packaged compute");
    var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
    var boxType=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true).GetNestedType("Box",BindingFlags.NonPublic);Check(System.Runtime.InteropServices.Marshal.SizeOf(boxType)==32,"Box ABI32");
    var centerField=boxType.GetField("center",BindingFlags.Instance|BindingFlags.NonPublic);var extentField=boxType.GetField("extent",BindingFlags.Instance|BindingFlags.NonPublic);var validField=boxType.GetField("valid",BindingFlags.Instance|BindingFlags.NonPublic);var tagField=boxType.GetField("tag",BindingFlags.Instance|BindingFlags.NonPublic);
    var boxes=Array.CreateInstance(boxType,count);
    for(int i=0;i<count;i++)
    {
        int family=i%20<12?0:i%20<14?1:i%20<17?2:3;float vary=((i/20)%17-8)*.00015f;
        var center=family==0?new Vector3(-.5f+vary,-.5f+vary,.5f):new Vector3(.015625f+vary,.015625f-vary,.5f);
        float e=family==0?.04f:family==1?.005f:family==2?.06f:.5f;var box=Activator.CreateInstance(boxType);
        centerField.SetValue(box,center);extentField.SetValue(box,new Vector3(e,e,.01f));validField.SetValue(box,1u);tagField.SetValue(box,0u);boxes.SetValue(box,i);
    }
    var input=new ComputeBuffer(count,32);buffers.Add(input);input.SetData(boxes);
    var boxAxes=new ComputeBuffer(count,48);buffers.Add(boxAxes);
    int words=4+(count+3)/4;var compact=new ComputeBuffer(words,4);buffers.Add(compact);var info=new ComputeBuffer(4,4);buffers.Add(info);
    var heldMask=new ComputeBuffer(1,4);buffers.Add(heldMask);heldMask.SetData(new uint[1]);
    source=new Texture2D(size,size,TextureFormat.RFloat,false,true){name="HiZ detail envelope source",filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp};
    var depth=Enumerable.Repeat(.8f,size*size).ToArray();depth[32+32*size]=0;depth[48+48*size]=0;source.SetPixelData(depth,0);source.Apply(false,true);
    int w=size,h=size;do{w=(w+1)/2;h=(h+1)/2;var level=new RenderTexture(w,h,0,RenderTextureFormat.RFloat,RenderTextureReadWrite.Linear){enableRandomWrite=true,filterMode=FilterMode.Point};levels.Add(level);Check(level.Create(),"pyramid allocation");}while(w>1||h>1);
    var pyramid=new UnityEngine.Rendering.CommandBuffer{name="HiZ detail envelope untimed hierarchy"};commands.Add(pyramid);
    pyramid.SetComputeIntParam(shader,"Reversed",1);pyramid.SetComputeIntParam(shader,"SourceToken",token);
    for(int i=0;i<levels.Count;i++)
    {
        int k=shader.FindKernel(i==0?"CopyDepth":"ReduceDepth");var dst=levels[i];
        pyramid.SetComputeIntParams(shader,"SourceSize",i==0?size:levels[i-1].width,i==0?size:levels[i-1].height);pyramid.SetComputeIntParams(shader,"DestinationSize",dst.width,dst.height);pyramid.SetComputeIntParam(shader,"RecordSource",i==0?1:0);
        pyramid.SetComputeTextureParam(shader,k,"ActorMask",Texture2D.blackTexture);
        pyramid.SetComputeBufferParam(shader,k,"DepthInfo",info);pyramid.SetComputeTextureParam(shader,k,"Source",i==0?new UnityEngine.Rendering.RenderTargetIdentifier(source):new UnityEngine.Rendering.RenderTargetIdentifier(levels[i-1]));pyramid.SetComputeTextureParam(shader,k,"Destination",dst);pyramid.DispatchCompute(shader,k,(dst.width+7)/8,(dst.height+7)/8,1);
    }
    bool pyramidDone=false;pyramid.RequestAsyncReadback(info,r=>{pyramidDone=true;if(r.hasError){failure="hierarchy header readback";return;}var d=r.GetData<uint>();if(d.Length!=4||d[0]!=size||d[1]!=size||d[2]!=0||d[3]!=token)failure="hierarchy source metadata";});
    Graphics.ExecuteCommandBuffer(pyramid);UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();Check(pyramidDone&&failure==null,"untimed hierarchy/header fence "+failure);
    int query=shader.FindKernel("TestCompact");var callbacks=new Action<UnityEngine.Rendering.AsyncGPUReadbackRequest>[3];
    for(int mode=0;mode<3;mode++)
    {
        int m=mode;callbacks[m]=r=>{
            fences++;if(r.hasError){failure="compact readback mode "+m;return;}var d=r.GetData<uint>();
            if(d.Length!=words||d[0]!=size||d[1]!=size||d[2]!=0||d[3]!=token){failure="compact metadata mode "+m;return;}
            foreach(int index in new[]{0,12,14,17})
            {
                uint lane=(d[4+index/4]>>((index&3)*8))&255u;uint expected=index==0?1u:index==12&&m>0?129u:index==14&&m==2?133u:0u;
                if(lane!=expected)failure="mode "+m+" case "+index+" expected lane "+expected+" actual "+lane;
            }
        };
    }
    UnityEngine.Rendering.CommandBuffer QueryBatch(int mode,int dispatches)
    {
        var cb=new UnityEngine.Rendering.CommandBuffer{name="HiZ detail envelope mode "+mode+" x"+dispatches};commands.Add(cb);
        cb.SetComputeIntParam(shader,"DetailMode",mode);cb.SetComputeVectorParam(shader,"DetailOutputSize",new Vector4(96,96,0,0));cb.SetComputeFloatParam(shader,"DetailMinDistance",100);cb.SetComputeFloatParam(shader,"DetailMaxDiameter",2);cb.SetComputeFloatParam(shader,"DetailMaxVisibleArea",4);cb.SetComputeFloatParam(shader,"DetailBoundsScale",1);cb.SetComputeFloatParam(shader,"DetailBoundsPadding",0);
        cb.SetComputeMatrixParam(shader,"VP",Matrix4x4.identity);cb.SetComputeMatrixParam(shader,"RasterVP",Matrix4x4.identity);cb.SetComputeVectorParam(shader,"CameraPosition",new Vector4(0,0,-200,0));cb.SetComputeFloatParam(shader,"NearPlane",.1f);cb.SetComputeFloatParam(shader,"DepthBias",.00001f);cb.SetComputeFloatParam(shader,"SmallCullDistance",0);
        cb.SetComputeIntParam(shader,"Reversed",1);cb.SetComputeIntParam(shader,"SourceToken",token);cb.SetComputeIntParam(shader,"TopOrigin",0);cb.SetComputeIntParams(shader,"FullSize",size,size);cb.SetComputeIntParam(shader,"BoxCount",count);cb.SetComputeIntParam(shader,"LevelCount",levels.Count);
        cb.SetComputeBufferParam(shader,query,"HeldMask",heldMask);cb.SetComputeIntParam(shader,"HeldMaskValid",0);cb.SetComputeFloatParam(shader,"HeldGlimpseMaxArea",0f);
        cb.SetComputeBufferParam(shader,query,"BoxAxes",boxAxes);cb.SetComputeIntParam(shader,"OrientedBoxes",0);
        cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",0);cb.SetComputeFloatParam(shader,"DecalMinimumDistanceMetres",50);
        cb.SetComputeBufferParam(shader,query,"Boxes",input);cb.SetComputeBufferParam(shader,query,"Compact",compact);cb.SetComputeBufferParam(shader,query,"DepthInfo",info);cb.SetComputeTextureParam(shader,query,"FullDepth",source);for(int i=0;i<13;i++)cb.SetComputeTextureParam(shader,query,"H"+i,levels[Math.Min(i,levels.Count-1)]);
        cb.SetComputeTextureParam(shader,query,"ActorMask",Texture2D.blackTexture);
        for(int i=0;i<dispatches;i++)cb.DispatchCompute(shader,query,(count+63)/64,1,1);cb.RequestAsyncReadback(compact,callbacks[mode]);return cb;
    }
    void Execute(UnityEngine.Rendering.CommandBuffer cb){int before=fences;Graphics.ExecuteCommandBuffer(cb);UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();Check(fences==before+1&&failure==null,"compact fence/classification "+failure);}
    // Validate mixed cases before timing; no cameras, renderers or images are read back.
    for(int mode=0;mode<3;mode++)Execute(QueryBatch(mode,1));
    var batches=new[]{QueryBatch(0,repeats),QueryBatch(1,repeats),QueryBatch(2,repeats)};
    for(int round=0;round<rounds+2;round++)for(int step=0;step<3;step++)
    {
        int mode=(round+step)%3;var timer=System.Diagnostics.Stopwatch.StartNew();Execute(batches[mode]);timer.Stop();double elapsed=timer.Elapsed.TotalMilliseconds;
        rows.Add(string.Join(",",round,round<2?1:0,mode,count,repeats,words*4,elapsed.ToString("R",System.Globalization.CultureInfo.InvariantCulture),(elapsed/repeats).ToString("R",System.Globalization.CultureInfo.InvariantCulture)));
        if(round>=2){measured[round-2,mode]=elapsed;measuredWall+=elapsed;Check(measuredWall<5000,"five-second measured wall-work budget; stop rather than extend");}
    }
    string file=root+"/distant-detail-envelope.csv";System.IO.File.WriteAllLines(file,rows);
    return "DISTANT_DETAIL_ENVELOPE_PASS checks="+checks+" fences="+fences+"; 100000 boxes (60% solid-occluded,10% tiny over hole,15% bounded one-hole refinement,15% over-cap); modes0/1/2 same kernel; two warmups +six measured rounds,16 queries/batch, compact payload="+(words*4)+"B. CSV="+file+". Synchronized CPU+driver+GPU wall envelope including one compact readback/fence and validation per batch; not isolated GPU timing or client FPS. All fixture resources retired in finally.";
}
finally
{
    UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();foreach(var cb in commands)cb.Release();foreach(var b in buffers)b.Release();foreach(var rt in levels){rt.Release();Object.DestroyImmediate(rt);}if(source!=null)Object.DestroyImmediate(source);if(bundle!=null)bundle.Unload(true);
}
