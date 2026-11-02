# 0.4.0 cleanup handoff

Date: 2026-11-02. Baseline: commit `6376821`, version 0.3.0. Source: a read-only audit by 13 scouts over `src/`, `assets/Visibility.compute`, `tests/`, `scripts/`, the build files, `docs/`, `AGENTS.md`, `workstation.md`, git history and the open kata issues. The orchestrator re-checked the key claims against the tree (marked ✔).

Goal of 0.4.0: remove stale code and options, fix inefficiencies and duplication, bring the docs up to date, align the repo with `skill://tarkov-modding`, `skill://tarkov-project` and `skill://csharp-consistency`, shrink `AGENTS.md` and delete `workstation.md`, then set the version to 0.4.0.

**Precedence (user ruling for this release):** where a skill rule makes sense, the skill wins over the current `AGENTS.md`. `AGENTS.md` keeps only project-specific invariants and persisted contracts.

**Implementer rules:** read `skill://tarkov-modding` (including `config.md` and `editor-raid.md`) and `skill://csharp-consistency` first. Never rename persisted config sections or keys, A=0/D=3, or the GUID. Remove every removed setting with a one-time `Config.Remove`. Reflection strings in `tests/fixtures` name production members, so each deletion lists the fixtures to update. Do not commit; the user commits.

---

## 0. Decisions (made by the user, 2026-11-02)

All nine decisions are settled. The work packages below already include them; this table is the authoritative record.

| ID | Topic | Decision | Consequences for the implementer |
|---|---|---|---|
| D1 | Staged query cadences N2–N4 (`Experiments/QueryCadence`) | **Remove N2–N4. `EveryFrame` is the only query cadence;** staged cadences cause too much pop-in. | The setting has one value left, so remove the whole option: the `QueryCadence` enum, its bind, and `Config.Remove("Experiments","QueryCadence")`. Delete the staged and ranged paths (WP-C1). Code shared with the every-frame path stays (hide budgets, `SnapshotCoverage`). (ENG-8, ENG-10) |
| D2 | `Experiments/ChangeDetection` | **The GPU word mask is the only change-detection mode. Remove the CPU policy option.** The scope below was confirmed by the user on 2026-11-02. | Remove the `ChangeDetectionMode` enum, the bind (`Config.Remove("Experiments","ChangeDetection")`), the `gpuChanges` flag branches and the `CpuPackedScan` measurement arms. **Correctness limit:** the full packet scan `VisibilityDeltaCache.Update` is not a policy alternative. It is the GPU path's own resync step, and `UpdateGpuMask` calls it (`GpuChangeScan.cs:17,25`, `QueryExperiments.cs:132–135`) in three cases: the first packet, a token gap (the mask was built against a packet the CPU never consumed), and a dense mask (more than `max(32, words/8)` dirty words, where scanning everything is cheaper). It must stay as an internal resync, not as an option. (ENG-2, ENG-9, OPT-5, ARCH-5) |
| D3 | `ShadowExperiment` | **Remove.** | Delete `ShadowExperiment.cs`, the `ShadowExperimentScope` enum, its bind (`Config.Remove("Controls","ShadowExperimentScope")`), the action button and `BlockHiZDuringShadowExperiment` (`Plugin.cs:295,360,409,483,486`, `Controls.cs:30,41,79`, `Benchmark.cs:71`). Record the removal in history.md. (LIFE-6) |
| D4 | `OpticDepthProbe` | **Remove.** | Delete `OpticDepthProbe.cs`, the probe scheduling and logging in `OpticCamera.cs:19–21,194–232`, the `ProbeOrientation` kernel, the bind (`Config.Remove("Instrumentation","OpticDepthProbe")`) and `OpticDepthProbeGpuFixture`/`Status` (update the fixture registry and counts). (LIFE-7) |
| D5 | `OffscreenBehindHides` | **Keep it and make it default on.** The user did a preliminary in-game acceptance and found it acceptable; that run was never recorded. | Set the default in `Settings.cs:75` to `true` and drop "EXPERIMENT" from the description. It is now a shipped feature, so it stays in Performance, not `9. Debug` (`OffscreenBehindHidesPerFrame` stays advanced). Record the acceptance (user, preliminary, in-game, visual only, no performance measurement) in history.md and `architecture.md:201–211`, replacing "no measurements exist" with that wording. Update the AGENTS.md invariant: it is no longer "experiment only, default off"; the hide rules themselves are unchanged. **Existing cfgs:** BepInEx saves every entry, so users with a 0.3.0 cfg keep the saved `false`. Per AGENTS, user values are not rewritten. The changelog tells existing users to enable it. (SUPB-1, SUPD-9) |
| D6 | `Controls/KeepAllResearchGeometryVisible` | **Keep as a debug toggle only.** It goes in `9. Debug` with `advanced: true`, default `false`, and no hotkey. It resets to `false` every time the plugin starts (the current `Settings.cs:91` behavior) and is never on by default. | Keep the key name (persisted). Move it from `6. Debug` to `9. Debug`. Add a comment at `Settings.cs:91` that the reset is intentional. Its live readers (`DebugVisible`) stay. (OPT-2, LIFE-5, SUP-1) |
| D7 | Legacy GUID chain | **Remove all of it.** | Delete the `FtcLegacyPluginGuid` property and the `PluginInfo.LegacyGuid` generation (`Directory.Build.props:5`, `Directory.Build.targets:12`), `[BepInIncompatibility]` (`Plugin.cs:17`), the legacy cfg import (`Plugin.cs:341–349`), the `Build.ps1` incompatibility assert (`:74–75`) and the hard-coded `TarkovHiZCulling` folder guard (`:99–100`). Delete the AGENTS rule "imported legacy settings override fresh tuned defaults". Fold `docs/migration.md` (the research → 0.2.0 migration) into history.md and delete it. The orphan cleanup still removes the known legacy keys that earlier imports copied into users' cfgs (WP-B2). (LIFE-11, STD-14) |
| D8 | Mid-raid/startup handoff runs in one blocking call (`AdvanceHandoff(double.PositiveInfinity)`, `Plugin.cs:282,324`) | **Accepted as designed.** Turning Hi-Z on mid-raid can cost a startup hitch. That is acceptable: the toggle is rarely used, and a staged handoff would only take longer overall. | Don't change the code. State the hitch in the `Controls/EnableHiZCulling` description and in architecture.md (startup section). Close kata `kjqr` as accepted with this rationale. (SUPD-4) |
| D9 | Code style | **Adopt the house `.editorconfig` and migrate the code style as the final step of 0.4.0** (Phase F). | Phase A only turns on `TreatWarningsAsErrors`. The `.editorconfig`, `EnforceCodeStyleInBuild` and the reformat land together in Phase F, after all functional changes, so the reformat diff contains no behavior change. Constraints are listed in Phase F. (CS-11, STD-7) |

