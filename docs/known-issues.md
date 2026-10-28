# Known issues and validation gaps

This is an evidence-status list, not a promise that every experimental path is safe. Current behavior is in [architecture](architecture.md); historical measurements are in [history](history.md). Sources are the legacy research README's **“Open points (as of 0.1.36)”** and release sections, plus the explicitly versioned CPU audit/follow-up and Findings documents listed in history. Old measurements do not become 0.2.0 measurements after renaming.

## Confirmed bugs

### Avoidable startup step-B rework

The research open-points record reports `PerfectCullingCrossSceneSampler: FPS Camera.Start` being treated as a map-topology change, redoing gate topology during step B (about **+2.3 s in that last recorded startup workload**). A camera-layout restart can also redo the GPU phase. The current lifecycle/topology refresh path still exists; no completed fix or new timing is documented. Eliminate false invalidation only with proof that genuinely changed PC membership/camera resources remain refreshed.

### Confirmed limitations, not new regressions

- **Startup blocks the main thread.** Production has blocking steps A (map), B (loot/registration/GPU) and C (countdown handoff/commit), not frame-budgeted loading coroutines. The legacy README 0.1.36 open-points section quotes “last live” Streets startup values of A **5.4–5.8 s**, B **1.6–5.0 s**, C **~1.6 s**, with seed reconciliation **~0.8 s** and pause/drain **~0.3 s**. These are retained observations with differing startup generations, **not freshly measured 0.1.36/0.2.0 costs**. Enabling during a raid can therefore hitch substantially.
- **Late arbitrary renderers are not universally discovered.** Loot/door/window/native lifecycle hooks cover recognized families; an unrelated renderer created after the map walk has no universal rescan guarantee. Objects lacking a safe ownership/driver contract stay visible. Fixed-capacity overflow fails open.
- **Unannounced static mutation detection is slow.** The incremental static backstop visits up to 64 positions each 0.25 s; it is not prompt arbitrary-movement tracking for a several-hundred-thousand-entry registry. Query scheduling can delay it further. Native lifecycle/version invalidations are the primary safety path.
- **Unsupported-driver recovery is intentionally delayed.** Nominal 10 s sweep +10 s pause is not a maximum latency: shared count/time budgets, new cohort membership and overrun can extend it. Entries remain visible while waiting, potentially keeping linked shadow groups drawing.
- **Default culling is approximate.** Tiny bounds/visible holes, distance-only small objects and the 3 m small-shadow threshold may remove visible details or shadows. This is an explicit tuned policy, not an outstanding strict-occlusion bug. Select conservative detail mode, disable distance-only culling, and use a zero shadow-size threshold when investigating strict behavior.
- **Scope/backend boundary:** D3D11 compute/async readback and the perspective deferred FPS camera are required. Players, bots, held gear, procedural glass and unsupported drivers are deliberately outside Hi-Z suppression; native systems still own them.

## Partially verified

| Integration | What exists / what is still missing |
| --- | --- |
| **Bot/player dynamic-grid integration (0.1.35)** | Source/decompiler evidence identifies the old grid-freeze cause; native fixture exercises PC jobs/eligibility with static writers suppressed. **Live FPS with bots, distant-bot occlusion, moving across cells, and PC refresh after D→A remain unverified.** The reported 0.1.34 Streets observation (~55 fps vanilla vs ~40 Hi-Z with bots) predates this fix; do not claim that loss still exists or that recovery was measured. Hi-Z itself never culls bots/players. |
| **Desired visibility seed (0.1.36)** | Real packed/zlib decode, desired hide/reveal/shared-OR, readiness rejection/fallback, suppressed-writer callback and exact restore are fixture-covered historically. **Live `source=pc-desired` rate, five-second applied-flags fallback frequency, actual hidden count and countdown cost remain unverified.** The old half-applied-flags defect is fixed in implementation, not listed as still broken. |
| **Startup reveal and countdown handoff** | The first-cohort reveal defect was fixed in 0.1.30; later preparation/journaling/blocking changes replace earlier restart/budgeted paths. Live spawn-area building visibility, countdown completion and Fika/mutation-heavy startup behavior need current-version exercise. Old removed budget keys are not a tuning solution. |
| **Native lights / Cardinal chandelier** | 0.1.26 snapshots/releases baked native-light eligibility after worker drain; fixture/native component state was verified. **Far A→D→return to the room→A illumination and mesh correctness remain visually unaccepted.** The old stuck-off eligibility mechanism is fixed, not an open bug. Restoring illumination can legitimately add native CPU/GPU work outside Hi-Z spans. |
| **Staged queries** | GPU/native/range parity and true source-age bookkeeping are covered by fixtures. A user reported every-other-frame spikes with the earlier N2 path; current complete-game smoothing and visual acceptance are unmeasured. Lower per-cohort decode cost does not prove lower total frame cost. |
| **Cold recovery / BTR** | Paced unsupported/shadow-linked recovery is implemented (0.1.24/0.1.27). Historical synthetic visit/callback savings are not live savings. A live N3 D run should check recovery fairness, BTR fast-lane population, and shadow dependencies without reintroducing polling of every hidden object. |
| **Jitter and stability** | Native-cycle coverage and tiny-hole memory exist. Earlier stationary Editor and client traces demonstrate raw classification churn, but do not uniquely apportion current DLSS residual flips among raster jitter, foliage/deformation and changing occluders. The old TAA-only explanation was too strong. |

