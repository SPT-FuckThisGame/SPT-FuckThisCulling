// Editor bridge method body; validates the built runtime methods, not a reimplementation.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var pluginType=assembly.GetType("FuckThisCulling.Plugin",true);
var engineType=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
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
Set(engine,"_host",host);Set(engine,"Suppressed",new int[3]);Set(engine,"_owned",new List<int>());
var entryType=engineType.GetNestedType("Entry",BindingFlags.NonPublic);
var entries=(System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(entryType));Set(engine,"_entries",entries);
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
    Check(((List<int>)Get(engine,"_owned")).Count==0&&((int[])Get(engine,"Suppressed"))[1]==0,"ownership empty after restoration");
    // PC details FTC hides use PC's own enabled=false (off Unity's culling scene) unless ShadowsOnly preservation or another known enabled writer applies.
    var gateType=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);var gate=Activator.CreateInstance(gateType,true);
    var gateDetails=(HashSet<Renderer>)Get(gate,"_details");var gateExternal=(HashSet<Renderer>)Get(gate,"_externalEnabledWriters");
    var shadowOn=UnityEngine.Rendering.ShadowCastingMode.On;
    Set(engine,"_pc",gate);Set(keep,"_typedValue",false);renderer.enabled=true;renderer.forceRenderingOff=false;renderer.shadowCastingMode=shadowOn;
    Check(!(bool)Call(gate,"CanDisable",renderer)&&!(bool)Call(gate,"CanDisable",(Renderer)null),"CanDisable rejects renderers outside PC details and null");
    gateDetails.Add(renderer);Set(entry,"pc",true);Check((bool)Call(gate,"CanDisable",renderer),"CanDisable accepts a PC detail without external enabled writers");
    long pcWrites=(long)Get(engine,"StateWrites");Call(engine,"Hide",0);
    Check((bool)Get(entry,"owned")&&!renderer.enabled&&!renderer.forceRenderingOff&&(bool)Get(entry,"disabledHide")&&renderer.shadowCastingMode==shadowOn,"PC detail hides with enabled=false and no force-off");
    Check((long)Get(engine,"StateWrites")==pcWrites+1&&Pixels()==0,"disabled PC detail is one write and removes colour output");
    Call(engine,"RestoreAll");Check(renderer.enabled&&!renderer.forceRenderingOff&&!(bool)Get(entry,"disabledHide")&&!(bool)Get(entry,"owned"),"restore re-enables disabled PC detail and clears the flag");
    Check((long)Get(engine,"StateWrites")==pcWrites+2&&Pixels()==visiblePixels,"PC detail restore is one write and colour output returns");
    Call(engine,"Hide",0);renderer.enabled=true;pcWrites=(long)Get(engine,"StateWrites");Call(engine,"RestoreAll");
    Check(renderer.enabled&&!renderer.forceRenderingOff&&!(bool)Get(entry,"disabledHide")&&!(bool)Get(entry,"owned"),"externally re-enabled PC detail is relinquished, not disabled again");
    Check((long)Get(engine,"StateWrites")==pcWrites&&((List<int>)Get(engine,"_owned")).Count==0,"relinquished PC detail restore performs no writes");
    gateExternal.Add(renderer);Check(!(bool)Call(gate,"CanDisable",renderer),"CanDisable rejects PC detail with a known external enabled writer");
    Call(engine,"Hide",0);Check((bool)Get(entry,"owned")&&renderer.enabled&&renderer.forceRenderingOff&&!(bool)Get(entry,"disabledHide"),"externally written PC detail keeps forceRenderingOff hide");
    Call(engine,"RestoreAll");Check(renderer.enabled&&!renderer.forceRenderingOff,"force-off hide of externally written PC detail restores");gateExternal.Remove(renderer);
    gateDetails.Remove(renderer);Check(!(bool)Call(gate,"CanDisable",renderer),"CanDisable rejects renderer removed from PC details");
    Call(engine,"Hide",0);Check(renderer.enabled&&renderer.forceRenderingOff&&!(bool)Get(entry,"disabledHide"),"PC-flagged entry outside gate details keeps forceRenderingOff");Call(engine,"RestoreAll");
    Set(entry,"pc",false);Call(engine,"Hide",0);Check(renderer.enabled&&renderer.forceRenderingOff&&!(bool)Get(entry,"disabledHide"),"non-PC renderer keeps forceRenderingOff");Call(engine,"RestoreAll");Check(renderer.enabled&&!renderer.forceRenderingOff,"non-PC force-off restores");
    gateDetails.Add(renderer);Set(entry,"pc",true);Set(keep,"_typedValue",true);renderer.shadowCastingMode=shadowOn;
    Call(engine,"Hide",0);Check((bool)Get(entry,"owned")&&renderer.enabled&&!renderer.forceRenderingOff&&!(bool)Get(entry,"disabledHide")&&renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"shadow-preserving PC detail uses ShadowsOnly, not enabled=false");
    Call(engine,"RestoreAll");Check(renderer.enabled&&!renderer.forceRenderingOff&&renderer.shadowCastingMode==shadowOn,"ShadowsOnly PC detail restores");
    gateDetails.Clear();Set(entry,"pc",false);Set(engine,"_pc",null);
    Set(engine,"_width",64);Set(engine,"_height",64);Set(engine,"_mask",camera.cullingMask);Set(engine,"_generation",1);
    var slot=Activator.CreateInstance(engineType.GetNestedType("Slot",BindingFlags.NonPublic),true);Set(slot,"frame",Time.frameCount);Set(slot,"generation",1);Set(slot,"position",camera.transform.position);Set(slot,"rotation",camera.transform.rotation);Set(slot,"projection",camera.projectionMatrix);
    Check((string)Call(engine,"Stale",slot,camera)=="","current pose accepted");
    camera.transform.position+=Vector3.right*.5f;Check((string)Call(engine,"Stale",slot,camera)=="","permissive translation accepted");
    camera.transform.position+=Vector3.right*10;Check((string)Call(engine,"Stale",slot,camera)=="translation/cut","translation cut rejected");camera.transform.position=(Vector3)Get(slot,"position");
    camera.transform.rotation=Quaternion.Euler(0,90,0);Check((string)Call(engine,"Stale",slot,camera)=="rotation/cut","rotation cut rejected");camera.transform.rotation=(Quaternion)Get(slot,"rotation");
    camera.fieldOfView=20;Check((string)Call(engine,"Stale",slot,camera)=="projection","FOV change rejected");camera.fieldOfView=60;
    Set(slot,"frame",Time.frameCount-7);Check((string)Call(engine,"Stale",slot,camera)=="age","old frame rejected");
    var result=$"OWNERSHIP_FIXTURE_PASS assertions={assertions}, baselinePixels={visiblePixels}, shadowsOnlyPixels={shadowOnlyPixels}; actual built Hide/RestoreAll/Stale methods and PcGeometryGate.CanDisable, no gameplay hooks. PC details hide with enabled=false (restore, relinquish on external re-enable, force-off for external enabled writers/non-PC, ShadowsOnly when shadows are preserved). Camera colour output verified; live draw counts/shadow reception remain unverified.";
    System.IO.File.WriteAllText("@@OUT@@/ownership-fixture.txt",result);return result;
}
finally{Call(engine,"RestoreAll");camera.targetTexture=null;rt.Release();Object.DestroyImmediate(rt);Object.DestroyImmediate(cameraObject);Object.DestroyImmediate(cube);Object.DestroyImmediate(material);}