---

## 1. Work packages

Ordered phases. Packages inside a phase have disjoint file ownership and can run in parallel. Each phase ends with the gates in §3.

### Phase A: build, packaging and environment alignment (skill conventions)

**WP-A1: game path and Unity project resolution** (STD-3, STD-4, STD-13, STD-17, AGT-3, AGT-4)
- `SptInstallPath` defaults to `$(TARKOV_SPT_INSTALL)`. Remove the `Directory.Build.local.props` import (`Directory.Build.props:16–17`), the `SPT_INSTALL_PATH` fallback (`:18–20`) and the tracked `Directory.Build.local.props.example`, including its `FuckThisCulling.slnx` `<File>` entry. Keep the `-p:SptInstallPath=` override; the skill allows it.
- The validating target (`Directory.Build.targets:3`) also checks `EscapeFromTarkov_Data/Managed/Assembly-CSharp.dll`, and its error text names `TARKOV_SPT_INSTALL`.
- Rename `FTC_UNITY_PROJECT` to `TARKOV_UNITY_RECOMP` in `scripts/Invoke-Bridge.ps1:19–27`, `scripts/Build-Assets.ps1:4`, `scripts/Run-Fixtures.ps1:115` and `tests/analysis/UnityPlayerLayout.py:220–227`. Keep `-UnityProject` as the parameter name.
- One resolution chain: the scripts read the evaluated MSBuild property instead of each running their own fallback chain.
- ✔ The user environment already sets `TARKOV_SPT_INSTALL`, `TARKOV_UNITY_RECOMP` and `TARKOV_UNITY_SPT_RUNTIME`. `SPT_INSTALL_PATH` and `FTC_UNITY_PROJECT` are unset, so the cutover breaks nothing locally. After the cutover, delete the local `Directory.Build.local.props` (gitignored).
- Docs: `README.md:98`, `docs/development.md:25–35` (also replace the `F:/TarkovUnity3` example with `<Unity-project>`, DOC-4), `docs/migration.md:45`.

**WP-A2: identity and standalone property names** (STD-1, STD-2)
- Rename `FtcPluginGuid`, `FtcPluginName` and `FtcSptLabel` to `PluginGuid`, `PluginName` and `SptLabel`, and delete `FtcLegacyPluginGuid` (D7). Add `ModName` if the template uses it. Rename `FtcStandaloneTest` to `SptStandaloneTest` (`Directory.Build.targets:2,6`, `tests/unit/UnitTests.csproj`). Values do not change.
- Update the `Build.ps1` `-getProperty` lists and error messages (`:8,12–17,73,86`) and the targets' `PluginInfo` generation.

**WP-A3: packaging and install** (STD-8, STD-9, STD-10, STD-11)
- ZIP: `artifacts/release/FuckThisCulling-<semver>-SPT4.1-<treehash12>.zip`, with the sibling receipt `<zip>.receipt.json`. Use a git tree hash; the current source hash is a file-list hash (`Build.ps1:87–90`). Fail if the tree can't be hashed or changes during the build. `-UseExistingBuild` and `-ReuseNative` read the new receipt location.
- Remove `build-receipt.json` from the payload (`Build.ps1:89`). The payload is DLLs, bundle, native DLL and LICENSE only.
- Remove the install backup branch (`artifacts/install-backup-*`). Install overwrites and then hash-verifies. Keep the EFT-running guard. Delete the legacy `TarkovHiZCulling` folder guard and the incompatibility assert (D7).
- Check the switch names against the tarkov-project template (`-SkipBuild` and others). Rename only where the semantics match, and update `docs/development.md:59`.
- Local cleanup, after confirming with the user because these artifacts were not created by this session: ~60 `artifacts/install-backup-*` directories, `artifacts/FuckThisCulling-0.2.0/0.3.0-SPT4.1.zip`, and the stale `artifacts/*` scratch files (91 entries).

**WP-A4: project setup** (STD-7, STD-15, STD-16, STD-12)
- Add `TreatWarningsAsErrors` to `Directory.Build.props` (shared). The `.editorconfig` and `EnforceCodeStyleInBuild` wait for Phase F (D9).
- `tests/analysis/NativeProfile/NativeProfile.csproj` is listed only as `<File>` in the slnx. Add it as a `<Project>`, or document it as a standalone tool.
- Add `.omp/` to `.gitignore` if the tarkov-project template expects it.
- `Build-Assets.ps1` rewrites the `BuildAssets.cs` source text (`Replace('Environment.GetEnvironmentVariable("FTC_ASSET_OUTPUT")',…)` plus `IndexOf('{')` extraction). Use the existing `@@ASSETS@@`/`@@OUT@@` bridge placeholders instead, and update `docs/migration.md:45` if `FTC_ASSET_OUTPUT` goes away.

### Phase B: settings and options (`config.md` alignment, dead options)

Owner: one implementer for `Settings.cs`, `Controls.cs` and `Overlay.cs`, because they share binds.

