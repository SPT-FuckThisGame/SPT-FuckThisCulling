// Method-body snippet. Never ends the raid or Play Mode. Active captures must finish or requestStop first.
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
var capture=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementCapture") as Dictionary<string,object>;
if(capture!=null&&capture.ContainsKey("active")&&(bool)capture["active"])throw new InvalidOperationException("Refusing to dispose an active capture. Invoke ((Action)capture[\"requestStop\"])(), then wait for inactive status.");
var loader=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementPlugin") as Dictionary<string,object>;
if(loader==null)throw new InvalidOperationException("No owned measurement plugin loader state; refusing to discover or destroy unrelated plugins");
var plugin=loader["plugin"] as MonoBehaviour;var go=loader["go"] as GameObject;var assembly=loader["assembly"] as Assembly;
if(plugin!=null&&(go==null||plugin.gameObject!=go||plugin.GetType().Assembly!=assembly))throw new InvalidOperationException("Owned plugin identity mismatch; refusing disposal");
if(plugin!=null){
    var type=plugin.GetType();var benchmark=type.GetField("_benchmark",flags).GetValue(plugin);
    if(benchmark!=null&&(bool)benchmark.GetType().GetProperty("Active",flags).GetValue(benchmark,null))throw new InvalidOperationException("Benchmark active outside capture state; stop/export explicitly before disposal");
    if(type.GetField("ActiveRuntimeMeasurement",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic).GetValue(null)!=null)throw new InvalidOperationException("Runtime measurement active; stop/export explicitly before disposal");
    var config=type.BaseType.GetProperty("Config",flags).GetValue(plugin,null);
    config.GetType().GetProperty("SaveOnConfigSet").SetValue(config,false,null);
    var setMode=type.GetMethod("SetMode",flags);setMode.Invoke(plugin,new[]{Enum.ToObject(setMode.GetParameters()[0].ParameterType,0)});
}
// Restore original per-loader pose/settings/toggle; always A, never recreate a former suppression engine.
if(loader.ContainsKey("baselineRestore"))((Action)loader["baselineRestore"])();
else if(capture!=null&&capture.ContainsKey("restore"))((Action)capture["restore"])();
if(capture!=null){
    if(capture.ContainsKey("preCull"))Camera.onPreCull-=(Camera.CameraCallback)capture["preCull"];
    if(capture.ContainsKey("postRender"))Camera.onPostRender-=(Camera.CameraCallback)capture["postRender"];
    if(capture.ContainsKey("editorTick"))EditorApplication.update-=(EditorApplication.CallbackFunction)capture["editorTick"];
}
if(plugin!=null)Object.DestroyImmediate(plugin);
// Do not destroy foreign components or children someone attached to the owned shell.
bool retainedShell=go!=null&&(go.transform.childCount!=0||go.GetComponents<Component>().Any(c=>!(c is Transform)));
if(go!=null&&!retainedShell)Object.DestroyImmediate(go);
AppDomain.CurrentDomain.SetData("FuckThisCulling.MeasurementCapture",null);
AppDomain.CurrentDomain.SetData("FuckThisCulling.MeasurementNext",null);
AppDomain.CurrentDomain.SetData("FuckThisCulling.MeasurementViewLabel",null);
AppDomain.CurrentDomain.SetData("FuckThisCulling.MeasurementPlugin",null);
return "Disposed only owned research plugin; restored A and original settings/pose/toggle; capture state cleared; raid/Play Mode untouched; shellRetainedForForeignAttachments="+retainedShell+". Loaded snippet/plugin assemblies remain resident until domain reload.";
