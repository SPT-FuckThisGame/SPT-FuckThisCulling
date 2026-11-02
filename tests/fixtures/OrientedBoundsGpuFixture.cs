// Standalone packaged-compute fixture; one ordered submission, then mandatory fence/status.
EditorApplication.isPaused=true;
const string key="FuckThisCulling.OrientedBoundsGpuV1";
if(AppDomain.CurrentDomain.GetData(key)!=null)throw new Exception("Inspect prior oriented-bounds GPU fixture before rerunning");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var bundle=AssetBundle.LoadFromFile("@@ASSETS@@/fuckthisculling");if(bundle==null)throw new Exception("Packaged bundle unavailable");
var shader=bundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");
if(shader==null){bundle.Unload(true);throw new Exception("Packaged compute unavailable");}
const int size=128,caseCount=10,expectedCallbacks=150,expectedChecks=594;
var engine=assembly.GetType("FuckThisCulling.VisibilityEngine");var boxType=engine.GetNestedType("Box",BindingFlags.NonPublic);
var axesType=engine.GetNestedType("BoxAxes",BindingFlags.NonPublic);
var buffers=new List<ComputeBuffer>();var textures=new List<Texture2D>();var targets=new List<RenderTexture>();var failures=new List<string>();
var samples=new Dictionary<string,uint[]>();var labels=new string[caseCount];var expectedRects=new Vector4[caseCount,2];var expectedDepths=new float[caseCount,2];
int remaining=expectedCallbacks;
var state=new Dictionary<string,object>{{"status","pending"},{"checks",0},{"expectedChecks",expectedChecks},{"errors",0},{"callbacks",0},{"expectedCallbacks",expectedCallbacks},{"version",assembly.GetName().Version.ToString()}};
AppDomain.CurrentDomain.SetData(key,state);
void Check(bool okay,string label){state["checks"]=(int)state["checks"]+1;if(!okay){state["errors"]=(int)state["errors"]+1;failures.Add(label);}}
string Id(int test,int phase,int lane)=>test+":"+phase+":"+lane;
float Value(uint value)=>BitConverter.Int32BitsToSingle((int)value);
void Finish()
{
    state["callbacks"]=(int)state["callbacks"]+1;if(--remaining!=0)return;
    try
    {
        for(int test=0;test<caseCount;test++)
        {
            int scenario=test%5;string label=labels[test];
            for(int phase=0;phase<3;phase++)
            {
                bool oriented=phase==1;uint want=scenario==4?2u:scenario==0&&!oriented?0u:1u;
                var full=samples[Id(test,phase,0)];uint reason=full[3];
                // Visible AABB (state 0) reports why: 23 coarse only, 24 exact walk reached a nonoccluding H0 cell, 25 exact walk budget exhausted.
                Check(full[0]==want&&(want==2?reason==3:want==0?reason==23||reason==24||reason==25:reason==0||reason==36),label+" phase="+phase+" full state/reason="+full[0]+"/"+reason);
                int projection=oriented&&scenario==0?1:0;var rect=expectedRects[test,projection];
                Check(Math.Abs(Value(full[8])-expectedDepths[test,projection])<.000002f,label+" phase="+phase+" independently projected nearest");
                Check(Value(full[4])==rect.x&&Value(full[5])==rect.y&&Value(full[6])==rect.z&&Value(full[7])==rect.w,label+" phase="+phase+" independently projected guarded rect");
                uint packed=(full[0]&3u)|((full[3]&63u)<<2);uint token=(uint)(41000+test);
                for(int lane=1;lane<5;lane++)
                {
                    var result=samples[Id(test,phase,lane)];uint expectedToken=lane==2?(uint)(42000+test):token;
                    Check(result[0]==size&&result[1]==size&&result[2]==0&&result[3]==expectedToken&&result[4]==packed,label+" phase="+phase+" lane="+lane+" header and full-result agreement");
                }
            }
            for(int lane=0;lane<5;lane++)Check(samples[Id(test,0,lane)].SequenceEqual(samples[Id(test,2,lane)]),label+" lane="+lane+" toggle-off byte-identical baseline");
            if(scenario>=1&&scenario<=3)
                for(int lane=0;lane<5;lane++)Check(samples[Id(test,0,lane)].SequenceEqual(samples[Id(test,1,lane)]),label+" lane="+lane+" aligned/fallback byte-identical baseline");
            if(scenario==0)
            {
                var baseline=samples[Id(test,0,0)];var oriented=samples[Id(test,1,0)];
                Check(Value(oriented[6])-Value(oriented[4])<Value(baseline[6])-Value(baseline[4]),label+" true wall footprint tighter than AABB");
                // The minimum world-Z corner is shared mathematically; different
                // corner addition order may round its projected depth differently.
                Check(test<5?Value(oriented[8])>=Value(baseline[8])-.000002f:Value(oriented[8])<=Value(baseline[8])+.000002f,label+" true wall nearest no closer than AABB (NDC epsilon)");
            }
        }
    }
    catch(Exception error){Check(false,"completion exception "+error);}
    finally
    {
        foreach(var buffer in buffers)buffer.Release();foreach(var target in targets){target.Release();Object.DestroyImmediate(target);}foreach(var texture in textures)Object.DestroyImmediate(texture);bundle.Unload(true);
        if((int)state["checks"]!=expectedChecks||(int)state["callbacks"]!=expectedCallbacks){state["errors"]=(int)state["errors"]+1;failures.Add("completion counts expected "+expectedChecks+" checks/"+expectedCallbacks+" callbacks observed "+state["checks"]+"/"+state["callbacks"]);}
        state["failures"]=string.Join("\n",failures);state["status"]=(int)state["errors"]==0?"PASS":"FAIL";
        System.IO.Directory.CreateDirectory("@@OUT@@");
        System.IO.File.WriteAllText("@@OUT@@/oriented-bounds-gpu-fixture.txt","ORIENTED_BOUNDS_GPU_FIXTURE status="+state["status"]+" checks="+state["checks"]+" errors="+state["errors"]+" callbacks="+state["callbacks"]+"; packaged TestBounds/TestCompact/TestCompactRange/MergeOptic/MergeOpticRange; independent CPU corner projection; rotated 45-degree thin wall AABB-visible/OBB-occluded, aligned equivalence, invalid/near corner fallbacks, unchanged AABB near gate, toggle-off byte equivalence; both Z conventions; all resources retired. Synthetic only, no live visual or performance acceptance.\n"+state["failures"]);
    }
}
ComputeBuffer Buffer(int count,int stride){var buffer=new ComputeBuffer(count,stride);buffers.Add(buffer);return buffer;}
ComputeBuffer Boxes(Vector3 center,Vector3 extent)
{
    var array=Array.CreateInstance(boxType,1);var box=Activator.CreateInstance(boxType);
    boxType.GetField("center",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,center);boxType.GetField("extent",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,extent);
    boxType.GetField("valid",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,1u);boxType.GetField("tag",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,0u);array.SetValue(box,0);
    var buffer=Buffer(1,32);buffer.SetData(array);return buffer;
}
// Independent CPU projection of the actual eight corners, not a comparison of
// two GPU runs of the same path. The occluder covers only this guarded footprint.
Vector4 Project(Matrix4x4 projection,Vector3 center,Vector3 x,Vector3 y,Vector3 z,int reverse,out float nearest)
{
    float lowX=float.PositiveInfinity,lowY=float.PositiveInfinity,highX=float.NegativeInfinity,highY=float.NegativeInfinity;nearest=reverse==1?0:1;
    for(int n=0;n<8;n++)
    {
        var p=center+x*((n&1)!=0?1:-1)+y*((n&2)!=0?1:-1)+z*((n&4)!=0?1:-1);var c=projection*new Vector4(p.x,p.y,p.z,1);
        float px=c.x/c.w,py=c.y/c.w,pz=c.z/c.w;lowX=Math.Min(lowX,px);lowY=Math.Min(lowY,py);highX=Math.Max(highX,px);highY=Math.Max(highY,py);nearest=reverse==1?Math.Max(nearest,pz):Math.Min(nearest,pz);
    }
    return new Vector4(Mathf.Clamp(Mathf.FloorToInt((lowX*.5f+.5f)*size)-2,0,size-1),Mathf.Clamp(Mathf.FloorToInt((lowY*.5f+.5f)*size)-2,0,size-1),Mathf.Clamp(Mathf.CeilToInt((highX*.5f+.5f)*size)+1,0,size-1),Mathf.Clamp(Mathf.CeilToInt((highY*.5f+.5f)*size)+1,0,size-1));
}
var cb=new UnityEngine.Rendering.CommandBuffer{name="HiZ oriented bounds GPU fixture"};
var held=Buffer(1,4);held.SetData(new uint[]{0});
for(int reverse=0;reverse<2;reverse++)for(int scenario=0;scenario<5;scenario++)
{
    int test=reverse*5+scenario,rev=reverse,token=41000+test;labels[test]=new[]{"rotatedThinWall45","alignedBox","orientedNearFallback","nonfiniteAxesFallback","aabbNearGate"}[scenario]+" z="+rev;
    var center=scenario==0?new Vector3(1,0,6):scenario==4?new Vector3(0,0,.2f):new Vector3(0,0,6);
    float diagonal=Mathf.Sqrt(2),thin=Mathf.Sqrt(.00125f);
    var x=scenario==0?new Vector3(diagonal,0,diagonal):new Vector3(1,0,0);var y=new Vector3(0,.5f,0);var z=scenario==0?new Vector3(thin,0,-thin):new Vector3(0,0,.125f);
    var extent=scenario==0?new Vector3(diagonal+thin,.5f,diagonal+thin):scenario==4?new Vector3(.1f,.1f,.15f):new Vector3(1,.5f,.125f);
    var projection=Matrix4x4.zero;projection.m00=1;projection.m11=1;projection.m22=rev==1?-.01f:1.01f;projection.m23=rev==1?.101f:-.101f;projection.m32=1;
    float aabbNearest,orientedNearest;var aabbRect=Project(projection,center,new Vector3(extent.x,0,0),new Vector3(0,extent.y,0),new Vector3(0,0,extent.z),rev,out aabbNearest);
    var orientedRect=Project(projection,center,x,y,z,rev,out orientedNearest);
    expectedRects[test,0]=scenario==4?Vector4.zero:aabbRect;expectedDepths[test,0]=scenario==4?0:aabbNearest;
    expectedRects[test,1]=scenario==4?Vector4.zero:orientedRect;expectedDepths[test,1]=scenario==4?0:orientedNearest;
    var values=Enumerable.Repeat(rev==1?0f:1f,size*size).ToArray();var coverage=scenario==0?orientedRect:aabbRect;
    // Cover every texel of the finest Hi-Z cells whose span fits the exact
    // refinement's 16-cell axis limit, not just H0 cells. The rotated footprint
    // spans 17 H0 columns, so it refines at H1 (4x4 source pixels); leaving that
    // cell's outer texels at far depth would invalidate the occluder itself.
    // Its right edge still falls short of the AABB-only visible background.
    int sourceCell=2;
    while((((int)coverage.z/sourceCell)-((int)coverage.x/sourceCell)+1)>16||(((int)coverage.w/sourceCell)-((int)coverage.y/sourceCell)+1)>16)sourceCell*=2;
    int left=((int)coverage.x/sourceCell)*sourceCell,bottom=((int)coverage.y/sourceCell)*sourceCell;
    int right=Math.Min(size-1,(((int)coverage.z/sourceCell)+1)*sourceCell-1),top=Math.Min(size-1,(((int)coverage.w/sourceCell)+1)*sourceCell-1);
    for(int py=bottom;py<=top;py++)for(int px=left;px<=right;px++)values[py*size+px]=.5f;
    var source=new Texture2D(size,size,TextureFormat.RFloat,false,true);source.SetPixelData(values,0);source.Apply(false,false);textures.Add(source);
    var boxes=Boxes(center,extent);var axes=Buffer(1,48);
    if(scenario==2)z=new Vector3(0,0,7);if(scenario==3)x.x=float.NaN;if(scenario==4){x=new Vector3(.01f,0,0);y=new Vector3(0,.01f,0);z=new Vector3(0,0,.01f);}
    var axesArray=Array.CreateInstance(axesType,1);var axesEntry=Activator.CreateInstance(axesType);
    axesType.GetField("x",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(axesEntry,new Vector4(x.x,x.y,x.z,center.x));
    axesType.GetField("y",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(axesEntry,new Vector4(y.x,y.y,y.z,center.y));
    axesType.GetField("z",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(axesEntry,new Vector4(z.x,z.y,z.z,center.z));axesArray.SetValue(axesEntry,0);axes.SetData(axesArray);
    var info=Buffer(4,4);info.SetData(new uint[]{size,size,0,(uint)token});var pyramid=new List<RenderTexture>();int sw=size,sh=size;
    cb.SetComputeIntParam(shader,"Reversed",rev);cb.SetComputeIntParam(shader,"SourceToken",token);
    do
    {
        int w=(sw+1)/2,h=(sh+1)/2;var target=new RenderTexture(w,h,0,RenderTextureFormat.RFloat,RenderTextureReadWrite.Linear){enableRandomWrite=true};target.Create();targets.Add(target);
        int k=shader.FindKernel(pyramid.Count==0?"CopyDepth":"ReduceDepth");cb.SetComputeIntParams(shader,"SourceSize",sw,sh);cb.SetComputeIntParams(shader,"DestinationSize",w,h);cb.SetComputeIntParam(shader,"RecordSource",pyramid.Count==0?1:0);
        cb.SetComputeTextureParam(shader,k,"ActorMask",Texture2D.blackTexture);
        cb.SetComputeBufferParam(shader,k,"DepthInfo",info);cb.SetComputeTextureParam(shader,k,"Source",pyramid.Count==0?source:(Texture)pyramid[pyramid.Count-1]);cb.SetComputeTextureParam(shader,k,"Destination",target);cb.DispatchCompute(shader,k,(w+7)/8,(h+7)/8,1);pyramid.Add(target);sw=w;sh=h;
    }while(sw>1||sh>1);
    cb.SetComputeMatrixParam(shader,"VP",projection);cb.SetComputeMatrixParam(shader,"RasterVP",projection);cb.SetComputeMatrixParam(shader,"OpticMarginVP",projection);
    cb.SetComputeVectorParam(shader,"CameraPosition",new Vector3(0,0,-10));cb.SetComputeFloatParam(shader,"NearPlane",.1f);cb.SetComputeFloatParam(shader,"DepthBias",.00001f);cb.SetComputeFloatParam(shader,"DepthBiasMaxMetres",0);
    cb.SetComputeFloatParam(shader,"SmallCullDistance",0);cb.SetComputeIntParam(shader,"DetailMode",0);cb.SetComputeIntParam(shader,"HeldMaskValid",0);cb.SetComputeFloatParam(shader,"HeldGlimpseMaxArea",0);cb.SetComputeIntParam(shader,"OpticRingHold",0);
    cb.SetComputeIntParams(shader,"FullSize",size,size);cb.SetComputeIntParam(shader,"BoxCount",1);cb.SetComputeIntParam(shader,"LevelCount",pyramid.Count);cb.SetComputeIntParam(shader,"TopOrigin",0);
    cb.SetComputeIntParam(shader,"RangeFirstWord",0);cb.SetComputeIntParam(shader,"RangeWordCount",1);cb.SetComputeIntParam(shader,"RangeGroupStride",1);cb.SetComputeIntParam(shader,"ResultToken",42000+test);
    for(int phase=0;phase<3;phase++)
    {
        cb.SetComputeIntParam(shader,"OrientedBoxes",phase==1?1:0);
        cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",0);cb.SetComputeFloatParam(shader,"DecalMinimumDistanceMetres",50);
        for(int lane=0;lane<5;lane++)
        {
            int capturedPhase=phase,capturedLane=lane;bool full=lane==0,merge=lane>=3;int kernel=shader.FindKernel(new[]{"TestBounds","TestCompact","TestCompactRange","MergeOptic","MergeOpticRange"}[lane]);
            var output=Buffer(full?1:5,full?48:4);if(merge)output.SetData(new uint[]{size,size,0,(uint)token,3u|(12u<<2)});
            cb.SetComputeBufferParam(shader,kernel,"Boxes",boxes);cb.SetComputeBufferParam(shader,kernel,"BoxAxes",axes);cb.SetComputeBufferParam(shader,kernel,"HeldMask",held);cb.SetComputeTextureParam(shader,kernel,"FullDepth",source);
            cb.SetComputeTextureParam(shader,kernel,"ActorMask",Texture2D.blackTexture);
            for(int level=0;level<13;level++)cb.SetComputeTextureParam(shader,kernel,"H"+level,pyramid[Math.Min(level,pyramid.Count-1)]);
            cb.SetComputeBufferParam(shader,kernel,full?"Results":"Compact",output);if(!full)cb.SetComputeBufferParam(shader,kernel,"DepthInfo",info);cb.DispatchCompute(shader,kernel,1,1,1);
            cb.RequestAsyncReadback(output,request=>
            {
                try
                {
                    string label=labels[test]+" phase="+capturedPhase+" lane="+capturedLane;Check(!request.hasError,label+" readback");
                    var data=request.hasError?new uint[0]:request.GetData<uint>().ToArray();Check(data.Length==(capturedLane==0?12:5),label+" ABI");samples[Id(test,capturedPhase,capturedLane)]=data;
                }
                catch(Exception error){Check(false,"readback exception "+error);}finally{Finish();}
            });
        }
    }
}
Graphics.ExecuteCommandBuffer(cb);cb.Release();return "Submitted oriented-bounds GPU fixture: "+expectedCallbacks+" readbacks pending. Fence/status/cleanup required before another GPU fixture.";
