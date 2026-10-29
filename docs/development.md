# Development

## Repository layout

| Path | Purpose |
| --- | --- |
| `FuckThisCulling.slnx` | Managed plugin solution; solution folders expose supporting files. |
| `Directory.Build.props`, `Directory.Build.targets` | Canonical identity/version/shared properties; generated plugin constants. |
| `src/FuckThisCulling/` | Flat runtime C# sources and `FuckThisCulling.csproj`, targeting `netstandard2.1`. |
| `native/GpuTiming.cpp` | Optional-at-runtime D3D11 timestamp helper, built x64. |
| `assets/Visibility.compute` | Authoritative compute source. |
| `assets/fuckthisculling`, `assets/bundle-receipt.json` | Runtime bundle and source/bundle integrity receipt. |
| `unity/Editor/BuildAssets.cs` | Unity-only asset builder; never compiled into the runtime assembly. |
| `scripts/` | Managed/native packaging, asset building, bridge invocation, serialized fixture runner. |
| `tests/fixtures/` | Portable reflected CPU/native/GPU regressions and paired completion readers. |
| `tests/perf/`, `tests/measurement/`, `tests/tools/`, `tests/analysis/` | Optional microbenchmarks, explicit Editor measurement lifecycle, overlay previews and capture analyzers. |
| `artifacts/` | Gitignored packages, receipts, installation backups and test/capture output. |

## Prerequisites and reference resolution

Use Windows x64, PowerShell, a .NET SDK/MSBuild that understands `.slnx` and can target `netstandard2.1`, and a compatible **SPT 4.1** install. Game/BepInEx/Unity reference DLLs are resolved from that install, not vendored or copied into the package. Runtime is BepInEx 5, EFT Unity **2022.3.43f1**, D3D11 with compute and async GPU readback.

For `dotnet build`, `SptInstallPath` resolves in this order:

1. Explicit MSBuild property (`-p:SptInstallPath=<SPT-root>`).
2. Gitignored `Directory.Build.local.props` (copy/adapt `Directory.Build.local.props.example`).
3. Environment variable `SPT_INSTALL_PATH` if the property remains empty.

A missing root produces a build error. `Build.ps1 -SptInstallPath <SPT-root>` passes the explicit property. The bridge wrapper has its own argument precedence: `-SptInstallPath`, then `SPT_INSTALL_PATH`, then the evaluated project property. Set consistent values when using both workflows.

Native builds require an installed MSVC x64 C++ toolchain. `Build.ps1` uses `vswhere` with `Microsoft.VisualStudio.Component.VC.Tools.x86.x64`, then `vcvars64.bat` and `cl.exe` (`/std:c++17 /O2 /EHsc /MT /LD`, `d3d11.lib`). It does not install a compiler.

Shader rebuilding and Editor fixtures additionally require a **Unity 2022.3.43f1** project with the **TarkovRebuild HTTP bridge** already running. Set `FTC_UNITY_PROJECT` or pass `-UnityProject <Unity-project>`. There is no machine-specific default; `F:/TarkovUnity3` is only an example project location, not a required path. The bridge discovers its port/token in `<Unity-project>/Library/TarkovRebuildBridge.json`; keep the token private. Scripts POST C# method bodies to the local `/eval` endpoint with `X-Bridge-Token`. They are not batchmode Unity launchers.

## Build and package

From the repository root:

```powershell
# Managed compilation only; does not build native timing, rebuild assets or install.
dotnet build FuckThisCulling.slnx -c Release

# Full managed/native build, metadata verification and ZIP package, no install.
./scripts/Build.ps1

# Individual options (not one combined invocation):
./scripts/Build.ps1 -BuildOnly
./scripts/Build.ps1 -Install
./scripts/Build.ps1 -ReuseNative
./scripts/Build.ps1 -UseExistingBuild
./scripts/Build.ps1 -BuildAssets

# Explicit reference root when needed:
./scripts/Build.ps1 -SptInstallPath <SPT-root>
```

`BuildOnly` stops after the build/metadata checks and cannot be combined with Install. Default packaging does not deploy. `ReuseNative` still compiles managed code but requires the previous receipt to match native source and binary hashes. `UseExistingBuild` skips compilation only when prior identity, source inventory/hashes and DLL hashes still match; useful when an Editor has the native helper loaded. Neither option is a bypass for changed code.

