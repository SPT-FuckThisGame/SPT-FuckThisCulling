# Performance and correctness opportunities handoff (2026-10-30)

Goal: list candidate changes that could improve frame time or visual correctness, so they can be checked and measured independently. Candidate descriptions below are hypotheses unless qualified by the evidence gates and measured results. Expected gains remain guesses until matched A/D whole-frame measurement shows them (see `AGENTS.md`, "Tests, measurement and deployment").

## Fixed engine build

The target engine never changes. The installed `UnityPlayer.dll` has PDB ID `BD9605D7A8BC4F21AF766D4707334ADC1` (RSDS GUID + age, Unity 2022.3.43f1). That makes it a one-time cost to reverse-engineer this exact binary:

- Unity's public symbol file for this build gives function names and RVAs. Disassembly gives struct layouts and what each setter actually does.
- Any native read or write must still check the PDB ID and expected bytes first, and fail open if they differ.
- Native pointers still need lifetime checks: objects get destroyed, and manager arrays move when they grow or when entries are removed.
- No Unity native calls from worker threads.

## Performance candidates

Ordered by expected value against effort. Steps 1 and 5 gate the rest.

1. **Write hide flags directly in native memory.**
   - Today hides and reveals go through the managed `Renderer.forceRenderingOff` / `shadowCastingMode` setters. Each one is a managed→native call.
   - Candidate layout: `forceRenderingOff` at renderer `+0x140`. Verify this against the PDB and the setter's disassembly.
   - If the setter only stores the flag (no scene dirtying, callbacks or other side effects), a direct write could cut main-thread cost during hide/reveal bursts. Do the same check for `shadowCastingMode`.
   - Measure: main-thread apply time during bursts, then matched A/D frames.
2. **Read Unity's visibility state directly for diagnostics.**
   - Candidate layout: renderer `isVisible` = `+0x128 & 0x1000`, valid when the scene handle at `+0x168` is not `-1`. Each scene holds 24-byte entries at `+0x88` and one visibility byte per entry at `+0xc8`.
   - This could make the `isVisible` census and benchmark observers much cheaper, and show per-pass selection.
   - Use it for diagnostics and scheduling hints only. It is last-frame, per-pass data and reacts to our own hides, so it must never count as evidence for a hide.
3. **Skip LOD work for groups we fully hide.**
   - Unity's `LODGroupManager::CalculateLODMasks` works out every LOD group's level for every camera each frame. The per-group step returns early when the group's forced-level byte is set.
   - Forcing a fully hidden group to an unused level (7) would draw nothing for that group. The loop still visits forced groups, so the full saving may also need a loop-level change; measure first.
   - Candidate layout: global LOD manager pointer at RVA `0x1CF96A0`; slots at manager `+0x8` (count at `+0x18`), each `0x68` bytes, with the back-pointer to the group at `+0x58` and the forced mask at `+0x60`; the group's slot index is at `LODGroup+0x70`.
   - Conflicts with current policy: it also removes shadows, so it only fits groups whose shadows we already drop. It must be reconciled with PreserveShadows, shadow-proxy inheritance and the rule that we don't own Unity LODs.
   - Restore must clear only a byte we set, and re-check the slot's back-pointer before every write.
   - Likely the largest single gain, and the highest risk. Needs matched A/D proof.
4. **Engine loop speedups that don't change what's drawn.**
   - Two native loops may be worth optimizing in place:
     - the post-culling scan of the scene visibility byte array (`SceneAfterCullingOutputReady`);
     - the per-frame walk over all lights that only sizes buffers.
   - Only pursue these if step 5 shows they cost real time in our frames. Rendered output, call order and fallbacks must stay identical, and patches must verify their bytes and restore only if the jump is still ours.
5. **Profile native code by function name (do this first).**
   - Use the public PDB to attribute native time in matched A/D captures to named Unity functions (culling, LOD, scene visibility, light setup).
   - This decides whether steps 3 and 4 are worth doing, and gives a baseline for every other item.
6. **Pace startup work by measured cost.**
   - Admit startup preparation work by a smoothed estimate of each item's cost against a frame budget, instead of a fixed count. Always admit at least one item per frame.
   - Profile per-item cost first. Never delay safety reveals, and keep the atomic handoff unchanged.

## Correctness candidates

