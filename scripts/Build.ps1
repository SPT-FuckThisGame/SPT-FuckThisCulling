<#
.SYNOPSIS
Builds, verifies, packages and optionally installs FuckThisCulling.
.DESCRIPTION
Identity (name, version, GUID, SPT label) and SptInstallPath come from MSBuild (Directory.Build.props);
SptInstallPath defaults to TARKOV_SPT_INSTALL. Builds the managed plugin and the native timing DLL, verifies
the plugin metadata, and writes artifacts/release/<Name>-<Version>-<SptLabel>-<treehash12>.zip with the sibling
<zip>.receipt.json. <treehash12> is the first 12 hex digits of the git tree of the working tree (tracked and
untracked, non-ignored files). The build fails when the tree cannot be hashed or changes while building.
Payload: BepInEx/plugins/<Name>/ with the managed DLL, native timing DLL, compute bundle and LICENSE. Never .pdb or receipts.
-Install refuses while EscapeFromTarkov runs, overwrites the payload files in place (no backup, nothing deleted),
verifies the installed hashes and writes artifacts/install-receipt.json.
.PARAMETER SptInstallPath
Explicit SPT install root; passed to MSBuild as -p:SptInstallPath.
.PARAMETER BuildAssets
Rebuild the Unity asset bundle first (scripts/Build-Assets.ps1; needs TARKOV_UNITY_RECOMP and the bridge).
.PARAMETER BuildOnly
Stop after the build and metadata verification; no package, no install.
.PARAMETER Install
Copy the packaged payload into the SPT install.
.PARAMETER SkipBuild
Package the existing build output without compiling. Only accepted when the newest matching release receipt
still matches the compile sources and the built DLLs (an Editor may have the native helper loaded).
.PARAMETER ReuseNative
Compile managed code but keep the existing native DLL; requires the newest matching release receipt to match
the native source and binary hashes.
#>
[CmdletBinding()]
param(
    [string]$SptInstallPath,
    [switch]$BuildAssets,
    [switch]$BuildOnly,
    [switch]$Install,
    [switch]$SkipBuild,
    [switch]$ReuseNative
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
if ($BuildOnly -and $Install) { throw 'BuildOnly cannot install.' }
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/FuckThisCulling/FuckThisCulling.csproj'

function Get-Sha256Hex([string]$Path) { return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant() }

function Write-Utf8([string]$Path, [string]$Text) { [IO.File]::WriteAllText($Path, $Text, [Text.UTF8Encoding]::new($false)) }

function Get-WorkingTreeHash([string]$RepositoryRoot) {
    # Git tree of the working tree, built in a throwaway copy of the index so the real index stays untouched.
    $gitDirectory = ([string](& git -C $RepositoryRoot rev-parse --absolute-git-dir)).Trim()
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($gitDirectory)) { throw 'Cannot locate the git directory for package naming.' }
    $realIndex = Join-Path $gitDirectory 'index'
    $temporaryIndex = Join-Path ([IO.Path]::GetTempPath()) ('ftc-tree-' + [Guid]::NewGuid().ToString('N'))
    $previousIndex = $env:GIT_INDEX_FILE
    try {
        if (Test-Path -LiteralPath $realIndex -PathType Leaf) { Copy-Item -LiteralPath $realIndex -Destination $temporaryIndex }
        $env:GIT_INDEX_FILE = $temporaryIndex
        & git -C $RepositoryRoot add -A | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'git add failed while hashing the working tree.' }
        $tree = ([string](& git -C $RepositoryRoot write-tree)).Trim()
        if ($LASTEXITCODE -ne 0 -or $tree -notmatch '^[0-9a-f]{40,64}$') { throw 'git write-tree failed while hashing the working tree.' }
        return $tree.Substring(0, 12)
    } finally {
        if ($null -eq $previousIndex) { Remove-Item -LiteralPath Env:GIT_INDEX_FILE -ErrorAction SilentlyContinue } else { $env:GIT_INDEX_FILE = $previousIndex }
        Remove-Item -LiteralPath $temporaryIndex -Force -ErrorAction SilentlyContinue
    }
}

