<#
.SYNOPSIS
Substitutes portable snippet paths and evaluates one Unity bridge method body.
.DESCRIPTION
Requires an existing Unity Editor bridge. Never builds, installs, or changes Play state.
UnityProject: parameter, then TARKOV_UNITY_RECOMP. SptInstallPath: parameter, then the
project's evaluated MSBuild SptInstallPath property (which defaults to TARKOV_SPT_INSTALL).
Baseline is an optional independent DLL for equivalence fixtures; it defaults to the current DLL.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Snippet,
    [string]$UnityProject,
    [string]$SptInstallPath,
    [string]$Baseline
)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')).Replace('\','/')
if ([string]::IsNullOrWhiteSpace($UnityProject)) { $UnityProject = $env:TARKOV_UNITY_RECOMP }
if ([string]::IsNullOrWhiteSpace($UnityProject)) { throw 'Specify -UnityProject or set TARKOV_UNITY_RECOMP.' }
if ([string]::IsNullOrWhiteSpace($SptInstallPath)) {
    $property = & dotnet msbuild (Join-Path $repo 'src/FuckThisCulling/FuckThisCulling.csproj') -nologo -getProperty:SptInstallPath
    if ($LASTEXITCODE -ne 0) { throw 'Cannot evaluate SptInstallPath; specify -SptInstallPath or set TARKOV_SPT_INSTALL.' }
    $SptInstallPath = ($property -join "`n").Trim()
}
if ([string]::IsNullOrWhiteSpace($SptInstallPath)) { throw 'SptInstallPath is empty; specify -SptInstallPath or set TARKOV_SPT_INSTALL.' }
$UnityProject = [IO.Path]::GetFullPath($UnityProject).Replace('\','/')
$SptInstallPath = [IO.Path]::GetFullPath($SptInstallPath).Replace('\','/')
$bin = "$repo/src/FuckThisCulling/bin/Release/netstandard2.1"
$out = "$repo/artifacts/test-output"
if ([string]::IsNullOrWhiteSpace($Baseline)) { $Baseline = "$bin/FuckThisCulling.dll" }
$Baseline = [IO.Path]::GetFullPath($Baseline).Replace('\','/')
$body = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $Snippet).Path)
if ($body.Contains('@@FIXTURE_KIT@@')) {
    $kit = [IO.File]::ReadAllText((Join-Path $repo 'tests/fixtures/kit/FixtureKit.cs'))
    $body = $body.Replace('@@FIXTURE_KIT@@', $kit)
}
$substitutions = [ordered]@{
    '@@REPO@@' = $repo
    '@@BIN@@' = $bin
    '@@ASSETS@@' = "$repo/assets"
    '@@OUT@@' = $out
    '@@SPT@@' = $SptInstallPath
    '@@BASELINE_DLL@@' = $Baseline
    '@@UNITY_PROJECT@@' = $UnityProject
}
foreach ($entry in $substitutions.GetEnumerator()) { $body = $body.Replace($entry.Key, $entry.Value) }
$unresolved = [regex]::Matches($body, '@@[^@\r\n]+@@') | ForEach-Object { $_.Value } | Select-Object -Unique
if ($unresolved) { throw "Unresolved snippet placeholders: $($unresolved -join ', ')" }
[IO.Directory]::CreateDirectory($out) | Out-Null
$info = Get-Content -LiteralPath (Join-Path $UnityProject 'Library/TarkovRebuildBridge.json') -Raw | ConvertFrom-Json
Invoke-RestMethod -Uri "http://127.0.0.1:$($info.port)/eval" -Method Post -Headers @{'X-Bridge-Token'=$info.token} -Body ([Text.Encoding]::UTF8.GetBytes($body)) -ContentType 'text/plain; charset=utf-8' -TimeoutSec 140
