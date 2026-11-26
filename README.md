# FuckThisCulling

An experimental, fan-made **SPT 4.1** mod that replaces Perfect Culling's visibility decisions for supported map geometry with runtime GPU occlusion testing. It is not an official SPT, EFT, Unity, or Perfect Culling product.

Perfect Culling uses visibility baked ahead of time into map cells. That is cheap to query, but its result describes a sampled region rather than exactly what the current camera can see. FuckThisCulling tests renderer bounds against the depth actually rendered from the gameplay camera. It can suppress geometry behind the current view's walls and other opaque surfaces without extracting map meshes or baking another visibility database. **It is not proven universally faster or better than Perfect Culling.**

## Hi-Z, briefly

The GPU makes a hierarchy of the scene's depth image: each smaller level summarizes a larger patch using its farthest depth. An object's screen-space bounding rectangle can then be checked against a few hierarchy samples. If its nearest possible surface is behind everything in that rectangle, it is occluded. Results return asynchronously; the CPU confirms them over time and changes renderer state before a later gameplay-camera cull.

The default policy is deliberately more aggressive than strict occlusion: it can also remove tiny distant details and tiny visible gaps. These are visual approximations, not proof that every removed pixel was hidden.

## Requirements

- Windows x64, SPT 4.1 and the EFT **Unity 2022.3.43f1** runtime.
- **Direct3D 11**, compute shaders, and asynchronous GPU readback.
- **BepInEx 5**. BepInEx ConfigurationManager is the supported settings UI.
- A perspective, deferred gameplay camera (`FPS Camera`). Other rendering backends and camera layouts are unsupported and fail open.

## Installation

1. Close EFT. Remove any leftover `BepInEx/plugins/TarkovHiZCulling/` folder from the research plugin first. Do not merely rename its DLL or leave another copy elsewhere under `BepInEx/plugins`.
2. Extract the release ZIP into the SPT install root, preserving this layout:

   ```text
   BepInEx/plugins/FuckThisCulling/
     FuckThisCulling.dll
     FuckThisCullingTiming.dll
     fuckthisculling
     LICENSE
   ```
