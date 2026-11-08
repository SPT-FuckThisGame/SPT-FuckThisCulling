# LOD mask recomputation on secondary cameras (2026-11-05)

EFT 0.16.9.40743, Unity 2022.3.43f1. `UnityPlayer.dll` SHA-256 `bf491512c0122395c4ba0316b936f22cb2d586bbf320c9417904dac3c07cc9be` (matches `artifacts/native-layout/identity.json`); RVAs use image base `0x180000000`. Managed evidence: `Assembly-CSharp.dll` MVID `cc2d80b06d5b4cb1a5816d2cc901d4c7`, `Assembly-CSharp-firstpass.dll` MVID `79ed6e2f919049a0a4ee138078f70dc9`. Static analysis plus existing profiles only; no new raid capture.

Question: do additional cameras (optic, reflections, `AmbientLight` → `RenderToCubemap`) make Unity compute LOD data for all `LODGroup`s again?

## Answer

**Yes, per camera; conditionally per cubemap face.** The LOD mask cache is keyed by camera instance ID, so a different camera never reuses the main camera's result. Every qualifying cull re-runs `LODGroupManager::CalculateLODMasks` over **every registered group** (no frustum, layer, mask or far-clip rejection) when that camera's record is more than about 1 ms old.

- **Optic:** a full extra scan on every frame while the optic camera renders. [INFERENCE] LOD mask cost roughly doubles while scoped.
- **`AmbientLight` cubemap:** a full scan per face render, because a face is rendered at most every `RenderDelay` (0.05 s default), far beyond 1 ms. [INFERENCE] About 20 scans/s per active `AmbientLight` instance at default settings. The camera's far clip of 0.2 m does not reduce the scan.
- **Six-face renders** (first `AmbientLight` capture, realtime cubemap reflection probes): each face is a separate cull with the same camera ID. Faces reuse the record only if the next face's preparation starts within 1 ms of the previous scan's **start**. [INFERENCE] With a ~0.5 ms scan plus a face render in between, most faces likely rescan.
- **Shadow culling:** UNVERIFIED. Camera LOD preparation precedes shadow cull setup on the traced paths; no separate shadow scan was found, but that was not exhaustively ruled out.

`DisableHiddenLodGroups` swap-removes slots from the single shared manager, so its saving applies to every scan on every camera ([INFERENCE] the saving scales with the scan count, including optic and cubemap scans).

## Native mechanism

