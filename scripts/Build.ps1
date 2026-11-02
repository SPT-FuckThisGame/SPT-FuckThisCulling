param([string]$SptInstallPath,[switch]$BuildAssets,[switch]$Install,[switch]$UseExistingBuild,[switch]$ReuseNative,[switch]$BuildOnly)
$ErrorActionPreference='Stop'
if($BuildOnly -and $Install){throw 'BuildOnly cannot install.'}
$root=Split-Path -Parent $PSScriptRoot
$project=Join-Path $root 'src/FuckThisCulling/FuckThisCulling.csproj'
$propertyArgs=@()
if(-not [string]::IsNullOrWhiteSpace($SptInstallPath)){$propertyArgs+=("-p:SptInstallPath=$SptInstallPath")}
$propertyJson=& dotnet msbuild $project -nologo -getProperty:Version -getProperty:FtcPluginGuid -getProperty:FtcPluginName -getProperty:FtcLegacyPluginGuid -getProperty:FtcSptLabel -getProperty:SptInstallPath @propertyArgs
if($LASTEXITCODE -ne 0){throw 'Could not resolve build properties from MSBuild.'}
$properties=($propertyJson -join [Environment]::NewLine)|ConvertFrom-Json
$properties=$properties.Properties
foreach($property in 'Version','FtcPluginGuid','FtcPluginName','FtcLegacyPluginGuid','FtcSptLabel','SptInstallPath'){
    if([string]::IsNullOrWhiteSpace($properties.$property)){throw ("Missing MSBuild property: $property. Set SptInstallPath with -SptInstallPath, Directory.Build.local.props, or SPT_INSTALL_PATH.")}
}
$SptInstallPath=$properties.SptInstallPath
if(-not [IO.Path]::IsPathRooted($SptInstallPath)){$SptInstallPath=Join-Path $root $SptInstallPath}
$name=$properties.FtcPluginName
$nativeName=$name+'Timing.dll'
$bundleName=$name.ToLowerInvariant()
$artifacts=Join-Path $root 'artifacts'
New-Item -ItemType Directory -Path $artifacts -Force|Out-Null
if($BuildAssets){& (Join-Path $PSScriptRoot 'Build-Assets.ps1')}
$bundle=Join-Path $root ('assets/'+$bundleName)
$bundleReceipt=Join-Path $root 'assets/bundle-receipt.json'
if(-not(Test-Path -LiteralPath $bundleReceipt)){throw 'Build and verify the Unity asset bundle first; bundle-receipt.json is missing.'}
$asset=Get-Content -LiteralPath $bundleReceipt -Raw|ConvertFrom-Json
if($asset.computeSha256 -ne (Get-FileHash -LiteralPath (Join-Path $root 'assets/Visibility.compute')).Hash -or $asset.actorMaskSha256 -ne (Get-FileHash -LiteralPath (Join-Path $root 'assets/ActorMask.shader')).Hash -or $asset.bundleSha256 -ne (Get-FileHash -LiteralPath $bundle).Hash){throw 'Compute/actor-mask/bundle hash receipt mismatch. Rebuild assets.'}
$output=Join-Path $root 'src/FuckThisCulling/bin/Release/netstandard2.1'
$sourceFiles=@(Get-ChildItem -LiteralPath (Join-Path $root 'src/FuckThisCulling'),(Join-Path $root 'native') -File)
$sourceFiles+=@(Get-ChildItem -LiteralPath $root -File|Where-Object {$_.Name -like 'Directory.Build.*props' -or $_.Name -like 'Directory.Build.*targets'})
$sourceHashes=@($sourceFiles|Sort-Object FullName|ForEach-Object{[pscustomobject]@{file=$_.FullName.Substring($root.Length+1).Replace('\','/');sha256=(Get-FileHash -LiteralPath $_.FullName).Hash}})
if($UseExistingBuild){
    # Editor fixtures keep the tested native DLL loaded. Repack/install only
    # when both binary and compile-source receipts still match.
    $prior=Get-Content -LiteralPath (Join-Path $root 'artifacts/build-receipt.json') -Raw|ConvertFrom-Json
    if($prior.plugin -ne $properties.FtcPluginGuid -or $prior.version -ne $properties.Version){throw 'Existing build receipt has a different plugin identity or version.'}
    if(@(Compare-Object @($prior.source.file) @($sourceHashes.file)).Count){throw 'Compile source file list changed. Rebuild managed and native binaries.'}
    foreach($entry in $prior.source){if($entry.sha256 -ne (Get-FileHash -LiteralPath (Join-Path $root $entry.file)).Hash){throw ('Compile source changed: '+$entry.file)}}
    foreach($entry in $prior.files|Where-Object file -like '*.dll'){if($entry.sha256 -ne (Get-FileHash -LiteralPath (Join-Path $output $entry.file)).Hash){throw ('Built binary changed: '+$entry.file)}}
}else{
& dotnet build $project -c Release --nologo "-p:SptInstallPath=$SptInstallPath"
if($LASTEXITCODE -ne 0){throw 'Managed build failed'}
if($ReuseNative){
    $prior=Get-Content -LiteralPath (Join-Path $root 'artifacts/build-receipt.json') -Raw|ConvertFrom-Json
    $nativeReceipt=$prior.source|Where-Object file -eq 'native/GpuTiming.cpp'
    $nativeBinary=$prior.files|Where-Object file -eq $nativeName
    if(-not $nativeReceipt -or -not $nativeBinary -or $nativeReceipt.sha256 -ne (Get-FileHash -LiteralPath (Join-Path $root 'native/GpuTiming.cpp')).Hash -or $nativeBinary.sha256 -ne (Get-FileHash -LiteralPath (Join-Path $output $nativeName)).Hash){throw 'Native reuse requires unchanged source and verified native binary.'}
}else{
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs=& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if(-not $vs){throw 'Existing MSVC x64 toolchain required'}
$vcvars=Join-Path $vs 'VC/Auxiliary/Build/vcvars64.bat'
$nativeSource=Join-Path $root 'native/GpuTiming.cpp'
Push-Location -LiteralPath $output
try{
    $command='"'+$vcvars+'" >nul && cl.exe /nologo /std:c++17 /O2 /EHsc /MT /LD "'+$nativeSource+'" /Fe:"'+$nativeName+'" /link d3d11.lib'
    & cmd.exe /d /s /c $command
    if($LASTEXITCODE -ne 0){throw 'Native timing build failed'}
}finally{Pop-Location}
}
}
# Metadata-only verification never initializes the plugin inside the build process.
Add-Type -Path (Join-Path $SptInstallPath 'BepInEx/core/Mono.Cecil.dll')
$managed=Join-Path $output ($name+'.dll')
$assembly=[Mono.Cecil.AssemblyDefinition]::ReadAssembly($managed)
try{
    $plugin=$assembly.MainModule.Types|Where-Object FullName -eq ($name+'.Plugin')
    if(-not $plugin){throw 'Plugin type is missing from the runtime assembly.'}
    $identity=@($plugin.CustomAttributes|Where-Object {$_.AttributeType.FullName -eq 'BepInEx.BepInPlugin'})
    if($identity.Count -ne 1){throw 'Runtime plugin must declare exactly one BepInPlugin attribute.'}
    $identity=$identity[0]
    $version=$identity.ConstructorArguments[2].Value
    if($version -ne $properties.Version -or $identity.ConstructorArguments[0].Value -ne $properties.FtcPluginGuid -or $identity.ConstructorArguments[1].Value -ne $name){throw 'Plugin metadata differs from MSBuild properties.'}
    $incompatible=@($plugin.CustomAttributes|Where-Object {$_.AttributeType.FullName -eq 'BepInEx.BepInIncompatibility' -and $_.ConstructorArguments[0].Value -eq $properties.FtcLegacyPluginGuid})
    if($incompatible.Count -ne 1){throw 'Runtime plugin must declare incompatibility with the legacy plugin GUID.'}
    if($assembly.MainModule.AssemblyReferences|Where-Object {$_.Name -like 'UnityEditor*'}){throw 'Runtime assembly references UnityEditor'}
    $mvid=$assembly.MainModule.Mvid.ToString()
}finally{$assembly.Dispose()}
if($BuildOnly){Write-Output "Release build and metadata verified: $managed ($version); no package or install.";return}
$files=[ordered]@{}
$files[$name+'.dll']=$managed
$files[$nativeName]=Join-Path $output $nativeName
$files[$bundleName]=$bundle
$files['LICENSE']=Join-Path $root 'LICENSE'
$hashes=@($files.Keys|ForEach-Object{[pscustomobject]@{file=$_;sha256=(Get-FileHash -LiteralPath $files[$_]).Hash;bytes=(Get-Item -LiteralPath $files[$_]).Length}})
$receipt=[ordered]@{plugin=$properties.FtcPluginGuid;version=$version;mvid=$mvid;unity=$asset.unity;assemblyCSharpSha256=(Get-FileHash -LiteralPath (Join-Path $SptInstallPath 'EscapeFromTarkov_Data/Managed/Assembly-CSharp.dll')).Hash;postprocessingSha256=(Get-FileHash -LiteralPath (Join-Path $SptInstallPath 'EscapeFromTarkov_Data/Managed/Unity.Postprocessing.Runtime.dll')).Hash;computeSha256=$asset.computeSha256;actorMaskSha256=$asset.actorMaskSha256;files=$hashes;source=$sourceHashes;defaultMode='A';liveClientValidated=$false}
$receiptFile=Join-Path $root 'artifacts/build-receipt.json'
$receipt|ConvertTo-Json -Depth 8|Set-Content -LiteralPath $receiptFile -Encoding utf8
$files['build-receipt.json']=$receiptFile
$zip=Join-Path $artifacts ("$name-$version-$($properties.FtcSptLabel).zip")
Add-Type -AssemblyName System.IO.Compression.FileSystem
if(Test-Path -LiteralPath $zip){Remove-Item -LiteralPath $zip}
$stream=[IO.File]::Open($zip,[IO.FileMode]::CreateNew);$archive=[IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create)
try{foreach($file in $files.Keys){[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$files[$file],('BepInEx/plugins/'+$name+'/'+$file),[IO.Compression.CompressionLevel]::Optimal)|Out-Null}}
finally{$archive.Dispose();$stream.Dispose()}
if($Install){
    if(Get-Process EscapeFromTarkov -ErrorAction SilentlyContinue){throw 'Game is running. Close it before installation; this script never closes it.'}
    # The legacy folder would load a second plugin and double-patch the same writers.
    $legacyDirectory=Join-Path $SptInstallPath 'BepInEx/plugins/TarkovHiZCulling'
    if(Test-Path -LiteralPath $legacyDirectory){throw ("Legacy plugin conflict: remove '$legacyDirectory' before installation. This script will not remove it.")}
    $destination=Join-Path $SptInstallPath ('BepInEx/plugins/'+$name)
    New-Item -ItemType Directory -Path $destination -Force|Out-Null
    $existing=@($files.Keys|Where-Object {Test-Path -LiteralPath (Join-Path $destination $_)})
    if($existing.Count){
        $backup=Join-Path $root ('artifacts/install-backup-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff'))
        New-Item -ItemType Directory -Path $backup|Out-Null
        foreach($file in $existing){Copy-Item -LiteralPath (Join-Path $destination $file) -Destination (Join-Path $backup $file)}
    }
    foreach($file in $files.Keys){Copy-Item -LiteralPath $files[$file] -Destination (Join-Path $destination $file) -Force}
    foreach($file in $files.Keys){if((Get-FileHash -LiteralPath $files[$file]).Hash -ne (Get-FileHash -LiteralPath (Join-Path $destination $file)).Hash){throw ('Installed hash mismatch: '+$file)}}
    [ordered]@{destination=$destination;version=$version;verifiedFiles=$files.Count;installedUtc=[DateTime]::UtcNow.ToString('o');liveClientValidated=$false;files=$hashes}|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $root 'artifacts/install-receipt.json') -Encoding utf8
    Write-Output "Installed and hash-verified $($files.Count) files at $destination. Hi-Z prepares while a raid loads and starts with it when 1. Hi-Z culling -> Enable HiZ culling is ticked."
}
Write-Output "Package: $zip"
