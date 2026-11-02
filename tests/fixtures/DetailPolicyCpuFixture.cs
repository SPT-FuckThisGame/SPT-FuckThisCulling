// CPU-only registry/version/lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches, scene stepping or game loot initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var et=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var ht=a.GetType("FuckThisCulling.Plugin",true);var boxType=et.GetNestedType("Box",BindingFlags.NonPublic);var slotType=et.GetNestedType("Slot",BindingFlags.NonPublic);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
// Each explicit refresh models a fresh game frame; shared-frame budgets have a separate fixture.
object Call(object o,string n,params object[] args){if(n=="RefreshCoverage")Set(o,"_coverageFrame",-1);return o.GetType().GetMethod(n,flags).Invoke(o,args);}
var generic=AppDomain.CurrentDomain.GetAssemblies().Select(x=>x.GetType("BepInEx.Configuration.ConfigEntry`1")).First(x=>x!=null);
object Config<T>(T value){var c=Empty(generic.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Coverage geometry fixture: "+why);}
bool SameBits(float x,float y)=>BitConverter.GetBytes(x).SequenceEqual(BitConverter.GetBytes(y));
bool SameExtent(Vector3 x,Vector3 y)=>SameBits(x.x,y.x)&&SameBits(x.y,y.y)&&SameBits(x.z,y.z);
var objects=new List<GameObject>();Mesh replacement=null;
GameObject Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go;}
object Engine(int capacity)
{
    var h=Empty(ht);Set(h,"<Mode>k__BackingField",Enum.Parse(a.GetType("FuckThisCulling.TestMode"),"D"));
    Set(h,"_debugSetting",Config(false));Set(h,"<Directory>k__BackingField","@@OUT@@/coverage-trace-fixture");
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(h,n,Config(true));
    Set(h,"KeepShadows",Config(false));Set(h,"CoverJitterCycle",Config(false));Set(h,"StableQueries",Config(1));Set(h,"BoundsScale",Config(1.05f));Set(h,"BoundsPadding",Config(.75f));Set(h,"StaticBoundsPadding",Config(-1f));Set(h,"HideBudget",Config(256));Set(h,"MaxExternalStatusChecksPerFrame",Config(32));
    var engine=Empty(et);Set(engine,"_staticBoxPadding",-1f);Set(engine,"_host",h);Set(engine,"_pc",Activator.CreateInstance(a.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate"),true));Set(engine,"_mask",-1);Set(engine,"_registryReady",true);Set(engine,"_generation",1);Set(engine,"_pendingHead",-1);Set(engine,"_pendingTail",-1);Set(engine,"_budgetFrame",-1);Set(engine,"_coverageFrame",-1);
    foreach(string n in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline"}){var f=et.GetField(n,flags);f.SetValue(engine,Activator.CreateInstance(f.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"_boxes",Array.CreateInstance(boxType,capacity));Set(engine,"_applyQueue",new int[capacity]);Set(engine,"_slots",Array.CreateInstance(slotType,3));Set(engine,"_deltaCache",Activator.CreateInstance(a.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),flags,null,new object[]{capacity},null));return engine;
}
RenderTexture full=null,scaled=null;
try
{
    var engine=Engine(4);var host=Get(engine,"_host");var go=Cube("HiZ detail raw bounds fixture");var r=go.GetComponent<MeshRenderer>();
    Call(engine,"AddCandidate",r,go.GetComponent<MeshFilter>(),r.sharedMaterials);var e=((System.Collections.IList)Get(engine,"_entries"))[0];
    Set(engine,"_boxScale",1.05f);Set(engine,"_boxPadding",.75f);Set(engine,"_boxSettingsCaptured",true);
    var rawExtent=r.bounds.extents;var inheritedExtent=rawExtent*1.05f+Vector3.one*.75f;
    Check((float)Get(engine,"_staticBoxPadding")==-1f,"uninitialized fixture explicitly restores the inherited static padding default");
    foreach(bool dynamic in new[]{false,true})foreach(byte kind in new byte[]{0,1,2})
    {
        Set(e,"dynamic",dynamic);Set(e,"kind",kind);var box=Call(engine,"MakeBox",e,r.bounds);
        Check((uint)Get(box,"tag")==kind,"default padding leaves the "+(dynamic?"dynamic":"static")+" kind "+kind+" tag identical");
        Check(SameExtent((Vector3)Get(box,"extent"),inheritedExtent),"default padding leaves the "+(dynamic?"dynamic":"static")+" kind "+kind+" extent bits identical");
    }
    // Late registration forces dynamic=true; select a static mesh explicitly for override assertions.
    Set(e,"dynamic",false);Set(e,"kind",(byte)0);var aBox=Call(engine,"MakeBox",e,r.bounds);
    Set(host,"BoundsScale",Config(2f));Set(host,"BoundsPadding",Config(10f));Set(host,"StaticBoundsPadding",Config(.25f));var bBox=Call(engine,"MakeBox",e,r.bounds);
    Check(SameExtent((Vector3)Get(aBox,"extent"),(Vector3)Get(bBox,"extent"))&&(uint)Get(aBox,"tag")==(uint)Get(bBox,"tag"),"config edits cannot enable an override or change cached inherited tag/extents");
    var reconstructed=((Vector3)Get(bBox,"extent")-Vector3.one*.75f)/1.05f;
    Check((reconstructed-rawExtent).sqrMagnitude<1e-10f,"raw AABB recovered from cached inherited padding without native refresh");
    foreach(float padding in new[]{0f,.125f})
    {
        Set(host,"StaticBoundsPadding",Config(padding));Set(engine,"_staticBoxPadding",padding);
        foreach(bool dynamic in new[]{false,true})foreach(byte kind in new byte[]{0,1,2})
        {
            Set(e,"dynamic",dynamic);Set(e,"kind",kind);var before=Call(engine,"MakeBox",e,r.bounds);
            bool useStatic=!dynamic&&(kind==0||kind==2);float appliedPadding=useStatic?padding:.75f;
            uint expectedTag=(uint)kind|(useStatic?512u:0u);
            Check((uint)Get(before,"tag")==expectedTag,"override bit512 is exclusive to static meshes and panes; dynamic="+dynamic+" kind="+kind+" padding="+padding);
            Check(SameExtent((Vector3)Get(before,"extent"),rawExtent*1.05f+Vector3.one*appliedPadding),"static override selected only for meshes/panes; trees and all dynamic kinds retain .75 padding");
            reconstructed=((Vector3)Get(before,"extent")-Vector3.one*appliedPadding)/1.05f;
            Check((reconstructed-rawExtent).sqrMagnitude<1e-10f,"raw extents reconstruct with selected padding; dynamic="+dynamic+" kind="+kind+" padding="+padding);
            Set(host,"StaticBoundsPadding",Config(-1f));var after=Call(engine,"MakeBox",e,r.bounds);
            Check((uint)Get(after,"tag")==expectedTag&&SameExtent((Vector3)Get(before,"extent"),(Vector3)Get(after,"extent")),"config edits cannot change the captured static setting, tag or extent bits");
            Set(host,"StaticBoundsPadding",Config(padding));
        }
    }
    var cameraObject=new GameObject("HiZ detail display pixel fixture");objects.Add(cameraObject);var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;Set(engine,"_camera",camera);
    int width=Screen.width,height=Screen.height;if(width<=0||height<=0)throw new Exception("A display size is required for scaling fixture");
    full=new RenderTexture(width,height,0);scaled=new RenderTexture(Math.Max(1,width*2/3),Math.Max(1,height*2/3),0);
    camera.targetTexture=full;var native=(Vector2)Call(engine,"DetailDisplaySize");camera.targetTexture=scaled;var dlss=(Vector2)Call(engine,"DetailDisplaySize");
    Check(native==new Vector2(width,height)&&dlss==native,"display-pixel threshold identical for native/TAA and two-thirds internal/DLSS source sizes");
    camera.targetTexture=null;
    string result="DETAIL_POLICY_CPU_PASS checks="+checks+"; inherited/static padding tag and extent compatibility, cached padding reconstruction and display-pixel scaling. No GPU, native client visibility or performance acceptance.";
    System.IO.File.WriteAllText("@@OUT@@/detail-policy-cpu.txt",result);return result;
}
finally{if(full!=null)Object.DestroyImmediate(full);if(scaled!=null)Object.DestroyImmediate(scaled);foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);}
