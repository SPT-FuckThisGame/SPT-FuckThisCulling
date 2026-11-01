// Method-body snippet. Asks an active motion sweep to stop at its next Editor tick: it pauses, exports the rows recorded so far
// (finish.reason=explicit stop requested; the script is incomplete) and restores owned state. Does not end the raid or Play Mode.
var state=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementMotionSweep") as Dictionary<string,object>;
if(state==null||!state.ContainsKey("active")||!(bool)state["active"])return "No active motion sweep";
if(!state.ContainsKey("requestStop"))throw new InvalidOperationException("Motion sweep state has no requestStop action");
((Action)state["requestStop"])();
return "Stop requested; poll MotionSweepStatus until active=False";
