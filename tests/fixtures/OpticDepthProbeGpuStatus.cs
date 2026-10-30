UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();
var s=AppDomain.CurrentDomain.GetData("FuckThisCulling.OpticDepthProbeGpuV1") as Dictionary<string,object>;if(s==null)throw new Exception("Fixture absent");
if((string)s["status"]=="PASS"&&((int)s["checks"]!=67||(int)s["callbacks"]!=8))throw new Exception("Optic-depth-probe GPU PASS count mismatch: checks="+s["checks"]+" callbacks="+s["callbacks"]);
return string.Join("\n",s.Select(kv=>kv.Key+"="+kv.Value));
