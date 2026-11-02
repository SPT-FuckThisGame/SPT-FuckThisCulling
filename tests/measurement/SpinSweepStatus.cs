// Read-only status for RunSpinSweep.cs.
var s=AppDomain.CurrentDomain.GetData("FuckThisCulling.SpinSweep") as Dictionary<string,object>;
if(s==null)return "spin: none";
return "spin: active="+s["active"]+" status="+s["status"]+" phase="+s["phase"]+" frames="+s["frames"]+(s.ContainsKey("placed")?" placed="+s["placed"]:"")+" dir="+s["dir"]+(((string)s["error"]).Length>0?" error="+s["error"]:"");
