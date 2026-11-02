using System;
using System.IO;
using UnityEditor;
using UnityEngine;

public static class FuckThisCullingBuildAssets
{
    public static void Build()
    {
        var output=Environment.GetEnvironmentVariable("FTC_ASSET_OUTPUT");
        if(string.IsNullOrEmpty(output))throw new Exception("FTC_ASSET_OUTPUT is required.");
        const string asset="Assets/Editor/FuckThisCullingBuild/Visibility.compute";
        const string maskAsset="Assets/Editor/FuckThisCullingBuild/ActorMask.shader";
        var shader=AssetDatabase.LoadAssetAtPath<ComputeShader>(asset);
        if(shader==null)throw new Exception("Missing compute asset.");
        var maskShader=AssetDatabase.LoadAssetAtPath<Shader>(maskAsset);
        if(maskShader==null)throw new Exception("Missing actor mask shader asset.");
        if(ShaderUtil.ShaderHasError(maskShader)||!maskShader.isSupported)throw new Exception("Actor mask shader failed to compile or is unsupported.");
        foreach(var m in ShaderUtil.GetComputeShaderMessages(shader))
            if(m.severity==UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)throw new Exception(m.message);
        System.IO.Directory.CreateDirectory(output);
        var manifest=BuildPipeline.BuildAssetBundles(output,new[]{new AssetBundleBuild{assetBundleName="fuckthisculling",assetNames=new[]{asset,maskAsset}}},BuildAssetBundleOptions.ForceRebuildAssetBundle|BuildAssetBundleOptions.ChunkBasedCompression,BuildTarget.StandaloneWindows64);
        if(manifest==null||!System.IO.File.Exists(System.IO.Path.Combine(output,"fuckthisculling")))throw new Exception("Bundle build failed.");
        var bundle=AssetBundle.LoadFromFile(System.IO.Path.Combine(output,"fuckthisculling"));
        try
        {
            var loaded=bundle.LoadAsset<ComputeShader>(asset);
            if(loaded==null)throw new Exception("Runtime compute bundle validation failed.");
            foreach(var kernel in new[]{"TestCompact","CopyDepth","CopyDepthSnapshot","TestCompactRange","MarkChangedWordsRange"})
                if(!loaded.HasKernel(kernel))throw new Exception("Runtime compute bundle lacks "+kernel);
            var loadedMask=bundle.LoadAsset<Shader>(maskAsset);
            if(loadedMask==null||!loadedMask.isSupported)throw new Exception("Runtime actor mask shader bundle validation failed.");
            var probe=new Material(loadedMask);
            try{if(probe.passCount!=1)throw new Exception("Actor mask shader must expose exactly the stencil pass.");}
            finally{UnityEngine.Object.DestroyImmediate(probe);}
        }
        finally{if(bundle!=null)bundle.Unload(true);}
        Debug.Log("FTC_BUNDLE_PASS Unity="+Application.unityVersion+" device="+SystemInfo.graphicsDeviceType);
    }
}
