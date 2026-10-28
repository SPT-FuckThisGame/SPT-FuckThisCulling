// Editor bridge method body; validates the built runtime methods, not a reimplementation.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var pluginType=assembly.GetType("FuckThisCulling.Plugin",true);
var engineType=assembly.GetType("FuckThisCulling.VisibilityEngine",true);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object obj,string name,object value)=>obj.GetType().GetField(name,flags).SetValue(obj,value);
object Get(object obj,string name)=>obj.GetType().GetField(name,flags).GetValue(obj);
object Call(object obj,string method,params object[] args)=>obj.GetType().GetMethod(method,flags).Invoke(obj,args);
int assertions=0;
void Check(bool okay,string what){assertions++;if(!okay)throw new Exception("Ownership fixture: "+what);}
var host=Empty(pluginType);var engine=Empty(engineType);
var configEntry=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("BepInEx.Configuration.ConfigEntry`1")).First(t=>t!=null);
// The Editor has no BepInEx bootstrap/Paths. Only typed Value getters are needed;
// supply fixture values without invoking the client configuration singleton.
object Bind(Type type,string name,object value){var entry=Empty(configEntry.MakeGenericType(type));Set(entry,"_typedValue",value);return entry;}
var keep=Bind(typeof(bool),"Shadows",true);Set(host,"KeepShadows",keep);
Set(host,"MotionDistance",Bind(typeof(float),"Translation",1.5f));Set(host,"MotionAngle",Bind(typeof(float),"Rotation",8f));Set(host,"MaxAge",Bind(typeof(int),"Age",6));
Set(engine,"host",host);Set(engine,"Suppressed",new int[3]);Set(engine,"owned",new List<int>());
var entryType=engineType.GetNestedType("Entry",BindingFlags.NonPublic);
var entries=(System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(entryType));Set(engine,"entries",entries);
var cube=GameObject.CreatePrimitive(PrimitiveType.Cube);cube.name="FuckThisCulling ownership fixture";cube.layer=31;cube.transform.position=new Vector3(30000,10000,0);
var renderer=cube.GetComponent<MeshRenderer>();var entry=Activator.CreateInstance(entryType,true);Set(entry,"renderer",renderer);Set(entry,"kind",(byte)1);entries.Add(entry);
var cameraObject=new GameObject("FuckThisCulling fixture camera");var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;camera.cullingMask=1<<31;camera.transform.position=new Vector3(30000,10000,-5);camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.nearClipPlane=.1f;camera.farClipPlane=10;
var rt=new RenderTexture(64,64,24,RenderTextureFormat.ARGB32);rt.Create();camera.targetTexture=rt;
var matShader=Shader.Find("Hidden/Internal-Colored");if(matShader==null)throw new Exception("Fixture unlit shader unavailable");
var material=new Material(matShader);material.SetColor("_Color",Color.red);material.SetInt("_Cull",0);renderer.sharedMaterial=material;
int Pixels()
{
    camera.Render();var previous=RenderTexture.active;var image=new Texture2D(64,64,TextureFormat.RGB24,false);
    try{RenderTexture.active=rt;image.ReadPixels(new Rect(0,0,64,64),0,0);image.Apply();return image.GetPixels32().Count(c=>c.r>32);}
    finally{RenderTexture.active=previous;Object.DestroyImmediate(image);}
}
try
{
    renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
    int visiblePixels=Pixels();Check(visiblePixels>0,"baseline cube visible");
    renderer.enabled=false;Call(engine,"Hide",0);Check(!(bool)Get(entry,"owned"),"external disabled renderer never acquired");renderer.enabled=true;
    Call(engine,"Hide",0);Check(renderer.enabled&&renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"preserve shadow policy");
    long writes=(long)Get(engine,"StateWrites");Call(engine,"Hide",0);Check((long)Get(engine,"StateWrites")==writes,"duplicate hide does not write again");
    int shadowOnlyPixels=Pixels();Check(shadowOnlyPixels==0,"ShadowsOnly removes camera colour output");
    Call(engine,"RestoreAll");Check(renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On&&!renderer.forceRenderingOff,"shadow mode restored");Check(Pixels()==visiblePixels,"colour output restored exactly");
    Set(keep,"_typedValue",false);Call(engine,"Hide",0);Check(renderer.forceRenderingOff&&renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On,"explicit shadow suppression policy");Check(Pixels()==0,"forceRenderingOff removes colour output");Call(engine,"RestoreAll");Check(!renderer.forceRenderingOff,"force flag restored");
    Set(keep,"_typedValue",true);Call(engine,"Hide",0);renderer.enabled=false;Call(engine,"RestoreAll");Check(!renderer.enabled,"external disable preserved during restore");renderer.enabled=true;
    Call(engine,"Hide",0);renderer.forceRenderingOff=true;Call(engine,"RestoreAll");Check(renderer.forceRenderingOff,"external force flag preserved during ShadowsOnly ownership");renderer.forceRenderingOff=false;
    Check(((List<int>)Get(engine,"owned")).Count==0&&((int[])Get(engine,"Suppressed"))[1]==0,"ownership empty after restoration");
    Set(engine,"width",64);Set(engine,"height",64);Set(engine,"mask",camera.cullingMask);Set(engine,"generation",1);
    var slot=Activator.CreateInstance(engineType.GetNestedType("Slot",BindingFlags.NonPublic),true);Set(slot,"frame",Time.frameCount);Set(slot,"generation",1);Set(slot,"position",camera.transform.position);Set(slot,"rotation",camera.transform.rotation);Set(slot,"projection",camera.projectionMatrix);
    Check((string)Call(engine,"Stale",slot,camera)=="","current pose accepted");
    camera.transform.position+=Vector3.right*.5f;Check((string)Call(engine,"Stale",slot,camera)=="","permissive translation accepted");
    camera.transform.position+=Vector3.right*10;Check((string)Call(engine,"Stale",slot,camera)=="translation/cut","translation cut rejected");camera.transform.position=(Vector3)Get(slot,"position");
    camera.transform.rotation=Quaternion.Euler(0,90,0);Check((string)Call(engine,"Stale",slot,camera)=="rotation/cut","rotation cut rejected");camera.transform.rotation=(Quaternion)Get(slot,"rotation");
    camera.fieldOfView=20;Check((string)Call(engine,"Stale",slot,camera)=="projection","FOV change rejected");camera.fieldOfView=60;
    Set(slot,"frame",Time.frameCount-7);Check((string)Call(engine,"Stale",slot,camera)=="age","old frame rejected");
    var result=$"OWNERSHIP_FIXTURE_PASS assertions={assertions}, baselinePixels={visiblePixels}, shadowsOnlyPixels={shadowOnlyPixels}; actual built Hide/RestoreAll/Stale methods, no gameplay hooks. Camera colour output verified; live draw counts/shadow reception remain unverified.";
    System.IO.File.WriteAllText("@@OUT@@/ownership-fixture.txt",result);return result;
}
finally{Call(engine,"RestoreAll");camera.targetTexture=null;rt.Release();Object.DestroyImmediate(rt);Object.DestroyImmediate(cameraObject);Object.DestroyImmediate(cube);Object.DestroyImmediate(material);}
