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
