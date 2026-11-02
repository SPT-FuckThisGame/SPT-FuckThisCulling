// Source-import synthetic GPU bridge snippet. Run only in the primary agent's
// serialized device lane; it does not render/step a scene or attach a camera.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const string key="FuckThisCulling.StagedSnapshotGpuV1";
const string folder="Assets/Editor/FuckThisCullingStagedSnapshotFixture";
if(AppDomain.CurrentDomain.GetData(key)!=null||AssetDatabase.IsValidFolder(folder))throw new Exception("Inspect prior staged snapshot fixture before rerunning");
AssetDatabase.CreateFolder("Assets/Editor","FuckThisCullingStagedSnapshotFixture");
System.IO.File.Copy("@@ASSETS@@/Visibility.compute",folder+"/Visibility.compute");AssetDatabase.ImportAsset(folder+"/Visibility.compute",ImportAssetOptions.ForceSynchronousImport|ImportAssetOptions.ForceUpdate);
var shader=AssetDatabase.LoadAssetAtPath<ComputeShader>(folder+"/Visibility.compute");
foreach(string name in new[]{"CopyDepth","CopyDepthSnapshot","ReduceDepth","TestCompact","TestCompactRange","MarkChangedWordsRange"})if(shader==null||!shader.HasKernel(name))throw new Exception("Missing compiled kernel "+name);
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var boxType=assembly.GetType("FuckThisCulling.VisibilityEngine",true).GetNestedType("Box",BindingFlags.NonPublic);
var buffers=new List<ComputeBuffer>();var targets=new List<RenderTexture>();var uploads=new List<Texture>();var failures=new List<string>();var finalChecks=new List<Action>();
var state=new Dictionary<string,object>{{"status","pending"},{"checks",0},{"errors",0},{"callbacks",0},{"expectedCallbacks",0}};
using(var hash=System.Security.Cryptography.SHA256.Create())state["computeSha256"]=BitConverter.ToString(hash.ComputeHash(System.IO.File.ReadAllBytes(folder+"/Visibility.compute"))).Replace("-","");
AppDomain.CurrentDomain.SetData(key,state);int remaining=0;bool submitted=false;int token=41000;
void Check(bool okay,string label){state["checks"]=(int)state["checks"]+1;if(!okay){state["errors"]=(int)state["errors"]+1;failures.Add(label);}}
void Cleanup()
{
    try{foreach(var check in finalChecks)try{check();}catch(Exception e){Check(false,"final comparison "+e);}}
    finally
    {
        foreach(var b in buffers)b.Release();foreach(var t in targets){t.Release();Object.DestroyImmediate(t);}foreach(var t in uploads)Object.DestroyImmediate(t);AssetDatabase.DeleteAsset(folder);
        state["status"]=(int)state["errors"]==0?"PASS":"FAIL";System.IO.Directory.CreateDirectory("@@OUT@@");
        System.IO.File.WriteAllText("@@OUT@@/staged-snapshot-gpu.txt","STAGED_SNAPSHOT_GPU_"+state["status"]+" checks="+state["checks"]+" errors="+state["errors"]+" callbacks="+state["callbacks"]+" computeSha256="+state["computeSha256"]+"; actual imported shader dispatch; frozen pyramid/full-depth, mutated live source, N1..4 byte equivalence, reason33/invalid depth/wrong dimensions, NPOT/tails/local masks/global predecessor. Synthetic correctness only, no frame/performance claim.\n"+string.Join("\n",failures));
    }
}
void Finish(){state["callbacks"]=(int)state["callbacks"]+1;if(--remaining==0&&submitted)Cleanup();}
var cb=new UnityEngine.Rendering.CommandBuffer{name="HiZ staged snapshot source fixture"};
ComputeBuffer Buffer(int count,int stride){var b=new ComputeBuffer(count,stride);buffers.Add(b);return b;}
var heldMask=Buffer(1,4);heldMask.SetData(new uint[1]);
RenderTexture Target(int w,int h){var t=new RenderTexture(w,h,0,RenderTextureFormat.RFloat,RenderTextureReadWrite.Linear){enableRandomWrite=true};t.Create();targets.Add(t);return t;}
void Read(ComputeBuffer b,Action<uint[]> receive,string label)
{
    remaining++;state["expectedCallbacks"]=(int)state["expectedCallbacks"]+1;
    cb.RequestAsyncReadback(b,r=>{try{Check(!r.hasError,label+" readback");if(!r.hasError)receive(r.GetData<uint>().ToArray());}catch(Exception e){Check(false,label+" "+e);}finally{Finish();}});
}
bool Dirty(uint a,uint b){if(((a^b)&0x03030303u)!=0)return true;for(int q=0;q<4;q++){uint x=(a>>(q*8))&255u,y=(b>>(q*8))&255u;if(x!=y&&(x>>2==33||y>>2==33))return true;}return false;}
for(int reverse=0;reverse<2;reverse++)foreach(int special in new[]{0,1,2})foreach(int count in new[]{1,513})
{
    int rev=reverse,kind=special,boxCount=count,words=count==1?1:137,w=65,h=49;
    int expectedW=kind==2?w+2:w,expectedH=h,sourceToken=++token;
    string label="z="+rev+" special="+kind+" boxes="+count;float far=rev==1?0f:1f;
    var values=Enumerable.Repeat(rev==1?.6f:.4f,w*h).ToArray();int hx=w/3,hy=h/4;values[hy*w+hx]=far;if(kind==1)values[hy*w+hx+1]=float.NaN;
    var upload=new Texture2D(w,h,TextureFormat.RFloat,false,true);upload.SetPixelData(values,0);upload.Apply(false,false);uploads.Add(upload);
    var source=Target(w,h);var snapshot=Target(expectedW,expectedH);cb.CopyTexture(upload,source);
    var info=Buffer(4,4);info.SetData(new uint[4]);var pyramid=new List<RenderTexture>();var oldPyramid=new List<RenderTexture>();int sw=expectedW,sh=expectedH;
    cb.SetComputeIntParam(shader,"Reversed",rev);cb.SetComputeIntParam(shader,"SourceToken",sourceToken);
    do
    {
        int dw=(sw+1)/2,dh=(sh+1)/2;var level=Target(dw,dh);int k=shader.FindKernel(pyramid.Count==0?"CopyDepthSnapshot":"ReduceDepth");
        cb.SetComputeIntParams(shader,"SourceSize",sw,sh);cb.SetComputeIntParams(shader,"DestinationSize",dw,dh);cb.SetComputeIntParam(shader,"RecordSource",pyramid.Count==0?1:0);
        cb.SetComputeTextureParam(shader,k,"ActorMask",Texture2D.blackTexture);
        cb.SetComputeTextureParam(shader,k,"Source",pyramid.Count==0?(Texture)source:pyramid[pyramid.Count-1]);cb.SetComputeTextureParam(shader,k,"Destination",level);cb.SetComputeBufferParam(shader,k,"DepthInfo",info);
        if(pyramid.Count==0)cb.SetComputeTextureParam(shader,k,"SnapshotDepth",snapshot);
        cb.DispatchCompute(shader,k,(dw+7)/8,(dh+7)/8,1);
        // Independently build the legitimate old N=1 pyramid. In particular its
        // CopyDepth kernel receives no SnapshotDepth UAV binding.
        var oldLevel=Target(dw,dh);int oldKernel=shader.FindKernel(oldPyramid.Count==0?"CopyDepth":"ReduceDepth");
        cb.SetComputeTextureParam(shader,oldKernel,"ActorMask",Texture2D.blackTexture);
        cb.SetComputeTextureParam(shader,oldKernel,"Source",oldPyramid.Count==0?(Texture)source:oldPyramid[oldPyramid.Count-1]);cb.SetComputeTextureParam(shader,oldKernel,"Destination",oldLevel);cb.SetComputeBufferParam(shader,oldKernel,"DepthInfo",info);cb.DispatchCompute(shader,oldKernel,(dw+7)/8,(dh+7)/8,1);
        pyramid.Add(level);oldPyramid.Add(oldLevel);sw=dw;sh=dh;
    }while(sw>1||sh>1);
    var boxes=Array.CreateInstance(boxType,boxCount);
    for(int i=0;i<boxCount;i++)
    {
        var box=Activator.CreateInstance(boxType);var center=new Vector3(((hx+.5f)/w)*2-1,((hy+.5f)/h)*2-1,rev==1?.3f:.7f);var extent=new Vector3(2f/w,2f/h,.01f);uint valid=1,tag=0;
        switch(i%8){case 1:center=new Vector3(-.7f,.5f,center.z);break;case 2:center.x=2;break;case 3:valid=0;break;case 4:center.z=-.1f;break;case 5:center.x=float.NaN;break;case 6:tag=1;break;case 7:extent=Vector3.one*.001f;break;}
        void Field(string name,object value)=>boxType.GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,value);
        Field("center",center);Field("extent",extent);Field("valid",valid);Field("tag",tag);boxes.SetValue(box,i);
    }
    var input=Buffer(boxCount,32);input.SetData(boxes);
    var boxAxes=Buffer(boxCount,48);
    cb.SetComputeMatrixParam(shader,"VP",Matrix4x4.identity);cb.SetComputeMatrixParam(shader,"RasterVP",Matrix4x4.identity);cb.SetComputeVectorParam(shader,"CameraPosition",new Vector4(0,0,-10,0));
    cb.SetComputeFloatParam(shader,"NearPlane",.01f);cb.SetComputeFloatParam(shader,"DepthBias",.00001f);cb.SetComputeFloatParam(shader,"SmallCullDistance",0);
    cb.SetComputeIntParam(shader,"DetailMode",2);cb.SetComputeVectorParam(shader,"DetailOutputSize",new Vector4(expectedW,expectedH,0,0));cb.SetComputeFloatParam(shader,"DetailMinDistance",0);cb.SetComputeFloatParam(shader,"DetailMaxDiameter",0);cb.SetComputeFloatParam(shader,"DetailMaxVisibleArea",1);
    cb.SetComputeFloatParam(shader,"DetailBoundsScale",1);cb.SetComputeFloatParam(shader,"DetailBoundsPadding",0);cb.SetComputeFloatParam(shader,"DetailStaticBoundsPadding",0);
    cb.SetComputeIntParams(shader,"FullSize",expectedW,expectedH);cb.SetComputeIntParam(shader,"BoxCount",boxCount);cb.SetComputeIntParam(shader,"LevelCount",pyramid.Count);cb.SetComputeIntParam(shader,"TopOrigin",0);
    void Query(int kernel,ComputeBuffer compact,Texture full,bool original=false)
    {
        cb.SetComputeBufferParam(shader,kernel,"HeldMask",heldMask);cb.SetComputeIntParam(shader,"HeldMaskValid",0);cb.SetComputeFloatParam(shader,"HeldGlimpseMaxArea",0f);
        cb.SetComputeBufferParam(shader,kernel,"BoxAxes",boxAxes);cb.SetComputeIntParam(shader,"OrientedBoxes",0);
        cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",0);cb.SetComputeFloatParam(shader,"DecalMinimumDistanceMetres",50);
        cb.SetComputeBufferParam(shader,kernel,"Boxes",input);cb.SetComputeBufferParam(shader,kernel,"DepthInfo",info);cb.SetComputeBufferParam(shader,kernel,"Compact",compact);cb.SetComputeTextureParam(shader,kernel,"FullDepth",full);
        cb.SetComputeTextureParam(shader,kernel,"ActorMask",Texture2D.blackTexture);
        var levels=original?oldPyramid:pyramid;for(int level=0;level<13;level++)cb.SetComputeTextureParam(shader,kernel,"H"+level,levels[Math.Min(level,levels.Count-1)]);
    }
    var baseline=Buffer(4+words,4);baseline.SetData(new uint[4+words]);int fullKernel=shader.FindKernel("TestCompact");Query(fullKernel,baseline,source,true);cb.DispatchCompute(shader,fullKernel,(words*4+63)/64,1,1);
    uint[] frozen=null;Read(baseline,data=>frozen=data,label+" baseline");
    // The very same original full-resolution texture is overwritten before all
    // later slices. Pyramids are deliberately not rebuilt or rebound to live depth.
    cb.SetRenderTarget(source);cb.ClearRenderTarget(false,true,new Color(far,far,far,far));
    var live=Buffer(4+words,4);live.SetData(new uint[4+words]);Query(fullKernel,live,source,true);cb.DispatchCompute(shader,fullKernel,(words*4+63)/64,1,1);uint[] liveData=null;Read(live,data=>liveData=data,label+" live control");
    finalChecks.Add(()=>
    {
        Check(frozen!=null&&liveData!=null,label+" baseline/control available");if(frozen==null||liveData==null)return;
        Check(frozen[0]==w&&frozen[1]==h&&frozen[2]==(kind==2?1u:0u)&&frozen[3]==(uint)sourceToken,label+" source header");
        if(kind==0){Check((frozen[4]&255u)==133u,label+" explicit reason33");Check((liveData[4]&255u)==116u,label+" mutated live tiny-hole control differs (state 0, reason 29 tiny-hole visible)");}
        if(kind==1)Check((frozen[4]&255u)==26u,label+" invalid full-depth remains uncertain reason6");
        if(kind==2)Check((frozen[4]&255u)==122u,label+" wrong dimensions uncertain reason30");
    });
    remaining++;state["expectedCallbacks"]=(int)state["expectedCallbacks"]+1;
    cb.RequestAsyncReadback(snapshot,0,r=>{try{Check(!r.hasError,label+" snapshot readback");if(r.hasError)return;var data=r.GetData<float>();Check(data.Length==expectedW*expectedH,label+" NPOT full snapshot extent");for(int y=0;y<expectedH;y++)for(int x=0;x<expectedW;x++){float want=kind==2?far:values[y*w+x],got=data[y*expectedW+x];Check(float.IsNaN(want)?float.IsNaN(got):want==got,label+" retained pixel "+x+","+y);}}catch(Exception e){Check(false,label+" snapshot "+e);}finally{Finish();}});
    foreach(int cadence in new[]{1,2,3,4})foreach(bool strided in new[]{false,true})
    {
        int n=cadence,groups=(words+31)/32,slices=Math.Min(n,groups);var previous=Buffer(words+1,4);var initial=new uint[words+1];uint prior=(uint)++token;initial[0]=prior;previous.SetData(initial);var written=new bool[words];
        for(int cycle=0;cycle<2;cycle++)for(int slice=0;slice<slices;slice++)
        {
            int stride=strided?slices:1,first=strided?slice*32:groups*slice/slices*32,end=Math.Min(words,groups*(slice+1)/slices*32),length=0;
            if(strided){for(int group=slice;group<groups;group+=slices)length+=Math.Min(32,words-group*32);}else length=end-first;
            int masks=(length+31)/32,maskOffset=4+length;int Global(int local)=>first+(local/32)*32*stride+(local&31);
            uint result=(uint)(token+=3),predecessor=prior;var wasWritten=(bool[])written.Clone();
            var compact=Buffer(maskOffset+1+masks,4);var poison=Enumerable.Repeat(uint.MaxValue,maskOffset+1+masks).ToArray();compact.SetData(poison);
            cb.SetComputeIntParam(shader,"RangeFirstWord",first);cb.SetComputeIntParam(shader,"RangeWordCount",length);cb.SetComputeIntParam(shader,"RangeGroupStride",stride);cb.SetComputeIntParam(shader,"ResultToken",(int)result);
            int range=shader.FindKernel("TestCompactRange");Query(range,compact,snapshot);cb.DispatchCompute(shader,range,(length*4+63)/64,1,1);
            int mark=shader.FindKernel("MarkChangedWordsRange");cb.SetComputeIntParam(shader,"DirtyMaskOffset",maskOffset);cb.SetComputeBufferParam(shader,mark,"Compact",compact);cb.SetComputeBufferParam(shader,mark,"PreviousVisibility",previous);cb.DispatchCompute(shader,mark,masks,1,1);
            uint[] received=null;string packetLabel=label+" N="+n+" stride="+stride+" cycle="+cycle+" slice="+slice;
            Read(compact,data=>received=data,packetLabel);
            finalChecks.Add(()=>
            {
                Check(received!=null&&frozen!=null,packetLabel+" available");if(received==null||frozen==null)return;
                Check(received.Length==maskOffset+1+masks,packetLabel+" local payload extent");
                Check(received[0]==frozen[0]&&received[1]==frozen[1]&&received[2]==frozen[2]&&received[3]==result,packetLabel+" source metadata and unique result token");
                Check(received[maskOffset]==predecessor,packetLabel+" global predecessor including skipped token numbers");
                var expected=new uint[masks];for(int local=0;local<length;local++){int word=Global(local);uint want=frozen[4+word];Check(received[4+local]==want,packetLabel+" ALL classification bytes word="+word);if(Dirty(want,wasWritten[word]?want:0u))expected[local/32]|=1u<<(local&31);}
                for(int m=0;m<masks;m++)Check(received[maskOffset+1+m]==expected[m],packetLabel+" exact zero/tail mask "+m);
            });
            for(int local=0;local<length;local++)written[Global(local)]=true;prior=result;
        }
        uint finalToken=prior;uint[] finalPrevious=null;Read(previous,data=>finalPrevious=data,label+" final global baseline N="+n);
        finalChecks.Add(()=>{Check(finalPrevious!=null&&frozen!=null,label+" previous available");if(finalPrevious==null||frozen==null)return;Check(finalPrevious[0]==finalToken,label+" global final token");for(int word=0;word<words;word++)Check(finalPrevious[1+word]==frozen[4+word],label+" global word "+word);});
    }
    // ResultToken must never authenticate the captured depth. A stale fixed
    // SourceToken fails every live lane open, while preserving dispatch identity.
    {
        uint result=(uint)++token;var mismatch=Buffer(4+words,4);mismatch.SetData(new uint[4+words]);
        cb.SetComputeIntParam(shader,"SourceToken",sourceToken+7);cb.SetComputeIntParam(shader,"ResultToken",(int)result);cb.SetComputeIntParam(shader,"RangeFirstWord",0);cb.SetComputeIntParam(shader,"RangeWordCount",words);cb.SetComputeIntParam(shader,"RangeGroupStride",1);
        int k=shader.FindKernel("TestCompactRange");Query(k,mismatch,snapshot);cb.DispatchCompute(shader,k,(words*4+63)/64,1,1);
        Read(mismatch,data=>{Check(data[2]!=0,label+" mismatched SourceToken invalidates snapshot header/cycle proof");Check(data[3]==result,label+" mismatched source retains unique result");for(int i=0;i<boxCount;i++)Check(((data[4+i/4]>>((i&3)*8))&255u)==122u,label+" fixed SourceToken guard "+i);},label+" mismatched source");
        cb.SetComputeIntParam(shader,"SourceToken",sourceToken);
    }
}
// A real range-mark reason-only chain, including a submitted-but-unconsumed
// intermediate result. Local words update at global word32, not word0.
{
    var previous=Buffer(66,4);var init=new uint[66];init[0]=100;init[1]=0x03020100;init[33]=1;previous.SetData(init);uint prior=100,cpuToken=100;int sequence=0;
    foreach(uint raw in new uint[]{133,1,133,0})
    {
        uint result=(uint)++token,pred=prior,decodedPredecessor=cpuToken;bool skipped=sequence++==1;var compact=Buffer(7,4);compact.SetData(new uint[]{65,49,0,result,raw,uint.MaxValue,uint.MaxValue});
        int k=shader.FindKernel("MarkChangedWordsRange");cb.SetComputeIntParam(shader,"RangeFirstWord",32);cb.SetComputeIntParam(shader,"RangeWordCount",1);cb.SetComputeIntParam(shader,"RangeGroupStride",1);cb.SetComputeIntParam(shader,"DirtyMaskOffset",5);cb.SetComputeIntParam(shader,"ResultToken",(int)result);cb.SetComputeBufferParam(shader,k,"Compact",compact);cb.SetComputeBufferParam(shader,k,"PreviousVisibility",previous);cb.DispatchCompute(shader,k,1,1,1);
        Read(compact,data=>{Check(data[3]==result&&data[4]==raw&&data[5]==pred&&data[6]==1,"reason33 global range chain "+result);if(!skipped&&pred!=decodedPredecessor)Check(data[5]!=decodedPredecessor,"submitted-but-unconsumed packet exposes actual predecessor gap");},"reason chain");prior=result;if(!skipped)cpuToken=result;
    }
    Read(previous,data=>Check(data[1]==0x03020100&&data[33]==0&&data[0]==prior,"range mark preserves unrelated global words"),"reason global previous");
}
try{Graphics.ExecuteCommandBuffer(cb);submitted=true;}finally{cb.Release();}if(remaining==0)Cleanup();
return "Submitted staged snapshot GPU fixture; "+state["expectedCallbacks"]+" callbacks pending. Imported current source into isolated Editor folder; no runtime settings changed.";