# --- identity and install path from MSBuild ----------------------------------------------------------
$propertyArgs = @()
if (-not [string]::IsNullOrWhiteSpace($SptInstallPath)) { $propertyArgs += "-p:SptInstallPath=$SptInstallPath" }
$propertyJson = & dotnet msbuild $project -nologo -getProperty:Version -getProperty:PluginGuid -getProperty:PluginName -getProperty:ModName -getProperty:SptLabel -getProperty:SptInstallPath @propertyArgs
if ($LASTEXITCODE -ne 0) { throw 'Could not resolve build properties from MSBuild.' }
$properties = (($propertyJson -join [Environment]::NewLine) | ConvertFrom-Json).Properties
foreach ($property in 'Version', 'PluginGuid', 'PluginName', 'ModName', 'SptLabel', 'SptInstallPath') {
    if ([string]::IsNullOrWhiteSpace($properties.$property)) { throw "Missing MSBuild property: $property. Set TARKOV_SPT_INSTALL or pass -SptInstallPath." }
}
if ($properties.Version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw "Version '$($properties.Version)' is not semver (1.2.3 or 1.2.3-beta.1)." }
$SptInstallPath = $properties.SptInstallPath
if (-not [IO.Path]::IsPathRooted($SptInstallPath)) { $SptInstallPath = Join-Path $root $SptInstallPath }
$name = $properties.ModName
$nativeName = $name + 'Timing.dll'
$bundleName = $name.ToLowerInvariant()
$artifacts = Join-Path $root 'artifacts'
$releaseRoot = Join-Path $artifacts 'release'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null

if ($BuildAssets) { & (Join-Path $PSScriptRoot 'Build-Assets.ps1') }
$bundle = Join-Path $root ('assets/' + $bundleName)
$bundleReceipt = Join-Path $root 'assets/bundle-receipt.json'
if (-not (Test-Path -LiteralPath $bundleReceipt)) { throw 'Build and verify the Unity asset bundle first; bundle-receipt.json is missing.' }
$asset = Get-Content -LiteralPath $bundleReceipt -Raw | ConvertFrom-Json
if ($asset.computeSha256 -ne (Get-FileHash -LiteralPath (Join-Path $root 'assets/Visibility.compute')).Hash -or $asset.actorMaskSha256 -ne (Get-FileHash -LiteralPath (Join-Path $root 'assets/ActorMask.shader')).Hash -or $asset.bundleSha256 -ne (Get-FileHash -LiteralPath $bundle).Hash) { throw 'Compute/actor-mask/bundle hash receipt mismatch. Rebuild assets.' }

# --- git tree hash at the start of the build (packaging only) ---------------------------------------------
$treeHash = $null
$gitHead = $null
if (-not $BuildOnly) {
    $null = & git --version
    if ($LASTEXITCODE -ne 0) { throw 'git is required to name the package.' }
    $top = ([string](& git -C $root rev-parse --show-toplevel 2>$null)).Trim()
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($top)) { throw "$root is not a git repository; the package name needs the tree hash." }
    if ([IO.Path]::GetFullPath($top).TrimEnd('\', '/') -ne [IO.Path]::GetFullPath($root).TrimEnd('\', '/')) { throw "The git repository root ($top) is not the project root ($root); the package hash would cover the wrong tree." }
    $treeHash = Get-WorkingTreeHash $root
    $head = ([string](& git -C $root rev-parse --verify -q HEAD 2>$null)).Trim()
    if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($head)) { $gitHead = $head }
}

