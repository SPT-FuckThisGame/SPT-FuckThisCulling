UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();
var s=AppDomain.CurrentDomain.GetData("FuckThisCulling.NearZoneGpuV1") as Dictionary<string,object>;if(s==null)throw new Exception("Fixture absent");
if((string)s["status"]=="PASS"&&((int)s["checks"]!=840||(int)s["callbacks"]!=28))throw new Exception("Near-zone GPU PASS count mismatch: checks="+s["checks"]+" callbacks="+s["callbacks"]);
return string.Join("\n",s.Select(kv=>kv.Key+"="+kv.Value));