- **CONFIRMED: cache key.** `LODGroupManager::CalculateLODDataArray` (`0x4FCCD0`) searches its record array for a 32-bit key equal to its third argument (`0x4FCCF2–0x4FCD0C`); a new record stores the key and owns its own mask and fade arrays (`0x4FCD5A–0x4FCDA3`). `Camera::PrepareLODCullingData` (`0x3D2260`) passes the ID from the culling parameters (`0x3D23A8–0x3D23C1`). `GetScriptableCullingParameters` (`0x540B00`) copies `camera+8` into culling-parameter offset `+0x588` (`0x540E3F–0x540E42`); `CullScriptable` rejects zero there (`0x541FE4–0x541FEB`). [INFERENCE] `camera+8` is the camera instance ID.
- **CONFIRMED: reuse rule.** The clock is `Baselib_Timer_GetTimeSinceStartupInSeconds` (`0x12D3F70`). `0x4FCE50–0x4FCE73` calls `CalculateLODMasks` (`0x4FCE98`) when the elapsed time since the record's stored time is negative or strictly greater than `0.0010000000474974513` s. The timestamp is stored **before** the scan (`0x4FCE92`). Camera position, FOV, ortho, LOD bias, maximum LOD level and frame index are not compared. `PrepareLODCullingData` also evicts sufficiently old records (`0x3D23F0–0x3D2453`).
- **CONFIRMED: paths reaching it.** `Camera::CustomCull` (`0x3D2610`) → `PrepareCullingParametersRendererArrays` (`0x3D286C`) → `PrepareLODCullingData` (tail call `0x3D2256`). `Camera.Render()` reaches `CustomCull` through `StandaloneRender` (`0x3D4B90`) → `StandaloneCustomRender` (`0x3D4C70`, call `0x3D4F42`). `StandaloneRenderToCubemap` (`0x3D5410`) tests each requested face (`0x3D5F21`) and calls `CustomCull` per face (`0x3D63B1`, loop `0x3D660C`). Realtime cubemap probes: `ReflectionProbes::RenderProbeFaces` (`0x3BA8B0`) → `ProbeRenderer::RenderCube` (`0x3A4A90`) → `StandaloneRenderToCubemap`. Scriptable culls: `CullScriptable` (`0x541F70`) → `0x54245A`.
- **CONFIRMED: cubemap state.** `StandaloneRenderToCubemap` writes FOV 90 (`camera+0x180`, `0x3D5D01`); the probe path calls `SetOrthographic(false)` (`0x3A4B33`). The scan itself is unchanged: `CalculateLODMasks` (`0x4FC670`) walks slots 1..count−1 with distance and `sqrt` per group (see [unityplayer-layout](unityplayer-layout.md#lod-group-enable-state-native-evidence)).
- **UNVERIFIED:** full cross-reference enumeration of `PrepareLODCullingData` callers and shadow-LOD consumers; Ghidra was not connected, so the new evidence comes from `dumpbin` disassembly of the installed DLL.

## EFT secondary camera inventory

| Path (stable anchor, token @ build) | Trigger and frequency | LOD-relevant settings |
| --- | --- | --- |
| Optic: `OpticCameraManager.OnOpticSightEnabled` `0600DD03` / `OnOpticSightDisabled` `0600DD05` | CONFIRMED: one `BaseOpticCamera`, active while an optic sight is enabled; `IE_PreWarm` `0600DD02` activates it for one frame at init. [INFERENCE] renders every frame while active. | Separate camera ID. FOV from sight data or zoom; `CameraLodBiasController` optional per sight. Thermal/NV are components on the same camera. |
| Collimator: `CameraManager.OpticCameraManagerOnCollimatorUpdated` `0600DCCF` | CONFIRMED: no optic camera activation. | No extra world camera established. |
| `AmbientLight.LateUpdate` `06004808` → `method_2` `0600480D` | CONFIRMED: first capture face mask 63, later captures `1 << _faceNum` (one face each); `RenderDelay` initializer 0.05 s (0 = every `LateUpdate`), serialized value may override. | Own camera (reused or added on its GameObject), normal rendering disabled, near/far 0.1/0.2, occlusion off, VertexLit, resolution 128. |
| `TOD_Sky.RenderToCubemap` `060004E2` | CONFIRMED: creates a `ViaScripting` realtime probe; no managed caller found; `UpdateReflection` `060004E8` is empty in this build. | Do not count as periodic. |
| Water: firstpass `Water.OnWillRenderObject` `06000030`, `PlanarReflection.RenderReflectionFor` `0600004C` | CONFIRMED: one reflection (and refraction) camera render per source camera when visible. UNVERIFIED: presence in raid scenes. | Reflection cameras have their own IDs. |
| `AreaLight.PreCull` `060044C7` → `UpdateShadowmap` `060044E1` | CONFIRMED: helper camera `Render` + `RenderWithShader`, at most once per area light per rendered frame. UNVERIFIED: active shadowed area lights in raid. | Own camera ID. |
| `SSRReplacement.OnPostRender` `0600498B`, firstpass `CameraMotionBlur.OnRenderImage` `0600008D` | CONFIRMED: conditional `RenderWithShader` per host frame. UNVERIFIED: enabled in raid. | |
| `DepthPhotograper.Render` `06004C3B`, `WinterScript.RenderSnowDepth` `06004CB9`, icon/screenshot renderers | CONFIRMED: event or setup driven, not per frame. | Orthographic depth cameras. |

- **CONFIRMED:** `CameraLodBiasController.OnPreCull` `0600DC8B` multiplies the global `QualitySettings.lodBias` and `OnPostRender` `0600DC8C` restores it. Because the cache is per camera ID, an optic bias does not leak into the main camera's cached masks.
- **CONFIRMED (three loaded assemblies only):** no `LODGroup.ForceLOD` caller. `ImpostorsMainCameraContext` / `ImpostorsOpticCameraContext` are a separate impostor system, not `LODGroupManager` scans.

## Profile evidence (SPT-Profiler `main-tree.csv`, samples ≈ 1 ms CPU each)

| Capture | Path | `CalculateLODMasks` incl. samples |
| --- | --- | --- |
| 151435 | `Camera::CustomCull` (main) | 6,120 |
| 151435 | `RenderManager::RenderOffscreenCameras` → `Camera::CustomCull` | 1,394 |
| 162052 | `RenderManager::RenderCameras` → `Camera::CustomCull` | 2,235 |

- **CONFIRMED:** an offscreen camera path reaches `CalculateLODMasks` (capture 151435, about 23% of the main path). [INFERENCE] consistent with the optic camera live for part of that capture; the capture did not record scope state.
- **CONFIRMED:** `AmbientLight.method_2` → `Camera::RenderToCubemap` → `StandaloneRenderToCubemap` appears in captures 151435, 152104, 160749 and 162052 (464, 99, 244, 166 samples), but the export pruned its children, so its LOD share is not observed.
- **UNVERIFIED:** per-camera and per-face scan counts; no capture records invocations.

## Open measurement

A read-only runtime count of `CalculateLODMasks` invocations per camera ID per frame (unscoped vs scoped, with `AmbientLight` instance count and its serialized `RenderDelay`) would turn the inferred multipliers into measured ones.
