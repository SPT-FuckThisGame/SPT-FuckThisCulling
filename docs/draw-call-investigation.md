# Draw-call investigation handoff (Nsight C++ captures, 2026-10-29)

Goal: find where Hi-Z culling (D) still leaves avoidable draws, reduce draw calls, and improve frame time. This document records what three single-frame Nsight Graphics C++ captures show. Every number below is a replay measurement. Each item is labelled either as a measured fact or as **[hypothesis]**, which is still to be confirmed in source or in-game.

## Scope and limits

- This is GPU and API-stream evidence only. The replay issues plain D3D11 calls, so it does not measure Unity render-thread, culling or batching cost. A draw-count reduction pays off mainly on the CPU, which these captures cannot price. Use matched in-game A/D whole-frame measurements (for example, Nsight Systems) before making any performance claim.
- DLSS is absent from all replays because the frames contain no NGX calls. Its cost is not included and not estimated.
- Measurements ran on an RTX 4090 with the Unity Editor and Nsight UI open. Absolute numbers are therefore inflated. Comparisons were interleaved in the same session.
- The captures do not record the mod build or settings. Results compare outcomes, not specific code changes.

## Captures

| Id | Capture folder (`E:\Documents\NVIDIA Nsight Graphics\CppCaptures\…`) | Culling | Notes |
|---|---|---|---|
| H0 | `EscapeFromTarkov__2026_10_29__00_12_04` | earlier Hi-Z build | Customs, scoped. Slightly different angle and zoom from H1/P1 |
| H1 | `EscapeFromTarkov__2026_10_29__11_25_37` | current optimized Hi-Z | Same position, scope and zoom as P1 |
| P1 | `EscapeFromTarkov__2026_10_29__11_56_11` | Perfect Culling (A) | Same position, scope and zoom as H1; **different time of day** |

Internal render resolution is 2560×1440, upscaled to 3840×2160; the scope camera renders at 1024². The `metadata.json` files contain the process environment, including tokens. Do not share these capture folders.

## Method and tooling (reusable)

- Each capture's sources are copied to `F:\NsightWork\EFT_<hhmmss>\src`. The instrumented copy is `src_ts`, built in `build_ts` with Visual Studio 18 RelWithDebInfo. Each run folder `E:\NsightWork\EFT_<hhmmss>_run` hard-links `data.bin`/`data.bin.rec`, and the instrumented replay is in `bin_ts\`. The event list for each capture is in `F:\NsightWork\EFT_<hhmmss>\events.json`.
- `F:\NsightWork\EFT_001204\NvTiming\NvTiming.{h,cpp}` is injected before every draw, dispatch and pass boundary as `NvTsMark(ctx, id, level)`. It is controlled by environment variables:
  - `NVTS_LEVEL`: −1 = whole frame only, 0 = pass boundaries, 1 = every draw.
  - `NVTS_DRAIN=1`: fence-drained frame begin and end timestamps.
  - `NVTS_DUMMY_MS` / `NVTS_DUMMY_ITERS`: a GPU busy-wait so the CPU can queue the whole frame first. Every iteration records `covered=1`.
  - `NVTS_STATS=1`: an occlusion query plus a pipeline-statistics query per draw, written to `nvts_stats*.csv` (`samples`, `ia_verts`, `vs_inv`, `c_prims`, `ps_inv`). These were stable across repeats for 99.5% of draws.
  - `NVTS_SKIP_FILE`: a per-iteration list of mark-id ranges to skip, used for ablation.
- Per-pass timestamps are invalid on this driver: timestamps land when the GPU front end reaches them, not when earlier work completes. Pass costs are therefore measured by **ablation**: skip a set of draws and take the drop in median whole-frame GPU time. The pooled-baseline noise floor was ±0.02–0.04 ms with 84–120 frames per setting.
- "Zero-pixel" means the draw wrote zero samples (occlusion query = 0). Almost all such draws reached the rasterizer (`c_prims > 0`), so they were depth-rejected, or covered no pixel centre. The query cannot tell those two cases apart.
- Draws were grouped into passes by render target and by pixel shader name. Shader names come from `NV_SET_OBJECT_NAME` in the capture.

## Headline results

| | H0 (old Hi-Z) | H1 (Hi-Z) | P1 (PC) |
|---|---|---|---|
| Draws per frame | 11,531 | **5,865** | 7,345 |
| Zero-pixel draws | 9,422 | **4,069** | 5,138 |
| D3D11 context calls | 111,180 | **70,302** | 85,377 |
| Median GPU frame (matched pair) | 7.25 ms (vs H1 6.99) | 6.99 ms (vs P1 7.23) | 7.23 ms |

