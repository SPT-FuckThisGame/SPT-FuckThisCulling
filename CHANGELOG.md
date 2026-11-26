# Changelog

Full dated record: [docs/history.md](docs/history.md). Decisions D1–D9 are in `docs/history.md#040-cleanup-decisions-2026-11-02`.

## Unreleased

### Added
- Setting `[Near occluders] IgnoreRangeMetres` (live, 10–100, default 50).
- `1. General` **Read me first** note (`General/Notes`, drawer only; its empty value is the only thing saved): recommends NVIDIA Reflex or AMD Anti-Lag, which shortens how late hidden objects reappear (pop-in); not a frame-rate change. Unverified in game.
- Smoothie settings probe (`Interop/SmoothieCullingFixes.cs`): with `com.tominocz.smoothie` loaded, the note lists the Smoothie `3. Other fixes` settings FTC advises turning off, with their current on/off state. FTC only reads Smoothie's config. Unverified in game.

### Changed
- The plugin's display name (ConfigurationManager title, load log line) is now "Fuck This Culling". GUID, config file, section and key names and the install folder are unchanged.
- Distant-detail pixel limits (`MaximumBoundsDiameterPixels`, `MaximumVisibleAreaPixels`, `HeldGlimpseAreaPixels`) are now defined at a 1440p, 75° vertical FOV reference view and scale down automatically at lower display resolutions and wider FOVs, so they hide the same view angle instead of a larger one. At 1080p with a 90° FOV (only possible with a FOV mod) the default 16 px becomes about 9.2 px; 1440p and above at 75° or narrower are unchanged. Defaults and saved values are unchanged. The census summary records `detail_threshold_scale`. Unverified in game.
- Config menu: `1. General` is now the end-user page (Read me first, Enable, Status, Keep shadows of hidden objects within (m), Near zone distance, Show overlay). Every other entry is `advanced` and appears with ConfigurationManager's Advanced settings toggle; categories 2–6 and 9 are unchanged. Display metadata only: section and key names, defaults and ranges are unchanged.
- Hidden objects keep their shadows by distance instead of all-or-nothing: new live setting `Suppression/PreservedShadowRadiusMetres` (default 50, range 0–200, 0 = off) replaces `Suppression/PreserveShadows` (removed once from saved configs; the old default was off, so the new default adds shadow draw work near the player and larger values keep more shadows). An engine-owned hidden entry keeps its shadow (colour hidden) while the nearest point of its unpadded bounds is within the radius of the gameplay camera (5 m hysteresis) and it passes `PreservedShadowMinDiameterMetres`; a paced, budgeted sweep converts hides to and from shadow-only as you move, and shadow proxies/PC shadow LODs follow the same radius (also for details that cast no shadow themselves). Details already followed by the behind/uncertain follower are decided once and stay shadowless until their lane changes. Mode A is unaffected. Unverified in game.
- Status drawer shows the `Depth Y` line only when `FlipDepthYForTesting` is on.
- `[Near occluders]` ignore no longer treats an ignored near pixel as infinitely far, which revealed everything behind any near wall, door or scope housing up to the far plane (mass reveals and slow culling rebuilds). It now reads as geometry at the new `IgnoreRangeMetres` distance (10–100 m, default 50), so only objects nearer than that can be revealed through the ignored box. The ignore is also off while an optic is aimed (the weapon and scope are already covered by `IgnoreActors`). Unverified in game.
- Optic margin ring: FPS-occluded geometry that the scope does not see but that lies inside the margin cone now always keeps its current state (hold, reason 34). The reveal-after-motion fallback (more than `MotionToleranceMetres` from the scope-in position) is removed, because with `IgnoreActors` the occlusion left inside the cone is real world geometry or the actor hold; a scoped census had shown 24.4k ring reveals covering most of the screen after moving more than 1.5 m. The cone is now 1.15x the scope's field of view (capped at 75°) and is no longer widened by the lens footprint. Unverified in game.
- Internal refactor of the engine, the Perfect Culling gate and the diagnostics into single-owner components (`docs/FTC_REFACTOR_PLAN_AMENDMENTS_PLAN_MERGED.md`). Behaviour, persisted settings, census/trace output and mode values are unchanged; measured CPU cost per consume is about 3–5% higher in Editor captures.
- Less managed garbage on the main thread in raids. In FuckThisGarbage captures, FTC 0.4.4 allocated 7–28 MB per 30 s, mostly from re-walking animating owners (most likely doors and containers that bots open anywhere on the map) every frame. Owner inspections are now coalesced: the first hook after a quiet spell inspects at once, and a burst of hooks waits until the owner has been quiet for 0.25 s, with at least one inspection per second while the burst lasts. Every hook still makes the owner's renderers visible immediately. Owner walks reuse their walker and candidates, and re-registration reuses retired slot records. Disabled-LOD membership checks (`GetLODs`, which allocates) are capped at 8 per frame when groups are disabled. The follower ledgers are presized at handoff, the FPS-camera name check is cached, and the overlay's `OnGUI` skips the layout pass. New runtime counters split owner inspections by owner kind. Unverified in game.
- Further managed-garbage cuts: renderer material classification no longer allocates a `Material[]` and shader-name strings per renderer (shared materials are read into a reused list and the shader-name tests are cached per shader), and the disabled-LOD membership backstop (`GetLODs` allocates) now runs two checks per 0.05 s of real time instead of two per frame, so its garbage no longer scales with the frame rate (at most 40 checks/s; was 120/s at 60 fps). Classification results are unchanged. Unverified in game.
- Less CPU in the paced Perfect Culling steps and no state-mirror cost by default. The follower (512), light (512) and retained (64) steps per frame now prove a bake-group component's scene liveness once per step loop instead of once per step, read each renderer's `enabled`/`forceRenderingOff` once per decision and reuse the ledger record they already fetched; the hidden-renderer restore skips native getters whose ledger terms already decide, and the Hi-Z query recording reuses cached pyramid-level sizes and render-target identifiers instead of reading them every frame. The six state-mirror Harmony hooks on `CullingObject.SetVisibility` and friends are now patched only while `StateMirrorLoop` is on (default off) and unpatched when it is turned off, so vanilla `CullingManager.Update` no longer pays them. Behaviour is unchanged. Unverified in game.

