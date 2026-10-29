UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();
var s=AppDomain.CurrentDomain.GetData("FuckThisCulling.DecalVisibleShareGpuV1") as Dictionary<string,object>;if(s==null)throw new Exception("Fixture absent");
if((string)s["status"]=="PASS"&&((int)s["checks"]!=6136||(int)s["callbacks"]!=1512))throw new Exception("Decal visible-share GPU PASS count mismatch: checks="+s["checks"]+" callbacks="+s["callbacks"]);
return string.Join("\n",s.Select(kv=>kv.Key+"="+kv.Value));
