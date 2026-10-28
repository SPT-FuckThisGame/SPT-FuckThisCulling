// Only the raid started by this follow-up, with a pre-raid backup, may be stopped.
if(AppDomain.CurrentDomain.GetData("FTFX.CullingStage25.RaidStart")==null)throw new InvalidOperationException("No owned research raid-start record; refusing to stop user Play session");
if(AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementCapture")!=null)throw new InvalidOperationException("Capture state exists; dispose through capture lifecycle first");
if(!System.IO.File.Exists("@@OUT@@/measurement/private-profile-before.json"))throw new InvalidOperationException("Pre-raid backup missing");
if(EditorApplication.isCompiling||EditorApplication.isUpdating)throw new InvalidOperationException("Editor busy");
EditorApplication.isPlaying=false;
return "Stopped owned research Play session for clean BepInEx bootstrap domain; normal SPT shutdown/profile effects may occur. Backup retained; no profile restore or deletion performed.";