**WP-B1: single settings owner and layout** (config.md rules 1, 3, 6; OPT-3, OPT-4, ENG-12, ARCH-7)
- Rule 1: all binds live in `Settings.cs`. The binds in `Controls.cs:27–30` and `Overlay.cs:18–19` move there (they are partials of `Plugin`; only the bind sites move).
- Renumber the display categories. Current: `1. Hi-Z culling` … `6. Debug`, `7. Native CullingManager` (`Settings.cs:8–14` ✔). Target: `1. General`, the feature categories, `9. Debug` last. Native CullingManager diagnostics (`MeasureUpdateTimings`, `LogUpdateTimingsEverySecond`, `ValidateStateMirrorEveryFrame`) move to `9. Debug`, advanced. `StateMirrorLoop` stays as a feature (opt-in, see kata `k9r5`).
- Placement after D1–D6:
  - `ChangeDetection` and `QueryCadence` are removed, so they need no category.
  - `OffscreenBehindHides` and `DisableHiddenLodGroups` are shipped defaults (both `true`). They stay in Performance, and "experiment"/"experimental" is dropped from their descriptions and from the docs (ARCH-6, AGT-2). `OffscreenBehindHidesPerFrame` and `OffscreenBehindMinDistanceMetres` are tuning knobs and become advanced.
  - `KeepAllResearchGeometryVisible` goes to `9. Debug`, advanced, with no hotkey (D6).
  - The persisted section `Experiments` keeps its name even though nothing in it is experimental any more; never rename sections.
- Order uses descending steps of 10 within each category. Current values like 25/24/23/22/21/20/19/18 and 85/84/83/82/80/80/79/78 break that, and two entries both use 80.
- Rule 5 wording: every description ends with "Restart required.", "Applies on next raid.", or the repo's "Applies when Hi-Z starts" / "Applies live", and the wording must match the actual reader. Verify the lifetime rows that disagree (OPT-11: e.g. `MaxDynamicAuditMilliseconds` is read live, `ColdRecovery.cs:193`). Check the `DisableHiddenLodGroups` description constants "0.75 s" and "128 per frame" against `DisabledLods.cs:44–50`; they match per ARCH.
- `Plugin.cs:367` hard-codes the category text "1. Hi-Z culling"; update it.

**WP-B2: orphan cleanup** (config.md rule 8; OPT-1, DOC-5, SUP-2, ARCH-8) ✔ no `Config.Remove` exists anywhere.
- Add a one-time removal block in `Settings.cs`. Keys found in git history and docs:
  - `Visibility/StabilizeStationaryVisibilityInD` (removed 0.3.0)
  - `Visibility/StartDFromCurrentPerfectCullingVisibility` (bound in earlier commits, now unbound ✔)
  - `Experiments/ForceHiddenLodGroups` (dev builds, `docs/removed/forced-lod-skip.patch:797`)
  - `Motion anticipation/LeanMarginMaxPercent` and `Motion anticipation/TurnLeadMaxDegrees` (unreleased 0.3.0 dev builds)
  - legacy research keys that earlier legacy imports copied into users' cfgs: `Controls/Mode`, `General/Enabled`, `Eligibility/TreesOnlyInB` and the `Startup/*BudgetMs` keys (`docs/migration.md:25`; get the exact `Startup` key names from the research repo history or an old cfg). The "obsolete general-object tolerance keys" (`architecture.md:283`) go in too if their names can be recovered from the research repo; otherwise leave them out (orphans are harmless)
  - from the decisions: `Experiments/QueryCadence` (D1), `Experiments/ChangeDetection` (D2), `Controls/ShadowExperimentScope` (D3), `Instrumentation/OpticDepthProbe` (D4).
- The legacy import is removed (D7), so the cleanup runs once in `Settings.Bind`. Removing a key that isn't there is a no-op, so no marker is needed.
- Delete the "ignored, not emulated / orphan key" wording from `docs/architecture.md:283`, `docs/migration.md:23` and `README.md:64`, and record the removed keys in the changelog.

**WP-B3: option hygiene** (OPT-6 to OPT-10, LIFE-5)
- Rename the C# fields so they match their keys: `DisabledCheckBudget` → `MaxExternalStatusChecksPerFrame`-style names, `DynamicRefreshBudget`, `DynamicAuditMs` (`Settings.cs:82–84`). Update `RuntimeMetrics.cs:251`, `ColdRecovery.cs:190,193`, `VisibilityEngine.cs:684` and any fixture reflection strings.
- Duplicated defaults: readers use `host.X?.Value ?? <literal>` (`CoverageRegistry.cs:103–107`, `StagedQueries.cs:40–41,52`, `VisibilityEngine.cs:58,684,809`, `QueryExperiments.cs:38,54`, `OffscreenBehind.cs:37,78`, `ColdRecovery.cs:116–117,190,193`). Binds always run in `Awake` before consumers. CPU fixtures may construct hosts without binds, so first check which fixtures rely on the fallbacks. Then either drop the fallbacks or route them through one constants set.
- `OffscreenBehind.cs:37,78` re-clamps the `AcceptableValueRange` bounds. Keep only the hot-path NaN/∞ clamp that rule 4 allows.
- Drawer-only rows `Controls/Status`, `Controls/Actions` and `NativeCullingManager/UpdateTimings` persist empty strings. This is the accepted ConfigurationManager pattern; keep them (`CullingCensus.cs:34` already excludes them).
- `NearIgnoreDepth` description (`Settings.cs:67`) claims "your own weapon" protection; that belongs to `IgnoreActors`. Remove it from the near-ignore text (ENG-11; both features stay).

### Phase C: code cleanup (parallel by file group)

**WP-C1: engine core** (`VisibilityEngine.cs`, `QueryExperiments.cs`, `StagedQueries.cs`, `RangedChangeScan.cs`, `TinyHole*.cs`, `VisibleReason.cs`, `OffscreenBehind.cs`, `assets/Visibility.compute`)
- D1, remove N2–N4 and the option:
  - Delete the staged and ranged parts of `StagedQueries.cs` (snapshot slots, slicing, `SnapshotRange`, `RequireAllRangeScans`/`RangeNeedsScan`/`RangeScanned`, slot submit `:19–141`). Keep the hide budgets and `SnapshotCoverage`; rename the file if what remains isn't "staged".
  - Delete `RangedChangeScan.cs` and the matching `UnitTests.csproj:16` link.
  - Delete the cadence and phase-coverage members (`QueryExperiments.cs:15–19,24–26,32,84–122,145–162`, `ConfirmationQueue.cs:51,60,73`) and the `VisibilityEngine.cs:684,938,991–992,1086–1090,1112–1115` branches.
  - Delete the kernels `CopyDepthSnapshot`, `TestCompactRange` and `MarkChangedWordsRange`.
  - Delete the staged Benchmark/Overlay/census columns and labels (`Benchmark.cs:197–202`, `Overlay.cs:39–40`, `CullingCensus.cs:369`), and check `CompareBenchmark.py`.
  - Fixtures: delete `QueryCadenceCpuFixture`, `StagedRangeCpuFixture`, `StagedSnapshotGpuFixture`/`Status`, `StagedRuntimeGpuFixture` and `tests/perf/StagedDecodePerfCpu.cs`. Cut the cadence cases from `ClassificationActionsCpuFixture.cs:85–89` and `StagedEngineNativeFixture.cs:127–129`. Update the measurement harness (`RunMeasurementCapture.cs:31–33`, `RunMeasurementOverhead.cs:88,233`) and the fixture registry and counts.
