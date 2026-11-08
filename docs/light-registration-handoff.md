# Handoff: remove irrelevant lights from Unity's light registration

Status: investigation finished, nothing implemented. Written 2026-11-04. Target: EFT 0.16.9.40743 (Assembly-CSharp MVID `cc2d80b06d5b4cb1a5816d2cc901d4c7`), Unity 2022.3.43f1 release `UnityPlayer.dll` (PDB id `BD9605D7A8BC4F21AF766D4707334ADC1`), SPT 4.1.6, Fika 2.4.4.

Tags: **CONFIRMED** = read in disassembly, decompiled code, source or dumped assets. **[INFERENCE]** = reasoned, not observed. **UNVERIFIED** = not checked. RVAs are `UnityPlayer.dll` RVAs; member ids are Assembly-CSharp tokens.

This is the light-culling counterpart of the LOD-group finding ([unityplayer-layout.md](unityplayer-layout.md#lod-group-enable-state-native-evidence), `[Experiments] DisableHiddenLodGroups`). Unity keeps walking every *enabled* light even when EFT has dimmed it to intensity 0, and only `Light.enabled=false` takes a light out of that walk. It revisits the parked "per-frame light walk in `CullLights`" item (Perf 4 in [performance-correctness-handoff.md](performance-correctness-handoff.md)) with a public-API lever instead of a native patch.

Full evidence and scratch output: `$SOURCE_FOLDER/SPT-Profiler/docs/research/native-lights-and-animation-2026-11-04.md` and `$SOURCE_FOLDER/SPT-Profiler/artifacts/native-investigation/` (gitignored there; `lights/` = symbols and disassembly, `scene-lights/` = the Streets light inventory and its scripts).

## 1. Measured cost
CONFIRMED (SPT-Profiler ETW capture `cpu-20261104-162052`, 60–125 s; release player, Streets, Fika host, about 21–24 alive players, 60–70 FPS; main thread busy 98%):

| Native | Main-thread share | ≈ms per frame at 60–70 FPS |
|---|---:|---:|
| `CullScene` inclusive | 4.23% | 0.6–0.7 |
| `CullLights` inclusive (self 1.70%) | 2.68% | 0.38–0.45 |
| `FindActiveLights` (inside `CullLights`) | 0.83% | 0.12–0.14 |

Renderer culling itself runs mostly as jobs; light culling is the main-thread part of `CullScene`. For comparison, FTC's own captures recorded `CullLights` at about 0.19–0.25 ms/frame in an empty, GPU-bound raid ([history.md](history.md)). The share here is the populated raid.

## 2. Native behaviour
- **CONFIRMED: registration.** `Behaviour::SetEnabled` (`0x4499E0`) compares the active-and-enabled state with its cached value and dispatches Light's vtable `+0xF0`/`+0xF8` to `Light::AddToManager` (`0x388300`) / `Light::RemoveFromManager` (`0x388510`). `Behaviour::Deactivate` (`0x449B10`) does the same on GameObject deactivation, and `Behaviour::AwakeFromLoad` (`0x449AA0`) on load.
- **CONFIRMED: two structures.**
  - `AddToManager` links the light node (`Light+0x40`) into the global sentinel list `[0x181CF9450]` (`0x388362–0x3883BA`).
  - It then calls `GetLightmapModeForRender` and inserts into a realtime-light hash set (manager `+0x10`) only when that mode is not `2` (`0x3883BD–0x3883D9`).
  - List insertion tests **no** intensity, range, culling mask, frustum or occlusion.
- **CONFIRMED: removal.** `RemoveFromManager` unlinks the node (`0x38855B–0x388578`) and tombstones its hash entry (`0xFFFFFFFE`) with a live-count decrement (`0x38857C–0x3885A0`). Unlike `RemoveLODGroup` this is not a dense swap-remove: a tombstoned slot still costs a cheap inspection until the table is rebuilt.
- **CONFIRMED: setters don't remove.** `Light::SetIntensity` (shared data `+0x3C`), the `cullingMask` binding (`+0x2C`) and `SetRange` (`+0x40`) only write shared data.
- **CONFIRMED: per qualifying cull.**
  - Call path: `Camera::CustomCull` (`0x3D2610`) → `CullScene` (`0x3FE100`) → `CullLights` (`0x3FC750`), gated by the cull-parameter byte `+0x1C1` (`0x3FE36D–0x3FE38A`).
  - **Walk 1:** `CullLights` counts the whole list without reading light properties (`0x3FC76A–0x3FC78A`) and sizes and allocates buffers from the count (`0x3FC7BB–0x3FC92F`).
  - **Walk 2:** `FindActiveLights` (`0x400430`) scans every hash slot and rejects, in this order:
    1. effective bake mode `2` / type `4` (`0x40050F–0x400564`);
    2. light culling mask ∩ cull mask = 0 (`0x40056A`);
    3. **intensity < 0.001** (`0x400574`);
    4. range/spot angle ≈ 0 (`0x40057E–0x4005A2`);
    5. scene mask (`0x4005A8–0x4005BF`).
  - Survivors then get transform/bounds preparation, the frustum/occlusion job (`0x3FCE00–0x3FCF16`) and shadow work.
- **CONFIRMED / UNVERIFIED: frequency.** Once per qualifying cull. `Camera::StandaloneRenderToCubemap` calls `CustomCull` up to six times (`0x3D63B1`, loop `0x3D660C`). Optic cameras add their own culls. Actual culls per frame in a raid are UNVERIFIED.
- **CONFIRMED: re-registration side effects.** `AddToManager` calls `SetupHalo`/`SetupFlare` (`0x3884DA–0x3884EB`); removal notifies manager listeners (`0x38865F–0x388687`).

**[INFERENCE]** A dark (intensity-0) but enabled light costs one list step plus one hash-slot visit and the first three eligibility checks per qualifying cull. Disabling it removes both. Unlike disabling a LOD group, this changes nothing about the light's other state.

## 3. What EFT and the mods do with lights
**EFT writers (CONFIRMED):**

| Writer | Behaviour |
|---|---|
| `CullingLightObject.Awake` (`06004CF5`) | **Forces its Unity light enabled**, captures base intensity, sets `CullDistance` to the fade end (defaults: fade 50–80 m, shadow fade 12–17 m) |
| `CullingLightObject.UpdateCullingObject` (`06004D03`) | Writes intensity = base × distance fade × lamp multiplier, or the flicker's `CullingCoef`. An invisible ordinary light gets **intensity 0 and stays enabled**. The optic branch substitutes 1 for a ≈0 multiplier when `IsOpticEnabled()`. `OnDisable`/`OnDestroy` (`06004D08`/`06004D09`) restore base intensity and shadows |
| `CullingLightObjectInverse.UpdateCullingObject` (`06004D0C`) | Writes base × **(1 − multiplier)**: dark when "visible" |
| `CullingManager.CullingJob.Execute` (`060117C8`) / `CullingManager.Update` (`06004D26`) | Visits **all** registered culling spheres per scheduled camera. `IsAutocullVisible=false` unregisters nothing; it only suppresses `CustomUpdate` (staggered 1-in-20) |
| `LampController.TurnLights` (`0600E1C2`) via `Switch` (`0600E1B8`) | **Writes `Light.enabled`** on lamp state changes; calls `CullingLightObject.Switch(on)`, which only records `_isLightEnabled`. `VisualUpdate` (`0600E1C3`) writes intensity × visual intensity. `LampSystem.UpdateComponent` (`0600E1C7`) drives it |
| `ControlledLampGroup.SetLightState` (`06002EAD`) | Writes `enabled` and intensity 0 / initial for its direct lights |
| `LightFlicker.ManualUpdate` (`06009E8A`) | Writes flicker intensity every update; zero can be a transient trough |
| `CustomCullingCommon` (`02000945`), `DisablerCullingObject` (`02000948`) | Paced coroutine writes `enabled` on configured component lists and `SetActive` on configured GameObjects |
| `IkLight.OnPreCullLight` (`06009E97`) | Per camera, writes stored intensity or 0 by night-vision state |
| `LightSwitcherOverkill.OnPreCull`/`OnPostRender` (`06004406`/`06004407`) | Temporarily disables enabled lights of a `SceneLights` list per camera and restores them |
| `PerfectCullingBakeGroup.Toggle` (`02000BA7`) | Passes state to listed culling objects' `SetAutocullVisibility`; doesn't touch `Light` |

Other consumers:
- `VolumetricLightRenderer` still iterates its list; `VolumetricLight.CheckIntensity` (`06004A6E`) only clears `NeedToPrerender`.
- `MultiFlare.FlareLight` (`020009AF`) has its own enabled/alpha state.
- `AreaLight` (`BaseLight` path) renders its own shadow camera.

**Own mods (CONFIRMED):**
- **FTC** `src/FuckThisCulling/PerfectCulling/PcLightEligibility.cs:10–21, 115–116, 145–187, 195–245, 320–365, 455–482`:
  - follows ordinary and advanced culling objects;
  - ORs bake-group visibility conservatively;
  - writes only `SetAutocullVisibility` on change, paced at 512 steps per frame;
  - relinquishes on foreign writes and fails open on lost readiness, camera or topology.

  It never writes `Light.enabled`, so FTC-hidden lights end at intensity 0, still registered. `Native/NativeCullingManager.cs:16–18, 435–447` keeps the `IsAutocullVisible` early-out.
- **FTRays** `$SOURCE_FOLDER/SPT-FuckTheseRays/Managed/LocalLights.cs:140–157`, `LocalLightPresence.cs:42–65`:
  - reconstructs GI for camera-culled lights;
  - classifies an unexplained disabled light as **off**;
  - has an opt-in fade extension that changes `CullingLightObject` fade endpoints (`LocalLights.cs:72–73, 113–131`).
- **FTFX:** no `Light` writers found in `Source/`.

## 4. Streets light inventory
CONFIRMED (AssetRipper dump `$TARKOV_UNITY_DUMP/Assets/Content/Locations/City/**/*.unity`, 247 scenes, streamed):
- **Light components:** 10,972 serialized `Light`s.
  - 6,695 point, 4,276 spot, 1 directional, 0 area.
  - 10,592 realtime, 378 baked, 2 mixed.
  - 10,969 with render mode "not important".
  - 10,615 without shadows.
- **Candidates:** **6,290** are enabled, under a fully active serialized hierarchy, and realtime or mixed.
  - **6,266 of them have serialized intensity 0.**
  - 6,288 carry `CullingLightObject` on the same GameObject.
  - Ranges: median 4.6 m, max 50 m.
- **Scripts on light GameObjects:** `CullingLightObject` 10,765, `VolumetricLight` 1,610, `EFT.Visual.LightFlicker` 273, `FlickeringLights` 33, `DynamicFakeGI` 20. No same-GameObject `LampController`/`AreaLight`; those can sit on parents.
- **Largest contributors** (candidates per scene): `City_Areas/City_Light/City_NE_02_Light.unity` 1,158, `City_SW_01_A_Light` 882, `City_SE_02_Light` 739, `City_SE_01_Light` 708, `City_SW_01_B_Light` 635, `City_SW_02_Light` 577, `City_NW_01_Light` 531.
- **UNVERIFIED:** which scenes load together. `_Presets/City/City.ScenesPreset.asset` child presets didn't resolve, so the total isn't a simultaneous-load census. Runtime-spawned lights (weapon lights, flashlights) and prefab-instantiated lights aren't included. Serialized intensity 0 is the authored value before EFT's culling writes, not proof of permanent darkness.

**[INFERENCE]** In a Streets raid, likely thousands of enabled `CullingLightObject` lamps sit at intensity 0 at any moment. They are walked twice per qualifying cull and rejected only at the intensity test. That's consistent with `CullLights` self 1.70% plus `FindActiveLights` 0.83%.

## 5. Proposed change
Add a separately owned **light registration suppression** to FTC: `Light.enabled=false` for lights proven irrelevant, restored before they can matter. Build it next to `PcLightEligibility` as its own state; don't reinterpret `IsAutocullVisible`.

**Admission (initial population):**
- Ordinary `CullingLightObject` lights only. Exclude `CullingLightObjectInverse`, `CullingAdvancedLightObject`/`BaseLight`, flicker lights (`LightFlicker`/`FlickeringLights`), `IkLight`, lights in any `SceneLights` list driven by `LightSwitcherOverkill`, weapon and dynamic lights, area lights, and lights whose GameObject or component sits in a `CustomCullingCommon`/`DisablerCullingObject` list.
- Static: not parented under anything that moves.
- The light is enabled and active in hierarchy **at capture**. Never enable a light that wasn't enabled by EFT.
- Irrelevant for every consumer, not just the main camera:
  - effective intensity below Unity's 0.001 rejection because EFT's culling has dimmed it (current `intensity`, not serialized);
  - PC/FTC eligibility false;
  - not inside the optic frustum while optics are active;
  - not needed by any volumetric/flare component still wanting it.

  [INFERENCE] When EFT already writes intensity 0, Unity already discards the light; disabling only removes the walk cost. So the visual risk is limited to *transitions*, where the light becomes relevant before FTC restores it.

**Ownership and restore:**
- Restore `enabled=true` **before** EFT's culling would raise intensity, i.e. on the same transitions that make `CullingLightObject` visible again (`SetVisibility` 06004D00 / FTC eligibility reveal / optic enable). A one-frame-late restore shows as a one-frame light pop.
- **Track `LampController` switches.** EFT writes `enabled` itself on lamp switches (`TurnLights`). A blind restore must not re-enable a lamp EFT switched off while it was suppressed. Observe `LampController.Switch`/`ControlledLampGroup.SetLightState` (or the recorded `_isLightEnabled`) and relinquish on any foreign write, the same relinquish pattern as `PcLightEligibility`.
- Restore everything on Hi-Z off, raid teardown, camera loss, topology change, plugin destroy and on any exception (feature isolation: one failure turns the feature off and restores).
- Pace toggles. Each enable re-registers (`SetupHalo`/`SetupFlare`, hash insert) and each disable notifies listeners. Use a dwell time like `DisabledLodController`.

**Interop:** expose a read-only "suppressed by FTC" state (for example a queryable set or flag) so FTRays (`LocalLightPresence.cs`) keeps treating those lights as present for GI instead of "off". Record the contract in both repos' `AGENTS.md` (persisted contracts).

**Config:** an `[Experiments]` toggle, off until the matched measurement passes, like `DisableHiddenLodGroups`. Don't rename persisted keys.

## 6. Census first (no behaviour change)
A counting build in a Streets raid, aggregated over intervals, never logged per frame:
1. **Qualifying culls per frame**, by camera (main, optic, cubemap faces, other).
2. **Live lights by:**
   - type and bake output;
   - intensity band (0 / <0.001 / ≥0.001);
   - culling-object kind (ordinary, inverse, advanced, none);
   - flicker / IkLight / `SceneLights` membership;
   - enabled and activeInHierarchy;
   - FTC eligibility and EFT `IsAutocullVisible`;
   - lamp-controller owner and switch state;
   - volumetric/flare presence.
3. **Admission count** under §5's rules, the expected toggles per second, and how many lights are excluded for each reason.
4. **Light-list size,** directly: count `Light` components that are enabled and active in hierarchy (managed census). It approximates the native list; the native count itself is only readable through the list at `[0x181CF9450]`, which needs a byte-verified native read and isn't required.

## 7. Verification
- **Same-session on/off** with the toggle (FTC's matched A/D benchmark), plus an SPT-Profiler ETW capture comparing `CullLights` and `FindActiveLights` shares within one capture.
- **Visual checks:** lamp pop-in on approach and reveal, optics and night vision, flicker lamps, switched lamps (power switch events), volumetric light shafts, FTRays GI with the feature on.
- **Toggle cost:** `Behaviour::SetEnabled` / `AddToManager` / `RemoveFromManager` time in ETW should stay negligible.

## 8. Open
- The real admitted population and its share of the registered list (census).
- Culls per frame, especially optics and cubemaps, which multiply the saving.
- Whether `RemoveFromManager`'s hash tombstones accumulate or the table rebuilds. A table that only grows tombstones would keep part of the `FindActiveLights` scan cost.
- Other maps: the inventory is Streets-only.
