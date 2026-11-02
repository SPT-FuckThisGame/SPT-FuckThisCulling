// Bridge snippet body, not a compiled class: scripts/Build-Assets.ps1 copies the shaders into the Unity
// project's temporary Assets/Editor/FuckThisCullingBuild folder and runs this file through
// scripts/Invoke-Bridge.ps1, which substitutes @@ASSETS@@ with this repository's assets directory.
const string asset="Assets/Editor/FuckThisCullingBuild/Visibility.compute";
const string maskAsset="Assets/Editor/FuckThisCullingBuild/ActorMask.shader";
const string bundleName="fuckthisculling";
const string output="@@ASSETS@@";
AssetDatabase.ImportAsset(asset,ImportAssetOptions.ForceSynchronousImport);
AssetDatabase.ImportAsset(maskAsset,ImportAssetOptions.ForceSynchronousImport);
var shader=AssetDatabase.LoadAssetAtPath<ComputeShader>(asset);
if(shader==null)throw new Exception("Missing compute asset.");
var maskShader=AssetDatabase.LoadAssetAtPath<Shader>(maskAsset);
if(maskShader==null)throw new Exception("Missing actor mask shader asset.");
if(ShaderUtil.ShaderHasError(maskShader)||!maskShader.isSupported)throw new Exception("Actor mask shader failed to compile or is unsupported.");
foreach(var m in ShaderUtil.GetComputeShaderMessages(shader))
    if(m.severity==UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)throw new Exception(m.message);
System.IO.Directory.CreateDirectory(output);
var manifest=BuildPipeline.BuildAssetBundles(output,new[]{new AssetBundleBuild{assetBundleName=bundleName,assetNames=new[]{asset,maskAsset}}},BuildAssetBundleOptions.ForceRebuildAssetBundle|BuildAssetBundleOptions.ChunkBasedCompression,BuildTarget.StandaloneWindows64);
if(manifest==null||!System.IO.File.Exists(System.IO.Path.Combine(output,bundleName)))throw new Exception("Bundle build failed.");
var bundle=AssetBundle.LoadFromFile(System.IO.Path.Combine(output,bundleName));
try
{
    var loaded=bundle.LoadAsset<ComputeShader>(asset);
    if(loaded==null)throw new Exception("Runtime compute bundle validation failed.");
    foreach(var kernel in new[]{"CopyDepth","ReduceDepth","TestBounds","TestCompact","FixtureDepth","MarkChangedWords","MergeOptic"})
        if(!loaded.HasKernel(kernel))throw new Exception("Runtime compute bundle lacks "+kernel);
    var loadedMask=bundle.LoadAsset<Shader>(maskAsset);
    if(loadedMask==null||!loadedMask.isSupported)throw new Exception("Runtime actor mask shader bundle validation failed.");
    var probe=new Material(loadedMask);
    try{if(probe.passCount!=1)throw new Exception("Actor mask shader must expose exactly the stencil pass.");}
    finally{UnityEngine.Object.DestroyImmediate(probe);}
}
finally{if(bundle!=null)bundle.Unload(true);}
return "FTC_BUNDLE_PASS Unity="+Application.unityVersion+" device="+SystemInfo.graphicsDeviceType;
