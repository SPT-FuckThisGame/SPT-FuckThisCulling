// Standalone packaged-compute fixture. All GPU work shares one ordered command buffer.
// Binds synthetic R8 actor masks to the real copy/query kernels (no camera stencil, no draw pass: the stencil pass itself is only exercised in Play/in-game).
// Hidden-only hold: lanes whose HeldMask bit 1 is set (engine-owned hide) read actor pixels as near through the actor-flagged pyramid (ActorChain=1); every other lane keeps reading them as far.
EditorApplication.isPaused=true;
const string key="FuckThisCulling.ActorMaskGpuV1";
if(AppDomain.CurrentDomain.GetData(key)!=null)throw new Exception("Inspect prior actor-mask fixture before rerunning");
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var bundle=AssetBundle.LoadFromFile("@@ASSETS@@/fuckthisculling");if(bundle==null)throw new Exception("Packaged bundle unavailable");
var shader=bundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");
if(shader==null){bundle.Unload(true);throw new Exception("Packaged compute unavailable");}
var maskShader=bundle.LoadAsset<Shader>("Assets/Editor/FuckThisCullingBuild/ActorMask.shader");
if(maskShader==null||!maskShader.isSupported){bundle.Unload(true);throw new Exception("Packaged actor mask shader unavailable");}
// Standalone (no kit): the moved type when present, else the pre-WP3.1 VisibilityEngine members.
Type PartType(string name)=>assembly.GetType("FuckThisCulling.Engine."+name)??assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
var nearIgnoreType=PartType("NearOccluderIgnore");
var boxType=assembly.GetType("FuckThisCulling.Engine.QueryBoxes").GetNestedType("Box",BindingFlags.NonPublic);
var tryIgnore=nearIgnoreType.GetMethod("TryNearIgnore",BindingFlags.NonPublic|BindingFlags.Static);
var depthTerms=PartType("StableProjection").GetMethod("DepthProjectionTerms",BindingFlags.NonPublic|BindingFlags.Static);
if(tryIgnore==null||depthTerms==null||boxType==null){bundle.Unload(true);throw new Exception("Engine near-ignore surface unavailable");}
foreach(string kernel in new[]{"CopyDepth","ReduceDepth","TestCompact"})if(!shader.HasKernel(kernel)){bundle.Unload(true);throw new Exception("Missing kernel "+kernel);}
// Square 64x64 source (32x32 level 0), camera at (0,1.6,0) looking +Z, 60 degree FOV.
const int S=64,Half=32;
var eye=new Vector3(0,1.6f,0);
var baseProjection=GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60,1f,.1f,200),false);
var view=Matrix4x4.Scale(new Vector3(1,1,-1))*Matrix4x4.TRS(eye,Quaternion.identity,Vector3.one).inverse;
var buffers=new List<ComputeBuffer>();var targets=new List<RenderTexture>();var uploads=new List<Texture>();var failures=new List<string>();
int remaining=0;
// Scenarios per Z convention x 2 readbacks x 3 checks, plus 10 tiny-hole batches per convention x 1 readback x 4 checks, plus 4 hold-pyramid batches x 1 readback x 8 checks, plus 2 oracle-distinction checks per convention.
const int scenarioCount=5,tinyCount=10,holdCount=4;
// The fixture's IgnoreRangeMetres (a test parameter, independent of the shipped default): near-ignored samples read as the raw depth of this view depth (an actor-masked sample never does: the mask wins).
const float DefaultRange=30f;
int expectedCallbacks=2*(scenarioCount*2+tinyCount+holdCount),expectedChecks=2*(scenarioCount*2*3+tinyCount*4+holdCount*8+2);
var state=new Dictionary<string,object>{{"status","pending"},{"checks",0},{"expectedChecks",expectedChecks},{"errors",0},{"callbacks",0},{"expectedCallbacks",expectedCallbacks},{"version",assembly.GetName().Version.ToString()}};
AppDomain.CurrentDomain.SetData(key,state);
var cb=new UnityEngine.Rendering.CommandBuffer{name="HiZ actor-mask fixture"};
void Check(bool okay,string label){state["checks"]=(int)state["checks"]+1;if(!okay){state["errors"]=(int)state["errors"]+1;failures.Add(label);}}
void Finish()
{
    state["callbacks"]=(int)state["callbacks"]+1;if(--remaining!=0)return;
    try
    {
        foreach(var b in buffers)b.Release();foreach(var t in targets){t.Release();Object.DestroyImmediate(t);}foreach(var t in uploads)Object.DestroyImmediate(t);bundle.Unload(true);
        if((int)state["checks"]!=(int)state["expectedChecks"]||(int)state["callbacks"]!=(int)state["expectedCallbacks"]){state["errors"]=(int)state["errors"]+1;failures.Add("completion counts expected "+state["expectedChecks"]+" checks/"+state["expectedCallbacks"]+" callbacks observed "+state["checks"]+"/"+state["callbacks"]);}
    }
    finally
    {
        state["failures"]=string.Join("\n",failures);state["status"]=(int)state["errors"]==0?"PASS":"FAIL";
        System.IO.Directory.CreateDirectory("@@OUT@@");
        System.IO.File.WriteAllText("@@OUT@@/actor-mask-gpu-fixture.txt","ACTOR_MASK_GPU_FIXTURE status="+state["status"]+" checks="+state["checks"]+" errors="+state["errors"]+" callbacks="+state["callbacks"]+"; packaged CopyDepth/ReduceDepth/TestCompact with synthetic R8 masks: masked samples (valid and invalid) read as far in level 0 and in FullDepth tiny-hole refinement; unmasked samples, IgnoreActors=0, empty and dummy masks unchanged; composed with the near-occluder ignore (near-ignored pixels read the range depth, the actor mask wins over it, including a hidden lane that still reads masked near-ignorable pixels as near); ReduceDepth inherits without re-applying; hidden-only hold (ActorChain, HeldMask bit 1): a hidden lane behind a masked block stays occluded through the flagged pyramid, the live mask and a flagged FullDepth while unhidden and held-only lanes read the actors as far and a far non-actor hole still reveals a hidden lane, with ActorChain off and HeldMaskValid 0 reading plain far; both Z conventions; all resources retired. Synthetic only: the camera stencil pass, FuckTheseFX reuse and live visuals are not covered.\n"+state["failures"]);
    }
}
ComputeBuffer Buffer(int count,int stride){var b=new ComputeBuffer(count,stride);buffers.Add(b);return b;}
RenderTexture Target(int w,int h){var t=new RenderTexture(w,h,0,RenderTextureFormat.RFloat,RenderTextureReadWrite.Linear){enableRandomWrite=true};t.Create();targets.Add(t);return t;}
RenderTexture Upload(float[] values){var up=new Texture2D(S,S,TextureFormat.RFloat,false,true);up.SetPixelData(values,0);up.Apply(false,false);uploads.Add(up);var t=Target(S,S);cb.CopyTexture(up,t);return t;}
Texture UploadMask(byte[] values){var up=new Texture2D(S,S,TextureFormat.R8,false,true){filterMode=FilterMode.Point};up.SetPixelData(values,0);up.Apply(false,false);uploads.Add(up);return up;}
void ReadBuffer(ComputeBuffer b,string label,Action<uint[]> receive)
{
    remaining++;
    cb.RequestAsyncReadback(b,request=>{try{Check(!request.hasError,label+" readback");if(request.hasError)return;receive(request.GetData<uint>().ToArray());}catch(Exception error){Check(false,label+" exception "+error);}finally{Finish();}});
}
// NaN expectations accept NaN or the far value (nanOrFar): NaN comparisons are not guaranteed under the compiled non-strict float mode, and both read as invalid downstream.
void ReadFloats(RenderTexture t,int w,int h,string label,float[] want,bool nanOrFar,float far)
{
    remaining++;
    cb.RequestAsyncReadback(t,0,request=>
    {
        try
        {
            Check(!request.hasError,label+" readback");if(request.hasError)return;
            var data=request.GetData<float>();Check(data.Length==w*h,label+" extent");if(data.Length!=w*h)return;
            int bad=0;string first="";
            for(int i=0;i<want.Length;i++)
            {
                bool okay=float.IsNaN(want[i])?float.IsNaN(data[i])||(nanOrFar&&data[i]==far):want[i]==data[i];
                if(!okay&&bad++==0)first=" first "+(i%w)+","+(i/w)+" want "+want[i]+" got "+data[i];
            }
            Check(bad==0,label+" "+bad+" mismatches"+first);
        }
        catch(Exception error){Check(false,label+" exception "+error);}finally{Finish();}
    });
}
Matrix4x4 Projection(int rev){var p=baseProjection;if((rev==1)!=SystemInfo.usesReversedZBuffer)p.SetRow(2,p.GetRow(3)-p.GetRow(2));return p;}
float RawDepth(Matrix4x4 p,float metres){var c=p*new Vector4(0,0,-metres,1);return c.z/c.w;}
Vector4 Terms(Matrix4x4 p)=>(Vector4)depthTerms.Invoke(null,new object[]{p});
// Mirrors VisibilityEngine.BindNearIgnore: the production parameter computation (threshold, range cap, rect), disabled values (0, empty rect) when it declines.
bool TryParams(Matrix4x4 p,int rev,float metres,float widthPercent,float heightPercent,int[] rect,out float raw,out float rangeRaw)
{
    var args=new object[]{Terms(p),rev==1,metres,DefaultRange,widthPercent,heightPercent,S,S,rect,0f,0f};
    bool on=(bool)tryIgnore.Invoke(null,args);raw=(float)args[9];rangeRaw=(float)args[10];return on;
}
void BindIgnore(int rev,Matrix4x4 p,float metres,float widthPercent,float heightPercent)
{
    var rect=new int[4];bool on=TryParams(p,rev,metres,widthPercent,heightPercent,rect,out float raw,out float rangeRaw);
    if(!on){raw=0;rangeRaw=0;Array.Clear(rect,0,4);}
    cb.SetComputeIntParam(shader,"NearIgnoreEnabled",on?1:0);cb.SetComputeFloatParam(shader,"NearIgnoreRawDepth",raw);cb.SetComputeFloatParam(shader,"NearIgnoreRangeRawDepth",rangeRaw);cb.SetComputeIntParams(shader,"NearIgnoreRect",rect);
}
void Common(int rev,Matrix4x4 p,int token,int boxCount)
{
    cb.SetComputeIntParam(shader,"Reversed",rev);cb.SetComputeIntParam(shader,"SourceToken",token);cb.SetComputeIntParam(shader,"TopOrigin",0);cb.SetComputeIntParam(shader,"DetailMode",0);
    cb.SetComputeMatrixParam(shader,"VP",p*view);cb.SetComputeMatrixParam(shader,"RasterVP",p*view);cb.SetComputeVectorParam(shader,"CameraPosition",eye);
    cb.SetComputeFloatParam(shader,"NearPlane",.1f);cb.SetComputeFloatParam(shader,"DepthBias",.00001f);cb.SetComputeFloatParam(shader,"SmallCullDistance",0);
    cb.SetComputeFloatParam(shader,"NearZoneDistance",0);cb.SetComputeMatrixParam(shader,"NearZoneVP",Matrix4x4.identity);cb.SetComputeVectorParam(shader,"NearZoneBand",Vector4.zero);
    cb.SetComputeIntParam(shader,"HeldMaskValid",0);cb.SetComputeFloatParam(shader,"HeldGlimpseMaxArea",0f);cb.SetComputeIntParam(shader,"OrientedBoxes",0);cb.SetComputeIntParam(shader,"ActorChain",0);
    cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",0);cb.SetComputeFloatParam(shader,"DecalMinimumDistanceMetres",50);
    cb.SetComputeIntParams(shader,"FullSize",S,S);cb.SetComputeIntParam(shader,"BoxCount",boxCount);cb.SetComputeIntParam(shader,"LevelCount",1);
}
ComputeBuffer Boxes(Vector3[] centers,Vector3 extent)
{
    var array=Array.CreateInstance(boxType,centers.Length);
    for(int i=0;i<centers.Length;i++)
    {
        var box=Activator.CreateInstance(boxType);
        boxType.GetField("center",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,centers[i]);
        boxType.GetField("extent",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,extent);
        boxType.GetField("valid",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,1u);
        boxType.GetField("tag",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,0u);array.SetValue(box,i);
    }
    var input=Buffer(centers.Length,32);input.SetData(array);return input;
}
var heldMask=Buffer(1,4);heldMask.SetData(new uint[1]);
// Two bits per lane: bit 2k = held, bit 2k+1 = hidden. Single-lane hidden mask for the tiny-hole batches.
var hiddenMask=Buffer(1,4);hiddenMask.SetData(new uint[]{2u});
var boxAxes=Buffer(2,48);
var detailBoxes=Boxes(new[]{new Vector3(0,1.6f,12)},new Vector3(.5f,.5f,.5f));
// Mask pattern: a block, three isolated pixels (one on the last column/first row corner, one inside the near-ignore rectangle) so edges and single samples are covered.
bool Masked(int x,int y)=>(x>=8&&x<24&&y>=8&&y<40)||(x==50&&y==50)||(x==63&&y==0)||(x==30&&y==30);
var patternBytes=new byte[S*S];for(int i=0;i<patternBytes.Length;i++)patternBytes[i]=Masked(i%S,i/S)?(byte)255:(byte)0;
var patternMask=UploadMask(patternBytes);var emptyMask=UploadMask(new byte[S*S]);
var fullBytes=new byte[S*S];for(int i=0;i<fullBytes.Length;i++)fullBytes[i]=255;var fullMask=UploadMask(fullBytes);
float[] Reduce(float[] source,int sw,int sh,int rev)
{
    float far=rev==1?0f:1f;int dw=(sw+1)/2,dh=(sh+1)/2;var destination=new float[dw*dh];
    for(int y=0;y<dh;y++)for(int x=0;x<dw;x++)
    {
        float z=rev==1?1f:0f;
        for(int q=0;q<4;q++)
        {
            int px=x*2+(q&1),py=y*2+(q>>1);float s=px>=sw||py>=sh?far:source[py*sw+px];
            if(!(s>=0&&s<=1))s=far;z=rev==1?Mathf.Min(z,s):Mathf.Max(z,s);
        }
        destination[y*dw+x]=z;
    }
    return destination;
}
// Pyramid oracle: mixed near/far cells, NaN/negative/over-one/infinite samples; contract: near ignore (in-rect, valid, nearer than 0.5 m -> the raw depth of the range cap) then actor mask (masked -> far, valid or not; the mask wins over the near ignore).
// Level 0 (CopyDepth) and ReduceDepth (which must NOT re-apply either filter) are compared exactly.
var names=new[]{"actors on","actors on + near ignore","actors off, mask bound","actors on, empty mask","actors on, dummy mask"};
var ignoreCase=new[]{1,1,0,1,1};var maskCase=new[]{1,1,1,2,0};var nearCase=new[]{false,true,false,false,false};
for(int rev=0;rev<2;rev++)
{
    int r=rev;var p=Projection(rev);float far=rev==1?0f:1f;
    var linear=new[]{.2f,.4f,.6f,.8f,2f,10f,50f};var invalid=new[]{float.NaN,-.5f,1.5f,float.PositiveInfinity};
    var raw=new float[S*S];var metres=new float[S*S];
    for(int cy=0;cy<Half;cy++)for(int cx=0;cx<Half;cx++)for(int q=0;q<4;q++)
    {
        int category=(cx*5+cy*3+cx*cy)%11,i=(cy*2+(q>>1))*S+cx*2+(q&1);
        if(category>=7){raw[i]=invalid[category-7];metres[i]=float.NaN;continue;}
        float d=(cx+cy)%7==3&&q==3?10f:linear[category];metres[i]=d;raw[i]=RawDepth(p,d);
    }
    TryParams(p,r,.5f,33f,33f,new int[4],out _,out float rangeRaw);
    float[][] Oracle(bool near,bool actors)
    {
        var snapshot=new float[S*S];
        for(int i=0;i<snapshot.Length;i++)
        {
            int x=i%S,y=i/S;float s=raw[i];
            if(near&&x>=21&&x<43&&y>=21&&y<43&&s>=0&&s<=1&&metres[i]<.5f)s=rangeRaw;
            if(actors&&Masked(x,y))s=far;
            snapshot[i]=s;
        }
        var level0=Reduce(snapshot,S,S,r);return new[]{snapshot,level0,Reduce(level0,Half,Half,r)};
    }
    Check(!Oracle(false,true)[1].SequenceEqual(Oracle(false,false)[1]),"oracle z="+r+" distinguishes masked from unmasked");
    Check(!Oracle(true,true)[1].SequenceEqual(Oracle(true,false)[1]),"oracle z="+r+" distinguishes masked from near-ignore only");
    var pattern=Upload(raw);
    for(int index=0;index<scenarioCount;index++)
    {
        int c=index;var oracle=Oracle(nearCase[c],ignoreCase[c]==1&&maskCase[c]==1);string label=names[c]+" z="+r;
        Common(r,p,52000+r*10+c,0);BindIgnore(r,p,nearCase[c]?.5f:0f,33f,33f);
        cb.SetComputeIntParam(shader,"IgnoreActors",ignoreCase[c]);
        Texture mask=maskCase[c]==1?patternMask:maskCase[c]==2?emptyMask:Texture2D.blackTexture;
        var info=Buffer(4,4);info.SetData(new uint[4]);var h0=Target(Half,Half);var h1=Target(Half/2,Half/2);
        int copy=shader.FindKernel("CopyDepth"),reduce=shader.FindKernel("ReduceDepth");
        cb.SetComputeTextureParam(shader,copy,"ActorMask",mask);
        cb.SetComputeIntParams(shader,"SourceSize",S,S);cb.SetComputeIntParams(shader,"DestinationSize",Half,Half);cb.SetComputeIntParam(shader,"RecordSource",1);
        cb.SetComputeTextureParam(shader,copy,"Source",pattern);cb.SetComputeTextureParam(shader,copy,"Destination",h0);cb.SetComputeBufferParam(shader,copy,"DepthInfo",info);cb.DispatchCompute(shader,copy,Half/8,Half/8,1);
        cb.SetComputeIntParams(shader,"SourceSize",Half,Half);cb.SetComputeIntParams(shader,"DestinationSize",Half/2,Half/2);cb.SetComputeIntParam(shader,"RecordSource",0);
        cb.SetComputeTextureParam(shader,reduce,"Source",h0);cb.SetComputeTextureParam(shader,reduce,"Destination",h1);cb.SetComputeBufferParam(shader,reduce,"DepthInfo",info);cb.DispatchCompute(shader,reduce,Half/16,Half/16,1);
        ReadFloats(h0,Half,Half,label+" CopyDepth level 0",oracle[1],false,far);
        ReadFloats(h1,Half/2,Half/2,label+" ReduceDepth level 1 inherits",oracle[2],false,far);
    }
}
// Hidden-only hold through the real CopyDepth/ReduceDepth/TestCompact chain: a 0.3 m occluder everywhere except a far hole (unmasked) at box B; the mask covers an interior block of box A's rect.
// Lanes: 0 A hidden, 1 A unhidden, 2 B hidden, 3 B unhidden, 4 A held-only (bit 0, not hidden). Unheld lanes read the masked block as far (visible, exact walk reached H0 = byte 96).
// A hidden lane reads it as near and stays occluded (state 1 reason 0 = byte 1) while the unmasked far hole still reveals box B (96). Configs: 0 hold on, 1 ActorChain off (plain far pyramid), 2 HeldMaskValid 0, 3 later staged slice (no mask bound, ActorChain 1 reads the earlier chain).
var holdNames=new[]{"hold on","actor chain off","held mask invalid","later slice without mask"};var holdChain=new[]{1,0,1,1};var holdValid=new[]{1,1,0,1};var holdQueryActors=new[]{1,1,1,0};
var holdExpected=new[]{new[]{1u,96u,96u,96u,96u},new[]{96u,96u,96u,96u,96u},new[]{96u,96u,96u,96u,96u},new[]{1u,96u,96u,96u,96u}};
var holdBoxes=Boxes(new[]{new Vector3(0,1.6f,12),new Vector3(0,1.6f,12),new Vector3(3,1.6f,12),new Vector3(3,1.6f,12),new Vector3(0,1.6f,12)},new Vector3(.5f,.5f,.5f));
var holdLanes=Buffer(1,4);holdLanes.SetData(new uint[]{(1u<<1)|(1u<<5)|(1u<<8)});
var holdMaskBytes=new byte[S*S];for(int y=28;y<=33;y++)for(int x=28;x<=33;x++)holdMaskBytes[y*S+x]=255;var holdMask=UploadMask(holdMaskBytes);
for(int rev=0;rev<2;rev++)for(int index=0;index<holdCount;index++)
{
    int r=rev,c=index,token=54000+rev*10+index;var p=Projection(rev);float far=rev==1?0f:1f;string label="hold "+holdNames[c]+" z="+r;
    var holdRaw=Enumerable.Repeat(RawDepth(p,.3f),S*S).ToArray();for(int y=30;y<=33;y++)for(int x=44;x<=47;x++)holdRaw[y*S+x]=far;
    var holdSource=Upload(holdRaw);
    Common(r,p,token,5);cb.SetComputeIntParam(shader,"LevelCount",2);BindIgnore(r,p,0f,33f,33f);
    cb.SetComputeIntParam(shader,"IgnoreActors",1);cb.SetComputeIntParam(shader,"ActorChain",holdChain[c]);
    var info=Buffer(4,4);info.SetData(new uint[4]);var h0=Target(Half,Half);var h1=Target(Half/2,Half/2);
    int copy=shader.FindKernel("CopyDepth"),reduce=shader.FindKernel("ReduceDepth"),query=shader.FindKernel("TestCompact");
    cb.SetComputeTextureParam(shader,copy,"ActorMask",holdMask);
    cb.SetComputeIntParams(shader,"SourceSize",S,S);cb.SetComputeIntParams(shader,"DestinationSize",Half,Half);cb.SetComputeIntParam(shader,"RecordSource",1);
    cb.SetComputeTextureParam(shader,copy,"Source",holdSource);cb.SetComputeTextureParam(shader,copy,"Destination",h0);cb.SetComputeBufferParam(shader,copy,"DepthInfo",info);cb.DispatchCompute(shader,copy,Half/8,Half/8,1);
    cb.SetComputeIntParams(shader,"SourceSize",Half,Half);cb.SetComputeIntParams(shader,"DestinationSize",Half/2,Half/2);cb.SetComputeIntParam(shader,"RecordSource",0);
    cb.SetComputeTextureParam(shader,reduce,"Source",h0);cb.SetComputeTextureParam(shader,reduce,"Destination",h1);cb.SetComputeBufferParam(shader,reduce,"DepthInfo",info);cb.DispatchCompute(shader,reduce,Half/16,Half/16,1);
    cb.SetComputeIntParam(shader,"IgnoreActors",holdQueryActors[c]);cb.SetComputeIntParam(shader,"HeldMaskValid",holdValid[c]);
    var compact=Buffer(6,4);compact.SetData(new uint[6]);
    cb.SetComputeTextureParam(shader,query,"ActorMask",holdMask);cb.SetComputeTextureParam(shader,query,"FullDepth",holdSource);cb.SetComputeBufferParam(shader,query,"Boxes",holdBoxes);cb.SetComputeBufferParam(shader,query,"BoxAxes",boxAxes);cb.SetComputeBufferParam(shader,query,"HeldMask",holdLanes);
    for(int i=0;i<13;i++)cb.SetComputeTextureParam(shader,query,"H"+i,i==0?h0:h1);
    cb.SetComputeBufferParam(shader,query,"DepthInfo",info);cb.SetComputeBufferParam(shader,query,"Compact",compact);cb.DispatchCompute(shader,query,1,1,1);
    var expectedBytes=holdExpected[c];
    ReadBuffer(compact,label+" compact",data=>
    {
        Check(data.Length==6,label+" compact ABI");if(data.Length!=6)return;
        Check(data[0]==S&&data[1]==S&&data[2]==0&&data[3]==(uint)token,label+" compact metadata");
        for(int lane=0;lane<5;lane++)
        {
            uint observed=lane<4?(data[4]>>(lane*8))&255u:data[5]&255u;
            Check(observed==expectedBytes[lane],label+" lane "+lane+" byte expected "+expectedBytes[lane]+" observed "+observed);
        }
    });
}
// FullDepth reads: a tiny-hole box 12 m ahead over an all-far level 0 (so only the full-resolution pixels decide) behind a full-screen 0.3 m occluder. A mask covering every pixel with
// IgnoreActors=1 turns the occluder far through LoadFullDepth: the pixels count as visible and exceed the 1 pixel budget (state 0, reason 29 tiny-hole visible = byte 116). IgnoreActors=0 or an empty mask leave it occluding (state 1, reason 33 = byte 133).
// Hold scenarios (ActorChain=1): the live mask or a retained snapshot whose actor pixels are stored flagged (near + sign bit) keeps a hidden lane occluded (133) while the unhidden lane still reads them as far (116).
// Near-ignore scenarios bind the 0.5 m ignore over the same occluder (every pixel is both near-ignorable and masked): the actor mask wins, so a hidden lane still reads the actor pixels as near (133, not the 30 m range depth,
// which would read as visible 116), an unhidden lane reads them as far (116), and a flagged snapshot never reaches the near ignore (133).
var tinyNames=new[]{"full mask, actors on","full mask, actors off","empty mask, actors on","hold: live mask, hidden lane","hold: live mask, unhidden lane","hold: flagged snapshot, hidden lane","hold: flagged snapshot, unhidden lane","hold: live mask, hidden lane, near ignore","hold: live mask, unhidden lane, near ignore","hold: flagged snapshot, hidden lane, near ignore"};
var tinyIgnore=new[]{1,0,1,1,1,0,0,1,1,0};var tinyMask=new[]{1,1,2,1,1,2,2,1,1,2};var tinyExpected=new[]{116u,133u,133u,133u,116u,133u,116u,133u,116u,133u};
var tinyChain=new[]{0,0,0,1,1,1,1,1,1,1};var tinyHidden=new[]{false,false,false,true,false,true,false,true,false,true};var tinySnapshot=new[]{false,false,false,false,false,true,true,false,false,true};
var tinyNear=new[]{false,false,false,false,false,false,false,true,true,true};
for(int rev=0;rev<2;rev++)for(int index=0;index<tinyCount;index++)
{
    int r=rev,c=index,token=53000+rev*10+index;var p=Projection(rev);float far=rev==1?0f:1f;string label="tiny-hole FullDepth "+tinyNames[c]+" z="+r;
    Common(r,p,token,1);
    cb.SetComputeIntParam(shader,"DetailMode",2);cb.SetComputeVectorParam(shader,"DetailOutputSize",new Vector4(S,S,0,0));cb.SetComputeFloatParam(shader,"DetailMinDistance",5);cb.SetComputeFloatParam(shader,"DetailMaxDiameter",2);cb.SetComputeFloatParam(shader,"DetailMaxVisibleArea",1);
    cb.SetComputeFloatParam(shader,"DetailBoundsScale",1);cb.SetComputeFloatParam(shader,"DetailBoundsPadding",0);cb.SetComputeFloatParam(shader,"DetailStaticBoundsPadding",0);
    BindIgnore(r,p,tinyNear[c]?.5f:0f,33f,33f);cb.SetComputeIntParam(shader,"IgnoreActors",tinyIgnore[c]);cb.SetComputeIntParam(shader,"ActorChain",tinyChain[c]);cb.SetComputeIntParam(shader,"HeldMaskValid",tinyHidden[c]?1:0);
    // Flagged near depth = the near value with the sign bit set (-0 / -1): how a staged SnapshotDepth stores an actor pixel under ActorChain.
    float flaggedNear=BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(rev==1?1f:0f)|int.MinValue);
    var occluder=tinySnapshot[c]?Upload(Enumerable.Repeat(flaggedNear,S*S).ToArray()):Upload(Enumerable.Repeat(RawDepth(p,.3f),S*S).ToArray());
    var farLevel=Target(Half,Half);cb.SetRenderTarget(farLevel);cb.ClearRenderTarget(false,true,new Color(far,far,far,far));
    var info=Buffer(4,4);info.SetData(new uint[]{S,S,0,(uint)token});var compact=Buffer(5,4);compact.SetData(new uint[5]);int query=shader.FindKernel("TestCompact");
    cb.SetComputeTextureParam(shader,query,"ActorMask",tinyMask[c]==1?fullMask:emptyMask);
    cb.SetComputeTextureParam(shader,query,"FullDepth",occluder);cb.SetComputeBufferParam(shader,query,"Boxes",detailBoxes);cb.SetComputeBufferParam(shader,query,"BoxAxes",boxAxes);cb.SetComputeBufferParam(shader,query,"HeldMask",tinyHidden[c]?hiddenMask:heldMask);
    for(int i=0;i<13;i++)cb.SetComputeTextureParam(shader,query,"H"+i,farLevel);
    cb.SetComputeBufferParam(shader,query,"DepthInfo",info);cb.SetComputeBufferParam(shader,query,"Compact",compact);cb.DispatchCompute(shader,query,1,1,1);
    uint expected=tinyExpected[c];
    ReadBuffer(compact,label+" compact",data=>
    {
        Check(data.Length==5,label+" compact ABI");if(data.Length!=5)return;
        Check(data[0]==S&&data[1]==S&&data[2]==0&&data[3]==(uint)token,label+" compact metadata");
        Check((data[4]&255u)==expected,label+" byte expected "+expected+" observed "+(data[4]&255u));
    });
}
cb.SetComputeIntParam(shader,"ActorChain",0);cb.SetComputeIntParam(shader,"IgnoreActors",0);
Graphics.ExecuteCommandBuffer(cb);cb.Release();return "Submitted actor-mask GPU fixture: "+scenarioCount*2+" pyramid batches, "+holdCount*2+" hidden-hold pyramid/query batches and "+tinyCount*2+" tiny-hole FullDepth batches (both Z conventions); "+state["expectedCallbacks"]+" readbacks pending. Fence/status/cleanup required before another GPU fixture.";