A normal `dotnet build` creates `FuckThisCulling.dll` under `src/FuckThisCulling/bin/Release/netstandard2.1/`. `Build.ps1` additionally creates `FuckThisCullingTiming.dll` there. Packaging requires a matching compute/bundle receipt **even with BuildOnly**. It checks plugin metadata and legacy incompatibility through Mono.Cecil without initializing the plugin, and rejects UnityEditor runtime references.

```text
artifacts/FuckThisCulling-<Version>-<FtcSptLabel>.zip
  BepInEx/plugins/FuckThisCulling/
    FuckThisCulling.dll
    FuckThisCullingTiming.dll
    fuckthisculling
    LICENSE
    build-receipt.json
```

`assets/bundle-receipt.json` records Unity version and compute/bundle SHA-256. `artifacts/build-receipt.json` records identity, MVID, reference-assembly hashes, compute and payload hashes, compile-source hashes and `liveClientValidated=false`. A successful authorized install backs up replaced payload files, checks copied hashes and writes `artifacts/install-receipt.json`. Receipts establish **which bits** were built/copied, not live visual or performance acceptance. Raw artifact paths/provenance can be machine-local; do not commit private captures/config/profile data.

### Rebuild compute assets

```powershell
./scripts/Build-Assets.ps1 -UnityProject <Unity-project>
# Or set FTC_UNITY_PROJECT before Build.ps1 -BuildAssets.
```

The script imports a temporary `Assets/Editor/FuckThisCullingBuild/Visibility.compute`, evaluates `unity/Editor/BuildAssets.cs` through the bridge, verifies the `FTC_BUNDLE_PASS` marker and exact Unity version, hashes outputs, then deletes the temporary compute asset in its cleanup path. It refuses to overwrite an existing temporary build asset. Unity's bundle contains `Assets/Editor/FuckThisCullingBuild/Visibility.compute` and is named `fuckthisculling`; changing only a filename does not rewrite the asset key. The builder accepts `FTC_ASSET_OUTPUT` for its output directory. Keep kernel names/bindings synchronized with runtime dispatch and fixture seams.

## Identity and versioning

**Edit identity/version only in root `Directory.Build.props`.** `Directory.Build.targets` generates `PluginInfo.g.cs` under the intermediate output directory before compile. `Plugin` attributes and Harmony owner IDs derive from these constants. Scripts query evaluated MSBuild properties rather than maintaining parallel literal versions. Do not edit generated constants, hardcode a new GUID/version in C#, or renumber A=0/D=3 metric values.

Assembly, native library, bundle file/internal asset key and fixture reflection strings must agree; see [migration](migration.md). Persisted config sections/keys intentionally do not follow display-category renaming.

## Deployment safety

**Never install into the user's game without explicit authorization.** Close EFT before installation; the script refuses while `EscapeFromTarkov` is running and never closes it. Remove the legacy `BepInEx/plugins/TarkovHiZCulling/` directory yourself before `-Install`; the installer refuses that conflict and does not delete it. Search for stray legacy DLL copies if BepInEx reports incompatibility. Do not replace a loaded native helper in the game or Editor. Build/package and fixture execution are separate from permission to deploy/start a raid.

## Regression fixtures

These are bridge snippets, not `dotnet test` projects. Most construct isolated production-shaped objects through reflection, sometimes real Unity renderers/Harmony, not a real raid. A CPU-only label means no rendering/compute dispatch, not necessarily no native Unity calls.

```powershell
# Defaults to the safe group in an already-paused Edit-mode Editor.
./scripts/Run-Fixtures.ps1 -UnityProject <Unity-project>
./scripts/Run-Fixtures.ps1 -Filter OwnershipFixture,ConsumerFixture -UnityProject <Unity-project>

# Opt in separately, with the prerequisites below already satisfied.
./scripts/Run-Fixtures.ps1 -IncludeAssetFixtures -UnityProject <Unity-project>
./scripts/Run-Fixtures.ps1 -Include playmode -IncludePlayModeFixtures -UnityProject <Unity-project>

# One explicit bridge body; no build, install or Play-state change is implicit.
./scripts/Invoke-Bridge.ps1 -Snippet <snippet.cs> -UnityProject <Unity-project>
```