1. **One-sided motion margin in the Hi-Z test.**
   - Today old or moving samples can reveal but cannot create hides.
   - Alternative: grow the projected test rectangle only on the side where nearer cover can slide off the object. Scale the growth by eye velocity, sample age, and the depth gap between cover and object, with a cap. Forward motion widens the side facing the screen centre.
   - The margin may only make a hide proof stricter. Age, pose and jitter checks stay, and uncertain results still reveal immediately.
   - Expected effect: earlier reveals at moving edges (corner peeks, sprinting, leaning). It may also let more moving samples prove hides, which would help performance too.
   - Targets: box projection in `assets/Visibility.compute`; pose and cadence inputs from `VisibilityEngine.cs` and `StagedQueries.cs`.
   - Measure: reveal latency and missed pixels in scripted motion, GPU time, matched A/D frames.
   - **Attempted in 0.3.0 and removed (kata `h9wb`):** the FPS lean margin (reason 41, `[Motion anticipation] LeanMarginMaxPercent`) was taken out; its in-game cost and benefit were never measured. **Still open:** the velocity-scaled one-sided parallax margin (scaled by eye velocity, sample age and the cover/object depth gap), strafe/sprint onset, and the one-sided direction.
2. **Optic turn anticipation.**
   - Add a keep-visible region on the side the optic is turning towards, sized by measured angular velocity with a cap (around 0.1 s or 30° of lead), on top of the existing margin ring.
   - Keep the ring anchoring, and keep the rule that only merged FPS+optic packets create hides.
   - Targets: `OpticCamera.cs` margins and the optic merge in `Visibility.compute`.
   - Measure: pop-in during fast scoped sweeps and reversals, optic GPU cost.
   - **Attempted in 0.3.0 and removed (kata `h9wb`):** the FPS turn lead (reason 42, `[Motion anticipation] TurnLeadMaxDegrees`) was taken out. Its first reveal-only version ratcheted hidden off-screen renderers visible on every turn, and the PC-handoff version was removed with the rest of the motion-anticipation code. **Still open:** optic-specific turn anticipation (the keep-visible region in the optic margin/merge).
3. **Check where the optic depth actually comes from.**
   - The current check compares dimensions only, so a wrong depth buffer of the same size would pass.
   - Confirm per camera, in a diagnostic-only capture, that the optic `ResolvedDepth` really holds the optic's own current depth across ADS and zoom. The optic render target is fixed at 1024x1024, so screen-resolution changes are not a depth-source criterion. See the resolved depth-source evidence below; other optic visual validation remains open.
4. **Fast tests outside Unity.**
   - Link the Unity-free `VisibilityDeltaCache` code into a .NET console test. Compare packed-mask tails, sparse vs dense results and predecessor gaps against a simple reference, over randomized sequences.
   - These add to the Editor fixtures (for example `GpuChangeChainCpuFixture`); they don't replace them.

## Suggested order

1. Read-only disassembly against the public PDB to confirm the layouts and setter side effects behind performance items 1–3.
2. Native profile of matched A/D captures (performance item 5).
3. In-game moving-edge, scope-sweep and optic-depth-source measurements (correctness items 1–3). This needs explicit authorization to run the game.
4. Implement only the items those measurements justify, one at a time, each with matched A/D evidence.

## Corrections from current source

- Startup preparation has no fixed per-frame item count. `Plugin.AdvancePreparation` calls `preparation.Advance(double.PositiveInfinity)` in two deliberately blocking Updates (step A, then step B). Performance item 6 is therefore about where those blocking steps fall, not about tuning a count.
- `Benchmark` never reads `Renderer.isVisible`. The only reader is the on-demand census (`CullingCensus.cs`), so performance item 2 can only make that census cheaper.
- No code reads UnityPlayer memory or checks its PDB identity. The layout claims in performance items 1–4 are checked read-only in [unityplayer-layout.md](unityplayer-layout.md).

## Evidence gates

A gate is **go** only when every condition holds. Otherwise record **no-go** together with the evidence. "D arms" means completed, unpaused, post-warm-up matched-benchmark arms in D mode.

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

### NavMesh obstacle update (2026-10-30)

Question: why does `NavMeshManager::UpdateNavMeshObstacles` cost **0.69 ms/frame in A and 0.57 ms/frame in D** on the main thread (`ftc4.etl`, Streets, no bots, static camera)? Answered by static analysis only. Details are in `artifacts/navmesh-obstacles/{native,managed,native-profile}.md`.

**What Unity does each frame:**

