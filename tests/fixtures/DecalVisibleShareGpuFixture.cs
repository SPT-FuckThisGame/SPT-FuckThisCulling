// Packaged compute only. One ordered async batch owns every resource until its status fence.
EditorApplication.isPaused=true;
const string key="FuckThisCulling.DecalVisibleShareGpuV1";
if(AppDomain.CurrentDomain.GetData(key)!=null)throw new Exception("Inspect prior decal visible-share GPU fixture before rerunning");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var bundle=AssetBundle.LoadFromFile("@@ASSETS@@/fuckthisculling");if(bundle==null)throw new Exception("Packaged bundle unavailable");
var shader=bundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");
if(shader==null){bundle.Unload(true);throw new Exception("Packaged compute unavailable");}
const int size=128,scenarioCount=32,caseCount=scenarioCount*2,lanes=7,controlCount=6;
const int mainCallbacks=caseCount*3*lanes,controlCallbacks=2*controlCount*2*lanes,expectedCallbacks=mainCallbacks+controlCallbacks;
const int expectedChecks=mainCallbacks*2+caseCount*46+controlCallbacks*3;
var boxType=assembly.GetType("FuckThisCulling.VisibilityEngine").GetNestedType("Box",BindingFlags.NonPublic);
var buffers=new List<ComputeBuffer>();var textures=new List<Texture2D>();var targets=new List<RenderTexture>();var failures=new List<string>();
var samples=new Dictionary<string,uint[]>();var strictResults=new uint[caseCount][];var labels=new string[caseCount];
var visibleCells=new int[caseCount];var percentages=new float[caseCount];var eligible=new bool[caseCount];var heldBoxes=new bool[caseCount];
int remaining=expectedCallbacks;
var state=new Dictionary<string,object>{{"status","pending"},{"checks",0},{"expectedChecks",expectedChecks},{"errors",0},{"callbacks",0},{"expectedCallbacks",expectedCallbacks},{"version",assembly.GetName().Version.ToString()}};
AppDomain.CurrentDomain.SetData(key,state);
void Check(bool okay,string label){state["checks"]=(int)state["checks"]+1;if(!okay){state["errors"]=(int)state["errors"]+1;failures.Add(label);}}
string Id(int test,int phase,int lane)=>test+":"+phase+":"+lane;
uint Packed(uint[] result)=>(result[0]&3u)|((result[3]&63u)<<2);
uint Bits(float value)=>(uint)BitConverter.SingleToInt32Bits(value);
float Value(uint value)=>BitConverter.Int32BitsToSingle((int)value);
void Finish()
{
    state["callbacks"]=(int)state["callbacks"]+1;if(--remaining!=0)return;
    try
    {
        for(int test=0;test<caseCount;test++)
        {
            var strict=strictResults[test];string label=labels[test];
            float threshold=heldBoxes[test]?Math.Min(2*percentages[test],percentages[test]+5):percentages[test];
            bool refine=eligible[test]&&strict[0]==0;
            bool tolerate=refine&&visibleCells[test]*100<=threshold*100;
            for(int phase=0;phase<3;phase++)
            {
                bool active=phase==1&&tolerate;var full=samples[Id(test,phase,0)];
                // Phase 1 runs the decal scan on a refinable box: a visible share above the threshold now reports 28 (decal share exceeded) instead of the strict 23/24/25.
                uint wantState=active?1u:strict[0],wantReason=active?39u:phase==1&&refine?28u:strict[3];
                Check(full[0]==wantState&&full[3]==wantReason,label+" phase="+phase+" state/reason="+full[0]+"/"+full[3]+" expected="+wantState+"/"+wantReason);
                Check(full.Skip(4).Take(5).SequenceEqual(strict.Skip(4).Take(5)),label+" phase="+phase+" independent guarded rectangle/nearest unchanged");
                for(int lane=1;lane<lanes;lane++)
                {
                    // Optic passes explicitly bind p=0, matching live runtime ownership.
                    uint expected=lane>=3?Packed(strict):(wantState&3u)|((wantReason&63u)<<2);
                    uint token=(uint)(lane==2?62000+test:61000+test);
                    Check(samples[Id(test,phase,lane)].SequenceEqual(new uint[]{size,size,0,token,expected}),label+" phase="+phase+" lane="+lane+" exact packed ABI/header");
                }
                for(int lane=3;lane<lanes;lane++)Check((samples[Id(test,phase,lane)][4]>>2)!=39,label+" phase="+phase+" optic lane="+lane+" strict evaluation never produces39");
            }
            for(int lane=0;lane<lanes;lane++)Check(samples[Id(test,0,lane)].SequenceEqual(samples[Id(test,2,lane)]),label+" lane="+lane+" zero restored byte-identically after live toggle");
            for(int phase=0;phase<3;phase+=2)Check(samples[Id(test,phase,0)].SequenceEqual(strict),label+" phase="+phase+" zero full ABI matches independent strict CPU oracle");
            var enabled=samples[Id(test,1,0)];
            // Decal scan mip is its own <=16-cell level (0 for the [46,65] rect); cells = coarse reads + exact-walk loads (both in the oracle's cells) + the 100 decal cells.
            Check(refine?(enabled[1]==0&&enabled[2]==strict[2]+100&&Value(enabled[10])==visibleCells[test]&&Value(enabled[11])==100):enabled.SequenceEqual(strict),label+" enabled complete 100-cell scan (cells=oracle coarse+walk+100) or byte-identical strict nondecal/ineligible/proven result");
        }
    }
    catch(Exception error){Check(false,"completion exception "+error);}
    finally
    {
        foreach(var buffer in buffers)buffer.Release();foreach(var target in targets){target.Release();Object.DestroyImmediate(target);}foreach(var texture in textures)Object.DestroyImmediate(texture);bundle.Unload(true);
        if((int)state["checks"]!=expectedChecks||(int)state["callbacks"]!=expectedCallbacks){state["errors"]=(int)state["errors"]+1;failures.Add("completion counts expected "+expectedChecks+" checks/"+expectedCallbacks+" callbacks observed "+state["checks"]+"/"+state["callbacks"]);}
        state["failures"]=string.Join("\n",failures);state["status"]=(int)state["errors"]==0?"PASS":"FAIL";
        System.IO.Directory.CreateDirectory("@@OUT@@");
        System.IO.File.WriteAllText("@@OUT@@/decal-visible-share-gpu-fixture.txt","DECAL_VISIBLE_SHARE_GPU_FIXTURE status="+state["status"]+" checks="+state["checks"]+" errors="+state["errors"]+" callbacks="+state["callbacks"]+"; packaged TestBounds/TestCompact/TestCompactRange/MergeOptic/MergeOpticRange; explicit percentage0/live/0 and minimum distance50; independent strict CPU pyramid/ABI oracle, tagged below/at/above base and both held-threshold arms, identical untagged geometry remains strict, held bit/validity, decal tag/kind/flags/distance gates, coarse/exact strict proofs, optic zero binding and FPS39 reveal, live distance/percentage uniforms in all five kernels, held immediate reveal despite held-glimpse/tiny-hole fallback controls; 100 complete cell-aligned cells at H0 and H1, small 36-cell decal, late invalid depth uncertainty; both Z conventions; resources retired. Synthetic only, no live visual or performance acceptance.\n"+state["failures"]);
    }
}
ComputeBuffer Buffer(int count,int stride){var result=new ComputeBuffer(count,stride);buffers.Add(result);return result;}
var center=new Vector3(-.125f,-.125f,.6875f);var extent=new Vector3(.125f,.125f,.0625f);
ComputeBuffer Boxes(uint tag)
{
    var array=Array.CreateInstance(boxType,1);var box=Activator.CreateInstance(boxType);
    boxType.GetField("center",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,center);boxType.GetField("extent",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,extent);
    boxType.GetField("valid",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,1u);boxType.GetField("tag",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,tag);array.SetValue(box,0);
    var result=Buffer(1,32);result.SetData(array);return result;
}
// Independent strict oracle for this controlled orthographic cohort. All corners
// are valid/in-frustum, camera is outside, and small/detail/oriented policies are
// off. Exact binary geometry projects raw [48,64]^2, guarded [46,65]^2, nearest
// .625 forward / .375 reversed. No GPU result feeds projection, pyramid or taps.
uint[] Strict(float[] source,int reverse)
{
    var result=new uint[12];result[4]=Bits(46);result[5]=Bits(46);result[6]=Bits(65);result[7]=Bits(65);result[8]=Bits(reverse==1?.375f:.625f);
    var pyramid=new List<float[]>();var widths=new List<int>();int width=size;var previous=source;
    while(width>1)
    {
        int nextWidth=width/2;var next=new float[nextWidth*nextWidth];
        for(int y=0;y<nextWidth;y++)for(int x=0;x<nextWidth;x++)
        {
            float z=reverse==1?1:0;
            for(int dy=0;dy<2;dy++)for(int dx=0;dx<2;dx++)z=reverse==1?Math.Min(z,previous[(y*2+dy)*width+x*2+dx]):Math.Max(z,previous[(y*2+dy)*width+x*2+dx]);
            next[y*nextWidth+x]=z;
        }
        pyramid.Add(next);widths.Add(nextWidth);previous=next;width=nextWidth;
    }
    int level=0;while(level<pyramid.Count-1&&(65>>(level+1))-(46>>(level+1))+1>4)level++;
    result[1]=(uint)level;float farthest=reverse==1?1:0,nearest=reverse==1?.375f:.625f;
    bool Occludes(float z)=>reverse==1?nearest+.00001f<z:nearest-.00001f>z;
    for(int y=46>>(level+1);y<=65>>(level+1);y++)for(int x=46>>(level+1);x<=65>>(level+1);x++)
    {
        float z=pyramid[level][y*widths[level]+x];result[2]++;farthest=reverse==1?Math.Min(farthest,z):Math.Max(farthest,z);
    }
    result[9]=Bits(farthest);result[0]=Occludes(farthest)?1u:0u;if(result[0]==0)result[3]=23; // 23: coarse Hi-Z visible, no finer refinement concluded
    if(result[0]==0&&level>0)
    {
        // Independent recursive oracle of the pruned exact walk: occluding cells are accepted without descending, a nonoccluding level-0 cell proves
        // visibility (24), more than 1024 cell loads is inconclusive (25), otherwise every path ended in an occluding cell (36, mip = coarse level).
        // Loads are counted per present 2x2 sibling group in ascending quadrant order, descending depth-first into nonoccluding cells.
        uint reads=0;bool visible=false,exhausted=false;
        bool Group(int g,int baseX,int baseY)
        {
            int low=46>>(g+1),high=65>>(g+1);var openX=new int[4];var openY=new int[4];int open=0,present=0;var cellX=new int[4];var cellY=new int[4];
            for(int q=0;q<4;q++){int x=baseX+(q&1),y=baseY+(q>>1);if(x>=low&&x<=high&&y>=low&&y<=high){cellX[present]=x;cellY[present]=y;present++;}}
            reads+=(uint)present;if(reads>1024){exhausted=true;return false;}
            for(int i=0;i<present;i++)if(!Occludes(pyramid[g][cellY[i]*widths[g]+cellX[i]])){openX[open]=cellX[i];openY[open]=cellY[i];open++;}
            if(g==0)return open>0;
            for(int i=0;i<open;i++){if(Group(g-1,openX[i]*2,openY[i]*2))return true;if(exhausted)return false;}
            return false;
        }
        for(int y=46>>(level+1);y<=65>>(level+1)&&!visible&&!exhausted;y++)for(int x=46>>(level+1);x<=65>>(level+1)&&!visible&&!exhausted;x++)
        {
            reads++;if(reads>1024){exhausted=true;break;}
            if(!Occludes(pyramid[level][y*widths[level]+x])&&Group(level-1,x*2,y*2))visible=true;
        }
        result[2]+=reads;
        if(visible)result[3]=24; // the walk reached a nonoccluding H0 cell
        else if(exhausted)result[3]=25; // walk read budget exhausted
        else{result[0]=1;result[3]=36;}
    }
    return result;
}
var cb=new UnityEngine.Rendering.CommandBuffer{name="HiZ decal visible-share GPU fixture"};
var axes=Buffer(1,48);var clearHeld=Buffer(1,4);clearHeld.SetData(new uint[]{0});var setHeld=Buffer(1,4);setHeld.SetData(new uint[]{1});
Texture2D Source(int reverse,int holes,bool exactOnly=false,int readLevel=0,bool small=false)
{
    float near=reverse==1?.75f:.25f,far=reverse==1?0f:1f;
    var values=Enumerable.Repeat(exactOnly?far:near,size*size).ToArray();
    // Paint every source texel of each read-level cell: 10x10 complete cells
    // at H0/H1, or 6x6 H0 cells for an eight-pixel-wide unguarded decal.
    int first=small?50:readLevel==0?46:44,columns=small?6:10,cellSize=1<<(readLevel+1),last=first+columns*cellSize-1;
    if(exactOnly)for(int y=first;y<=last;y++)for(int x=first;x<=last;x++)values[y*size+x]=near;
    for(int cell=0;cell<holes;cell++)
    {
        int left=first+(cell%columns)*cellSize,bottom=first+(cell/columns)*cellSize;
        for(int dy=0;dy<cellSize;dy++)for(int dx=0;dx<cellSize;dx++)values[(bottom+dy)*size+left+dx]=far;
    }
    var source=new Texture2D(size,size,TextureFormat.RFloat,false,true);source.SetPixelData(values,0);source.Apply(false,false);textures.Add(source);return source;
}
List<RenderTexture> Pyramid(Texture source,ComputeBuffer info,int reverse,int token)
{
    var pyramid=new List<RenderTexture>();int width=size;
    cb.SetComputeIntParam(shader,"Reversed",reverse);cb.SetComputeIntParam(shader,"SourceToken",token);
    do
    {
        int next=width/2;var target=new RenderTexture(next,next,0,RenderTextureFormat.RFloat,RenderTextureReadWrite.Linear){enableRandomWrite=true};target.Create();targets.Add(target);
        int kernel=shader.FindKernel(pyramid.Count==0?"CopyDepth":"ReduceDepth");cb.SetComputeIntParams(shader,"SourceSize",width,width);cb.SetComputeIntParams(shader,"DestinationSize",next,next);cb.SetComputeIntParam(shader,"RecordSource",pyramid.Count==0?1:0);
        cb.SetComputeTextureParam(shader,kernel,"ActorMask",Texture2D.blackTexture);
        cb.SetComputeBufferParam(shader,kernel,"DepthInfo",info);cb.SetComputeTextureParam(shader,kernel,"Source",pyramid.Count==0?source:(Texture)pyramid[pyramid.Count-1]);cb.SetComputeTextureParam(shader,kernel,"Destination",target);cb.DispatchCompute(shader,kernel,(next+7)/8,(next+7)/8,1);pyramid.Add(target);width=next;
    }while(width>1);
    return pyramid;
}
void Bind(int kernel,ComputeBuffer boxes,ComputeBuffer info,Texture source,List<RenderTexture> pyramid,int reverse,int token,float distance,bool held,bool valid)
{
    var projection=Matrix4x4.identity;if(reverse==1){projection.m22=-1;projection.m23=1;}
    cb.SetComputeMatrixParam(shader,"VP",projection);cb.SetComputeMatrixParam(shader,"RasterVP",projection);cb.SetComputeMatrixParam(shader,"OpticMarginVP",projection);
    // Separation from the nearest AABB face, not center/sphere distance.
    cb.SetComputeVectorParam(shader,"CameraPosition",center-new Vector3(0,0,extent.z+distance));
    cb.SetComputeFloatParam(shader,"NearPlane",.1f);cb.SetComputeFloatParam(shader,"DepthBias",.00001f);cb.SetComputeFloatParam(shader,"DepthBiasMaxMetres",0);
    cb.SetComputeFloatParam(shader,"SmallCullDistance",0);cb.SetComputeIntParam(shader,"DetailMode",0);cb.SetComputeIntParam(shader,"OrientedBoxes",0);cb.SetComputeIntParam(shader,"OpticRingHold",0);
    cb.SetComputeIntParam(shader,"HeldMaskValid",valid?1:0);cb.SetComputeFloatParam(shader,"HeldGlimpseMaxArea",0);cb.SetComputeBufferParam(shader,kernel,"HeldMask",held?setHeld:clearHeld);
    cb.SetComputeIntParams(shader,"FullSize",size,size);cb.SetComputeIntParam(shader,"BoxCount",1);cb.SetComputeIntParam(shader,"LevelCount",pyramid.Count);cb.SetComputeIntParam(shader,"TopOrigin",0);
    cb.SetComputeIntParam(shader,"Reversed",reverse);cb.SetComputeIntParam(shader,"SourceToken",token);cb.SetComputeIntParam(shader,"RangeFirstWord",0);cb.SetComputeIntParam(shader,"RangeWordCount",1);cb.SetComputeIntParam(shader,"RangeGroupStride",1);
    cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",0);cb.SetComputeFloatParam(shader,"DecalMinimumDistanceMetres",50);
    cb.SetComputeBufferParam(shader,kernel,"Boxes",boxes);cb.SetComputeBufferParam(shader,kernel,"BoxAxes",axes);if(info!=null)cb.SetComputeBufferParam(shader,kernel,"DepthInfo",info);cb.SetComputeTextureParam(shader,kernel,"FullDepth",source);
    cb.SetComputeTextureParam(shader,kernel,"ActorMask",Texture2D.blackTexture);
    for(int level=0;level<13;level++)cb.SetComputeTextureParam(shader,kernel,"H"+level,pyramid[Math.Min(level,pyramid.Count-1)]);
}
for(int reverse=0;reverse<2;reverse++)for(int scenario=0;scenario<scenarioCount;scenario++)
{
    int test=reverse*scenarioCount+scenario,token=61000+test;
    int basis=scenario>=20&&scenario<=28?scenario-20:scenario;
    labels[test]=(scenario>=20&&scenario<=28?"nondecal-":"")+new[]{"baseBelow","baseAt","baseAbove","heldDoubleBelow","heldDoubleAt","heldDoubleAbove","heldCapBelow","heldCapAt","heldCapAbove","heldBitClear","heldMaskInvalid","nondecalAlphaKind","nondecalGlassKind","nondecalOtherKind","distanceBelow","distanceAt","distanceAbove","decalFlags","strictCoarse","strictExact","decalAlphaKind","decalGlassKind","decalOtherKind"}[basis>=29?basis-9:basis]+" z="+reverse;
    int holes=basis<3?4+basis:basis<6?basis+2:basis<9?basis+8:basis==9||basis==10?6:basis==18||basis==19?0:5;
    float percent=basis>=3&&basis<=5||basis==9||basis==10?3:basis>=6&&basis<=8?10:5;
    bool held=basis>=3&&basis<=8||basis==10,valid=basis!=10;
    uint tag=scenario>=20&&scenario<=28?0u:scenario>=11&&scenario<=13?(uint)(scenario-10):1024u|(scenario==17?768u:scenario>=29?(uint)(scenario-28):0u);
    float distance=basis==14?49.875f:basis==16?50.125f:50;
    var source=Source(reverse,holes,basis==19);var values=source.GetPixelData<float>(0).ToArray();strictResults[test]=Strict(values,reverse);
    visibleCells[test]=holes;percentages[test]=percent;heldBoxes[test]=held&&valid;eligible[test]=(tag&1024u)!=0&&distance>=50;
    var boxes=Boxes(tag);var info=Buffer(4,4);info.SetData(new uint[]{size,size,0,(uint)token});var pyramid=Pyramid(source,info,reverse,token);
    for(int phase=0;phase<3;phase++)for(int lane=0;lane<lanes;lane++)
    {
        int capturedTest=test,capturedPhase=phase,capturedLane=lane;bool full=lane==0,optic=lane>=3;
        int kernel=shader.FindKernel(new[]{"TestBounds","TestCompact","TestCompactRange","MergeOptic","MergeOpticRange","MergeOptic","MergeOpticRange"}[lane]);
        Bind(kernel,boxes,full?null:info,source,pyramid,reverse,token,distance,held,valid);cb.SetComputeIntParam(shader,"ResultToken",62000+test);
        cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",phase==1&&!optic?percent:0);
        var output=Buffer(full?1:5,full?48:4);
        if(optic)
        {
            // On visible sources, lanes5/6 start with FPS reason39, proving a
            // strict optic opening immediately reveals an FPS-tolerated box.
            uint seed=lane<5?3u|(12u<<2):holes>0?1u|(39u<<2):Packed(strictResults[test]);
            output.SetData(new uint[]{size,size,0,(uint)token,seed});
        }
        cb.SetComputeBufferParam(shader,kernel,full?"Results":"Compact",output);cb.DispatchCompute(shader,kernel,1,1,1);
        cb.RequestAsyncReadback(output,request=>
        {
            try
            {
                string label=labels[capturedTest]+" phase="+capturedPhase+" lane="+capturedLane;Check(!request.hasError,label+" readback");
                var data=request.hasError?new uint[0]:request.GetData<uint>().ToArray();Check(data.Length==(capturedLane==0?12:5),label+" ABI");samples[Id(capturedTest,capturedPhase,capturedLane)]=data;
            }
            catch(Exception error){Check(false,"readback exception "+error);}finally{Finish();}
        });
    }
}
// Live-uniform and safety controls use identical source/membership per pair.
// Positive p must bypass held fallback hides, honor live distance/percentage,
// accept a small decal, and scan through a late invalid cell even over budget.
// Every optic lane explicitly disables the policy and reveals an FPS39 seed.
for(int reverse=0;reverse<2;reverse++)for(int control=0;control<controlCount;control++)
{
    center=control==3?new Vector3(0,0,.6875f):new Vector3(-.125f,-.125f,.6875f);extent=control==3?new Vector3(.28125f,.28125f,.0625f):control==4?new Vector3(.0625f,.0625f,.0625f):new Vector3(.125f,.125f,.0625f);
    int token=63000+reverse*controlCount+control;var source=Source(reverse,control==4?1:control<2||control==5?7:5,false,control==3?1:0,control==4);var boxes=Boxes(1024u);var info=Buffer(4,4);info.SetData(new uint[]{size,size,0,(uint)token});var pyramid=Pyramid(source,info,reverse,token);
    Texture2D invalidLevel=null;
    if(control==5)
    {
        // Exact refinement stops at the first far cell; the later decal scan
        // must still reach the invalid final H0 cell after seven visible cells.
        var values=Enumerable.Repeat(reverse==1?.75f:.25f,(size/2)*(size/2)).ToArray();
        for(int cell=0;cell<7;cell++)values[23*(size/2)+23+cell]=reverse==1?0:1;
        values[32*(size/2)+32]=float.NaN;
        invalidLevel=new Texture2D(size/2,size/2,TextureFormat.RFloat,false,true);invalidLevel.SetPixelData(values,0);invalidLevel.Apply(false,false);textures.Add(invalidLevel);
    }
    for(int phase=0;phase<2;phase++)for(int lane=0;lane<lanes;lane++)
    {
        int capturedControl=control,capturedPhase=phase,capturedLane=lane,capturedReverse=reverse;
        bool full=lane==0,optic=lane>=3;int kernel=shader.FindKernel(new[]{"TestBounds","TestCompact","TestCompactRange","MergeOptic","MergeOpticRange","MergeOptic","MergeOpticRange"}[lane]);Bind(kernel,boxes,full?null:info,source,pyramid,reverse,token,50,control<2||control==5,true);cb.SetComputeIntParam(shader,"ResultToken",token);
        if(invalidLevel!=null)cb.SetComputeTextureParam(shader,kernel,"H0",invalidLevel);
        if(control<2)
        {
            cb.SetComputeIntParam(shader,"DetailMode",2);cb.SetComputeVectorParam(shader,"DetailOutputSize",new Vector4(size,size,0,0));cb.SetComputeFloatParam(shader,"DetailMinDistance",0);cb.SetComputeFloatParam(shader,"DetailMaxDiameter",0);
            cb.SetComputeFloatParam(shader,"DetailBoundsScale",1);cb.SetComputeFloatParam(shader,"DetailBoundsPadding",0);cb.SetComputeFloatParam(shader,"DetailStaticBoundsPadding",0);
            cb.SetComputeFloatParam(shader,"DetailMaxVisibleArea",control==1?400:0);cb.SetComputeFloatParam(shader,"HeldGlimpseMaxArea",control==0?400:0);
            cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",phase==0?0:3);
        }
        else if(control==2)
        {
            cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",5);cb.SetComputeFloatParam(shader,"DecalMinimumDistanceMetres",phase==0?50.125f:50);
        }
        else cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",control==3?(phase==0?4:5):(phase==0?0:3));
        if(optic){cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",0);cb.SetComputeIntParam(shader,"DetailMode",0);cb.SetComputeFloatParam(shader,"HeldGlimpseMaxArea",0);}
        var output=Buffer(full?1:5,full?48:4);
        if(optic)output.SetData(new uint[]{size,size,0,(uint)token,1u|(39u<<2)});
        cb.SetComputeBufferParam(shader,kernel,full?"Results":"Compact",output);cb.DispatchCompute(shader,kernel,1,1,1);
        cb.RequestAsyncReadback(output,request=>
        {
            try
            {
                string label="control="+capturedControl+" phase="+capturedPhase+" lane="+capturedLane+" z="+capturedReverse;Check(!request.hasError,label+" readback");var data=request.hasError?new uint[0]:request.GetData<uint>().ToArray();Check(data.Length==(capturedLane==0?12:5),label+" ABI");
                uint wantState=capturedLane>=3?0u:capturedControl==5?(capturedPhase==0?0u:2u):capturedControl>=2?(capturedPhase==0?0u:1u):(capturedPhase==0?1u:0u);
                // State 0 reasons: 24 exact walk reached a nonoccluding H0 cell, 28 decal share exceeded, 39 tolerated. The optic's lean evaluation shares the walk, so every optic lane keeps 24.
                uint opticReason=24u;
                uint wantReason=capturedLane>=3?opticReason:capturedControl==5?(capturedPhase==0?24u:6u):capturedControl>=2?(capturedPhase==0?(capturedControl==3?28u:24u):39u):(capturedPhase==0?(capturedControl==0?37u:33u):28u);
                uint packed=(wantState&3u)|((wantReason&63u)<<2);
                bool diagnostics=true;
                if(capturedLane==0&&data.Length==12)
                {
                    // data[2] = coarse reads (16) + exact-walk reads (top cell, one batch per level down to H0) + decal cells.
                    if(capturedControl==3)diagnostics=data[1]==1&&data[2]==123&&Value(data[10])==5&&Value(data[11])==100; // walk 1+1+1+4 = 7, decal 100
                    if(capturedControl==4&&capturedPhase==1)diagnostics=data[1]==0&&data[2]==54&&Value(data[10])==1&&Value(data[11])==36; // walk 1+1 = 2, decal 36
                    if(capturedControl==5&&capturedPhase==1)diagnostics=data[1]==0&&data[2]==119&&Value(data[10])==7&&Value(data[11])==100; // walk 1+1+1 = 3, decal 100
                }
                Check(capturedLane==0?data.Length==12&&data[0]==wantState&&data[3]==wantReason&&diagnostics:data.SequenceEqual(new uint[]{size,size,0,(uint)token,packed}),label+" live uniform/safety control expected "+wantState+"/"+wantReason);
            }
            catch(Exception error){Check(false,"control readback exception "+error);}finally{Finish();}
        });
    }
}
// Leave explicit new-policy defaults after the final live-uniform pair.
cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",0);cb.SetComputeFloatParam(shader,"DecalMinimumDistanceMetres",50);
Graphics.ExecuteCommandBuffer(cb);cb.Release();return "Submitted decal visible-share GPU fixture: "+expectedCallbacks+" readbacks pending. Fence/status/cleanup required before another GPU fixture.";
