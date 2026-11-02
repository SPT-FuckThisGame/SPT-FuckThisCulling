// CPU-only material metadata, box tags and registry refresh checks. No rendering or GPU resources.
EditorApplication.isPaused=true;
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var engineType=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Decal classification CPU fixture: "+why);}
var objects=new List<GameObject>();var materials=new List<Material>();
object Engine(int capacity)
{
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the registry and box policy read.
    var settings=KitSettings(assembly,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("KeepShadows",false),("CoverJitterCycle",false),("StableQueries",1),("BoundsScale",1f),("BoundsPadding",.1f),("StaticBoundsPadding",-1f),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f),("OrientedBounds",false),("DepthBiasMaxMetres",0f),("PreservedShadowMinDiameter",0f));
    var engine=KitEngine(assembly,capacity,settings,KitHost(assembly,null,"D"),null);
    KitSet(engine,"_boxSettingsCaptured",true);KitSet(engine,"_boxScale",1f);KitSet(engine,"_boxPadding",.1f);KitSet(engine,"_staticBoxPadding",-1f);return engine;
}
MeshRenderer Renderer(string name,params Material[] shared)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);var renderer=go.GetComponent<MeshRenderer>();renderer.sharedMaterials=shared;return renderer;
}
Material MaterialFor(Shader shader){var material=new Material(shader);materials.Add(material);return material;}
uint Tag(object engine,int index)=>(uint)KitGet(((Array)KitGet(engine,"_boxes")).GetValue(index),"tag");
void Refresh(object engine,int index){KitSet(engine,"_coveragePass",(int)KitGet(engine,"_coveragePass")+1);KitCall(engine,"RefreshDynamicEntry",index);}
void Classifies(Material[] shared,bool expected,string why)
{
    object[] args={shared,false};byte kind=(byte)engineType.GetMethod("MaterialKind",KitAll).Invoke(null,args);
    Check((bool)args[1]==expected,why);Check(kind==0,why+" leaves ordinary mesh kind unchanged");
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
    KitAddCandidate(engine,all);KitAddCandidate(engine,mixed);KitAddCandidate(engine,nondecal);
    var entry=KitEntry(engine,0);
    Check((bool)KitGet(entry,"preparedMetadata")&&(bool)KitGet(entry,"decal"),"prepared metadata carries decal classification into registration");
    Check((Tag(engine,0)&1024u)!=0,"all-Decal registration sets bit1024");
    Check((Tag(engine,1)&1024u)==0&&(Tag(engine,2)&1024u)==0,"mixed and non-Decal registrations leave bit1024 clear");
    Check((byte)KitGet(entry,"kind")==0&&(Tag(engine,0)&255u)==0,"decal classification does not change material kind");
    // Independent tag flags compose, including nonzero kinds; no decal-specific kind is introduced.
    KitSet(engine,"_smallDistanceEnabled",true);KitSet(engine,"_smallDiameter",100f);KitSet(engine,"_staticBoxPadding",.1f);KitSet(entry,"dynamic",false);
    foreach(byte kind in new byte[]{0,1,2})
    {
        KitSet(entry,"kind",kind);var box=KitCall(engine,"MakeBox",entry,all.bounds);uint tag=(uint)KitGet(box,"tag");
        Check(tag==((uint)kind|1024u|256u|(kind==1?0u:512u)),"decal tag composes with kind "+kind+", small-object and static-padding flags");
    }
    KitSet(entry,"kind",(byte)0);KitSet(entry,"dynamic",true);KitSet(engine,"_smallDistanceEnabled",false);KitSet(engine,"_staticBoxPadding",-1f);
    all.transform.position+=Vector3.right*20;Refresh(engine,0);
    Check((bool)KitGet(entry,"decal")&&(Tag(engine,0)&1024u)!=0,"decal tag survives geometry refresh and box rebuild");
    Check((Vector3)KitGet(((Array)KitGet(engine,"_boxes")).GetValue(0),"center")==all.bounds.center,"refresh rebuilt the box at the moved bounds");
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