- **The callback runs unconditionally.** Unity's post-script navigation callback (`PreLateUpdateAIUpdatePostScriptRegistrator::Forward`, RVA `0xA49120`) calls the obstacle update every frame. Nothing checks camera movement, agent count or obstacle movement first.
- **It walks every registered obstacle.** The update is a linear walk over the manager's obstacle records: global at RVA `0x1CFB930`, array at `+0x40`, count at `+0x50`, stride `0x18`. Registration follows the component's enabled/active lifecycle. Carving state, visibility and the presence of agents do not affect it.
- **Non-carving obstacles are fully refreshed every frame.** For each obstacle with `carving == false`, Unity rebuilds its crowd/local-avoidance shape every frame (world extents, center, axes) and queries physics for its velocity. The unchanged-transform `HasMoved` check only gates carving change detection, not this refresh.
  - Breakdown in D: `GetWorldExtents` 0.353, `GetWorldCenterAndAxes` 0.082, `PhysicsModule::GetObjectVelocity` 0.077 ms/frame. These cover the `CalculateGlobalRS/SM/Rotation` and `GetWorldScaleLossy` samples.
  - Stationary carving obstacles skip that refresh but are still scanned and get a velocity query.
- **No NavMesh carving happens per frame.** `PrepareCarving` contributes about 0.0004 ms/frame. Carving jobs are scheduled only when tile work exists.

**Which EFT objects are obstacles:**

The asset dump covers 247 flattened Streets scenes and 6,288 prefabs; details are in `artifacts/navmesh-obstacles/assets.md` and `agents.md`.

- **All Streets obstacles are door-link carvers.** Streets serializes **2,172** `NavMeshObstacle`s, all enabled, active and `carving = false`. Every one is a `NavMeshDoorLink` carver child under `City_AI`: 724 links, each with a `Carver_Opened`, `Carver_Closed` and `Carver_Breached` child. No physical-door, train or zone obstacles are serialized. All 794 `Door` scripts have no obstacle reference, so `Door.Start` adds none on Streets. All 724 link door IDs match serialized doors (378 shut, 346 open).
- **Raid start disables all of them.** `BaseLocalGame.Run`, and Fika's host `InitializeBotsSystem`, call `BotsController.Init` even with bots disabled. `RefreshData` runs before the bot-enable handling and ends in `InitCarveStates`. For every matched door, `SetAllCarvers(false)` sets **both `carving = false` and `enabled = false`** on all three carvers. Initially open links then get `carving = true` but stay disabled.
- **Projected runtime state:**
  - Normal solo or host raid: **0** registered obstacles.
  - Path that never initializes the links (for example a Fika joining client, whose startup skips `InitializeBotsSystem`): all **2,172** stay enabled and non-carving, which is exactly the expensive per-frame refresh path.
- **Carving:** only the open-door link carvers ever carve (346, `carving = true`), and they stay disabled after initialization. Nothing on Streets carves while enabled in a normal raid.

**Does anything use the avoidance obstacles?** No consumer was found.

- **How bots move:** EFT bots follow static NavMesh path corners through `BotMover`/`BotPathController` and EFT's own character controller. They do not use `NavMeshAgent` steering, and crowd avoidance is the only consumer of non-carving obstacles.
- **Exhaustive IL scan:** 90,657 methods were scanned. The only `NavMeshAgent` API use is a destination getter in an uncalled helper. `BotLocalAvoidance` is EFT's own separate bot-to-bot offset.
- **Path queries:** 63 `CalculatePath` and 66 `SamplePosition` call sites; only carving obstacles affect these.
- **Assets:** no agents in Streets scenes. Seven player-prefab agents exist, all disabled.
- **Consequence:** disabling non-carving obstacles should not change bot movement. Enabling carving would change path queries.

**This plugin:** `src/FuckThisCulling` does not touch NavMesh obstacles, their transforms or `hasChanged`. The cost is EFT content plus Unity behaviour and is independent of Hi-Z.

**Unresolved contradiction:** after normal initialization the projection is 0 registered obstacles, yet the profile shows about 0.57 ms/frame of non-carving crowd refresh (`GetWorldExtents` dominating). Possible explanations: the measured raid took a path that skipped link initialization, the installed content differs from the dump, or obstacles were spawned dynamically. A runtime count resolves this, either the manager count at `0x1CFB930 + 0x50` or a managed census of enabled `NavMeshObstacle` components with their carving flags and owners in a live raid.

