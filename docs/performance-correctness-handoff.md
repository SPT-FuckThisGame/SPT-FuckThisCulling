# Performance and correctness: open items

Goal: list candidate changes that could still improve frame time or visual correctness. Each item is a hypothesis until matched A/D whole-frame measurement shows it (see [AGENTS.md](../AGENTS.md#tests-and-measurement)).

Resolved gates and measured results are recorded in [history.md](history.md#performance-and-correctness-gates-2026-10-30). Shipped behaviour is in [architecture](architecture.md). This file lists only what remains open.

## Fixed engine build

The target engine never changes. The installed `UnityPlayer.dll` is Unity 2022.3.43f1. Any native read or write must check the PDB ID and expected bytes first and fail open if they differ. Native pointers need lifetime checks, and no Unity native calls may run from worker threads. Layout claims are in [unityplayer-layout.md](unityplayer-layout.md).

## Open performance candidates

1. **Read Unity's visibility state directly for diagnostics (Perf 2, blocked).**
   - Candidate layout: renderer `isVisible` = `+0x128 & 0x1000`, valid when the scene handle at `+0x168` is not `-1`.
   - Could make the `isVisible` census cheaper. Diagnostics and scheduling hints only. It is last-frame, per-pass data that reacts to our own hides, so it must never count as evidence for a hide.
   - Blocked: P2 is partially confirmed (no `IsVisibleInScene` getter chain). Lowest priority.

2. **Engine loop speedups that do not change what is drawn (Perf 4, parked).**
   - `SceneAfterCullingOutputReady` (post-culling scan of the scene visibility byte array) and the per-frame light walk in `CullLights`.
   - Both functions clear the 2% gate, but each bucket covers the whole function; native patching targets about 0.19 ms/frame each and is not currently pursued.
   - Rendered output, call order and fallbacks must stay identical if this is revisited. Patches must verify bytes and restore only if the jump is still ours.

## Open correctness candidates

1. **Motion margin in the Hi-Z test (Correctness 1, open, blocked; kata `9h9x`).**
   - Still open: the velocity-scaled one-sided parallax margin (scaled by eye velocity, sample age and the cover/object depth gap, with a cap), strafe/sprint onset, and the one-sided direction.
   - The FPS lean margin was removed in 0.3.0 (kata `h9wb`) and is not a candidate.
   - The margin may only make a hide proof stricter. Age, pose and jitter checks stay, and uncertain results still reveal immediately.
   - Measure: reveal latency and missed pixels in scripted motion, GPU time, matched A/D frames.

2. **Optic turn anticipation (Correctness 2, open, blocked; kata `9h9x`).**
   - Still open: a keep-visible region on the side the optic turns towards, in the optic margin and merge (`src/FuckThisCulling/Engine/Policies/VisibilityEngine.OpticCamera.cs`, `Visibility.compute`).
   - The FPS turn lead was removed in 0.3.0 (kata `h9wb`).
   - Measure: pop-in during fast scoped sweeps and reversals, optic GPU cost.

Go requires matched, completed runs of the same scripted motion and seed showing the missed-renderer and reveal-latency metrics the candidate targets, then a matched in-game A/D follow-up. Tooling: `tests/measurement/RunMotionSweep.cs`, `tests/analysis/AnalyzeMotionSweep.py`, procedure in [development.md](development.md#scripted-motion-and-scope-sweep-measurement). No recorded Editor or in-game result exists yet. The Editor oracle is a line-of-sight proxy, not pixel truth.

## Open measurements

### NavMesh obstacle update

Question: why does `NavMeshManager::UpdateNavMeshObstacles` cost about 0.57–0.69 ms/frame on the main thread in a Fika-host Streets raid? Static analysis is in `artifacts/navmesh-obstacles/`.

- Unity refreshes every non-carving `NavMeshObstacle` each frame. Carving obstacles are scanned but skip the refresh once stationary.
- The cost came from DrakiaXYZ Waypoints 1.9.0 re-enabling door-link carvers after vanilla disabled them. A local fix (`A:/dev/source/SPT-Waypoints`, branch `local-carver-fix`, uncommitted) measured `UpdateNavMeshObstacles` at 0.0006–0.0011 ms/frame in one session (`ftc5.etl`).
- Open: bot behaviour with the fix is not yet checked. The fix is not part of this repository.
- Open: the exact runtime count of enabled non-carving obstacles in a live raid is not measured. The 0.57 ms contradiction with the initialized-link projection (0 obstacles) is explained by the Waypoints attribution, but not confirmed by a count.
- No kata issue is recorded for this item.

### Native profile tooling

The analyzer restricts symbol loading to `EscapeFromTarkov.exe` and `UnityPlayer.dll`/`ntdll.dll`/`kernel32.dll`. A 15 GB trace takes about 2 minutes, of which about 100 s is TraceProcessor parsing. Managed method naming via the JIT resolver is still in progress (see [development.md](development.md)).

## User-run procedures

Each procedure needs the game and an authorized raid. Agents do not run them.

1. **Native profile (Perf 4, 5 tooling).**
   1. In an elevated prompt at the repo root, run `wpr -start tests\analysis\NativeProfile\cpu-sampling.wprp!FtcCpuSampling -filemode`. Setting **MatchedRepeats** to 1 halves the capture length.
   2. In D-capable raid conditions, run **Actions → Matched A/D benchmark** and let it complete. The capture writes `captures/runtime-<stamp>.csv.arms.csv` beside the benchmark CSV.
   3. Run `wpr -stop <file>.etl`.
   4. From the repo root, run `dotnet run --project tests/analysis/NativeProfile -c Release -- --etl <file>.etl --arms <runtime-…csv.arms.csv> --benchmark <runtime-…csv> --buckets tests/analysis/NativeProfile/buckets.json --phases tests/analysis/NativeProfile/phases.json --dump-frames 1000 --out artifacts/native-profile`.

   Bucket timings are inclusive and overlap, so never sum them. They are sampled CPU attribution, not whole-frame evidence.

2. **Startup step costs.** After a raid start, collect the `Hi-Z startup step A/B`, `Hi-Z startup timeline` and `Hi-Z startup step costs: [...]` lines from `BepInEx/LogOutput.log`. Startup pacing (former Perf 6) is closed as NO-GO in [history.md](history.md#performance-and-correctness-gates-2026-10-30).
</content>
