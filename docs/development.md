# Development

## Repository layout

| Path | Purpose |
| --- | --- |
| `FuckThisCulling.slnx` | Managed plugin solution; solution folders expose supporting files. |
| `Directory.Build.props`, `Directory.Build.targets` | Canonical identity/version/shared properties; generated plugin constants. |
| `src/FuckThisCulling/` | Runtime C# sources in folders matching their namespaces (`Engine/`, `PerfectCulling/`, `Diagnostics/`, `Overlay/`, `Native/`, `Interop/`; root `Plugin*.cs` and shared types) and `FuckThisCulling.csproj`, targeting `netstandard2.1`. |
| `src/FuckThisCulling/Engine/` | Engine root (`VisibilityEngine.cs`, a non-partial sealed class whose separate classes `RetainedConsumeEntry.cs` and `PreparedHandoff.cs` are built by its constructor, and the `EngineCore.cs` composition root) and component folders: `Registry/` (`RendererRegistry`, `QueryBoxes`, `CoverageClassifier`), `Slots/` (`DenseSlotSet`, `SlotFifo`), `Classification/` (`CandidateTable`, `HideQueue`, `HideScheduler`, `ConfirmationPolicy`, `ResultConsumer` with `PacketDecoder`, `LaneClassifier`, `BehindFollowLanes`, `SuppressionPump`, `RestoreTriggers` and `ConsumeStatistics`, `TinyHoleStability`), `Suppression/` (`SuppressionLedger`, `RendererSuppression`, `HideKind`), `Lifecycle/` (`SlotLifecycle` with `SlotEligibility`, `DynamicGeometryRefresh` and `HandoffReconciler`, `StartupPreparation`, `PreparationWalker`, `TopologyRefresh`, `CoverageLifecycle`), alongside `Coverage/`, `Query/` (the GPU producer: `QueryPipeline`, `OpticView`, `PacketGuards`, `QuerySlot`, `HeldMask` and the per-dispatch policy classes), `PcIntegration/`, `Policies/`, `Changes/` and `Diagnostics/`. File map and ownership: [architecture](architecture.md). |
| `native/GpuTiming.cpp` | Optional-at-runtime D3D11 timestamp helper, built x64. |
| `assets/Visibility.compute`, `assets/ActorMask.shader` | Authoritative compute source and the actor stencil-mask graphics shader. |
| `assets/fuckthisculling`, `assets/bundle-receipt.json` | Runtime bundle (compute + actor mask shader) and source/bundle integrity receipt. |
| `unity/Editor/BuildAssets.cs` | Unity bridge snippet body that builds the bundle (run by `Build-Assets.ps1`); never compiled into the runtime assembly. |
| `scripts/` | Managed/native packaging, asset building, bridge invocation, serialized fixture runner. |
| `tests/fixtures/` | Portable reflected CPU/native/GPU regressions and paired completion readers. |
| `tests/unit/` | Standalone `net10.0` console tests for linked Unity-free production code. |
| `tests/perf/`, `tests/measurement/`, `tests/tools/`, `tests/analysis/` | Optional microbenchmarks, explicit Editor measurement lifecycle, overlay previews and capture analyzers. |
| `docs/removed/` | Archived patches of removed experiments (see README there). |
| `artifacts/` | Gitignored release ZIPs with receipts (`artifacts/release/`), the install receipt, and test/capture output. |

## Prerequisites and reference resolution

Use Windows x64, PowerShell, a .NET SDK/MSBuild that understands `.slnx` and can target `netstandard2.1`, and a compatible **SPT 4.1** install. Game/BepInEx/Unity reference DLLs are resolved from that install, not vendored or copied into the package. Runtime is BepInEx 5, EFT Unity **2022.3.43f1**, D3D11 with compute and async GPU readback.

`SptInstallPath` comes from the `TARKOV_SPT_INSTALL` environment variable: `Directory.Build.props` defaults the MSBuild property to it. The only override is `-p:SptInstallPath=<SPT-root>` (`Build.ps1 -SptInstallPath <SPT-root>` passes it). There is no local props file and no other fallback variable.

A missing, wrong or incomplete root (no `BepInEx/core/BepInEx.dll` or `EscapeFromTarkov_Data/Managed/Assembly-CSharp.dll`) produces a build error that names `TARKOV_SPT_INSTALL`. `Invoke-Bridge.ps1` and the scripts built on it use `-SptInstallPath` when given and otherwise the same evaluated MSBuild property, so every script resolves the install the same way.

Native builds require an installed MSVC x64 C++ toolchain. `Build.ps1` uses `vswhere` with `Microsoft.VisualStudio.Component.VC.Tools.x86.x64`, then `vcvars64.bat` and `cl.exe` (`/std:c++17 /O2 /EHsc /MT /LD`, `d3d11.lib`). It does not install a compiler.

Shader rebuilding and Editor fixtures additionally require a **Unity 2022.3.43f1** project with the **TarkovRebuild HTTP bridge** already running. Set `TARKOV_UNITY_RECOMP` or pass `-UnityProject <Unity-project>`. There is no machine-specific default. The bridge discovers its port/token in `<Unity-project>/Library/TarkovRebuildBridge.json`; keep the token private. Scripts POST C# method bodies to the local `/eval` endpoint with `X-Bridge-Token`. They are not batchmode Unity launchers.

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
./scripts/Build.ps1 -SkipBuild
./scripts/Build.ps1 -BuildAssets

# Explicit reference root when needed:
./scripts/Build.ps1 -SptInstallPath <SPT-root>
```

`BuildOnly` stops after the build/metadata checks, hashes no tree, writes no package, and cannot be combined with Install. Default packaging does not deploy. `ReuseNative` still compiles managed code but requires the newest matching receipt in `artifacts/release/` to match the native source and binary hashes. `SkipBuild` skips compilation only when that receipt's identity, source inventory/hashes and DLL hashes still match; useful when an Editor has the native helper loaded. Neither option is a bypass for changed code.

A normal `dotnet build` creates `FuckThisCulling.dll` under `src/FuckThisCulling/bin/Release/netstandard2.1/`. `Build.ps1` additionally creates `FuckThisCullingTiming.dll` there. Packaging requires a matching compute/bundle receipt **even with BuildOnly**. It checks plugin metadata through Mono.Cecil without initializing the plugin, and rejects UnityEditor runtime references.

```text
artifacts/release/FuckThisCulling-<Version>-<SptLabel>-<treehash12>.zip
  BepInEx/plugins/FuckThisCulling/
    FuckThisCulling.dll
    FuckThisCullingTiming.dll
    fuckthisculling
    LICENSE