- H1 against P1: **0.24 ms** faster on the GPU (90% interval 0.22–0.26). That already includes Hi-Z's own `Visibility.*` kernels: 13 dispatches costing **0.076 ms**.
- H1 against H0: 0.26 ms faster on the GPU, with half the draws. The two views were not identical.

### Per pass, H1 against P1 (same view)

| Pass | Draws H1 / P1 | Zero-pixel H1 / P1 | Draws writing pixels H1 / P1 | Ablation cost H1 / P1 |
|---|---|---|---|---|
| FPS G-buffer | 3,950 / 4,145 | 2,835 / 3,193 | 1,115 / 952 | 0.96 / 1.22 ms |
| Scope G-buffer | 225 / 609 | 135 / 468 | 90 / 141 | 0.23 / 0.32 ms |
| Scope shadow 1024² and misc | 54 / 100 | 12 / 29 | 42 / 71 | – |
| Scope transparents (mostly SpeedTree) | 76 / 200 | 56 / 173 | 20 / 27 | – |
| FPS transparents | 559 / 883 | 453 / 606 | 106 / 277 | 0.12 / 0.14 ms |
| 4096² shadow map (time-of-day dependent) | 208 / 559 | 100 / 171 | 108 / 388 | 0.29 / 0.30 ms |
| Scope re-composite at 4K (`Stub` RT) | 241 / 241 | 213 / 213 | 28 / 28 | ≈0.07–0.12 ms (H1) |
| All zero-pixel draws in frame | 4,069 / 5,138 | | | 0.21 / 0.30 ms |
| Zero-pixel draws, FPS G-buffer only | | | | **0.135 / 0.067 ms** |

The GPU ceiling for removing every remaining zero-pixel draw in H1 is about **0.2 ms**. Further culling is now mainly a CPU and driver-overhead lever.

## Where Hi-Z is still lacking

### 1. Opaque static meshes that PC removes but Hi-Z keeps (highest priority)

FPS G-buffer, by pixel shader, H1 / P1:

| Shader | Draws | Zero-pixel | Draws writing pixels |
|---|---|---|---|
| `p0/Reflective/Bumped Specular SMap` | 1,485 / 1,104 | 1,124 / 793 | 361 / 311 |
| `Custom/Vert Paint Shader Solid` | 501 / 192 | 286 / 69 | 215 / 123 |
| `p0/Cutout/Bumped Diffuse` | 125 / 54 | 119 / 46 | 6 / 8 |
| `p0/Reflective/Bumped Specular SMap` (instanced) | 185 / 115 | 94 / 46 | 91 / 69 |
| `p0/Reflective/Bumped Specular` | 172 / 151 | 113 / 99 | 59 / 52 |
| `p0/Cutout/Bumped Diffuse` (instanced) | 35 / 12 | 26 / 4 | 9 / 8 |
| `p0/Reflective/Bumped Emissive Specular SMap` | 16 / 5 | 16 / 5 | 0 / 0 |

- These leftover zero-pixel draws are heavier than PC's: **1.69 M** vertex-shader runs in H1 against **1.07 M** in P1. That is why zero-pixel draws in the FPS G-buffer cost 0.135 ms in H1 against 0.067 ms in P1, even though PC leaves more of them.
- Likely causes, all **[hypothesis]**:
  - Renderers outside Hi-Z coverage: an unsupported driver, overflow beyond fixed capacity, unsupported categories, or cold-recovery delay.
  - Renderers whose proof is still pending at confirmation or jitter-cycle gates.
  - Renderers that PC hides through `ScreenDistanceSwitcher` or static LOD cells and that Hi-Z deliberately reveals at handoff.
  - Conservative bounds-box tests: large boxes around thin, occluded geometry.
- Next step: run the culling census (`CullingCensus.cs`, `estimated_query_colour_draws`) at this pose in D and in A. Attribute these shader buckets to coverage category, LOD state and static-batch membership. Check `Vert Paint Shader Solid` and `Cutout/Bumped Diffuse` first, because PC hides most of them.

### 2. Unity instanced batches

`DrawIndexedInstanced` in the H1 FPS G-buffer: 385 draws, 205 zero-pixel, **0.67 M** vertex-shader runs in the zero-pixel ones. That is the highest vertex cost per zero-pixel draw.

**[hypothesis]** A batch draws if any of its instances is not hidden, and per-renderer hiding only shrinks the instance count. Check how far `forceRenderingOff`/`ShadowsOnly` on instanced renderers actually removes whole batches.

### 3. Mesh decals (`Decal/Ultra Deferred Decal Of God 3000`)

Hi-Z already does much better than PC here: 1,182 draws against 2,309, with 931 zero-pixel against 2,047. Decals are still the second-largest zero-pixel bucket. They are cheap per draw on the GPU, but every one costs a CPU draw.

