# Coding-agent guide

Read `skill://tarkov-modding` and `skill://csharp-consistency` before work. This file keeps only FuckThisCulling-specific rules and persisted contracts.

## Purpose

- Experimental, fan-made SPT mod, not an official product. It replaces Perfect Culling map-geometry visibility with runtime GPU Hi-Z tests.
- Non-goals: player/bot culling, native light distance/frustum/fade/switch policy, Unity LOD selection, gameplay physics.
- Exceptions to those non-goals (`DisabledLods`, PC-baked light eligibility, off-screen hides) are specified in `docs/architecture.md`.
- `src/` is the current behavior authority. `docs/history.md` is historical and append-only.
- Favor small measured changes and perceptual stability over theoretical perfection.
- Do not add CPU mesh extraction, BVHs/octrees, baking or new rendering ownership without evidence.

## Where things live

- `docs/architecture.md`: file map and runtime design. Read before runtime edits.
- `README.md`: end-user page (install, `1. General` settings, compatibility, Fika). `docs/configuration.md`: advanced settings reference and Smoothie code-reading notes. Keep technical detail out of the README.
- `src/FuckThisCulling/Raid/HiZController.cs`: preparation driver, activation, A/D ownership, reset and return to vanilla. `src/FuckThisCulling/Plugin.cs`: BepInEx entry point and feature wiring.
- `src/FuckThisCulling/Engine/VisibilityEngine.cs`: engine root (camera callback routing, freeze, `Fail`, `Dispose` order, external API forwarders). It is a non-partial sealed class. Its separate classes, built by its constructor and reaching it only through `RootSeams` delegates: `Engine/RetainedConsumeEntry.cs` (gameplay-camera retained-result consume, other-camera restore, churn trace) and `Engine/PreparedHandoff.cs` (staged preparation and handoff steps). `Engine/EngineCore.cs`: composition root of the engine components. Renderer membership: `Engine/Registry/RendererRegistry.cs` (with `QueryBoxes.cs`, `CoverageClassifier.cs`). Hide/restore ownership: `Engine/Suppression/SuppressionLedger.cs` and `RendererSuppression.cs`.
- `src/FuckThisCulling/PerfectCulling/PcGeometryGate.cs`: Perfect Culling gate boundary (membership, captured `Snapshot`, topology journal). Its parts in the same folder: `PcTopologyCollector.cs` (discovery), `PcDesiredSeed.cs` (desired seed), `PcSnapshotCapture.cs`, `PcHandoff.cs` (reconcile), `PcRestore.cs` (exact restore order), `PcNativeDrain.cs`. `PcWriterSuppression.cs` and `PcDecodeObserver.cs` (same folder): static writer suppression and decode observation.
- `src/FuckThisCulling/Settings/PluginSettings.cs`: every config bind.
- `assets/Visibility.compute`: authoritative HLSL. `native/GpuTiming.cpp`: D3D11 timing.
- `scripts/`: build, asset, bridge and fixture commands. `tests/`: fixtures, unit, perf, measurement, analysis, tools.

## Build

- Managed: `dotnet build FuckThisCulling.slnx -c Release`. Game references come from `TARKOV_SPT_INSTALL` or `-p:SptInstallPath=`.
- Package/install: `./scripts/Build.ps1`. Switches: `-SptInstallPath`, `-BuildAssets`, `-BuildOnly`, `-Install`, `-SkipBuild`, `-ReuseNative`.
- `-SkipBuild` and `-ReuseNative` require matching receipts. Never bypass integrity checks.
- Native builds need installed MSVC x64 tools (found via `vswhere`).
- Assets: `./scripts/Build-Assets.ps1 -UnityProject <Unity-project>`. Without the parameter, the project resolves from `TARKOV_UNITY_RECOMP`. Use Unity 2022.3.43f1 and the TarkovRebuild bridge.
- Fixtures: `./scripts/Run-Fixtures.ps1`. See Tests below.

## Code style

This overrides the `csharp-consistency` house rule on XML docs for this repo.

- New types and new non-private members get `///` XML doc comments: `<summary>`, plus `<param>`/`<returns>` where they add information. Document invariants and ownership, not narration.
- Group related members in larger files with `#region Name` / `#endregion`, not `// ---` separator comments.
- Inline `//` comments inside method bodies stay for "why" notes.
- Existing code is not retrofitted as a side effect. Code moved verbatim keeps its comments. Converting old comments is a separate, explicitly requested pass.

## Ownership and restoration invariants

Full specs live in the `docs/architecture.md` sections named in parentheses.

