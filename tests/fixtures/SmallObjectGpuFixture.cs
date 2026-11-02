// Standalone bounded packaged-compute fixture. No camera hooks or runtime changes.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const string key="FuckThisCulling.SmallObjectGpu019";
if(AppDomain.CurrentDomain.GetData(key)!=null)throw new Exception("Fixture already submitted; inspect before rerunning");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var bundle=AssetBundle.LoadFromFile("@@ASSETS@@/fuckthisculling");if(bundle==null)throw new Exception("Bundle unavailable");
var shader=bundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");
if(shader==null){bundle.Unload(true);throw new Exception("Packaged compute unavailable");}
var names=new[]{"farTinyTagged","nearTinyTagged","farTinyUntagged","farLargeTagged","nearCrossing","insideCamera","behindCamera","invalidBounds"};
var centers=new[]{new Vector3(0,0,-120),new Vector3(0,0,-80),new Vector3(0,0,-120),new Vector3(0,0,-120),new Vector3(0,0,-.1f),Vector3.zero,new Vector3(0,0,1),new Vector3(float.NaN,0,-120)};
var extents=new[]{.05f,.05f,.05f,50f,.05f,1f,.05f,.05f};
var boxType=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine").GetNestedType("Box",BindingFlags.NonPublic);
var boxes=Array.CreateInstance(boxType,names.Length);
for(int i=0;i<names.Length;i++){
    var box=Activator.CreateInstance(boxType);
    boxType.GetField("center",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,centers[i]);
    boxType.GetField("extent",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,Vector3.one*extents[i]);
    boxType.GetField("valid",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,1u);
    boxType.GetField("tag",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(box,i==2?0u:256u);
    boxes.SetValue(box,i);
}
var buffers=new List<ComputeBuffer>();var ib=new ComputeBuffer(names.Length,32);ib.SetData(boxes);buffers.Add(ib);
var heldMask=new ComputeBuffer(1,4);heldMask.SetData(new uint[1]);buffers.Add(heldMask);
var boxAxes=new ComputeBuffer(names.Length,48);buffers.Add(boxAxes);
var background=new RenderTexture(65,37,0,RenderTextureFormat.RFloat){enableRandomWrite=true};background.Create();
var projection=GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60,65f/37,.1f,200),false);
var state=new Dictionary<string,object>{{"status","pending"},{"checks",0},{"errors",0},{"callbacks",0},{"version",assembly.GetName().Version.ToString()}};
var failures=new List<string>();AppDomain.CurrentDomain.SetData(key,state);int remaining=8;
Action<bool,string> check=(okay,label)=>{state["checks"]=(int)state["checks"]+1;if(!okay){state["errors"]=(int)state["errors"]+1;failures.Add(label);}};
Action finish=()=>{
    state["callbacks"]=(int)state["callbacks"]+1;if(--remaining!=0)return;
    foreach(var b in buffers)b.Release();background.Release();Object.DestroyImmediate(background);bundle.Unload(true);
    state["status"]=(int)state["errors"]==0?"PASS":"FAIL";
    System.IO.Directory.CreateDirectory("@@OUT@@");
    System.IO.File.WriteAllText("@@OUT@@/small-object-gpu-fixture.txt","SMALL_OBJECT_GPU_FIXTURE_"+state["status"]+" version="+state["version"]+" checks="+state["checks"]+" errors="+state["errors"]+" callbacks="+state["callbacks"]+"; packaged compute, eight cases, both Z conventions, distance 100/0, full state/reason and compact header/lanes; all-background 65x37 H0..H12, LevelCount=1; buffers retired. Synthetic fixture only, no live visual or performance acceptance.\n"+string.Join("\n",failures));
};
var cb=new UnityEngine.Rendering.CommandBuffer{name="HiZ small-object 0.1.6 fixture"};
cb.SetComputeIntParam(shader,"HeldMaskValid",0);cb.SetComputeFloatParam(shader,"HeldGlimpseMaxArea",0f);
cb.SetComputeIntParam(shader,"OrientedBoxes",0);
cb.SetComputeFloatParam(shader,"DecalVisibleSharePercent",0);cb.SetComputeFloatParam(shader,"DecalMinimumDistanceMetres",50);
for(int reverse=0;reverse<2;reverse++)for(int enabled=0;enabled<2;enabled++){
    int rev=reverse,on=enabled,token=1600+reverse*2+enabled;
    string label="z="+rev+" distance="+(on==1?100:0);
    uint[] expectedStates={on==1?1u:0u,0,0,0,2,2,3,2};
    // State 0 over the all-background source with LevelCount 1 and no refinements enabled: 23 (coarse only), still sampling the hierarchy.
    uint[] expectedReasons={on==1?31u:23u,23,23,23,3,2,10,4};
    var info=new ComputeBuffer(4,4);info.SetData(new uint[]{65,37,0,(uint)token});buffers.Add(info);
    var full=new ComputeBuffer(names.Length,48);buffers.Add(full);var compact=new ComputeBuffer(4+(names.Length+3)/4,4);buffers.Add(compact);
    cb.SetRenderTarget(background);cb.ClearRenderTarget(false,true,new Color(rev==1?0:1,0,0,0));
    var p=projection;if((rev==1)!=SystemInfo.usesReversedZBuffer)p.SetRow(2,p.GetRow(3)-p.GetRow(2));
    cb.SetComputeIntParam(shader,"DetailMode",0);cb.SetComputeMatrixParam(shader,"VP",p);cb.SetComputeVectorParam(shader,"CameraPosition",Vector3.zero);cb.SetComputeFloatParam(shader,"NearPlane",.1f);cb.SetComputeFloatParam(shader,"DepthBias",.00001f);
    cb.SetComputeFloatParam(shader,"SmallCullDistance",on==1?100:0);cb.SetComputeIntParam(shader,"Reversed",rev);cb.SetComputeIntParam(shader,"SourceToken",token);cb.SetComputeIntParam(shader,"TopOrigin",0);
    cb.SetComputeIntParams(shader,"FullSize",65,37);cb.SetComputeIntParam(shader,"BoxCount",names.Length);cb.SetComputeIntParam(shader,"LevelCount",1);
    foreach(string kernel in new[]{"TestBounds","TestCompact"}){
        int k=shader.FindKernel(kernel);cb.SetComputeTextureParam(shader,k,"FullDepth",background);cb.SetComputeBufferParam(shader,k,"Boxes",ib);cb.SetComputeBufferParam(shader,k,"BoxAxes",boxAxes);
        cb.SetComputeTextureParam(shader,k,"ActorMask",Texture2D.blackTexture);
        cb.SetComputeBufferParam(shader,k,"HeldMask",heldMask);
        for(int i=0;i<13;i++)cb.SetComputeTextureParam(shader,k,"H"+i,background);
        if(kernel=="TestBounds")cb.SetComputeBufferParam(shader,k,"Results",full);
        else{cb.SetComputeBufferParam(shader,k,"DepthInfo",info);cb.SetComputeBufferParam(shader,k,"Compact",compact);}
        cb.DispatchCompute(shader,k,1,1,1);
    }
    // Four batches, each with full + compact async readback. Keep all resources until all callbacks finish.
    cb.RequestAsyncReadback(full,request=>{
        try{
            check(!request.hasError,label+" full readback");if(request.hasError)return;
            var data=request.GetData<uint>();check(data.Length==names.Length*12,label+" full length");
            for(int i=0;i<names.Length;i++){
                check(data[i*12]==expectedStates[i],label+" "+names[i]+" full state");
                check(data[i*12+3]==expectedReasons[i],label+" "+names[i]+" full reason");
                // Distance-removal and guards must not sample the depth hierarchy.
                if(expectedReasons[i]!=23u)check(data[i*12+2]==0,label+" "+names[i]+" no depth reads");
                else check(data[i*12+2]>0,label+" "+names[i]+" background sampled");
            }
        }catch(Exception ex){check(false,label+" full exception "+ex);}finally{finish();}
    });
    cb.RequestAsyncReadback(compact,request=>{
        try{
            check(!request.hasError,label+" compact readback");if(request.hasError)return;
            var data=request.GetData<uint>();check(data.Length==6,label+" compact length");
            check(data[0]==65&&data[1]==37&&data[2]==0&&data[3]==(uint)token,label+" compact metadata");
            for(int i=0;i<names.Length;i++){
                uint lane=(data[4+i/4]>>((i%4)*8))&255u;
                check((lane&3u)==expectedStates[i],label+" "+names[i]+" compact state");
                check((lane>>2)==expectedReasons[i],label+" "+names[i]+" compact reason");
            }
        }catch(Exception ex){check(false,label+" compact exception "+ex);}finally{finish();}
    });
}
Graphics.ExecuteCommandBuffer(cb);cb.Release();return "Submitted bounded small-object GPU fixture: four batches, eight async readbacks pending. No live camera changes.";