`Filter` matches exact fixture names (optional `.cs`, case-insensitive), not globs or status companions. `-Include safe,asset,playmode` selects groups; additive `Include*Fixtures` switches do not remove the default safe group. **For Play fixtures use `-Include playmode`** so Edit-only safe fixtures are not selected in the same run. `-Baseline <independent.dll>` is optional for equivalence fixtures and defaults to the current build; current-vs-current is not independent historical equivalence evidence.

| Group | Count | State/prerequisites |
| --- | ---: | --- |
| `safe` | 36 | Already-paused Edit mode, current Release DLL, exclusive Editor/GPU lane, D3D11 compute/readback, no competing loaded bundle/capture. Includes GPU/native tests; “safe” does not mean CPU-only. |
| `asset` | 5 | Already-paused Edit mode **and authorization to import/save/delete isolated Unity Assets folders/scenes**. Includes real `/Locations/` collector and source-compute tests. |
| `playmode` | 4 | **Already-paused Play mode**; never entered by the runner. PC light tests additionally need native `CullingManager` and no active optic override. No timed capture or competing plugin may own the state. |

The runner submits strictly serially. For an asynchronous GPU submission its status companion is the **next** bridge call; it waits for a terminal status with bounded attempts before another fixture. Pending/submitted is never PASS. If a GPU lane remains pending, inspect/retire its resources before any more GPU work. The runner records responses, marker, group, duration and failure detail in timestamped `artifacts/test-output/results-*.json` and returns nonzero for failures. It never starts Play, builds, installs or repairs prerequisites.

### Complete static fixture inventory

Names are `.cs` files in `tests/fixtures/`. This table describes the migrated runner contract, **not executed PASS results**. Paired status readers are part of their parent fixture, not six additional independent regressions.

| Fixture | Group | Required success marker / companion |
| --- | --- | --- |
| AuditPopulationFixture | safe | `AUDIT_POPULATION_PASS` |
| BoundedCoverageFixture | safe | `BOUNDED_COVERAGE_PASS` |
| BudgetQueueFixture | safe | `BUDGET_QUEUE_FIXTURE_PASS` |
| BundleFixture | safe | `status=PASS` via `BundleFixtureStatus` |
| CensusSmokeFixture | safe | `CENSUS_SMOKE_PASS` |
| ChunkedHandoffFixture | safe | `CHUNKED_HANDOFF_CPU_PASS` |
| ClassificationActionsCpuFixture | safe | `CLASSIFICATION_ACTIONS_CPU_PASS` |
| ColdRecoveryFixture | asset | `COLD_RECOVERY_PASS` |
| ConfirmationScheduleCpuFixture | safe | `CONFIRMATION_SCHEDULE_CPU_PASS` |
| ConsumerFixture | safe | `CONSUMER_FIXTURE_PASS` |
| CoverageGeometryFixture | safe | `COVERAGE_GEOMETRY_FIXTURE_PASS` |
| CoverageHookFixture | safe | `COVERAGE_HOOK_FIXTURE_PASS` |
| DetailPolicyCpuFixture | safe | `DETAIL_POLICY_CPU_PASS` |
| DisplayPixelSpaceCpuFixture | safe | `DISPLAY_PIXEL_SPACE_CPU_PASS` |
| DistantDetailGpuFixture | safe | `status=PASS` via `DistantDetailGpuStatus` |
| ExactRefinementGpuFixture | safe | `status=PASS` via `ExactRefinementGpuStatus` |
| FreezeFixture | safe | `FREEZE_FIXTURE_PASS` |
| GpuChangeChainCpuFixture | safe | `GPU_CHANGE_CHAIN_CPU_PASS` |
| GpuWordChangesFixture | asset | `status=PASS` via `GpuWordChangesStatus` |
| IncrementalMotionCpuFixture | safe | `INCREMENTAL_MOTION_CPU_PASS` |
| MotionPacketCpuFixture | safe | `MOTION_PACKET_CPU_PASS` |
| NativeTimingFixture | safe | `NATIVE_TIMING_FIXTURE_PASS` |
| OpticCameraCpuFixture | safe | `OPTIC_CAMERA_CPU_PASS` |
| OverlayHistoryFixture | safe | `OVERLAY_HISTORY_PASS` |
| OwnershipFixture | safe | `OWNERSHIP_FIXTURE_PASS` |
| PcDesiredSeedFixture | playmode | `PC_DESIRED_SEED_PASS` |
| PcDynamicGridFixture | playmode | `PC_DYNAMIC_GRID_PASS` |
| PcLightChunkedFixture | playmode | `PC_LIGHT_CHUNKED_NATIVE_PASS` |
| PcLightHandoffFixture | playmode | `PC_LIGHT_HANDOFF_NATIVE_PASS` |
| QueryCadenceCpuFixture | safe | `QUERY_CADENCE_CPU_PASS` |
| RuntimeMetricsEngineFixture | safe | `RUNTIME_METRICS_ENGINE_PASS` |
| RuntimeMetricsRecorderFixture | safe | `RUNTIME_METRICS_RECORDER_PASS` |
| ShadowPolicyCpuFixture | safe | `SHADOW_POLICY_CPU_PASS` |
| SiblingShadowCpuFixture | asset | `SIBLING_SHADOW_CPU_PASS` |
| SmallObjectGpuFixture | safe | `status=PASS` via `SmallObjectGpuStatus` |
| StagedEngineNativeFixture | safe | `STAGED_ENGINE_NATIVE_PASS` |
| StagedRangeCpuFixture | safe | `STAGED_RANGE_CPU_PASS` |
| StagedRuntimeGpuFixture | safe | `STAGED_RUNTIME_GPU_PASS` |
| StagedSnapshotGpuFixture | asset | `status=PASS` via `StagedSnapshotGpuStatus` |
| StartupPreparationFixture | asset | `STARTUP_PREPARATION_FIXTURE_PASS` |
| StartupVisibilityCpuFixture | safe | `STARTUP_VISIBILITY_CPU_PASS` |
| TargetedCacheCpuFixture | safe | `TARGETED_CACHE_CPU_FIXTURE_PASS` |
| TinyHoleSparseCpuFixture | safe | `TINY_HOLE_SPARSE_CPU_PASS` |
| VisibilityStabilityCacheFixture | safe | `VISIBILITY_STABILITY_CACHE_FIXTURE_PASS` |
| VisibilityStabilityCpuFixture | safe | `VISIBILITY_STABILITY_CPU_PASS` |

