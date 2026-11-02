// Actual Plugin Awake/Update/LateUpdate, using a non-saving copy of installed config.
@@FIXTURE_KIT@@
const string root="@@OUT@@/measurement";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
if(!EditorApplication.isPlaying)throw new InvalidOperationException("Play Mode required");
if(Resources.FindObjectsOfTypeAll<MonoBehaviour>().Any(x=>x!=null&&x.GetType().FullName=="FuckThisCulling.Plugin"))throw new InvalidOperationException("A research plugin already exists");
if(AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementPlugin")!=null)throw new InvalidOperationException("Prior loader state exists");
var bep=Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
// Editor has no BepInEx preloader. Initialize paths before ConfigFile's static CoreConfig.
// A prior failed ConfigFile initializer needs a fresh Play domain; setting paths cannot repair it.
bep.GetType("BepInEx.Paths",true).GetMethod("SetExecutablePath",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{"@@SPT@@/EscapeFromTarkov.exe",root+"/runtime/BepInEx",null,null});
var a=Assembly.LoadFile("@@BASELINE_DLL@@");var type=a.GetType("FuckThisCulling.Plugin",true);var api=KitPluginApi(a);
var baseType=bep.GetType("BepInEx.BaseUnityPlugin",true);var configType=bep.GetType("BepInEx.Configuration.ConfigFile",true);
var cfg=Activator.CreateInstance(configType,new object[]{root+"/installed-config-before.cfg",false,null});
configType.GetProperty("SaveOnConfigSet").SetValue(cfg,false);
var go=new GameObject("Hi-Z current measurement plugin"){hideFlags=HideFlags.DontSave};go.SetActive(false);
try{
var plugin=go.AddComponent(type);
// Unity binds AddComponent(Type) by type name to the first FuckThisCulling assembly loaded in this Play session.
if(plugin.GetType().Assembly!=a)throw new InvalidOperationException("Unity resolved FuckThisCulling.Plugin to "+plugin.GetType().Assembly.Location+", not "+a.Location+"; load one build per fresh Play session");
baseType.GetField("<Config>k__BackingField",flags).SetValue(plugin,cfg);
go.SetActive(true);
if(!KitApiGet<Func<object,bool>>(api,"awakeFinished")(plugin))throw new InvalidOperationException("Actual Awake did not finish");
AppDomain.CurrentDomain.SetData("FuckThisCulling.MeasurementPlugin",new Dictionary<string,object>{{"plugin",plugin},{"go",go},{"assembly",a},{"status","ready"}});
return "Actual research plugin loaded; source="+a.Location+" mvid="+a.ManifestModule.ModuleVersionId+"; config is installed snapshot, SaveOnConfigSet=false; starts A";
}catch{Object.DestroyImmediate(go);throw;}
