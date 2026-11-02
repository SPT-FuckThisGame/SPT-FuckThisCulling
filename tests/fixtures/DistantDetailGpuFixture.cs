// Explicit packaged-compute fixture, never attached to a live camera.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const string key="FuckThisCulling.DistantDetailGpuV5";
if(AppDomain.CurrentDomain.GetData(key)!=null)throw new Exception("Inspect prior distant-detail fixture before rerunning");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var bundle=AssetBundle.LoadFromFile("@@ASSETS@@/fuckthisculling");if(bundle==null)throw new Exception("Packaged bundle unavailable");
var shader=bundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");
if(shader==null){bundle.Unload(true);throw new Exception("Packaged compute unavailable");}
if(!shader.HasKernel("MarkChangedWords")){bundle.Unload(true);throw new Exception("Packaged word-mask kernel missing");}
const int size=64;const float scale=1.05f,padding=.75f;
var cases=new List<(string name,Vector3 center,Vector3 raw,bool direct,uint tag,int holes,bool sky,int special)>();
void Add(string name,Vector3 center,Vector3 raw,int holes=-1,bool sky=true,uint tag=0,bool direct=false,int special=0)=>cases.Add((name,center,raw,direct,tag,holes,sky,special));
var far=new Vector3(0,0,-120);var medium=new Vector3(8,8,.1f);
Add("tinyBothScales",far,new Vector3(1,1,.1f));
Add("tinyTaaOnly",far,new Vector3(1.5f,1.5f,.1f));
Add("aboveDiameter",far,new Vector3(3,3,.1f));
Add("distanceGuard",new Vector3(0,0,-80),Vector3.one*.05f);
Add("nearCrossing",new Vector3(0,0,-.1f),Vector3.one*.05f,direct:true);
Add("cameraContaining",Vector3.zero,Vector3.one,direct:true);
Add("behindCamera",new Vector3(0,0,1),Vector3.one*.05f,direct:true);
Add("invalidBounds",new Vector3(float.NaN,0,-120),Vector3.one);
Add("outside",new Vector3(1000,0,-120),Vector3.one);
Add("oneVisiblePixel",far,medium,holes:1,sky:false);
Add("twoVisiblePixels",far,medium,holes:2,sky:false);
Add("fourVisiblePixels",far,medium,holes:4,sky:false);
Add("fiveVisiblePixels",far,medium,holes:5,sky:false);
Add("treeHoleExcluded",far,medium,holes:1,sky:false,tag:1);
Add("paneHoleExcluded",far,medium,holes:1,sky:false,tag:2);
Add("workCap",new Vector3(0,0,-300),new Vector3(90,90,.1f),holes:1,sky:false); // 18x18 H0 cells exceeds the 256-cell cap.
Add("workCapWithin",new Vector3(0,0,-300),new Vector3(75,75,.1f),holes:1,sky:false); // Previous workCap geometry: 14x14 H0 cells now fits.
Add("nanDepth",far,medium,holes:0,sky:false,special:1);
Add("fullDepthWrongDimensions",far,medium,holes:1,sky:false,special:2);
Add("invalidRasterProjection",far,medium,holes:1,sky:false,special:3);
Add("screenClipped",new Vector3(68,0,-120),medium,holes:1,sky:false,special:4);
Add("ordinaryOcclusionFastPath",far,medium,holes:0,sky:false);
Add("jitteredRawRectangle",far,medium,holes:1,sky:false,special:5);
Add("unjitteredRawRectangle",far,medium,holes:1,sky:false,special:6);
Add("depthBiasPreserved",far,medium,holes:0,sky:false,special:7);
var boxType=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine").GetNestedType("Box",BindingFlags.NonPublic);
var resources=new List<ComputeBuffer>();var textures=new List<Texture>();var targets=new List<RenderTexture>();
var heldMask=new ComputeBuffer(1,4);heldMask.SetData(new uint[1]);resources.Add(heldMask);
var boxAxes=new ComputeBuffer(1,48);resources.Add(boxAxes);
var failures=new List<string>();int remaining=cases.Count*2*4*4; // Every batch full, plus compact for mode2.
var state=new Dictionary<string,object>{{"status","pending"},{"checks",0},{"errors",0},{"callbacks",0},{"expectedCallbacks",remaining}};
AppDomain.CurrentDomain.SetData(key,state);
void Check(bool okay,string message){state["checks"]=(int)state["checks"]+1;if(!okay){state["errors"]=(int)state["errors"]+1;failures.Add(message);}}
void Finish()
{
    state["callbacks"]=(int)state["callbacks"]+1;if(--remaining!=0)return;
    foreach(var resource in resources)resource.Release();foreach(var rt in targets){rt.Release();Object.DestroyImmediate(rt);}foreach(var texture in textures)Object.DestroyImmediate(texture);bundle.Unload(true);
    state["status"]=(int)state["errors"]==0?"PASS":"FAIL";
    System.IO.File.WriteAllText("@@OUT@@/distant-detail-gpu-fixture.txt","DISTANT_DETAIL_GPU_FIXTURE_"+state["status"]+" checks="+state["checks"]+" errors="+state["errors"]+" callbacks="+state["callbacks"]+"; "+cases.Count+" cases, both Z conventions, modes0/1/2, 1x/1.5x/2x/3x display scaling; full/compact results; resources retired. Synthetic fixture only, no client/performance acceptance.\n"+string.Join("\n",failures));
}
var cb=new UnityEngine.Rendering.CommandBuffer{name="HiZ distant-detail fixture"};int token=18000;
cb.SetComputeIntParam(shader,"HeldMaskValid",0);cb.SetComputeFloatParam(shader,"HeldGlimpseMaxArea",0f);
cb.SetComputeIntParam(shader,"OrientedBoxes",0);
cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",0);cb.SetComputeFloatParam(shader,"DecalMinimumDistanceMetres",50);
var projection=GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60,1,.1f,500),false);
for(int reverse=0;reverse<2;reverse++)foreach(var item in cases)
{
    int rev=reverse;var test=item;int sourceToken=++token;
    var p=projection;if((rev==1)!=SystemInfo.usesReversedZBuffer)p.SetRow(2,p.GetRow(3)-p.GetRow(2));
    var values=Enumerable.Repeat(test.sky?(rev==1?0f:1f):(rev==1?.6f:.4f),size*size).ToArray();
    if(test.special==7)
    {
        var c=p*new Vector4(test.center.x,test.center.y,test.center.z+test.raw.z,1);float nearest=c.z/c.w;
        values=Enumerable.Repeat(nearest+(rev==1?.000005f:-.000005f),size*size).ToArray();
    }
    var holePixels=new[]{new Vector2Int(31,31),new Vector2Int(32,31),new Vector2Int(31,32),new Vector2Int(32,32),new Vector2Int(30,31)};
    for(int h=0;h<Math.Max(0,test.holes);h++)
    {
        var pixel=test.special==4?new Vector2Int(63,31):test.special==5||test.special==6?new Vector2Int(28,31):holePixels[h];
        values[pixel.y*size+pixel.x]=rev==1?0:1;
    }
    if(test.special==1)values[31*size+31]=float.NaN;
    var source=new Texture2D(size,size,TextureFormat.RFloat,false,true);source.SetPixelData(values,0);source.Apply(false,false);textures.Add(source);
    Texture fullDepth=source;
    if(test.special==2){var wrong=new Texture2D(32,32,TextureFormat.RFloat,false,true);wrong.SetPixelData(new float[32*32],0);wrong.Apply(false,false);textures.Add(wrong);fullDepth=wrong;}
    var info=new ComputeBuffer(4,4);resources.Add(info);info.SetData(new uint[]{size,size,0,(uint)sourceToken});
    var pyramid=new List<RenderTexture>();int sw=size,sh=size;
    cb.SetComputeIntParam(shader,"Reversed",rev);cb.SetComputeIntParam(shader,"SourceToken",sourceToken);
    do
    {
        int w=(sw+1)/2,h=(sh+1)/2;var rt=new RenderTexture(w,h,0,RenderTextureFormat.RFloat,RenderTextureReadWrite.Linear){enableRandomWrite=true};rt.Create();targets.Add(rt);
        int k=shader.FindKernel(pyramid.Count==0?"CopyDepth":"ReduceDepth");
        cb.SetComputeIntParams(shader,"SourceSize",sw,sh);cb.SetComputeIntParams(shader,"DestinationSize",w,h);cb.SetComputeIntParam(shader,"RecordSource",pyramid.Count==0?1:0);
        cb.SetComputeTextureParam(shader,k,"ActorMask",Texture2D.blackTexture);
        cb.SetComputeBufferParam(shader,k,"DepthInfo",info);cb.SetComputeTextureParam(shader,k,"Source",pyramid.Count==0?source:(Texture)pyramid[pyramid.Count-1]);cb.SetComputeTextureParam(shader,k,"Destination",rt);cb.DispatchCompute(shader,k,(w+7)/8,(h+7)/8,1);
        pyramid.Add(rt);sw=w;sh=h;
    }while(sw>1||sh>1);
    var box=Activator.CreateInstance(boxType);void Field(string name,object value)=>boxType.GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,value);
    Field("center",test.center);Field("extent",test.direct?test.raw:test.raw*scale+Vector3.one*padding);Field("tag",test.tag);Field("valid",1u);
    var input=new ComputeBuffer(1,32);var boxArray=Array.CreateInstance(boxType,1);boxArray.SetValue(box,0);input.SetData(boxArray);resources.Add(input);
    var raster=p;if(test.special==3)raster.m00=float.NaN;if(test.special==5)raster.m02=-2f/size;
    foreach(float displayScale in new[]{1f,1.5f,2f,3f})for(int mode=0;mode<=2;mode++)
    {
        float outputScale=displayScale;int detail=mode;string label=test.name+" z="+rev+" mode="+detail+" display="+outputScale;
        uint expected=0,reason=0;
        if(test.name=="nearCrossing"){expected=2;reason=3;}
        else if(test.name=="cameraContaining"){expected=2;reason=2;}
        else if(test.name=="behindCamera"){expected=3;reason=10;}
        else if(test.name=="invalidBounds"){expected=2;reason=4;}
        else if(test.name=="outside"){expected=3;reason=12;}
        else if(test.name=="ordinaryOcclusionFastPath")expected=1;
        else if(detail>0&&(test.name=="tinyBothScales"||test.name=="tinyTaaOnly")&&Math.Abs(p.m00)*test.raw.x*size*outputScale/(120-test.raw.z)<=2){expected=1;reason=32;}
        else if(detail==2)
        {
            if(test.special==1){expected=2;reason=6;}
            else if(test.special==3){expected=2;reason=4;}
            else if(test.special==5){expected=1;reason=33;}
            else if(test.holes>0&&test.special==0&&test.tag==0&&test.name!="workCap"&&test.holes<=(int)Math.Floor(4.0/(outputScale*outputScale))){expected=1;reason=33;}
        }
        uint want=expected,why=reason;
        // Legacy state 0 / reason 0 is a visible depth outcome: it now carries a diagnostic why-visible reason (23 coarse only, 24/25 exact refinement,
        // 29 detail-hole visible; 29 only in mode 2). Mode 2 cases whose detail-hole scan certainly runs (eligible distance, no tree/pane tag, valid
        // projection/depth/dimensions, span within caps) must report 29 as the last stage; every other visible case accepts the mode's allowed set.
        bool visibleCase=expected==0&&reason==0;
        bool detailHoleVisible=visibleCase&&detail==2&&test.tag==0&&(test.special==0||test.special==6||test.special==7)&&test.name!="workCap"&&test.name!="distanceGuard";
        bool ReasonMatches(uint s,uint r)=>!visibleCase?s==want&&r==why:s==0&&(detailHoleVisible?r==29u:r==23u||r==24u||r==25u||detail==2&&r==29u);
        var full=new ComputeBuffer(1,48);resources.Add(full);
        var compact=detail==2?new ComputeBuffer(5,4):null;if(compact!=null)resources.Add(compact);
        cb.SetComputeMatrixParam(shader,"VP",p);cb.SetComputeMatrixParam(shader,"RasterVP",raster);cb.SetComputeVectorParam(shader,"CameraPosition",Vector3.zero);
        cb.SetComputeFloatParam(shader,"NearPlane",.1f);cb.SetComputeFloatParam(shader,"DepthBias",.00001f);cb.SetComputeFloatParam(shader,"SmallCullDistance",0);
        cb.SetComputeIntParam(shader,"DetailMode",detail);cb.SetComputeVectorParam(shader,"DetailOutputSize",new Vector4(size*outputScale,size*outputScale,0,0));cb.SetComputeFloatParam(shader,"DetailMinDistance",100);cb.SetComputeFloatParam(shader,"DetailMaxDiameter",2);
        cb.SetComputeFloatParam(shader,"DetailMaxVisibleArea",test.special==5||test.special==6?0:4);cb.SetComputeFloatParam(shader,"DetailBoundsScale",scale);cb.SetComputeFloatParam(shader,"DetailBoundsPadding",padding);
        cb.SetComputeIntParams(shader,"FullSize",size,size);cb.SetComputeIntParam(shader,"BoxCount",1);cb.SetComputeIntParam(shader,"LevelCount",pyramid.Count);cb.SetComputeIntParam(shader,"TopOrigin",0);
        foreach(string kernel in detail==2?new[]{"TestBounds","TestCompact"}:new[]{"TestBounds"})
        {
            int k=shader.FindKernel(kernel);cb.SetComputeBufferParam(shader,k,"Boxes",input);cb.SetComputeBufferParam(shader,k,"BoxAxes",boxAxes);cb.SetComputeTextureParam(shader,k,"FullDepth",fullDepth);
            cb.SetComputeTextureParam(shader,k,"ActorMask",Texture2D.blackTexture);
            cb.SetComputeBufferParam(shader,k,"HeldMask",heldMask);
            for(int i=0;i<13;i++)cb.SetComputeTextureParam(shader,k,"H"+i,pyramid[Math.Min(i,pyramid.Count-1)]);
            if(kernel=="TestBounds")cb.SetComputeBufferParam(shader,k,"Results",full);
            else{cb.SetComputeBufferParam(shader,k,"DepthInfo",info);cb.SetComputeBufferParam(shader,k,"Compact",compact);}
            cb.DispatchCompute(shader,k,1,1,1);
        }
        cb.RequestAsyncReadback(full,request=>
        {
            try
            {
                Check(!request.hasError,label+" full readback");if(request.hasError)return;var data=request.GetData<uint>();
                Check(data.Length==12,label+" full ABI"); if((data[0]!=want||!ReasonMatches(data[0],data[3]))&&failures.Count<20){float V(int n)=>BitConverter.Int32BitsToSingle((int)data[n]);failures.Add(label+" DEBUG rect="+V(4)+","+V(5)+","+V(6)+","+V(7)+" near="+V(8)+" far="+V(9)+" possible="+V(10)+" cells="+V(11));}Check(data[0]==want,label+" state expected "+want+" got "+data[0]);Check(ReasonMatches(data[0],data[3]),label+" reason expected "+(visibleCase?(detailHoleVisible?"29":"23|24|25"+(detail==2?"|29":"")):why.ToString())+" got "+data[3]);
                if(why==32)Check(data[2]==0,label+" whole detail skips hierarchy reads");
                if(why==33)
                {
                    float possible=BitConverter.Int32BitsToSingle((int)data[10]),cells=BitConverter.Int32BitsToSingle((int)data[11]);
                    Check(cells>0&&cells<=256,label+" bounded refinement cells");
                    float width=(float)Math.Floor(BitConverter.Int32BitsToSingle((int)data[6])/2)-(float)Math.Floor(BitConverter.Int32BitsToSingle((int)data[4])/2)+1;
                    float height=(float)Math.Floor(BitConverter.Int32BitsToSingle((int)data[7])/2)-(float)Math.Floor(BitConverter.Int32BitsToSingle((int)data[5])/2)+1;
                    Check(width<=32&&height<=32&&width*height<=256,label+" bounded refinement span");
                    Check(possible<=Math.Floor((test.special==5?0:4.0)/(outputScale*outputScale)),label+" display-area budget");
                }
            }
            catch(Exception error){Check(false,label+" exception "+error);}finally{Finish();}
        });
        if(compact!=null)cb.RequestAsyncReadback(compact,request=>
        {
            try
            {
                Check(!request.hasError,label+" compact readback");if(request.hasError)return;var data=request.GetData<uint>();
                Check(data.Length==5&&data[0]==size&&data[1]==size&&data[2]==0&&data[3]==(uint)sourceToken,label+" compact metadata");
                Check((data[4]&3u)==want&&ReasonMatches(data[4]&3u,data[4]>>2),label+" compact state/reason");
            }
            catch(Exception error){Check(false,label+" compact exception "+error);}finally{Finish();}
        });
    }
}
Graphics.ExecuteCommandBuffer(cb);cb.Release();return "Submitted distant-detail GPU fixture: "+cases.Count+" cases, both Z conventions, all modes and output scales; "+state["expectedCallbacks"]+" callbacks pending. No camera or game settings changed.";
