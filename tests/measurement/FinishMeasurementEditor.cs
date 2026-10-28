// Restore the original outside-Play paused state after owned measurement cleanup.
if(EditorApplication.isPlaying||EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Play session still active; do not stop unrelated gameplay here");
if(Resources.FindObjectsOfTypeAll<EFT.GameWorld>().Any(x=>x!=null&&x.gameObject.scene.IsValid()&&x.gameObject.scene.isLoaded))throw new InvalidOperationException("Live GameWorld still exists");
if(Resources.FindObjectsOfTypeAll<MonoBehaviour>().Any(x=>x!=null&&x.GetType().FullName=="FuckThisCulling.Plugin"))throw new InvalidOperationException("Research plugin remains in Editor");
EditorApplication.isPaused=true;
return "Editor restored: playing=false paused="+EditorApplication.isPaused+" worlds=0 researchPlugins=0; SPT_DIR="+Environment.GetEnvironmentVariable("SPT_DIR")+"; extraBundle="+Environment.GetEnvironmentVariable("TARKOVREBUILD_EXTRA_SHADER_BUNDLE")+"; no server stopped, scene saved, or profile restored";
