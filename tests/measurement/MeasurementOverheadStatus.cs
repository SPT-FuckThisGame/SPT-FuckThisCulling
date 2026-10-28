// Read-only method-body snippet: no polling loop, pause, export, files, or AppDomain mutation.
var state=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementOverhead") as Dictionary<string,object>;
var loader=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementPlugin") as Dictionary<string,object>;
string prefix="playing="+EditorApplication.isPlaying+" paused="+EditorApplication.isPaused+" loader="+(loader==null?"absent":Convert.ToString(loader["status"]));
if(state==null)return prefix+" overhead=absent";
var reader=state.ContainsKey("statusReader")?state["statusReader"] as Func<string>:null;
return prefix+" "+(reader==null?"overhead status reader absent":reader());