- D2, GPU mask only:
  - Remove `ChangeDetectionMode`, `gpuChanges`, the `GpuMaskFallbacks`/`ScanCpuPolicy` policy counters and `CurrentChangeDetection`. `MarkGpuRepair`/`AdvanceGpuRepairs` become unconditional.
  - Keep `VisibilityDeltaCache.Update` as the internal resync (first packet, token gap, dense mask) and keep its counters (`ScanInitialFallback`, `ScanTokenGapFallback`, `ScanDenseFallback`).
  - The diagnostics trace currently forces the full scan (`QueryExperiments.cs:131–135`). Make traces use the shipped GPU path, unless a trace consumer needs per-word scan data. Check `ChurnTrace` and the trace readers first.
  - `GpuChangeScan.cs` stays linked into the unit tests.
- ENG-1: the production asset carries fixture-only kernels: `TestCompactLegacy` plus `EvaluateLegacy` (fixture reference only, `architecture.md:112`), `FixtureDepth`, and `TestBounds` (a reference lane, used only by fixtures). Delete `TestCompactLegacy`/`EvaluateLegacy` and update `ExactRefinementGpuFixture.cs:92`. Keep `TestBounds` and `FixtureDepth` only if moving them to a fixture-local compute file is impractical, and document that. Rebuild the bundle (`Build-Assets.ps1`).
- ENG-5: `TinyHoleHeldVisible` exists twice (`TinyHoleCache.cs:13`, `TinyHoleStability.cs:11`). Keep the engine-level name, which fixtures reflect on (`TinyHoleSparseCpuFixture.cs:48`; `StagedRangeCpuFixture` is deleted by D1).
- ENG-7 and SUPD-7: reason codes have two numbering spaces: CPU `VisibleReason` (19, 23–29) and raw GPU state reasons (34, 37, 39, 40, 48–56; the census prints e.g. `DecalVisibleShareToleranceReason39`, `NearZoneReason40` ✔). Document both in `VisibleReason.cs`, either as GPU-only constants or as a pointer to the compute defines. Fix the compute comment `Visibility.compute:667–670` (mark 42 as retired). Do not change any value.
- ENG-4: `CoverageRegistry.cs:153,291` `Owners(e).ToArray()` runs per retirement. `Owners` returns a shared scratch buffer, so check reentrancy before you reuse it. This is not on a per-frame path; it is optional.

**WP-C2: PC integration** (`PcGeometryGate.cs`, `PcRetainedDetails.cs`, `PcLightEligibility.cs`, `PcLodGroupOwnership.cs`, `PcDynamicGridPassthrough.cs`, `StartupPreparation.cs`, `DisabledLods.cs`)
- Dead members ✔ by grep:
  - `DisableGeometry` and `DisableGeometryKeepingVisibility` wrappers (`PcGeometryGate.cs:589–597`, no callers). Then check whether `DisableGeometryCore` is still reachable.
  - `PauseDrainMs`, `SnapshotMs`, `LightsMs`, `ReconcileMs` (written, never read, `:172,694–695,829–834`).
  - `CaptureLightAutocull` (fixture-only, `:498–516`, plus `PcLightHandoffFixture.cs:134–137`).
  - `SnapshotGeometry` sync wrapper (`:847–849`, no caller found).
  - The `StartupPreparation.cs:493–494` "retained for reflection callers" wrapper: grep the fixtures, then delete it or name its callers.
- Duplication (keep the separate journals and ownership boundaries, as AGENTS requires):
  - PC-4: one shared readiness constant for the four `5d` literals (`PcRetainedDetails.cs:50,647–648`, `PcLightEligibility.cs:36`, `PcGeometryGate.cs:83`). Keep the per-frame budgets 64/512/512 separate.
  - PC-6: `TryRetainedSourceVisible` and `TryLightSourceVisible` are the same function apart from the message. Merge them with a label parameter and keep the exception fail-open behaviour.
  - PC-7: compile one group-counter accessor per `Layout`, invalidated by `TopologyGeneration`. Replace the boxing `FieldInfo.GetValue` calls in `SeedReady`, `CaptureDesiredVisibility` and `PcDynamicGridPassthrough.cs:~150`; the last one runs per native callback.
  - PC-11: three static-cell `LODGroup` traversals share one enumerator. Only the enumeration is shared.
  - PC-5, PC-8, PC-9, PC-10, PC-12 (refresh cursors, light-drain iterator, baseline restore, release triple, status composer) are Effort M. Do them only if the gates stay green. `PcLightChunkedFixture.cs:230–332` pins continuation identity and the member names `Cursor`/`LightSteps`. `PcLodGroupOwnershipFixture.cs:63` pins the status substring `lodGroups owned N, restored N, relinquished N`. `RevealRetained` stays the single choke point.
- SUPB-5: `DisabledLods.cs:194` depends on PC LODGroup capture running before `ResolveDisabledLod`. Document the order (or assert it) next to the `IsPcLodGroup` check.
- CS-3: the six `try{RetainedLog?.Invoke(…)}catch(Exception){}` copies (`PcRetainedDetails.cs:495,510,543,557,650,665`, `PcLightEligibility.cs:230`) become one `SafeLog` helper. Observers must never throw into native workers.
- CS-8: the `Debug.Log`/`Debug.LogWarning` calls at `PcGeometryGate.cs:693` (also LINQ `Count` with a lambda) and `PcDynamicGridPassthrough.cs:131` ✔ move to the plugin `ManualLogSource` through a static logger. Keep the observer's never-throw guard.
- CS-9: `DisabledLods.cs:323` marks a group `setter-exception` ineligible silently. Log once per group. Put the exception type in the release reason at `:419`.

