param([string]$UnityProject)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
if([string]::IsNullOrWhiteSpace($UnityProject)){$UnityProject=$env:FTC_UNITY_PROJECT}
if([string]::IsNullOrWhiteSpace($UnityProject)){throw 'Set -UnityProject or FTC_UNITY_PROJECT to the Unity 2022.3.43f1 project.'}
$UnityProject=(Resolve-Path -LiteralPath $UnityProject).Path
$artifacts=Join-Path $root 'artifacts'
New-Item -ItemType Directory -Path $artifacts -Force|Out-Null
$target=Join-Path $UnityProject 'Assets/Editor/FuckThisCullingBuild/Visibility.compute'
$maskTarget=Join-Path $UnityProject 'Assets/Editor/FuckThisCullingBuild/ActorMask.shader'
if((Test-Path -LiteralPath $target) -or (Test-Path -LiteralPath $maskTarget)){throw 'Temporary build asset already exists; inspect before continuing.'}
try{
New-Item -ItemType Directory -Path (Split-Path $target) -Force|Out-Null
Copy-Item -LiteralPath (Join-Path $root 'assets/Visibility.compute') -Destination $target
Copy-Item -LiteralPath (Join-Path $root 'assets/ActorMask.shader') -Destination $maskTarget
$source=[IO.File]::ReadAllText((Join-Path $root 'unity/Editor/BuildAssets.cs'))
$start=$source.IndexOf('{',$source.IndexOf('public static void Build()'))+1
$end=$source.LastIndexOf('}', $source.LastIndexOf('}')-1)
$body=$source.Substring($start,$end-$start)
$output=(Join-Path $root 'assets').Replace('\','/')
$body=$body.Replace('Environment.GetEnvironmentVariable("FTC_ASSET_OUTPUT")','"'+$output+'"')
$code='AssetDatabase.ImportAsset("Assets/Editor/FuckThisCullingBuild/Visibility.compute",ImportAssetOptions.ForceSynchronousImport);AssetDatabase.ImportAsset("Assets/Editor/FuckThisCullingBuild/ActorMask.shader",ImportAssetOptions.ForceSynchronousImport);'+$body+'return "FTC_BUNDLE_PASS Unity="+Application.unityVersion;'
$snippet=Join-Path $artifacts 'build-bundle.cs'
[IO.File]::WriteAllText($snippet,$code)
    $result=& (Join-Path $PSScriptRoot 'Invoke-Bridge.ps1') -UnityProject $UnityProject -Snippet $snippet
    $result|Tee-Object -FilePath (Join-Path $artifacts 'bundle-build.txt')
    if($result -notmatch 'FTC_BUNDLE_PASS'){throw 'Bundle build did not confirm success.'}
    if($result -notmatch '2022\.3\.43f1'){throw 'Unexpected Unity version for runtime bundle.'}
    [ordered]@{unity='2022.3.43f1';computeSha256=(Get-FileHash -LiteralPath (Join-Path $root 'assets/Visibility.compute')).Hash;actorMaskSha256=(Get-FileHash -LiteralPath (Join-Path $root 'assets/ActorMask.shader')).Hash;bundleSha256=(Get-FileHash -LiteralPath (Join-Path $root 'assets/fuckthisculling')).Hash}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $root 'assets/bundle-receipt.json') -Encoding utf8
}finally{
    $cleanup=Join-Path $artifacts 'cleanup-bundle.cs'
    [IO.File]::WriteAllText($cleanup,'AssetDatabase.DeleteAsset("Assets/Editor/FuckThisCullingBuild/Visibility.compute");AssetDatabase.DeleteAsset("Assets/Editor/FuckThisCullingBuild/ActorMask.shader");if(AssetDatabase.IsValidFolder("Assets/Editor/FuckThisCullingBuild")&&AssetDatabase.FindAssets("",new[]{"Assets/Editor/FuckThisCullingBuild"}).Length==0)AssetDatabase.DeleteAsset("Assets/Editor/FuckThisCullingBuild");return "Build assets removed";')
    & (Join-Path $PSScriptRoot 'Invoke-Bridge.ps1') -UnityProject $UnityProject -Snippet $cleanup
}