## Untested edge cases

- **Secondary cameras/scopes/reflections:** overlapping Game-camera masks can restore the whole owned population before that camera renders; later FPS renders reapply valid desired state. Current visual correctness and cost under frequent optic/auxiliary renders are incompletely exercised. Located historical motion captures had no such restores; do not invent a measured spike.
- **Shadows:** offscreen casters can affect visible receivers. PC and sibling shadow-LOD inheritance is structurally conservative, not proof of all map shadow correctness. The manual 0.1.32 shadow-cost experiment (off / All / off / outside-frustum / off) still has no accepted live result. It is a visual-breaking upper bound, not a safe default optimization.
- **Late-renderer reserve:** the promoted `DynamicRendererReserve=2086` is substantially smaller than the old research default. It **may** be too small for some raids; no measured shortage is supplied. Overflow objects remain visible; measure membership/fail-open counts before increasing or redesigning capacity.
- **Lifecycle diversity:** live loot pickup/drop/pool reuse, moving platforms, window damage/procedural submission, door sync, reparent/destruction and competing mods need continued raid coverage. Isolated fixtures do not reproduce every native scheduling order.
- **Editor coverage gaps:** the four `playmode` fixtures (`PcDesiredSeed`, `PcDynamicGrid`, `PcLightChunked`, `PcLightHandoff`) need an already-paused Editor-hosted raid with a native `CullingManager` and were not run for 0.1.36 or 0.2.0. Their Perfect Culling seed/grid/light handover paths are therefore covered only by source review and historical runs. The asset-mutating group passed for 0.2.0.
- **Stale/removed historical fixtures:** `StagedBenchmarkCsvFixture` had an old CSV-column assertion, `CoverageSafetyCpuFixture` an obsolete fixed-bounds assumption, and `ColdUnsupportedAuditFixture` required an installed 0.1.20 binary. They were intentionally not migrated as active regressions. Their old failures are not current product bugs. `StagedRuntimeGpuFixture`'s stale 0.1.22 identity guard was replaced by a version self-consistency check; it passes on 0.2.0.
- **Overall benefit:** there is no matched current-version A/D whole-frame or presentation-time result establishing replacement performance. The historical 0.1.20 Streets A/D pair used approximate routes and cannot establish a causal win. No fresh native-light, shadow, seed or bot fix may be called performance-positive merely because a fixture passes.

## Potential optimizations

These are candidates, not commitments or permission to broaden scope:

1. **Reduce proven startup work:** avoid false step-B topology invalidation, repeated component/material/owner queries, unnecessary gate copies and seed membership probes. Preserve mutation journaling, valid camera refresh, complete baseline snapshots and cancellation restoration. Profile actual phases before editing.
2. **Measure current CPU tails first.** The 0.1.19 audit was an older snapshot; backoff, staging and cold recovery have since landed. The 0.1.20 Streets D capture measured 0.338 ms/frame core mean (overlay on, EveryFrame, GPU masks), not current N3 tuned performance. Action/native-write spikes mattered more than a generic packed scan in that workload.
3. **Keep diagnostics off for minimum overhead.** Overlay refresh/repaint and capture observation are separate work. Disabling them is a measurement condition, not proof of an improved culling algorithm.
4. **Sparse invalidation and bounded nonurgent work:** reduce repeated metadata/native reads only where a measured bottleneck and trustworthy invalidation contract exist. Do not cache mutable native bounds/status indiscriminately, delay urgent reveals, or add recurring full-registry sweeps.
5. **Readback storage or further GPU compaction:** possible small component savings remain unproven against lifetime/chain-repair complexity. Existing sparse masks already remove most unchanged CPU decoding in the historical workload. Do not replace ownership/confirmation with a new GPU protocol without a demonstrated need.
6. **Secondary-camera churn:** optimize only after a current trace shows material restore/reapply cost; correctness-first restoration cannot simply be skipped.

## Speculative ideas

- “Hi-Z should always beat baked visibility” is a hypothesis, not evidence. GPU depth testing adds recurring producer/consumer work even at a stationary camera; PC can reuse a cell lookup.
- Expected countdown hidden counts (for example, roughly 300k details inferred from an old 326k-detail map) are **not** a measured desired-seed result.
- More aggressive shadow removal may offer headroom, but `isVisible` census counts include other cameras/shadow passes and are not saved draw calls or frame time.
- Larger cadence values are not automatically cheaper: source age, confirmation coverage and the six-frame age limit must be redesigned/validated together. Current choices stop at N4.
- CPU BVHs/octrees, CPU mesh extraction, extra baking and indirect-renderer conversion are not justified by current evidence. The accepted design uses a flat bounds registry and existing depth; introduce a new spatial/ownership system only with a measured necessity and explicit tradeoff.

Fixed historical bugs are described in [history](history.md) only as fixes. A missing live acceptance test is a validation gap, not grounds to reassert the old defect as current behavior.
