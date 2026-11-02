// Bridge snippet, not a compiled Unity component. Run AFTER the final DLL/bundle
// build, in the primary's EXCLUSIVE serialized device lane with NO other GPU
// captures in flight. This fixture alone waits for readbacks; runtime never does.
// No Play, scene stepping, Camera.Render, engine constructor/hooks, or GPU timing.
const string root="@@REPO@@";
const string key="FuckThisCulling.StagedRuntimeGpuFixture";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
var previousState=AppDomain.CurrentDomain.GetData(key) as Dictionary<string,object>;
if(previousState!=null&&(string)previousState["status"]=="running")throw new Exception("Prior runtime GPU fixture still owns resources");
string evidence="@@OUT@@/staged-runtime-gpu-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff",System.Globalization.CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N");
System.IO.Directory.CreateDirectory(evidence);
var state=new Dictionary<string,object>{{"status","running"},{"evidence",evidence},{"checks",0},{"runtimeCallbacks",0},{"referenceCallbacks",0},{"runtimeReadbackBytes",0L}};
AppDomain.CurrentDomain.SetData(key,state);
bool paused=EditorApplication.isPaused;var active=RenderTexture.active;
var culture=System.Threading.Thread.CurrentThread.CurrentCulture;var uiCulture=System.Threading.Thread.CurrentThread.CurrentUICulture;
var buffers=new List<ComputeBuffer>();var targets=new List<RenderTexture>();var commands=new List<UnityEngine.Rendering.CommandBuffer>();var objects=new List<GameObject>();
var engines=new List<object>();var rows=new List<string>{"N,gpuChanges,cycle,slice,token,sourceToken,sourceFrame,dispatchObservedFrame,callbackObservedFrame,sourceAgeFrames,firstWord,wordCount,groupStride,payloadWords,actualReadbackBytes"};
var summaries=new List<string>();AssetBundle bundle=null;Exception failure=null;string result=null;
void Check(bool okay,string label){state["checks"]=(int)state["checks"]+1;if(!okay)throw new Exception("Staged runtime GPU: "+label);}
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v){var f=o.GetType().GetField(n,flags);if(f==null)throw new MissingFieldException(o.GetType().FullName,n);f.SetValue(o,v);}
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
object Call(object o,string n,params object[] args)=>o.GetType().GetMethod(n,flags).Invoke(o,args);
string Hash(byte[] bytes){using(var h=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
void SaveWords(string name,uint[] words){using(var w=new System.IO.BinaryWriter(System.IO.File.Create(evidence+"/"+name+".uint32le")))foreach(uint word in words)w.Write(word);}
RenderTexture Target(int w,int h,string name)
{
    var t=new RenderTexture(w,h,0,RenderTextureFormat.RFloat,RenderTextureReadWrite.Linear){name=name,enableRandomWrite=true,filterMode=FilterMode.Point,hideFlags=HideFlags.HideAndDontSave};targets.Add(t);Check(t.Create(),"owned RFloat allocation "+name);return t;
}
ComputeBuffer Buffer(int count,int stride){var b=new ComputeBuffer(count,stride);buffers.Add(b);return b;}
UnityEngine.Rendering.CommandBuffer Commands(string name){var c=new UnityEngine.Rendering.CommandBuffer{name=name};commands.Add(c);return c;}
// Deliberately synchronous and fixture-only. WaitAllRequests is legal ONLY under
// the exclusive-lane precondition above. It delivers callbacks before inspection
// and, also in finally, before freeing anything a callback could still access.
void Execute(UnityEngine.Rendering.CommandBuffer c){Graphics.ExecuteCommandBuffer(c);UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();}
uint[] Capture(UnityEngine.Rendering.CommandBuffer c,ComputeBuffer b,string label)
{
    uint[] data=null;Exception error=null;bool done=false;
    c.RequestAsyncReadback(b,r=>{try{if(r.hasError)throw new Exception(label+" readback error");data=r.GetData<uint>().ToArray();}catch(Exception ex){error=ex;}finally{done=true;state["referenceCallbacks"]=(int)state["referenceCallbacks"]+1;}});
    Execute(c);Check(done&&error==null&&data!=null,label+" owned completion "+error);return data;
}
try
{
    EditorApplication.isPaused=true;System.Threading.Thread.CurrentThread.CurrentCulture=System.Globalization.CultureInfo.InvariantCulture;System.Threading.Thread.CurrentThread.CurrentUICulture=System.Globalization.CultureInfo.InvariantCulture;
    Check(SystemInfo.graphicsDeviceType==UnityEngine.Rendering.GraphicsDeviceType.Direct3D11&&SystemInfo.supportsComputeShaders&&SystemInfo.supportsAsyncGPUReadback,"D3D11 compute/async readback prerequisite");
    Check(SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RFloat),"RFloat prerequisite");
    // Never reuse/unload a foreign bundle. Hash exactly the bytes passed to Load.
    Check(!AssetBundle.GetAllLoadedAssetBundles().Any(b=>b.name=="fuckthisculling"),"fuckthisculling must not already be loaded by another owner");
    byte[] dllBytes=System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"),bundleBytes=System.IO.File.ReadAllBytes("@@ASSETS@@/fuckthisculling");
    Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
    var assembly=Assembly.Load(dllBytes);var et=assembly.GetType("FuckThisCulling.VisibilityEngine",true);var ht=assembly.GetType("FuckThisCulling.Plugin",true);
    var st=et.GetNestedType("Slot",BindingFlags.NonPublic);var bt=et.GetNestedType("Box",BindingFlags.NonPublic);var entryType=et.GetNestedType("Entry",BindingFlags.NonPublic);
    var pluginIdentity=ht.GetCustomAttributes(false).Single(a=>a.GetType().FullName=="BepInEx.BepInPlugin");Check(((Version)pluginIdentity.GetType().GetProperty("Version").GetValue(pluginIdentity,null)).ToString(3)==assembly.GetName().Version.ToString(3),"BepInPlugin and AssemblyName versions agree");
    Check(System.Runtime.InteropServices.Marshal.SizeOf(bt)==32,"runtime Box ABI32");
    Check(et.GetMethod("RecordQueryCommands",flags)!=null,"real runtime binding seam present");
    bundle=AssetBundle.LoadFromMemory(bundleBytes);Check(bundle!=null,"built Assets/fuckthisculling bundle load");
    var shader=bundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");
    foreach(string kernel in new[]{"FixtureDepth","CopyDepth","CopyDepthSnapshot","ReduceDepth","TestCompact","TestCompactRange","MarkChangedWords","MarkChangedWordsRange"})Check(shader!=null&&shader.HasKernel(kernel),"BUILT bundle HasKernel "+kernel);
    var heldMask=Buffer(1,4);heldMask.SetData(new uint[1]);
    state["dllSha256"]=Hash(dllBytes);state["bundleSha256"]=Hash(bundleBytes);state["assemblyMvid"]=assembly.ManifestModule.ModuleVersionId.ToString();
    System.IO.File.WriteAllText(evidence+"/identity.txt","assembly="+assembly.FullName+"\nmvid="+state["assemblyMvid"]+"\ndllSha256="+state["dllSha256"]+"\nbundleSha256="+state["bundleSha256"]+"\nbundle="+bundle.name+"\ncompute="+shader.name+"\ndevice="+SystemInfo.graphicsDeviceName+"\napi="+SystemInfo.graphicsDeviceType+"\nreversedZ="+SystemInfo.usesReversedZBuffer+"\nexclusiveDeviceLaneRequired=true\n");
    var cfg=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("BepInEx.Configuration.ConfigEntry`1")).First(t=>t!=null);
    object Config<T>(T value){var c=Empty(cfg.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
    const int width=65,height=49,count=517,packedWords=(count+3)/4,compactWords=4+packedWords;
    const uint poison=0xa5a5a5a5u;
    bool reversed=SystemInfo.usesReversedZBuffer;float far=reversed?0f:1f;
    var nativeRoot=new GameObject("HiZ staged runtime fixture "+Guid.NewGuid().ToString("N")){hideFlags=HideFlags.HideAndDontSave};objects.Add(nativeRoot);nativeRoot.SetActive(false);
    var cameraObject=new GameObject("Owned synthetic snapshot camera"){hideFlags=HideFlags.HideAndDontSave};objects.Add(cameraObject);var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;
    var renderers=new MeshRenderer[count];
    // Native registry identities with no primitive mesh/material duplication, no
    // candidate discovery, no real rendering. Only boxes enter the query shader.
    for(int i=0;i<count;i++){var go=new GameObject("Owned query entry "+i){hideFlags=HideFlags.HideAndDontSave};go.transform.SetParent(nativeRoot.transform,false);renderers[i]=go.AddComponent<MeshRenderer>();}
    void ResetCamera(){camera.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);camera.nearClipPlane=.1f;camera.farClipPlane=100f;camera.fieldOfView=60f;camera.aspect=(float)width/height;camera.ResetWorldToCameraMatrix();camera.ResetProjectionMatrix();camera.nonJitteredProjectionMatrix=camera.projectionMatrix;}
    ResetCamera();var originalGpuProjection=GL.GetGPUProjectionMatrix(camera.projectionMatrix,false);var originalVP=originalGpuProjection*camera.worldToCameraMatrix;
    var originalDepthProjection=new Vector4(-originalGpuProjection.m22,originalGpuProjection.m23,-originalGpuProjection.m32,originalGpuProjection.m33);
    var depthTermsMethod=et.GetMethod("DepthProjectionTerms",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic);
    Check((Vector4)depthTermsMethod.Invoke(null,new object[]{originalGpuProjection})==originalDepthProjection,"runtime extraction retains actual GPU depth-only coefficients");
    foreach(int component in new[]{2,6,3,7}) // m20, m21, m30, m31: clip z/w depending on view x/y.
    {
        var unsupported=originalGpuProjection;unsupported[component]=.25f;
        Check((Vector4)depthTermsMethod.Invoke(null,new object[]{unsupported})==Vector4.zero,"runtime extraction disables cap for unsupported depth projection component "+component);
    }
    float boxDepth=originalVP.MultiplyPoint(new Vector3(0,0,3)).z;var inverse=originalVP.inverse;
    Vector3 Point(float u,float v)=>inverse.MultiplyPoint(new Vector3(u*2-1,v*2-1,boxDepth));
    var extent=new Vector3(2f*3/(width*Mathf.Abs(originalVP.m00)),2f*3/(height*Mathf.Abs(originalVP.m11)),.001f);
    int holeX=width/3,holeY=height/4;var boxes=Array.CreateInstance(bt,count);
    // Visible lanes now carry why-visible reasons: lane 2 (sky) = 29 tiny-hole visible (116), lane 6 (tree tag skips the detail-hole scan; level-0 coarse, no exact refinement) = 23 coarse only (92).
    byte[] canonical={133,1,116,6,18,51,92,90};
    for(int i=0;i<count;i++)
    {
        var box=Activator.CreateInstance(bt);var center=Point((holeX+.5f)/width,(holeY+.5f)/height);uint valid=1,tag=0;
        switch(i%8){case 1:center=Point(.15f,.3f);break;case 2:center=Point(.9f,.9f);break;case 3:valid=0;break;case 4:center.x=float.NaN;break;case 5:center=Point(2f,.5f);break;case 6:tag=1;break;case 7:valid=22;break;}
        Set(box,"center",center);Set(box,"extent",extent);Set(box,"valid",valid);Set(box,"tag",tag);boxes.SetValue(box,i);
    }
    var source=Target(width,height,"Owned ORIGINAL synthetic RFloat source");var initialFullDepth=Target(width,height,"Owned immutable reference full depth");
    var setup=Commands("Owned synthetic depth reset");int fixture=shader.FindKernel("FixtureDepth");
    void ResetDepth(){setup.Clear();setup.SetComputeIntParam(shader,"Reversed",reversed?1:0);setup.SetComputeIntParams(shader,"DestinationSize",width,height);setup.SetComputeTextureParam(shader,fixture,"Destination",source);setup.DispatchCompute(shader,fixture,(width+7)/8,(height+7)/8,1);setup.CopyTexture(source,initialFullDepth);Execute(setup);}
    void MutateSourceAndCamera(){setup.Clear();setup.SetRenderTarget(source);setup.ClearRenderTarget(false,true,new Color(far,far,far,far));Execute(setup);camera.transform.SetPositionAndRotation(new Vector3(20,5,0),Quaternion.Euler(5,90,0));camera.fieldOfView=35;camera.nearClipPlane=.3f;camera.nonJitteredProjectionMatrix=camera.projectionMatrix;}
    object Engine(int interval,bool changes)
    {
        var host=Empty(ht);Set(host,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode"),"D"));Set(host,"DepthBias",Config(.00001f));Set(host,"CoverJitterCycle",Config(false));Set(host,"debugSetting",Config(false));
        Set(host,"DepthBiasMaxMetres",Config(.25f));
        var e=Empty(et);engines.Add(e);Set(e,"host",host);Set(e,"camera",camera);Set(e,"shader",shader);Set(e,"pc",Activator.CreateInstance(assembly.GetType("FuckThisCulling.PcGeometryGate"),true));
        foreach(string name in new[]{"entries","owned","desired","retry","waiting","levels","rendererIndex","ownerEntries","scanSeen","dynamicEntries","dirtyBounds","freeDynamicEntries","ownerQueue","queuedOwners","retiredOwners","activationDeadline","siblingShadows"})
        {var f=et.GetField(name,flags);if(f!=null)f.SetValue(e,Activator.CreateInstance(f.FieldType));}
        foreach(string name in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(e,name,new int[3]);
        Set(e,"generation",1);Set(e,"width",width);Set(e,"height",height);Set(e,"mask",camera.cullingMask);Set(e,"pendingHead",-1);Set(e,"pendingTail",-1);Set(e,"confirmationHead",-1);Set(e,"confirmationTail",-1);Set(e,"consumedCycle",-1);Set(e,"lastConsumed",-1);Set(e,"lastSubmissionFrame",-1);Set(e,"lastDecodedToken",-1);Set(e,"admissionToken",-1);
        Set(e,"sourceSize",new int[2]);Set(e,"destSize",new int[2]);Set(e,"fullSize",new int[2]);Set(e,"snapshot",Activator.CreateInstance(st,true));Set(e,"boxes",boxes);Set(e,"queryInterval",interval);Set(e,"stagedPath",interval>1);Set(e,"gpuChanges",changes);Set(e,"compactWords",compactWords);int words=compactWords+(changes?1+(packedWords+31)/32:0);Set(e,"words",words);Set(e,"dirtyMaskWords",(packedWords+31)/32);
        Set(e,"detailMode",2);Set(e,"detailOutputSize",new Vector2(width,height));Set(e,"detailDistance",0f);Set(e,"detailDiameter",0f);Set(e,"detailVisibleArea",1f);Set(e,"boxScale",1f);Set(e,"boxPadding",0f);Set(e,"staticBoxPadding",0f);Set(e,"depthMapping",false);
        Set(e,"depthBiasMaxMetres",.25f); // Constructor-free seam explicitly supplies the startup-captured cap.
        var entries=(System.Collections.IList)Get(e,"entries");for(int i=0;i<count;i++){var entry=Activator.CreateInstance(entryType,true);Set(entry,"renderer",renderers[i]);entries.Add(entry);}
        var input=Buffer(count,32);input.SetData(boxes);Set(e,"bounds",input);var info=Buffer(4,4);info.SetData(new uint[4]);Set(e,"info",info);
        Set(e,"orientedBounds",false);Set(e,"boxAxes",Array.CreateInstance(et.GetNestedType("BoxAxes",BindingFlags.NonPublic),count));Set(e,"axesBounds",Buffer(count,48));
        // Keep held storage absent: the real dispatch path must lazily create it,
        // even though this constructor-free seam bypasses GPU initialization.
        Check(Get(e,"heldMask")==null&&Get(e,"heldBits")==null,"held mask starts absent at reflection storage seam");
        if(changes){var previous=Buffer(packedWords+1,4);previous.SetData(new uint[packedWords+1]);Set(e,"previousVisibility",previous);Set(e,"changeKernel",shader.FindKernel("MarkChangedWords"));}
        var levels=(System.Collections.IList)Get(e,"levels");int w=width,h=height;do{w=(w+1)/2;h=(h+1)/2;levels.Add(Target(w,h,"Owned runtime cached mip"));}while(w>1||h>1);
        Set(e,"copyKernel",shader.FindKernel("CopyDepth"));Set(e,"reduceKernel",shader.FindKernel("ReduceDepth"));Set(e,"queryKernel",shader.FindKernel("TestCompact"));Set(e,"renderCommands",Commands("ACTUAL runtime RecordQueryCommands"));
        var slots=Array.CreateInstance(st,3);
        for(int i=0;i<3;i++){var slot=Activator.CreateInstance(st,true);Set(slot,"buffer",Buffer(words,4));Set(slot,"data",new uint[words]);slots.SetValue(slot,i);}Set(e,"slots",slots);
        return e;
    }
    uint[] Reference(object e,object snapshot,Texture full,Matrix4x4 query,Matrix4x4 raster,Vector3 position,float near,Vector4 depthProjection,string label)
    {
        var c=Commands(label);var output=Buffer(compactWords,4);output.SetData(Enumerable.Repeat(poison,compactWords).ToArray());int k=shader.FindKernel("TestCompact");var levels=(System.Collections.IList)Get(e,"levels");
        c.SetComputeIntParam(shader,"Reversed",reversed?1:0);c.SetComputeIntParam(shader,"SourceToken",(int)Get(snapshot,"sourceCycleToken"));c.SetComputeIntParams(shader,"FullSize",width,height);c.SetComputeIntParam(shader,"BoxCount",count);c.SetComputeIntParam(shader,"LevelCount",levels.Count);c.SetComputeIntParam(shader,"TopOrigin",(bool)Get(snapshot,"flipY")?1:0);
        c.SetComputeMatrixParam(shader,"VP",query);c.SetComputeMatrixParam(shader,"RasterVP",raster);c.SetComputeVectorParam(shader,"CameraPosition",position);c.SetComputeFloatParam(shader,"NearPlane",near);c.SetComputeFloatParam(shader,"DepthBias",(float)Get(snapshot,"sourceBias"));c.SetComputeFloatParam(shader,"SmallCullDistance",0);
        c.SetComputeFloatParam(shader,"DepthBiasMaxMetres",(float)Get(e,"depthBiasMaxMetres"));c.SetComputeVectorParam(shader,"DepthProjection",depthProjection);
        c.SetComputeIntParam(shader,"DetailMode",2);c.SetComputeVectorParam(shader,"DetailOutputSize",new Vector4(width,height,0,0));c.SetComputeFloatParam(shader,"DetailMinDistance",0);c.SetComputeFloatParam(shader,"DetailMaxDiameter",0);c.SetComputeFloatParam(shader,"DetailMaxVisibleArea",1);c.SetComputeFloatParam(shader,"DetailBoundsScale",1);c.SetComputeFloatParam(shader,"DetailBoundsPadding",0);c.SetComputeFloatParam(shader,"DetailStaticBoundsPadding",0);
        c.SetComputeBufferParam(shader,k,"HeldMask",heldMask);c.SetComputeIntParam(shader,"HeldMaskValid",0);c.SetComputeFloatParam(shader,"HeldGlimpseMaxArea",0f);
        c.SetComputeBufferParam(shader,k,"BoxAxes",(ComputeBuffer)Get(e,"axesBounds"));c.SetComputeIntParam(shader,"OrientedBoxes",0);
        c.SetComputeFloatParam(shader,"DecalVisibleSharePercent",0);c.SetComputeFloatParam(shader,"DecalMinimumDistanceMetres",50);
        c.SetComputeBufferParam(shader,k,"Boxes",(ComputeBuffer)Get(e,"bounds"));c.SetComputeBufferParam(shader,k,"DepthInfo",(ComputeBuffer)Get(e,"info"));c.SetComputeBufferParam(shader,k,"Compact",output);c.SetComputeTextureParam(shader,k,"FullDepth",full);
        c.SetComputeTextureParam(shader,k,"ActorMask",Texture2D.blackTexture);
        for(int i=0;i<13;i++)c.SetComputeTextureParam(shader,k,"H"+i,(RenderTexture)levels[Math.Min(i,levels.Count-1)]);
        c.DispatchCompute(shader,k,(packedWords*4+63)/64,1,1);var data=Capture(c,output,label);SaveWords(label,data);return data;
    }
    bool Dirty(uint a,uint b){if(((a^b)&0x03030303u)!=0)return true;for(int q=0;q<4;q++){uint x=(a>>(q*8))&255u,y=(b>>(q*8))&255u;if(x!=y&&(x>>2==33||y>>2==33))return true;}return false;}
    foreach(bool changes in new[]{false,true})foreach(int interval in new[]{1,2,3,4})
    {
        ResetCamera();var e=Engine(interval,changes);var slots=(Array)Get(e,"slots");var priorWords=new uint[packedWords];uint priorToken=0;int lastSource=0;
        for(int cycle=0;cycle<2;cycle++)
        {
            ResetCamera();ResetDepth();Set(Get(e,"host"),"DepthBias",Config(.00001f));int slices=interval;var seen=new bool[packedWords];var seenEntries=new bool[count];int covered=0,coveredEntries=0;long actualBytes=0;int expectedPayloadWords=0;uint[] baseline=null;object captured=null;int sourceToken=0,sourceFrame=0;
            string prefix="N"+interval+"-mask"+(changes?1:0)+"-cycle"+cycle;
            for(int slice=0;slice<slices;slice++)
            {
                var slot=slots.GetValue(slice%3);Set(slot,"ready",false);Set(slot,"data",Enumerable.Repeat(poison,(int)Get(e,"words")).ToArray());
                Call(e,"PrepareQuerySlot",slot);
                var snapshotDepth=Get(e,"snapshotDepth") as RenderTexture;if(snapshotDepth!=null&&!targets.Contains(snapshotDepth))targets.Add(snapshotDepth);
                int token=(int)Get(slot,"token"),first=(int)Get(slot,"firstWord"),length=(int)Get(slot,"wordCount"),stride=(int)Get(slot,"groupStride"),payload=(int)Get(slot,"payloadWords");
                if(slice==0){captured=slot;sourceToken=(int)Get(slot,"sourceCycleToken");sourceFrame=(int)Get(slot,"frame");Check(sourceToken>lastSource,"new logical source token "+prefix);lastSource=sourceToken;}
                Check((int)Get(slot,"sourceCycleToken")==sourceToken&&(int)Get(slot,"frame")==sourceFrame,"fixed source identity/age "+prefix+" slice"+slice);
                Check((int)Get(slot,"sliceIndex")==slice&&(int)Get(slot,"sliceCount")==slices&&stride==slices,"actual PrepareQuerySlot range plan");
                Check((int)Get(slot,"sourceBoxCount")==count&&(bool)Get(slot,"coverageRecorded"),"real capture source membership/coverage");
                Check((Matrix4x4)Get(slot,"sourceQueryVP")==originalVP&&(Matrix4x4)Get(slot,"sourceRasterVP")==originalVP&&(Vector3)Get(slot,"position")==Vector3.zero&&(float)Get(slot,"sourceNear")==.1f&&(float)Get(slot,"sourceBias")==.00001f,"captured camera matrices/position/near/bias, not later camera/config");
                Check((Vector4)Get(slot,"sourceDepthProjection")==originalDepthProjection,"captured exact GPU query depth coefficients, not later camera projection");
                Check((float)Get(e,"depthBiasMaxMetres")==.25f,"startup-captured cap unchanged by later live config");
                int callbackCount=0,receivedLength=0,callbackFrame=-1;uint[] received=null;Exception callbackError=null;
                Action<UnityEngine.Rendering.AsyncGPUReadbackRequest> callback=r=>
                {
                    try
                    {
                        callbackFrame=Time.frameCount;if(!r.hasError){received=r.GetData<uint>().ToArray();receivedLength=received.Length;}
                        Call(e,"Read",slot,r); // REAL production callback, including metadata gate and local copy.
                    }
                    catch(Exception ex){callbackError=ex;}
                    finally{callbackCount++;state["runtimeCallbacks"]=(int)state["runtimeCallbacks"]+1;}
                };
                var priorHeldMask=Get(e,"heldMask");var priorHeldBits=Get(e,"heldBits");
                Set(slot,"callback",callback);Call(e,"RecordQueryCommands",slot,new UnityEngine.Rendering.RenderTargetIdentifier(source));
                var runtimeHeldMask=Get(e,"heldMask") as ComputeBuffer;var runtimeHeldBits=Get(e,"heldBits") as uint[];
                Check(runtimeHeldMask!=null&&runtimeHeldMask.count>=(count+31)/32&&runtimeHeldBits!=null&&runtimeHeldBits.Length>=(count+31)/32,"REAL Record ensures capacity-sized held storage before Evaluate dispatch");
                Check(priorHeldMask==null||(ReferenceEquals(priorHeldMask,runtimeHeldMask)&&ReferenceEquals(priorHeldBits,runtimeHeldBits)),"fixed-capacity Record reuses held GPU/CPU storage without per-frame allocation");
                Set(slot,"busy",true);Set(e,"Submitted",(long)Get(e,"Submitted")+1);Call(e,"SubmittedSnapshot",slot);
                Check((bool)Get(e,"snapshotActive")== (interval>1&&slice<slices-1),"SubmittedSnapshot advances and closes actual plan");
                int dispatchFrame=Time.frameCount;Execute((UnityEngine.Rendering.CommandBuffer)Get(e,"renderCommands"));
                Check(callbackCount==1&&callbackError==null,"owned runtime callback completes exactly once "+callbackError);
                Check((bool)Get(slot,"ready")&&!(bool)Get(slot,"busy")&&!(bool)Get(e,"invalid")&&(long)Get(e,"ReadbackErrors")==0,"REAL Read accepted packet, ready and no GPU/source errors");
                Check(received!=null&&receivedLength==payload&&payload==4+length+(changes?1+(length+31)/32:0),"actual local readback length, not full buffer capacity");
                Check(received[0]==width&&received[1]==height&&received[2]==0&&received[3]==(uint)token,"actual callback authenticated header dimensions/status/result token");
                var copied=(uint[])Get(slot,"data");for(int i=0;i<payload;i++)Check(copied[i]==received[i],"REAL callback copied payload word "+i);for(int i=payload;i<copied.Length;i++)Check(copied[i]==poison,"REAL callback leaves nonlocal CPU storage untouched "+i);
                var info=(ComputeBuffer)Get(e,"info");var inspect=Commands("source metadata "+prefix+"-slice"+slice);var sourceInfo=Capture(inspect,info,"source metadata");Check(sourceInfo.Length==4&&sourceInfo[0]==width&&sourceInfo[1]==height&&sourceInfo[2]==0&&sourceInfo[3]==(uint)sourceToken,"cached DepthInfo retains ORIGINAL SourceToken, not dispatch token");
                if(slice==0)
                {
                    baseline=Reference(e,captured,initialFullDepth,(Matrix4x4)Get(captured,"sourceQueryVP"),(Matrix4x4)Get(captured,"sourceRasterVP"),(Vector3)Get(captured,"position"),(float)Get(captured,"sourceNear"),(Vector4)Get(captured,"sourceDepthProjection"),prefix+"-original-full-TestCompact");
                    Check(baseline[0]==width&&baseline[1]==height&&baseline[2]==0&&baseline[3]==(uint)sourceToken,"old full TestCompact SAME snapshot mip/source metadata");
                    for(int i=0;i<count;i++)Check((byte)(baseline[4+i/4]>>((i&3)*8))==canonical[i%8],"independent canonical reference lane "+i);
                    Check((baseline[baseline.Length-1]&0xffffff00u)==0,"reference global tail lanes zero");
                    // Mutate the ORIGINAL depth object and actual native camera,
                    // not a substitute texture. Later runtime cohorts must ignore both.
                    MutateSourceAndCamera();Set(Get(e,"host"),"DepthBias",Config(.1f));Set(Get(e,"host"),"DepthBiasMaxMetres",Config(9f));
                    var liveControl=Reference(e,captured,source,(Matrix4x4)Get(captured,"sourceQueryVP"),(Matrix4x4)Get(captured,"sourceRasterVP"),(Vector3)Get(captured,"position"),(float)Get(captured,"sourceNear"),(Vector4)Get(captured,"sourceDepthProjection"),prefix+"-mutated-FullDepth-control");
                    Check((liveControl[4]&255u)==116u&&(baseline[4]&255u)==133u,"FullDepth mutation is classification-sensitive (reason33 -> visible, tiny-hole visible reason 29)");
                    var currentGpuProjection=GL.GetGPUProjectionMatrix(camera.projectionMatrix,false);var currentVP=currentGpuProjection*camera.worldToCameraMatrix;
                    var currentDepthProjection=new Vector4(-currentGpuProjection.m22,currentGpuProjection.m23,-currentGpuProjection.m32,currentGpuProjection.m33);
                    Check(currentDepthProjection!=originalDepthProjection,"native projection mutation changes depth coefficients");
                    var cameraControl=Reference(e,captured,initialFullDepth,currentVP,currentVP,camera.transform.position,camera.nearClipPlane,currentDepthProjection,prefix+"-mutated-camera-control");
                    Check(!cameraControl.Skip(4).SequenceEqual(baseline.Skip(4)),"native camera mutation is classification-sensitive");
                }
                var expectedMasks=new uint[(length+31)/32];
                for(int local=0;local<length;local++)
                {
                    int global=first+local/32*32*stride+(local&31);Check(global>=0&&global<packedWords&&!seen[global],"exact disjoint global packed-word coverage");seen[global]=true;covered++;
                    uint want=baseline[4+global];Check(received[4+local]==want,"ALL raw bytes match original full reference "+prefix+" slice"+slice+" globalWord"+global);
                    for(int lane=0;lane<4;lane++){int index=global*4+lane;byte raw=(byte)(received[4+local]>>(lane*8));if(index<count){Check(!seenEntries[index]&&raw==canonical[index%8],"canonical per-lane classification "+index);seenEntries[index]=true;coveredEntries++;}else Check(raw==0,"global final packed tail lane zero");}
                    if(Dirty(want,priorWords[global]))expectedMasks[local/32]|=1u<<(local&31);priorWords[global]=want;
                }
                if(changes){Check(received[4+length]==priorToken,"actual GPU predecessor chain across cohorts/cycles");for(int m=0;m<expectedMasks.Length;m++)Check(received[5+length+m]==expectedMasks[m],"actual local dirty mask and tail "+m);}priorToken=(uint)token;
                int sourceAge=callbackFrame-sourceFrame;Check(sourceAge>=0&&sourceAge==callbackFrame-(int)Get(slot,"frame"),"source age explicitly from S, never refreshed per slice");
                actualBytes+=receivedLength*4L;expectedPayloadWords+=payload;state["runtimeReadbackBytes"]=(long)state["runtimeReadbackBytes"]+receivedLength*4L;
                rows.Add(string.Join(",",interval,changes?1:0,cycle,slice,token,sourceToken,sourceFrame,dispatchFrame,callbackFrame,sourceAge,first,length,stride,payload,receivedLength*4));SaveWords(prefix+"-slice"+slice,received);
            }
            Check(covered==packedWords&&seen.All(v=>v)&&coveredEntries==count&&seenEntries.All(v=>v),"N1..4 exact total disjoint coverage including 517th native entry");
            int masks=changes?(packedWords+31)/32:0;long fullBytes=(compactWords+(changes?1+masks:0))*4L;
            long expectedBytes=(packedWords+4*slices+(changes?slices+masks:0))*4L;
            Check(actualBytes==expectedBytes&&actualBytes==expectedPayloadWords*4L,"cycle readback = ONE full classification payload + exact small local headers/masks");
            Check(actualBytes-fullBytes==(slices-1)*(changes?20L:16L),"only per-cohort header/predecessor overhead, not N full payloads");if(interval>1)Check(actualBytes<interval*fullBytes,"not N full readback payloads");
            Check((int)Get(e,"cadenceQueries")==cycle+1,"SubmittedSnapshot accounts one source cadence submission, not N cohorts");
            summaries.Add(prefix+" coveredWords="+covered+" coveredNativeEntries="+coveredEntries+" runtimeBytes="+actualBytes+" fullBytes="+fullBytes+" overheadBytes="+(actualBytes-fullBytes)+"; original raw full TestCompact equivalence, local callback copy, canonical lane bytes, original SourceToken and matrices retained after actual source/camera/config mutation");
        }
        Check((long)Get(e,"Submitted")==2*interval,"fixture submission counter equals real recorded command submissions");
    }
    Check(renderers.All(r=>r!=null&&!r.forceRenderingOff),"owned native entries never suppressed/rendered by fixture");
    result="STAGED_RUNTIME_GPU_PASS checks="+state["checks"]+" runtimeCallbacks="+state["runtimeCallbacks"]+" referenceCallbacks="+state["referenceCallbacks"]+" runtimeReadbackBytes="+state["runtimeReadbackBytes"]+" evidence="+evidence;
}
catch(Exception ex){failure=ex;result="STAGED_RUNTIME_GPU_FAIL evidence="+evidence+"\n"+ex;}
finally
{
    // No callback can outlive its engine, buffers, bundle, or native objects.
    // Do NOT call engine.Dispose: it is constructor-free and never installed hooks.
    try{UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();}
    catch(Exception ex){failure=ex;result="STAGED_RUNTIME_GPU_FAIL cleanup fence evidence="+evidence+"\n"+ex;}
    try
    {
        foreach(var c in commands)c.Release();
        foreach(var e in engines)(Get(e,"heldMask") as ComputeBuffer)?.Release();
        foreach(var b in buffers)b.Release();foreach(var t in targets)if(t!=null){t.Release();Object.DestroyImmediate(t);}foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);if(bundle!=null)bundle.Unload(true);
    }
    catch(Exception ex){failure=ex;result="STAGED_RUNTIME_GPU_FAIL cleanup evidence="+evidence+"\n"+ex;}
    finally
    {
        RenderTexture.active=active;EditorApplication.isPaused=paused;System.Threading.Thread.CurrentThread.CurrentCulture=culture;System.Threading.Thread.CurrentThread.CurrentUICulture=uiCulture;
        state["status"]=failure==null?"PASS":"FAIL";state["result"]=result;
        System.IO.File.WriteAllLines(evidence+"/packets.csv",rows);
        System.IO.File.WriteAllText(evidence+"/result.txt",result+"\n"+string.Join("\n",summaries)+"\nSynthetic native/GPU correctness ONLY. Bounded-source-age metadata is intentional snapshot S, NOT a live-depth/live-frame claim. Source/dispatch/callback frame columns are observed Editor counters during serial helper calls, NOT gameplay frames or GPU/frame timings. No simulated cadence calls imply actual frame performance; native-clock/stability behavior belongs to separate fixtures. Waits are fixture-only in the exclusive device lane; no runtime waits, hooks, rendering, scene/Play changes or configuration files. Built bundle kernels, not a source-import shader.\n");
    }
}
if(failure!=null)throw new Exception(result,failure);
return result;
