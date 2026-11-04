# Research history — historical evidence, not current behavior

This consolidates the research that led to FuckThisCulling 0.2.0. **Use [architecture](architecture.md) for current code.** Old defaults, mode menus, hotkeys, paths and startup budgets below are historical; they are not instructions for today's build.

## Why runtime GPU Hi-Z?

Perfect Culling's baked cell visibility is cheap to look up but can be coarse and omit renderer families. The research wanted current-view occlusion without another map bake, manual renderer grouping or a map-specific database. World-space renderer bounds and already-rendered depth allow a flat GPU test over supported geometry.

CPU mesh extraction, BVHs/octrees, extra baking and custom/indirect rendering were **rejected as unjustified design expansions**, not implemented and then benchmarked out. The earlier raytracing research had already paid for geometry extraction/classification; level meshes often lack readable CPU vertex/index buffers. Bounds are available without that extraction. Existing depth avoids constructing another solid-geometry representation. Stage 1 also showed that useful trees lack static flags and most PC membership, so a static-only/baked registry would miss much of that population.

This does not make Hi-Z free: the depth binding had to be verified, registration was expensive, async latency invalidated proof during motion, and suppression affects shadows/other cameras. The research explicitly required end-to-end frame-time and visual evidence rather than equating fewer visible renderers with faster frames.

## Stage findings

### Stage 1: verify the pipeline and ownership

On Customs in Unity 2022.3.43f1, D3D11 Built-in deferred/reversed-Z, the accepted hook was the start of **BeforeReflections**, before later water/decal work. `BuiltinRenderTextureType.ResolvedDepth` matched the sampled resolved-depth resource; a string `_CameraDepthTexture` binding resolved incorrectly and was rejected. This was a binding finding for that pipeline, not a blanket statement about every Unity backend.

The scene inventory found **248,527 renderers**, **97,838** unique explicit PC references and **21,315** SpeedTree-shader renderers, only **111** in PC, with no Unity static flags. PC can write both enabled and force-off flags; disabling its camera does not restore everything. A tiny compute/readback probe proved transport only—not useful runtime latency or a performance win.

### Stage 2: visibility classification, no suppression

The Customs prototype registered **157,238** candidates. Three yaw views at one position passed bounded correctness checks: no GPU-occluded footprint contradicted a complete CPU scan of its base-depth footprint; qualified front-surface and near-plane/camera-containing guards also passed. Synthetic tests covered both Z conventions and NPOT levels. These are scoped checks, not proof for all future views/content.

The diagnostic path cost about **10.55 s** once for registration and **13.47 MB/query** readback, with expensive CPU image verification. It was unsuitable for per-frame runtime use. That image/TSV/reference path is historical diagnostics, not the ordinary current runtime path.

### Stage 2.5: compact transport and a NO-GO

The Customs compact prototype had **157,233** candidates, a **157,252-byte** result packet and roughly **3.94 MB** of depth hierarchy. It stopped reading depth/colour images in the runtime-style lane. A reason-order fix classified fully outside/behind boxes before near-plane uncertainty. A PC-on/off control restored and verified all **96,348** detail-renderer flag pairs, demonstrating reversible ownership and similar classification, not game performance.

The accepted repeated-query measurements showed GPU Hi-Z medians **0.078–0.126 ms**, query medians **0.029–0.063 ms**, but CPU callback medians **2.656–2.944 ms** and readback latency **2–3 frames**. At a **0.5° turn per query frame**, **0/96** results passed the then-current rotation guard, versus **511/511** stationary. Application-time pose validation and wind/shadow safety were not ready. The report therefore said **NO-GO for tree suppression in that prototype**. Later suppression was a separate implementation with additional guards—not retroactive acceptance of Stage 2.5.

### Stage 3: reversible suppression and integration

The standalone research plugin implemented D ownership, temporal confirmation, incremental motion/age handling, lifecycle coverage and exact restore. Earlier B (PC plus Hi-Z trees) and C (geometry-off control) helped isolate costs; **0.1.28 removed B/C** and kept only A/D.

GPU correctness work included source metadata/token validation, NPOT farthest-depth reduction, valid near/outside ordering, bounded projection handling, verified depth-Y mapping and native jitter-cycle coverage. Compact deltas, tiny-hole memory and staged source snapshots addressed CPU work and temporal feedback without mesh extraction or a spatial hierarchy.

EFT integration discoveries were as important as compute:

- Do not treat static flags or PC group membership as complete renderer coverage.
- Drain PC writers/jobs and capture all affected flags before takeover; a disabled component is not an unculled baseline.
- Separate authored ShadowsOnly casters, PC shadow LODs and standalone sibling shadow proxies from colour geometry.
- Hand native baked-light eligibility back to `CullingManager` without forcing lamp state or taking over light culling.
- Restore before pickup, physics, pool reuse, damage or reparenting; exclude entire player/gear subtrees early.
- Preserve the adaptive PC grid for bots/players while suppressing **static renderer writers only** (0.1.35).
- Seed from completed **desired** PC visibility rather than throttled applied flags (0.1.36); do not start everything hidden, because the first depth query needs rendered occluders.

## What the measurements do and do not show

| Version / workload | Observed result | Interpretation |
| --- | --- | --- |
| **0.1.3**, locked-pose Customs Editor, 157,233-entry registry, 160 warm frames | Consume median **2.36165→0.0579 ms**, p95 **2.54455→0.10205 ms** after packed-cache/guard fixes; native writes fell sharply. | A specific Editor CPU component improvement, not whole-game FPS or current-client acceptance. |
| **0.1.4** policy replay of installed stationary/outdoor traces | Native DLSS cycle was **18**, not assumed 8; replay predicted about **61% fewer policy transitions** with native-cycle coverage. | Offline policy evidence, not a measured new-client speedup. Later matched controls showed raster jitter explains much raw churn, but residual causes are not uniquely separated. |
| **0.1.15→0.1.16**, paired Editor replay, 407,684 entries /256 packets | Cold CPU detector **0.378→0.177 ms**; sparse GPU-mask arm **0.036→0.015 ms**; audit **0.110→0.109 ms**, essentially unchanged. | Output-equivalent bookkeeping/cache-layout improvement; not live frame timing. |
| **0.1.17/0.1.18**, Streets renderer censuses | 0.1.17 suppressed about **98%** of in-frustum registered colour geometry. 0.1.18 adopted **167,459** standalone shadow proxies in **95,664** groups; `isVisible` shadow-only proxy count changed **926→224**. | Different poses/time-of-day, last-camera/shadow-inclusive `isVisible`. Renderer-state comparisons only, **not controlled draw counts or saved GPU time**. |
| **0.1.20**, normal Streets client, same raid, A/D approximate routes, ~51 s/arm after 5 s warmup; overlay on, EveryFrame, GPU masks | Mean frame interval A **9.241 ms**, D **9.144 ms**; p95 A **11.907 ms**, D **12.211 ms**. D core CPU mean **0.338 ms/frame**. | Descriptive, not matched: lower mean and worse p95 do not establish a causal win/regression. Game-frame intervals are not presentation latency. |
| **0.1.21**, Streets D follow-up, different process/approximately repeated motion | Core mean **0.290 ms/frame** vs prior **0.338**; normalized audit **0.055380→0.052146 ms/128 visits**. | D-only, confounded by fewer native writes; observed audit change about **3.23 µs**, not the whole core difference and not an A/D win. |
| **0.1.22**, synthetic 406k-entry decoder | GPU-mask per-call N1 **0.02818 ms**, N3 **0.01274 ms**; whole-cycle N3 **0.03822 ms**. | Smaller per-cohort work can cost more over a complete cycle. No complete-frame smoothing claim. |
| **0.1.24**, Editor 3,680 unsupported native renderers, 120 Hz synthetic schedule | Coverage callback about **16.89 µs** with slow recovery off, **1.30 µs** during sweep and **0.175 µs** during pause. | Paced visible-unsupported recovery component evidence, not live CPU saving or complete-frame time. |
| **0.1.34**, reported live Streets raid with bots | Roughly **55 fps vanilla vs 40 fps Hi-Z**. | A real reported regression observation, not a matched capture. The diagnosed dynamic-grid freeze was fixed in 0.1.35; post-fix FPS/bot-cell behavior is unverified. |

The 0.1.19 CPU audit ranked costs using older live captures and Editor replays. It identified remaining native bounds/audit cost, cold-cache metadata scanning, callback copy and transition work. Subsequent backoff, staged queries and paced recovery are **already implemented**, not outstanding proposals. Its inferred CPU floors/targets are not 0.2.0 results. Corrupted Customs Editor A/D images blocked live visual/net-frame acceptance; those runs only validated instrumentation paths.

**No matched current-version A/D whole-frame or presentation-time win has been established.** Do not sum overlapping CPU/GPU spans, subtract observer work as an exact counterfactual, infer gains from a census, or generalize a synthetic component improvement to the user's raid.

## Compact release timeline

Every row is historical. 0.1.0 and 0.1.6 are only retrospectively described in the source record; no complete dedicated release notes survive there.