**Mod analysis (raid started as a Fika host, 2026-10-30).** Static analysis of all installed plugins; reports are in `artifacts/navmesh-obstacles/mods-{fika,sain,orbit,sweep}.md`.

- **DrakiaXYZ Waypoints 1.9.0 (primary cause): re-enables the link carvers after vanilla disables them.** Its `DoorLinkPatch` postfix on `BotsController.Init` runs for every listed door link, including on Fika hosts with bots disabled. It sets `Carver_Closed.enabled = true` and `carving = (DoorState == Locked)`. Unlocked doors therefore leave an enabled, non-carving closed carver, which is the expensive per-frame refresh path.
  - For existing links with `ShallTryInteract == false` (all 724 Streets links in the dump), it also calls EFT's `CheckAfterCreatedCarver`, which can re-enable the opened/breached carvers after clearing carving.
  - It adds custom `NavMeshDoorLink`s (three obstacles each) and switch/exfil blockers that stay enabled with `carving = false`.
  - `EnableCustomNavmesh = false` does not disable these door patches. The installed config enables Streets navmesh replacement.
- **ORBIT 2.0.0 adds obstacles but is not the expensive path.** Its unconditional `BotsController.Init` postfix adds a `NavMeshObstacle` to each qualifying minefield/sniper-zone `BoxCollider`, copying the collider's enabled state into both `enabled` and `carving`. It has no duplicate guard. Enabled ones carve, so they skip the crowd refresh once stationary but are still scanned every frame. It does not re-enable door-link obstacles: it shrinks their sizes and toggles `Carver_Closed.carving` only.
- **No effect found:**
  - Fika 2.4.4.0: the host path still runs vanilla `BotsController.Init`, `RefreshData` and `SetAllCarvers(false)`, and no Fika patch touches obstacles or carvers.
  - SAIN, BigBrain, BotDebug, the Bot Placement System and NorvinskIntelligence: no direct obstacle writes or carver-initialization bypass.
  - Sweep of 71 other managed DLLs, including SPT's own patches and FuckThisLoadingScreen: no obstacle writers.
- **Remaining check:** the exact runtime count and the share of the 0.57 ms caused by Waypoints are not yet measured. Disabling Waypoints for one Fika-host Streets profile, or counting enabled non-carving obstacles in a live raid, would confirm the attribution. The bot movement analysis above indicates non-carving obstacles have no `NavMeshAgent` consumer, so Waypoints' enabled non-carving closed carvers affect only this per-frame cost.

**Local Waypoints fix (installed 2026-10-30, not yet measured in game).** The clone is `A:/dev/source/SPT-Waypoints`, branch `local-carver-fix` from tag `1.9.0` (commit `d107e6c`), uncommitted. The tag source was verified to match the installed DLL (`artifacts/navmesh-obstacles/waypoints-baseline.md`). Invariant: obstacles Waypoints manages are enabled only while they carve, and every carving decision is preserved.

- **`DoorLinkPatch`:** sets `Carver_Closed.enabled = carving = (DoorState == Locked)`. Custom links get closed `enabled = carving`.
- **Armed links:** the opened/breached carvers that EFT's `CheckAfterCreatedCarver` enabled are tracked as armed (new `Patches/DoorLinkCarverStatePatch.cs`). They are disabled while idle; the new `NavMeshDoorLink.Carve` postfix re-enables them, and the `CarveOff` and `OnDoorStateChanged` postfixes disable them again. Un-armed links keep vanilla state.
- **`DoorLinkStateChangePatch`:** lock/unlock now sets `enabled` together with `carving`.
- **Switch/exfil blocker patches:** set `enabled` together with `carving`.
- **Closed carvers outside those paths are deliberately not synchronized:** ORBIT's `DoorNavMesh.OpenCarver`/`CloseCarver` toggle only `Carver_Closed.carving` and rely on `enabled` persisting.