**[hypothesis]** Decal renderers depend on small boxes near surfaces and fail depth only marginally. Check whether their query bounds are padded more than needed, and whether the coverage registry admits all of them.

### 4. Tiny draws that do write pixels

- In H1, 581 of the 1,115 FPS G-buffer draws that write pixels write fewer than 64 samples, and 351 fewer than 16.
- P1 hides 132 more of these tiny draws than H1. That is how PC reaches 952 drawn renderers to H1's 1,115, while total G-buffer samples stay equal (6.86 M against 6.85 M).
- A screen-size (contribution) threshold would trim draws, but it is a **visual policy** decision, not occlusion. It needs explicit opt-in and must stay separate from the immediate-reveal safety rules.

### 5. Possible over-culling to verify

H1 draws fewer of these than PC, even though they write pixels:

- **Scope G-buffer:** 90 in H1 against 141 in P1. 44 of the 51 extra write under 1,024 samples, and total samples are equal (1.55 M against 1.57 M).
- **FPS transparents:** `Global Fog/Transparent Reflective Specular` draws writing pixels: 98 in H1, 264 in P1 and 260 in H0. Each writes at most about 100 samples.

The two frames are not pixel-identical: GPU Instancer foliage, which neither culler touches, also differs (9 against 16 visible draws in the scope). These counts therefore **cannot separate over-culling from sway or wind**. Check the transparent bucket in-game at this pose (A/D toggle, scope up) before changing policy. Its drop from H0 to H1 is the stronger signal.

### 6. Out of Hi-Z scope

- The 4K scope re-composite pass over the weapon/sight depth (`Stub` RT, 241 draws, 213 zero-pixel) is identical in H1 and P1. It is EFT optic composition, not map geometry.
- GPU Instancer indirect draws (`DrawIndexedInstancedIndirect`) are 28 in the FPS G-buffer and 108 in the shadow map, of which 94 write nothing. They are unchanged by either culler. GPU Instancer's own culling compute costs about 0.65 ms (H0) before the cameras render.
- Do not compare shadow-map draw counts between H1 and P1: the time of day differs. The shadow map costs about 0.3 ms in both.
- `CW FX/OpticSight` draws 35 times (28.8 M samples) in P1 and 5 times (6.7 M) in H1. This is the sight's own rendering, not culling.

## Suggested investigation order

1. Census attribution of item 1 at the H1/P1 pose, in A and in D. Why do PC-hidden `Vert Paint`, `Cutout` and `Bumped Specular SMap` renderers stay drawn in D?
2. Instanced-batch behaviour (item 2): does hiding a member remove its draw or only shrink the instance count?
3. Decal query-bounds padding and coverage admission (item 3).
4. In-game over-culling check of the scope and transparent buckets (item 5).
5. Only after 1–4: decide whether a screen-size threshold (item 4) is acceptable as a separate, opt-in visual policy.
6. Price draw reductions on the CPU with matched A/D in-game captures (Nsight Systems: render-thread time, frame time, GPU idle).

## Reproducing

1. Copy the capture sources, excluding `data.bin*`, `screenshot.bmp` and `metadata.json`, to `F:\NsightWork\EFT_<id>\src`.
2. Generate `src_ts` by inserting `NvTsMark` before each draw, dispatch and pass boundary. Insert `NvTsFrameBegin` after the first readback `Unmap` in `Frame0Part00.cpp`, and `NvTsFrameEnd` before `Present`.
3. Add `NvTiming.cpp` to the `GeneratedReplay` target. If the NGX import library is missing, copy `NGX\Bin` from the capture.
4. Build: `cmake -S src_ts -B build_ts -G "Visual Studio 18 2026" -A x64 -DNV_INSTALL_FOLDER=bin`, then `cmake --build build_ts --config RelWithDebInfo --target install`.
5. Run: `bin_ts\EscapeFromTarkov.exe -repeat=N -automated` with the `NVTS_*` variables set.
6. Close EFT and other GPU users first. Ablation: interleave configurations per iteration through `NVTS_SKIP_FILE`, keep at least 3 empty baselines, and compare medians.

## Follow-up measurement

Use the [fixed-pose A/D measurement protocol](development.md#fixed-pose-ad-measurement-protocol) to export matched A/D censuses, run the **Matched A/D benchmark** action and analyze them with `tests/analysis/CompareCensus.py` and `CompareBenchmark.py`. The census supplies shader/coverage/LOD/instancing attribution; the benchmark supplies matched arm distributions and D−A timing/counter deltas. Renderer state and material-slot estimates are not GPU draw counts, missing recorders are unavailable, and overlapping CPU/GPU spans must not be summed. This pointer adds a reproducible follow-up workflow; it does not revise the historical Nsight observations above or establish a performance result.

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
