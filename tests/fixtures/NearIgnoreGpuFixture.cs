// Standalone packaged-compute fixture. All GPU work shares one ordered command buffer.
EditorApplication.isPaused=true;
const string key="FuckThisCulling.NearIgnoreGpuV1";
if(AppDomain.CurrentDomain.GetData(key)!=null)throw new Exception("Inspect prior near-ignore fixture before rerunning");
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var bundle=AssetBundle.LoadFromFile("@@ASSETS@@/fuckthisculling");if(bundle==null)throw new Exception("Packaged bundle unavailable");
var shader=bundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");
if(shader==null){bundle.Unload(true);throw new Exception("Packaged compute unavailable");}
// Standalone (no kit): the moved type when present, else the pre-WP3.1 VisibilityEngine members.
Type PartType(string name)=>assembly.GetType("FuckThisCulling.Engine."+name)??assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
var nearIgnoreType=PartType("NearOccluderIgnore");
var boxType=assembly.GetType("FuckThisCulling.Engine.QueryBoxes",true).GetNestedType("Box",BindingFlags.NonPublic);
var tryIgnore=nearIgnoreType.GetMethod("TryNearIgnore",BindingFlags.NonPublic|BindingFlags.Static);
var depthTerms=PartType("StableProjection").GetMethod("DepthProjectionTerms",BindingFlags.NonPublic|BindingFlags.Static);
if(tryIgnore==null||depthTerms==null||boxType==null){bundle.Unload(true);throw new Exception("Engine near-ignore surface unavailable");}
foreach(string kernel in new[]{"CopyDepth","ReduceDepth","TestCompact"})if(!shader.HasKernel(kernel)){bundle.Unload(true);throw new Exception("Missing kernel "+kernel);}
// Square 64x64 source (32x32 level 0), camera at (0,1.6,0) looking +Z, 60 degree FOV: a box 10 m ahead at the screen centre projects well inside the default 33% box (pixels 21..42); a box at ndc (0.7,0.7) lies fully outside it.
const int S=64,Half=32;
// The fixture's range cap (a test parameter, independent of the shipped IgnoreRangeMetres default): near-ignored samples read as the raw depth of this view depth.
const float DefaultRange=30f;
var eye=new Vector3(0,1.6f,0);
var baseProjection=GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60,1f,.1f,200),false);
var view=Matrix4x4.Scale(new Vector3(1,1,-1))*Matrix4x4.TRS(eye,Quaternion.identity,Vector3.one).inverse;
var buffers=new List<ComputeBuffer>();var targets=new List<RenderTexture>();var uploads=new List<Texture>();var failures=new List<string>();var finalChecks=new List<Action>();
int remaining=0;
var state=new Dictionary<string,object>{{"status","pending"},{"checks",0},{"expectedChecks",234},{"errors",0},{"callbacks",0},{"expectedCallbacks",38},{"version",assembly.GetName().Version.ToString()}};
AppDomain.CurrentDomain.SetData(key,state);
var cb=new UnityEngine.Rendering.CommandBuffer{name="HiZ near-ignore fixture"};
void Check(bool okay,string label){state["checks"]=(int)state["checks"]+1;if(!okay){state["errors"]=(int)state["errors"]+1;failures.Add(label);}}
void Finish()
{
    state["callbacks"]=(int)state["callbacks"]+1;if(--remaining!=0)return;
    try{foreach(var check in finalChecks)try{check();}catch(Exception error){Check(false,"final comparison "+error);}}
    finally
    {
        foreach(var b in buffers)b.Release();foreach(var t in targets){t.Release();Object.DestroyImmediate(t);}foreach(var t in uploads)Object.DestroyImmediate(t);bundle.Unload(true);
        if((int)state["checks"]!=(int)state["expectedChecks"]||(int)state["callbacks"]!=(int)state["expectedCallbacks"]){state["errors"]=(int)state["errors"]+1;failures.Add("completion counts expected "+state["expectedChecks"]+" checks/"+state["expectedCallbacks"]+" callbacks observed "+state["checks"]+"/"+state["callbacks"]);}
        state["failures"]=string.Join("\n",failures);state["status"]=(int)state["errors"]==0?"PASS":"FAIL";
        System.IO.Directory.CreateDirectory("@@OUT@@");
        System.IO.File.WriteAllText("@@OUT@@/near-ignore-gpu-fixture.txt","NEAR_IGNORE_GPU_FIXTURE status="+state["status"]+" checks="+state["checks"]+" errors="+state["errors"]+" callbacks="+state["callbacks"]+"; packaged CopyDepth/ReduceDepth/TestCompact with production TryNearIgnore parameters (threshold, range cap, rect); disabled (depth/width/height 0, gate off) byte-identical to never-bound parameters, 0.3 m occluder ignored for a centre box but not a corner box, near-ignored pixels read as the range depth (a box nearer than the range is visible, a box farther is occluded, range 50 m reveals the 40 m box, range 5 m hides the 10 m box), 1.0 m occluder kept at D=0.5 and ignored at D=1.5, level-0/ReduceDepth pyramid oracle with invalid samples, FullDepth tiny-hole refinement through the same filter and range; both Z conventions; all resources retired. Synthetic only, no live visual or performance acceptance.\n"+state["failures"]);
    }
}
ComputeBuffer Buffer(int count,int stride){var b=new ComputeBuffer(count,stride);buffers.Add(b);return b;}
RenderTexture Target(int w,int h){var t=new RenderTexture(w,h,0,RenderTextureFormat.RFloat,RenderTextureReadWrite.Linear){enableRandomWrite=true};t.Create();targets.Add(t);return t;}
RenderTexture Upload(float[] values){var up=new Texture2D(S,S,TextureFormat.RFloat,false,true);up.SetPixelData(values,0);up.Apply(false,false);uploads.Add(up);var t=Target(S,S);cb.CopyTexture(up,t);return t;}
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
// Independent of the production depth terms: raw NDC depth of a point `metres` straight ahead.
float RawDepth(Matrix4x4 p,float metres){var c=p*new Vector4(0,0,-metres,1);return c.z/c.w;}
Vector4 Terms(Matrix4x4 p)=>(Vector4)depthTerms.Invoke(null,new object[]{p});
bool Try(Matrix4x4 p,bool reversed,float metres,float rangeMetres,float widthPercent,float heightPercent,int[] rect,out float raw,out float rangeRaw)
{
    var args=new object[]{Terms(p),reversed,metres,rangeMetres,widthPercent,heightPercent,S,S,rect,0f,0f};
    bool okay=(bool)tryIgnore.Invoke(null,args);raw=(float)args[9];rangeRaw=(float)args[10];return okay;
}
// Mirrors VisibilityEngine.BindNearIgnore: the production parameter computation, disabled values (0, empty rect) when it declines.
void BindIgnore(int rev,Matrix4x4 p,float metres,float rangeMetres,float widthPercent,float heightPercent,bool gateOff)
{
    var rect=new int[4];bool on=Try(p,rev==1,metres,rangeMetres,widthPercent,heightPercent,rect,out float raw,out float rangeRaw);
    if(!on){raw=0;rangeRaw=0;Array.Clear(rect,0,4);}
    cb.SetComputeIntParam(shader,"NearIgnoreEnabled",on&&!gateOff?1:0);cb.SetComputeFloatParam(shader,"NearIgnoreRawDepth",raw);cb.SetComputeFloatParam(shader,"NearIgnoreRangeRawDepth",rangeRaw);cb.SetComputeIntParams(shader,"NearIgnoreRect",rect);
}
void Common(int rev,Matrix4x4 p,int token,int boxCount)
{
    cb.SetComputeIntParam(shader,"Reversed",rev);cb.SetComputeIntParam(shader,"SourceToken",token);cb.SetComputeIntParam(shader,"TopOrigin",0);cb.SetComputeIntParam(shader,"DetailMode",0);
    cb.SetComputeMatrixParam(shader,"VP",p*view);cb.SetComputeMatrixParam(shader,"RasterVP",p*view);cb.SetComputeVectorParam(shader,"CameraPosition",eye);
    cb.SetComputeFloatParam(shader,"NearPlane",.1f);cb.SetComputeFloatParam(shader,"DepthBias",.00001f);cb.SetComputeFloatParam(shader,"SmallCullDistance",0);
    cb.SetComputeFloatParam(shader,"NearZoneDistance",0);cb.SetComputeMatrixParam(shader,"NearZoneVP",Matrix4x4.identity);cb.SetComputeVectorParam(shader,"NearZoneBand",Vector4.zero);
    cb.SetComputeIntParam(shader,"HeldMaskValid",0);cb.SetComputeFloatParam(shader,"HeldGlimpseMaxArea",0f);cb.SetComputeIntParam(shader,"OrientedBoxes",0);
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
var boxAxes=Buffer(2,48);
// Query boxes: centre box 10 m ahead, corner box 10 m ahead (outside the default 33% rect), far box 40 m ahead at the screen centre (inside it).
var queryBoxes=Boxes(new[]{new Vector3(0,1.6f,10),new Vector3(4.04f,5.64f,10),new Vector3(0,1.6f,40)},new Vector3(.5f,.5f,.5f));
var detailBoxes=Boxes(new[]{new Vector3(0,1.6f,12)},new Vector3(.5f,.5f,.5f));
// Parameter computation (synchronous, no GPU): the production rect/threshold, both Z conventions.
for(int rev=0;rev<2;rev++)
{
    var p=Projection(rev);string label="params z="+rev;var rect=new int[4];
    bool okay=Try(p,rev==1,.5f,DefaultRange,33f,33f,rect,out float raw,out float rangeRaw);
    Check(okay,label+" default enabled");Check(rect[0]==21&&rect[1]==21&&rect[2]==43&&rect[3]==43,label+" 33% rect "+string.Join(",",rect));
    Check(Mathf.Abs(raw-RawDepth(p,.5f))<1e-5f,label+" raw threshold "+raw+" vs "+RawDepth(p,.5f));
    Check(Mathf.Abs(rangeRaw-RawDepth(p,DefaultRange))<1e-5f,label+" raw range cap "+rangeRaw+" vs "+RawDepth(p,DefaultRange));
    Check(rev==1?rangeRaw<raw:rangeRaw>raw,label+" range cap is farther than the threshold ("+rangeRaw+" vs "+raw+")");
    Check(!Try(p,rev==1,0f,DefaultRange,33f,33f,rect,out raw,out rangeRaw),label+" depth 0 disabled");Check(!Try(p,rev==1,.5f,DefaultRange,0f,33f,rect,out raw,out rangeRaw),label+" width 0 disabled");
    Check(!Try(p,rev==1,.5f,DefaultRange,33f,0f,rect,out raw,out rangeRaw),label+" height 0 disabled");Check(!Try(p,rev==1,float.NaN,DefaultRange,33f,33f,rect,out raw,out rangeRaw),label+" NaN depth disabled");
    Check(!Try(p,rev==1,.5f,.5f,33f,33f,rect,out raw,out rangeRaw),label+" range equal to threshold disabled");Check(!Try(p,rev==1,.5f,float.NaN,33f,33f,rect,out raw,out rangeRaw),label+" NaN range disabled");
    Check(!Try(p,rev!=1,.5f,DefaultRange,33f,33f,rect,out raw,out rangeRaw),label+" contradicting Z convention disabled");
    okay=Try(p,rev==1,.5f,DefaultRange,100f,100f,rect,out raw,out rangeRaw);Check(okay,label+" 100% enabled");Check(rect[0]==0&&rect[1]==0&&rect[2]==S&&rect[3]==S,label+" 100% rect "+string.Join(",",rect));
}
// Query batches: a uniform full-screen occluder at 0.3 m or 1.0 m, pyramid built by the real CopyDepth, TestCompact over a centre box and a corner box 10 m ahead and a far box 40 m ahead.
// A near-ignored pixel reads as the range depth (30 m unless the case says otherwise): the 10 m centre box is then visible and the 40 m box occluded; range 50 m reveals the 40 m box, range 5 m occludes the 10 m box.
// The two never-bound baselines run first, before any NearIgnore* value reaches the shader; every other scenario binds through the production parameters.
var names=new[]{"base 0.3m","base 1.0m","depth 0","width 0","height 0","gate off live rect","0.3m D0.5 33x33","1.0m D0.5 33x33","1.0m D1.5 33x33","0.3m D0.5 100x100","0.3m D0.5 R50 33x33","0.3m D0.5 R5 33x33"};
var occluderIndex=new[]{0,1,0,0,0,0,0,1,1,0,0,0};
var bindMode=new[]{0,0,1,1,1,2,1,1,1,1,1,1}; // 0 never bound, 1 bound via TryNearIgnore, 2 bound with the shader gate off but a live rect/threshold.
var metresCase=new[]{0f,0f,0f,.5f,.5f,.5f,.5f,.5f,1.5f,.5f,.5f,.5f};
var rangeCase=new[]{DefaultRange,DefaultRange,DefaultRange,DefaultRange,DefaultRange,DefaultRange,DefaultRange,DefaultRange,DefaultRange,DefaultRange,50f,5f};
var widthCase=new[]{0f,0f,33f,0f,33f,33f,33f,33f,33f,100f,33f,33f};
var heightCase=new[]{0f,0f,33f,33f,0f,33f,33f,33f,33f,100f,33f,33f};
var expectCentre=new[]{1,1,1,1,1,1,0,1,0,0,0,1};
var expectCorner=new[]{1,1,1,1,1,1,1,1,1,0,1,1};
var expectFar=new[]{1,1,1,1,1,1,1,1,1,1,0,1};
var identicalTo=new[]{-1,-1,0,0,0,0,-1,1,-1,-1,-1,-1};
var occluders=new RenderTexture[2,2];var results=new uint[2,names.Length][];
for(int rev=0;rev<2;rev++)
{
    var p=Projection(rev);int r=rev;
    occluders[r,0]=Upload(Enumerable.Repeat(RawDepth(p,.3f),S*S).ToArray());occluders[r,1]=Upload(Enumerable.Repeat(RawDepth(p,1f),S*S).ToArray());
}
for(int index=0;index<names.Length;index++)for(int rev=0;rev<2;rev++)
{
    int c=index,r=rev,token=50000+rev*2+occluderIndex[index];var p=Projection(rev);string label=names[c]+" z="+r;
    var info=Buffer(4,4);info.SetData(new uint[4]);var compact=Buffer(5,4);compact.SetData(new uint[5]);var h0=Target(Half,Half);
    Common(r,p,token,3);
    if(bindMode[c]!=0)BindIgnore(r,p,metresCase[c],rangeCase[c],widthCase[c],heightCase[c],bindMode[c]==2);
    int copy=shader.FindKernel("CopyDepth"),query=shader.FindKernel("TestCompact");
    cb.SetComputeIntParams(shader,"SourceSize",S,S);cb.SetComputeIntParams(shader,"DestinationSize",Half,Half);cb.SetComputeIntParam(shader,"RecordSource",1);
    cb.SetComputeTextureParam(shader,copy,"ActorMask",Texture2D.blackTexture);
    cb.SetComputeTextureParam(shader,copy,"Source",occluders[r,occluderIndex[c]]);cb.SetComputeTextureParam(shader,copy,"Destination",h0);cb.SetComputeBufferParam(shader,copy,"DepthInfo",info);
    cb.DispatchCompute(shader,copy,Half/8,Half/8,1);
    cb.SetComputeTextureParam(shader,query,"FullDepth",occluders[r,occluderIndex[c]]);cb.SetComputeBufferParam(shader,query,"Boxes",queryBoxes);cb.SetComputeBufferParam(shader,query,"BoxAxes",boxAxes);cb.SetComputeBufferParam(shader,query,"HeldMask",heldMask);
    cb.SetComputeTextureParam(shader,query,"ActorMask",Texture2D.blackTexture);
    for(int i=0;i<13;i++)cb.SetComputeTextureParam(shader,query,"H"+i,h0);
    cb.SetComputeBufferParam(shader,query,"DepthInfo",info);cb.SetComputeBufferParam(shader,query,"Compact",compact);
    cb.DispatchCompute(shader,query,1,1,1);
    ReadBuffer(compact,label+" compact",data=>
    {
        Check(data.Length==5,label+" compact ABI");if(data.Length!=5)return;
        results[r,c]=data;
        Check(data[0]==S&&data[1]==S&&data[2]==0&&data[3]==(uint)token,label+" compact metadata");
        uint centre=data[4]&3u,corner=(data[4]>>8)&3u,farBox=(data[4]>>16)&3u;
        Check(centre==(uint)expectCentre[c],label+" centre box state expected "+expectCentre[c]+" observed "+centre);
        Check(corner==(uint)expectCorner[c],label+" corner box state expected "+expectCorner[c]+" observed "+corner);
        Check(farBox==(uint)expectFar[c],label+" far box state expected "+expectFar[c]+" observed "+farBox);
    });
}
for(int rev=0;rev<2;rev++)for(int index=0;index<names.Length;index++)
{
    int r=rev,c=index,other=identicalTo[index];if(other<0)continue;
    finalChecks.Add(()=>Check(results[r,c]!=null&&results[r,other]!=null&&results[r,c].SequenceEqual(results[r,other]),names[c]+" z="+r+" byte-identical to "+names[other]));
}
// Pyramid oracle: 2x2 uniform cells of mixed near/far depths, a few mixed cells and NaN/negative/over-one/infinite samples. Level 0 (CopyDepth)
// and ReduceDepth (which must NOT re-apply the box) are compared exactly against a CPU model of the contract (in-rect, valid, nearer than 0.5 m -> the raw depth of the range cap).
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
    // The production range raw depth (the value the shader reads for an ignored sample); `ignoredReads` is what an ignored sample becomes: it, or far for the pre-range-cap behaviour.
    Try(p,rev==1,.5f,DefaultRange,33f,33f,new int[4],out _,out float rangeRaw);
    float[][] Oracle(bool on,float ignoredReads)
    {
        var snapshot=new float[S*S];
        for(int i=0;i<snapshot.Length;i++)
        {
            int x=i%S,y=i/S;float s=raw[i];
            snapshot[i]=on&&x>=21&&x<43&&y>=21&&y<43&&s>=0&&s<=1&&metres[i]<.5f?ignoredReads:s;
        }
        var level0=Reduce(snapshot,S,S,r);return new[]{snapshot,level0,Reduce(level0,Half,Half,r)};
    }
    var enabledOracle=Oracle(true,rangeRaw);var disabledOracle=Oracle(false,rangeRaw);var farOracle=Oracle(true,far);
    Check(!enabledOracle[1].SequenceEqual(disabledOracle[1]),"pyramid z="+r+" oracle distinguishes enabled from disabled");
    Check(!enabledOracle[1].SequenceEqual(farOracle[1]),"pyramid z="+r+" oracle distinguishes the range depth from far");
    var pattern=Upload(raw);
    foreach(bool on in new[]{true,false})
    {
        var oracle=on?enabledOracle:disabledOracle;string label="pyramid "+(on?"enabled":"disabled")+" z="+r;
        Common(r,p,52000+r*2+(on?1:0),0);BindIgnore(r,p,on?.5f:0f,DefaultRange,33f,33f,false);
        var info=Buffer(4,4);info.SetData(new uint[4]);var h0=Target(Half,Half);var h1=Target(Half/2,Half/2);
        int copy=shader.FindKernel("CopyDepth"),reduce=shader.FindKernel("ReduceDepth");
        cb.SetComputeIntParams(shader,"SourceSize",S,S);cb.SetComputeIntParams(shader,"DestinationSize",Half,Half);cb.SetComputeIntParam(shader,"RecordSource",1);
        cb.SetComputeTextureParam(shader,copy,"ActorMask",Texture2D.blackTexture);
        cb.SetComputeTextureParam(shader,copy,"Source",pattern);cb.SetComputeTextureParam(shader,copy,"Destination",h0);cb.SetComputeBufferParam(shader,copy,"DepthInfo",info);cb.DispatchCompute(shader,copy,Half/8,Half/8,1);
        cb.SetComputeIntParams(shader,"SourceSize",Half,Half);cb.SetComputeIntParams(shader,"DestinationSize",Half/2,Half/2);cb.SetComputeIntParam(shader,"RecordSource",0);
        cb.SetComputeTextureParam(shader,reduce,"Source",h0);cb.SetComputeTextureParam(shader,reduce,"Destination",h1);cb.SetComputeBufferParam(shader,reduce,"DepthInfo",info);cb.DispatchCompute(shader,reduce,Half/16,Half/16,1);
        ReadFloats(h0,Half,Half,label+" CopyDepth level 0",oracle[1],false,far);
        ReadFloats(h1,Half/2,Half/2,label+" ReduceDepth level 1 inherits",oracle[2],false,far);
    }
}
// FullDepth reads: a tiny-hole box 12 m ahead over an all-far level 0 (so only the full-resolution pixels decide) behind a full-screen 0.3 m occluder. With the ignore on and the 30 m range, the
// occluder pixels read 30 m through LoadFullDepth, lie behind the box, count as visible and exceed the 1 pixel budget (state 0, reason 29 tiny-hole visible = byte 116); with it off they occlude
// (state 1, reason 33 = byte 133); with the ignore on and a 5 m range they read nearer than the box again and occlude (133).
var tinyNames=new[]{"enabled","disabled","enabled R5"};var tinyOn=new[]{true,false,true};var tinyRange=new[]{DefaultRange,DefaultRange,5f};var tinyExpected=new[]{116u,133u,133u};
for(int rev=0;rev<2;rev++)for(int variant=0;variant<tinyNames.Length;variant++)
{
    int r=rev,v=variant,token=53000+rev*3+variant;var p=Projection(rev);float far=rev==1?0f:1f;string label="tiny-hole FullDepth "+tinyNames[v]+" z="+r;
    Common(r,p,token,1);
    cb.SetComputeIntParam(shader,"DetailMode",2);cb.SetComputeVectorParam(shader,"DetailOutputSize",new Vector4(S,S,0,0));cb.SetComputeFloatParam(shader,"DetailMinDistance",5);cb.SetComputeFloatParam(shader,"DetailMaxDiameter",2);cb.SetComputeFloatParam(shader,"DetailMaxVisibleArea",1);
    cb.SetComputeFloatParam(shader,"DetailBoundsScale",1);cb.SetComputeFloatParam(shader,"DetailBoundsPadding",0);cb.SetComputeFloatParam(shader,"DetailStaticBoundsPadding",0);
    BindIgnore(r,p,tinyOn[v]?.5f:0f,tinyRange[v],33f,33f,false);
    var farLevel=Target(Half,Half);cb.SetRenderTarget(farLevel);cb.ClearRenderTarget(false,true,new Color(far,far,far,far));
    var info=Buffer(4,4);info.SetData(new uint[]{S,S,0,(uint)token});var compact=Buffer(5,4);compact.SetData(new uint[5]);int query=shader.FindKernel("TestCompact");
    cb.SetComputeTextureParam(shader,query,"FullDepth",occluders[r,0]);cb.SetComputeBufferParam(shader,query,"Boxes",detailBoxes);cb.SetComputeBufferParam(shader,query,"BoxAxes",boxAxes);cb.SetComputeBufferParam(shader,query,"HeldMask",heldMask);
    cb.SetComputeTextureParam(shader,query,"ActorMask",Texture2D.blackTexture);
    for(int i=0;i<13;i++)cb.SetComputeTextureParam(shader,query,"H"+i,farLevel);
    cb.SetComputeBufferParam(shader,query,"DepthInfo",info);cb.SetComputeBufferParam(shader,query,"Compact",compact);cb.DispatchCompute(shader,query,1,1,1);
    uint expected=tinyExpected[v];
    ReadBuffer(compact,label+" compact",data=>
    {
        Check(data.Length==5,label+" compact ABI");if(data.Length!=5)return;
        Check(data[0]==S&&data[1]==S&&data[2]==0&&data[3]==(uint)token,label+" compact metadata");
        Check((data[4]&255u)==expected,label+" byte expected "+expected+" observed "+(data[4]&255u));
    });
}
Graphics.ExecuteCommandBuffer(cb);cb.Release();return "Submitted near-ignore GPU fixture: parameter checks, "+names.Length*2+" query batches, 4 pyramid oracle batches, "+tinyNames.Length*2+" tiny-hole FullDepth batches (both Z conventions); "+state["expectedCallbacks"]+" readbacks pending. Fence/status/cleanup required before another GPU fixture.";