- **Build:** `dotnet build DrakiaXYZ-Waypoints.csproj -c Release -p:CustomAfterMicrosoftCommonTargets=<clone>/obj/LocalBuild.targets`. The override resolves the references and disables the csproj pre/post-build install steps. InformationalVersion is `1.9.0-localfix`.
- **Installed DLL:** SHA-256 `eb61a02a…3619`.
- **Original DLL:** SHA-256 `8ba81e12…acd7`, backed up under `artifacts/waypoints-backup-20261030-160947/`. To revert, copy the backup back over the installed DLL.
- **Measured after the fix (`ftc5.etl`, Fika host, Streets, same pose within about 0.4 m, one repeat of 15 s arms, separate session from `ftc4`):**
  - **NavMesh:** `NavMeshManager::UpdateNavMeshObstacles` fell from 0.691 (A) / 0.574 (D) ms/frame to **0.0006 / 0.0011 ms/frame**. `GetWorldExtents`, `GetWorldCenterAndAxes` and `GetObjectVelocity` no longer appear under it.
  - **Sampled main thread:** 9.32 → **8.30 ms/frame** (A), 7.77 → **6.66 ms/frame** (D).
  - **Benchmark main-thread busy p50:** 9.01 → 7.99 ms (A), 7.37 → 6.43 ms (D).
  - **Frame time p50:** 11.78 → 11.02 ms (A), 7.68 → 7.48 ms (D).
  - **Caveat:** the main-thread drop (about 1.0–1.1 ms) is larger than the removed obstacle cost (about 0.6–0.7 ms), so part of it is session variation.
  - **Bot behaviour with the fix:** not yet checked.

### NativeProfile tooling

The analyzer now restricts symbol loading to `EscapeFromTarkov.exe` and only `UnityPlayer.dll`/`ntdll.dll`/`kernel32.dll`. The unfiltered run fetched **2368 PDBs, 7.9 GB, >20 min**. A **15 GB** trace now takes about **2 min**, of which about **100 s** is TraceProcessor parsing.

## User-run procedures

Each procedure needs the game and an authorized raid. Agents do not run them.

1. **Native profile (perf 4, 5; perf 1, 3 shares).**
   1. In an elevated prompt at the repo root, run `wpr -start tests\analysis\NativeProfile\cpu-sampling.wprp!FtcCpuSampling -filemode`. This profile records only sampled stacks, process/thread and image-load events. The built-in `CPU` profile also records context-switch and ready-thread stacks and produced a 15 GB trace for the 0.2.0 Streets benchmark. Setting **MatchedRepeats** to 1 halves the capture length.
   2. In D-capable raid conditions, run **Actions → Matched A/D benchmark** and let it complete. The capture writes `captures/runtime-<stamp>.csv.arms.csv` beside the benchmark CSV.
   3. Run `wpr -stop <file>.etl`.
   4. From the repo root, run `dotnet run --project tests/analysis/NativeProfile -c Release -- --etl <file>.etl --arms <runtime-…csv.arms.csv> --benchmark <runtime-…csv> --buckets tests/analysis/NativeProfile/buckets.json --phases tests/analysis/NativeProfile/phases.json --dump-frames 1000 --out artifacts/native-profile`.

   The analyzer downloads public symbols into `artifacts/symbols`. It exits 2 on missing inputs or when no arm is eligible, and 3 when UnityPlayer symbols fail to load. Bucket timings are inclusive and overlap, so never sum them. They are sampled CPU attribution, not whole-frame evidence.

   `--phases` loads the symbol-defined phase rules from `tests/analysis/NativeProfile/phases.json`; `--benchmark` supplies measured-frame denominators for ms/frame, `--dump-frames 1000` exports observed frame names for rule discovery, and optional `--arm-mode A` selects only clean A arms (as in the ftc3 cross-check). Phase/category outputs partition samples, unlike overlapping inclusive buckets; managed method naming requires the JIT resolver workflow (in progress; see [development.md](development.md)), with the exported request and its `<request>.weights.csv` companion preserved together: **leaf/exclusive only; no inclusive managed stacks**.
2. **Startup step costs (perf 6).** After a raid start, collect the `Hi-Z startup step A/B`, `Hi-Z startup timeline` and `Hi-Z startup step costs: [...]` lines from `BepInEx/LogOutput.log`.
3. **Optic depth source (correctness 3).**
   1. Enable **Instrumentation → Optic depth probe (diagnostic)**.
   2. In a raid, aim through a variable-zoom optic at varied geometry: enter ADS, step through at least two zoom levels, and exit. Prefer geometry with matching rendered surfaces and colliders; record fences, foliage or nets as known reference exceptions. The optic RT stays 1024x1024, so changing screen resolution is not required.
   3. Collect the `Hi-Z optic depth probe:` lines.

   `matchTop` and `matchFlipped` give the agreement for each row mapping. Points come from physics raycasts, so colliders that don't match the rendered meshes lower agreement. Judge verdicts across many lines rather than one.