**WP-C3: plugin, lifecycle, logging** (`Plugin.cs`, `CoverageRegistry.cs`, `CoverageLifecycle.cs`, `ColdRecovery.cs`, `OpticCamera.cs`, `ActorMask.cs`, `FtfxActorMask.cs`, `ShadowExperiment.cs`)
- Dead code ✔:
  - `RefreshOwnedCoverage()` has an empty body (`CoverageRegistry.cs:343–348`). Delete it, along with its call at `VisibilityEngine.cs:1089` and its fixture calls (`BoundedCoverageFixture.cs:48,70,80`, `CoverageGeometryFixture.cs:71`).
  - `TopologyMutation()` (`CoverageLifecycle.cs:122`, no callers).
  - The `AddFamily` wrapper (`:208`, no callers).
  - The `ResolveTargets` wrapper (`:182`) is fixture-only; update the fixture or keep it.
  - Inline `RefreshCoverage()` (LIFE-2) if `ownedOnly` is never true.
  - `OpticCallbacks` (`OpticCamera.cs:32,66`) duplicates `Metrics.OpticCameraCalls`. Two fixture references need updating.
- Logging to the skill standard (LIFE-8, CS-7, DIAG-13). ✔ No debug-logging toggle exists today.
  - Add `9. Debug` → `Debug/Logging` (default false, advanced).
  - Default output keeps one init line, errors, misconfiguration warnings, and the one-shot activation summary (`Plugin.cs:289`).
  - Move these behind the toggle, rate-limited: `Plugin.cs:189` (currently gated on the Hi-Z enable toggle), `:234`, `:239`, `:243`, `:251`, `:257`, `:316`, `:432`; `Diagnostic()` (`:371`, used by Benchmark, OpticCamera, VisibilityEngine and ActorMask); and the NativeCullingManager info sink (`:352`).
  - `Report()` on-screen notices stay. Check any fixture or measurement snippet that parses these log lines (`Hi-Z startup`, `Hi-Z activation`).
- Feature isolation (LIFE-9): add the template `TryStart(name, action)` and use it to start the benchmark, shadow experiment (if kept), optic probe, native CullingManager and actor mask. Each feature failure logs once and leaves only that feature off.
- Soft dependency (LIFE-10): add `[BepInDependency("com.rootdarkarchon.fuckthesefx", SoftDependency)]`. The reflection path is already isolated in `FtfxActorMask` and throttled to 120 frames.
- Silent catches (CS-1): `Plugin.cs:70,125,134`, `CoverageLifecycle.cs:265`, `JitAddressResolver.cs:227`, `PcGeometryGate.cs:381`, `OpticCamera.cs:83,114`, `Benchmark.cs:94,129` and the recorder opens. Keep the fallback and add a one-time log (`LogWarning` only for real misconfiguration). Logs from the recorder opens go through the WP-C4 helper.
- Execute D3 (remove ShadowExperiment), D4 (remove OpticDepthProbe) and D7 (remove the legacy import, `BepInIncompatibility` and `PluginInfo.LegacyGuid` uses) here. D8: add the mid-raid enable hitch to the `EnableHiZCulling` description (Phase B owns `Settings.cs`; coordinate).
- Keep `ColdRecovery` (SUPB-3: its population of dynamic objects with unsupported drivers is disjoint from retained/follower details). Give the hard-coded `32` (`ColdRecovery.cs:192,209`) and the `RuntimeMetrics.cs:252` string one named constant (SUPB-2).

**WP-C4: diagnostics** (`Benchmark.cs`, `RuntimeMetrics.cs`, `CullingCensus.cs`, `ChurnTrace.cs`, `JitAddressResolver.cs`, `ShadowRecorders.cs`, `RenderRecorders.cs`, `ThreadCpuRecorders.cs`, `OverlayPanel.cs`, `tests/analysis/*`)
- Data location (DIAG-12): every capture goes to `BepInEx/config/FuckThisCulling/captures/` through one `ModPaths` helper built on `BepInEx.Paths.ConfigPath`, never `host.Directory` (`Benchmark.cs:90`, `ChurnTrace.cs:51`, `CullingCensus.cs:235`, `JitAddressResolver.cs:96`, `ShadowRecorders.cs:54` ✔). This also resolves kata `9c29` (plugin `captures/` grows). Update `docs/architecture.md:269–277`.
- Duplication:
  - One `ProfilerRecorder` open helper replaces three copies (`RenderRecorders.cs:27–29`, `ShadowRecorders.cs:27–28`, `RuntimeMetrics.cs:133–134`) (CS-2).
  - One "R" number formatter replaces the copies in `Benchmark.cs:284`, `RuntimeMetrics.cs:183`, `OverlayPanel.cs:33` and `ChurnTrace.cs:47` (DIAG-10).
  - One config-dump helper with a cached `PropertyInfo` replaces `CullingCensus.cs:35–36` and `RuntimeMetrics.cs:236–237` (CS-4).
  - Optionally, one small CSV writer (DIAG-11). Output must stay byte-identical.
- Benchmark CSV header and row writer are maintained in parallel (`Benchmark.cs:236–257`). Generate both from one ordered column table and keep column names and order (`CompareBenchmark.py:98–163` depends on them) (DIAG-1).
- Allocation: `Benchmark` allocates `Row[72000]` plus three recorders in its field initializers whenever the object exists. Allocate in `Start()` (DIAG-2). `RuntimeMetrics` allocates about 72000 × counters × 8 B per capture (~170 MB estimated). Size it from the run length or chunk it, and document the peak (DIAG-3).
- Legacy counter `CanonicalForcedOrChanged` (one write, `VisibilityEngine.cs:936`, described as "legacy" at `RuntimeMetrics.cs:258`). Remove it after checking `AnalyzeRuntimeMetrics.py` and `RuntimeMetricsEngineFixture.cs` (DIAG-4).
- `Benchmark.Tick(double,bool)` overload (`:324`): confirm with LSP references, then delete (DIAG-7).
- Analyzers: `AuditIncrementalCsv.mjs` filters on `rejectionReason`, which no producer emits, so it silently selects every row. Delete it, or rebuild it on the header with a hard error for missing columns. Python percentiles use linear interpolation and the `.mjs` uses nearest-rank; unify them (DIAG-8, DIAG-9).

