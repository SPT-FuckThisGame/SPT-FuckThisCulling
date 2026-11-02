UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();
var s=AppDomain.CurrentDomain.GetData("FuckThisCulling.ExactRefinementGpuV1") as Dictionary<string,object>;if(s==null)throw new Exception("Fixture absent");
if((string)s["status"]=="PASS"&&((int)s["checks"]!=216||(int)s["callbacks"]!=48))throw new Exception("Exact-refinement GPU PASS count mismatch: checks="+s["checks"]+" callbacks="+s["callbacks"]);
return string.Join("\n",s.Select(kv=>kv.Key+"="+kv.Value));