```

`<treehash12>` is the first 12 hex digits of the git tree of the working tree (tracked plus untracked, non-ignored files, hashed through a temporary index so the real one is untouched). `Build.ps1` fails when the tree cannot be hashed or changes between the start of the build and the finished ZIP. The sibling `<zip>.receipt.json` (same directory) records identity, git head, tree hash, ZIP SHA-256, MVID, reference-assembly hashes, compute, actor-mask and payload hashes, compile-source hashes and `liveClientValidated=false`; it is not part of the payload. `assets/bundle-receipt.json` records Unity version and compute/actor-mask/bundle SHA-256 (`Build.ps1` refuses to package on any mismatch). `-SkipBuild` and `-ReuseNative` read the newest matching receipt in `artifacts/release/`. A successful authorized install overwrites the payload files in place (no backup, nothing deleted), checks the copied hashes and writes `artifacts/install-receipt.json`. Receipts establish **which bits** were built/copied, not live visual or performance acceptance. Raw artifact paths/provenance can be machine-local; do not commit private captures/config/profile data.

### Rebuild compute assets

```powershell
./scripts/Build-Assets.ps1 -UnityProject <Unity-project>
# Or set TARKOV_UNITY_RECOMP before Build.ps1 -BuildAssets.
```

The script imports temporary `Assets/Editor/FuckThisCullingBuild/Visibility.compute` and `Assets/Editor/FuckThisCullingBuild/ActorMask.shader`, then evaluates `unity/Editor/BuildAssets.cs` through the bridge as a snippet body (the bridge substitutes `@@ASSETS@@` with this repository's `assets/` directory, the bundle output). The snippet imports the assets, fails on actor-mask shader errors, an unsupported shader or a pass count other than one, and returns the `FTC_BUNDLE_PASS` marker, which the script verifies together with the exact Unity version. It then hashes outputs and deletes both temporary assets in its cleanup path. It refuses to overwrite an existing temporary build asset. Unity's bundle contains both assets and is named `fuckthisculling`; changing only a filename does not rewrite the asset keys. Keep kernel names/bindings synchronized with runtime dispatch and fixture seams.

After `Build-Assets.ps1` succeeds, run the managed build again (`dotnet build FuckThisCulling.slnx -c Release`) so `bin/` receives the new bundle. The csproj copies `assets/fuckthisculling` into `bin/` at build time, and fixtures load `assets/` directly and will not notice a stale `bin/` bundle.

To time shader compile cost per kernel without the Unity bridge, compile each kernel with the Windows SDK `fxc.exe` (the path depends on the installed SDK version), one kernel at a time, and measure each run:

```powershell
Measure-Command { & fxc.exe /T cs_5_0 /E TestCompact /O3 assets/Visibility.compute | Out-Null }
```

Repeat with each kernel name from `assets/Visibility.compute`, and compare per-kernel numbers before and after a shader change rather than the bundle total alone.

`Build-Assets.ps1` calls the bridge with a 140 s client timeout (`scripts/Invoke-Bridge.ps1`). If that request times out, Unity may still finish the queued build later and leave the receipt stale; rerun `Build-Assets.ps1` and check that it succeeds before running `dotnet build`.

## Identity and versioning

**Edit identity/version only in root `Directory.Build.props`.** `Directory.Build.targets` generates `PluginInfo.g.cs` under the intermediate output directory before compile. `Plugin` attributes and Harmony owner IDs derive from these constants. Scripts query evaluated MSBuild properties rather than maintaining parallel literal versions. Do not edit generated constants, hardcode a new GUID/version in C#, or renumber A=0/D=3 metric values.

Assembly, native library, bundle file/internal asset key and fixture reflection strings must agree. Persisted config sections/keys intentionally do not follow display-category renaming.

## Deployment safety

**Never install into the user's game without explicit authorization.** Close EFT before installation; the script refuses while `EscapeFromTarkov` is running and never closes it. The installer overwrites the payload files in place; it makes no backup, deletes nothing and never touches `BepInEx/config/`. A leftover legacy research plugin (`BepInEx/plugins/TarkovHiZCulling/`) is not detected: the plugin no longer declares an incompatibility, and both would patch the same writers, so remove it yourself. Do not replace a loaded native helper in the game or Editor. Build/package and fixture execution are separate from permission to deploy/start a raid.

## Standalone unit tests

`tests/unit/UnitTests.csproj` is a plain `net10.0` console run, independent of Unity and the SPT install (`SptStandaloneTest=true` skips the SPT reference check and `PluginInfo` generation):

```powershell
dotnet run --project tests/unit/UnitTests.csproj -c Release
```

The unit project also links `src/FuckThisCulling/Engine/VisibleReason.cs` (the why-visible state-0 reasons 19, 23..29). `DeltaCacheTests.VisibleReasons` checks that reason-only changes inside state 0 report no changed lane in the linear scan with and without action/tiny-hole filtering, and that every visible reason contradicts a reason-33 tiny-hole claim exactly like reason 0 (reason 40 does not). Packaged-shader fixtures that asserted visible state 0 / reason 0 now assert 23/24/25/28/29 (`ExactRefinementGpuFixture`, `DecalVisibleShareGpuFixture` oracle and controls, `DistantDetailGpuFixture` allowed set with certain-29 cases, `SmallObjectGpuFixture`, `OrientedBoundsGpuFixture`, `NearIgnoreGpuFixture`/`ActorMaskGpuFixture` tiny-hole byte 116); the expectations were derived from the shader source and have not been run.

It links the Unity-free production sources `src/FuckThisCulling/Engine/Changes/VisibilityDeltaCache.cs`, `Engine/Changes/VisibilityDeltaCache.GpuChangeScan.cs`, `Engine/Changes/VisibilityDeltaCache.TinyHoleCache.cs` and `src/FuckThisCulling/Diagnostics/StepCostHistogram.cs`, plus `tests/analysis/NativeProfile/ProfileAggregation.cs`. The unit stubs `tests/unit/RuntimeMetrics.cs` and `tests/unit/Plugin.cs` replace only the cache's runtime-metrics hook. The delta-cache groups compare linear, GPU-mask (with the production predecessor-token gate), range and strided-cohort decoding against an independent scalar reference over seeded random sequences. A negative control checks that a gate-less mask consumer diverges. Failures print the seed, step, count and differing index. Success prints `UNIT_TESTS_PASS`. Keep these files free of `UnityEngine`. The tests add to the Editor fixtures and don't replace them. Linear `Update` under tiny-hole filtering is excluded by design.

## Native layout and profile tools

- `python tests/analysis/UnityPlayerLayout.py [--spt <install>] [--function <exact name>]` checks the UnityPlayer RSDS identity, downloads Unity's public PDB and writes symbols and `dumpbin` disassembly to gitignored `artifacts/native-layout/`. Recorded verdicts live in [unityplayer-layout.md](unityplayer-layout.md).
- `tests/analysis/NativeProfile` is a standalone tool: the solution lists its files but not the project, because it restores the TraceProcessor NuGet package and is x64-Windows only. Build or run it directly (`dotnet run --project tests/analysis/NativeProfile/NativeProfile.csproj -c Release`); `SptStandaloneTest=true` means it needs no SPT install, and the shared `TreatWarningsAsErrors` applies. It attributes WPR CPU samples to named UnityPlayer functions per matched-benchmark arm. It uses the `<capture>.csv.arms.csv` sidecar that matched benchmarks write (`label,completed,paused,startUtc,warmupEndUtc,endUtc`). Usage and evidence gates are in [performance-correctness-handoff.md](performance-correctness-handoff.md).

### Opt-in Mono JIT address resolution (leaf/exclusive only; no inclusive managed stacks)

1. Install a diagnostic-enabled plugin build **before launching EFT**; never build or install while the game is running.
2. Capture WPR and the benchmark, then stop **both** before resolving addresses. Keep the same game process and captured live raid/domain open throughout the remaining steps.
3. Run `NativeProfile` on that ETL with `--export-jit-addresses <file>`. Keep the `<request>.weights.csv` companion with the exported request for per-address sample weights (leaf/exclusive only; no inclusive managed stacks), then copy the request to plugin-relative `captures/jit-addresses.request.tsv`.
4. In ConfigurationManager **Actions**, press **Resolve JIT addresses (diagnostic)** once. Active benchmarks and unverified Mono runtime binaries are refused; resolution processes 32 addresses per `Update`. Wait for `Hi-Z JIT resolve: requested=<n> resolved=<m> output=<file>`.
5. Copy the resulting plugin-relative `captures/jit-addresses.<requestId>.symbols.tsv` back to the analysis machine (`<requestId>` is the request's GUID in N format: 32 hexadecimal digits, no hyphens). Rerun the same ETL analyzer command with `--jit-symbols <file>` pointing to that symbols file.

The request carries PID, image name and the trace's first/last sample UTC times. The resolver requires its own PID to match and its process start UTC to precede the first sample, then records its PID/start UTC in the symbols file; the analyzer checks the same PID/start-before-first-sample proof on join and exits with code 4 on mismatch. A live PID cannot be reused; restarting the game cannot recover an exited process's JIT map. Keeping the captured raid/domain alive remains a user requirement. Naming is leaf/exclusive only; no inclusive managed stacks. Lookup misses, trampolines and shared generic code can leave addresses unresolved or names ambiguous; inlined methods are not reconstructed, and truncated stacks remain incomplete. This opt-in diagnostic can slow post-capture frames but never changes culling. Runtime ABI first-use and in-game smoke behavior have not been verified.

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
| `safe` | 50 | Already-paused Edit mode, current Release DLL, exclusive Editor/GPU lane, D3D11 compute/readback, no competing loaded bundle/capture. Includes GPU/native tests; “safe” does not mean CPU-only. `ActorMaskGpuFixture` can leave the `fuckthisculling` bundle loaded after a raid session (kata `8kqm`); unload a stray bundle before a safe run. |
| `asset` | 4 | Already-paused Edit mode **and authorization to import/save/delete isolated Unity Assets folders/scenes**. Includes real `/Locations/` collector and source-compute tests. |
| `playmode` | 4 | **Already-paused Play mode**; never entered by the runner. PC light tests additionally need native `CullingManager` and no active optic override. No timed capture or competing plugin may own the state. |

The runner submits strictly serially. For an asynchronous GPU submission its status companion is the **next** bridge call; it waits for a terminal status with bounded attempts before another fixture. Pending/submitted is never PASS. If a GPU lane remains pending, inspect/retire its resources before any more GPU work. The runner records responses, marker, group, duration and failure detail in timestamped `artifacts/test-output/results-*.json` and returns nonzero for failures. It never starts Play, builds, installs or repairs prerequisites.

### Frozen equivalence baseline

`artifacts/baseline/aac2d6a/` holds the frozen reference build of commit `aac2d6a`: `FuckThisCulling.dll`, `receipt.txt`, `fuckthisculling` (the compute bundle, sha256 `2d3aceb4…`, identical to `assets/`) and `FuckThisCullingTiming.dll` (native sources unchanged since `aac2d6a`). The plugin loads the bundle and timing helper from its DLL folder, so an Editor capture of the baseline DLL needs all of them; without the bundle it fails with `Cannot load fuckthisculling compute bundle`. `receipt.txt` has exactly two lines, `commit=aac2d6a` and `sha256=<64 lowercase hex>`, and covers only the managed DLL. The folder is built from `git archive aac2d6a` extracted to `artifacts/baseline/src/`. Pass the managed DLL explicitly with `-Baseline artifacts/baseline/aac2d6a/FuckThisCulling.dll`; the default is the current build, which is not independent equivalence evidence.

The Phase 0 checks below exist in the tree. The two equivalence fixtures are `safe` and run in the default group; the perf snippet is on demand only.

- `RefactorEquivalenceFixture` (`safe`, marker `REFACTOR_EQUIVALENCE_PASS steps=600 lanes=64 reuses=<n> controls=2 identical=<0|1> baseline=<8 hex> current=<8 hex>`): requires `-Baseline artifacts/baseline/aac2d6a/FuckThisCulling.dll`; without it, it fails with `baseline DLL does not match frozen receipt`. It runs 600 seeded steps through the frozen engine and the current engine and compares per-lane state, counters and versions. The frozen aac2d6a block inside the fixture is never edited. Negative control (a) must trip at step 10, lane 5, field `forceRenderingOff`. Negative control (b) changes `ControlSetting`/`ControlValue` (`StableQueries=3`) and must also trip. `identical=1` only when the baseline and current DLL SHA-256 hashes match (`identical=0` otherwise). It writes `artifacts/test-output/refactor-equivalence.txt` with a `coverage ...` line.
- `SuppressionOrderFixture` (`safe`, marker `SUPPRESSION_ORDER_PASS paths=<n> reveals=<n> negative=tripped`): records native write order through `NativeWriteTrace` (see [architecture](architecture.md#native-renderer-state-ownership)). It writes `artifacts/test-output/suppression-order.txt`.
- `tests/perf/RefactorConsumerPerf.cs` (on demand, paused Edit mode): run `pwsh ./scripts/Invoke-Bridge.ps1 -Snippet tests/perf/RefactorConsumerPerf.cs -Baseline artifacts/baseline/aac2d6a/FuckThisCulling.dll`. The first output line is `REFACTOR_CONSUMER_PERF ratio=… baselineMedianUs=… currentMedianUs=… gc0Delta=… monoGrowth=… result=PASS|FAIL`. Each run times 40 batches of 50 consumes (2,000 consumes, one `Stopwatch` pair per batch, per-consume time = batch ticks / 50) on 20,000 lanes with 1,000 changed lanes per consume; baseline and current alternate in 9 interleaved runs, and the ratio is the median over the 9 per-run medians. PASS requires median ratio ≤ 1.05, current `gc0Delta` 0 and `monoGrowth` ≤ 0. Editor noise is about ±3% per invocation (0.980–1.040 on an identical build), so the Phase 2 gate runs the snippet 3× per work package and judges the **median ratio** of the three invocations ≤ 1.05, not a single result. M0 re-record with this batched method: median ratio 1.009. The first M0 record timed each consume individually (2026-11-02, baseline `e2678464` vs current `9a237680`, 9 × 2,000 consumes) and gave ratio 1.00 (both medians 5.8 µs), median-of-means 0.9965, `gc0Delta` 0; Stopwatch resolution is 0.1 µs, so those per-consume medians were quantized. This is an Editor CPU microbenchmark on synthetic data, not a frame-time claim.
- `tests/perf/RootConsumePerf.cs` (on demand, paused Edit mode): run `pwsh ./scripts/Invoke-Bridge.ps1 -Snippet tests/perf/RootConsumePerf.cs -Baseline artifacts/baseline/aac2d6a/FuckThisCulling.dll`. Same workload, interleaved 9-run statistics, PASS rule (median ratio ≤ 1.05, current `gc0Delta` 0, `monoGrowth` ≤ 0) and a verbatim copy of `RefactorConsumerPerf.cs`'s frozen aac2d6a baseline builder, but it times the engine-root `VisibilityEngine.ConsumeRetained(string)` (retained-slot reads, `ResultConsumer.BeginRetained`, `PacketGuards.Validate` over a recorded packet, `TraceFrameBegin`, `SampleOf`/`ConsumeContext`, then decode and apply; the baseline's inlined equivalent), with each consume's token and data installed into the retained slot by compiled field setters. The first output line is `ROOT_CONSUME_PERF ratio=… baselineMedianUs=… currentMedianUs=… gc0Delta=… monoGrowth=… result=PASS|FAIL`; it also writes `artifacts/test-output/root-consume-perf.txt`. **Not covered:** `VisibilityEngine.PreCull` itself (a live gameplay camera and raid state are needed, and the baseline's ring selection is inline there): the callback wrapper and timers, the pre-consume policy syncs, ring selection and the `_retained` swap, and the `Stale` check (the reason is `""` in both arms). Editor CPU microbenchmark on synthetic data, not a frame-time claim.

### Complete static fixture inventory

Names are `.cs` files in `tests/fixtures/`. The registry contains **58 fixture submissions** (50 safe, 4 asset, 4 playmode) and **11 paired status readers**. This table describes the runner contract, **not executed PASS results**. Paired status readers are part of their parent fixture, not additional independent regressions. Check counts in a PASS marker or companion are exact for deterministic fixtures; the two exceptions are noted in their rows.

| Fixture | Group | Required success marker / companion |
| --- | --- | --- |
| ActorMaskGpuFixture | safe | `status=PASS` via `ActorMaskGpuStatus` (244 checks, 62 readbacks: synthetic R8 masks bound to the real `CopyDepth`/`ReduceDepth`/`CopyDepthSnapshot`/`TestCompact`; masked valid/invalid samples read as far in level 0, `SnapshotDepth` and `FullDepth` tiny-hole refinement; `IgnoreActors=0`, empty and dummy masks unchanged; composed with the near ignore; `ReduceDepth` inherits; hidden-only hold: a lane with `HeldMask` hidden bit 1 stays occluded behind masked pixels through the actor-flagged pyramid, the live mask and a flagged retained snapshot while unhidden and held-only lanes read them as far, a far non-actor hole still reveals a hidden lane, `ActorChain` 0 / `HeldMaskValid` 0 read plain far and a later slice without a bound mask reuses the flagged chain; both Z conventions. The camera stencil pass and FuckTheseFX reuse need a live deferred camera and are not covered) |
| AuditPopulationFixture | safe | `AUDIT_POPULATION_PASS` (counts one check per loaded FuckThisCulling assembly, so a filtered run that loads a different number of assemblies differs by one) |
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
| DecalClassificationCpuFixture | safe | `DECAL_CLASSIFICATION_CPU_PASS` |
| DecalVisibleShareGpuFixture | safe | `status=PASS` via `DecalVisibleShareGpuStatus` |
| DepthBiasCpuFixture | safe | `DEPTH_BIAS_CPU_PASS` (synchronous CPU reference; no companion) |
| DetailPolicyCpuFixture | safe | `DETAIL_POLICY_CPU_PASS` |
| DisabledLodCpuFixture | safe | `DISABLED_LOD_CPU_PASS` |
| DisplayPixelSpaceCpuFixture | safe | `DISPLAY_PIXEL_SPACE_CPU_PASS` |
| DistantDetailGpuFixture | safe | `status=PASS` via `DistantDetailGpuStatus` |
| ExactRefinementGpuFixture | safe | `status=PASS` via `ExactRefinementGpuStatus` |
| FreezeFixture | safe | `FREEZE_FIXTURE_PASS` |
| GpuChangeChainCpuFixture | safe | `GPU_CHANGE_CHAIN_CPU_PASS` |
| GpuWordChangesFixture | asset | `status=PASS` via `GpuWordChangesStatus` |
| IncrementalMotionCpuFixture | safe | `INCREMENTAL_MOTION_CPU_PASS` |
| MotionPacketCpuFixture | safe | `MOTION_PACKET_CPU_PASS` |
| NativeCullingManagerFixture | safe | `NATIVE_CULLING_MANAGER_PASS` (80-frame isolated camera-free native `Update` oracle vs native `Step` and both state-mirror validation modes; external mutations, registration/destruction, counter relinquish/rebuild, follower/light/shadow equivalence, direct-setter mismatch detection and skipped calls; refuses an existing manager) |
| NativeTimingFixture | safe | `NATIVE_TIMING_FIXTURE_PASS` |
| NearIgnoreGpuFixture | safe | `status=PASS` via `NearIgnoreGpuStatus` |
| NearZoneGpuFixture | safe | `status=PASS` via `NearZoneGpuStatus` |
| OffscreenBehindCpuFixture | safe | `OFFSCREEN_BEHIND_CPU_PASS` |
| OffscreenBehindGpuFixture | safe | `status=PASS` via `OffscreenBehindGpuStatus` |
| OpticCameraCpuFixture | safe | `OPTIC_CAMERA_CPU_PASS` |
| OrientedBoundsCpuFixture | safe | `ORIENTED_BOUNDS_CPU_PASS` |
| OrientedBoundsGpuFixture | safe | `status=PASS` via `OrientedBoundsGpuStatus` |
| OverlayHistoryFixture | safe | `OVERLAY_HISTORY_PASS` |
| OwnershipFixture | safe | `OWNERSHIP_FIXTURE_PASS` |
| PcDesiredSeedFixture | playmode | `PC_DESIRED_SEED_PASS` |
| PcDynamicGridFixture | playmode | `PC_DYNAMIC_GRID_PASS` |
| PcLightChunkedFixture | playmode | `PC_LIGHT_CHUNKED_NATIVE_PASS` (synchronous/chunked handoff preserves applied PC light eligibility; native worker continuation/cancellation/replacement settlement, desired-counter follower, external-owner relinquish, fail-open and exact owned restore) |
| PcLightHandoffFixture | playmode | `PC_LIGHT_HANDOFF_NATIVE_PASS` (unchanged initially-hidden/eligible handoff, native lamp/distance/frustum policy and worker draining; shared-group OR follower, fixed frame budget/decode consistency, external-owner relinquish, readiness/camera/topology/exception fail-open and exact owned restore) |
| PcLodGroupOwnershipFixture | safe | `PC_LOD_GROUP_OWNERSHIP_PASS` |
| PcRetainedDetailsFixture | safe | `PC_RETAINED_DETAILS_FIXTURE_PASS` |
| PcUncertainFollowFixture | safe | `PC_UNCERTAIN_FOLLOW_FIXTURE_PASS`; CPU-only: Hi-Z-uncertain/outside unowned PC detail hand-back to PC live desired visibility (delta-cache follow lanes, hide only while desired decode is ready, immediate reveal on visible and on readiness loss, resume, per-renderer undecoded-group fail-open, occluded adoption, exact baseline restore, lifecycle/external-write relinquishment, PreserveShadows exclusion, camera-loss stop). |
| RefactorEquivalenceFixture | safe | `REFACTOR_EQUIVALENCE_PASS steps=600 lanes=64 reuses=<n> controls=2 identical=<0\|1> baseline=<8 hex> current=<8 hex>`; requires `-Baseline artifacts/baseline/aac2d6a/FuckThisCulling.dll`; writes `artifacts/test-output/refactor-equivalence.txt` with a `coverage ...` line. |
| RuntimeMetricsEngineFixture | safe | `RUNTIME_METRICS_ENGINE_PASS` (the check count is time-budget dependent: 334,907–334,945 across history; do not compare it for equality) |
| RuntimeMetricsRecorderFixture | safe | `RUNTIME_METRICS_RECORDER_PASS` |
| MatchedBenchmarkFixture | safe | `MATCHED_BENCHMARK_PASS` (CPU-only synthetic arm clock) |
| ShadowPolicyCpuFixture | safe | `SHADOW_POLICY_CPU_PASS` |
| SiblingShadowCpuFixture | asset | `SIBLING_SHADOW_CPU_PASS` |
| SmallObjectGpuFixture | safe | `status=PASS` via `SmallObjectGpuStatus` |
| StagedEngineNativeFixture | safe | `STAGED_ENGINE_NATIVE_PASS` |
| StartupPreparationFixture | asset | `STARTUP_PREPARATION_FIXTURE_PASS` |
| StartupVisibilityCpuFixture | safe | `STARTUP_VISIBILITY_CPU_PASS` |
| SuppressionOrderFixture | safe | `SUPPRESSION_ORDER_PASS paths=<n> reveals=<n> negative=tripped`; records native write order through `NativeWriteTrace`; writes `artifacts/test-output/suppression-order.txt`. |
| TargetedCacheCpuFixture | safe | `TARGETED_CACHE_CPU_FIXTURE_PASS` |
| TinyHoleSparseCpuFixture | safe | `TINY_HOLE_SPARSE_CPU_PASS` |
| VisibilityStabilityCacheFixture | safe | `VISIBILITY_STABILITY_CACHE_FIXTURE_PASS`; includes live decal visible-share cache cutover: raise/lower/enable/disable share and change distance, once-per-real-change generation invalidation through `SyncDecalPolicy`, retire retained/ready/staged/predecessor/pending/tiny-hole/confirmation-phase caches, preserve busy-slot and owned-renderer state, force first-fresh full decode despite an empty GPU change mask, rebuild desired state for unchanged reason-33/reason-39 occlusion, complete the normal confirmation count across unchanged packets without another invalidation, and allow immediate reveals. |

Port-specific changes beyond identities/paths retain behavior assertions: census output now lives under `@@OUT@@/census`; Harmony guards derive generated identity; recorder source inventories exclude bin/obj; runtime metrics equivalence uses optional independent baseline.

`ExactRefinementGpuFixture` exercises the packaged `TestCompact`/`TestBounds` kernels for the pruned hierarchical exact walk (reason 36 with hand-derived start level and read counts, reason 24 when a single visible H0 pixel is found, including a wide guarded rectangle of 22 H0 cells per axis where the former single-level <=16-cell test stopped at level 1 and kept the box visible with reason 25 but the walk proves occlusion at level 0, and one where a single far pixel keeps it visible), held-glimpse reason 37 with budget/held-mask/policy/distance gates, expanded detail-hole refinement reason 33, held tiny-detail hysteresis reason 37 with a visible guard ring, held-bit/non-larger-budget rejection and base-budget reason 33 preservation, and `MergeOptic` margin-ring hold/reveal under both Z conventions; `ExactRefinementGpuStatus` fences asynchronous completion and requires `status=PASS` with 256 checks and 58 callbacks. Reason 25 (exact walk budget exhausted, more than 1024 cell loads) is not reachable at the fixtures' 128-pixel size. `DecalVisibleShareGpuFixture` replaces its former single-level exact oracle with an independent recursive walk oracle. `ClassificationActionsCpuFixture` checks held-mask bits through desired proof, owned suppression and visible restoration, including dirty-word bounds; its CPU-only engine does not exercise GPU upload or dirty-range reset after upload.

`NearZoneGpuFixture` runs the packaged `TestBounds`/`TestCompact` kernels over eleven synthetic boxes with a fully occluding synthetic depth (all-near 65×37 background, `LevelCount=1`) and a camera at 1.6 m looking down +Z, under both Z conventions. `NearZoneVP` is built exactly as the runtime does: the query projection's `m00`/`m02` are scaled to widen the half-angle by the 15° side padding, then multiplied by the view. With an explicit 7.5 m distance (the runtime default is 0, off) and 2 m below/1 m above eye band it asserts that near same-floor boxes inside the frustum, boxes at the exact band edges, boxes just inside the distance bound and boxes just outside the real side planes but inside the widened band return state 0 reason 40 without any depth read, while boxes beyond the distance, wholly below/above the band or behind the camera never return reason 40 and keep their normal result (hidden 1 with reason 0/36, or outside 3 with the unchanged `Outside` reason). Zone-off controls (distance 0 and NaN distance) must be behavior-identical to normal evaluation, an unwidened `NearZoneVP` must leave the side-band boxes at state 3 outside, NaN/infinite `NearZoneVP` rows must fail open to normal evaluation, and a live narrow 0.5 m/0.5 m band must drop the band-edge boxes out of the zone. `NearZoneGpuStatus` fences asynchronous completion and requires `status=PASS` with 840 checks and 28 callbacks before the next GPU fixture. This is a synthetic shader-contract regression: it does not exercise the C# settings, per-dispatch binding, the consumer's immediate-reveal path, or in-game visual or performance acceptance.

`DepthBiasCpuFixture` is a synchronous CPU reference for the `DepthBiasMaxMetres` NDC conversion and strict depth comparison. It checks synthetic forward/reversed finite/infinite-far and optic-like GPU projection matrices against an independent double-precision direct projection-difference oracle; the default `1E-05` bias versus a 0.5 m cap at about 250 m (0.6 m behind hides only with the cap; 0.3 m stays visible); near-2 m unchanged bias/visibility; disabled-cap bit-identical bias and packed depth-only results; and invalid/nonfinite/inversion/overflow fallback. It does not load the runtime DLL, execute HLSL, verify uniform binding or packaged assets, or establish GPU/FMA, in-game visual or performance acceptance.

`OffscreenBehindGpuFixture` runs the packaged `TestBounds`/`TestCompact` kernels over eight synthetic boxes with a fully occluding synthetic depth, a camera at 1.6 m looking down +Z and the production cone (`BehindHides.TryBehindCone`, frustum yaw half-extent + 30°), under both Z conventions and four configurations (behind on with a 50 m keep-clear radius, on with radius 0, disabled, steep-pitch disabled). It checks: an in-view box stays hidden by depth; a box outside the frustum but inside the cone keeps its plain `Outside()` reason (margin, never behind); boxes outside the cone emit reasons 48–55 with the bucket of their angle from directly behind (independent oracle), including one far above the camera (pitch ignored); a behind box nearer than the radius emits 56 (and 48+bucket with radius 0); disabled dispatches emit no behind reason. CPU checks cover the cone contract (pitch widens the yaw extent; a frustum containing the vertical, or a camera looking nearly straight up, disables behind). Synthetic only: no live visual, optic or performance acceptance.

`OffscreenBehindCpuFixture` is a reflection-built CPU engine regression for the opt-in behind queue: disabled setting creates no lane flags, queue, behind bit or hide; bucket priority and the per-frame budget; behind→within-radius (56) keeps a hide while margin, uncertain and visible results reveal immediately; occluded-in-view converts the hide to an ordinary desired hide; version and generation revalidation; hold-new-occlusion and live-optic blocks; externally disabled renderers untouched; `RestoreAll` re-queue; turning the setting off reveals everything and clears the queue. `tests/unit` `DeltaCacheTests.BehindLanes` covers the cache's folded behind bits (far/hold), ownership-independent reporting, bucket-only silence, GPU-mask scan and the tracking-off baseline. None of these is in-game visual, shadow, optic or performance acceptance.

`OrientedBoundsCpuFixture` checks the production axis-construction helper, including transformed centers, rotated/scaled half-axes, full per-axis metre padding, disabled/static-batch/nonfinite/degenerate/shear fallback, and scaled unpadded local/world-envelope agreement. `OrientedBoundsGpuFixture` uses the packaged compute shader to compare a 45-degree thin wall behind an occluder covering its oriented screen footprint with the larger visible AABB control, nonrotated parity, disabled byte-identical controls, and FPS/optic full/ranged evaluation under both depth conventions. Its `OrientedBoundsGpuStatus` companion fences completion and requires 594 checks / 150 callbacks before the next GPU fixture. These are synthetic regressions, not in-game visual or performance acceptance; rebuilding the packaged compute assets is required before execution.

Persisted `Visibility.OrientedBounds` defaults to **true** and is read when Hi-Z starts; false restores axis-aligned boxes exactly. Fixtures comparing modes must select their mode explicitly rather than relying on the configuration default; the CPU fixture supplies the helper's enabled flag and the GPU fixture sets `OrientedBoxes` for each phase.

`DecalClassificationCpuFixture.cs` covers the production mesh-decal classification and tag contract: a nonempty shared-material list qualifies only if **all** materials and shaders exist and every shader name starts with `Decal/` using `StringComparison.Ordinal`. Mixed decal/nondecal slots, empty lists, null materials/shaders, substring matches and differently cased prefixes must not classify. `Box.tag` bit **1024u** carries decal classification alongside existing small-object bit **256u** and static-padding bit **512u**, without changing the 32-byte box ABI.
The classification fixture requires an already loaded or imported `Decal/` shader from the game assets; missing shader assets are an explicit unmet prerequisite, not a passing fallback. It creates temporary GameObjects/materials only, without asset mutation or GPU work.

`DecalVisibleShareGpuFixture.cs` and `DecalVisibleShareGpuStatus.cs` cover decal visible-share tolerance in the packaged shader under forward/reversed Z: visible-cell share below/at/above the configured threshold, held `min(2p,p+5)` hysteresis and immediate reveal above the held threshold, decal-tag/nearest-bound distance gates with the tag independent of renderer kind, eligible decals of **any projected size**, rejection of untagged general meshes, fail-open geometry/depth/projection cases, and no reason 39 from optic evaluation. Accepted output is state 1 / reason 39 with the exact label `decal visible-share tolerance`. The fixture exercises `TestBounds`, `TestCompact`, `TestCompactRange`, `MergeOptic` and `MergeOpticRange`; an independent strict reference checks zero-percent output/packed ABI, and a 0/live/0 sequence checks next-query changes without resource reconstruction. Shares are conservative counts of equal-weight Hi-Z cells at the exact refinement's ≤16×16-cell level, not visible mesh-pixel areas. Settings persist as `[Distant details] DecalVisibleSharePercent` (float 0–100, default 50%; 0 = off/strict) and `DecalMinimumDistanceMetres` (float 0–1000 m, default 100 m), bind to identically named shader floats, and require neither a Hi-Z restart nor preparation rebuild. `SyncDecalPolicy` preserves once-per-real-change invalidation; unchanged polls must not restart confirmation. Obsolete general-object tolerance keys are not migrated. The paired status reader must fence asynchronous completion and report terminal `status=PASS` before another GPU fixture. This is a fixture contract, not an executed PASS result or in-game visual/performance acceptance.

The dated fixture baselines (the 0.1.36 pre-migration baseline, the 0.2.0 migration verification and the 2026-10-29 LOD-group ownership raid) are recorded in [history](history.md). The old CSV-column fixture, old fixed-bounds audit fixture and installed-0.1.20 comparison are not active regressions; do not alter current runtime behavior to satisfy those stale contracts.

### Portable snippet placeholders

`Invoke-Bridge.ps1` substitutes these before POSTing and rejects unresolved tokens:

| Token | Value |
| --- | --- |
| `@@FIXTURE_KIT@@` | Replaced first, by the text of `tests/fixtures/kit/FixtureKit.cs`; the kit may itself use the other tokens. Unresolved tokens still throw. |
| `@@REPO@@` | Repository root with forward slashes. |
| `@@BIN@@` | Release `netstandard2.1` binary directory. |
| `@@ASSETS@@` | Repository `assets/`. |
| `@@OUT@@` | Created `artifacts/test-output/`. |
| `@@SPT@@` | Resolved SPT install root. |
| `@@BASELINE_DLL@@` | Explicit independent baseline or current plugin DLL. |
| `@@UNITY_PROJECT@@` | Resolved Editor project root. |

A snippet is a complete **method body**, not a class/using declaration. Byte-loaded assemblies remain resident until domain reload; they are not hot-unload coverage. Preserve fixture checks and cleanup rather than weakening prerequisites to make a suite appear green.

### Fixture kit

`tests/fixtures/kit/FixtureKit.cs` is the shared helper kit, a single file. `Invoke-Bridge.ps1` pastes its text in place of `@@FIXTURE_KIT@@` before the other tokens are substituted, so the kit's `@@BIN@@`, `@@OUT@@` and `@@SPT@@` tokens resolve. Every identifier starts with `Kit`, so it cannot collide with a fixture's own helpers. The kit reads no variable of the host snippet and runs nothing at insertion. Snippets reach engine members through production member names or the named `Kit*` accessors; a missing member throws and names it.

Generic access: `KitGet`, `KitSet`, `KitCall` and `KitStatic` take dotted paths (`"_core.Registry"`, `"StableQueries.Value"`) and resolve fields, properties and methods on the type or any base type. `KitSet` converts numbers, enums and strings to the target member type. `KitEmpty` creates an uninitialised instance.

Settings and host: `KitSettings(assembly, overrides)` returns a `PluginSettings` bound against a real `ConfigFile`, with real defaults and no side effects. Overrides address entries by `PluginSettings` property name. `KitHost` returns the fixture `TestHost` (`Engine/IEngineHost.cs`), whose engine-live probe is re-evaluated on every read.

Engine: `KitEngine(assembly, capacity, settings, host, gate)` constructs a real `VisibilityEngine` through its production constructor, with a null actor-mask resolver, no compute shader and the gate (null creates a default `PcGeometryGate`). The constructor validates a D3D11 Editor device with compute and async readback and a perspective deferred camera, so the kit supplies a fixture camera, destroys it right after construction and clears the engine's `_camera`. A `KitEngine` fixture therefore needs that device; a CPU fixture sees no gameplay camera until it sets one. The kit then clears `_preparing`, opens and seals the registry at `capacity` (`KitOpenRegistry`), binds the packet guards to a ring, sets the delta cache (`KitSetDeltaCache`), sets the packet generation and captures the shadow policy. `KitBindGateObserver` and `KitUnbindGateObserver` rebind the gate-hold observer; `KitUseGate` swaps the PC gate in every holder.

Split helpers: each engine part is reached through a named accessor, so one snippet runs against the current layout and the aac2d6a layout.
- Core components under `_core`: `KitLifecycle`, `KitRegistry`, `KitBoxes`, `KitCandidates`, `KitHideQueue`, `KitLedger`, `KitSuppression`, `KitBehind`, `KitGateHolds`, `KitHeldMask`, `KitAuditLanes`, `KitAudit`, `KitScheduler`, `KitConfirmation`, `KitConsumer`, `KitDisabledLods`, `KitShadows`, `KitPcFollow` and `KitTinyHole`.
- Consumer parts, through `KitConsumer`: `KitDecoder`, `KitLaneClassifier`, `KitFollowLanes`, `KitSuppressionPump` and `KitRestoreTriggers`.
- Disabled-LOD parts: `KitLodMembership`, `KitLodResolver` and `KitLodSwitch`.
- GPU-producer parts: `KitPart(engine, typeName)` searches the engine's fields, then `_core`, then the `QueryPipeline` field, and falls back to the engine itself. Named wrappers: `KitPipeline`, `KitGuards`, `KitOptic`, `KitActorMask`, `KitDecalPolicy`, `KitNearIgnore`, `KitNearZone` and `KitDetailPixels`. Static members go through `KitPartType(assembly, typeName)`.
- Packets: `KitQuerySlotType(assembly)` and `KitNewQuerySlot(engine)` create a packet; per-slot guard data is read and written through `KitPacketInvalidated`, `KitPacketVersions` and `KitSetPacketVersions`; `KitSetGeneration` sets the packet generation.
- Plugin API: `KitPluginApi(assembly)` resolves the plugin entry points that `tests/measurement/` snippets use (mode switch, engine and gate access, Benchmark access, runtime measurement start/sample/stop) once per loaded assembly. It probes the current owners (`HiZController`, `RuntimeMeasurement`) first, then the aac2d6a names, and throws a `MissingMemberException` listing both candidates when neither layout matches. Readers come from `KitApiGet<T>(api, key)`; `KitPluginActive(assembly)` returns the static active-measurement reader, or null for builds without one. `LoadMeasurementPlugin.cs` loads `@@BASELINE_DLL@@`, which defaults to the current DLL, so a capture against the frozen build passes `-Baseline artifacts/baseline/aac2d6a/FuckThisCulling.dll`.

`Run-Fixtures.ps1` requests an Editor script reload before the suite (skipped while playing, or with `-NoDomainReload`): fixtures are one-shot per AppDomain (submission keys) and `Assembly.LoadFrom` caches `@@BIN@@`, so a reload is what makes a rerun test the current build.

## Debugging, profiling, and measurement

1. Start with status/logs: startup phase timings/restarts, the `Hi-Z culling on` status's `seed source=pc-desired` vs fallback and `details hidden` count, camera layout, result age, busy drops, active/cold audit populations and transition counts. Enable the read-only overlay only for diagnosis; its core timing excludes UI.
2. Use ConfigurationManager **Actions** to freeze/resume visibility, start/stop frame CSV, capture 128 queries of renderer churn, or export a census. The churn capture starts only once ConfigurationManager is closed, so the queries cover the movement that follows. Pressing the button again before the menu is closed cancels the capture. Outputs are under plugin-relative `captures/`. Freeze is diagnostic and deliberately suppresses ordinary temporal/camera reevaluation.
3. Enable `GpuTimestamps` **before starting Hi-Z** for native D3D11 Hi-Z/query ranges. Missing data is unavailable, not zero. These ranges are overhead measurements, not net GPU-frame savings.
4. `tests/perf/` contains `GpuOptionCpuProbe.cs` (CPU option probe) and `DistantDetailEnvelopeFixture.cs` (distant-detail GPU envelope probe). They are synthetic component costs, not frame-time acceptance. Never run a competing GPU probe alongside fixtures or captures. `RefactorConsumerPerf.cs` is the Phase 0 CPU consumer baseline comparison and `RootConsumePerf.cs` its engine-root counterpart; see [Frozen equivalence baseline](#frozen-equivalence-baseline).
5. `tests/measurement/` is an **explicit, authorized Editor workflow**, not an automatic raid launcher: inspect/prepare the environment, enter the guarded Play session, supply a private measurement config/runtime under `@@OUT@@/measurement`, load the real plugin, wait for raid readiness, run a bounded capture/observer arm, inspect status/export, dispose owned state and finish the Editor environment. Read each body first. `PrepareCaptureEnvironment` checks the reconstructed shader prerequisites and refuses an existing live world; `LoadMeasurementPlugin` uses a non-saving config copy. `StopOwnedMeasurementRaid` requires the recorded private-profile backup and refuses an unowned raid. Do not fabricate that prerequisite or use it on the user's session.
6. `tests/analysis/AnalyzeRuntimeMetrics.py` analyzes recorder CSV/provenance/epochs; `AnalyzeAuditPopulation.py` validates audit schema/reason/lane conservation (with `TestAnalyzeAuditPopulation.py`). Pass capture paths explicitly and keep raw data outside tracked source. Preview tools in `tests/tools/` render synthetic overlay data only.
7. `tests/measurement/RunMotionSweep.cs` and `tests/analysis/AnalyzeMotionSweep.py` are the scripted motion and scope-sweep harness and its analyzer; see [Scripted motion and scope-sweep measurement](#scripted-motion-and-scope-sweep-measurement) for the exact invocation order, truth definition and limits.
8. `tests/measurement/RunSpinSweep.cs` (with `SpinSweepStatus.cs` and `StopSpinSweep.cs`) is the rotation-churn sweep. In a started Editor raid with `LoadMeasurementPlugin.cs` loaded and Hi-Z in D, it places the player on the Customs hill (camera ≈ (139.905, 4.772, −111.743), yaw 165.8°) and waits for the hidden count to settle. It then runs `stepped` (seeded 30–45° steps over 2 frames, 4–8 still frames between), `fast` (360°/s) and `slow` (45°/s), 20 s each. The opt-in `swing` pattern turns `swingDegrees` (default 360) clockwise and back once per `swingSeconds` (default 1 s), which is 720° of motion per second. Each pattern is followed by an 8 s still settle that first snaps back to the baseline yaw, so recovery and censuses compare the same view. Optional `@@OUT@@/measurement/spin-sweep.args` keys: `label`, `seed`, `patterns`, `patternSeconds`, `settleSeconds`, `swingDegrees`, `swingSeconds`, `census=true` (census at the baseline and at each settle end; each export stalls the Editor for several seconds, and the drive step is capped at 0.1 s so the stall cannot jump the yaw), `trace=true` (churn trace from each pattern start; its observer cost drops the Editor to ~15 fps, so use it for reasons, not timing) and `override.<Plugin ConfigEntry field>=<value>` (restored at the end). Output `@@OUT@@/measurement/<label>/frames.csv` has one row per frame: commanded and actual camera yaw, hidden/eligible, hide/restore transitions, state writes, queue lengths, behind counts, result age, consume ms and changed/actionable lanes, then the CPU breakdown `PrepareMs`, `CallbackMs`, `CoverageMs`, the consume phases `DecodeSetupMs`, `PackedScanMs`, `ClassificationMs`, `ConfirmationMs`, `RestoreMs`, `HideApplyMs` (cleared at every consume), `ScanPath` (-1 pumped without decode, 0 full resync, 1 full resync with forced revisits, 2 sparse GPU mask, 3 dense-mask fallback), `ScannedWords`, `DecodedWords` and the cumulative `Accepted`/`Rejected` packet counts. EFT stops applying very large accumulated player yaw, so the driver always writes a wrapped angle.

For performance claims, retain version/MVID/hashes, exact configuration, map/time/weather, camera route, AA/render scale, warmup and measurement windows, diagnostics state and cleanup evidence. Compare matched A/D **whole-frame or presentation-time** results with distribution/tails, not just average renderer counts. Do not subtract observer overhead as a hypothetical counterfactual, add overlapping CPU/GPU spans into fake frame cost, or treat a different-pose census as a draw-call comparison. An Editor fixture can verify native flags/compute parity while still missing actual raid visuals, scheduling, bot population, optics and frame delivery.

Before modifying reflected EFT/Perfect Culling integration, inspect the installed `Assembly-CSharp.dll` with the .NET/Unity decompiler tooling, resolve actual types/signatures and read relevant source/IL/callers. Never infer obfuscated fields from an older version's prose. Update focused restoration/lifecycle fixtures with the change, then run authorized verification once all coordinated edits have landed.

### Editor-hosted raid capture of the frozen baseline

`tests/measurement/RunMeasurementCapture.cs` is a method-body snippet driven by `FuckThisCulling.MeasurementNext` (keys `label`, `mode`, `overlay`, `gpuTimers`, `scenario`, `durationSeconds`, `warmupSeconds`, `metrics`). Its D arm adopts the engine the plugin already activated, because `SetMode(D)` only activates a completed preparation and `SetMode(A)` cancels it. Procedure for a D arm:

1. In a started raid, load the plugin with `LoadMeasurementPlugin.cs`.
2. Set `EnableHiZCulling` on, in the private config copy or on the plugin's entry.
3. Unpause the raid until `Mode==D`, then pause.
4. Set `FuckThisCulling.MeasurementNext` and arm. The metadata records `engineAdopted=1`. For an adopted engine the pose callback is registered after the engine's own preCull; this does not matter for `stationary`.

M0 Editor-hosted baseline (2026-11-02): baseline DLL `aac2d6a` (sha256 `e2678464…`, MVID `2f55cad9-8355-4dcd-9dc7-addc2fe16138`), Customs (`bigmap`) with no bots, PMC spawn pose position (291.79, 2.64, −197.16), rotation quaternion (0.00091, −0.15391, 0.00296, −0.98808), installed config snapshot sha256 `79dd8b7b…`, mode D, overlay and GPU timers off, scenario `stationary`, warm-up 5 s and capture 30 s (analysis window 24.99 s, 2,792 rows). Analysis with `python tests/analysis/AnalyzeRuntimeMetrics.py <csv> --warmup-seconds 5` gave:

- core envelope (Prepare + Consume + Callback + OtherCamera): mean 0.178 ms, p50 0.172 ms, p95 0.241 ms, p99 0.304 ms;
- `profilerAllocatedBytes`: p50 10,152 B, mean 13,448 B;
- `frameMs`: p50 8.69 ms, p99 13.97 ms.

Later comparisons (M3/M4) check the core-envelope median against this (+5% limit), p99 (+10% limit) and `profilerAllocatedBytes` median, and must use the same map, pose and config snapshot. This is an Editor diagnostic capture: it is not a normal-client, FPS or improvement claim. The spawn pose comes from the raid start and may differ between sessions; record it, and treat a pose mismatch as invalidating the comparison.

M3 finding (2026-11-03): single stationary arms are not a usable comparison. The spawn pose is random per raid, and at a fixed pose two raids of the same build differed by about 40% in core-envelope p50. Compare builds instead with interleaved `RunSpinSweep` arms (`patterns=slow`, `patternSeconds=48`, `settleSeconds=8`: six full turns at the Customs hill pose), each arm in a fresh Play session, at least four arms per build. Use the per-frame `consumeMs` of the `slow` rows plus the frame-rate-independent consume-per-second, and check `dt` so arms run at the same pacing (the Editor sometimes locks to 60 fps and sometimes does not). Expect a within-build arm spread of up to about 15% in the consume p50. The behavior counters (`hidden`, `changedRenderers`, hide/restore transitions) should match across builds. The M3 numbers are in the refactor plan's Phase 3 implementation notes.

Restart the Unity Editor every few raid arms. Entering and exiting Play mode appears to leak system memory; a long session ended with the Editor stuck at the main menu, and the Editor sometimes switches between 60 fps-locked and uncapped pacing mid-session. Compare only arms whose `dt` p50 matches.

CPU phase baseline (2026-11-03): 0.4.0 working tree (DLL sha256 `8381c383…`, MVID `a4a19d5e-0588-4f37-824a-a24623509a4a`), installed config snapshot sha256 `79dd8b7b…` with `override.Overlay=false` and `override.GpuTimers=false`, Customs hill pose, no bots, Editor locked to 60 fps (`dt` p50 16.6–16.9 ms), two `RunSpinSweep` arms (`patterns=slow,fast`, `patternSeconds=48`, `settleSeconds=8`) in one raid; ~126,400 eligible, ~115,500 hidden when settled. Values are per frame, arm 1 / arm 2, in ms:

| Phase | consume p50 | consume p95 | Classification p50 | HideApply p50 | Restore p50 | PackedScan p50 | Prepare p50 | changed lanes p50 | classify µs/lane p50 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| settled (arm 2 warmup) | – / 0.139 | – / 0.186 | – / 0.010 | – / 0.075 | – / 0.000 | – / 0.010 | – / 0.041 | – / 6 | – |
| slow 45°/s | 0.833 / 0.844 | 1.786 / 1.588 | 0.341 / 0.359 | 0.203 / 0.204 | 0.090 / 0.085 | 0.069 / 0.072 | 0.044 / 0.045 | 541 / 521 | 0.55 / 0.59 |
| fast 360°/s | 2.677 / 2.873 | 4.276 / 4.768 | 1.704 / 1.815 | 0.419 / 0.459 | 0.242 / 0.269 | 0.183 / 0.203 | 0.046 / 0.050 | 4,073 / 4,087 | 0.37 / 0.41 |

Findings: classification is the largest share while turning (about 63% of the fast consume), scaling with changed lanes at about 0.4–0.6 µs per lane. A settled frame with no hides or restores still spends about 0.08 ms in `HideApplyMs` (the suppression pump), about half of the settled consume. In `fast`, about 16% of decodes take the dense-mask fallback (`ScanPath` 3, 42,943 words). `PrepareMs`, `CallbackMs` (~0.016) and `CoverageMs` (~0.04) stay flat across motion. Arm 1's warmup (engine still hiding its startup backlog) showed `HideApplyMs` p50 0.87 ms. This is an Editor diagnostic, not a client, FPS or A/D claim.

Pump attribution (2026-11-03, same pose and arguments, one arm with temporary `Stopwatch` laps around each `SuppressionPump.PumpSuppressionOnly` step and around `LodGroupSwitch.Audit`, since removed; this session ran uncapped at `dt` p50 9–13 ms, so only the split is comparable, not the totals). Per-frame p50 in ms:

| Phase | HideApply | LOD audit | LOD queue | behind hides | gate catch-up | retry pass | dequeue + validate + hide |
| --- | --- | --- | --- | --- | --- | --- | --- |
| settled | 0.067 | 0.059 | 0.001 | 0.000 | 0.000 | 0.005 | 0.000 |
| slow | 0.170 | 0.057 | 0.028 | 0.019 | 0.000 | 0.011 | 0.023 |
| fast | 0.479 | 0.062 | 0.001 | 0.403 | 0.000 | 0.000 | 0.000 |
| warmup (startup backlog) | 0.584 | 0.054 | 0.164 | 0.000 (p95 0.51) | 0.327 | 0.004 | 0.000 |

The settled pump cost is almost entirely the per-frame disabled-LOD audit (`LodGroupSwitch.Audit`: the 32-group state check plus the `GetLODs` membership cursor; the two loops were not timed separately). In `fast` the pump is the off-screen behind-hide drain, about 3 µs per hide at its 128-per-frame budget. At startup the gate-hold catch-up and the LOD disable queue dominate. The pending-hide queue, its geometry validation and the confirmation requeue are negligible in every phase.

Classification attribution (2026-11-03, same pose, temporary per-step `Stopwatch` laps in `LaneClassifier.Classify` and per-path laps in `BehindFollowLanes.Transition`, since removed; the laps inflate absolute costs). In `fast` about 4,600 lanes per frame reached the loop: 75% follow lanes and 72% owned state-3 lanes. `Transition` took 45–51% of classification. About 3,240 calls per frame were owned state-2/3 lanes, for which it does nothing but costs about 190 ns each (most likely cache misses on the `Record` and renderer reads; not measured directly). The rest of the loop per lane was the state branch (~75 ns), `BehindHides.Observe` (~55 ns), `AuditLanes.Sync` (~43 ns), the registry/box filter (~43 ns) and the behind-hold reads (~33 ns).

Owned follow skip (same day): `LaneClassifier` no longer calls `Transition` for owned state-2/3 lanes; behaviour is unchanged. Compared against baseline `8381c383…` with interleaved arms, four per build (`patterns=slow,fast`, Editor restarted after four arms, uncapped pacing with `dt` p50 10–16 ms). Classification cost per actionable lane (median over arms of the per-frame p50, frames with at least 50 lanes):

| Pattern | Baseline ns/lane (arm range) | Changed ns/lane (arm range) | Change |
| --- | --- | --- | --- |
| slow | 570 (556–591) | 510 (503–527) | −10.5% |
| fast | 405 (391–412) | 367 (355–382) | −9.4% |

Every changed arm was below every baseline arm. Classification per second of fast spinning fell from 111.5 to 99.3 ms/s (median over arms). Hide and restore rates and the hidden count matched between builds. Editor diagnostic only.

Build bisect, behind hides off (2026-11-03, same pose, one `RunSpinSweep` arm per build, each in a fresh Play session, installed config snapshot with `Overlay`, `GpuTimestamps` and `OffscreenBehindHides` false, uncapped pacing). Builds before `aac2d6a` have no `FuckThisCulling.Engine.VisibilityEngine`, so they need a loader that reads the plugin's `engine` field instead of `KitPluginApi`. Hi-Z CPU (prepare + consume + callback) per second of spinning, in ms/s:

| Build | slow | fast | settled |
| --- | --- | --- | --- |
| 0.3.0 release zip | 36.4 | 70.9 | 17.8 |
| `6376821` | 38.9 | 71.1 | 19.0 |
| `002605f` | 38.6 | 75.4 | 18.6 |
| `aac2d6a` | 39.5 | 73.0 | 21.1 |
| current tree | 40.2 | 73.9 | 21.9 |
| current, behind hides on (budget 32) | 61.8 | 142.5 | 20.1 |
| current, same raid, behind hides then switched off live | 35.7 | 71.5 | 18.7 |

With behind hides off, every build sits within the arm-to-arm spread; there is no CPU regression from 0.3.0 at this pose. Behind hides at the default budget of 32 per frame roughly double the spinning cost (about 2,200–2,600 hides and reveals per second, against 300–1,100 without them). Switching them off live leaves no extra cost behind.

Swing, current tree (same day, one arm, `patterns=swing` with the defaults: 360° clockwise and back each second, 48 s, behind hides off; the hidden count had not fully settled, about 81k instead of about 110k). Hi-Z CPU was 2.30 ms per frame mean (p50 2.23, p95 4.07), or 141 ms/s. Classification took 1.88 ms of it, for a p50 of 8,614 changed lanes per frame (about 220 ns per lane). Packed scan took 0.20 ms, with the dense-mask fallback on 18% of frames. Restores, the hide pump, prepare and callback each stayed below 0.08 ms. There were about 700 hides and 740 reveals per second. At this turn rate the cost is almost entirely the number of lanes crossing the frustum edge each frame.

The same swing on `6376821` (old-layout loader, same config; its hidden count was also unsettled, about 83k) cost 2.55 ms per frame mean (p50 2.46, p95 4.49), or 144 ms/s. Changed lanes were a p50 of 9,152 per frame. It applied fewer hides and reveals (about 180 and 270 per second). The current tree is not slower under this motion.

Proof-hidden lanes no longer report behind flips (same day, current tree, one arm, behind hides on at budget 32, compared with the earlier `live-on` arm of the same build without the change). Lanes reaching the classification loop per second fell from 290k to 78k in `fast` and from 42k to 16k in `slow`. Behind hides off gives 41k and 9k. Classification fell from 98.2 to 79.4 ms/s (`fast`) and from 20.4 to 14.7 ms/s (`slow`). Hi-Z CPU fell from 142.5 to 121.3 ms/s and from 61.8 to 53.7 ms/s. The remaining lanes are the costly ones (behind candidates, follow lanes, reveals), so the cost per lane rose. Hide and reveal rates and the behind-hidden count were unchanged. The CPU figures are one arm each.

### Fixed-pose A/D measurement protocol

These tools collect attribution and timing evidence; they do not establish an improvement merely by exporting successfully.

Keep the **BepInEx configuration menu closed during capture**. Both matched and plain runs wait for it to close, count down **5 seconds**, and show progress on screen. Reopening it during countdown resets the countdown. During recording, reopening pauses elapsed/arm clocks without restarting warm-up; rows remain recorded and flagged `uiOpen=1` while open and for the first two seconds after closing. These rows are excluded from analysis after warm-up exclusion, with excluded counts reported per run and per arm; historical CSVs without `uiOpen` are treated as menu-closed (`0`). The `uiOpen` column is the final CSV column, after `processKcycles`.

1. In an authorized in-game raid, choose a repeatable pose (for example, the Customs scoped view from the draw-call investigation). Stand still, fix the scope/ADS state, and keep time of day, weather, map, bot/workload population, resolution, AA/render scale and diagnostic settings unchanged. Record those conditions separately; the metadata cannot prove weather or workload equivalence. Avoid menus, camera movement, captures or other competing GPU work during timed arms.
2. At that pose, select **A (vanilla)** and export a culling census through **Actions**. Switch to **D (Hi-Z)**, wait for activation and consumed queries to settle, then export the second census without moving or changing scope state. Keep both export directories from the same process where possible. Do not freeze visibility for the timed benchmark; freeze changes normal reevaluation behavior.
3. Each census contains `renderers.csv`, `shader_summary.csv` and `summary.txt`. A uses the active FPS camera's non-jittered projection without requiring an engine; engine-dependent columns are unavailable (`-1`). D uses the consumed query pose, so inspect its age and `optic_merged`. Shader/instancing/LOD membership, PC cell visibility, padded engine boxes, handoff outcome and proof age help explain renderer differences. Summary provenance includes pose, normalized policy `config_sha256`, process `session_id`, PC static-cell inventory (including disabled LOD groups and null/empty/populated list state) and mesh+material+slot instancing groups with exactly one drawn member. The shared config hash excludes the A/D enable toggle, mode/status/actions and non-setting state strings so equal settings hash identically in A and D; the census still retains the full `Policy` text for provenance. Last-member counts are diagnostic group membership, not evidence that a GPU batch was removed.
4. Configure **Instrumentation** settings `MatchedArmSeconds` (default 30, range 10–600), `MatchedWarmupSeconds` (default 5, range 0–120) and `MatchedRepeats` (default 2, range 1–10), then invoke **Actions → Matched A/D benchmark**. These settings are **captured when the matched run starts**, not live arm controls. Arm seconds are the total window **including** warm-up: default 30 seconds includes 5 warm-up seconds and approximately 25 measured seconds. Warm-up is clamped to the arm duration; keep it shorter so usable samples remain. The schedule is `A1,D1,D2,A2,A3,D3,D4,A4,...`; each repeat supplies an ABBA block. Arm clocks start only once the target mode is active (D waits for preparation), and `armWarmup=1` flags rows within the arm's warm-up window. Invoking the action again stops the run; stop, raid end and failure restore the original mode.
5. Retain the benchmark CSV and its `<csv>.benchmark-meta.txt` sidecar together. The latter records plugin version/MVID, policy hash, map, starting pose/FOV/screen and captured schedule/settings; it is starting provenance, not a per-frame motion check. The CSV appends SetPass/triangle/vertex counts and `Camera.Render`/wait-for-present recorder timings alongside existing frame/CPU/GPU timing and draw/batch counters. Immediately after `armLabel,armWarmup` come `mainThreadKcycles,renderThreadKcycles,jobWorkerKcycles,processKcycles,uiOpen`. Unsupported recorders remain `-1`, never synthetic zeroes.

   The small always-visible top-centre progress box does not require **Show overlay**. Matched examples are `arm D2 (3/8) warm-up 3/5 s`, `arm D2 (3/8) 17/30 s`, and `waiting for Hi-Z activation for D3`. Plain capture shows `Capturing: 42 s, 123 rows`; the pre-capture countdown shows `closing menu detected, starting in 5…`. ConfigurationManager Status receives phase changes and roughly once-per-second progress; GUI text refreshes at most once per second. Menu pause/resume, each arm start/end, completion and abort are logged, not every elapsed tick. Completion replaces progress with `done in 9m12s; saved <file>` for about ten seconds; interrupted matched runs show `aborted: <reason>; saved <file>`.
6. Run the analyzers with Python 3 (standard library only); existing `--csv` destinations are not overwritten:

   ```text
   python3 tests/analysis/CompareCensus.py captures/census-A captures/census-D --csv artifacts/census-comparison.csv
   python3 tests/analysis/CompareBenchmark.py captures/runtime-run.csv --csv artifacts/benchmark-comparison.csv
   python3 tests/analysis/CompareBenchmark.py captures/run-1.csv captures/run-2.csv
   ```

`CompareCensus.py` refuses different configuration hashes and poses more than **0.05 m** or **0.5°** apart. `--allow-pose-mismatch` overrides only the pose check for diagnosis, not the configuration check. Matching process `session_id` values permit renderer-ID joins; otherwise it falls back to scene+hierarchy path and refuses ambiguous fallback matches. Unmatched renderers are reported as absent, not proven hidden. The shader table compares drawn-colour renderer state and material-slot query estimates; D-only attribution breaks down eligibility, handoff, LOD/group-enabled, static batching, material instancing and D reason codes, while A-only attribution uses the D reason code explaining suppression when available. Breakdown dimensions overlap and must not be summed.

`CompareBenchmark.py` requires matching configuration hashes and assembly MVIDs. It excludes unlabeled, warm-up and `uiOpen=1` rows, keeps repeated arm labels separate across input files, reports each arm's mean/p50/p95/p99 with available/missing counts, and computes D−A statistics for adjacent scheduled pairs (`A1/D1`, `D2/A2`, ...). Pooled A/D row distributions are descriptive; the deterministic bootstrap 90% interval for the pooled median difference resamples whole runs when multiple runs exist, otherwise whole adjacent arm pairs. It does not resample individual frames as independent experiments. With fewer than two complete resampling clusters the interval is unavailable. Short captures and a small number of arms do not establish stable tail estimates or eliminate temporal confounding.

For **CPU-cost evaluation**, the busy-cycle metrics `mainThreadKcycles`, `renderThreadKcycles` and `processKcycles` are primary; frame time is secondary when GPU-bound (wait-for-present above approximately **0.5 ms**). These are per-frame `QueryThreadCycleTime`/`QueryProcessCycleTime` deltas in thousands of cycles, independent of frame pacing, not elapsed frame spans. `jobWorkerKcycles` sums matched Unity job workers; render-thread availability depends on finding `UnityGfxDeviceWorker`. The sidecar records matched thread IDs/names in `cpu_threads`, `logical_processors`, and `tsc_mhz` from the processor registry `~MHz` value (nominal TSC rate on invariant-TSC CPUs; unavailable is `-1`). Process cycles include driver threads and overlap the thread categories: **do not add main, render, jobs and process together**. Missing cycle columns in historical CSVs and `-1` samples are unavailable, never zero. Every comparison table includes the cycle metrics; when a capture has positive `tsc_mhz`, it also includes `kcycles / tsc_mhz` equivalents labelled **approx CPU-busy ms at nominal TSC**, converting each capture before pooling. These approximations are not measured thread duration or presentation latency, and CPU-cost reductions alone do not establish an end-to-end frame-time improvement.

Main-thread cycles include this plugin's main-thread visibility and measurement overhead; they are not an isolated cost for the vanilla renderer. Process cycles include other plugins, driver threads and other process work. Counter baselines advance even on omitted countdown, preparation and transition frames, preventing a multi-frame delta from smearing into the next retained row. Unsupported APIs/access and absent matches are unavailable (`-1`). Thread discovery is a startup snapshot, not repeated scanning: an exited/failed thread is dropped and closed rather than following a reused thread ID, while remaining workers still contribute; a category with no surviving counters is `-1`. The final sidecar `cpu_thread_notes` records per-thread dropped states after capture handles have been disposed. `cpu_threads`, `cpu_thread_discovery`, `logical_processors`, `tsc_mhz` and `tsc_mhz_note` describe discovery and the nominal-TSC caveat; a registry frequency is not a measured invariant-TSC calibration, so the busy-ms conversion remains approximate even when available.

Interpretation rules: census colour state and `isVisible` are **not GPU draws**, and the estimated material-slot totals do not model static batching, instanced batch removal, extra passes or every camera. Correlate with captures before claiming saved draws. `Camera.Render`, CPU, GPU and wait-for-present spans may overlap and are **not additive**; do not sum them into frame time or subtract observer overhead as an exact counterfactual. Recorder values are Unity observations, not proof of presentation latency. `-1`/NaN measurements are unavailable and excluded from statistics with missing counts, never treated as zero. Only matched whole-frame/presentation evidence with the recorded workload supports a replacement-performance claim; this tooling alone is not in-game visual/optic acceptance.

For an offline parser/report regression without a game, run `python3 tests/analysis/CompareCensus.py --self-test` and `python3 tests/analysis/CompareBenchmark.py --self-test`. Both fabricate temporary synthetic exports, check comparison output and rejection/missing-data behavior, and remove the inputs on exit. Synthetic self-tests are not performance evidence.

### Scripted motion and scope-sweep measurement

Purpose: measure, under a deterministic frame-indexed motion script in an Editor-hosted raid, (a) **missed renderers** (FTC-owned-hidden renderers that are visible by line of sight in the FPS/optic frustum), (b) **reveal latency** (frames and ms until FTC releases such a renderer), (c) the `ResultAge` distribution and (d) hide/reveal counts, per script segment. It is a diagnostic for the open motion-margin and optic-turn-lead candidates in [performance-correctness-handoff.md](performance-correctness-handoff.md); like every `tests/measurement` workflow it is an explicit, authorized Editor session, not in-game, bot, AA or presentation acceptance, and it supports no performance claim. A snippet is a method body; run each with `./scripts/Invoke-Bridge.ps1 -UnityProject <Unity-project> -Snippet <file>`.

**Files.** `tests/measurement/RunMotionSweep.cs` (arm; reads `@@OUT@@/measurement/motion-sweep.args`), `MotionSweepStatus.cs` (read-only status), `RequestMotionSweepStop.cs` (early stop with export), `tests/analysis/AnalyzeMotionSweep.py` (per-segment metrics, two-run comparison, `--self-test`). Output per run: `@@OUT@@/measurement/<label>/` with `frames.csv` (one row per FPS frame, warmup rows flagged `measured=0`), `episodes.csv`, `motion-sweep.metadata.txt` (provenance and totals), `script.txt` (segment table with per-segment yaw hashes) and `args.txt` (copy of the arguments).

**Invocation order.** One raid, any number of runs:

1. EFT closed, then build the current Release plugin (`dotnet build FuckThisCulling.slnx -c Release`, or the `Build.ps1` options above); the runner loads `@@BIN@@/FuckThisCulling.dll`, its timing DLL and `assets/fuckthisculling` and records their hashes. Copy the installed config (`<SPT>/BepInEx/config/<PluginInfo.Guid>.cfg`) to `@@OUT@@/measurement/installed-config-before.cfg`; the loader reads this private non-saving copy, never the installed file.
2. Start the SPT server (`$TARKOV_UNITY_SPT_RUNTIME/SPT.Server.exe`; see `skill://tarkov-modding/editor-raid.md`), paused Edit mode, `MainScene` not dirty.
3. `PrepareCaptureEnvironment.cs`; then `skill://tarkov-modding/editor-raid/10-enter-play.cs`; wait for `skill://tarkov-modding/editor-raid/20-menu-ready.cs` (`menu=True`); start the raid **once** with `skill://tarkov-modding/editor-raid/30-start-customs.cs` (profile-affecting, never retry, inspect with `skill://tarkov-modding/editor-raid/31-entry-state.cs` instead); poll `skill://tarkov-modding/editor-raid/40-raid-ready.cs` until `ready=True` (pauses the Editor). Keep the GameView focused for the whole session. `MeasurementRaidStatus.cs` is a read-only check.
4. `LoadMeasurementPlugin.cs` (paused Play, no other plugin; starts in A).
5. Write `@@OUT@@/measurement/motion-sweep.args`, then `RunMotionSweep.cs`. The arm validates the paused started-raid preconditions and the player prerequisites, sets overlay/GpuTimers off and any `override.*`, registers its pose callback **before** `SetMode(3)` creates the engine, enters D, unpauses, warms up, waits for the owned count to settle, runs the script and **pauses itself**, exporting and restoring on the next paused Editor tick. Poll `MotionSweepStatus.cs` (or `MeasurementCaptureStatus.cs`) until `active=False status=complete`; `RequestMotionSweepStop.cs` ends a run early (the script is then incomplete and the analyzer warns). Do not use menus, other Editor windows or other GPU work meanwhile.
6. Analyze: `python3 tests/analysis/AnalyzeMotionSweep.py artifacts/test-output/measurement/<label> [--summary FILE] [--csv FILE]`.
7. A/B in the same raid: write a new arguments file (new `label`, same `seed`/`segments`/oracle arguments, different `override.*` or after loading another build in a fresh session) and arm again; the previous run restored A, camera pose, player yaw/pitch, tilt, aim and zoom extreme. Then `python3 tests/analysis/AnalyzeMotionSweep.py <labelA> <labelB>`.
8. Teardown: `DisposeMeasurementPlugin.cs`; end the raid with `skill://tarkov-modding/editor-raid/90-end-raid.cs` (or `StopOwnedMeasurementRaid.cs` for an owned research raid); `FinishMeasurementEditor.cs`.