# --- build ------------------------------------------------------------------------------------------------
$output = Join-Path $root 'src/FuckThisCulling/bin/Release/netstandard2.1'
$srcRoot = Join-Path $root 'src/FuckThisCulling'
$sourceFiles = @(Get-ChildItem -LiteralPath $srcRoot -File -Recurse | Where-Object { $_.FullName.Substring($srcRoot.Length + 1) -notmatch '^(bin|obj)[\\/]' })
$sourceFiles += @(Get-ChildItem -LiteralPath (Join-Path $root 'native') -File)
$sourceFiles += @(Get-ChildItem -LiteralPath $root -File | Where-Object { $_.Name -in 'Directory.Build.props', 'Directory.Build.targets' })
$sourceHashes = @($sourceFiles | Sort-Object FullName | ForEach-Object { [pscustomobject]@{ file = $_.FullName.Substring($root.Length + 1).Replace('\', '/'); sha256 = (Get-FileHash -LiteralPath $_.FullName).Hash } })

function Get-PriorReceipt {
    # The tree hash in the name changes with every edit, so the newest receipt for this identity is the prior build.
    $pattern = "$name-$($properties.Version)-$($properties.SptLabel)-*.zip.receipt.json"
    $candidates = @(Get-ChildItem -LiteralPath $releaseRoot -Filter $pattern -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc -Descending)
    if ($candidates.Count -eq 0) { throw "No prior release receipt ($pattern) under artifacts/release; run a full build first." }
    return (Get-Content -LiteralPath $candidates[0].FullName -Raw | ConvertFrom-Json)
}

if ($SkipBuild) {
    # Editor fixtures keep the tested native DLL loaded. Repack/install only when both binary and compile-source receipts still match.
    $prior = Get-PriorReceipt
    if ($prior.plugin -ne $properties.PluginGuid -or $prior.version -ne $properties.Version) { throw 'Existing release receipt has a different plugin identity or version.' }
    if (@(Compare-Object @($prior.source.file) @($sourceHashes.file)).Count) { throw 'Compile source file list changed. Rebuild managed and native binaries.' }
    foreach ($entry in $prior.source) { if ($entry.sha256 -ne (Get-FileHash -LiteralPath (Join-Path $root $entry.file)).Hash) { throw ('Compile source changed: ' + $entry.file) } }
    foreach ($entry in $prior.entries | Where-Object { $_.path -like '*.dll' }) {
        $leaf = Split-Path -Leaf $entry.path
        if ($entry.sha256 -ne (Get-FileHash -LiteralPath (Join-Path $output $leaf)).Hash) { throw ('Built binary changed: ' + $leaf) }
    }
} else {
    & dotnet build $project -c Release --nologo "-p:SptInstallPath=$SptInstallPath"
    if ($LASTEXITCODE -ne 0) { throw 'Managed build failed' }
    if ($ReuseNative) {
        $prior = Get-PriorReceipt
        $nativeReceipt = $prior.source | Where-Object file -eq 'native/GpuTiming.cpp'
        $nativeBinary = $prior.entries | Where-Object { (Split-Path -Leaf $_.path) -eq $nativeName }
        if (-not $nativeReceipt -or -not $nativeBinary -or $nativeReceipt.sha256 -ne (Get-FileHash -LiteralPath (Join-Path $root 'native/GpuTiming.cpp')).Hash -or $nativeBinary.sha256 -ne (Get-FileHash -LiteralPath (Join-Path $output $nativeName)).Hash) { throw 'Native reuse requires unchanged source and verified native binary.' }
    } else {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
        $vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if (-not $vs) { throw 'Existing MSVC x64 toolchain required' }
        $vcvars = Join-Path $vs 'VC/Auxiliary/Build/vcvars64.bat'
        $nativeSource = Join-Path $root 'native/GpuTiming.cpp'
        Push-Location -LiteralPath $output
        try {
            $command = '"' + $vcvars + '" >nul && cl.exe /nologo /std:c++17 /O2 /EHsc /MT /LD "' + $nativeSource + '" /Fe:"' + $nativeName + '" /link d3d11.lib'
            & cmd.exe /d /s /c $command
            if ($LASTEXITCODE -ne 0) { throw 'Native timing build failed' }
        } finally { Pop-Location }
    }
}

# Metadata-only verification never initializes the plugin inside the build process.
Add-Type -Path (Join-Path $SptInstallPath 'BepInEx/core/Mono.Cecil.dll')
$managed = Join-Path $output ($name + '.dll')
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($managed)
try {
    $plugin = $assembly.MainModule.Types | Where-Object FullName -eq ($name + '.Plugin')
    if (-not $plugin) { throw 'Plugin type is missing from the runtime assembly.' }
    $identity = @($plugin.CustomAttributes | Where-Object { $_.AttributeType.FullName -eq 'BepInEx.BepInPlugin' })
    if ($identity.Count -ne 1) { throw 'Runtime plugin must declare exactly one BepInPlugin attribute.' }
    $identity = $identity[0]
    $version = $identity.ConstructorArguments[2].Value
    if ($version -ne $properties.Version -or $identity.ConstructorArguments[0].Value -ne $properties.PluginGuid -or $identity.ConstructorArguments[1].Value -ne $properties.PluginName) { throw 'Plugin metadata differs from MSBuild properties.' }
    if ($assembly.MainModule.AssemblyReferences | Where-Object { $_.Name -like 'UnityEditor*' }) { throw 'Runtime assembly references UnityEditor' }
    $mvid = $assembly.MainModule.Mvid.ToString()
} finally { $assembly.Dispose() }
if ($BuildOnly) { Write-Output "Release build and metadata verified: $managed ($version); no package or install."; return }
if ((Get-WorkingTreeHash $root) -ne $treeHash) { throw 'Working tree changed during the build; run again.' }

# --- payload: zip entry -> source file ---------------------------------------------------------------------
$payload = [ordered]@{}
$payload["BepInEx/plugins/$name/$name.dll"] = $managed
$payload["BepInEx/plugins/$name/$nativeName"] = Join-Path $output $nativeName
$payload["BepInEx/plugins/$name/$bundleName"] = $bundle
$payload["BepInEx/plugins/$name/LICENSE"] = Join-Path $root 'LICENSE'
$expectedHashes = [ordered]@{}
foreach ($entry in $payload.Keys) {
    if ($entry -like '*.pdb') { throw "Release payloads never ship .pdb files: $entry" }
    if (-not (Test-Path -LiteralPath $payload[$entry] -PathType Leaf)) { throw "Missing payload source for ${entry}: $($payload[$entry])" }
    $expectedHashes[$entry] = Get-Sha256Hex $payload[$entry]
}

# --- zip ----------------------------------------------------------------------------------------------------
New-Item -ItemType Directory -Path $releaseRoot -Force | Out-Null
$zip = Join-Path $releaseRoot "$name-$version-$($properties.SptLabel)-$treeHash.zip"
foreach ($stale in $zip, "$zip.receipt.json") { if (Test-Path -LiteralPath $stale) { Remove-Item -LiteralPath $stale } }
$stream = [IO.File]::Open($zip, [IO.FileMode]::CreateNew)
$archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($entry in $payload.Keys) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $payload[$entry], $entry, [IO.Compression.CompressionLevel]::Optimal) }
} finally { $archive.Dispose(); $stream.Dispose() }

# --- verify the zip: exact entry list and content hashes -----------------------------------------------------
$expectedNames = @($payload.Keys | Sort-Object { $_ } -CaseSensitive)
$read = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $actualNames = @($read.Entries | ForEach-Object { $_.FullName } | Sort-Object { $_ } -CaseSensitive)
    if (($actualNames -join "`n") -ne ($expectedNames -join "`n")) { throw "Zip entries differ from the expected list.`nExpected:`n$($expectedNames -join "`n")`nActual:`n$($actualNames -join "`n")" }
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($zipEntry in $read.Entries) {
            $entryStream = $zipEntry.Open()
            try { $actual = ([BitConverter]::ToString($sha.ComputeHash($entryStream))).Replace('-', '') } finally { $entryStream.Dispose() }
            if ($actual -ne $expectedHashes[$zipEntry.FullName]) { throw "Zip entry $($zipEntry.FullName) differs from its source (SHA-256)." }
        }
    } finally { $sha.Dispose() }
} finally { $read.Dispose() }
if ((Get-WorkingTreeHash $root) -ne $treeHash) { throw 'Working tree changed while packaging; run again.' }

