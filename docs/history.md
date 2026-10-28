# Research history — historical evidence, not current behavior

This consolidates the research that led to FuckThisCulling 0.2.0. **Use [architecture](architecture.md) for current code and [known issues](known-issues.md) for open validation.** Old defaults, mode menus, hotkeys, paths and startup budgets below are historical; they are not instructions for today's build.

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

0.1.30 spread preliminary work across frames but still had a measured Streets activation frame of **3.5–4.6 s**. 0.1.31/0.1.32 logs showed preparation **7.9–11.4 s** distributed over thousands of frames and handoff **~1.4 s** over hundreds, often finishing too late. 0.1.34 replaced that budgeted architecture with blocking A/B/C and journals to avoid repeated full restarts. The 0.1.36 open-points “last live” blocking values are quoted, with their evidence boundary, in [known issues](known-issues.md). Removed `Startup/*BudgetMs` settings do not apply now.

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
