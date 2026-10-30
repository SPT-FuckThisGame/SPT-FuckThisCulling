// Standalone packaged-compute fixture; one ordered submission, then mandatory fence/status.
EditorApplication.isPaused=true;
const string key="FuckThisCulling.OpticDepthProbeGpuV1";
if(AppDomain.CurrentDomain.GetData(key)!=null)throw new Exception("Inspect prior optic-depth-probe GPU fixture before rerunning");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var bundle=AssetBundle.LoadFromFile("@@ASSETS@@/fuckthisculling");if(bundle==null)throw new Exception("Packaged bundle unavailable");
var shader=bundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");
if(shader==null){bundle.Unload(true);throw new Exception("Packaged compute unavailable");}
const int width=64,height=48,gridSize=6,expectedCallbacks=8,expectedChecks=67;
var probeType=assembly.GetType("FuckThisCulling.OpticDepthProbe",true);var resultType=assembly.GetType("FuckThisCulling.OpticDepthProbeResult",true);
var instance=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;var statics=BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
var create=probeType.GetMethod("TryCreate",statics);var setPoints=probeType.GetMethod("SetPoints",instance);var buildPoints=probeType.GetMethod("BuildPoints",instance);var record=probeType.GetMethod("Record",instance);
var probes=new List<IDisposable>();var textures=new List<Texture2D>();var objects=new List<GameObject>();var failures=new List<string>();
int remaining=expectedCallbacks;
var state=new Dictionary<string,object>{{"status","pending"},{"checks",0},{"expectedChecks",expectedChecks},{"errors",0},{"callbacks",0},{"expectedCallbacks",expectedCallbacks},{"version",assembly.GetName().Version.ToString()}};
AppDomain.CurrentDomain.SetData(key,state);
void Check(bool okay,string label){state["checks"]=(int)state["checks"]+1;if(!okay){state["errors"]=(int)state["errors"]+1;failures.Add(label);}}
object Field(object result,string name)=>resultType.GetField(name,instance).GetValue(result);
void Cleanup()
{
    foreach(var probe in probes)probe.Dispose();foreach(var texture in textures)Object.DestroyImmediate(texture);foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);bundle.Unload(true);
}
void Complete()
{
    try{Cleanup();}catch(Exception error){state["errors"]=(int)state["errors"]+1;failures.Add("cleanup exception "+error);}
    if((int)state["checks"]!=expectedChecks||(int)state["callbacks"]!=expectedCallbacks){state["errors"]=(int)state["errors"]+1;failures.Add("completion counts expected "+expectedChecks+" checks/"+expectedCallbacks+" callbacks observed "+state["checks"]+"/"+state["callbacks"]);}
    state["failures"]=string.Join("\n",failures);state["status"]=(int)state["errors"]==0?"PASS":"FAIL";
    System.IO.Directory.CreateDirectory("@@OUT@@");
    System.IO.File.WriteAllText("@@OUT@@/optic-depth-probe-gpu-fixture.txt","OPTIC_DEPTH_PROBE_GPU_FIXTURE status="+state["status"]+" checks="+state["checks"]+" errors="+state["errors"]+" callbacks="+state["callbacks"]+"; packaged ProbeOrientation through production Record/Decode; Texture2D RenderTargetIdentifier sources; matching/mismatching planes, asymmetric row mapping, insufficient points and isolated BoxCollider BuildPoints; both Z conventions; all resources retired. Synthetic only, no live optic-source, visual or performance acceptance.\n"+state["failures"]);
}
void Finish(){state["callbacks"]=(int)state["callbacks"]+1;if(--remaining==0)Complete();}
object Probe(string label)
{
    var args=new object[]{shader,null};bool okay=(bool)create.Invoke(null,args);Check(okay&&args[1]!=null,label+" TryCreate packaged kernel");
    if(!okay||args[1]==null)throw new Exception(label+" probe unavailable");probes.Add((IDisposable)args[1]);return args[1];
}
Delegate Callback(Action<object> receive)
{
    var argument=System.Linq.Expressions.Expression.Parameter(resultType,"result");var body=System.Linq.Expressions.Expression.Invoke(System.Linq.Expressions.Expression.Constant(receive),System.Linq.Expressions.Expression.Convert(argument,typeof(object)));
    return System.Linq.Expressions.Expression.Lambda(record.GetParameters()[5].ParameterType,body,argument).Compile();
}
var cb=new UnityEngine.Rendering.CommandBuffer{name="HiZ optic depth probe GPU fixture"};
try
{
    Check(shader.HasKernel("ProbeOrientation"),"packaged ProbeOrientation kernel");
    if(!shader.HasKernel("ProbeOrientation"))throw new Exception("Rebuild packaged assets: ProbeOrientation unavailable");
    for(int reverse=0;reverse<2;reverse++)
    {
        bool reversed=reverse!=0;var projection=GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(30,width/(float)height,.1f,1000),false);
        // Complement only the depth row for the nonnative Z convention. For a
        // positive eye depth, independently encode raw = -P.m22 + P.m23 / eye.
        if(reversed!=SystemInfo.usesReversedZBuffer){projection.m22=-1-projection.m22;projection.m23=-projection.m23;}
        for(int scenario=0;scenario<4;scenario++)
        {
            int capturedScenario=scenario,token=51000+reverse*4+scenario,count=scenario==3?5:gridSize*gridSize;
            string label=new[]{"matchingPlane10m","mismatchingPlane20m","asymmetricRows","fivePoints"}[scenario]+" z="+reverse;
            var uv=new Vector2[count];var expected=new float[count];
            for(int i=0;i<count;i++){uv[i]=new Vector2(.1f+.8f*(i%gridSize+.5f)/gridSize,.1f+.8f*(i/gridSize+.5f)/gridSize);expected[i]=scenario==2&&uv[i].y>=.5f?20:10;}
            var values=new float[width*height];
            for(int y=0;y<height;y++)for(int x=0;x<width;x++){float eye=scenario==1||scenario==2&&y>=height/2?20:10;values[y*width+x]=-projection.m22+projection.m23/eye;}
            var source=new Texture2D(width,height,TextureFormat.RFloat,false,true);textures.Add(source);source.SetPixelData(values,0);source.Apply(false,false);
            var probe=Probe(label);setPoints.Invoke(probe,new object[]{uv,expected,count});
            Action<object> receive=result=>
            {
                try
                {
                    Check((int)Field(result,"Token")==token,label+" token");Check((int)Field(result,"SourceWidth")==width,label+" source width");Check((int)Field(result,"SourceHeight")==height,label+" source height");Check((int)Field(result,"Points")==count,label+" point count");
                    string verdict=(string)Field(result,"Verdict");float top=(float)Field(result,"MatchTop"),flipped=(float)Field(result,"MatchFlipped"),median=(float)Field(result,"MedianRelativeError");
                    if(capturedScenario==0){Check(verdict=="consistent",label+" verdict");Check(top>=.95f,label+" top match");Check(flipped>=.95f,label+" flipped match");Check(median<=.03f,label+" median relative error");}
                    else if(capturedScenario==1){Check(verdict=="inconsistent",label+" verdict");Check(Math.Max(top,flipped)<=.05f,label+" neither mapping matches");}
                    else if(capturedScenario==2){Check(verdict=="consistent",label+" verdict");Check(top>=.9f&&flipped<=.1f||flipped>=.9f&&top<=.1f,label+" exactly one row mapping matches");Check(median<=.03f,label+" best-mapping median relative error");}
                    else Check(verdict=="inconclusive",label+" insufficient point verdict");
                }
                catch(Exception error){Check(false,label+" callback exception "+error);}finally{Finish();}
            };
            record.Invoke(probe,new object[]{cb,new UnityEngine.Rendering.RenderTargetIdentifier(source),projection,reversed,token,Callback(receive)});
        }
        // A distant isolated fixture avoids scene colliders without changing any
        // existing object, layer mask or physics scene used by production rays.
        var cameraObject=new GameObject("HiZ optic probe disabled fixture camera z="+reverse);objects.Add(cameraObject);var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;
        camera.transform.position=new Vector3(30000+reverse*100,10000,30000);camera.transform.rotation=Quaternion.identity;camera.fieldOfView=30;camera.aspect=width/(float)height;camera.nearClipPlane=.1f;camera.farClipPlane=1000;
        var cube=new GameObject("HiZ optic probe 3m BoxCollider z="+reverse);objects.Add(cube);cube.transform.position=camera.transform.position+camera.transform.forward*10;cube.AddComponent<BoxCollider>().size=Vector3.one*3;
        Physics.SyncTransforms();var physicsProbe=Probe("BoxCollider z="+reverse);int points=(int)buildPoints.Invoke(physicsProbe,new object[]{camera});
        var depths=(float[])probeType.GetField("expected",instance).GetValue(physicsProbe);
        Check(points>=4&&points<=gridSize*gridSize,"BoxCollider z="+reverse+" at least four valid points");
        Check(points>0&&points<=depths.Length&&depths.Take(points).All(eye=>eye>=8.49f&&eye<=8.51f),"BoxCollider z="+reverse+" every expected eye depth is 8.5m");
        Object.DestroyImmediate(cube);Object.DestroyImmediate(cameraObject);
    }
    Graphics.ExecuteCommandBuffer(cb);
}
catch(Exception error)
{
    state["errors"]=(int)state["errors"]+1;failures.Add("submission exception "+error);remaining=0;Complete();throw;
}
finally{cb.Release();}
return "Submitted optic-depth-probe GPU fixture: "+expectedCallbacks+" readbacks pending. Fence/status/cleanup required before another GPU fixture.";
