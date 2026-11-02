# Coding-agent guide

## Purpose and supported environment

- FuckThisCulling is an experimental, fan-made SPT mod, not an official product.
- It replaces Perfect Culling map-geometry visibility with runtime GPU Hi-Z tests.
- It does not replace player/bot culling, native light distance/frustum/fade/switch policy, Unity LOD selection or gameplay physics; PC-baked light eligibility follows completed desired decode in D. Exception: `[Experiments] DisableHiddenLodGroups` (default on) disables a LODGroup only while every member renderer is fully hidden (by Hi-Z or held hidden by the PC gate's follower/retained state), so Unity skips its LOD work; it never selects a level.
- Target: Windows x64, SPT 4.1, EFT Unity 2022.3.43f1, BepInEx 5, D3D11.
- Compute shaders, async GPU readback and a perspective deferred FPS camera are required.
- Read `docs/architecture.md` before runtime edits.
- `src/` is current behavior authority; `docs/history.md` is explicitly historical.
- Favor small measured changes and perceptual stability over theoretical perfection.
- Do not add CPU mesh extraction, BVHs/octrees, baking or new rendering ownership without evidence and justification.

## Where things live

- `src/FuckThisCulling/Plugin.cs`: raid startup, activation, A/D ownership and teardown.
- `StartupPreparation.cs`, `StartupVisibility.cs`: discovery, handoff journals and seed ownership.
- `PcGeometryGate.cs`, `PcDynamicGridPassthrough.cs`: PC snapshots, static writer suppression and dynamic-grid preservation.
- `VisibilityEngine.cs`, `StagedQueries.cs`, `QueryExperiments.cs`: camera/GPU producer and async consumer.
- `OpticCamera.cs`: EFT optic recognition, separate depth pyramid and combined FPS/optic query ownership.
- `VisibilityDeltaCache.cs`, `GpuChangeScan.cs`, `RangedChangeScan.cs`: compact changes, masks and repairs.
- `ConfirmationQueue.cs`, `JitterConfirmation.cs`, stability partials: proof scheduling and temporal policy.
- `CoverageRegistry.cs`, `CoverageLifecycle.cs`, `ColdRecovery.cs`: membership, mutation and bounded recovery.
- `ShadowLods.cs`: linked PC/sibling shadow state; `ShadowExperiment.cs`: manual A-only probe.
- `DisabledLods.cs`: experimental opt-in disabling of fully hidden LODGroups, with journaled release/audit.
- `NativeCullingManager.cs`: optional live interception/measurement of EFT's native `CullingManager.Update` with a validated state-mirror loop and native counter restoration.
- `RuntimeMetrics.cs`, `Benchmark.cs`, overlay/census/trace partials: diagnostics and provenance.
- `assets/Visibility.compute`: authoritative HLSL; `assets/ActorMask.shader`: actor stencil-mask graphics shader; `assets/fuckthisculling`: packaged bundle of both.
- `native/GpuTiming.cpp`: x64 D3D11 timing; `unity/Editor/BuildAssets.cs`: asset builder only.
- `scripts/`: portable build/package/bridge/fixture commands.
- `tests/fixtures/`: regressions; `tests/perf/`: synthetic component probes; `tests/unit/`: standalone console tests over Unity-free linked sources (`TinyHoleCache.cs`, `VisibleReason.cs`, delta cache, `StepCostHistogram.cs`); keep those files free of UnityEngine.
- `tests/measurement/`: explicit owned Editor measurement lifecycle, not automatic deployment.
- `tests/analysis/`, `tests/tools/`: capture analysis and synthetic overlay preview.
- `artifacts/` is gitignored output, not a source dependency or public evidence promise.

## Identity, configuration and builds

- Root `Directory.Build.props` is the single canonical identity/version source.
- `Directory.Build.targets` generates intermediate `PluginInfo.g.cs`; never edit/hardcode its values elsewhere.
- Harmony owners derive from `PluginInfo.Guid`; never unpatch another mod's owner.
- Keep assembly/native import/bundle asset identities and fixture reflection strings synchronized.
- Persisted configuration section/key names remain stable, including `KeepAllResearchGeometryVisible`.
- Display-category renaming is not permission to rename persisted keys.
- Mark settings captured at start versus live, and update descriptions/tests/docs when semantics change.
- Imported legacy settings override fresh tuned defaults; do not silently discard user's values.
- A=0 and D=3 are persisted metric values; never renumber them or reintroduce obsolete B/C shims.
- Configure references via explicit `SptInstallPath`, gitignored local props, then `SPT_INSTALL_PATH`.
- Managed build: `dotnet build FuckThisCulling.slnx -c Release`.
- Package/native build: `./scripts/Build.ps1`; `-BuildOnly` skips packaging/install.
- `-ReuseNative` and `-UseExistingBuild` require matching receipts; never bypass integrity checks.
- Native builds need installed MSVC x64 tools discovered through `vswhere`.
- Asset build: `./scripts/Build-Assets.ps1 -UnityProject <Unity-project>`.
- Unity project resolves from parameter or `FTC_UNITY_PROJECT`; use Unity 2022.3.43f1 and the TarkovRebuild bridge.
- No runtime UnityEditor reference; no game assemblies/assets shipped in the package.

## Ownership and restoration invariants

- Preserve easy A/D switching and exact native restoration on every exit/failure/cancellation path.
- Only write flags the plugin owns; respect externally disabled/force-off/inactive renderers.
- Normal hiding uses `ShadowsOnly` or `forceRenderingOff`, not mass `enabled`/GameObject toggles. Exception: PC detail renderers (`PcGeometryGate.CanDisable`), suppressed sibling shadow proxies and PC shadow LODs hide with `enabled=false`, PC's own writer, which removes them from Unity's culling scene; renderers with other known `enabled` writers (PC window lists, `CullingObject`/`DisablerCullingObject` lists, GPU Instancer prefabs) keep `forceRenderingOff`.
- Exception, experiment only (`[Experiments] OffscreenBehindHides`, default off, `OffscreenBehind.cs`): static renderers behind the camera (outside the horizontal view + 30° yaw cone, GPU reasons 48–56) may be hidden through the ordinary `Hide` path WITHOUT occlusion proof, from a slow bounded priority queue; never for owned, dynamic, loot/interactive/window or startup-retained/PC-hidden-follower renderers, never during hold-new-occlusion/frozen/debug/optic-live, never as held-glimpse proof (`Entry.behindHide`); a PC uncertain follower that leaves a detail drawn is released via `PcGeometryGate.TryReleaseDrawnFollower` immediately before the engine `Hide` (one owner) and handed back with `PcFollowAfterRestore` on every reveal/restore; they reveal immediately on margin/visible/uncertain/near-zone, on every restore path and when the setting is turned off.
- Gate handoff is a separate captured ownership boundary; do not confuse it with ordinary hide rules.
- Capture original state before setter callbacks can mutate lists or native continuations.
- Relinquish a property another owner changed instead of overwriting it during restore.
- Keep new hides budgeted and generation/version/geometry validated immediately before application.
- Visible/lifecycle safety reveals are immediate; do not defer them for a nicer p99. Hi-Z-uncertain/outside classification of an unowned PC-gate detail (`PcGeometryGate.CanDisable`, bake-backed, not `PreserveShadows`) hands it to PC live desired visibility instead of an unconditional reveal: hidden (`enabled=false`) only while completed matching desired decode is ready/current and any bake group's completed desired decode hides it (same AND-visibility rule as retained details); every other uncertain/outside case (readiness lost, undecoded group, no bake membership, lifecycle-mutated or non-PC renderers) reveals/stays drawn as before. Hi-Z visible still reveals immediately regardless of desired state; occluded takes the ordinary confirmed-hide path (an existing follower hide is adopted without reveal). A held renderer whose visible area stays within the configured held-glimpse tolerance is classified occluded (reason 37), not a deferred reveal; anything beyond the tolerance still reveals immediately.
- Keep age expiry; old/moving samples may reveal but cannot create new hides or advance new proof.
- Keep pending-hide cancellation, incarnation reuse protection and sparse busy/ready/retained invalidations.
- Preserve native TAA/DLSS/FSR jitter-cycle coverage and complete-snapshot confirmation.
- PreserveShadows and the unpadded small-caster threshold are explicit visual policies, not free optimizations.
- Shadow proxies inherit conservatively from all linked details; shared/visible/unlinked owners keep them drawn.
- Reparent/retire/refresh shadow dependencies and restore original proxy force state.
- Native light handoff captures originals and drains existing workers without releasing PC-baked eligibility; exact baked light types retain applied `IsAutocullVisible` until the 512-membership-step/frame follower applies conservative OR across bake groups from completed desired decode.
- Preserve retained-detail decode generation semantics and normal native light workers; call native setters only on changes, relinquish external ownership, fail open to eligible and stop/log on readiness failure/timeout, camera loss, topology change or exception, and restore exact owned originals before PC writers resume.
- EFT's recognized optic camera shares one combined FPS+optic Hi-Z packet: hide only if neither view reports visible/uncertain and at least one reports occluded; optic margin-ring boxes hold their existing state near the scope-in position and fall back to reveal after moving beyond MotionDistance; ring results never reveal boxes outside the FPS frustum.
- On optic activation hold existing hidden state and allow only optic-merged packets to create new hides; never restore on optic transitions. Other overlapping Game cameras retain conditional full restore.
- Unsupported backends/layouts, invalid readback and partial ownership failures must fail open.
- Dispose callbacks/buffers/readbacks/native timing without late writes across ownership generations.

## Perfect Culling and EFT integration changes

- Verify actual installed `Assembly-CSharp.dll` types, signatures, fields, source/IL and callers with decompiler tools.
- Do not guess obfuscated members or assume historical documentation matches installed EFT/PC.
- Resolve every target before engagement; unsupported layouts must refuse ownership cleanly.
- Preserve `Priority.First` static-writer prefixes and caller interception for inlined leaf writers.
- Keep PC cameras/samplers, observation points, adaptive decode and dynamic jobs alive for bots/players.
- Never freeze the dynamic grid with a global worker-disable shortcut.
- Decode observers are data-only; failures must not skip/throw into native decode workers.
- Desired startup visibility needs completed matching decode and logged safe fallback; seed hidden = applied-hidden OR desired-hidden (all desired sources combine with AND: any occluded bake group, switcher or cell hides), never revealing at handoff what PC currently hides. Only after final late seed reconciliation, retain unclaimed bake-backed desired-seed details under paced live bake-group desired visibility until Hi-Z claims them; switcher/cell terms are frozen in D, so veto-only details reveal and refreshes ignore those terms. Applied-flags fallback keeps legacy unclaimed reveal. Restore exact owned baselines, release before lifecycle mutation and fail open on lost desired readiness (transient mid-pass decode misses retry within the grace period); readiness fail-open is a suspension that re-arms the still-unclaimed, owned, unchanged set once per completed matching decode (camera loss, topology change and refresh errors stop it permanently). Uncertain-detail followers share the retained machinery (same ownership/baseline/relinquish rules, bounded state, 512 steps/frame) and release immediately, not after the grace, when readiness is lost.
- PC static cells write `LODGroup.enabled`, and a disabled LODGroup draws every level. During D, enable only captured originally-disabled cell groups and restore exactly on exit; relinquish groups another owner changed.
- Disabled hidden LODGroups (`DisabledLods.cs`): a disabled group draws members without LOD filtering, so re-enable the group before any member reveal (colour or shadow) on every exit path; disable only while every member is fully non-drawing (`ShadowsOnly` members do not qualify); journal before the setter; relinquish groups another owner re-enabled instead of writing; never touch groups PC static cells own (`PcGeometryGate.IsPcLodGroup`). A member counts hidden when engine-owned-hidden OR held hidden by the PC gate's own write (retained/follower state or gate-suppressed proxy, `PcGeometryGate.HidesDetail`); every gate write that makes such a member drawable or stops holding it (`RevealRetained` choke point, direct reveal/restore writes, gate `Restore`) MUST first invoke the engine hooks `DetailDrawable`/`AllDetailsDrawable` so the group is re-enabled before the write, and a gate hide notifies `DetailHidden` afterwards; new gate writes to detail `enabled`/`forceRenderingOff` need the same hook. Do not count inactive GameObjects or renderers disabled by other writers: their owners can re-enable them with no hook, so a disabled group would draw every level until the audit. Group resolution is deferred until the shadow topology is final (catch-up pass), never done while shadow states are still being built.
- Actor mask (`ActorMask.cs`, `FtfxActorMask.cs`): soft interop with FuckTheseFX reads its private `Plugin.occlusion` → `XeGTAOIntegration.bindings` → `Binding.Camera/Effect` → `CameraOcclusion.actorMask/Active` once through reflection (re-resolved at most every 120 frames, fail open on any mismatch) and per frame only through cached delegates; never write, resize or release its texture, and keep the FTFX member names in sync with its repo. Own and shared masks bind `IgnoreActors`/`ActorMask`/`ActorChain` to every kernel that can read them, and the optic dispatches always bind it disabled. Hidden-only hold: actor pixels read far for everyone (no new hides proven through actors) except lanes held hidden (`HeldMask` bit 1 of the two-bit lane layout = `Entry.owned` incl. behind hides, or `Entry.lodGateHidden` for PC-gate-held details; desired-only excluded), for which they read near in every test that can reveal (the pyramid and retained snapshot carry an actor flag in the float sign bit, `ActorChain`); keep `SyncHeldBit` on every `owned`/`desired`/`behindHide`/`lodGateHidden` transition (the gate hooks in `DisabledLods.cs` own `lodGateHidden`, independent of the setting; the bit must clear at `DetailDrawable`, before the gate's reveal write) and `ActorChain` 0 for the optic and unmasked builds.
- Do not start everything hidden: depth needs currently rendered occluders.
- Restore jobs/groups/renderers/globals/lights on A, scene/world end, disable/destroy and failed handoff.
- Never broaden PC suppression to dynamic bot/light paths to remove an inconvenient cost.

## Lifecycle and main-thread performance

- Players/bots and held/worn gear never enter Hi-Z coverage; prune entire player subtrees early.
- Restore before physics, pickup/pool return, window damage, door mutation or destruction/reparenting.
- Hook known loot/interactive/window families; preserve pre-mutation and post-mutation ordering.
- Changed metadata invalidates proof and packet membership; rediscovery must honor fixed capacity.
- Unsupported drivers and overflow objects stay visible; cold recovery delays eligibility, not safety.
- Preserve nominal paced sweep/pause, shared budgets, fairness and no catch-up bursts after hitches.
- Keep main-thread overhead low: prefer sparse invalidations and affected-owner refreshes.
- Avoid repeated full-registry scans, per-query hierarchy/bounds refreshes and avoidable allocation/copying.
- Never call Unity native APIs from worker threads as a shortcut.
- No ordinary-query depth/image/TSV readback or steady-state synchronous GPU wait.
- Keep original source age/pose on later staged cohorts; never relabel it with submission time.

## Tests, measurement and deployment

- Maintain focused ownership, lifecycle, CPU-mask, shader and restoration regressions with changes.
- Default suite: `./scripts/Run-Fixtures.ps1 -UnityProject <Unity-project>` in already-paused Edit mode.
- Select exact names with `-Filter`; opt into asset fixtures only with permission to mutate isolated Editor assets.
- Run Play fixtures separately with `-Include playmode -IncludePlayModeFixtures` in already-paused Play.
- Full state/group/marker inventory is in `docs/development.md`; snippets are bridge method bodies, not dotnet tests.
- **GPU tests must be strictly serialized**, including status/fence/cleanup before the next GPU submission.
- Submitted/pending is not PASS; a baseline=current comparison is not independent equivalence evidence.
- Use `Invoke-Bridge.ps1 -Snippet <file>` placeholders; never restore machine-specific default paths.
- Editor fixtures are not in-game visual, bot, shadow, optic, countdown or performance acceptance.
- Measure version/hash/config/workload/AA/camera/warmup/diagnostic state and retain provenance.
- No performance claims without measurements; only matched A/D whole-frame/presentation evidence establishes a replacement win.
- `isVisible` censuses are renderer-state comparisons, not saved draws or FPS; GPU timestamps are plugin ranges.
- Do not sum overlapping CPU/GPU timings or subtract observer overhead as an exact counterfactual.
- Missing measurements are unavailable, not zero; keep historical figures version/workload-qualified.
- Never install over the live game or start/stop a user's raid without explicit authorization.
- Authorized `Build.ps1 -Install` requires EFT closed and the legacy plugin folder removed first.
- Keep source/history read-only where requested; never rewrite old evidence to match a new hypothesis.
- Update relevant docs with permanent changes, remove temporary scaffolding and report only exercised checks.

## Local workstation

- Read `workstation.md` at the repo root first if it exists: gitignored, machine-specific paths, permissions and testing preferences. Never commit it or copy its paths into tracked files or scripts.
