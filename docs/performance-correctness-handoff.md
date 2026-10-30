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
2. **Optic turn anticipation.**
   - Add a keep-visible region on the side the optic is turning towards, sized by measured angular velocity with a cap (around 0.1 s or 30° of lead), on top of the existing margin ring.
   - Keep the ring anchoring, and keep the rule that only merged FPS+optic packets create hides.
   - Targets: `OpticCamera.cs` margins and the optic merge in `Visibility.compute`.
   - Measure: pop-in during fast scoped sweeps and reversals, optic GPU cost.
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
| Perf 3 (forced LOD skip) | Every P3 sub-claim confirmed, **and** the `LOD` bucket ≥ 3% of main-thread samples in D arms. The user waived the "we don't own Unity LODs" rule and PreserveShadows reconciliation for this experiment. | **Profiled LOD saving, no frame-time benefit.** With about 116,700 groups forced, LOD selection fell about 0.24 ms/frame in the profile. A same-session, same-pose on/off benchmark showed no frame-time change (D p50 7.562 vs 7.574 ms), and the main-thread change matched A-arm drift. The setting was default off (see the forced-LOD result below). The feature was removed on 2026-10-30 and is archived in [`docs/removed/forced-lod-skip.patch`](removed/forced-lod-skip.patch), with a revisit record in [`docs/history.md`](history.md#forced-lod-skip-experiment-2026-10-30-removed). |
| Perf 4 (engine loops) | For each loop, its function's inclusive share is ≥ 2% of main-thread or render-thread samples in D arms. | **Parked**: both functions clear 2%, but buckets cover whole functions; native patching for about 0.19 ms/frame each is not currently pursued. |
| Perf 5 (native profile) | Tooling: `tests/analysis/NativeProfile`. | **Done**: matched eight-arm WPR CPU sampling profile captured and analyzed. |
| Perf 6 (startup pacing) | The startup log shows step A or B ≥ 33 ms with `prepComplete` after `started` in the timeline line, **or** any phase p99 ≥ 8 ms in `Hi-Z startup step costs` for a phase that runs after `started`. Otherwise no-go, because the blocking work happens during loading. | **NO-GO**: all blocking work precedes raid start; per-step p99 ≤ 0.016 ms in all large phases. Single-item outliers cannot be split by pacing. |
| Correctness 1–2 (motion margin, optic turn lead) | Blocked on in-game scripted motion and scope-sweep measurement. No tooling yet. | **Blocked**. |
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

Hi-Z currently saves no LOD selection work per frame. Most main-thread time is managed (Mono) code that this native profile does not name. Inclusive buckets overlap and must not be summed.

- **Perf 2: blocked**, P2 partial.
- **Perf 3: profiled LOD saving of about −0.24 ms/frame, but no frame-time benefit** in a same-session on/off check. See the forced-LOD result below. The setting was default off. The feature was removed on 2026-10-30 and is archived in [`docs/removed/forced-lod-skip.patch`](removed/forced-lod-skip.patch), with a revisit record in [`docs/history.md`](history.md#forced-lod-skip-experiment-2026-10-30-removed).
- **Perf 4: parked**. Both functions clear 2%, but these are whole-function buckets; native patching targets about 0.19 ms/frame each, not the per-second totals above.
- **Perf 5: done**. Correctness 1–2 remain blocked.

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

### NativeProfile tooling

The analyzer now restricts symbol loading to `EscapeFromTarkov.exe` and only `UnityPlayer.dll`/`ntdll.dll`/`kernel32.dll`. The unfiltered run fetched **2368 PDBs, 7.9 GB, >20 min**. A **15 GB** trace now takes about **2 min**, of which about **100 s** is TraceProcessor parsing.

## User-run procedures

Each procedure needs the game and an authorized raid. Agents do not run them.

1. **Native profile (perf 4, 5; perf 1, 3 shares).**
   1. In an elevated prompt at the repo root, run `wpr -start tests\analysis\NativeProfile\cpu-sampling.wprp!FtcCpuSampling -filemode`. This profile records only sampled stacks, process/thread and image-load events. The built-in `CPU` profile also records context-switch and ready-thread stacks and produced a 15 GB trace for the 0.2.0 Streets benchmark. Setting **MatchedRepeats** to 1 halves the capture length.
   2. In D-capable raid conditions, run **Actions → Matched A/D benchmark** and let it complete. The capture writes `captures/runtime-<stamp>.csv.arms.csv` beside the benchmark CSV.
   3. Run `wpr -stop <file>.etl`.
   4. From the repo root, run `dotnet run --project tests/analysis/NativeProfile -c Release -- --etl <file>.etl --arms <runtime-…csv.arms.csv> --buckets tests/analysis/NativeProfile/buckets.json --out artifacts/native-profile`.

   The analyzer downloads public symbols into `artifacts/symbols`. It exits 2 on missing inputs or when no arm is eligible, and 3 when UnityPlayer symbols fail to load. Bucket timings are inclusive and overlap, so never sum them. They are sampled CPU attribution, not whole-frame evidence.
2. **Startup step costs (perf 6).** After a raid start, collect the `Hi-Z startup step A/B`, `Hi-Z startup timeline` and `Hi-Z startup step costs: [...]` lines from `BepInEx/LogOutput.log`.
3. **Optic depth source (correctness 3).**
   1. Enable **Instrumentation → Optic depth probe (diagnostic)**.
   2. In a raid, aim through a variable-zoom optic at varied geometry: enter ADS, step through at least two zoom levels, and exit. Prefer geometry with matching rendered surfaces and colliders; record fences, foliage or nets as known reference exceptions. The optic RT stays 1024x1024, so changing screen resolution is not required.
   3. Collect the `Hi-Z optic depth probe:` lines.

   `matchTop` and `matchFlipped` give the agreement for each row mapping. Points come from physics raycasts, so colliders that don't match the rendered meshes lower agreement. Judge verdicts across many lines rather than one.