| Version | Main change or recorded finding |
| --- | --- |
| 0.1.0 | Initial research generation; later notes investigate reported consume timing, not a reliable performance baseline. |
| 0.1.1 | Fix unrelated-camera stopwatch contamination; split decode/apply and camera attribution; avoid debug-visible repeated restores. |
| 0.1.2 | Frozen inspection retains flags; fresh-proof resume and teardown restoration. Historical hotkeys are no longer current controls. |
| 0.1.3 | Packed unchanged-word cache, stable footprint projection, successive confirmation, ambient-layer exclusion and churn trace. |
| 0.1.4 | Confirmation covers actual native TAA/DLSS/FSR jitter cycle rather than assuming eight phases. |
| 0.1.5 | ConfigurationManager controls/read-only overlay; explicit depth-Y diagnostic/test override. Old diagnostic actions were later removed. |
| 0.1.6 | Retrospective stationary capture found costly repeated hidden-dynamic scans with no geometry invalidations, motivating 0.1.7. |
| 0.1.7 | Event-driven settled loot/doors/windows, bounded fallback audit and hides, dynamic reserve; distance-only small-object experiment. |
| 0.1.8 | Matched stationary visible/hidden and native/fixed-jitter diagnostic capture; not FPS benchmarking. |
| 0.1.9 | Default approximate tiny bounds/tiny visible-hole policy, display-space limits and bounded refinement. |
| 0.1.10 | Stationary visible stabilization and actual SSAA output-pixel semantics; historical threshold meaning changed. |
| 0.1.11 | Sparse version/geometry packet validation and retained classification bookkeeping across stale-pose rejection. |
| 0.1.12 | Incremental movement: stale samples reveal only; PC applied-visibility startup seed; scheduled confirmation and gradual expiry. |
| 0.1.13 | Fast packed scan, raw/action separation and phase-level counters; no new GPU pass. |
| 0.1.14 | CPU diagnostic capture, experimental GPU dirty-word masks and opt-in N2/N3/N4 cadence. |
| 0.1.15 | Candidate/view-scoped disproved tiny-hole memory and sparse geometry/ownership repair union. |
| 0.1.16 | Output-equivalent word metadata/cache-layout/SWAR and ancestry-read reductions; paired CPU replay. |
| 0.1.17 | PC shadow-LOD inheritance, small-caster threshold, static-padding override and culling census. |
| 0.1.18 | Same-parent standalone sibling shadow proxies with fail-open visibility inheritance. |
| 0.1.19 | Read-only history overlay; original CPU runtime audit snapshot. |
| 0.1.20 | Interval CPU attribution/provenance and analysis; first descriptive normal-client Streets A/D pair. |
| 0.1.21 | Guarded cold metadata backoff; follow-up D measurement shows modest normalized audit reduction. |
| 0.1.22 | Actual staged GPU/readback/CPU cohorts from one immutable source snapshot, true age and complete-cycle proof. |
| 0.1.23 | Fallback-audit population study, exclusive reasons, incarnation/lane conservation and sidecars. |
| 0.1.24 | Paced visible unsupported-driver recovery: nominal 10 s sweep/10 s pause under shared budgets. |
| 0.1.25 | Five-second numeric overlay statistics, 30-second graphs and explicit core-excludes-UI boundary. |
| 0.1.26 | Reversible native PC-baked light eligibility handoff; native light policy retained. |
| 0.1.27 | Extend cold lane to shadow-linked unsupported entries; visible dependencies keep shadows drawn. |
| 0.1.28 | Remove B/C modes, hotkeys and old diagnostic actions; one Enable checkbox maps A/D. |
| 0.1.29 | Persist checkbox preference; auto-engage per raid, restore on lifecycle exit, uncheck on failure. |
| 0.1.30 | Fix first-cohort startup reveal and add prepared loading discovery; six display categories. |
| 0.1.31 | Countdown-targeted prepared startup and chunkable handoff with mutation journal and exact rollback. |
| 0.1.32 | Manual vanilla-A shadow upper-bound experiment and shadow recorder instrumentation; results pending. |
| 0.1.33 | Startup phase/timeline instrumentation and then-budgeted loading preparation; later budgets removed. |
| 0.1.34 | Blocking A/B/C startup and mutation absorption, narrower topology invalidation, Fika countdown support. |
| 0.1.35 | Keep PC adaptive/dynamic grid alive for bots/players; suppress only static writers, filter held gear early. |
| 0.1.36 | Seed from certified PC desired visibility, shared-OR membership and guarded applied-flags fallback. |
| **0.2.0** | **Standalone FuckThisCulling migration:** new identity/layout/bundle/native names, generated identity, promoted tuned defaults, first-run legacy config copy, legacy incompatibility, portable scripts/fixtures and consolidated documentation. No new measured performance claim. |
| **0.3.0** | CQB near zone (default off), disabled hidden LOD groups (`DisableHiddenLodGroups`), FPS lean-margin and turn-lead motion anticipation (both later removed, kata `h9wb`), forced-LOD experiment (archived 2026-10-30, removed). |
| **0.4.0** | Cleanup release: removed staged cadences, CPU change detection, shadow experiment, optic depth probe and legacy GUID/config chain; `OffscreenBehindHides` on by default; exact pruned walk, actor-mask hidden-only hold and PC-gate LOD handling. Detail in [0.4.0 cleanup decisions](#040-cleanup-decisions-2026-11-02). No new performance claim. |

### Startup history must not be merged

0.1.30 spread preliminary work across frames but still had a measured Streets activation frame of **3.5–4.6 s**. 0.1.31/0.1.32 logs showed preparation **7.9–11.4 s** distributed over thousands of frames and handoff **~1.4 s** over hundreds, often finishing too late. 0.1.34 replaced that budgeted architecture with blocking A/B/C and journals to avoid repeated full restarts. The 0.1.36 open-points “last live” Streets blocking values were A **5.4–5.8 s**, B **1.6–5.0 s**, C **~1.6 s**, seed reconciliation **~0.8 s** and pause/drain **~0.3 s**; these are retained observations from differing startup generations, not freshly measured 0.1.36/0.2.0 costs. Removed `Startup/*BudgetMs` settings do not apply now.

## Source record and artifact policy

The original repository **SPT-FuckTheseFX** is retained read-only history. Source document names (relative to that repository):

- `docs/Culling.md`: design brief, constraints and staged acceptance plan.
- `docs/Culling-Stage1.md`: verified pipeline, depth binding and PC ownership.
- `docs/Culling-Stage2.md`: visibility-only correctness and diagnostic costs.
- `docs/Culling-Stage2.5.md`: compact transport, timings, motion rejection and NO-GO.
- `docs/Culling-Stage3.md`: historical standalone suppression, CPU replay and shadow census findings; its release narrative is not the latest version.
- `docs/Culling-CPU-Runtime-Audit.md`: explicitly 0.1.19 audit snapshot.
- `docs/Culling-CPU-Metrics-Followup.md`: 0.1.20–0.1.26 attribution, client observations, staging/recovery/UI/light follow-up.
- Legacy-plugin `Research/TarkovHiZCulling/README.md`: version sections 0.1.0–0.1.36 and “Open points (as of 0.1.36)”; primary source for later startup/bot/seed changes.
- Legacy-plugin `Research/TarkovHiZCulling/artifacts/static-oscillation/Findings.md`, `outdoor-analysis/Findings.md`, `stationary-churn/Findings.md`: earlier jitter/feedback/churn controls with their own evidence limits.

These are historical references, not checkout dependencies. Raw captures, old binaries, private profiles/configs and machine-local receipts were not promoted into runtime source. Only the matching documented final series is evidence; a build/install hash receipt proves payload identity, not visual acceptance. The portable migrated fixture inventory and historical baseline boundary are documented in [development](development.md#regression-fixtures).

## Forced LOD skip experiment (2026-10-30, removed)

Removed after a same-session benchmark showed **no measurable frame-time benefit** at the tested Streets pose. The implementation and its integration hunks are preserved in [the removal patch](removed/forced-lod-skip.patch); [the archive notes](removed/README.md) explain its scope and restoration. This is a historical design record, not an active setting or a performance recommendation.

### Mechanism and ownership

The experiment used only public `LODGroup.ForceLOD(7)` and `ForceLOD(-1)`, never native memory writes. Level 7 selects the unused eighth mask bit (`0x80`), so the tested groups have no renderer level to draw; `-1` restores automatic selection. The [UnityPlayer P3 evidence](unityplayer-layout.md#claim-verdicts) is specific to Unity 2022.3.43f1, PDB ID `BD9605D7A8BC4F21AF766D4707334ADC1`:

| Confirmed layout / code | Meaning |
| --- | --- |
| Manager global RVA `0x1CF96A0`; slot array `+0x8`, count `+0x18`, stride `0x68`; group back-pointer `+0x58`, group slot index `+0x70` | Native layout evidence only; no native mutation was implemented. Slot 0 is reserved. |
| Forced byte at slot `+0x60`; `LODGroup_CUSTOM_ForceLOD` clamps nonnegative levels to 7 and stores `1 << level`; a negative level stores zero | Public setter and per-group reader agree on the forced mask. |
| `LODGroupManager::CalculateLODMask` reads `+0x60`, returns the nonzero forced mask with zero fade before distance/transition work | Skips per-group LOD calculation, not the parent traversal. `CalculateLODMasks` still visits forced slots. |

A recorded 2026-10-30 caller scan found no other `ForceLOD` callers in EFT's `Assembly-CSharp`, `Assembly-CSharp-firstpass` or installed BepInEx plugins: decompiler usage lookup across loaded `Assembly-CSharp`/`UnityEngine.CoreModule` returned zero usages, and a `ForceLOD` byte-string scan of the installed SPT 4.1 Managed game assemblies and `BepInEx/plugins` found no matches. This is installed-build evidence, not a guarantee about future plugins.

| Design point | Removed behavior |
| --- | --- |
| Configuration | Persisted `[Experiments] ForceHiddenLodGroups`, bool, default **false**; captured by the `VisibilityEngine` constructor when Hi-Z starts, not live-polled. |
| Lazy membership | On first owned hide, `ForcedLodOwned` resolves `GetComponentInParent<LODGroup>(true)`, calls `GetLODs`, and deduplicates all non-null renderers across all levels. The resolving entry must itself occur in the group. |
| Eligible colour members | Registered `MeshRenderer` entries hidden while plugin-owned. Actual hiding is rechecked (`!enabled`, `forceRenderingOff` or `ShadowsOnly`), not inferred solely from the hidden count. |
| Eligible shadow members | `ShadowsOnly` proxies already managed by `ShadowLods.cs` (sibling or PC shadow LOD), with suppressed shadow state and actual hidden flags; normal suppression sets `forceRenderingOff`. The helper also accepts a disabled renderer or inactive proxy object. Shared/visible shadow owners keep their proxy drawn and prevent forcing. Other unregistered/non-mesh members are ineligible. |
| Apply queue and budget | Last colour/proxy hide queues a group. At the end of `PumpSuppressionOnly`, `ApplyForcedLods(hideBudget)` uses a separate frame-stamped attempts counter with the same staged hide budget; repeat calls cannot renew it. Debug/keep-visible, hold-new-occlusion, frozen, disposed and invalid guards prevent apply. Enabled/active group state, ownership, registry identity, proxy hide flags and exact `GetLODs` membership are revalidated. Journal insertion precedes the setter for failure cleanup. |
| Immediate release | Unbudgeted `ForceLOD(-1)` only for this plugin's journaled groups: before `Restore` reveals a colour member; through `SetShadowGroupSuppressed` before `WriteShadowLod` reveals a proxy; at `RestoreAll`/`Dispose`; on retirement, slot reuse, owner/parent changes, player-ancestry rejection and shadow-topology reset. Changed membership invalidates eligibility rather than silently reusing a stale group. |
| External reveals | `AuditForcedLods` round-robins at most **64 active groups/frame**, once per allowed apply frame, checking actual member flags and group state. An externally revealed member can remain invisible for up to `ceil(forced/64)` audit frames; plugin-driven reveals do not wait for this audit. |
| Diagnostics | Interval counters `ForcedLodApplied`, `ForcedLodReleased`, `ForcedLodAuditReleased`; enabled-experiment status `forcedLods=a/b ineligible=c` means currently forced/tracked groups and ineligible count. |

### Implementation map

Paths below identify the complete removed feature surface, not unrelated LOD/census code in the same files. Runtime filenames are relative to `src/FuckThisCulling/`.

| File | Symbols / hooks and purpose |
| --- | --- |
| `ForcedLods.cs` (whole file) | `ForcedLodGroup`, partial `Entry` membership/back-links, queues/active list/counters and `ForcedLodStatus`; `ForcedLodOwned`, `ForcedLodShadowState`, `ForcedLodShadowChanged`, `RequeueForcedLods` resolve and count membership; `ForcedLodMemberHidden`, `ForcedLodShadowMemberHidden`, `ValidateForcedLodMembers` revalidate; `ApplyForcedLods`, `AuditForcedLods` force/audit; `ReleaseForcedLod`, `ReleaseAllForcedLods`, `InvalidateForcedLod`, `InvalidateForcedLodShadow`, `ResetForcedLodShadowStates`, `DetachForcedLod` restore/invalidate. |
| `VisibilityEngine.cs` | Constructor captures setting; `Hide` calls `ForcedLodOwned(index,true)`; `Restore` calls it with false before native reveal; `PumpSuppressionOnly` applies at its end; `RestoreAll` and `Dispose` release all first; `RefreshPcMembershipSteps` resets shadow memberships; `ReportDiagnostic` appends status. |
| `StartupVisibility.cs` | `SeedStartupVisibility` calls `ForcedLodOwned(index,true)` after claiming startup/retained hidden ownership. |
| `CoverageRegistry.cs` | `AddPreparedCandidate` detaches old slot before reuse; `RebindOwners`, `RetireEntry`, `RefreshDynamicEntryCore` owner/parent-change path and `RejectPlayerAncestry` detach/invalidate old membership. |
| `ShadowLods.cs` | `ShadowLodState.lodGroup` back-link; `PrepareShadowLods` resets forced shadow state; `SetShadowGroupSuppressed` calls `ForcedLodShadowChanged` before `WriteShadowLod`; `FinalizePreparedShadowSteps` invalidates rejected sibling proxies and requeues complete groups after final writes (also on the empty-state path). |
| `Plugin.cs` | `ForceHiddenLodGroups` config field; `FinishStartupHandoff` appends `engine.ForcedLodStatus` to activation report. |
| `Settings.cs` | `BindSettings` binds the default-off key and documents restart-time capture and shadow loss. |
| `RuntimeMetrics.cs` | `Counter` appends `ForcedLodApplied`, `ForcedLodReleased`, `ForcedLodAuditReleased`. |
| `tests/fixtures/ForcedLodCpuFixture.cs` (whole file) | Paused-Edit-mode production-path regression fixture, marker `FORCED_LOD_CPU_PASS`, output `forced-lod-cpu.txt`; cases below. |
| `scripts/Run-Fixtures.ps1` | Registers `ForcedLodCpuFixture` as `safe` with the pass marker. |
| `FuckThisCulling.slnx` | Adds the fixture as a solution file. |
| `AGENTS.md` | Scope exception, source-map entry and ownership/shadow-loss invariants. |
| `docs/architecture.md` | Former “Experimental forced LOD skip” subsection and setting-lifetimes row documented mechanism, eligibility, release, budgets, audit and measurements. |
| `docs/development.md` | Fixture registry row, inventory counts and CPU-only coverage/evidence boundary. |
| `docs/performance-correctness-handoff.md` | Perf 3 evidence-gate row and “Forced LOD skip result” measured record; retained historical evidence, not runtime code. |

The recorded safe-run receipt (`artifacts/test-output/forced-lod-cpu.txt`, 2026-10-30) reports **`FORCED_LOD_CPU_PASS checks=69`**. The fixture exercises real two-level `LODGroup`s and registered renderers through production `Hide`, `Restore`, `PumpSuppressionOnly`, `ApplyForcedLods`, `RestoreAll`, actual `Dispose`, detach, actual retirement, startup seeding and shadow ownership paths. Cases cover setting off; partial/full hides; same-/next-frame budget sharing; exact membership and unregistered/skinned/disabled/mutated rejection; immediate/idempotent restores and zero-active counters; external colour reveal rejection at apply and audit release; 64-group audit progression across 65 active groups; managed sibling proxy membership/suppression/forcing; colour restore revealing its proxy; visible linked detail keeping a shared proxy drawn; external proxy reveal; unmanaged proxy rejection; and direct proxy unsuppression releasing before its native write. Unity has no managed forced-level getter: journal/counters and native renderer/group state are the oracle, **not rendered pixels, GPU behavior, gameplay correctness or performance acceptance**.

### Measurements and verdict

Source: [handoff, “Forced LOD skip result”](performance-correctness-handoff.md#forced-lod-skip-result-perf-3) and its Perf 3 gate. The gate required confirmed P3 claims and an LOD bucket at least 3% of D main-thread samples; the experiment explicitly waived the usual Unity-LOD ownership rule and PreserveShadows reconciliation.

Three plugin 0.2.0 Streets profiles used nearly the same pose (within about 1.6 m and a few degrees yaw) in **separate sessions**. Run 1: built-in `CPU` profile, two repeats, forcing off. Runs 2/3: `cpu-sampling.wprp`, `MatchedRepeats=1`, forcing on; run 2 registry-only, run 3 additionally accepting managed suppressed shadow proxies. Main-thread **ms/frame**:

| Function | Run 1 A | Run 1 D (off) | Run 2 A | Run 2 D (39k forced) | Run 3 A | Run 3 D (117k forced) |
| --- | --- | --- | --- | --- | --- | --- |
| `LODGroupManager::CalculateLODMask` | 0.388 | 0.384 | 0.389 | 0.306 | 0.370 | 0.141 |
| `LODGroupManager::CalculateLODMasks` own | 0.339 | 0.361 | 0.352 | 0.466 | 0.367 | 0.357 |
| `LODGroupManager::CalculateLODMasks` inclusive | 0.727 | 0.746 | 0.741 | 0.772 | 0.737 | 0.498 |
| `Camera::PrepareLODCullingData` inclusive | 0.784 | 0.798 | 0.777 | 0.798 | 0.773 | 0.528 |

| Observation | Recorded evidence |
| --- | --- |
| Eligibility census (2026-10-29) | **93,706 of 145,313** groups blocked only by already-managed `ShadowsOnly` proxies; **86,252** of those had every colour member and proxy hidden. |
| Run 2 | About 39,200 forced at D1 entry; about 88,000 of 125,000 tracked ineligible; about 160 applies/releases per arm, no audit releases. Per-group saving was offset by increased loop own time. |
| Run 3 | About 116,700 forced at D1 entry; about 8,500 ineligible; about 550 applies/releases per arm, no audit releases. Inclusive LOD selection fell about **0.24 ms/frame**, with loop own time at baseline. |
| Cross-session limitation | Similar A-arm costs do not make cross-session D frame-time deltas causal. Run 2's loop rise did not recur in run 3 and remains unexplained. |

The decisive **same-session, same-pose** comparison used `runtime-20261030-122217` (off) and `runtime-20261030-122409` (on), within millimetres: 15 s arms, 5 s warm-up, one repeat, about 2,600 measured D frames and 1,700 A frames per run. About 116,000 groups were forced in on-D and released at A transitions.

| Metric (ms unless stated) | Off | On |
| --- | --- | --- |
| D frame p50 / mean | 7.562 / 7.712 | 7.574 / 7.681 |
| D main-thread busy p50 | 7.110 | 6.972 |
| D render-thread p50 | 3.748 | 3.790 |
| D draw calls / `waitForPresentMs` p50 | about 2,650 / 0 | about 2,650 / 0 |
| A frame p50 | 11.432 | 11.360 |
| A main-thread busy p50 | 8.845 | 8.702 |

**Verdict:** no measurable forcing-specific main-thread or frame-time benefit at this pose. D's roughly −0.14 ms main-thread change matched A's −0.14 ms drift. **[INFERENCE, unmeasured]** the main thread may wait on jobs/render-thread work, absorbing the LOD saving elsewhere; zero `waitForPresentMs` alone does not establish or exclude those waits.

### Caveats and revisit conditions

- Forcing drops **all group shadows even with `PreserveShadows=true`**, including `ShadowsOnly` members. This was an accepted experimental policy, not shadow preservation.
- The budgeted warm-up burst of roughly **116,700 `ForceLOD` calls** was not measured for frame-time cost. Run 2's loop-own-time rise remains unexplained.
- Revisit only with new evidence: for example, a map/pose demonstrably main-thread-LOD-bound without compensating job/render-thread waits, and a same-session on/off whole-frame win; or a separately designed native **loop-level** skip in `CalculateLODMasks` that avoids visiting slots rather than merely early-returning within `CalculateLODMask`. Native lifetime, relocation, ownership, shadow policy and correctness would still require a fresh design; the recorded offsets are not permission to write memory.
- Restore from [the isolated patch](removed/forced-lod-skip.patch) using [its notes](removed/README.md), not a whole working-tree diff: the original session contained unrelated uncommitted work. Revalidate the installed engine/caller scan and rerun CPU, visual and matched performance acceptance before reconsidering a default.

### Follow-up: disabling hidden LOD groups (experimental)

Native analysis ([`artifacts/native-layout/lod-investigation.md`](../artifacts/native-layout/lod-investigation.md), [layout rows](unityplayer-layout.md#lod-group-enable-state-native-evidence)) showed `ForceLOD` leaves the `CalculateLODMasks` parent-loop visit and, for perspective cameras, the per-group distance and square root computed before the forced-byte early return. Disabling a group instead swap-removes its slot (`RemoveLODGroup` `0x4FD550`, count decrement `0x4FD748`), so the loop no longer visits it. That motivated the opt-in `[Experiments] DisableHiddenLodGroups` (see [architecture](architecture.md#disabled-lod-groups-experimental)), implemented as new code, not by restoring the removed patch. Unlike forcing, it must re-enable the group before any member reveal and excludes `ShadowsOnly` members and PC-cell groups. A same-session on/off measurement (2026-10-31, one session) showed a main-thread LOD reduction and a smaller frame-time gain, unlike forcing; see the [handoff record](performance-correctness-handoff.md#disabled-lod-groups-follow-up-perf-3).

## Peek pop-in experiments (2026-11-01)

Problem: in CQB, rapid lean or strafe transitions past a nearby wall or door frame expose geometry that Hi-Z hid behind it. The reveal arrives two frames late (the result-age floor) and shows a hole.

- **CPU motion reveal (stashed, not in the tree):** abandoned.
- **Parallax erosion of all near occluders (stashed, not in the tree):** Editor measurements showed hidden counts down 6% at 10 cm and 13% at 20 cm, with about 13–25× more visibility flips while leaning. In-game it lost most culling in CQB and tanked performance. Abandoned.
- **Replacement:** a narrow central ignore box for near occluders (`[Near occluders]`, see [architecture](architecture.md)). Unmeasured in-game.

Both earlier approaches removed most culling, which is why neither was kept.

## Follower readiness camera-position rule removed (2026-11-02)

Observation (in-game, Customs, standing still on a hill and only rotating the camera): the BepInEx log repeated every few seconds `PC uncertain-detail follow released 15-32k details immediately: observer moved outside decoded cell`, followed by a resume for about the same count, plus `PC retained details failed open: observer moved outside decoded cell`, `PC light eligibility failed open ... following stopped` and `retained details resumed`. `observer cell changed after decode` never appeared, so PC's published cell id never changed. The runtime CSV showed 8-20k hides and reveals per second only while rotating (about 0 while still) and 30-58k writes/s. The churn trace showed the camera position orbiting about 0.36 m in x and 0.27 m in z with yaw (FPS camera pivot offset).

Cause: `PcDynamicGridPassthrough.DesiredReady(position,...)` also returned not-ready when the camera had moved more than 0.1 m from the decode position and was outside the active cell's oriented bounds. Native `RecomputeVisibilityJob.Execute` instead picks the nearest oriented overlapping cell for `ObservePosition` every frame and keeps that cell's decoded visibility while it stays nearest, even outside its bounds. Near a boundary the pivot orbit therefore failed our check while PC kept using the same cell and decode, releasing all followers, retained details and lights, which resumed on the next decode.

Change: followers (retained details, uncertain follows, light eligibility) now use `DesiredReady(out generation,out cell,out reason)` (epoch, successful decode, published cell id equals decoded cell) with no position test; the position rule survives only as `DesiredReadyAt` for the one-shot startup seed paths. The `retainedObserverPosition`/`lightObserverPosition` fields were removed. Fixtures gained checks that moving the camera outside the cell with an unchanged published cell id keeps readiness and a changed id still releases. No in-game re-measurement is recorded yet.

## Uncertain-detail follower capacity cap removed (2026-11-02)

Observation (in-game, Customs hill, after fast 360° spins until the hidden count stalled at about 40%): three censuses at the identical pose, stalled D, vanilla A and freshly re-enabled D. Off-screen drawn colour renderers were 49,228 in stalled D, 42,332 in A and 42,308 in fresh D. 15,534 renderers were drawn off-screen in stalled D but hidden in both A and fresh D: all PC "owned detail" renderers (kind 0 for 15,483, kind 1 for 51), raw state 3 (outside, reasons 10/11/12), median distance 276 m. PC's desired visibility hides them, yet the uncertain-detail follower did not. The status line at Hi-Z off read `uncertain follow=idle tracked=0 started=421725 ended=388980 passes=185 unresolved-revealed=0 capped=119534`.

Cause: `PcRetainedDetails.cs` capped concurrently followed states at `MaxFollowStates=32768`, and `FollowUncertain` returned with `followCapped++` once that was reached. The drop had no retry, so the lane stayed drawn until a later state transition, which never comes for an off-screen lane. PC has 96,348 details on this map and fast spins push far more than 32k of them off-screen at once. The engine's own per-consume budget (`PcFollowPerConsume=256` plus the `pcFollowOverflow` queue) already retried; only the gate-side cap was a hard drop.

Change: the cap is removed. Follower state is keyed by renderer and exists only for details with a captured bake membership, so it is bounded by the follow-eligible PC detail population without a separate constant. The 512 follower steps per frame, 256 registrations per consume (now injectable for the fixture via `pcFollowPerConsumeOverride`), ownership/baseline/relinquish rules and immediate release on readiness loss are unchanged. `capped=` in the status line now counts registrations deferred to the engine overflow queue, which are retried on later consumes instead of dropped. `PcUncertainFollowFixture` gained cases with more follow lanes than the injected per-consume limit: every desired-hidden lane ends up hidden and a lane that turned visible while queued stays drawn. No in-game re-measurement is recorded yet; the `started`/`capped` figures above are the pre-change observation only.

## Query shader optimization (2026-11-01)

Scope: `assets/Visibility.compute` Hi-Z query pass (`TestCompact`, `TestCompactRange`, `MergeOptic*`, held-glimpse walk). Observations are Editor/D3D11 timestamps on the Customs dorm door at 2560x1440; they are not in-game acceptance and no matched A/B run is claimed.

### Query timing

- Pyramid build: about 0.065 ms.
- Query at steady state before the change: p50 about 1.04-1.13 ms.
- Ablations (same scene): Conservative or TinyProjectedBounds about 0.14 ms; tiny holes with `HeldGlimpseAreaPixels=0` about 0.165 ms; default 32 px about 0.48-0.70 ms, up to about 1.05 ms with more held hides.
- Held glimpse accounted for about 70-85% of query time. Decal share, near zone and near-occluder ignore showed no measurable cost.
- Post-optimization query timing (same harness and pose, Editor raid): steady state p50 1.04 ms standing / 1.13 ms peeking -> 0.23 / 0.25-0.28 ms (~109k vs ~116k held hides). Right after a policy rebuild (~103k held): `Conservative` 0.14 -> 0.05 ms; default policy 0.48 -> 0.067 ms standing and 0.085-0.087 ms peeking. Pyramid unchanged at ~0.065-0.07 ms. Editor-only D3D11 timestamps; the post-optimization runs had the camera pitched ~3° differently after an accidental mouse move, and in-client NVIDIA timestamps still do not resolve these ranges.

### Compile cost

Per-kernel `fxc` compile time, before -> after:

| Kernel | Before | After |
| --- | --- | --- |
| TestCompact | 80.6 s | 10.7 s |
| TestCompactRange | 63.2 s | 11.2 s |
| MergeOptic | 101 s | 2.7 s |
| MergeOpticRange | 122 s | 2.6 s |
| TestBounds | 5.1 s | 10.9 s |

Bundle size: 266 KB -> 86 KB.

### Decisions

- Compute keyword variants were evaluated and dropped. They would only strip default-on or device-constant branches (reversed Z, detail tiers), the measured cost is dominated by the default-on held-glimpse policy, and each keyword multiplies the already long bundle compile. Per-query and per-dispatch values stay uniforms.
- Held-glimpse walk: pruned depth-first from the coarse level with batched loads; the read cap counts actual loads and is equivalent to the former 1024-read budget. Packed results match the former walk for all fixture inputs.
- Dispatch: `TestCompact*` groups are `(packedWords*4+63)/64`; `MergeOptic*` groups are `(packedWords+63)/64`.

## Off-screen behind hides experiment (2026-11-02)

Added the opt-in `[Experiments] OffscreenBehindHides` (default off) after observing that an off-screen (state 3) result never creates a hide, so anything revealed during fast rotation stays drawn off-screen until looked at again. The experiment hides static renderers behind the player without occlusion proof: a GPU yaw-cone classification (frustum yaw half-extent + a fixed 30° each side, pitch ignored; reasons 48–55 far with an angle-from-behind bucket, 56 inside the keep-clear radius), a bounded eight-bucket queue applied at `OffscreenBehindHidesPerFrame` (default 32) through the ordinary `Hide` path, immediate reveal on margin/visible/uncertain/near-zone, and `OffscreenBehindMinDistanceMetres` (default 50 m) gating only NEW hides. Full hide was chosen (no extra shadow preservation) and the margin is a constant. Known trade-offs: no occlusion proof, flicks above about 30° per result latency can pop in, shadow casters behind the player lose their shadows unless `PreserveShadows` applies. **No measurements yet**; Editor fixtures are synthetic and are not in-game visual or performance evidence. See [architecture](architecture.md#off-screen-behind-hides-experimental-opt-in).

Follow-up (same day, user-approved after an in-game census showed 664 far-behind static PC details at 66–203 m staying drawn because the coarse-cell PC desired visibility marks them visible): the behind path now also takes over **drawn uncertain-detail followers**. The gate releases the follow through the existing Hi-Z-decision path (`EndUncertain`, via the new `TryReleaseDrawnFollower`) right before the engine `Hide`, so exactly one owner exists, and reveals/restores hand the lane back to the follower. Followers hidden by PC and startup-retained details are still excluded. Fixture coverage is synthetic (`OffscreenBehindCpuFixture`); the real follower resume (`FollowUncertain`) and any visual/performance effect remain unverified in game.

## Exact refinement: pruned hierarchical walk (2026-11-02)

Observation (in-game, Customs hill, fast and stepped rotation, traced queries): 61-74% of all state-0 (visible) results carried reason 25 `VR_EXACT_CAPPED`. `RefineExactOcclusion` retested the guarded rectangle only at the finest level fitting <=16 cells per axis, which is coarser than level 0, and found a nonoccluding cell there. Farthest-depth cells on silhouettes (ridge or roof against sky) fail that test, and the result flipped with pose: 10-20% of those results were occluded again at the next query. Exact-at-finest (reason 24) was only 2-3%.

Measured after the change (Editor Customs raid, hill pose, `tests/measurement/RunSpinSweep.cs`, behind hides off; before = `spin-off-v3` with the 16-cell cap; the Editor ran at ~60 fps before and ~105 fps after, so fps and the frame-based stepped pattern are not comparable, the time-based fast/slow patterns are):
- fast 360°/s: reveals 9,504/s → 1,229/s, hides 8,826/s → 1,220/s; hidden minimum 57.2k → 110.5k; same-view hidden after the 8 s settle 64.4k (baseline 105.7k) → 110.6k (baseline 110.8k).
- slow 45°/s: reveals 6,463/s → 385/s, hides 8,526/s → 387/s.
- stepped 30–45°: reveals 13,434/s → 1,651/s; hidden after settle 77.1k → 110.8k.
- Traced visible results (stepped/fast): budget exhaustion (25) 0–0.1%; finest-level visible (24) is now 69–74%; next-query blips 20.7% → 9.6% (stepped) and 10.8% → 7.6% (fast).
- GPU (D3D11 timestamps, same raid): pyramid ~0.075 ms; query p50 0.15–0.18 ms, p95 0.44 ms while turning, max 1.5 ms. No same-pose GPU measurement of the old cap exists.

Change (user-approved): the single-level test was replaced by a pruned hierarchical walk. It starts at the coarse test's level, accepts an occluding cell without descending, descends a nonoccluding cell into its children intersecting the rectangle, and treats a nonoccluding level-0 (H0) cell as proof of visibility (reason 24). It is bounded by `EXACT_WALK_READ_BUDGET` = 1024 cell reads; exhaustion keeps the box visible and reuses reason 25 as "exact walk budget exhausted" so the diagnostic still separates it. Occlusion rule, bias, nearest depth, invalid-depth handling (state 2 / reason 6) and the success outcome (state 1 / reason 36) are unchanged; `Result.mip` is the walk's start level and `Result.cells` counts actual loads. The decal visible-share and held-glimpse cost models keep the <=16-cell level (`EXACT_REFINE_SPAN`). Synthetic coverage: `ExactRefinementGpuFixture` (see the development guide); the Editor measurements are above.

## Disabled LOD groups: PC-gate-held members (2026-11-02)

Observation (in-game census, Customs hill): 90,128 LODGroups, 32,684 disabled. 31,107 groups were still **enabled** although no member drew colour or cast shadows, and in 31,095 of them at least one member was hidden by the PC gate (uncertain-detail follower or retained desired seed, `enabled=false` written by `PcGeometryGate`), not by engine ownership.

Cause: `DisabledLodMemberHidden` required `Entry.owned`, and `DisabledLodOwned` is only called from engine `Hide`/`Restore`/startup seeding, so a gate-hidden member neither counted toward its group's hidden total nor queued the group. Gate hides had no way to complete a group.

Change: a member counts as hidden when it is engine-owned-hidden or held hidden by the gate's own live write (`PcGeometryGate.HidesDetail`, O(1) over `retainedDetails`). The gate now holds three engine hooks (`DetailHidden` after a gate hide, `DetailDrawable` before every gate exit/reveal of a held detail, `AllDetailsDrawable` before gate `Restore`); `RevealRetained` is the choke point of every follower/retained reveal, relinquish, fail-open, suspension and lifecycle release, and the remaining direct writes (unclaimed-seed fallback, live reconcile reveal, topology-change restore, gate `Restore`) call the hooks themselves, so the group is re-enabled before the member can draw. Group membership now also resolves on the first gate hide; a gate-held entry claimed by the engine keeps its count once; `RestoreAll` requeues the gate-held groups it released. Dwell (0.75 s), 128/frame cap, journal-before-setter, relinquish, PC-cell exclusion, ShadowsOnly veto and audit are unchanged. The overlay "Hidden · all eligible renderers" figure now adds the gate-held entries (shown as `(PC n)`), and the Benchmark CSV tail appends `pcGateHidden` after `behindRevealed` while the `*Suppressed` columns stay engine-only. `DisabledLodCpuFixture` gained gate-hold cases (see [architecture](architecture.md#disabled-lod-groups-experimental)). No in-game re-measurement of the disabled-group count or frame cost is recorded yet.

Follow-up (same day, Editor raid census at the hill after the change): disabled LODGroups 35.9k at baseline → 43.4k after spinning (32.7k in game before the change), but 39,339 groups were still enabled with no member drawing colour or shadow. 19,152 contained unregistered members (reasons: preexisting ShadowsOnly 21,536, preexisting ShadowsOnly + inactive 7,922, inactive 7,159, unsupported type 215; PC roles sibling shadow proxy 20,068, shadow LOD 1,425); member flags were mostly enabled=0/forceOff=0 (67,181), enabled=1 with inactive objects (37,784); handoff_seed none 60,795, claimed 45,058, retained 437; 1,721 groups had only engine-owned members.

Changes: (1) group resolution and counting are deferred until the shadow topology is final and a bounded catch-up pass (4096 entries scanned, 96 groups resolved per frame) resolves held members afterwards, so tracked sibling proxies and PC shadow LODs are no longer rejected for a state that did not exist yet (code-reading hypothesis, to be confirmed by the new census columns); a shadow-topology refresh forgets and re-resolves affected groups instead of invalidating them forever. (2) The pass and per-registration check replay gate hides the engine never saw, and PC proxies suppressed by the handoff now count as gate-held. (3) Inactive GameObjects and renderers disabled by other writers deliberately still block: their owners can re-enable them at any time, and no hook exists on that path, so a disabled group would draw every LOD level until the 32-groups-per-frame audit noticed. (4) The census gained `lod_member_block`/`lod_group_block` columns and `lod_block,<reason>,<groups>` summary lines giving the first blocking reason per enabled non-drawing group. No in-game re-measurement is recorded yet.

## Actor mask: hidden-only hold (2026-11-02)

Observation (Editor raid, Customs hill, DLSS on, gun with a large scope equipped, mask covering 16% of the screen): during a fast 360°/s spin about **261 hidden->visible results per query cluster** appeared in a horizon band exactly where the scope's top edge sits; the hidden count dropped **112k -> 50k and did not recover**, and classification cost about **3.3 ms/frame for ~4,500 changed lanes/frame**. Without the gun: 267 lanes and no loss.

Cause: `IgnoreActors` replaces actor pixels (weapon/arms/characters) with far depth, so every held object sliding behind the weapon read visible and was revealed.

Change (user-approved "hidden-only hold"): actor pixels must never reveal an already hidden object, while hides are still never proven through actors. `HeldMask` became two bits per lane (bit 0 held, unchanged; bit 1 hidden = engine-owned hide, behind hides included). With `ActorChain=1` the pyramid and retained snapshot store an actor pixel as the near depth plus a float sign-bit flag, and reduced cells keep the farthest depth counting actors as near plus the OR of the children's flags; every lane reads a flagged cell as far (the previous pyramid exactly), a hidden lane reads the stored depth, in the coarse test, exact walk, held-glimpse walk, tiny/detail holes, decal share and `LoadFullDepth`. No second pyramid, texture, dispatch or readback was added; `ActorChain=0` (setting off, optic, unmasked builds) is bit-identical to before. `ActorMaskGpuFixture` gained hidden/unhidden/held-only lanes, the live-mask and flagged-snapshot tiny-hole reads and the later-slice case under both Z conventions; the expectations were derived from the shader source and have not been run, and there is no in-game measurement of the hold yet.

Follow-up (same day, in-raid measurement with DLSS and the gun, Editor): the hold works for engine-owned hides: fast-spin loss dropped 61k -> 15k, stepped/slow turns recover fully, all 52 safe fixtures and `ActorMaskGpuFixture` pass. Change (user-approved): the hidden bit now also covers details the PC gate holds hidden (`Entry.lodGateHidden`: startup-retained, uncertain followers, suppressed proxies), because the gate's reveal-on-visible path had the same actor-pixel weakness. The bit follows the existing gate->engine hooks (`PcDetailHidden`, `PcDetailDrawable`, `PcDetailsDrawable`), registration/catch-up replay and `DetachDisabledLod`, each now calling `SyncHeldBit` regardless of `DisableHiddenLodGroups`; it clears at `DetailDrawable`, before the gate's reveal write. `DisabledLodCpuFixture` asserts the bit on follower-held lanes (hidden, not held), its clearing before the reveal write and after gate `Restore`; `ClassificationActionsCpuFixture`'s held-bit helper was moved to the two-bit layout. Not yet measured in-game for gate-held lanes.

## 0.4.0 cleanup decisions (2026-11-02)

Recorded from the 0.4.0 cleanup plan (`docs/handoff-0.4.0.md`, decisions D1-D8). Code in `src/` is the behaviour authority; these entries record why settings and paths were removed.

- **D1, staged query cadences removed.** `Experiments/QueryCadence` is gone; the query runs every frame. Kata `kya5` and `v143` were marked obsolete by this decision.
- **D2, CPU change detection removed.** `Experiments/ChangeDetection` is gone. The GPU word mask stays, with a full-scan resync.
- **D3, shadow experiment removed.** `Controls/ShadowExperimentScope` is gone with the shadow upper-bound experiment (0.1.32).
- **D4, optic depth probe removed.** `Instrumentation/OpticDepthProbe` is gone. Correctness item 3 (optic depth source) remains resolved as recorded in [Performance and correctness gates](#performance-and-correctness-gates-2026-10-30).
- **D5, `OffscreenBehindHides` on by default.** Preliminary in-game acceptance by the user on 2026-11-02; visual only, not measured as a performance result. Existing configs keep a saved `false`.
- **D6, `KeepAllResearchGeometryVisible` moved to `9. Debug`.** Advanced, and it resets to `false` at each start.
- **D7, legacy GUID chain and legacy config import removed.** The plugin no longer declares incompatibility with the old TarkovHiZ identity, so running both at once is unsafe.
- **D8, mid-raid enable hitch accepted.** Kata `kjqr` is closed as accepted.

Settings removed in 0.4.0 (`RemovedSettings` in `src/FuckThisCulling/Settings.cs`, 17 keys): `Visibility/StabilizeStationaryVisibilityInD`, `Visibility/StartDFromCurrentPerfectCullingVisibility`, `Experiments/ForceHiddenLodGroups`, `Motion anticipation/LeanMarginMaxPercent`, `Motion anticipation/TurnLeadMaxDegrees`, `Controls/Mode`, `General/Enabled`, `Eligibility/TreesOnlyInB`, `Startup/StartupLoadingBudgetMs`, `Startup/StartupRaidPreparationBudgetMs`, `Startup/StartupRaidHandoffBudgetMs`, `Distant details/LargeObjectVisibleSharePercent`, `Distant details/LargeObjectMinimumDistanceMetres`, `Experiments/QueryCadence`, `Experiments/ChangeDetection`, `Controls/ShadowExperimentScope`, `Instrumentation/OpticDepthProbe`.

Older entries that link to `docs/migration.md`, `docs/removed/` or `docs/removed/forced-lod-skip.patch` point at files deleted in 0.4.0. Their content is kept in the sections below.

Note (0.4.0 cleanup): the label `VR_EXACT_CAPPED` in older entries now reads `VR_EXACT_BUDGET` (1024-read budget, `EXACT_WALK_READ_BUDGET`).

Note (0.4.0 cleanup): older entries link to headings that were renamed or moved. `architecture.md#disabled-lod-groups-experimental` is now `architecture.md#disabled-lod-groups`; `architecture.md#off-screen-behind-hides-experimental-opt-in` is now `architecture.md#off-screen-behind-hides`; the `performance-correctness-handoff.md` anchors `#forced-lod-skip-result-perf-3` and `#disabled-lod-groups-follow-up-perf-3` moved into this file (sections "Forced LOD skip result (perf 3)" and "Disabled LOD groups follow-up (perf 3)"). The gitignored `artifacts/native-layout/lod-investigation.md` cited by older entries is summarised, with the same RVAs, in [unityplayer-layout](unityplayer-layout.md#lod-group-enable-state-native-evidence). Current dated measurements and their limits are collected in [experiments](experiments.md).

## Standalone migration notes (folded from docs/migration.md, 2026-11-02)

- Legacy configuration import (`com.rootdarkarchon.tarkovhiz.research.cfg` to `com.rootdarkarchon.fuckthisculling.cfg`) applied at first run in 0.2.0 and is removed in 0.4.0 (D7).
- Renamed payloads in 0.2.0: install folder, DLL names, bundle `fuckthisculling`, plugin GUIDs and Harmony owners (`PluginInfo.Guid` plus `.coverage`, `.pc-static-writers` and `.decode`).
- Intentionally unchanged: persisted config sections and keys, A=0 / D=3 mode values, kernel names, `ftfx25_*` exports and the `captures/` folder.
- Running the old TarkovHiZ mod beside this one is unsafe; use one identity at a time.

## Removed: forced LOD skip patch (archived 2026-10-30)

The patch re-added `[Experiments] ForceHiddenLodGroups`, `LODGroup.ForceLOD(7)` ownership, a CPU fixture, and fixture-runner and solution registration. Documentation was excluded. It was archived on 2026-10-30 and removed from the tree in 0.4.0 cleanup together with `docs/removed/`. The commit that removed it is not identified in this log; recover it with `git log --all -- docs/removed/forced-lod-skip.patch`. The active replacement is `[Experiments] DisableHiddenLodGroups` (see the 2026-11-02 entries above).

## Performance and correctness gates (2026-10-30)

Moved from `docs/performance-correctness-handoff.md`. Resolved gates and measured results are kept here; only open items remain in that document.

### Evidence gates
| Item | Go condition | Current state |
|---|---|---|
| Perf 1 (direct flag writes) | The P1 layout is confirmed, **and** in D arms either RuntimeMetrics `hideApplyMs+restoreMs` p99 per frame ≥ 0.5 ms or the `RendererSetters` bucket ≥ 1% of main-thread samples. | **NO-GO**: `shadowCastingMode` is refuted by layout (post-store dispatch, hierarchy and scene work); restore+hideApply p99 is 0.035 ms, far below 0.5 ms, and setters are 0% of samples. |
| Perf 2 (`isVisible` reads) | P2 confirmed. Diagnostics only; lowest priority. | **Blocked**: P2 is partial (no `IsVisibleInScene` getter chain). |
| Perf 3 (forced LOD skip) | Every P3 sub-claim confirmed, **and** the `LOD` bucket ≥ 3% of main-thread samples in D arms. The user waived the "we don't own Unity LODs" rule and PreserveShadows reconciliation for this experiment. | **Profiled LOD saving, no frame-time benefit.** With about 116,700 groups forced, LOD selection fell about 0.24 ms/frame in the profile. A same-session, same-pose on/off benchmark showed no frame-time change (D p50 7.562 vs 7.574 ms), and the main-thread change matched A-arm drift. The setting was default off (see the forced-LOD result below). The feature was removed on 2026-10-30 and is archived in [`docs/removed/forced-lod-skip.patch`](removed/forced-lod-skip.patch), with a revisit record in [`docs/history.md`](history.md#forced-lod-skip-experiment-2026-10-30-removed). Follow-up: the `[Experiments] DisableHiddenLodGroups` setting swap-removes hidden groups instead of forcing them; one same-session on/off run (2026-10-31) measured main-thread LOD inclusive 1.13 → 0.31 ms/frame and mean frame 7.43 → 7.18 ms (see [below](#disabled-lod-groups-follow-up-perf-3)). After the user's visual check reported no issues, the default was switched on 2026-10-31. |
| Perf 4 (engine loops) | For each loop, its function's inclusive share is ≥ 2% of main-thread or render-thread samples in D arms. | **Parked**: both functions clear 2%, but buckets cover whole functions; native patching for about 0.19 ms/frame each is not currently pursued. |
| Perf 5 (native profile) | Tooling: `tests/analysis/NativeProfile`. | **Done**: matched eight-arm WPR CPU sampling profile captured and analyzed. |
| Perf 6 (startup pacing) | The startup log shows step A or B ≥ 33 ms with `prepComplete` after `started` in the timeline line, **or** any phase p99 ≥ 8 ms in `Hi-Z startup step costs` for a phase that runs after `started`. Otherwise no-go, because the blocking work happens during loading. | **NO-GO**: all blocking work precedes raid start; per-step p99 ≤ 0.016 ms in all large phases. Single-item outliers cannot be split by pacing. |
| Correctness 1–2 (motion margin, optic turn lead) | The FPS lean margin and turn lead attempt was removed (kata `h9wb`); no motion-anticipation behaviour ships. The velocity-scaled parallax margin and optic-specific turn lead remain open, blocked on in-game scripted motion and scope-sweep measurement. Tooling now exists (`tests/measurement/RunMotionSweep.cs` with `tests/analysis/AnalyzeMotionSweep.py`; procedure, line-of-sight truth definition and limits in [development.md](development.md#scripted-motion-and-scope-sweep-measurement)) but has not yet produced a recorded Editor or in-game result. Go requires matched, completed runs of the same script and seed showing the missed-renderer and reveal-latency metrics the candidate targets, then a matched in-game A/D follow-up; the Editor oracle is an upper-bound line-of-sight proxy, not pixel truth. | **Open, blocked** (no recorded motion-sweep result yet). |
| Correctness 3 (optic depth source) | Resolved when ≥ 10 `consistent` probe lines cover ADS entry and ≥ 2 zoom levels, with zero unexplained `inconsistent` lines. Lines from scenes with known collider/render mismatches (fences, foliage, nets) are excluded. No screen-resolution-change criterion: the optic RT is fixed at 1024x1024. | **RESOLVED**: two sessions establish consistent depth across ADS entries and full zoom sweeps; the first-ADS fence episode is recorded below as an explained collider-mismatch exception. |
| Correctness 4 (fast tests) | Done: `dotnet run --project tests/unit/UnitTests.csproj -c Release`. | Done. |


## Measured results (2026-10-30)

These results are workload-qualified observations, not a general performance guarantee. The matched stationary benchmark used plugin **0.2.0**, **Streets**, **3840x2160**, **2 repeats x 30 s arms with 5 s warm-up**, `KeepShadows=False`, and `Cadence=EveryFrame`.

### Startup: Perf 6 NO-GO

One Streets raid startup recorded:

| Event | CPU time | Timeline |
|---|---|---|
| Step A | 7216 ms | +7.2 s |
| Step B | 5534 ms | +42.4 s |
| prepComplete | — | +42.4 s |
| Handoff (step C) | 2781 ms | +49.0 s, during loading |
| Hi-Z active | — | +51.8 s |
| Raid Status Started | — | +63.3 s |

Per-step p99 was ≤ 0.016 ms in all large phases (millions of steps). The largest single items were Loot 168 ms, Ambient 136 ms, GateTopology 136 ms and Map 93 ms. A map-bake topology restart redid GateTopology/ShadowTopology, adding about 2.5 s CPU during loading. Preparation idled 29.7 s in WaitLoot.

**Perf 6: NO-GO.** All blocking work precedes raid start; the outliers are single items that pacing cannot split.

### Optic depth source: Correctness 3 RESOLVED

The depth probe produced **251 lines over two sessions: 180 consistent, 30 mixed, 41 inconsistent**. All 41 inconsistent lines belong to one contiguous first-ADS episode aimed at a fence: the see-through wire mesh renders background depth while its solid collider stops the reference raycast. This is an explained limit of the raycast reference, not a depth-source fault. Scenes with known collider/render mismatches (fences, foliage, nets) are excluded from the zero-inconsistent criterion.

All later sessions had zero inconsistent lines across ADS entries and full zoom sweeps (fov 4.42-26.5). `matchTop` was 0.7-1.0 versus `matchFlipped` about 0.1-0.4, confirming non-flipped row mapping. The first probe on the optic attach frame saw empty depth (error about 2800x), which fails open. The optic target stays 1024x1024 regardless of screen resolution, so a resolution-change criterion is not applicable.

**Correctness 3: RESOLVED**, with the fence episode retained as an explained exception. This does not resolve Correctness 1–2 or the remaining optic visual-validation gaps.

### Matched A/D whole-frame result

Capture `runtime-20261030-104135`, under the stationary benchmark conditions above:

- Frame time p50: **A 12.33 ms → D 8.77 ms**, delta **-3.56 ms**, with 90% bootstrap interval **[-3.64,-3.50]** over **4 adjacent arm pairs**.
- Draw calls: about **5800 → 2630**.
- D RuntimeMetrics restore+hideApply per frame: **p50 0.014 ms, p99 0.035 ms, max 0.135 ms**; **3615 hides** applied over the D arms.

These measurements make Perf 1 **NO-GO**: apply p99 is far below the 0.5 ms gate, setters have 0% of native samples, and the `shadowCastingMode` direct-write candidate is refuted by layout.

### Native profile and remaining verdicts

WPR CPU sampling covered **all 8 eligible arms**, main thread id **11024**. The following values are **main-thread milliseconds per second**, not per-frame costs or frame savings. D renders about 112 fps versus A about 80 fps, so per-second totals rise in D; its main thread is about 99% busy.

| Bucket | A ms/s | D ms/s | D main-thread share |
|---|---|---|---|
| Total busy | 831 | 992 | about 99% busy |
| LOD | 62.4 | 89.0 | 8.97% |
| Culling | 62.1 | 74.2 | 7.47% |
| LightSetup (`CullLights`) | 32.0 | 37.5 | 3.78% |
| SceneVisibility | 15.4 | 21.1 | 2.13% |
| RendererSetters | 0 | 0 | 0% |

Per-frame sampled attribution:

| Function | A ms/frame | D ms/frame |
|---|---|---|
| `LODGroupManager::CalculateLODMask` | 0.39 | 0.38 |
| `CalculateLODMasks` own time | 0.34 | 0.36 |
| `CullLights` | 0.25 | 0.19 |
| `SceneAfterCullingOutputReady` | 0.19 | 0.19 |

Hi-Z currently saves no LOD selection work per frame. Inclusive buckets overlap and must not be summed; the exclusive phase/category breakdown below supersedes the earlier inference that most main-thread time was unnamed managed code.

- **Perf 2: blocked**, P2 partial.
- **Perf 3: profiled LOD saving of about −0.24 ms/frame, but no frame-time benefit** in a same-session on/off check. See the forced-LOD result below. The setting was default off. The feature was removed on 2026-10-30 and is archived in [`docs/removed/forced-lod-skip.patch`](removed/forced-lod-skip.patch), with a revisit record in [`docs/history.md`](history.md#forced-lod-skip-experiment-2026-10-30-removed). Follow-up experiment `DisableHiddenLodGroups` (disable instead of force): one same-session run showed main-thread LOD inclusive −0.82 ms/frame and mean frame −0.25 ms (−3.4%) in a GPU-bound session; after the user's visual check reported no issues, the default was switched on 2026-10-31.
- **Perf 4: parked**. Both functions clear 2%, but these are whole-function buckets; native patching targets about 0.19 ms/frame each, not the per-second totals above.
- **Perf 5: done**. Correctness 1–2 remain blocked.

### Main-thread breakdown (2026-10-30)

Full analysis and per-arm outputs: [`artifacts/main-thread-breakdown/summary.md`](../artifacts/main-thread-breakdown/summary.md). These are **sampled main-thread ms/frame**, not inclusive stack totals or whole-frame latency: every sample belongs to exactly one phase and one leaf category, and rounded cells may not sum exactly.

Capture calibration: pooled `ftc.etl` A1–A4 measures **10.423 ms/frame**, D1–D4 **8.883 ms/frame**; benchmark rates are **79.718 FPS A / 111.693 FPS D** (about **12.544 / 8.953 ms/frame**). The sampling-only `ftc3.etl` clean A1–A2 cross-check measures **9.159 ms/frame** at **84.122 FPS**. Its D arms are excluded because experimental LOD forcing was active. These historical captures differ from the current-session observations of approximately **7 ms D / 8.8 ms A**; **do not rescale** capture results to those timings.

Pooled `ftc.etl` D phase × leaf category, in sampled main-thread ms/frame:

| Phase | Total | Managed JIT | Unity native | Mono runtime | Kernel/wait | Driver | Other |
|---|---:|---:|---:|---:|---:|---:|---:|
| Rendering / culling | 4.467 | 0.223 | 3.156 | 0.105 | 0.688 | 0.010 | 0.285 |
| Script Update | 0.972 | 0.559 | 0.230 | 0.083 | 0.093 | 0.000 | 0.007 |
| Script LateUpdate | 0.703 | 0.238 | 0.224 | 0.049 | 0.176 | 0.000 | 0.016 |
| GC | 0.652 | 0.000 | 0.000 | 0.626 | 0.026 | 0.000 | 0.000 |
| Navigation / AI | 0.586 | 0.001 | 0.585 | 0.000 | 0.000 | 0.000 | 0.000 |
| UI / Canvas | 0.351 | 0.027 | 0.257 | 0.010 | 0.051 | 0.000 | 0.006 |
| Animation | 0.292 | 0.007 | 0.118 | 0.002 | 0.111 | 0.000 | 0.054 |
| Particles | 0.277 | 0.000 | 0.164 | 0.000 | 0.108 | 0.000 | 0.005 |
| FixedUpdate / physics | 0.171 | 0.008 | 0.088 | 0.003 | 0.064 | 0.000 | 0.008 |
| Director / PreLateUpdate | 0.141 | 0.000 | 0.052 | 0.000 | 0.044 | 0.000 | 0.045 |
| unattributed | 0.118 | 0.010 | 0.016 | 0.005 | 0.062 | 0.000 | 0.024 |
| Coroutines | 0.083 | 0.032 | 0.033 | 0.014 | 0.001 | 0.000 | 0.002 |
| Audio | 0.057 | 0.000 | 0.056 | 0.000 | 0.001 | 0.000 | 0.000 |
| Input | 0.007 | 0.002 | 0.002 | 0.001 | 0.002 | 0.000 | 0.001 |
| Presentation / frame end | 0.005 | 0.000 | 0.003 | 0.000 | 0.001 | 0.000 | 0.000 |
| Time / frame pacing | 0.002 | 0.000 | 0.001 | 0.000 | 0.000 | 0.000 | 0.001 |
| **Total** | **8.883** | **1.107** | **4.986** | **0.899** | **1.428** | **0.010** | **0.453** |

Rendering/culling accounts for **0.973 of the 1.540 ms/frame A→D sampled-main reduction**. Orthogonal leaf-category totals in D are **4.986 Unity native, 1.107 module-less/JIT, 0.899 Mono runtime, 1.428 kernel/wait, 0.010 graphics driver and 0.453 other modules ms/frame**. A stationary camera with no bots still runs navigation obstacles (`NavMeshManager::UpdateNavMeshObstacles`), UI, particles, animation, GC, coroutines, managed game scripts and native render setup.

The top named native leaves in D are `LODGroupManager::CalculateLODMask` and `LODGroupManager::CalculateLODMasks`, together **0.746 ms/frame D versus 0.727 A**, followed by `RendererScene::SceneAfterCullingOutputReady` (**0.189 D**), `CullLights` (**0.188 D**) and `ujob_wait_for` (**0.167 D / 0.236 A**). These are exclusive leaf costs: LOD-mask computation has not disappeared in D, and inclusive ancestors must not be added to these totals.

Caveats:

- **Kernel/wait is on-CPU sampled execution, not blocked/asleep duration.** It includes kernel-module leaves and named wait/synchronization helpers, plus interrupts, scheduling, signalling and ETW stack collection. The built-in CPU profile visibly samples `EtwpTraceStackWalk`, `EtwpExpandedStackWalk`, `RtlpWalkFrameChain` and `RtlpLookupFunctionEntryForStackWalks`: tracing overhead, not gameplay optimization opportunities. Kernel/wait is **1.527 ms/frame (14.65%) A / 1.428 (16.08%) D** in ftc versus **0.510 (5.56%)** in sampling-only clean A. Tracing overhead and run conditions differ; clean A and ftc D are not a controlled pair. Invalid CLR-event warnings occurred, CPU processing completed, and `AllowLostEvents=true` establishes neither losslessness nor confidence intervals.
- Busy polling in `ujob_wait_for` or `RtlQueryPerformanceCounter` is not automatically classified as kernel/wait. Inclusive `ujob_wait_for` includes work executed while waiting, not pure wait duration. Most Other time is non-wait ntdll work (**0.410 ms/frame D**). Off-CPU sleeps, GPU/present latency and render-thread time are outside this partition.
- `managed-jit` is a **module-less present leaf proxy**, not proof of a C# method or ownership; dynamic thunks/unmapped code can share it. Empty stacks are `other:unknown`. Managed method naming requires the **JIT resolver workflow (in progress; see [development.md](development.md))**, using the same still-live captured process and raid/domain; another game launch cannot resolve old JIT addresses. Naming is **leaf/exclusive only; no inclusive managed stacks**, using sampled instruction pointers without a reflection bridge.
- GC includes collector and barrier/dirty-helper work, not a stop-the-world duration measurement. Mono runtime work remains in its known script/render phase unless a deeper GC helper matches; Unity render-buffer garbage collection is not managed GC.
- Phases use the innermost matching symbol (first configured regex wins a same-frame tie), not exact Unity Profiler marker boundaries. Remaining unattributed time is **0.146 ms (1.40%) A / 0.118 (1.33%) D** in ftc and **0.084 ms (0.91%)** in clean A; no generic PlayerLoop catch-all hides missing/truncated stacks or unnamed callbacks.
- This evidence does not name EFT C# methods, assign unnamed managed work to this plugin, or verify the current executable in game. Per-frame denominators use eligible post-warm-up benchmark frames; pooled values sum sample weights and frames rather than averaging arm means.

### Forced LOD skip result (perf 3)

Three Streets runs at nearly the same pose (within about 1.6 m and a few degrees of yaw), each in a separate session. Run 1 used the built-in `CPU` profile, 2 repeats, forcing off. Runs 2 and 3 used `cpu-sampling.wprp`, `MatchedRepeats=1` and `ForceHiddenLodGroups=True`. Run 2 used registry-only eligibility; run 3 added shadow-proxy eligibility. Main-thread cost per frame:

| Function | Run 1 A | Run 1 D (off) | Run 2 A | Run 2 D (39k forced) | Run 3 A | Run 3 D (117k forced) |
|---|---|---|---|---|---|---|
| `LODGroupManager::CalculateLODMask` | 0.388 | 0.384 | 0.389 | 0.306 | 0.370 | 0.141 |
| `LODGroupManager::CalculateLODMasks` own time | 0.339 | 0.361 | 0.352 | 0.466 | 0.367 | 0.357 |
| `LODGroupManager::CalculateLODMasks` inclusive | 0.727 | 0.746 | 0.741 | 0.772 | 0.737 | 0.498 |
| `Camera::PrepareLODCullingData` inclusive | 0.784 | 0.798 | 0.777 | 0.798 | 0.773 | 0.528 |

- **Run 2:** about 39,200 groups were forced at D1 entry; about 88,000 of about 125,000 tracked groups were ineligible. Churn was about 160 applies and 160 releases per arm, with no audit releases.
- **Ineligibility cause:** a Streets census (2026-10-29) traced it almost entirely to `ShadowsOnly` proxies that `ShadowLods.cs` already manages. 93,706 of 145,313 groups were blocked only by such proxies. In 86,252 of those, every colour member and every proxy was already hidden.
- **Run 3:** after counting suppressed proxies as hidden members, about 116,700 groups were forced at D1 entry, with about 8,500 ineligible. Churn was about 550 applies and 550 releases per arm, with no audit releases.
- **What the runs show:** run 3's loop own time matches its A arm and run 1 (0.357 vs 0.367/0.361 ms). Run 2's loop increase therefore did not recur, and its cause is unknown. Run 3's per-group work fell by 0.23 ms/frame, giving about −0.24 ms/frame of LOD selection against both run 3's A arm and run 1's D arm.
- **Limits:** the evidence is one session with two arm pairs. A arms agree across runs (0.727–0.741 ms inclusive), but the D-versus-off comparison crosses sessions. A/D frame-time deltas are not compared across runs. The D-entry burst of about 116,700 `ForceLOD` calls is budgeted, but its frame-time cost during warm-up was not measured. A same-session D on/off comparison is still needed before changing the default.
- **Same-session on/off check.**
  - **Setup:** two matched benchmarks at the same pose (within millimetres) in one session: `runtime-20261030-122217` with forcing off and `runtime-20261030-122409` with forcing on. Each used 15 s arms, 5 s warm-up and one repeat, giving about 2,600 measured D frames and 1,700 A frames per run. About 116,000 groups were forced during the "on" D arms; they were released at the A transitions.
  - **D arms (off → on):** frame time p50 7.562 → 7.574 ms, mean 7.712 → 7.681 ms. Main-thread busy p50 7.110 → 6.972 ms. Render-thread p50 3.748 → 3.790 ms. Draw calls unchanged (about 2,650). `waitForPresentMs` p50 0.
  - **A arms (no forcing in either run):** frame p50 11.432 → 11.360 ms, main-thread busy p50 8.845 → 8.702 ms.
  - **Finding:** the main-thread reduction in D (−0.14 ms) matches the drift in A (−0.14 ms), so no forcing-specific main-thread or frame-time effect is visible. Frame time p50 did not change.
  - **Possible explanation (not measured):** the main thread may be waiting on jobs or the render thread, so the LOD time saved could be absorbed elsewhere.
  - **Verdict:** at this pose, the profiled LOD saving produced no measurable frame-time benefit. The setting stays default off.

### Disabled LOD groups follow-up (perf 3)

Native analysis (`artifacts/native-layout/lod-investigation.md`) found that `ForceLOD` still leaves the `CalculateLODMasks` parent-loop visit and, for perspective cameras, the group distance and square root computed before the forced-byte early return; its measured saving was only the inner early-out. Disabling a group swap-removes its slot (`RemoveLODGroup` `0x4FD550`, count decrement `0x4FD748`), motivating the opt-in `[Experiments] DisableHiddenLodGroups` ([architecture](architecture.md#disabled-lod-groups-experimental)).

**Same-session on/off (2026-10-31).** Both captures in D, one session, hand-walked Streets path in an empty raid at 3840x2160; the user reports being GPU-bound (~90%+ GPU usage). On: `runtime-20261031-012807-3735771` (8,661 frames, about 71 s). Off: `runtime-20261031-013016-0686251` (8,437 frames, about 71 s). The paths were matched only approximately by hand (start 0.45 m apart). One WPR capture, `ftc9.etl`, spans both; analysis in `artifacts/native-profile-ftc9/`.

| Main-thread native (ms/frame) | Off | On |
| --- | --- | --- |
| `Camera::PrepareLODCullingData` inclusive | 1.13 | 0.31 |
| `LODGroupManager::CalculateLODMask` exclusive | 0.72 | 0.19 |
| `LODGroupManager::CalculateLODMasks` exclusive | 0.49 | 0.11 |

Toggle natives (`RemoveLODGroup`, `RegisterCachedRenderers`, `UpdateLODGroupParameters`, `ClearCachedRenderers`) were each under 0.002 ms/frame.

| Frame (ms) | Off | On |
| --- | --- | --- |
| mean | 7.43 | 7.18 (−3.4%) |
| p50 | 7.31 | 7.11 |
| p99 | 9.27 | 8.69 |

Main-thread busy cycles fell about 9% (about 0.6 ms/frame); render and job threads were about unchanged; draw calls were unchanged. Because the user is GPU-bound, the frame gain is smaller than the main-thread gain.

**Churn (on capture):** 17,892 applies and 21,205 releases (at most 111 applies and 181 releases in one frame), 0 audit releases, 0 relinquishes. The on run had one 37 ms frame (main-thread CPU only about 11.7 ms of it); the off run's maximum was 12.4 ms. The cause is not attributed.

**Limits:** a single session and hand-walked, approximately matched paths; one GPU-bound machine; no repeats. The default switch on 2026-10-31 rests on the user's visual check reporting no issues, not on a recorded repeat measurement.

### Named managed methods (2026-10-30, `ftc4.etl`)

**Setup and resolution:** a Streets matched benchmark (one repeat of 15 s arms) captured with `cpu-sampling.wprp`. JIT addresses were resolved in the same live raid with **Actions → Resolve JIT addresses**: 2,379 of 2,472 addresses mapped, covering 96.1% of module-less main-thread leaf weight. Names cover the leaf method only (exclusive time); there are no managed call stacks. In this run, sampled main-thread time was about **9.4 ms/frame in A1 and 7.7 ms/frame in D1**.

**Top managed methods by exclusive main-thread time (A / D, ms/frame):**

| Method | A | D |
|---|---|---|
| `EFT.Interactive.LampSystem:UpdateComponent` | 0.084 | 0.069 |
| `ComponentSystem<T,TS>:Update` | 0.061 | 0.056 |
| `FuckThisCulling.NativeCullingManager:ApplyMirror` (with `StepCore`: this plugin's native CullingManager state-mirror loop) | 0.038 | 0.043 |
| `FuckThisCulling.NativeCullingManager:StepCore` | 0.029 | 0.028 |
| Harmony-patched `AmbientLight:DrawAnalyticSourceOptimized` (another mod's patch) | 0.034 | 0.036 |
| `EFT.Interactive.LampController:ManualUpdate` | 0.019 | 0.023 |
| `EFT.EnvironmentEffect.TriggerGroup:Check` | 0.018 | 0.019 |
| `AreaLight:PreCull` | 0.021 | 0.013 |

**Full breakdown:** pooled A/D sampled main-thread totals are **9.3237 / 7.7744 ms/frame** (1,672 / 2,505 measured frames). Covering 50% / 80% / 90% of all main-thread time takes **30 / 227 / 584 leaf rows in A** and **32 / 263 / 674 in D**; D has 2,209 distinct leaf rows, with 2.3592 ms/frame (30.35%) below 0.01 ms/frame each. Below PlayerLoop/dispatch, the largest inclusive branches are PlayerRender **5.2315 / 4.2086**, Script Update **1.2879 / 1.0889**, Script LateUpdate **1.0775 / 0.9522**, and navigation **0.6927 / 0.5739 ms/frame** (A / D). These branches include native/runtime/callback work, not only managed leaves. Unity native leaf time totals **5.9470 / 4.8104 ms/frame**, including rendering/culling **3.9660 / 3.1323** and navigation **0.6928 / 0.5751**.

See `artifacts/main-thread-breakdown/ftc4-full/breakdown.md` for reconciliation, coverage and the native-by-phase partition; `leaf-all.csv`, `calltree.{md,csv}` and `phase-top.md` in that directory retain the complete leaf list, inclusive tree and per-phase top 25 plus remainders. The earlier named-leaf tables remain in `artifacts/main-thread-breakdown/ftc4-named/managed-methods.{csv,md}`. Generate the full report with `--full-breakdown --phases tests/analysis/NativeProfile/phases.json --benchmark <runtime.csv>` and optional `--jit-symbols <symbols.tsv>`; unresolved managed leaves remain explicitly unnamed.



## Draw-call A/D results and census deltas (2026-10-29)

Moved from `docs/draw-call-investigation.md`. Measured per-row observations, not a general performance guarantee.

## In-game matched A/D results (2026-10-29)

Matched **Matched A/D benchmark** runs (arm order A1,D1,D2,A2,A3,D3,D4,A4; 30 s arms with 5 s warm-up unless stated; warm-up rows excluded) analysed with `CompareBenchmark.py`. Values are pooled per-frame medians per mode. In every run all four adjacent A/D pairs agreed in direction; 90% bootstrap intervals of the D−A median were at most about 0.6 ms wide for frame time and about 1.1 ms wide for whole-process CPU. CPU times are busy cycles from `QueryThreadCycleTime`/`QueryProcessCycleTime` converted at the nominal 4.2 GHz TSC: not wall time; the main thread includes plugin overhead; whole-process sums all threads (job workers, driver, other plugins) and is not frame time. Machine: RTX 4090, 32 logical processors, 3840×2160 output, 2560×1440 internal, unscoped FPS view unless stated. Each row is one pose in one session; poses and settings differ between rows, so compare A with D within a row, not rows with each other.

| Map, D configuration | Draw calls A→D | SetPass A→D | Main thread ms A→D | Render thread ms A→D | Job workers ms A→D | Whole process ms A→D | Frame ms A→D (p99) |
|---|---|---|---|---|---|---|---|
| Customs, `DepthBias=1E-08`, no cap, 60 s arms | 6,423→2,935 | 2,768→1,575 | 5.49→4.62 | 5.46→4.27 | 12.89→9.35 | 28.98→23.38 (−19%) | 7.62→7.08 (11.43→7.79) |
| Customs, `DepthBiasMaxMetres=0.5` | 6,397→2,947 | 2,733→1,583 | 5.73→4.77 | 5.58→4.52 | 13.25→9.56 | 29.87→23.98 (−20%) | 7.78→7.08 (11.75→8.38) |
| Customs, cap + `OrientedBounds` (overlay and GPU timestamps on in both arms) | 6,456→2,902 | 2,819→1,608 | 5.89→4.86 | 5.66→4.37 | 13.51→9.33 | 30.32→23.63 (−22%) | 7.96→7.05 (12.28→7.85) |
| Customs, cap + oriented + `DecalVisibleSharePercent=100` | 6,429→2,532 | 2,786→1,534 | 5.77→4.78 | 5.68→4.44 | 13.04→9.10 | 29.81→23.50 (−21%) | 8.09→7.50 (11.68→8.14) |
| Streets, cap + oriented + decals 50%, `QueryCadence=EveryFrame` | 5,492→2,535 | 4,078→1,807 | 8.69→7.52 | 7.52→3.66 | 19.23→12.34 | 43.15→27.67 (−36%) | 10.86→7.72 (14.27→10.14) |

- **Customs is GPU-bound in D:** the render thread is busy about 4.4 ms of a 7.5 ms frame and waits about 1.2 ms for present, so most of the ~6 ms whole-process CPU saving becomes idle time; frame time improves 0.5–0.9 ms, mostly in the tail (p99 −3.5 to −4.4 ms).
- **Streets is CPU-bound in D:** wait-for-present drops from 1.78 ms in A to ≈0 in D and the main thread is busy 7.5 of 7.7 ms; frame time improves 3.14 ms (−29%). PC never culls Streets' forward-rendered windows; D's census at that pose set 8,649 instead of 15,523 window renderers to draw (estimated window draws 985→81), and about 40% of D's extra hides beyond PC there came from the approximate tiny-detail policies (`MaximumBoundsDiameterPixels=16`).
- **Earlier scoped Customs run** (35° FOV, before thread-cycle recording): draw calls 6,817→6,146, SetPass 3,360→2,799, frame 9.12→9.09 ms; GPU-bound, CPU not measurable then.

### Census deltas per change (same session and pose, D only)

| Change | Effect at one unscoped Customs pose |
|---|---|
| `DepthBiasMaxMetres` 0 → 0.5 | 444 more renderers hidden (median 204 m, 2 under 50 m), 12 newly drawn; estimated draws 3,967→3,311 (−17%) |
| `OrientedBounds` off → on | 99 more hidden (median 300 m), 6 newly drawn; estimated draws 3,324→3,199 (−3.8%); 154,355 oriented / 18,891 fallback boxes |
| Sub-box occlusion (removed) | estimated draws 3,171→3,130 (−1.3%); not worth the GPU and compile cost |
| General visible-share 5% (removed) | net loss: 71 large occluders hidden exposed 575 objects behind them; estimated draws 3,341→3,902 (+17%) |
| `DecalVisibleSharePercent` 0 → 50 | 185 more decals hidden (median 343 m), 8 newly drawn (snapshot noise); estimated draws 3,207→3,003 (−6.4%); no visible difference reported |

With every strict-proof change applied, about 180 far static renderers that PC hides remain drawn in D at that pose; an every-frame census showed them consumed as genuinely visible (state 0) through gaps in railings, foliage and vehicles.

## Fixture run records (moved from development.md)

The historical 0.1.36 pre-migration baseline ran 33 retained fixtures successfully, had one stale identity assertion failure (`StagedRuntimeGpuFixture`), and could not run nine retained fixtures under its no-Play/no-asset-mutation policy. The old CSV-column fixture, old fixed-bounds audit fixture and installed-0.1.20 comparison are not active regressions. Do not alter current runtime behavior to satisfy those stale contracts.

Migration verification of 0.2.0 (Editor fixtures, paused Edit mode, 2026-10-28): all 34 `safe` fixtures PASS (including `StagedRuntimeGpuFixture`, which now reaches its GPU checks) and all 5 `asset` fixtures PASS. `RuntimeMetricsEngineFixture -Baseline <0.1.36 TarkovHiZCulling.dll>` PASS, i.e. identical culling outcome traces between the research 0.1.36 image and 0.2.0. The 4 `playmode` fixtures were not run (they need an Editor-hosted raid with a native `CullingManager`). None of this is live in-game validation.

LOD-group ownership and retained unclaimed details (2026-10-29): all 38 `safe` fixtures PASS in paused Edit mode; all 4 `playmode` fixtures PASS in an Editor-hosted Customs raid (SPT backend, native `CullingManager`, no bots). In that raid D retained 459 unclaimed desired-hidden details (`fail-open=none`) and the A transition restored all 459 baselines with zero flag mismatches. The reconstructed Customs raid had no `AutocullLODGroupCell` entries, so positive LOD-group ownership is covered only by `PcLodGroupOwnershipFixture`, not by a native raid. `asset` fixtures (including `ColdRecoveryFixture`) were not rerun. None of this is live in-game validation.

0.4.0 cleanup (2026-11-02): baseline `6376821` ran all 52 `safe` fixtures PASS in paused Edit mode. After the 0.4.0 code cleanup (staged/ranged, CPU change-detection, ShadowExperiment and OpticDepthProbe fixtures removed) all 48 `safe` fixtures PASS and the unit harness reports `UNIT_TESTS_PASS`. All 4 `playmode` fixtures PASS in an Editor-hosted Customs raid (no bots); `PcLightChunkedFixture` passed after correcting its unvisited-component index for EFT's reverse disable walk (the check added on 2026-10-30 had not run in a raid before). The real `Plugin.Awake` against a seeded cfg removed every listed obsolete key, reset `KeepAllResearchGeometryVisible` to false, wrote `OffscreenBehindHides = true` for a cfg without that key, and listed categories `1.`–`6.`, `9.` in order. `asset` fixtures were not run. None of this is live in-game validation.

Style normalization (2026-11-04): `src/FuckThisCulling` brought to the repo code style. Every type and non-private member has `///` docs, larger files use topical `#region` groups instead of `// ---` separators, and safe `dotnet format style` fixes were applied (braces on multi-line bodies, target-typed `new`, collection expressions, type/constant patterns). Null-check rewrites (IDE0031/IDE0041/IDE0270) were skipped on purpose because of `UnityEngine.Object` null semantics. `TestHost` moved to `Engine/TestHost.cs`. A comment-stripped comparison against the formatted baseline showed no code-line changes; the only differences were relocated methods and enum value lists split one per line. Release build and doc-generation build are clean, the unit harness reports `UNIT_TESTS_PASS`, and all 50 `safe` fixtures PASS in paused Edit mode (`RefactorEquivalenceFixture` and `RuntimeMetricsEngineFixture` with `-Baseline artifacts/baseline/aac2d6a/FuckThisCulling.dll`). No raid or in-game check was run.

Native-call reduction (2026-11-04, 0.4.1 working tree): `PcGeometryGate.SceneObject` and `MapComponent` do one native scene lookup instead of two or three (an Editor probe on Unity 2022.3.43f1 showed `Scene.isLoaded` is false for default, invented and closed-scene handles, so the `IsValid()` check was redundant). Other repeated native reads were also collapsed where the result is provably the same: `Time.frameCount`/`unscaledTime`, `transform`, `SystemInfo.usesReversedZBuffer` (now `ShaderIds.ReversedZ`), renderer flags, material shader/name, the walker's per-transform player check and a second bounds read for freshly built prepared candidates. The single deliberate difference is that `DetailPixelSpace` caches the gameplay camera's `SSAA` component per camera instance (`SSAA.GetOutputWidth/Height` returns `Screen.width/height` in this build), so an `SSAA` added later to the same camera is not seen. Release build clean; all 50 `safe` fixtures PASS in paused Edit mode (the equivalence pair with `-Baseline artifacts/baseline/aac2d6a/FuckThisCulling.dll`). No profiler measurement, raid or in-game check.

## Near-occluder ignore: hidden-only hold (2026-11-04)

Observation (user report plus census evidence): with `[Near occluders] IgnoreDepthMetres` > 0, approaching a door, aiming with an optic or swerving revealed masses of hidden renderers at once, after which culling slowly rebuilt. A scoped census had **16.4k state-0 visible lanes inside the 33% centre rect against 4.4k unscoped** at the same spot; most of the extra lanes were hidden again (state 1) once unscoped.

Cause: the near-ignore box replaced every sample nearer than `IgnoreDepthMetres` inside the centre rect with far depth **for every lane**, so a near world occluder (door, wall, scope housing) became see-through and immediately revealed everything the engine currently hid behind it. The actor mask had already been given the hidden-only hold for the same weakness (2026-11-02); the near ignore had not.

Change: the near ignore now shares the actor mask's hidden-only hold. With `ActorChain=1` a near-ignored pixel is stored flagged (float sign bit) with its own real, already near, raw depth instead of far; an actor-mask pixel still stores the near depth and wins over the near ignore. A lane with `HeldMask` hidden bit 1 (`gHoldLane`) reads the stored depth, so a near occluder can no longer reveal it, while every other lane reads a flagged cell as far (the former pyramid exactly), so near-ignored pixels still never help prove a new hide. `LoadFullDepth` returns the stored magnitude for a flagged snapshot value instead of assuming the near depth. `ActorChain` is now decided in one place, `ActorMask.BindActorMask`: 1 when a mask is bound or `NearOccluderIgnore.BindNearIgnore` returned true for the FPS build, 0 otherwise; the optic dispatches stay `ActorChain=0` with the ignore off, and `ActorChain=0` stays bit-identical to the former behaviour. `HeldMask` needed no change (it is synced and uploaded independent of `IgnoreActors`). Config keys and defaults are unchanged; only the `IgnoreDepthMetres` description changed. `ActorMaskGpuFixture` gained near-ignore hold scenarios (no mask, `IgnoreActors=0`, `ActorChain=1`) for the flagged pyramid, the live `FullDepth` and a flagged snapshot, with `ActorChain` 0 controls.

Status: Release build clean; bundle rebuilt (`FTC_BUNDLE_PASS`, Unity 2022.3.43f1, D3D11). Paused Edit-mode `safe` suite: 48 of 50 PASS, including `ActorMaskGpuFixture` (264 checks / 58 readbacks with the new near-ignore hold scenarios) and `NearIgnoreGpuFixture`. `RuntimeMetricsEngineFixture` passes with `-Baseline artifacts/baseline/aac2d6a/FuckThisCulling.dll`; without it, it fails as in every full run since 2026-11-03. `RefactorEquivalenceFixture` (with that baseline) fails only on the intentionally changed `Near occluders/IgnoreDepthMetres` description. **Unverified in game.**

## Near-occluder ignore: range cap and optic exclusion (2026-11-04)

Observation: the plain near ignore (a near pixel replaced by far depth) was added for a strafe-peek flicker at a Customs dorms doorway: corridor walls 15–25 m behind a near doorframe were hidden by the frame and revealed late, showing sky. Treating the frame as infinitely far fixed that, but it revealed everything behind any near wall, door or scope housing up to the far plane, producing mass reveals and a slow rebuild (the census of the previous entry: 16.4k state-0 lanes inside the 33% rect against 4.4k unscoped). Census of the excess reveals: almost all were 50 m or more away; none were under 25 m.

Superseded attempt: the hidden-only hold for near pixels (previous entry) was reverted before shipping. It is not in the tree; this entry replaces its approach.

Change (user-approved design): a near-ignored pixel, with exactly the former predicate (valid depth, inside the rect, nearer than `IgnoreDepthMetres`), now reads as the raw depth of `[Near occluders] IgnoreRangeMetres` of linear view depth (new live setting, 10–50 m, default 30) instead of far. The conversion is the same `DepthProjection` formula and validation as the threshold (reversed-Z aware; a range not farther than the threshold, a nonfinite or degenerate projection disables the feature for the dispatch). Pixels that are not near-ignored are untouched, so nothing changes without a near occluder in the box. The shader scalar `NearIgnoreRangeRawDepth` is bound with the other near-ignore scalars on every dispatch (zero when disabled). The corridor walls 15–25 m behind a door frame stay revealed (they are nearer than 30 m), while objects behind the frame beyond the range stay hidden. The actor mask is still applied after the near ignore and wins, so actor pixels and the hidden-only hold behave exactly as before.

Optics: the FPS dispatch binds the near ignore disabled while the optic is live (`OpticView.Live`, the flag behind reveal-only FPS packets and the optic merge); the scope and weapon are covered by the hands stencil through `IgnoreActors`. `VisibilityEngine.PreCull` runs `ObserveOpticLive` before the same camera's `PreRender` records the query, and the optic renders before the FPS camera, so the flag is same-frame. Leaving ADS re-enables the ignore on the next dispatch, not after the 0.4 s exit hold.

Status: Release build clean; bundle rebuilt (`FTC_BUNDLE_PASS`, Unity 2022.3.43f1, D3D11). Paused Edit-mode `safe` suite with `-Baseline artifacts/baseline/aac2d6a/FuckThisCulling.dll`: 49 of 50 PASS, including `NearIgnoreGpuFixture` (234 checks / 38 readbacks) and `ActorMaskGpuFixture` (208 checks / 48 readbacks). `RefactorEquivalenceFixture` fails only because `Near occluders|IgnoreRangeMetres` is new relative to its frozen baseline. Installed as `FuckThisCulling-0.4.1-SPT4.1-ff7baf1a03dd`. **Unverified in game.**

First in-game test (user, 2026-11-04, same build): churn clearly reduced; the Customs dorms corridor flicker needed a range of about 40–50 m, so 30 m was too short. Default raised to **50 m** and the range widened to **10–100 m** (unshipped key, so no saved values are affected beyond the tester's own cfg, which already holds 50).

## Optic margin ring: hold only (2026-11-04)

Observation: a scoped census showed **24.4k state-0 / reason-34 lanes** (the ring's reveal fallback) covering most of the screen after the eye moved more than 1.5 m (`MotionToleranceMetres`) from the scope-in position. Inside the optic margin cone, an FPS-occluded box the optic reported outside was held (state 3 / reason 34) only while the FPS query position stayed within that distance of the position captured at scope-in; beyond it the lane became a reveal (state 0 / reason 34).

Rationale (user decision): with the actor mask (`IgnoreActors`, always intended on) the reveal fallback is obsolete. FPS occlusion that remains inside the cone is either real world geometry or the actor hold, so revealing it after motion only produced the mass reveals. Correctness 3 (optic depth source) is already resolved (see above), so the optic merge needs no extra distrust of FPS depth here.

Change: `MergeOptic` always emits state 3 / reason 34 for an FPS-occluded lane the optic reports outside inside the margin cone. The `OpticRingHold` shader scalar, its `ShaderIds` entry and binding, `OpticView._opticRingAnchor` / `_opticRingAnchorValid` (including the capture on the rising optic edge) and the `OpticRingHoldMerges` / `OpticRingRevealMerges` counters (no readers outside `OpticView`; no CSV, census or benchmark column carried them) are removed. The margin is now 1.15x the optic FOV half-angle capped at 75°; the `OpticLensMarginScale` widening by the `OpticSight.LensRenderer` footprint is removed. The cone geometry (eye = gameplay camera position, optic rotation), FPS-only packets staying reveal-only while the optic is live, reason 35 for an invalid optic source, the FPS byte kept when both views report outside, and `IgnoreActors` are unchanged. Reason 34 and every other raw reason code keep their numbers; reason 34 is now state 3 only. `ExactRefinementGpuFixture` runs one ring merge per Z convention instead of a hold/reveal pair (206 checks / 46 callbacks); `OpticCameraCpuFixture`'s consumer-side restore case now uses an optic-visible 0/24 byte instead of the no-longer-produced 0/34.

Status: Release build clean; bundle rebuilt (`FTC_BUNDLE_PASS`). Paused Edit-mode `safe` suite with the aac2d6a baseline: 49 of 50 PASS, including `ExactRefinementGpuFixture` (206 checks / 46 callbacks), `OpticCameraCpuFixture`, `DecalVisibleShareGpuFixture` and `OrientedBoundsGpuFixture`; `RefactorEquivalenceFixture` fails only on the new `IgnoreRangeMetres` key. Installed as `FuckThisCulling-0.4.1-SPT4.1-97b2b5a12556`. **Unverified in game.**

`RefactorEquivalenceFixture` removed (2026-11-04, user decision): the refactor it guarded is complete, and its frozen aac2d6a settings/behaviour comparison now only flagged intended changes (the new `IgnoreRangeMetres` key). The `artifacts/baseline/aac2d6a` folder stays for `RuntimeMetricsEngineFixture` and the perf snippets. The `safe` group is now 49 fixtures.