- Restore exact native state on every exit, failure and cancellation path. A/D switching stays easy. (Exit, cancellation, and failure-open)
- Write only flags this plugin owns. Respect externally disabled, force-off or inactive renderers.
- Normal hiding uses `ShadowsOnly` or `forceRenderingOff`, not mass `enabled`/GameObject toggles. PC detail renderers, suppressed shadow proxies and PC shadow LODs hide with `enabled=false` (PC's own writer). (Native renderer state ownership)
- Off-screen behind hides (default on) are the one proof-free exception. They never apply to owned, dynamic, loot/interactive/window or startup-retained renderers. (Off-screen behind hides)
- Gate handoff is a separate captured ownership boundary. Capture originals before setter callbacks can mutate lists. Relinquish properties another owner changed instead of overwriting. (Native lights)
- New hides are budgeted and validated against generation/version/geometry immediately before application. Visible and lifecycle reveals are immediate. (Dynamic lifecycle and recovery)
- Desired-visibility seed: all sources combine with AND. Seed hidden = applied-hidden OR desired-hidden. (Desired-visibility seed)
- Disabled LOD groups: re-enable the group before any member reveal. Disable only when every member is non-drawing. Never touch groups PC static cells own. (Disabled LOD groups)
- Actor mask: soft interop with FuckTheseFX, read through reflection only. Never write, resize or release its texture. (Secondary cameras)
- Shadow proxies inherit conservatively from all linked details. (Shadow policy and proxies)
- Unsupported backends, layouts, invalid readback and partial ownership failures fail open. Dispose callbacks, buffers, readbacks and native timing without late writes across generations.

## Persisted contracts

Never rename, renumber or move these. Preserve them exactly.

- Config section/key names are stable. Display categories may change. `Controls/KeepAllResearchGeometryVisible` is debug-only and resets to false on every plugin start.
- `Controls/EnableHiZCulling` is read by FuckTheseFX.
- `TestMode` A=0 and D=3 are persisted metric values. Do not reintroduce B/C shims.
- Plugin GUID comes from `PluginGuid` in root `Directory.Build.props`. Harmony owners derive from it. Never unpatch another mod's owner.
- FTFX reflection chain: `Plugin.occlusion` -> `XeGTAOIntegration.bindings` -> `Binding.Camera`/`Effect` -> `CameraOcclusion.actorMask`/`Active`. Re-resolved at most every 120 frames, fail open on mismatch.
- Smoothie read-only interop (`Interop/SmoothieCullingFixes.cs`): GUID `com.tominocz.smoothie`, section `3. Other fixes`, keys `Hide objects covered by nearer ones (experimental)`, `Skip LOD work for objects you cannot see`, `Skip LOD work for objects too far to draw` (Smoothie commit `748cf2d`). Read only for the F12 note; never write. A missing key shows no state.
- COTI camera recognition (`Interop/CotiThermalViews.cs`): camera names `CotiThermalCamera` (must be parented to the gameplay camera) and `CotiOpticThermalCamera` (only while the optic Hi-Z view is served) skip the other-camera restore (COTI 3.6.0 commit `d8b00c4`). A rename falls back to the full restore.
- `General/Notes` is a drawer-only entry ("Read me first"); end users see only the non-advanced `1. General` entries listed in `docs/architecture.md` "Config menu and secondary-mod interop". New settings default to advanced.
- Assembly, native import and bundle asset identities, and fixture reflection strings name production members. Update them together.
- Census reason numbers in `src/FuckThisCulling/Engine/VisibleReason.cs` and raw GPU reason codes are written to CSV/census output. Never renumber them.
- Setting start-vs-live lifetimes: see `docs/architecture.md` "Setting lifetimes". Users' saved values are never rewritten; removed settings are dropped once via `RemovedSettings` in `src/FuckThisCulling/Settings/PluginSettings.cs`.

## Lifecycle and main-thread performance

- Players, bots and held/worn gear never enter Hi-Z coverage.
- Restore before physics, pickup/pool return, window damage, door mutation or destruction/reparenting.
- Changed metadata invalidates proof and packet membership. Rediscovery honors fixed capacity.
- Unsupported drivers and overflow objects stay visible.
- Preserve paced sweep/pause and shared budgets. No catch-up bursts after hitches.
- Prefer sparse invalidations and affected-owner refreshes. Avoid full-registry scans, per-query hierarchy refreshes and avoidable allocation.
- No ordinary-query depth/image/TSV readback. No steady-state synchronous GPU wait. Never call Unity native APIs from worker threads.
- Never broaden PC suppression to dynamic bot/light paths.

## Tests and measurement

- Default suite: `./scripts/Run-Fixtures.ps1 -UnityProject <Unity-project>` in already-paused Edit mode (`safe` group).
- Select exact names with `-Filter`. Do not run `asset` fixtures by default; cover those paths in a raid.
- Play fixtures run separately: `-Include playmode -IncludePlayModeFixtures`, only in an already-paused Editor-hosted raid.
- Full inventory: `docs/development.md`. Snippets are bridge method bodies, not dotnet tests.
- Editor fixtures are not in-game visual, bot, shadow, optic, countdown or performance acceptance.
- A baseline=current comparison is not independent equivalence evidence.
- Measure version, hash, config, workload, AA, camera, warmup and diagnostic state, and retain provenance.
- Only matched A/D whole-frame/presentation evidence establishes a replacement win.
- `isVisible` censuses are renderer-state comparisons, not saved draws or FPS. GPU timestamps are plugin ranges. Do not sum overlapping CPU/GPU timings.
- Missing measurements are unavailable, not zero. Keep historical figures version/workload-qualified.
- Update docs with permanent changes. Remove temporary scaffolding. Report only exercised checks.