3. Start the game and open ConfigurationManager → **Fuck This Culling → 1. General**. Turn on NVIDIA Reflex or AMD Anti-Lag as described under [Configuration](#configuration).

The plugin no longer declares an incompatibility with the legacy research plugin (GUID `com.rootdarkarchon.tarkovhiz.research`), so BepInEx will not stop both from loading. Running both double-patches the same renderer writers; remove the legacy folder first.

## Configuration

Fresh defaults are the author's tuned values, promoted from the research configuration—not a promise of safe or optimal tuning for every map, view, GPU, or visual preference. **Enable HiZ culling is on by default and saved; the overlay is off by default.** With Enable selected, preparation starts during raid loading and ownership transfers at a valid deployment countdown or after raid start. A runtime failure disables the checkbox rather than retrying forever.

**1. General is the end-user page.** By default it shows only the **Read me first** note, **Enable HiZ culling**, the status readout, **Keep shadows of hidden objects**, **Near zone distance (m)** and **Show overlay**. Every other FuckThisCulling entry is advanced and appears only when ConfigurationManager's **Advanced settings** toggle is on. Defaults and saved keys are unchanged.

**Recommended: low-latency rendering.** Turn on **NVIDIA Reflex** in EFT's graphics settings, or **AMD Anti-Lag** in AMD Software's driver settings. Hi-Z visibility results return from the GPU a few frames late; a shorter CPU frame queue makes hidden objects reappear sooner, which reduces pop-in. This shortens how late hidden objects reappear; it is not a frame-rate claim.

| ConfigurationManager group | Important defaults and effects |
| --- | --- |
| **1. General** | End-user page: Read me first note (Reflex/Anti-Lag advice and, with Smoothie loaded, the Smoothie settings to turn off), Enable checkbox, status, **Keep shadows of hidden objects** (**off**), **Near zone distance (m)** (**0 = off**), **Show overlay** (**off**). Advanced: Actions captures, overlay corner and scale. |
| **2. What gets culled** (advanced) | Ordinary panes, intact windows, settled loot and supported movables **on**. Keep shadows of hidden objects (on **1. General**, **off**): hidden geometry may lose shadows entirely. If enabled, the **3 m** small-caster threshold (advanced) still permits smaller hidden casters to lose shadows. |
| **3. Distance culling (approximate)** (advanced) | Distance-only small-object removal **on**: diameter ≤ **0.5 m**, distance ≥ **75 m**. Tiny bounds/tiny visible-hole policy **on** beyond **50 m**, up to **16 px** bounds and **8 px²** visible area; held-renderer glimpse tolerance **32 px²**. Persisted `[Distant details] DecalVisibleSharePercent` is a float **0–100**, default **50%** (**0 = off/strict**); `DecalMinimumDistanceMetres` is a float **0–1000 m**, default **100 m**. Decal visible-share tolerance can hide partly visible mesh decals of any projected size, but never general meshes through this policy. Both settings apply on the next query, without restarting Hi-Z or rebuilding preparation. Approximate policies can remove genuinely visible details; collisions and gameplay remain active. |
| **4. Accuracy and stability** (advanced) | **8** successive occluded checks, raised as needed for native jitter coverage; seed from current Perfect Culling desired visibility **on**. General padding **0.75 m**, static padding **0.1 m**. Disproved tiny-hole memory **on**. The near-zone distance (**0 m = off**) is on **1. General**; the rest of the near zone and the near occluders (below) are advanced. |
| **5. Performance** (advanced) | **Every frame** query (staged every-second/third/fourth-frame cadences were removed in 0.4.0); change detection is always the GPU word mask. Disabled LOD groups of fully hidden objects **on**; slow off-screen behind hides **on** (existing 0.3.0 configs keep their saved `false`, see `CHANGELOG.md`). **256** applied hides/frame within up to **1024** hide-queue visits/frame (stale or already-disabled entries cost a visit, not a hide), **2086** late-object slots. Unsupported-driver recovery uses a nominal **10 s** sweep and **10 s** pause. |
| **6. Native CullingManager** (advanced) | Opt-in state-mirror loop **off**; read-only Update timings row. |
| **9. Debug** (advanced) | Debug logging **off** (extra rate-limited log lines), keep-all-visible **off** (resets off at every plugin start), test depth flip **off**, depth bias and `Visibility.DepthBiasMaxMetres` (**0.5 m**, range **0–10 m**, caps required view-depth separation; **0 = exact legacy** `DepthBias`; read when Hi-Z starts), GPU timestamps **off**, matched-benchmark timings, native CullingManager timing/validation diagnostics. |

Advanced `Visibility.OrientedBounds` defaults to **true** and is read when Hi-Z starts; **false restores axis-aligned boxes exactly**. Oriented queries retain conservative AABB gates and fall back to axis-aligned boxes when local bounds or transforms are unsuitable.

Persisted `[Near zone]` settings protect objects close to you from Hi-Z hiding, so items at doors and openings do not pop in while you peek: `DistanceMetres` (float **0–15 m**, default **0 = off**), `SidePaddingDegrees` (**5–25°**, default **15**, widens the protected view sideways), `BandBelowEyeMetres` (**0–5 m**, default **2.0**) and `BandAboveEyeMetres` (**0–5 m**, default **1.0**) limit it to roughly your own floor. They apply live. Objects inside the zone are always drawn, which gives up some culling near you; its in-game cost is unmeasured, and objects beyond the distance, very fast flicks and stairwells outside the band can still pop in. The scope view never uses the zone.

Persisted `[Near occluders]` settings ignore geometry in the centre of the screen that is closer than a threshold, so the nearby wall or door frame you are probing past does not hide what lies behind it: `IgnoreDepthMetres` (float **0–1.5 m**, default **0.75**; **0 = off**), and `IgnoreWidthPercent` and `IgnoreHeightPercent` (**0–100%**, default **33** each, the size of the centred box as a share of the screen; **0 = off** for either). `IgnoreRangeMetres` (float **10–100 m**, default **50**) caps how far that ignore reaches: an ignored near pixel is treated as geometry at this distance, so a near wall, door or scope housing still hides everything beyond it and only objects closer than the range can be revealed through it. The ignore is switched off while you aim through an optic. They apply live on the next query. This reduces pop-in on rapid peeks at the cost of some culling while standing close to walls; its in-game effect is unmeasured. Your own weapon is handled by `IgnoreActors` below.

`[Near occluders] IgnoreActors` (bool, default **on**, live on the next query) additionally stops actors from acting as occluders anywhere on screen: your weapon and arms, bots and other players (pixels EFT marks in the camera stencil as characters or hands) never hide geometry behind them, at the cost of a little culling behind characters. Actors never reveal something that is already hidden either: a hidden object stays hidden while it slides behind your weapon or a character and is only shown once non-actor pixels let it be seen (meant to stop a large scope from making every held object behind it flash back in during fast turns). It draws its own stencil mask, or reuses Fuck These FX's mask when that mod's XeGTAO has already captured one for the same camera; if the mask is unavailable the setting has no effect. Its in-game effect is unmeasured.

Existing BepInEx configs keep their persisted values for `DecalMinimumDistanceMetres` (previously 50 m) and `[Experiments] DisableHiddenLodGroups` (previously off); only fresh configs receive the new defaults (100 m and on).

Experimental, **on by default**: `[Experiments] OffscreenBehindHides` (bool, live) slowly hides **static** renderers behind you **without occlusion proof**, prioritized from directly behind fanning out sideways, via `OffscreenBehindHidesPerFrame` (**1–512**, default **32**, live). Nothing inside the camera's horizontal view plus a fixed **30°** each side (pitch ignored) is hidden by it, objects nearer than `OffscreenBehindMinDistanceMetres` (**0–500 m**, default **50**, live; **0** = no radius) are never newly hidden, and loot, doors, windows, movables and Perfect Culling details that PC itself currently hides are excluded. Perfect Culling details that PC's live visibility leaves drawn (the uncertain-detail follower) are taken over and hidden, and handed straight back to PC when they reveal. Anything entering the view cone, or becoming visible/uncertain, reveals immediately, but a flick of more than about 30° between one result and the next can show pop-in, and hidden casters behind you lose their shadows unless they are within `PreservedShadowRadiusMetres` of you. Turning the setting off reveals everything at once. No measurements exist yet.

Start-read settings require turning Hi-Z off and back on; some eligibility/detail changes safely rebuild it automatically. See the [setting lifetime table](docs/architecture.md#setting-lifetimes) before tuning advanced options. To avoid intentional detail removal, select `Conservative`, disable `CullSmallObjectsByDistance`, and set `DecalVisibleSharePercent=0`; to retain all hidden casters' shadows, set `PreservedShadowRadiusMetres=200` and `PreservedShadowMinDiameterMetres=0` (hidden casters beyond the radius still lose their shadows). This is distinct from disabling Hi-Z altogether. Decal settings are a clean cutover: obsolete general-object tolerance keys are ignored, not migrated.

## Compare A and D

- **A:** Enable unchecked → vanilla Perfect Culling, with owned state restored.
- **D:** Enable checked → runtime Hi-Z owns supported geometry; Perfect Culling's dynamic grid remains alive for observed players/bots.

B and C were removed in research **0.1.28**. These letters are comparison labels, not a four-mode menu. A/D switching is available from the Enable checkbox; returning to D requires preparation again. For a fair comparison, use matched camera motion, map, weather/time, settings and measurement windows. Turn off the overlay and captures for final whole-frame timing. A renderer census or Hi-Z-only GPU timestamp is not an FPS gain.

## Benefits, tradeoffs, and limitations

Research observed tight colour-geometry suppression at particular wall views, identified/fixed GPU mapping and temporal correctness problems, and reduced specific CPU bookkeeping costs. Those observations do **not** establish a matched current-version whole-frame win. [History](docs/history.md) separates measured workloads from hypotheses.

- Queries use the current view rather than a baked cell; the tradeoff is GPU work, asynchronous latency, CPU processing and native renderer writes.
- Default tiny-detail, decal visible-share, distance-only and shadow-suppression policies trade visible detail/shadows for less rendering. Strict depth culling alone does not explain every default hide.
- Decal visible-share tolerance (enabled by default) applies only when a mesh renderer has a nonempty shared-material list and **every** material has a shader whose name starts with `Decal/` (ordinal, case-sensitive). Missing materials/shaders or mixed materials do not qualify. General visible occluders are excluded: hiding their depth can expose geometry behind them. At one Customs pose the broader experiment produced **+575 drawn versus −71 hidden** renderers; this is not a general performance result. Mesh decals lie on drawn surfaces, but decal-only visual quality and performance still need measurement.
- Preparation is currently **blocking** work in loading Updates, followed by a blocking handoff. Loading-screen scheduling does not make that work free; enabling in a running raid can hitch.
- Late loot and other supported lifecycle changes can be registered, but discovery is not universal. Unknown physics/animation drivers and capacity-overflow objects stay visible. The tuned reserve of 2086 may be too small for some raids.
- **Players, bots and their held/worn equipment are never culled by Hi-Z.** They still use the game's Perfect Culling dynamic-grid path. That integration and the newest startup seed require live-raid validation.
- Procedural glass stays with its native system; transparent panes are not reliable occluders. Secondary cameras restore geometry rather than sharing the FPS camera's occlusion decisions.
- PC-baked light eligibility follows completed bake-group visibility conservatively in D, not Hi-Z; native distance/frustum/fade/switch policy remains in control. Shadow, optic, lighting and lifecycle edge cases remain experimental.

### Compatibility

FuckThisCulling detects Smoothie (GUID `com.tominocz.smoothie`). When it is loaded, the F12 **1. General** Read me first note lists the Smoothie settings to turn off, with their current on/off state read from Smoothie's config. FTC never writes Smoothie's settings. The Smoothie notes below come from reading its source (`TominoCZ/Smoothie`, commit `748cf2d`) against FTC's source; they have **not** been reproduced in a live raid.

- **Incompatible: Smoothie's depth culling, section `3. Other fixes`.** `Hide objects covered by nearer ones (experimental)` (`HideCovered`) hides static level renderers with `forceRenderingOff` (or `shadowCastingMode = ShadowsOnly`) from its own depth test. Its dependants `Covered objects also stop casting shadows` and `Skip lamps lighting only covered areas` go with it. This writes the same renderer state FTC owns, from a different occlusion signal.
- **Stuck-hide risk (code reading).** FTC's handoff records every renderer's `enabled`, `forceRenderingOff` and `shadowCastingMode` as a baseline (`PcGeometryGate.CaptureRendererBaseline`), treats an already-hidden baseline as a native hide, and writes the baseline back verbatim when FTC is turned off or torn down. It does not check who set those flags. Smoothie scans and starts hiding about 10 s into a raid, so a baseline captured after that point (enabling FTC or preparing again mid-raid, or a late-registered renderer) can record a Smoothie hide. Smoothie's restore (`DepthCulling.Show`) later clears `forceRenderingOff` without checking that the flag is still its own. If that happens before FTC's restore, FTC re-applies the stale hide; Smoothie's hide path skips renderers that are already force-off, so it does not clear it again. The object can then stay hidden or shadows-only. That last step is inferred from the code, not observed.
- **Not recommended: Smoothie's LOD skipping.** `Skip LOD work for objects you cannot see` (`SkipOutOfView`) and `Skip LOD work for objects too far to draw` (`SkipTooFar`) force static LOD groups to an empty level. Smoothie treats a group whose baked renderers all have `enabled == false` as switched off by the game's baked visibility, and lifts that only from a Harmony prefix on `PerfectCullingCrossSceneGroup.UpdateSwitchQueues` (`LodCulling.SwitchPatch`). FTC hides PC details with `enabled = false` and suppresses that writer while engaged. Whether Smoothie's prefix still runs then is **not verified**, so groups hidden by FTC may be forced empty and not restored.
- **Recommended Smoothie settings with FTC:** `HideCovered` **off**, `SkipOutOfView` **off** (`SkipTooFar` only applies when it is on). Set them before the raid. Turning them off in the F12 menu makes Smoothie restore what it hid (`Plugin.ApplyFixes`).
- **No overlap found, but untested together:** Smoothie's `HideCulledWeapons` and `SimplifyDistant` write `forceRenderingOff` only on bot weapons and gear (`HandsCulling`, `DistantDetail`), and FTC never culls players, bots or their equipment. Other Smoothie settings, including the bot animation settings and `Faster engine culling loops`, were not analysed for interaction with FTC.

## Fika

FuckThisCulling runs in Fika raids. Visibility is decided and applied by each client's own plugin instance against its own gameplay camera. A Fika host raid and joining clients were exercised on 2026-10-30 (see [performance-correctness-handoff](docs/performance-correctness-handoff.md)). Headless hosting is **not tested**: the code has no headless detection, so treat a headless server as unverified.

## Build from source

Install a .NET SDK supporting the solution/`netstandard2.1`, MSVC x64 tools, and an SPT install for references. The `TARKOV_SPT_INSTALL` environment variable names the SPT install; override it for one build with `-p:SptInstallPath=<SPT-root>`.

```powershell
dotnet build FuckThisCulling.slnx -c Release
./scripts/Build.ps1
```

The first command builds the managed plugin; the second verifies the compute-bundle receipt, builds native timing, checks metadata and packages the distributable. Shader changes require the optional Unity 2022.3.43f1/TarkovRebuild bridge workflow. Installation is explicit (`-Install`) and must never target a running game. [Development guide](docs/development.md) covers prerequisites, fixtures, assets, packaging and measurement.

## Documentation

- [Architecture and runtime invariants](docs/architecture.md)
- [Development, fixtures and profiling](docs/development.md)
- [Historical research and version timeline](docs/history.md)
- [Coding-agent instructions](AGENTS.md)

MIT licensed; see [LICENSE](LICENSE). No game assemblies or extracted game assets are distributed by this repository.