Port-specific changes beyond identities/paths retain behavior assertions: census output now lives under `@@OUT@@/census`; Harmony guards derive generated identity; recorder source inventories exclude bin/obj; runtime metrics equivalence uses optional independent baseline; `StagedRuntimeGpuFixture` checks declared plugin version against assembly version instead of requiring obsolete 0.1.22; `StagedSnapshotGpuStatus` adds an explicit completion/fence reader.

`ExactRefinementGpuFixture` exercises the packaged `TestCompact`/`TestBounds` kernels for exact fine-level occlusion reason 36, held-glimpse reason 37 with budget/held-mask/policy/distance gates, expanded detail-hole refinement reason 33, held tiny-detail hysteresis reason 37 with a visible guard ring, held-bit/non-larger-budget rejection and base-budget reason 33 preservation, and `MergeOptic` margin-ring hold/reveal under both Z conventions; `ExactRefinementGpuStatus` fences asynchronous completion and requires `status=PASS` with 200 checks and 46 callbacks. `ClassificationActionsCpuFixture` checks held-mask bits through desired proof, owned suppression and visible restoration, including dirty-word bounds; its CPU-only engine does not exercise GPU upload or dirty-range reset after upload.

The historical 0.1.36 pre-migration baseline ran 33 retained fixtures successfully, had one stale identity assertion failure (`StagedRuntimeGpuFixture`), and could not run nine retained fixtures under its no-Play/no-asset-mutation policy. The old CSV-column fixture, old fixed-bounds audit fixture and installed-0.1.20 comparison are not active regressions. Do not alter current runtime behavior to satisfy those stale contracts; see [known issues](known-issues.md).

Migration verification of 0.2.0 (Editor fixtures, paused Edit mode, 2026-10-28): all 34 `safe` fixtures PASS (including `StagedRuntimeGpuFixture`, which now reaches its GPU checks) and all 5 `asset` fixtures PASS. `RuntimeMetricsEngineFixture -Baseline <0.1.36 TarkovHiZCulling.dll>` PASS, i.e. identical culling outcome traces between the research 0.1.36 image and 0.2.0. The 4 `playmode` fixtures were not run (they need an Editor-hosted raid with a native `CullingManager`). None of this is live in-game validation.

