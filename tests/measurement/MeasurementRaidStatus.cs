// Read-only observation; never replays the guarded raid-start request.
var world=Comfort.Common.Singleton<EFT.GameWorld>.Instantiated?Comfort.Common.Singleton<EFT.GameWorld>.Instance:null;
var game=Comfort.Common.Singleton<EFT.AbstractGame>.Instantiated?Comfort.Common.Singleton<EFT.AbstractGame>.Instance:null;
var camera=Camera.main;var entry=AppDomain.CurrentDomain.GetData("FTFX.CullingStage25.RaidStart") as Dictionary<string,object>;
var task=entry!=null&&entry.ContainsKey("task")?entry["task"] as System.Threading.Tasks.Task:null;
var watcher=AppDomain.CurrentDomain.GetData("FTFX.CullingStage25.PauseAtSpawn") as Dictionary<string,object>;
var result="playing="+EditorApplication.isPlaying+" paused="+EditorApplication.isPaused+" compiling="+EditorApplication.isCompiling
+" game="+game?.Status+" location="+world?.LocationId+" alive="+(world?.MainPlayer?.HealthController?.IsAlive==true)
+" camera="+(camera==null?"none":camera.name+" "+camera.pixelWidth+"x"+camera.pixelHeight+" position="+camera.transform.position.ToString("R"))
+" entryTask="+task?.Status+" spawnWatch="+(watcher!=null&&watcher.ContainsKey("status")?watcher["status"]:"none")
+" SPT_DIR="+Environment.GetEnvironmentVariable("SPT_DIR")+" extraBundle="+Environment.GetEnvironmentVariable("TARKOVREBUILD_EXTRA_SHADER_BUNDLE")
+" sceneViewCulling="+SessionState.GetBool("TarkovRebuild.CullingFollowsSceneView",false)
+" device="+SystemInfo.graphicsDeviceType+" log="+Application.consoleLogPath;
System.IO.File.WriteAllText("@@OUT@@/measurement/raid-status.txt",result);
return result;
