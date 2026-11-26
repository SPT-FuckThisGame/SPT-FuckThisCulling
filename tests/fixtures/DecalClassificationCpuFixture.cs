// CPU-only material metadata, box tags and registry refresh checks. No rendering or GPU resources.
EditorApplication.isPaused=true;
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var classifierType=assembly.GetType("FuckThisCulling.Engine.CoverageClassifier",true);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Decal classification CPU fixture: "+why);}
var objects=new List<GameObject>();var materials=new List<Material>();
object Engine(int capacity)
{
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the registry and box policy read.
    var settings=KitSettings(assembly,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("PreservedShadowRadius",0f),("CoverJitterCycle",false),("StableQueries",1),("BoundsScale",1f),("BoundsPadding",.1f),("StaticBoundsPadding",-1f),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f),("OrientedBounds",false),("DepthBiasMaxMetres",0f),("PreservedShadowMinDiameter",0f));
    var engine=KitEngine(assembly,capacity,settings,KitHost(assembly,null,"D"),null);
    Capture(engine,("BoxScale",1f),("BoxPadding",.1f),("StaticBoxPadding",-1f));return engine;
}
// The registry record behind a slot: this fixture sets kind/dynamic directly, as it formerly did on the engine entry.
object Rec(object engine,int slot)=>((System.Collections.IList)KitGet(KitRegistry(engine),"_records"))[slot];
// Takes the box-policy capture through QueryBoxes.Capture: every value at its uncaptured default except the ones named.
void Capture(object engine,params (string name,object value)[] values)
{
    var capture=KitStatic(assembly.GetType("FuckThisCulling.Engine.QueryBoxes+CoverageCapture",true),"Uncaptured");
    foreach(var v in values)KitSet(capture,v.name,v.value);
    KitCall(KitBoxes(engine),"Capture",capture);
}
MeshRenderer Renderer(string name,params Material[] shared)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);var renderer=go.GetComponent<MeshRenderer>();renderer.sharedMaterials=shared;return renderer;
}
Material MaterialFor(Shader shader){var material=new Material(shader);materials.Add(material);return material;}
uint Tag(object engine,int index)=>(uint)KitGet(KitBox(engine,index),"tag");
void Refresh(object engine,int index){KitCall(KitLifecycle(engine),"BeginCoveragePass");KitCall(KitLifecycle(engine),"RefreshDynamicEntryCore",index,false,false);}
void Classifies(Material[] shared,bool expected,string why)
{
    object[] args={shared,false,false};byte kind=(byte)classifierType.GetMethod("Classify",KitAll).Invoke(null,args);
    Check((bool)args[1]==expected,why);Check(kind==0&&!(bool)args[2],why+" leaves ordinary mesh kind unchanged and is not sky");
}
try
{
    // Reuse a real game shader, without compiling/importing or changing project assets.
    var decalShader=Resources.FindObjectsOfTypeAll<Shader>().FirstOrDefault(s=>s!=null&&s.name.StartsWith("Decal/",StringComparison.Ordinal));
    if(decalShader==null)
        foreach(string guid in UnityEditor.AssetDatabase.FindAssets("Decal t:Shader"))
        {
            var shader=UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>(UnityEditor.AssetDatabase.GUIDToAssetPath(guid));
            if(shader!=null&&shader.name.StartsWith("Decal/",StringComparison.Ordinal)){decalShader=shader;break;}
        }
    if(decalShader==null)throw new Exception("Decal classification CPU fixture requires an imported Decal/ shader from the game assets");
    var ordinaryShader=Shader.Find("Hidden/Internal-Colored");if(ordinaryShader==null)throw new Exception("Fixture ordinary shader unavailable");
    var decal=MaterialFor(decalShader);var secondDecal=MaterialFor(decalShader);var ordinary=MaterialFor(ordinaryShader);
    Classifies(new[]{decal,secondDecal},true,"nonempty all-Decal shared materials classify");
    Classifies(new[]{decal,ordinary},false,"mixed materials do not classify");
    Classifies(new[]{ordinary,decal},false,"mixed materials do not classify when decal is last");
    Classifies(new[]{ordinary},false,"non-Decal materials do not classify");
    Classifies(new Material[0],false,"empty materials do not classify");
    Classifies(new Material[]{null},false,"missing material does not classify");
    Classifies(new[]{decal,null},false,"missing material among decals does not classify");
    var engine=Engine(4);var all=Renderer("Decal classification all",decal,secondDecal);var mixed=Renderer("Decal classification mixed",decal,ordinary);var nondecal=Renderer("Decal classification ordinary",ordinary);
    var scratch=(System.Collections.Generic.IList<Material>)classifierType.GetMethod("ReadMaterials",KitAll).Invoke(null,new object[]{mixed});
    Check(scratch.Count==2&&scratch[0]==decal&&scratch[1]==ordinary,"ReadMaterials returns the renderer's shared materials in order");
    KitAddCandidate(engine,all);KitAddCandidate(engine,mixed);KitAddCandidate(engine,nondecal);
    var entry=Rec(engine,0);
    Check((bool)KitGet(entry,"preparedMetadata")&&(bool)KitGet(entry,"decal"),"prepared metadata carries decal classification into registration");
    Check((Tag(engine,0)&1024u)!=0,"all-Decal registration sets bit1024");
    Check((Tag(engine,1)&1024u)==0&&(Tag(engine,2)&1024u)==0,"mixed and non-Decal registrations leave bit1024 clear");
    Check((byte)KitGet(entry,"kind")==0&&(Tag(engine,0)&255u)==0,"decal classification does not change material kind");
    // Independent tag flags compose, including nonzero kinds; no decal-specific kind is introduced.
    Capture(engine,("BoxScale",1f),("BoxPadding",.1f),("StaticBoxPadding",.1f),("SmallDistanceEnabled",true),("SmallDiameter",100f));KitSet(entry,"dynamic",false);
    foreach(byte kind in new byte[]{0,1,2})
    {
        KitSet(entry,"kind",kind);var box=KitCall(KitLifecycle(engine),"MakeBox",0,all.bounds);uint tag=(uint)KitGet(box,"tag");
        Check(tag==((uint)kind|1024u|256u|(kind==1?0u:512u)),"decal tag composes with kind "+kind+", small-object and static-padding flags");
    }
    KitSet(entry,"kind",(byte)0);KitSet(entry,"dynamic",true);Capture(engine,("BoxScale",1f),("BoxPadding",.1f),("StaticBoxPadding",-1f));
    all.transform.position+=Vector3.right*20;Refresh(engine,0);
    Check((bool)KitGet(entry,"decal")&&(Tag(engine,0)&1024u)!=0,"decal tag survives geometry refresh and box rebuild");
    Check((Vector3)KitGet(KitBox(engine,0),"center")==all.bounds.center,"refresh rebuilt the box at the moved bounds");
    var parent=new GameObject("Decal classification refresh parent");objects.Add(parent);all.transform.SetParent(parent.transform,true);Refresh(engine,0);
    Check((bool)KitGet(entry,"decal")&&(Tag(engine,0)&1024u)!=0,"decal tag survives owner rebind and box rebuild");
    all.sharedMaterials=new[]{decal,ordinary};all.transform.SetParent(null,true);Refresh(engine,0);
    Check(!(bool)KitGet(entry,"decal")&&(Tag(engine,0)&1024u)==0,"owner revalidation clears decal metadata and tag for mixed replacements");
    all.sharedMaterials=new[]{decal,secondDecal};all.transform.SetParent(parent.transform,true);Refresh(engine,0);
    Check((bool)KitGet(entry,"decal")&&(Tag(engine,0)&1024u)!=0,"owner revalidation restores decal metadata and tag for all-Decal replacements");
    string result="DECAL_CLASSIFICATION_CPU_PASS checks="+checks+"; all-Decal, mixed/non-Decal/empty/null materials, independent kind/flag composition, registration and geometry/owner refresh rebuilds. CPU-only; no GPU or in-game visual acceptance.";
    System.IO.File.WriteAllText("@@OUT@@/decal-classification-cpu-fixture-"+assembly.GetName().Version.ToString(3)+".txt",result);return result;
}
finally
{
    foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);
    foreach(var material in materials)if(material!=null)Object.DestroyImmediate(material);
}
