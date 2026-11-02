// Standalone packaged-compute fixture. All GPU work shares one ordered command buffer.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const string key="FuckThisCulling.ExactRefinementGpuV1";
if(AppDomain.CurrentDomain.GetData(key)!=null)throw new Exception("Inspect prior exact-refinement fixture before rerunning");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var bundle=AssetBundle.LoadFromFile("@@ASSETS@@/fuckthisculling");if(bundle==null)throw new Exception("Packaged bundle unavailable");
var shader=bundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");
if(shader==null){bundle.Unload(true);throw new Exception("Packaged compute unavailable");}
const int size=128;
var boxType=assembly.GetType("FuckThisCulling.VisibilityEngine").GetNestedType("Box",BindingFlags.NonPublic);
var buffers=new List<ComputeBuffer>();var textures=new List<Texture2D>();var targets=new List<RenderTexture>();var failures=new List<string>();
int remaining=58; // Five exact cases x two Z conventions x full/compact/legacy, four optic merges, twelve policy/detail cases x two Z conventions.
var state=new Dictionary<string,object>{{"status","pending"},{"checks",0},{"expectedChecks",256},{"errors",0},{"callbacks",0},{"expectedCallbacks",remaining},{"version",assembly.GetName().Version.ToString()}};
AppDomain.CurrentDomain.SetData(key,state);
void Check(bool okay,string label){state["checks"]=(int)state["checks"]+1;if(!okay){state["errors"]=(int)state["errors"]+1;failures.Add(label);}}
void Finish()
{
    state["callbacks"]=(int)state["callbacks"]+1;if(--remaining!=0)return;
    foreach(var b in buffers)b.Release();foreach(var rt in targets){rt.Release();Object.DestroyImmediate(rt);}foreach(var texture in textures)Object.DestroyImmediate(texture);bundle.Unload(true);
    if((int)state["checks"]!=(int)state["expectedChecks"]||(int)state["callbacks"]!=(int)state["expectedCallbacks"]){state["errors"]=(int)state["errors"]+1;failures.Add("completion counts expected "+state["expectedChecks"]+" checks/"+state["expectedCallbacks"]+" callbacks observed "+state["checks"]+"/"+state["callbacks"]);}
    state["failures"]=string.Join("\n",failures);state["status"]=(int)state["errors"]==0?"PASS":"FAIL";
    System.IO.Directory.CreateDirectory("@@OUT@@");
    System.IO.File.WriteAllText("@@OUT@@/exact-refinement-gpu-fixture.txt","EXACT_REFINEMENT_GPU_FIXTURE status="+state["status"]+" checks="+state["checks"]+" errors="+state["errors"]+" callbacks="+state["callbacks"]+"; packaged TestBounds/TestCompact, legacy coarse control, CopyDepth/ReduceDepth and MergeOptic; exact refinement, held-glimpse budget and policy gates, larger detail-hole span, held tiny-detail hysteresis band and optic ring hold/reveal/FPS-outside preservation; both Z conventions; all resources retired. Synthetic only, no live visual or performance acceptance.\n"+state["failures"]);
}
ComputeBuffer Buffer(int count,int stride){var b=new ComputeBuffer(count,stride);buffers.Add(b);return b;}
ComputeBuffer Boxes(int count,Vector3 center,Vector3 extent)
{
    var array=Array.CreateInstance(boxType,count);
    for(int i=0;i<count;i++)
    {
        var box=Activator.CreateInstance(boxType);
        boxType.GetField("center",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,center);
        boxType.GetField("extent",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,extent);
        boxType.GetField("valid",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,1u);
        boxType.GetField("tag",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,0u);array.SetValue(box,i);
    }
    var result=Buffer(count,32);result.SetData(array);return result;
}
var cb=new UnityEngine.Rendering.CommandBuffer{name="HiZ exact-refinement and optic-ring fixture"};
var input=Boxes(1,new Vector3(-.125f,-.125f,.7f),new Vector3(.125f,.125f,.01f));
var wideInput=Boxes(1,new Vector3(0,0,.7f),new Vector3(.3f,.3f,.01f)); // NDC [-.3,.3] projects to [44.8,83.2], guarded rect [42,85]: 22 H0 cells per axis, finest <=16-cell level is 1.
var opticInput=Boxes(2,new Vector3(.4f,0,.7f),new Vector3(.02f,.02f,.01f));
var boxAxes=Buffer(opticInput.count,48); // Covers the largest (two-box optic) dispatch; all other cohorts contain one box.
var clearHeld=Buffer(1,4);clearHeld.SetData(new uint[]{0});var setHeld=Buffer(1,4);setHeld.SetData(new uint[]{1});
void Bind(int k,ComputeBuffer boxes,ComputeBuffer info,ComputeBuffer compact,Texture source,List<RenderTexture> pyramid)
{
    cb.SetComputeBufferParam(shader,k,"Boxes",boxes);cb.SetComputeTextureParam(shader,k,"FullDepth",source);
    cb.SetComputeTextureParam(shader,k,"ActorMask",Texture2D.blackTexture);
    cb.SetComputeBufferParam(shader,k,"BoxAxes",boxAxes);cb.SetComputeIntParam(shader,"OrientedBoxes",0);
    cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",0);cb.SetComputeFloatParam(shader,"DecalMinimumDistanceMetres",50);
    cb.SetComputeBufferParam(shader,k,"HeldMask",clearHeld);cb.SetComputeIntParam(shader,"HeldMaskValid",0);cb.SetComputeFloatParam(shader,"HeldGlimpseMaxArea",0);
    for(int i=0;i<13;i++)cb.SetComputeTextureParam(shader,k,"H"+i,pyramid[Math.Min(i,pyramid.Count-1)]);
    if(info!=null)cb.SetComputeBufferParam(shader,k,"DepthInfo",info);if(compact!=null)cb.SetComputeBufferParam(shader,k,"Compact",compact);
}
for(int reverse=0;reverse<2;reverse++)for(int scenario=0;scenario<5;scenario++)
{
    int rev=reverse,test=scenario,token=36000+rev*5+test;
    string name=new[]{"coarseSkyFineOccluded","fineCellFarDepth","coarseOccludedFastPath","wideSilhouetteFineOccluded","wideSingleVisiblePixel"}[test],label=name+" z="+rev;
    float near=rev==1?.8f:.2f,far=rev==1?0f:1f;
    var values=Enumerable.Repeat(test==2?near:far,size*size).ToArray();
    // Identity XY projects the bound to [48,64]; its guarded rect is [46,65].
    // Cover exactly its H0 cells, leaving sky inside the boundary coarse H2 blocks.
    // The wide cases (3,4) cover exactly their guarded rect [42,85]; the old single-level test stopped at level 1 (12 cells per axis),
    // whose boundary cells hold sky, so it kept both visible (reason 25); the walk proves case 3 occluded through level 0.
    int lo=test>=3?42:46,hi=test>=3?85:65;
    for(int y=lo;y<=hi;y++)for(int x=lo;x<=hi;x++)values[y*size+x]=near;
    if(test==1)values[54*size+54]=far;
    if(test==4)values[63*size+63]=far; // one far pixel makes H0 cell (31,31) nonoccluding: the walk must find it
    var scenarioInput=test>=3?wideInput:input;
    var source=new Texture2D(size,size,TextureFormat.RFloat,false,true);source.SetPixelData(values,0);source.Apply(false,false);textures.Add(source);
    var info=Buffer(4,4);info.SetData(new uint[]{size,size,0,(uint)token});
    var pyramid=new List<RenderTexture>();int sw=size,sh=size;
    cb.SetComputeIntParam(shader,"Reversed",rev);cb.SetComputeIntParam(shader,"SourceToken",token);
    do
    {
        int w=(sw+1)/2,h=(sh+1)/2;var rt=new RenderTexture(w,h,0,RenderTextureFormat.RFloat,RenderTextureReadWrite.Linear){enableRandomWrite=true};rt.Create();targets.Add(rt);
        int k=shader.FindKernel(pyramid.Count==0?"CopyDepth":"ReduceDepth");
        cb.SetComputeIntParams(shader,"SourceSize",sw,sh);cb.SetComputeIntParams(shader,"DestinationSize",w,h);cb.SetComputeIntParam(shader,"RecordSource",pyramid.Count==0?1:0);
        cb.SetComputeTextureParam(shader,k,"ActorMask",Texture2D.blackTexture);
        cb.SetComputeBufferParam(shader,k,"DepthInfo",info);cb.SetComputeTextureParam(shader,k,"Source",pyramid.Count==0?source:(Texture)pyramid[pyramid.Count-1]);cb.SetComputeTextureParam(shader,k,"Destination",rt);cb.DispatchCompute(shader,k,(w+7)/8,(h+7)/8,1);
        pyramid.Add(rt);sw=w;sh=h;
    }while(sw>1||sh>1);
    // A synthetic orthographic clip transform keeps pixel boundaries exact in both Z conventions.
    var p=Matrix4x4.identity;if(rev==1){p.m22=-1;p.m23=1;}
    cb.SetComputeMatrixParam(shader,"VP",p);cb.SetComputeMatrixParam(shader,"RasterVP",p);cb.SetComputeVectorParam(shader,"CameraPosition",new Vector3(0,0,-10));
    cb.SetComputeFloatParam(shader,"NearPlane",.1f);cb.SetComputeFloatParam(shader,"DepthBias",.00001f);cb.SetComputeFloatParam(shader,"SmallCullDistance",0);cb.SetComputeIntParam(shader,"DetailMode",0);
    cb.SetComputeIntParams(shader,"FullSize",size,size);cb.SetComputeIntParam(shader,"BoxCount",1);cb.SetComputeIntParam(shader,"LevelCount",pyramid.Count);cb.SetComputeIntParam(shader,"TopOrigin",0);
    var full=Buffer(1,48);var compact=Buffer(5,4);var legacy=Buffer(5,4);
    int fullKernel=shader.FindKernel("TestBounds");Bind(fullKernel,scenarioInput,null,null,source,pyramid);cb.SetComputeBufferParam(shader,fullKernel,"Results",full);cb.DispatchCompute(shader,fullKernel,1,1,1);
    int compactKernel=shader.FindKernel("TestCompact");Bind(compactKernel,scenarioInput,info,compact,source,pyramid);cb.DispatchCompute(shader,compactKernel,1,1,1);
    int legacyKernel=shader.FindKernel("TestCompactLegacy");Bind(legacyKernel,scenarioInput,info,legacy,source,pyramid);cb.DispatchCompute(shader,legacyKernel,1,1,1);
    // State 0 carries a why-visible reason: 24 = the exact walk reached a nonoccluding H0 cell (finest level). Reason 25 (walk budget exhausted) needs >1024 reads and is not reachable at this size.
    bool visibleCase=test==1||test==4;uint expected=visibleCase?0u:1u,reason=test==0||test==3?36u:visibleCase?24u:0u;
    // Expected walk loads (hand-derived, plus the coarse test's 16 level-mip cells): case 0 16+72, case 1 16+36 (depth-first order stops at top cell (6,6)), case 2 16 (coarse proof),
    // case 3 16+200 (16 top + 20 level-2 + 80 level-1 + 84 level-0), case 4 16+92 (depth-first order stops inside top cell (3,3)). Walk start level: 2 for cases 0-2, 3 for the wide cases.
    uint expectedMip=test>=3?3u:2u,expectedCells=test==0?88u:test==1?52u:test==2?16u:test==3?216u:108u;
    float rect0=test>=3?42:46,rect1=test>=3?85:65;
    cb.RequestAsyncReadback(full,request=>
    {
        try
        {
            Check(!request.hasError,label+" full readback");if(request.hasError)return;var data=request.GetData<uint>();Check(data.Length==12,label+" full ABI");if(data.Length!=12)return;
            Check(data[0]==expected&&data[3]==reason,label+" full expected "+expected+"/"+reason+" observed "+data[0]+"/"+data[3]);
            Check(data[1]==expectedMip,label+" mip expected "+expectedMip+" observed "+data[1]);
            Check(data[2]==expectedCells,label+" cell reads expected "+expectedCells+" observed "+data[2]);
            float V(int n)=>BitConverter.Int32BitsToSingle((int)data[n]);Check(V(4)==rect0&&V(5)==rect0&&V(6)==rect1&&V(7)==rect1,label+" guarded rect observed "+V(4)+","+V(5)+","+V(6)+","+V(7));
        }
        catch(Exception error){Check(false,label+" full exception "+error);}finally{Finish();}
    });
    foreach(bool control in new[]{false,true})
    {
        bool coarseControl=control;var output=control?legacy:compact;
        cb.RequestAsyncReadback(output,request=>
        {
            try
            {
                string suffix=coarseControl?" legacy coarse":" compact";Check(!request.hasError,label+suffix+" readback");if(request.hasError)return;var data=request.GetData<uint>();Check(data.Length==5,label+suffix+" ABI");if(data.Length!=5)return;
                Check(data[0]==size&&data[1]==size&&data[2]==0&&data[3]==(uint)token,label+suffix+" metadata");
                uint lane=data[4]&255u,want=coarseControl?(test==2?1u:0u):expected,why=coarseControl?0u:reason;
                Check((lane&3u)==want&&(lane>>2)==why,label+suffix+" expected "+want+"/"+why+" observed "+(lane&3u)+"/"+(lane>>2));
            }
            catch(Exception error){Check(false,label+" compact exception "+error);}finally{Finish();}
        });
    }
    if(test!=2)continue;
    // Both boxes are inside the widened margin (|x|<1), but wholly outside the optic (x>.25).
    var opticVP=p;opticVP.m00=4;
    cb.SetComputeMatrixParam(shader,"VP",opticVP);cb.SetComputeMatrixParam(shader,"RasterVP",opticVP);cb.SetComputeMatrixParam(shader,"OpticMarginVP",p);cb.SetComputeIntParam(shader,"BoxCount",2);
    for(int hold=0;hold<2;hold++)
    {
        int enabled=hold;string mergeLabel="opticRing z="+rev+" hold="+enabled;
        uint fpsOccluded=1u|(36u<<2),fpsOutside=3u|(12u<<2);var merged=Buffer(5,4);merged.SetData(new uint[]{size,size,0,(uint)token,fpsOccluded|(fpsOutside<<8)});
        int k=shader.FindKernel("MergeOptic");Bind(k,opticInput,info,merged,source,pyramid);cb.SetComputeIntParam(shader,"OpticRingHold",enabled);cb.DispatchCompute(shader,k,1,1,1);
        cb.RequestAsyncReadback(merged,request=>
        {
            try
            {
                Check(!request.hasError,mergeLabel+" readback");if(request.hasError)return;var data=request.GetData<uint>();Check(data.Length==5,mergeLabel+" ABI");if(data.Length!=5)return;
                Check(data[0]==size&&data[1]==size&&data[2]==0&&data[3]==(uint)token,mergeLabel+" preserves FPS header");
                uint ring=data[4]&255u,outside=(data[4]>>8)&255u,want=enabled==1?3u:0u;
                Check((ring&3u)==want&&(ring>>2)==34u,mergeLabel+" FPS-occluded expected "+want+"/34 observed "+(ring&3u)+"/"+(ring>>2));
                Check(outside==fpsOutside,mergeLabel+" FPS-outside expected unchanged 3/12 observed "+(outside&3u)+"/"+(outside>>2));
            }
            catch(Exception error){Check(false,mergeLabel+" exception "+error);}finally{Finish();}
        });
    }
}
for(int reverse=0;reverse<2;reverse++)for(int scenario=0;scenario<12;scenario++)
{
    int rev=reverse,test=scenario,token=37000+rev*12+test;bool tinyBand=test>=8,largerDetail=test>=7;
    string label=new[]{"heldAtBudget","heldOverBudget","heldBitClear","heldMaskInvalid","heldBudgetZero","heldPolicyDisabled","heldTooNear","largerDetailSpan","tinyDetailHeldBand","tinyDetailHeldBitClear","tinyDetailHeldBudgetNotLarger","tinyDetailHeldBaseBudget"}[test]+" z="+rev;
    float near=rev==1?.8f:.2f,far=rev==1?0f:1f;
    var values=Enumerable.Repeat(near,size*size).ToArray();
    // At 2x display scaling, eight display pixels permit exactly two render pixels.
    // The original glimpse cases keep holes inside both rectangles with a zero
    // detail budget, so failed glimpse tests cannot accidentally hide a detail.
    values[54*size+54]=far;values[54*size+55]=far;if(test==1||(tinyBand&&test!=11))values[55*size+54]=far;
    if(tinyBand)
    {
        // Raw rect [44,71]^2 has 3 visible render pixels (2 for the base-budget
        // control). Base 8 display pixels => 2 render pixels; held 16 => 4.
        // The guarded rect [38,77]^2 adds an entirely visible background ring:
        // 40*40-28*28 = 816 pixels, for 819 total (818 for the control).
        // Thus padded glimpse cannot hold; only the unpadded detail test can.
        // The non-larger-budget case uses held 8 display pixels => 2 render.
        for(int y=38;y<=77;y++)for(int x=38;x<=77;x++)if(x<44||x>71||y<44||y>71)values[y*size+x]=far;
    }
    var source=new Texture2D(size,size,TextureFormat.RFloat,false,true);source.SetPixelData(values,0);source.Apply(false,false);textures.Add(source);
    var info=Buffer(4,4);info.SetData(new uint[]{size,size,0,(uint)token});
    var pyramid=new List<RenderTexture>();int sw=size,sh=size;
    cb.SetComputeIntParam(shader,"Reversed",rev);cb.SetComputeIntParam(shader,"SourceToken",token);
    do
    {
        int w=(sw+1)/2,h=(sh+1)/2;var rt=new RenderTexture(w,h,0,RenderTextureFormat.RFloat,RenderTextureReadWrite.Linear){enableRandomWrite=true};rt.Create();targets.Add(rt);
        int k=shader.FindKernel(pyramid.Count==0?"CopyDepth":"ReduceDepth");
        cb.SetComputeIntParams(shader,"SourceSize",sw,sh);cb.SetComputeIntParams(shader,"DestinationSize",w,h);cb.SetComputeIntParam(shader,"RecordSource",pyramid.Count==0?1:0);
        cb.SetComputeTextureParam(shader,k,"ActorMask",Texture2D.blackTexture);
        cb.SetComputeBufferParam(shader,k,"DepthInfo",info);cb.SetComputeTextureParam(shader,k,"Source",pyramid.Count==0?source:(Texture)pyramid[pyramid.Count-1]);cb.SetComputeTextureParam(shader,k,"Destination",rt);cb.DispatchCompute(shader,k,(w+7)/8,(h+7)/8,1);
        pyramid.Add(rt);sw=w;sh=h;
    }while(sw>1||sh>1);
    var p=Matrix4x4.identity;if(rev==1){p.m22=-1;p.m23=1;}
    // The larger padded box has a [38,77] guarded rect (20x20 H0 cells).
    // Reconstructing its raw bounds yields [44,71] (14x14 H0 = 196 cells):
    // beyond the old 64-cell cap, within the new 256-cell total cap.
    var boxes=largerDetail?Boxes(1,new Vector3(-.09375f,-.09375f,.7f),new Vector3(.28125f,.28125f,.08f)):input;
    cb.SetComputeMatrixParam(shader,"VP",p);cb.SetComputeMatrixParam(shader,"RasterVP",p);cb.SetComputeVectorParam(shader,"CameraPosition",test==6?new Vector3(0,0,-1):new Vector3(0,0,-120));
    cb.SetComputeFloatParam(shader,"NearPlane",.1f);cb.SetComputeFloatParam(shader,"DepthBias",.00001f);cb.SetComputeFloatParam(shader,"SmallCullDistance",0);
    cb.SetComputeIntParam(shader,"DetailMode",test==5?1:2);cb.SetComputeVectorParam(shader,"DetailOutputSize",new Vector4(size*2,size*2,0,0));cb.SetComputeFloatParam(shader,"DetailMinDistance",100);
    cb.SetComputeFloatParam(shader,"DetailMaxDiameter",0);cb.SetComputeFloatParam(shader,"DetailMaxVisibleArea",largerDetail?8:0);
    cb.SetComputeFloatParam(shader,"DetailBoundsScale",1);cb.SetComputeFloatParam(shader,"DetailBoundsPadding",largerDetail?.0625f:0);cb.SetComputeFloatParam(shader,"DetailStaticBoundsPadding",0);
    cb.SetComputeIntParams(shader,"FullSize",size,size);cb.SetComputeIntParam(shader,"BoxCount",1);cb.SetComputeIntParam(shader,"LevelCount",pyramid.Count);cb.SetComputeIntParam(shader,"TopOrigin",0);
    var compact=Buffer(5,4);int kernel=shader.FindKernel("TestCompact");Bind(kernel,boxes,info,compact,source,pyramid);
    cb.SetComputeBufferParam(shader,kernel,"HeldMask",test==2||test==7||test==9?clearHeld:setHeld);cb.SetComputeIntParam(shader,"HeldMaskValid",test==3?0:1);cb.SetComputeFloatParam(shader,"HeldGlimpseMaxArea",test==4||test==7?0:test==10?8:tinyBand?16:8);
    cb.DispatchCompute(shader,kernel,1,1,1);
    // State 0 outcomes: 24 exact finest only (detail holes not run: policy disabled / too near), 29 detail-hole visible pixels beyond the (held) budget (last stage wins over 26 held-glimpse visible).
    uint expected=test==0||test==7||test==8||test==11?1u:0u,reason=test==0||test==8?37u:test==7||test==11?33u:test==5||test==6?24u:29u;
    cb.RequestAsyncReadback(compact,request=>
    {
        try
        {
            Check(!request.hasError,label+" readback");if(request.hasError)return;var data=request.GetData<uint>();Check(data.Length==5,label+" ABI");if(data.Length!=5)return;
            Check(data[0]==size&&data[1]==size&&data[2]==0&&data[3]==(uint)token,label+" metadata");
            uint lane=data[4]&255u;Check((lane&3u)==expected&&(lane>>2)==reason,label+" expected "+expected+"/"+reason+" observed "+(lane&3u)+"/"+(lane>>2));
        }
        catch(Exception error){Check(false,label+" exception "+error);}finally{Finish();}
    });
}
Graphics.ExecuteCommandBuffer(cb);cb.Release();return "Submitted exact-refinement GPU fixture: exact/coarse controls, optic ring truth table, held-glimpse gates, larger detail-hole span and held tiny-detail band, both Z conventions; "+state["expectedCallbacks"]+" readbacks pending. Fence/status/cleanup required before another GPU fixture.";