**Arguments** (`key=value` lines, `#` comments; unknown keys are refused; defaults in parentheses): `label` (required, unique, becomes the directory), `seed` (1), `segments` (`all`, or comma list of `strafe,lean,flick,ads,zoom,scoped`), `warmupFrames` (240), `settleStableFrames` (90), `maxSettleFrames` (1500), `oracle` (true), `oracleMaxDistance` (150 m), `maxCandidates` (4000), `pointCap` (4), `minClearPoints` (1), `resolveFrames` (3), `strafeAmplitude` (0.8 m), `allowUnavailable` (false), `maxRows` (12000), `maxWallSeconds` (1200) and `override.<Plugin ConfigEntry field>=<value>` (restored at finish, the config is never saved; overlay, debug and GpuTimers are runner-controlled). Overrides are applied in A before `SetMode(3)`, so settings captured when D starts are honoured; other installed settings stay unless overridden. All other installed policy values are recorded as `installedPolicy.*`/`armPolicy.*`.

**Script** (frame-indexed, so a repeat issues the same commands regardless of frame time; commanded yaw offsets are precomputed from `seed`, hashed per segment and in `script.sha256`). Default segments in order: `strafe-slow`/`strafe-fast` (camera translation +/-`strafeAmplitude` m along the arm-time camera-right at periods 240/90 frames); `lean-in-right`, `lean-out-right`, `lean-in-left`, `lean-out-left` (`MovementContext.SetTilt(+/-5 or 0)`, EFT then smooths the camera); `yaw-flick` (seeded 50-120 degree flicks with 4-10 frame ramps and returns) and `yaw-reversal` (eight seeded alternating 30-70 degree reversals); three `ads-enter-n`/`ads-exit-n` cycles (`FirearmController.SetAim(bool)`); `zoom-hold` and four `zoom-step-n` (`ScopeZoomHandler.ForceChangeScopeState()`, which jumps between the optic's minimum and maximum zoom; intermediate zoom values are not driven); `scoped-hold`, `scoped-yaw-slow` (10 degrees, 240-frame period), `scoped-yaw-medium` (25 degrees, 120), `scoped-yaw-fast` (40 degrees, 60), `scoped-flick` (seeded 15-40 degree flicks) while ADS; an `ads-release` segment is appended whenever ADS would otherwise be left on. Yaw commands set `Player.Rotation` every frame at `Camera.onPreCull` (effective the next frame, deterministic), strafe overrides the camera pose at `Camera.onPreCull` from the arm-time pose (the player does not move), and the actual camera pose/rotation delta, tilt, aiming, `opticLive`, optic FOV and zoom FOV are recorded per frame, so the commanded and the achieved motion can be compared. Lean needs a non-mounted player, ADS/zoom/scoped need a `FirearmController` in hands, and zoom steps need an active adjustable-zoom `ScopeZoomHandler`. If a prerequisite is missing the arm **refuses** before changing anything; `allowUnavailable=true` instead skips and records those segments in `script.unavailable` (a skipped script has a different `script.sha256`, and the analyzer refuses to compare it with a full one). ADS success is never assumed: scoped rows are only meaningful where `aiming`/`opticLive` are 1 (`aimingShare`/`opticLiveShare` are reported per segment).

**Truth definition and limits.** A renderer is *hidden-while-visible* (missed) in frame f when all hold at the FPS `onPostRender` of f, after the engine has consumed results and applied hides for that frame: (1) the engine owns its hide (`SuppressionLedger.IsOwned`, enumerated through `OwnedCount`/`OwnedAt` on `EngineCore.Ledger`; sibling shadow proxies and retired slots are skipped); (2) its engine-registered unpadded world AABB (`RendererRegistry.RawBounds`) intersects the FPS camera frustum (`nonJitteredProjectionMatrix * worldToCameraMatrix`), or the live optic camera's frustum when `opticLive`, within `oracleMaxDistance` (the frozen aac2d6a build keeps these on `VisibilityEngine._owned` and `Entry.rawBounds`, which the harness also reads); (3) at least `minClearPoints` of nine interior sample points (center and the eight corners shrunk to 75 %) have an unobstructed physics ray from that camera against `LayersMaskController.HighPolyWithTerrainMask` (EFT's own line-of-sight mask; triggers ignored; a first hit inside the AABB expanded by 0.2 m counts as the renderer itself, a camera inside the AABB counts as visible). The test uses the pose actually rendered in frame f and the current collider state, so it has **zero result age** and is independent of Hi-Z. Candidates are tested nearest first, at most `maxCandidates` per frame; the remainder is counted in `candidateOverflow` (missed counts are then a lower bound). An *episode* is a maximal run of such frames for one owned renderer, tolerating gaps of up to `resolveFrames`. It ends **revealed** (FTC released the renderer: reveal latency = frames and Unity unscaled-delta ms from the first missed frame to the frame FTC no longer owned it), **resolved** (still hidden but no longer visible by line of sight), **identity** (slot reassigned) or **stopped** (window end). Only revealed episodes are latency samples; the others are right-censored and are reported as counts. `startKind` separates `hide-created` (visible within one frame of the hide, i.e. a hide of something already visible) from `became-visible` (hidden while occluded, then became visible: the case a candidate motion margin or optic turn lead would target). `maxClearPoints` lets the analyzer apply a stricter truth afterwards (`--min-clear-points`), but only to episodes; per-frame missed counts always use the run's `minClearPoints`.

