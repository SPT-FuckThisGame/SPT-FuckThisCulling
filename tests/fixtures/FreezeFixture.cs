// CPU-only state/retirement checks. No rendering or GPU commands.
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var type=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var pluginType=assembly.GetType("FuckThisCulling.Plugin",true);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object obj,string name,object value)=>obj.GetType().GetField(name,flags).SetValue(obj,value);
object Get(object obj,string name)=>obj.GetType().GetField(name,flags).GetValue(obj);
object Call(object obj,string name,params object[] args)=>obj.GetType().GetMethod(name,flags).Invoke(obj,args);
bool Frozen(object engine)=>(bool)type.GetProperty("Frozen",flags).GetValue(engine);
int checks=0;void Check(bool okay,string message){checks++;if(!okay)throw new Exception("Freeze fixture: "+message);}
var engine=Empty(type);var host=Empty(pluginType);Set(engine,"_host",host);
var genericEntry=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("BepInEx.Configuration.ConfigEntry`1")).First(t=>t!=null);
var keep=Empty(genericEntry.MakeGenericType(typeof(bool)));Set(keep,"_typedValue",true);Set(host,"KeepShadows",keep);
var entryType=type.GetNestedType("Entry",BindingFlags.NonPublic);var slotType=type.GetNestedType("Slot",BindingFlags.NonPublic);
var entries=(System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(entryType));Set(engine,"_entries",entries);
Set(engine,"_owned",new List<int>());Set(engine,"Suppressed",new int[3]);Set(engine,"_generation",1);Set(engine,"_levels",new List<RenderTexture>());
var slots=Array.CreateInstance(slotType,3);Set(engine,"_slots",slots);
var source=Activator.CreateInstance(slotType,true);Set(source,"frame",Time.frameCount);Set(source,"token",123);Set(source,"generation",1);Set(source,"ready",true);slots.SetValue(source,0);
var pending=Activator.CreateInstance(slotType,true);Set(pending,"generation",1);Set(pending,"busy",true);slots.SetValue(pending,1);
var go=new GameObject("FuckThisCulling freeze fixture renderer");var renderer=go.AddComponent<MeshRenderer>();renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
var entry=Activator.CreateInstance(entryType,true);Set(entry,"renderer",renderer);Set(entry,"kind",(byte)1);entries.Add(entry);
var cameraObject=new GameObject("FuckThisCulling freeze fixture camera");var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;Set(engine,"_camera",camera);
var otherObject=new GameObject("FuckThisCulling freeze other camera");var other=otherObject.AddComponent<Camera>();other.enabled=false;
void Apply(){Call(engine,"Hide",0);Set(engine,"_retained",source);Set(engine,"_applied",true);}
try
{
    Call(engine,"ToggleFreeze");Check(!Frozen(engine),"refuse before applied result");
    Apply();long writes=(long)Get(engine,"StateWrites");Call(engine,"ToggleFreeze");
    Check(Frozen(engine),"freeze entered");Check((int)type.GetProperty("FrozenToken",flags).GetValue(engine)==123,"source query captured");
    Check((bool)Get(entry,"owned")&&renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"suppression held");Check((long)Get(engine,"StateWrites")==writes,"no freeze rewrite");
    Check(!(bool)Get(source,"ready")&&Get(engine,"_retained")==null,"ready results discarded");Check((bool)Get(pending,"busy"),"pending slot retained");
    camera.transform.position=new Vector3(100,0,0);camera.transform.rotation=Quaternion.Euler(0,180,0);
    Call(engine,"PreCull",camera);Call(engine,"PreCull",other);Call(engine,"PreRender",camera);Call(engine,"PostRender",camera);
    Check((long)Get(engine,"Submitted")==0&&(long)Get(engine,"Accepted")==0&&(long)Get(engine,"Rejected")==0,"no queries, consume or stale checks");
    Check((long)Get(engine,"OtherRestorations")==0&&(bool)Get(entry,"owned"),"no thaw for another camera");Check((long)Get(engine,"StateWrites")==writes,"pose changes preserve flags");
    Check((double)type.GetProperty("HiZMs",flags).GetValue(engine)==0,"frozen GPU work inactive");
    Call(engine,"Read",pending,new UnityEngine.Rendering.AsyncGPUReadbackRequest());
    Check(!(bool)Get(pending,"busy")&&!(bool)Get(pending,"ready"),"late callback retired without publication");Check((long)Get(engine,"ReadbackErrors")==0,"discarded callback is not inspected");
    Call(engine,"ToggleFreeze");Check(!Frozen(engine)&&(bool)Get(entry,"owned"),"resume retains visibility until a fresh result");Check(renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"resume does not rewrite held shadow mode");
    Check(Get(engine,"_retained")==null&&(int)Get(engine,"_lastConsumed")==-1,"fresh result required");
    Set(pending,"busy",true);Call(engine,"Read",pending,new UnityEngine.Rendering.AsyncGPUReadbackRequest());Check(!(bool)Get(pending,"ready")&&(long)Get(engine,"ReadbackErrors")==0,"pre-freeze callback ignored after resume");
    Apply();Call(engine,"ToggleFreeze");Call(engine,"RestoreAll");Check(!Frozen(engine)&&!(bool)Get(entry,"owned"),"full restore exits freeze");
    Apply();Call(engine,"ToggleFreeze");Call(engine,"Dispose");Check(!Frozen(engine)&&!(bool)Get(entry,"owned"),"teardown exits freeze");Check(renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On&&!renderer.forceRenderingOff,"teardown preserves flags");
    var result="FREEZE_FIXTURE_PASS checks="+checks+"; held flags across motion/cameras, no reevaluation, late callback retirement, fresh resume and full teardown restoration. CPU-only; live hotkey untested.";
    System.IO.File.WriteAllText("@@OUT@@/freeze-fixture-"+assembly.GetName().Version.ToString(3)+".txt",result);return result;
}
finally{Call(engine,"RestoreAll");Object.DestroyImmediate(go);Object.DestroyImmediate(cameraObject);Object.DestroyImmediate(otherObject);}
