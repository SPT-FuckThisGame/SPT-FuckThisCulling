// Read-only method-body snippet. Does not pause, export, write files, or mutate AppDomain state.
var state=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementMotionSweep") as Dictionary<string,object>;
var loader=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementPlugin") as Dictionary<string,object>;
string prefix="playing="+EditorApplication.isPlaying+" paused="+EditorApplication.isPaused+" loader="+(loader==null?"absent":Convert.ToString(loader["status"]));
if(state==null)return prefix+" motionSweep=absent";
var reader=state.ContainsKey("statusReader")?state["statusReader"] as Func<string>:null;
return prefix+" "+(reader==null?"motion sweep status reader absent":reader());