Limits, deliberately: physics colliders are not render meshes. Foliage, fences, glass, decals and renderers without colliders do not block rays (they inflate missed counts), thin colliders without a visible mesh block them (they hide real misses), and nine rays can miss peek-around visibility. The AABB test is conservative. So the oracle is an **upper-bound proxy for line-of-sight visibility, not rendered-pixel truth**; read missed counts as comparable between runs of the same script and map, not as absolute popping counts. Compare against `episodes.csv` rows with high `maxClearPoints` and spot-check named renderers (`rendererName`, `startDistance`) before trusting a class of misses. A hide and a restore of the same renderer inside one frame are invisible to the per-frame ownership diff; `hideTransitionsDelta`/`restoreTransitionsDelta` (engine counters) are recorded next to `newHidesSet`/`revealsSet` and the analyzer warns when totals differ (a `RestoreAll` burst also shows there).

**`ResultAge`** is `VisibilityEngine.ResultAge`, the frames between the current frame and the source frame of the retained Hi-Z result consumed in that frame's `onPreCull`; it is recorded per frame and summarized as mean/p50/p95/p99/max and bucket shares, and per episode at start, maximum and end. Zero also appears when no result has been retained yet (`rejection` shows `awaiting result`).

**Analyzer.** `python3 tests/analysis/AnalyzeMotionSweep.py RUN [RUN_B]` prints provenance, warnings (incomplete script, unsettled start, errors, skipped segments, candidate overflow, hide/reveal counter mismatch, no oracle rows) and, per segment plus `ALL`, frames, owned count, missed-frame share and missed renderers per frame, episode counts by end kind and start kind, reveal latency p50/p95/p99/max in frames and ms, `ResultAge` percentiles and shares, hide/reveal counts (set diff and engine counters) and aiming/optic shares. With two runs it refuses to compare differing `script.sha256`, seed, map, oracle arguments or skipped segments (`--allow-mismatch` for diagnosis only), lists provenance keys that differ (MVID, assembly/asset/config hashes, overrides, start pose) and prints B - A per metric. Unavailable values (`-1`, NaN, empty, or `oracle=false` rows) are excluded and counted, never treated as zero. `--summary` and `--csv` write new files only. `python3 tests/analysis/AnalyzeMotionSweep.py --self-test` fabricates synthetic runs and checks the metrics, censoring, unavailable handling and mismatch refusal; it is not game evidence.

**Provenance and interpretation.** `motion-sweep.metadata.txt` records the plugin MVID and file hashes, runtime asset/timing DLL hashes, source hashes, installed and loaded config, every policy value at arm, overrides, seed, script hash and segment table, arguments, Unity/device, map, camera pixels, arm-time camera and player pose, mask, QPC data and finish reason. Editor caveats: the harness's own oracle time is part of every frame (`oracleMs` per row, `totals.oracleMs`), so frame time is higher and less regular than a client's and time-based engine behaviour (for example the 0.4 s hide block after ADS exit) spans fewer frames; compare runs only with the same oracle settings. A run that did not settle, did not finish, or whose `originalPosition`/`originalRotation` differ from its comparison partner is not a matched pair. Do not infer performance, in-game pop-in rates or acceptance from these numbers; use them to decide which motion-margin or optic-turn-lead change is worth a matched A/D in-game follow-up.