### Fixed
- In Hi-Z mode, dark square "shadow" boxes could appear at building entryways and under bridges, and they did not follow where you went. They are EFT's ambient stencil-shadow volumes, which normally get a fill light (`AnalyticSource`) that Perfect Culling switches on and off with its bake groups. Hi-Z blocked that switch, so every fill light stayed as it was when Hi-Z started for the rest of the session. Hi-Z now drives those fill lights from Perfect Culling's visibility data the same way it drives baked lights, and restores their original state when Hi-Z is switched off. Unverified in game.
- Dying in a raid switched Hi-Z off for the rest of the raid in one frame (a lag spike when Fika's spectator camera took over), because local death counted as raid end. An active engine now keeps running through death and Fika spectating on the same FPS camera until the raid actually ends; preparation and activation still need an alive player. Unverified in game.
- IgnoreActors stopped working after Hi-Z was switched off and on again in a raid: the bundle unload destroyed the cached actor-mask shader, and the next activation reused it. The shader is now re-resolved after every bundle unload.
- Hi-Z preparation could throw when a static shadows-only sibling proxy was destroyed between the map walk and the shadow-group preparation; the destroyed proxy is now skipped.
- Reworked and custom maps whose scenes load from outside `/Locations/` (for example the Manimal Lighthouse rework, `Assets/Lighthouse/TestScenes/*_ML.unity`) were not walked by Hi-Z. Their Perfect Culling details stayed hidden under the gate's paced follow of PC's decode and came back one by one over many seconds, while Hi-Z reported no renderer changes. A scene now also counts as part of the map when it hosts an EFT `LocationScene` component, as every vanilla non-Arena location scene does. Unverified in game.
- Hi-Z could hide and reveal thousands of renderers per second at a standing view when the scope's optic camera was already rendering when Hi-Z started. The occluded-confirmation requirement is only taken from the TAA/DLSS/FSR settings while no optic is live, so in that case it stayed at zero: a single occluded sample hid an object (ignoring `OccludedConfirmationQueries`), and lanes whose result depends on their own hidden state flipped every frame. Aiming in and out once cleared it. The requirement is now adopted on the first consume even while the optic is live. Unverified in game.

## 0.4.0

Cleanup release. Persisted section and key names, A=0 / D=3 mode values and the plugin GUID are unchanged.

### Removed
- Settings (17 keys, `RemovedSettings` in `src/FuckThisCulling/Plugin.Settings.cs`; saved values are dropped on load): `Visibility/StabilizeStationaryVisibilityInD`, `Visibility/StartDFromCurrentPerfectCullingVisibility`, `Experiments/ForceHiddenLodGroups`, `Motion anticipation/LeanMarginMaxPercent`, `Motion anticipation/TurnLeadMaxDegrees`, `Controls/Mode`, `General/Enabled`, `Eligibility/TreesOnlyInB`, `Startup/StartupLoadingBudgetMs`, `Startup/StartupRaidPreparationBudgetMs`, `Startup/StartupRaidHandoffBudgetMs`, `Distant details/LargeObjectVisibleSharePercent`, `Distant details/LargeObjectMinimumDistanceMetres`, `Experiments/QueryCadence`, `Experiments/ChangeDetection`, `Controls/ShadowExperimentScope`, `Instrumentation/OpticDepthProbe`.
- Staged query cadences (D1) and CPU change detection (D2). The GPU word mask stays, with a full-scan resync.
- Shadow upper-bound experiment (D3) and optic depth probe (D4).
- Legacy GUID chain and legacy config import (D7). Running the old TarkovHiZ identity beside this plugin is unsafe.
- `docs/migration.md`, `docs/removed/` (archived forced-LOD patch).

### Changed
- `Experiments/OffscreenBehindHides` defaults to on (D5). Existing configs keep a saved `false`; enable it manually to get the new default. Acceptance was preliminary and visual only, not measured.
- `Experiments/DisableHiddenLodGroups` defaults to on. Existing configs keep their saved value.
- `Controls/KeepAllResearchGeometryVisible` moved to the `9. Debug` category and resets to off at each start (D6).
- Categories renumbered.
- `Debug/Logging` (default off, at most 20 lines/s) gates the diagnostic log; the default log is minimal.
- Captures are written under `BepInEx/config/FuckThisCulling/captures/`.
- Packaging: `FuckThisCulling-<semver>-SPT4.1-<treehash12>.zip` with a `<zip>.receipt.json` beside it (no receipt in the payload). Install does not create backups. `-UseExistingBuild` is now `-SkipBuild`.
- Build environment variables: `TARKOV_SPT_INSTALL`, `TARKOV_UNITY_RECOMP` and `TARKOV_UNITY_SPT_RUNTIME` replace `SPT_INSTALL_PATH` and `FTC_UNITY_PROJECT`.
- Source reorganized into folders whose namespaces match them (`Engine/`, `PerfectCulling/`, `Diagnostics/`, `Overlay/`, `Native/`, `Interop/`); partial-class files are named `<Class>.<Aspect>.cs`. Behaviour is unchanged.

### Known
- A mid-raid enable causes a one-time hitch (D8, accepted).

## 0.3.0

- Near-zone CQB option (default off; 0 since commit `6376821`).
- Disabled hidden LOD groups, actor hold and PC-gate LOD disabling.
- Motion anticipation experiment. Its FPS lean margin and turn lead were removed later (kata `h9wb`).
- Forced-LOD experiment, removed in 0.4.0 (see history).
