// CPU-only material metadata, box tags and registry refresh checks. No rendering or GPU resources.
EditorApplication.isPaused=true;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var engineType=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var hostType=assembly.GetType("FuckThisCulling.Plugin",true);
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
object Empty(Type type)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
void Set(object value,string name,object field)=>value.GetType().GetField(name,flags).SetValue(value,field);
object Get(object value,string name)=>value.GetType().GetField(name,flags).GetValue(value);
object Call(object value,string name,params object[] args)=>value.GetType().GetMethod(name,flags).Invoke(value,args);
var configType=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("BepInEx.Configuration.ConfigEntry`1")).First(t=>t!=null);
object Config<T>(T value){var config=Empty(configType.MakeGenericType(typeof(T)));Set(config,"_typedValue",value);return config;}
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Decal classification CPU fixture: "+why);}
var objects=new List<GameObject>();var materials=new List<Material>();
object Engine(int capacity)
{
    var host=Empty(hostType);Set(host,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode"),"D"));
    foreach(string name in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(host,name,Config(true));
    Set(host,"KeepShadows",Config(false));Set(host,"CoverJitterCycle",Config(false));Set(host,"StableQueries",Config(1));
    Set(host,"BoundsScale",Config(1f));Set(host,"BoundsPadding",Config(.1f));Set(host,"StaticBoundsPadding",Config(-1f));
    var engine=Empty(engineType);Set(engine,"_host",host);Set(engine,"_pc",Activator.CreateInstance(assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate"),true));
    Set(engine,"_mask",-1);Set(engine,"_registryReady",true);Set(engine,"_generation",1);Set(engine,"_pendingHead",-1);Set(engine,"_pendingTail",-1);
    Set(engine,"_boxSettingsCaptured",true);Set(engine,"_boxScale",1f);Set(engine,"_boxPadding",.1f);Set(engine,"_staticBoxPadding",-1f);
    foreach(string name in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline"})
    {var field=engineType.GetField(name,flags);field.SetValue(engine,Activator.CreateInstance(field.FieldType));}
    foreach(string name in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,name,new int[3]);
    Set(engine,"_boxes",Array.CreateInstance(engineType.GetNestedType("Box",BindingFlags.NonPublic),capacity));
    Set(engine,"_slots",Array.CreateInstance(engineType.GetNestedType("Slot",BindingFlags.NonPublic),3));Set(engine,"_applyQueue",new int[capacity]);
    Set(engine,"_deltaCache",Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),flags,null,new object[]{capacity},null));return engine;
}
MeshRenderer Renderer(string name,params Material[] shared)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);var renderer=go.GetComponent<MeshRenderer>();renderer.sharedMaterials=shared;return renderer;
}
Material MaterialFor(Shader shader){var material=new Material(shader);materials.Add(material);return material;}
uint Tag(object engine,int index)=>(uint)Get(((Array)Get(engine,"_boxes")).GetValue(index),"tag");
object Entry(object engine,int index)=>((System.Collections.IList)Get(engine,"_entries"))[index];
void Add(object engine,MeshRenderer renderer)=>Call(engine,"AddCandidate",renderer,renderer.GetComponent<MeshFilter>(),renderer.sharedMaterials);
void Refresh(object engine,int index){Set(engine,"_coveragePass",(int)Get(engine,"_coveragePass")+1);Call(engine,"RefreshDynamicEntry",index);}
void Classifies(Material[] shared,bool expected,string why)
{
    object[] args={shared,false};byte kind=(byte)engineType.GetMethod("MaterialKind",flags).Invoke(null,args);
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
    Add(engine,all);Add(engine,mixed);Add(engine,nondecal);
    var entry=Entry(engine,0);
    Check((bool)Get(entry,"preparedMetadata")&&(bool)Get(entry,"decal"),"prepared metadata carries decal classification into registration");
    Check((Tag(engine,0)&1024u)!=0,"all-Decal registration sets bit1024");
    Check((Tag(engine,1)&1024u)==0&&(Tag(engine,2)&1024u)==0,"mixed and non-Decal registrations leave bit1024 clear");
    Check((byte)Get(entry,"kind")==0&&(Tag(engine,0)&255u)==0,"decal classification does not change material kind");
    // Independent tag flags compose, including nonzero kinds; no decal-specific kind is introduced.
    Set(engine,"_smallDistanceEnabled",true);Set(engine,"_smallDiameter",100f);Set(engine,"_staticBoxPadding",.1f);Set(entry,"dynamic",false);
    foreach(byte kind in new byte[]{0,1,2})
    {
        Set(entry,"kind",kind);var box=Call(engine,"MakeBox",entry,all.bounds);uint tag=(uint)Get(box,"tag");
        Check(tag==((uint)kind|1024u|256u|(kind==1?0u:512u)),"decal tag composes with kind "+kind+", small-object and static-padding flags");
    }
    Set(entry,"kind",(byte)0);Set(entry,"dynamic",true);Set(engine,"_smallDistanceEnabled",false);Set(engine,"_staticBoxPadding",-1f);
    all.transform.position+=Vector3.right*20;Refresh(engine,0);
    Check((bool)Get(entry,"decal")&&(Tag(engine,0)&1024u)!=0,"decal tag survives geometry refresh and box rebuild");
    Check((Vector3)Get(((Array)Get(engine,"_boxes")).GetValue(0),"center")==all.bounds.center,"refresh rebuilt the box at the moved bounds");
    var parent=new GameObject("Decal classification refresh parent");objects.Add(parent);all.transform.SetParent(parent.transform,true);Refresh(engine,0);
    Check((bool)Get(entry,"decal")&&(Tag(engine,0)&1024u)!=0,"decal tag survives owner rebind and box rebuild");
    all.sharedMaterials=new[]{decal,ordinary};all.transform.SetParent(null,true);Refresh(engine,0);
    Check(!(bool)Get(entry,"decal")&&(Tag(engine,0)&1024u)==0,"owner revalidation clears decal metadata and tag for mixed replacements");
    all.sharedMaterials=new[]{decal,secondDecal};all.transform.SetParent(parent.transform,true);Refresh(engine,0);
    Check((bool)Get(entry,"decal")&&(Tag(engine,0)&1024u)!=0,"owner revalidation restores decal metadata and tag for all-Decal replacements");
    string result="DECAL_CLASSIFICATION_CPU_PASS checks="+checks+"; all-Decal, mixed/non-Decal/empty/null materials, independent kind/flag composition, registration and geometry/owner refresh rebuilds. CPU-only; no GPU or in-game visual acceptance.";
    System.IO.File.WriteAllText("@@OUT@@/decal-classification-cpu-fixture-"+assembly.GetName().Version.ToString(3)+".txt",result);return result;
}
finally
{
    foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);
    foreach(var material in materials)if(material!=null)Object.DestroyImmediate(material);
}