# --- receipt ------------------------------------------------------------------------------------------------
$entryRecords = @(foreach ($entry in $payload.Keys) { [ordered]@{ path = $entry; sha256 = $expectedHashes[$entry]; bytes = (Get-Item -LiteralPath $payload[$entry]).Length } })
$zipSha = Get-Sha256Hex $zip
$receipt = [ordered]@{
    name = $name
    plugin = $properties.PluginGuid
    version = $version
    sptLabel = $properties.SptLabel
    configuration = 'Release'
    gitHead = $gitHead
    treeHash = $treeHash
    zipSha256 = $zipSha
    mvid = $mvid
    unity = $asset.unity
    assemblyCSharpSha256 = Get-Sha256Hex (Join-Path $SptInstallPath 'EscapeFromTarkov_Data/Managed/Assembly-CSharp.dll')
    postprocessingSha256 = Get-Sha256Hex (Join-Path $SptInstallPath 'EscapeFromTarkov_Data/Managed/Unity.Postprocessing.Runtime.dll')
    computeSha256 = $asset.computeSha256
    actorMaskSha256 = $asset.actorMaskSha256
    entries = $entryRecords
    source = $sourceHashes
    defaultMode = 'A'
    liveClientValidated = $false
}
Write-Utf8 "$zip.receipt.json" ($receipt | ConvertTo-Json -Depth 8)

# --- install (explicit only) ----------------------------------------------------------------------------------
if ($Install) {
    if (Get-Process -Name 'EscapeFromTarkov' -ErrorAction SilentlyContinue) { throw 'Game is running. Close it before installation; this script never closes it.' }
    foreach ($entry in $payload.Keys) {
        $destination = Join-Path $SptInstallPath $entry
        New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
        Copy-Item -LiteralPath $payload[$entry] -Destination $destination -Force
        if ((Get-Sha256Hex $destination) -ne $expectedHashes[$entry]) { throw "Installed file differs from the package: $destination" }
    }
    $installReceipt = [ordered]@{
        name = $name
        version = $version
        utc = [DateTime]::UtcNow.ToString('o')
        sptInstallPath = $SptInstallPath
        zip = Split-Path -Leaf $zip
        zipSha256 = $zipSha
        treeHash = $treeHash
        installed = @($payload.Keys)
        liveClientValidated = $false
    }
    Write-Utf8 (Join-Path $artifacts 'install-receipt.json') ($installReceipt | ConvertTo-Json -Depth 5)
    Write-Output "Installed and hash-verified $($payload.Count) files into $(Join-Path $SptInstallPath "BepInEx/plugins/$name")."
}
Write-Output "Package: $zip"
Write-Output "Receipt: $zip.receipt.json"
