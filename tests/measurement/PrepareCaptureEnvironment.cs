// Values from SPT-FuckTheseRays/artifacts/p4-editor/setup/launch-unity.ps1.
// Process environment only; no user/project environment or profile files changed.
if(Comfort.Common.Singleton<EFT.GameWorld>.Instantiated||Comfort.Common.Singleton<EFT.AbstractGame>.Instantiated)
    throw new InvalidOperationException("Live game/world exists; refusing to stop Play Mode for environment correction.");
const string spt="@@SPT@@";
const string extra="@@UNITY_PROJECT@@/Share/Shaders/tarkovrebuild-extra-shaders";
if(!System.IO.Directory.Exists(spt)||!System.IO.File.Exists(extra)||!System.IO.File.Exists(spt+"/EscapeFromTarkov_Data/StreamingAssets/Windows/shaders"))
    throw new InvalidOperationException("Recorded SPT/shader prerequisites are missing.");
Environment.SetEnvironmentVariable("SPT_DIR",spt);
Environment.SetEnvironmentVariable("TARKOVREBUILD_EXTRA_SHADER_BUNDLE",extra);
bool stopping=EditorApplication.isPlaying||EditorApplication.isPlayingOrWillChangePlaymode;
if(stopping)EditorApplication.isPlaying=false;
return "Configured SPT_DIR="+spt+"; TARKOVREBUILD_EXTRA_SHADER_BUNDLE="+extra+"; "+(stopping?"stopping raid-free Play; fresh guarded Play entry required":"ready for fresh guarded Play entry")+"; no scene saved or profile modified by this snippet";