### Phase D: documentation, `AGENTS.md`, `workstation.md`

**WP-D1: shrink `AGENTS.md` (135 lines → about 45)** (AGT-1 to AGT-6, DOC-8, DOC-9, DOC-11, STD-6)
Target outline:
1. `# Coding-agent guide`. First line: read `skill://tarkov-modding` (plus `skill://csharp-consistency`) before any work.
2. `## Purpose`: project identity and non-goals (current L3–13 shortened; the long DisableHiddenLodGroups exception becomes a pointer).
3. `## Where things live`: a pointer to `docs/architecture.md` plus about 6 entry points. The full file map moves to architecture.md.
4. `## Build`: repo-only commands (`Build.ps1` switches, `Build-Assets.ps1`, `Run-Fixtures.ps1`) using `TARKOV_*` variables.
5. `## Ownership and restoration invariants`: short invariants only. The long specs (L62 OffscreenBehind, L67 uncertain PC details, L74–78 lights/optic, L90 desired seed, L92 DisabledLods, L93 actor mask) move to architecture.md, which already covers them (sections 11–41, 42, 118–121, 180–211, 213–243). AGENTS keeps one line each.
6. `## Persisted contracts` (new):
   - config sections/keys never renamed, including `Controls/KeepAllResearchGeometryVisible` (debug only, resets on plugin start, D6)
   - `Controls/EnableHiZCulling`, read by FuckTheseFX
   - A=0/D=3
   - GUID (the legacy GUID is gone, D7)
   - the FTFX reflection contract: `Plugin.occlusion` → `XeGTAOIntegration.bindings` → `Binding.Camera/Effect` → `CameraOcclusion.actorMask/Active`, re-resolved at most every 120 frames
   - fixture reflection strings
   - census reason numbers
7. `## Lifecycle and performance`: L98–110, shortened.
8. `## Tests and measurement`: repo-specific rules only: fixture-group semantics, "Editor fixtures are not in-game acceptance", the matched A/D evidence rule, the `isVisible` census caveat. Everything else is covered by the skill.

Delete (covered by skills):
- target versions (SKILL "Target versions")
- the identity single source and Harmony owner rules (SKILL "Conventions")
- no UnityEditor reference and no shipped game assets (SKILL)
- decompiler verification (SKILL "Code generation", tarkov-investigate)
- GPU serialization and "submitted is not PASS" (SKILL "Verification ladder")
- placeholders and no machine paths (SKILL "Environment")
- install and raid permissions (SKILL "Permissions")
- the old resolution chain (L48, a conflict)
- `FTC_UNITY_PROJECT` (L54, a conflict)
- the `## Local workstation` section (L133–135, a conflict)

Fix the stale L26 "experimental opt-in" for DisabledLods (it is default on).

**WP-D2: delete `workstation.md`** (STD-5, AGT-7, AGT-9, DOC-2)
- Every path in it is already an environment variable ✔. Permissions, testing preferences, kata teammate and editor raid are covered by the skill (SKILL "Permissions", "Verification ladder", "Issue tracking"; `editor-raid.md` with its own `10-…90-` snippets).
- The only content no skill covers is cross-repo kata routing ("follow-ups for SPT-Waypoints/FuckTheseFX/FuckThesePhysics go to their own kata projects"). Add it to the skill (see §2), then delete the file and the AGENTS pointer.
- `docs/development.md:332` ("Start the SPT server (workstation notes)") becomes a pointer to `skill://tarkov-modding/editor-raid.md` (ARCH-10).
- `tests/measurement/EnterPlayTrace.cs` and `RaidReadyTrace.cs` duplicate the skill snippets `10-enter-play.cs` and `40-raid-ready.cs`. Keep them only if they carry FTC-specific checks; otherwise use the skill snippets and delete them.

