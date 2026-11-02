// Paused, CPU-only Unity renderer ownership checks. No render/dispatch/scene stepping.
// Injects the post-drain PC snapshot; worker draining remains a separate gate contract.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var et=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var ht=a.GetType("FuckThisCulling.Plugin",true);var gt=a.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
var entryType=et.GetNestedType("Entry",BindingFlags.NonPublic);var boxType=et.GetNestedType("Box",BindingFlags.NonPublic);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
object Call(object o,string n,params object[] args)=>o.GetType().GetMethod(n,flags).Invoke(o,args);
var generic=AppDomain.CurrentDomain.GetAssemblies().Select(x=>x.GetType("BepInEx.Configuration.ConfigEntry`1")).First(x=>x!=null);
object Config<T>(T value){var c=Empty(generic.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
const BindingFlags staticFlags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.FlattenHierarchy;
var layout=Activator.CreateInstance(gt.GetNestedType("Layout",BindingFlags.NonPublic),true);
var worker=((FieldInfo)Get(layout,"Threads")).DeclaringType;
var switcher=((FieldInfo)Get(layout,"SwitcherRenderers")).DeclaringType;
object StaticValue(Type t,string n)=>t.GetField(n,staticFlags)?.GetValue(null)??t.GetProperty(n,staticFlags)?.GetValue(null)??throw new Exception("Missing static flag "+t.FullName+"."+n);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Startup visibility fixture: "+why);}
var objects=new List<GameObject>();var gates=new List<object>();var engines=new List<object>();
MeshRenderer Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go.GetComponent<MeshRenderer>();}
object Gate()
{
    var gate=Activator.CreateInstance(gt,true);gates.Add(gate);
    var snapshot=Activator.CreateInstance(gt.GetNestedType("Snapshot",BindingFlags.NonPublic),true);
    Set(snapshot,"WorkerDisabled",StaticValue(worker,"disableWorkThread"));Set(snapshot,"SwitchersAllowed",StaticValue(switcher,"AllowRuntimeUpdate"));Set(gate,"_snapshot",snapshot);return gate;
}
void SaveHidden(object gate,MeshRenderer r,bool enabled,bool forced)
{
    r.enabled=enabled;r.forceRenderingOff=forced;
    var saved=Activator.CreateInstance(gt.GetNestedType("Flags",BindingFlags.NonPublic));Set(saved,"Enabled",enabled);Set(saved,"Forced",forced);
    ((System.Collections.IDictionary)Get(Get(gate,"_snapshot"),"Renderers")).Add(r,saved);
    ((HashSet<Renderer>)Get(gate,"_startupHidden")).Add(r);
}
object Engine(object gate,bool shadows)
{
    var h=Empty(ht);Set(h,"KeepShadows",Config(shadows));
    var engine=Empty(et);Set(engine,"_host",h);Set(engine,"_pc",gate);engines.Add(engine);
    foreach(string n in new[]{"_entries","_owned","_desired"}){var f=et.GetField(n,flags);f.SetValue(engine,Activator.CreateInstance(f.FieldType));}
    Set(engine,"Suppressed",new int[3]);Set(engine,"_boxes",Array.CreateInstance(boxType,1));return engine;
}
object Entry(object engine,MeshRenderer r,bool valid=true)
{
    var e=Activator.CreateInstance(entryType,true);Set(e,"renderer",r);Set(e,"startupCandidate",true);
    ((System.Collections.IList)Get(engine,"_entries")).Add(e);
    var boxes=(Array)Get(engine,"_boxes");var box=Activator.CreateInstance(boxType);Set(box,"valid",valid?1u:0u);boxes.SetValue(box,0);return e;
}
try
{
    foreach(bool preserve in new[]{false,true})foreach(int native in new[]{1,2,3})foreach(bool shadowOff in new[]{false,true})
    {
        var gate=Gate();var r=Cube("HiZ startup inherited "+preserve+"/"+native+"/"+shadowOff);
        bool enabled=(native&1)==0,forced=(native&2)!=0;
        var shadow=shadowOff?UnityEngine.Rendering.ShadowCastingMode.Off:UnityEngine.Rendering.ShadowCastingMode.On;r.shadowCastingMode=shadow;
        SaveHidden(gate,r,enabled,forced);var engine=Engine(gate,preserve);var e=Entry(engine,r);
        Check((bool)Call(gate,"HasStartupHidden",r),"gate tracks hidden candidate");Call(engine,"SeedStartupVisibility",0);
        Check((bool)Get(e,"owned")&&((List<int>)Get(engine,"_owned")).Count==1&&((int[])Get(engine,"Suppressed"))[0]==1,"seed takes normal ownership/counts");
        Check(!(bool)Call(gate,"HasStartupHidden",r)&&!(bool)Call(gate,"ClaimStartupHidden",r),"claim is unique and pending set drained");
        if(preserve&&!shadowOff)Check(r.enabled&&!r.forceRenderingOff&&r.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"shadow preservation safely replaces native hide");
        else Check(r.enabled==enabled&&r.forceRenderingOff==forced&&r.shadowCastingMode==shadow,"native colour-hidden flags retained without shadows");
        long writes=(long)Get(engine,"StateWrites");Call(engine,"SeedStartupVisibility",0);
        Check((long)Get(engine,"StateWrites")==writes&&((List<int>)Get(engine,"_owned")).Count==1,"duplicate seed causes no writes/count changes");
        Call(gate,"RestoreUnclaimedStartupVisibility");
        Check((bool)Get(e,"owned"),"unclaimed cleanup leaves claimed ownership intact");
        Call(engine,"Restore",0);
        Check(r.enabled&&!r.forceRenderingOff&&r.shadowCastingMode==shadow,"HiZ reveal restores visible baseline and shadow mode");
        Check(!(bool)Get(e,"owned")&&((List<int>)Get(engine,"_owned")).Count==0&&((int[])Get(engine,"Suppressed"))[0]==0,"reveal releases ownership/counts");
        writes=(long)Get(engine,"StateWrites");Call(engine,"Restore",0);Check((long)Get(engine,"StateWrites")==writes,"duplicate restore is a no-op");
        Call(gate,"Restore");Check(r.enabled==enabled&&r.forceRenderingOff==forced&&r.shadowCastingMode==shadow,"mode A restores exact saved native flags");
    }
    {
        var gate=Gate();var unsupported=Cube("HiZ unsupported startup");SaveHidden(gate,unsupported,false,true);
        var engine=Engine(gate,false);var e=Entry(engine,unsupported,false);Call(engine,"SeedStartupVisibility",0);
        Check(!(bool)Get(e,"owned")&&(bool)Call(gate,"HasStartupHidden",unsupported)&&!(bool)Get(e,"startupCandidate"),"invalid box cannot claim hidden geometry or retain a native-flag bypass");
        Call(gate,"RestoreUnclaimedStartupVisibility");
        Check(unsupported.enabled&&!unsupported.forceRenderingOff&&!(bool)Call(gate,"HasStartupHidden",unsupported),"unsupported pending geometry becomes visible");
        Call(gate,"Restore");Check(!unsupported.enabled&&unsupported.forceRenderingOff,"unsupported original flags remain recoverable for A");
    }
    {
        var gate=Gate();var r=Cube("HiZ external startup owner");SaveHidden(gate,r,false,true);var engine=Engine(gate,false);var e=Entry(engine,r);Call(engine,"SeedStartupVisibility",0);
        r.enabled=true;r.forceRenderingOff=false;long writes=(long)Get(engine,"StateWrites");Call(engine,"Restore",0);
        Check((long)Get(engine,"StateWrites")==writes,"externally changed native flags are relinquished without writes");Call(gate,"Restore");
    }
    {
        var gate=Gate();var r=Cube("HiZ unclaimed pending restore");SaveHidden(gate,r,false,true);Call(gate,"Restore");
        Check(!(bool)Call(gate,"HasStartupHidden",r)&&!r.enabled&&r.forceRenderingOff,"gate restore clears pending ownership without making colour visible");
    }
    string result="STARTUP_VISIBILITY_CPU_PASS checks="+checks+"; actual renderer flags, valid-box claims, duplicate claims, shadow preservation, visible baseline, exact native restore, unsupported cleanup, external ownership. Injected post-drain snapshot; no worker-drain/live visual/performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/startup-visibility-cpu.txt",result);return result;
}
finally
{
    foreach(var engine in engines){var list=(System.Collections.IList)Get(engine,"_entries");if(list.Count>0)Call(engine,"Restore",0);}
    foreach(var gate in gates)Call(gate,"Restore");
    foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);
}
