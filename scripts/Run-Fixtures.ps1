<#
.SYNOPSIS
Runs the portable regression snippets strictly serially through an existing Editor bridge.
.DESCRIPTION
Default: all 52 safe fixtures in paused Edit mode (including the repaired
StagedRuntimeGpu identity guard and CPU-only optic camera regression). Use an exclusive Editor/GPU lane with
D3D11, compute/async-readback support, no competing bundle/capture, and a current Release DLL.
-Include safe,asset,playmode selects groups; the two Include*Fixtures switches add groups.
Asset fixtures require paused Edit mode and permission to save/import/delete their isolated
Unity Assets folders. Playmode fixtures require ALREADY paused Play; PC light fixtures also
need the native CullingManager with no active optic override. The runner never enters Play,
builds, installs, or changes these prerequisites. Run Edit and Play groups separately.
-Filter accepts fixture names (with or without .cs); names are exact, case-insensitive.
A GPU status companion always runs immediately after submission, before any other fixture;
pending status is polled at most StatusPollAttempts times. Submission alone never passes.
-Baseline is optional independent input for RuntimeMetricsEngineFixture; current DLL by default.
#>
[CmdletBinding()]
param(
    [string[]]$Filter,
    [ValidateSet('safe','asset','playmode')][string[]]$Include = @('safe'),
    [switch]$IncludeAssetFixtures,
    [switch]$IncludePlayModeFixtures,
    [string]$UnityProject,
    [string]$SptInstallPath,
    [string]$Baseline,
    [ValidateRange(1,120)][int]$StatusPollAttempts = 20,
    [ValidateRange(0,10000)][int]$StatusPollMilliseconds = 250,
    [switch]$NoDomainReload
)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
# name | Editor-state group | exact success marker | asynchronous status companion
$definitions = @'
ActorMaskGpuFixture|safe|status=PASS|ActorMaskGpuStatus
AuditPopulationFixture|safe|AUDIT_POPULATION_PASS|
BoundedCoverageFixture|safe|BOUNDED_COVERAGE_PASS|
BudgetQueueFixture|safe|BUDGET_QUEUE_FIXTURE_PASS|
BundleFixture|safe|status=PASS|BundleFixtureStatus
CensusSmokeFixture|safe|CENSUS_SMOKE_PASS|
ChunkedHandoffFixture|safe|CHUNKED_HANDOFF_CPU_PASS|
ClassificationActionsCpuFixture|safe|CLASSIFICATION_ACTIONS_CPU_PASS|
ColdRecoveryFixture|asset|COLD_RECOVERY_PASS|
ConfirmationScheduleCpuFixture|safe|CONFIRMATION_SCHEDULE_CPU_PASS|
ConsumerFixture|safe|CONSUMER_FIXTURE_PASS|
CoverageGeometryFixture|safe|COVERAGE_GEOMETRY_FIXTURE_PASS|
CoverageHookFixture|safe|COVERAGE_HOOK_FIXTURE_PASS|
DecalClassificationCpuFixture|safe|DECAL_CLASSIFICATION_CPU_PASS|
DecalVisibleShareGpuFixture|safe|status=PASS|DecalVisibleShareGpuStatus
DepthBiasCpuFixture|safe|DEPTH_BIAS_CPU_PASS|
DetailPolicyCpuFixture|safe|DETAIL_POLICY_CPU_PASS|
DisabledLodCpuFixture|safe|DISABLED_LOD_CPU_PASS|
DisplayPixelSpaceCpuFixture|safe|DISPLAY_PIXEL_SPACE_CPU_PASS|
DistantDetailGpuFixture|safe|status=PASS|DistantDetailGpuStatus
ExactRefinementGpuFixture|safe|status=PASS|ExactRefinementGpuStatus
FreezeFixture|safe|FREEZE_FIXTURE_PASS|
GpuChangeChainCpuFixture|safe|GPU_CHANGE_CHAIN_CPU_PASS|
GpuWordChangesFixture|asset|status=PASS|GpuWordChangesStatus
IncrementalMotionCpuFixture|safe|INCREMENTAL_MOTION_CPU_PASS|
MotionPacketCpuFixture|safe|MOTION_PACKET_CPU_PASS|
NativeCullingManagerFixture|safe|NATIVE_CULLING_MANAGER_PASS|
NativeTimingFixture|safe|NATIVE_TIMING_FIXTURE_PASS|
NearIgnoreGpuFixture|safe|status=PASS|NearIgnoreGpuStatus
NearZoneGpuFixture|safe|status=PASS|NearZoneGpuStatus
OffscreenBehindCpuFixture|safe|OFFSCREEN_BEHIND_CPU_PASS|
OffscreenBehindGpuFixture|safe|status=PASS|OffscreenBehindGpuStatus
OpticCameraCpuFixture|safe|OPTIC_CAMERA_CPU_PASS|
OpticDepthProbeGpuFixture|safe|status=PASS|OpticDepthProbeGpuStatus
OrientedBoundsCpuFixture|safe|ORIENTED_BOUNDS_CPU_PASS|
OrientedBoundsGpuFixture|safe|status=PASS|OrientedBoundsGpuStatus
OverlayHistoryFixture|safe|OVERLAY_HISTORY_PASS|
OwnershipFixture|safe|OWNERSHIP_FIXTURE_PASS|
PcDesiredSeedFixture|playmode|PC_DESIRED_SEED_PASS|
PcDynamicGridFixture|playmode|PC_DYNAMIC_GRID_PASS|
PcLightChunkedFixture|playmode|PC_LIGHT_CHUNKED_NATIVE_PASS|
PcLightHandoffFixture|playmode|PC_LIGHT_HANDOFF_NATIVE_PASS|
PcLodGroupOwnershipFixture|safe|PC_LOD_GROUP_OWNERSHIP_PASS|
PcRetainedDetailsFixture|safe|PC_RETAINED_DETAILS_FIXTURE_PASS|
PcUncertainFollowFixture|safe|PC_UNCERTAIN_FOLLOW_FIXTURE_PASS|
QueryCadenceCpuFixture|safe|QUERY_CADENCE_CPU_PASS|
RuntimeMetricsEngineFixture|safe|RUNTIME_METRICS_ENGINE_PASS|
RuntimeMetricsRecorderFixture|safe|RUNTIME_METRICS_RECORDER_PASS|
MatchedBenchmarkFixture|safe|MATCHED_BENCHMARK_PASS|
ShadowPolicyCpuFixture|safe|SHADOW_POLICY_CPU_PASS|
SiblingShadowCpuFixture|asset|SIBLING_SHADOW_CPU_PASS|
SmallObjectGpuFixture|safe|status=PASS|SmallObjectGpuStatus
StagedEngineNativeFixture|safe|STAGED_ENGINE_NATIVE_PASS|
StagedRangeCpuFixture|safe|STAGED_RANGE_CPU_PASS|
StagedRuntimeGpuFixture|safe|STAGED_RUNTIME_GPU_PASS|
StagedSnapshotGpuFixture|asset|status=PASS|StagedSnapshotGpuStatus
StartupPreparationFixture|asset|STARTUP_PREPARATION_FIXTURE_PASS|
StartupVisibilityCpuFixture|safe|STARTUP_VISIBILITY_CPU_PASS|
TargetedCacheCpuFixture|safe|TARGETED_CACHE_CPU_FIXTURE_PASS|
TinyHoleSparseCpuFixture|safe|TINY_HOLE_SPARSE_CPU_PASS|
VisibilityStabilityCacheFixture|safe|VISIBILITY_STABILITY_CACHE_FIXTURE_PASS|
'@
$fixtures = @($definitions -split '\r?\n' | Where-Object { $_ } | ForEach-Object {
    $fields = $_.Split('|')
    [pscustomobject]@{ Name=$fields[0]; Group=$fields[1]; Marker=$fields[2]; Companion=$fields[3] }
})
$groups = @($Include)
if ($IncludeAssetFixtures) { $groups += 'asset' }
if ($IncludePlayModeFixtures) { $groups += 'playmode' }
$names = @($Filter | Where-Object { $_ } | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) })
foreach ($name in $names) {
    if ($name -notin $fixtures.Name) { throw "Unknown fixture '$name'; specify fixture names, not status companions." }
}
$selected = @($fixtures | Where-Object { $_.Group -in $groups -and ($names.Count -eq 0 -or $_.Name -in $names) })
if ($selected.Count -eq 0) { throw 'No fixtures selected. Check -Filter and opt-in state groups with -Include or the Include*Fixtures switches.' }
$out = Join-Path $repo 'artifacts/test-output'
[IO.Directory]::CreateDirectory($out) | Out-Null
$resultPath = Join-Path $out ('results-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fffffff')+'.json')
$bridge = Join-Path $PSScriptRoot 'Invoke-Bridge.ps1'
$bridgeArgs = @{}
foreach ($name in @('UnityProject','SptInstallPath','Baseline')) {
    if ($PSBoundParameters.ContainsKey($name)) { $bridgeArgs[$name] = $PSBoundParameters[$name] }
}
$results = [Collections.Generic.List[object]]::new()
# Status companions return either "status=PASS" text or a dictionary rendered as "[status, PASS]".
$passStatus = '(?i)(["'']?status["'']?\s*[:=]\s*["'']?PASS\b|\[status,\s*PASS\])'
$pendingStatus = '(?i)(["'']?status["'']?\s*[:=]\s*["'']?(pending|running)\b|\[status,\s*(pending|running)\])'
# Fixtures are one-shot per Editor AppDomain (submission keys, LoadFrom caching of @@BIN@@).
# Reload scripts first so every run tests the current build; skipped while the Editor is playing.
if (-not $NoDomainReload) {
    $reloadSnippet = Join-Path $out 'reload-domain.cs'
    $pingSnippet = Join-Path $out 'ping-domain.cs'
    [IO.File]::WriteAllText($reloadSnippet, 'if(EditorApplication.isPlaying)return "playing";EditorUtility.RequestScriptReload();return "reload requested";')
    [IO.File]::WriteAllText($pingSnippet, 'return EditorApplication.isCompiling||EditorApplication.isUpdating?"busy":"ready";')
    $reload = (& $bridge -Snippet $reloadSnippet @bridgeArgs | Out-String).Trim()
    if ($reload -eq 'reload requested') {
        Start-Sleep -Seconds 5
        $ready = $false
        for ($attempt = 0; $attempt -lt 60 -and -not $ready; $attempt++) {
            try { $ready = ((& $bridge -Snippet $pingSnippet @bridgeArgs | Out-String).Trim() -eq 'ready') } catch { }
            if (-not $ready) { Start-Sleep -Seconds 2 }
        }
        if (-not $ready) { throw 'Editor bridge did not return after the script reload.' }
    } else { Write-Warning 'Editor is playing; no domain reload. Fixtures already submitted in this Play session will refuse to rerun.' }
}
$gpuOwner = $null
foreach ($fixture in $selected) {
    $started = [DateTime]::UtcNow
    $responses = [Collections.Generic.List[object]]::new()
    $outcome = 'FAIL'
    $detail = ''
    try {
        if ($gpuOwner) { throw "Not submitted: $gpuOwner has no terminal GPU status; inspect its retained resources before running more fixtures." }
        if ($fixture.Companion) { $gpuOwner = $fixture.Name }
        $snippet = Join-Path $repo ('tests/fixtures/'+$fixture.Name+'.cs')
        $response = (& $bridge -Snippet $snippet @bridgeArgs | Out-String).Trim()
        $responses.Add([pscustomobject]@{ Snippet=$fixture.Name; Response=$response })
        if ($fixture.Companion) {
            $statusSnippet = Join-Path $repo ('tests/fixtures/'+$fixture.Companion+'.cs')
            for ($attempt = 1; $attempt -le $StatusPollAttempts; $attempt++) {
                # This is deliberately the next bridge call after submission, never another fixture.
                $response = (& $bridge -Snippet $statusSnippet @bridgeArgs | Out-String).Trim()
                $responses.Add([pscustomobject]@{ Snippet=$fixture.Companion; Attempt=$attempt; Response=$response })
                if ($response -notmatch $pendingStatus) { break }
                if ($attempt -lt $StatusPollAttempts) { Start-Sleep -Milliseconds $StatusPollMilliseconds }
            }
            if ($response -match '(?i)(["'']?status["'']?\s*[:=]\s*["'']?(PASS|FAIL)\b|\[status,\s*(PASS|FAIL)\])') { $gpuOwner = $null }
            if ($response -match $passStatus) { $outcome = 'PASS' }
        } elseif ($response -match ('(?<![A-Z0-9_])'+[regex]::Escape($fixture.Marker)+'(?![A-Z0-9_])') -or $response -match $passStatus) {
            $outcome = 'PASS'
        }
        if ($outcome -eq 'FAIL') { $detail = 'Missing success marker, failed status, or bounded pending-status timeout.' }
    } catch {
        $detail = $_.Exception.Message
    }
    $results.Add([pscustomobject]@{
        Fixture=$fixture.Name; Group=$fixture.Group; Result=$outcome; Marker=$fixture.Marker
        StartedUtc=$started.ToString('o'); DurationSeconds=([DateTime]::UtcNow-$started).TotalSeconds
        Detail=$detail; Responses=@($responses.ToArray())
    })
}
[pscustomobject]@{
    CreatedUtc=[DateTime]::UtcNow.ToString('o'); Groups=@($groups | Select-Object -Unique)
    Baseline=$(if ($Baseline) { $Baseline } else { 'current build' }); Results=@($results.ToArray())
} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $resultPath -Encoding UTF8
$results | Format-Table Fixture,Group,Result,DurationSeconds,Detail -AutoSize | Out-Host
Write-Host "Results: $resultPath"
if (@($results | Where-Object { $_.Result -eq 'FAIL' }).Count -gt 0) { exit 1 }
exit 0