### Portable snippet placeholders

`Invoke-Bridge.ps1` substitutes these before POSTing and rejects unresolved tokens:

| Token | Value |
| --- | --- |
| `@@REPO@@` | Repository root with forward slashes. |
| `@@BIN@@` | Release `netstandard2.1` binary directory. |
| `@@ASSETS@@` | Repository `assets/`. |
| `@@OUT@@` | Created `artifacts/test-output/`. |
| `@@SPT@@` | Resolved SPT install root. |
| `@@BASELINE_DLL@@` | Explicit independent baseline or current plugin DLL. |
| `@@UNITY_PROJECT@@` | Resolved Editor project root. |

A snippet is a complete **method body**, not a class/using declaration. Byte-loaded assemblies remain resident until domain reload; they are not hot-unload coverage. Preserve fixture checks and cleanup rather than weakening prerequisites to make a suite appear green.

`Run-Fixtures.ps1` requests an Editor script reload before the suite (skipped while playing, or with `-NoDomainReload`): fixtures are one-shot per AppDomain (submission keys) and `Assembly.LoadFrom` caches `@@BIN@@`, so a reload is what makes a rerun test the current build.

## Debugging, profiling, and measurement

1. Start with status/logs: startup phase timings/restarts, the `Hi-Z culling on` status's `seed source=pc-desired` vs fallback and `details hidden` count, camera layout, result age, busy drops, active/cold audit populations and transition counts. Enable the read-only overlay only for diagnosis; its core timing excludes UI.
2. Use ConfigurationManager **Actions** to freeze/resume visibility, start/stop frame CSV, capture 128 queries of renderer churn, or export a census. Outputs are under plugin-relative `captures/`. Freeze is diagnostic and deliberately suppresses ordinary temporal/camera reevaluation.
3. Enable `GpuTimestamps` **before starting Hi-Z** for native D3D11 Hi-Z/query ranges. Missing data is unavailable, not zero. These ranges are overhead measurements, not net GPU-frame savings.
4. `tests/perf/` contains current-build CPU/staged decode and distant-detail GPU envelope probes. They are synthetic component costs, not frame-time acceptance. Never run a competing GPU probe alongside fixtures or captures.
5. `tests/measurement/` is an **explicit, authorized Editor workflow**, not an automatic raid launcher: inspect/prepare the environment, enter the guarded Play session, supply a private measurement config/runtime under `@@OUT@@/measurement`, load the real plugin, wait for raid readiness, run a bounded capture/observer arm, inspect status/export, dispose owned state and finish the Editor environment. Read each body first. `PrepareCaptureEnvironment` checks the reconstructed shader prerequisites and refuses an existing live world; `LoadMeasurementPlugin` uses a non-saving config copy. `StopOwnedMeasurementRaid` requires the recorded private-profile backup and refuses an unowned raid. Do not fabricate that prerequisite or use it on the user's session.
6. `tests/analysis/AnalyzeRuntimeMetrics.py` analyzes recorder CSV/provenance/epochs; `AnalyzeAuditPopulation.py` validates audit schema/reason/lane conservation (with `TestAnalyzeAuditPopulation.py`); `AuditIncrementalCsv.mjs` audits saved incremental-work counters. Pass capture paths explicitly and keep raw data outside tracked source. Preview tools in `tests/tools/` render synthetic overlay data only.

For performance claims, retain version/MVID/hashes, exact configuration, map/time/weather, camera route, AA/render scale, warmup and measurement windows, diagnostics state and cleanup evidence. Compare matched A/D **whole-frame or presentation-time** results with distribution/tails, not just average renderer counts. Do not subtract observer overhead as a hypothetical counterfactual, add overlapping CPU/GPU spans into fake frame cost, or treat a different-pose census as a draw-call comparison. An Editor fixture can verify native flags/compute parity while still missing actual raid visuals, scheduling, bot population, optics and frame delivery.

Before modifying reflected EFT/Perfect Culling integration, inspect the installed `Assembly-CSharp.dll` with the .NET/Unity decompiler tooling, resolve actual types/signatures and read relevant source/IL/callers. Never infer obfuscated fields from an older version's prose. Update focused restoration/lifecycle fixtures with the change, then run authorized verification once all coordinated edits have landed.