**WP-D3: `docs/architecture.md` (108 KB → about 40 KB)** (ARCH-3 to ARCH-9, ARCH-11, ARCH-12, DOC-7)
- Delete the "Forced LOD skip (removed)" section (176–178); history.md keeps the record.
- Delete the orphan-key paragraph (283) once WP-B2 lands.
- Drop "(experimental)" from Disabled LOD groups (180) and from Off-screen behind hides (201; default on, with the user's preliminary acceptance recorded, D5). Rewrite change detection (148) as GPU word mask only, with a full-scan resync (D2). Delete the staged-cadence section (138) and the N2–N4 options (140) (D1). Document the accepted mid-raid enable hitch in the startup section (D8).
- Move the dated one-pose measurement numbers (Customs counts, census deltas, CullingManager costs) to history.md or a new `docs/experiments.md`, leaving links.
- Optional: move the experiment sections (Off-screen behind, decal visible share, depth-bias cap) to `docs/experiments.md`.
- The ownership-modes paragraph (7) duplicates AGENTS; reduce it to a pointer.
- Stop citing the gitignored `artifacts/native-layout/lod-investigation.md` (182). Copy its evidence into `docs/unityplayer-layout.md`.
- Add the file map that moves out of AGENTS.
- Update the setting lifetime table after WP-B1/B3, and the capture paths after WP-C4.

**WP-D4: other docs**
- `docs/development.md`:
  - the `safe` count in the table at :154 says 50; the runner has 52 (DOC-3)
  - move the dated run records at :253 (0.2.0, "34 safe") and :255 (LOD ownership, "38 safe") to history.md (ARCH-1, ARCH-2)
  - reduce the identity/deployment sections (:96–105) to pointers
  - update the fixture inventory for every fixture changed in Phase C
- `docs/performance-correctness-handoff.md`:
  - fold the resolved gates (Perf 1, 5, 6; Correctness 3–4) into history.md
  - fix Perf 3 "default off": `DisableHiddenLodGroups` is default on (SUPD-1, SUP-4)
  - keep only the open items, each pointing at its kata issue
- `docs/draw-call-investigation.md`: item 4 is implemented as a policy (`MaximumBoundsDiameterPixels` 16, `MaximumVisibleAreaPixels` 8; only validation remains, kata `0q19`). Item 3 is partly implemented (decal visible share). Move the dated A/D block to history (SUPD-10).
- `docs/removed/`: the README tells readers to `git apply` a patch that no longer fits the code. Record the removal (commit and date) in history.md and delete `docs/removed/` (SUPD-2, DOC-7).
- `docs/migration.md`: the legacy chain is removed (D7). Fold the research → 0.2.0 migration notes into history.md and delete the file, its README link and the `docs/development.md` references. Removed-key cleanup moves to the changelog.
- History entries for the decisions: staged cadences and the CPU change-detection policy removed (D1, D2); ShadowExperiment and OpticDepthProbe removed (D3, D4); `OffscreenBehindHides` on by default after the user's preliminary in-game acceptance on 2026-11-02, visual only and not measured (D5); legacy GUID chain removed (D7); mid-raid enable hitch accepted (D8).
- `docs/history.md`: append-only. Add 0.3.0 and 0.4.0 timeline rows (the timeline currently stops at 0.2.0, DOC-10). Do not rewrite old entries. The stale label `VR_EXACT_CAPPED` (now `VR_EXACT_BUDGET`, 1024-read budget, SUP-5) gets a one-line note, not a rewrite.
- `README.md`:
  - add `## Fika`; the skill requires it (DOC-1). The statement must come from evidence: `docs/performance-correctness-handoff.md:296–314` covers a Fika-host raid and `Plugin.cs:112` handles Fika `CoopGame`. Draft: client-local, works with Fika, meaningless on headless (no camera). Confirm the headless claim before shipping it.
  - drop the `SPT_INSTALL_PATH` text (:98)
  - update the setting tables after Phase B
  - name the changelog location
- NearZone default: some docs and the `2f72cd2` commit text say 7.5 m; the code default is 0 (off) since `6376821` (SUP-3). Grep the docs for `7.5` and fix them.
- Changelog: add `CHANGELOG.md` with a 0.4.0 entry, or use history.md rows; pick one. The entry covers:
  - removed settings and their keys (D1–D4 and the orphans)
  - `OffscreenBehindHides` is now on by default, and existing cfgs keep their saved `false` (D5)
  - legacy GUID import removed (D7)
  - capture location moved
  - logging change
  - packaging change
  - code-style migration (D9)

### Phase E: version bump

- `Directory.Build.props` `<Version>0.4.0</Version>` is the only version source ✔. AssemblyVersion, FileVersion, InformationalVersion and `PluginInfo` derive from it, and no docs/tests/README hard-code `0.3.0` (STD verified).
- Rebuild the bundle if WP-C1 changed `Visibility.compute`; this also refreshes `assets/bundle-receipt.json`.
- Run `Build.ps1` and check that the ZIP name follows WP-A3.

### Phase F: code-style migration (D9, last step of 0.4.0)

This runs after Phases A–E are green, as its own change. The user commits it separately from the functional 0.4.0 work, so the reformat diff can be reviewed as behavior-neutral.

- Copy `skill://csharp-consistency/editorconfig` to the repo root as `.editorconfig`. Set `EnforceCodeStyleInBuild=true` in `Directory.Build.props`; `TreatWarningsAsErrors` is already on from WP-A4. Add `<LangVersion>latest</LangVersion>` and `<Deterministic>true</Deterministic>` to the shared props if they are only per-project today.
- Mechanical pass:
  - `dotnet format FuckThisCulling.slnx` (whitespace and style). The house config sets `csharp_preserve_single_line_statements = false`, which splits multi-statement lines.
  - Then fix by hand what the formatter can't: Allman braces on one-line bodies, file-scoped namespaces (IDE0161), explicit accessibility (IDE0040), `sealed`/`readonly`, and one top-level type per file (e.g. the enums in `Plugin.cs:13`, `QueryExperiments.cs:7–8`).
  - Lines in the 300–1000 char range (`Settings.cs` binds, `RuntimeMetrics.cs:210–273`, `CullingCensus.cs:368–390`) need manual wrapping.
- **Naming rule hazard:** the house rule renames private fields to `_camelCase`, and fixtures reach many private members by reflection string (`debugSetting`, `retainedRefresh`, `lightRefresh`, `Cursor`, `queryInterval`, …). Each rename must update every `tests/fixtures`, `tests/measurement` and `tests/perf` string in the same change; grep the old name across `tests/`. Keep PascalCase internal members unchanged. `FtfxActorMask` reflects into the other mod, not this one, so it is unaffected.
- No-touch areas:
  - `tests/unit` linked sources must stay Unity-free.
  - The fixture snippets are bridge method bodies, not compiled by the slnx, so the build doesn't enforce style on them. Format them for consistency only if it is cheap.
  - `Visibility.compute`/HLSL is out of scope.
- Must not change: persisted config keys, CSV column names, log marker strings parsed by tools, reason numbers.
- Verification: zero-warning build with style enforcement, unit tests, the full `safe` fixture group, and the playmode fixtures once. Every fixture that passed before Phase F must still pass, with the same counts.

---

## 2. Outside this repo (skill files, other repos)

- `skill://tarkov-modding/own-mods.md:74` says FTC has "no direct reference to FuckTheseFX", which is wrong: FTC reads FTFX actor-mask state through reflection (`FtfxActorMask.cs:18,66–67`). The `:51` row says DisabledLods is "(opt-in)"; it is default on (AGT-2, AGT-5).
- Add cross-repo kata routing to the tarkov-modding "Issue tracking" section (AGT-8). This must happen before `workstation.md` is deleted.
- SPT-FuckTheseFX `AGENTS.md` needs the reciprocal persisted-contract entry for the FTC reflection read (not checked in this audit).

## 3. Verification per phase

Use the tarkov-modding verification ladder; GPU work runs strictly serially.
1. `dotnet build FuckThisCulling.slnx -c Release` with zero warnings (warnings-as-errors from WP-A4; style enforcement from Phase F).
2. `tests/unit` console harness (`dotnet run`); it must stay Unity-free. Update the `RangedChangeScan.cs` link removal (D1) first.
3. `./scripts/Run-Fixtures.ps1 -UnityProject $env:TARKOV_UNITY_RECOMP` in paused Edit mode (`safe` group). Fixtures edited in Phase C must pass. Deleted fixtures (D1, D4) are removed from the runner registry, and the new counts go into `docs/development.md`.
4. Phase A only: `./scripts/Build.ps1 -BuildOnly`, then a full package run. Check the ZIP name, the receipt location, the payload contents (no receipt), and install without backups once EFT is confirmed closed.
5. After Phases B/C: start the plugin in an Editor-hosted raid (`editor-raid.md`), or have the user run in-game. Check:
   - the removed keys disappear from a cfg seeded with them (including `QueryCadence`, `ChangeDetection`, `ShadowExperimentScope`, `OpticDepthProbe`)
   - ConfigurationManager shows the categories in order
   - `KeepAllResearchGeometryVisible` is under `9. Debug` and resets to off after a plugin restart
   - a fresh cfg gets `OffscreenBehindHides = true`
   - `LogOutput.log` holds only the init line and the activation summary while debug logging is off
6. Playmode fixtures only if Phase C touched the PC handoff paths (`PcDesiredSeed`, `PcDynamicGrid`, `PcLightChunked`, `PcLightHandoff`), which WP-C2 does. Run them once after Phase C inside an Editor-hosted raid, and once more after Phase F.
7. In-game by the user after the install: behind hides on by default (D5), no pop-in regression from removing the CPU change-detection policy (D2), and the mid-raid enable hitch is the only expected startup cost (D8).

## 4. Kata

49 open issues (read-only listing, 2026-11-02). Relevant to 0.4.0:

| Ref | Action |
|---|---|
| `v143` (measure lean margin / turn lead) | Close as obsolete: the feature was removed from `src/` |
| `9h9x` (remaining motion anticipation) | Narrow the scope to parallax, strafe and optic turn lead |
| `mz72` (`PcDesiredSeedFixture` expects the pre-2026-10-31 `forceRenderingOff` seed hide) | Fix in Phase C ✔: the fixture checks `forceRenderingOff` (`PcDesiredSeedFixture.cs:136–138`), while `CanDisable` renderers now hide with `enabled=false` (`PcGeometryGate.cs:1002–1003`) |
| `qxe5` (which diagnostics stay) | Answered: ShadowExperiment and OpticDepthProbe are removed (D3, D4) |
| `9c29` (`captures/` grows) | Resolved by WP-C4's move to `BepInEx/config/FuckThisCulling/captures/` |
| `ggwh` (AGENTS note on shader LSP limits) | Decide during WP-D1 (the memory note says LSP shader diagnostics do not prove compilation; that belongs in the skill or development.md, not AGENTS) |
| `k9r5` (StateMirrorLoop default) | Not in 0.4.0 scope unless measured; it stays opt-in |
| `kjqr` (blocking handoff) | Close as accepted by design (D8): enabling mid-raid may hitch; the toggle is rarely used |
| `kya5` (staged-query periodic CPU spikes) | Close as obsolete: staged cadences are removed (D1) |
| `1cwk` (motion and scope-sweep harness) | Re-check after D1; drop the cadence arms |
| `5j30`, `yf3w` and the other measurement items | Unchanged. Add a kata note or issue for the missing performance measurement of `OffscreenBehindHides` now that it is on by default (D5) |
| `rgzp` (run the full fixture suite) | Covered by §3 |
| `fmae` (Corpse exclusion uses `GetType().Name=="Corpse"`) | Looks resolved ✔: the exclusion is now a type test, `e.loot is EFT.Interactive.Corpse` (`CoverageRegistry.cs:210`, `CullingCensus.cs:151`). Close it with that evidence |
| `qehv` (retained details never resume after readiness loss, P1), `d3qa` (false topology invalidation, P2) | Bugs, not cleanup. Triage them separately; they are not part of the cleanup scope |

The remaining ~27 are measurement/validation items (`rx8v`, `xpxy`, `krc0`, `0q19`, `9qd1`, `yf3w`, `se5s`, …) and stay open; 0.4.0 does not resolve them.

## 5. Checked and fine (don't redo)

- Every bind has a live reader. No unread option exists apart from the drawer rows.
- `ColdRecovery` is not the removed unseeded cold start; its population is disjoint from retained/follower details (keep).
- The applied-flags fallback still fires (desired seed not requested, camera mismatch, undecoded group, readiness loss; `PcGeometryGate.cs:90,99,764–767,812–814`) (keep).
- `PcLodGroupOwnership` is still needed: a disabled LODGroup draws every level. Its only acceptance is a fixture.
- `NativeCullingManager.StateMirrorLoop` is an opt-in production path, not measurement-only. It covers a different domain from `PcLightEligibility`.
- Near-occluder ignore, actor-mask hidden-only hold and near zone are independent mechanisms; none supersedes another.
- `TinyHoleCache`, `HeldGlimpse` and decal visible share use distinct reason bits; no double counting.
- No LINQ, closures or reflection on per-frame paths. The FTFX reflection is cached and throttled to 120 frames.
- Harmony owners use the form `PluginInfo.Guid + ".<area>"` and are unpatched per owner. Missing private targets throw `MissingMethodException`.
- Hotkeys: none bound. The overlay is read-only with no buttons.
- The README's numeric defaults match `Settings.cs`. The fixture registry has 52 safe + 5 asset + 4 playmode + 13 status readers = 74 files.
- `research/` is gitignored ✔ and not part of the repo (DOC-6 was a false positive). It is a local research clone, and `TARKOV_MOD_SOURCES` would be the skill location for it.
- Unit tests stay a console harness; the skill allows that for existing repos.

## 6. Known gaps in this audit

- "Unused" claims rest on grep, not LSP references. Run LSP references before each deletion.
- Not fully read: `VisibilityEngine.cs` private fields (written-never-read sweep), `DisabledLods.cs` journal body, `ShadowLods.cs`, `JitAddressResolver.cs`, the `CullingCensus`/`ChurnTrace` field review, and the RuntimeMetrics/AuditPopulation headers diffed against the Python analyzers.
- The exact legacy research key names (`Startup/*BudgetMs`, the general-object tolerance keys) are not in this repo. They are only needed for an optional addition to the orphan cleanup.
