UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();
var s=AppDomain.CurrentDomain.GetData("FuckThisCulling.OrientedBoundsGpuV1") as Dictionary<string,object>;if(s==null)throw new Exception("Fixture absent");
if((string)s["status"]=="PASS"&&((int)s["checks"]!=594||(int)s["callbacks"]!=150))throw new Exception("Oriented-bounds GPU PASS count mismatch: checks="+s["checks"]+" callbacks="+s["callbacks"]);
return string.Join("\n",s.Select(kv=>kv.Key+"="+kv.Value));
