// CPU-only registry/version/lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches, scene stepping or game loot initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var modPaths=a.GetType("FuckThisCulling.ModPaths",true);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Coverage geometry fixture: "+why);}
bool SameBits(float x,float y)=>BitConverter.GetBytes(x).SequenceEqual(BitConverter.GetBytes(y));
bool SameExtent(Vector3 x,Vector3 y)=>SameBits(x.x,y.x)&&SameBits(x.y,y.y)&&SameBits(x.z,y.z);
var objects=new List<GameObject>();Mesh replacement=null;
GameObject Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go;}
object Engine(int capacity)
{
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the registry and box policy read.
    var settings=KitSettings(a,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("PreservedShadowRadius",0f),("CoverJitterCycle",false),("StableQueries",1),("BoundsScale",1.05f),("BoundsPadding",.75f),("StaticBoundsPadding",-1f),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f),("OrientedBounds",false),("DepthBiasMaxMetres",0f),("PreservedShadowMinDiameter",0f));
    KitSet(modPaths,"_pluginDir","@@OUT@@/coverage-trace-fixture");
    var created=KitEngine(a,capacity,settings,KitHost(a,null,"D"),null);
    return created;
}
// The registry record behind a slot: this fixture sets kind/dynamic directly, as it formerly did on the engine entry.
object Rec(object engine,int slot)=>((System.Collections.IList)KitGet(KitRegistry(engine),"_records"))[slot];
// Takes the box-policy capture through QueryBoxes.Capture with every value at its uncaptured default except the three the box policy reads.
void Capture(object engine,float scale,float padding,float staticPadding)
{
    var capture=KitStatic(a.GetType("FuckThisCulling.Engine.QueryBoxes+CoverageCapture",true),"Uncaptured");
    KitSet(capture,"BoxScale",scale);KitSet(capture,"BoxPadding",padding);KitSet(capture,"StaticBoxPadding",staticPadding);
    var boxes=KitBoxes(engine);KitApiInvoke(boxes.GetType().GetMethod("Capture",BindingFlags.Instance|BindingFlags.NonPublic),boxes,new object[]{capture});
}
RenderTexture full=null,scaled=null;
try
{
    var engine=Engine(4);var cfg=KitSettingsOf(engine);var go=Cube("HiZ detail raw bounds fixture");var r=go.GetComponent<MeshRenderer>();
    KitAddCandidate(engine,r);var e=Rec(engine,0);
    Capture(engine,1.05f,.75f,-1f);
    var rawExtent=r.bounds.extents;var inheritedExtent=rawExtent*1.05f+Vector3.one*.75f;
    Check((float)KitGet(KitBoxes(engine),"Coverage.StaticBoxPadding")==-1f,"uninitialized fixture explicitly restores the inherited static padding default");
    foreach(bool dynamic in new[]{false,true})foreach(byte kind in new byte[]{0,1,2})
    {
        KitSet(e,"dynamic",dynamic);KitSet(e,"kind",kind);var box=KitCall(KitLifecycle(engine),"MakeBox",0,r.bounds);
        Check((uint)KitGet(box,"tag")==kind,"default padding leaves the "+(dynamic?"dynamic":"static")+" kind "+kind+" tag identical");
        Check(SameExtent((Vector3)KitGet(box,"extent"),inheritedExtent),"default padding leaves the "+(dynamic?"dynamic":"static")+" kind "+kind+" extent bits identical");
    }
    // Late registration forces dynamic=true; select a static mesh explicitly for override assertions.
    KitSet(e,"dynamic",false);KitSet(e,"kind",(byte)0);var aBox=KitCall(KitLifecycle(engine),"MakeBox",0,r.bounds);
    KitSet(cfg,"BoundsScale._typedValue",2f);KitSet(cfg,"BoundsPadding._typedValue",10f);KitSet(cfg,"StaticBoundsPadding._typedValue",.25f);var bBox=KitCall(KitLifecycle(engine),"MakeBox",0,r.bounds);
    Check(SameExtent((Vector3)KitGet(aBox,"extent"),(Vector3)KitGet(bBox,"extent"))&&(uint)KitGet(aBox,"tag")==(uint)KitGet(bBox,"tag"),"config edits cannot enable an override or change cached inherited tag/extents");
    var reconstructed=((Vector3)KitGet(bBox,"extent")-Vector3.one*.75f)/1.05f;
    Check((reconstructed-rawExtent).sqrMagnitude<1e-10f,"raw AABB recovered from cached inherited padding without native refresh");
    foreach(float padding in new[]{0f,.125f})
    {
        KitSet(cfg,"StaticBoundsPadding._typedValue",padding);Capture(engine,1.05f,.75f,padding);
        foreach(bool dynamic in new[]{false,true})foreach(byte kind in new byte[]{0,1,2})
        {
            KitSet(e,"dynamic",dynamic);KitSet(e,"kind",kind);var before=KitCall(KitLifecycle(engine),"MakeBox",0,r.bounds);
            bool useStatic=!dynamic&&(kind==0||kind==2);float appliedPadding=useStatic?padding:.75f;
            uint expectedTag=(uint)kind|(useStatic?512u:0u);
            Check((uint)KitGet(before,"tag")==expectedTag,"override bit512 is exclusive to static meshes and panes; dynamic="+dynamic+" kind="+kind+" padding="+padding);
            Check(SameExtent((Vector3)KitGet(before,"extent"),rawExtent*1.05f+Vector3.one*appliedPadding),"static override selected only for meshes/panes; trees and all dynamic kinds retain .75 padding");
            reconstructed=((Vector3)KitGet(before,"extent")-Vector3.one*appliedPadding)/1.05f;
            Check((reconstructed-rawExtent).sqrMagnitude<1e-10f,"raw extents reconstruct with selected padding; dynamic="+dynamic+" kind="+kind+" padding="+padding);
            KitSet(cfg,"StaticBoundsPadding._typedValue",-1f);var after=KitCall(KitLifecycle(engine),"MakeBox",0,r.bounds);
            Check((uint)KitGet(after,"tag")==expectedTag&&SameExtent((Vector3)KitGet(before,"extent"),(Vector3)KitGet(after,"extent")),"config edits cannot change the captured static setting, tag or extent bits");
            KitSet(cfg,"StaticBoundsPadding._typedValue",padding);
        }
    }
    var cameraObject=new GameObject("HiZ detail display pixel fixture");objects.Add(cameraObject);var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;KitSet(engine,"_camera",camera);
    int width=Screen.width,height=Screen.height;if(width<=0||height<=0)throw new Exception("A display size is required for scaling fixture");
    full=new RenderTexture(width,height,0);scaled=new RenderTexture(Math.Max(1,width*2/3),Math.Max(1,height*2/3),0);
    camera.targetTexture=full;var native=(Vector2)KitCall(KitDetailPixels(engine),"DetailDisplaySize");camera.targetTexture=scaled;var dlss=(Vector2)KitCall(KitDetailPixels(engine),"DetailDisplaySize");
    Check(native==new Vector2(width,height)&&dlss==native,"display-pixel threshold identical for native/TAA and two-thirds internal/DLSS source sizes");
    camera.targetTexture=null;
    string result="DETAIL_POLICY_CPU_PASS checks="+checks+"; inherited/static padding tag and extent compatibility, cached padding reconstruction and display-pixel scaling. No GPU, native client visibility or performance acceptance.";
    System.IO.File.WriteAllText("@@OUT@@/detail-policy-cpu.txt",result);return result;
}
finally{KitSet(modPaths,"_pluginDir",null);if(full!=null)Object.DestroyImmediate(full);if(scaled!=null)Object.DestroyImmediate(scaled);foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);}
