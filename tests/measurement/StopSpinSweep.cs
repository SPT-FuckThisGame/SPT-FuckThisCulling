// Stops an active RunSpinSweep.cs run: sets its stop flag (the run then restores overrides and writes partial output).
var s=AppDomain.CurrentDomain.GetData("FuckThisCulling.SpinSweep") as Dictionary<string,object>;
if(s==null||!(bool)s["active"])return "spin: not active";
s["stop"]=true;return "spin: stop requested";
