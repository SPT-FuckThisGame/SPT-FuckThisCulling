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

1. Close EFT. If migrating, **remove `BepInEx/plugins/TarkovHiZCulling/` first**. Do not merely rename its DLL or leave another copy elsewhere under `BepInEx/plugins`.
2. Extract the release ZIP into the SPT install root, preserving this layout:

   ```text
   BepInEx/plugins/FuckThisCulling/
     FuckThisCulling.dll
     FuckThisCullingTiming.dll
     fuckthisculling
     LICENSE
     build-receipt.json
   ```
3. Start the game and open ConfigurationManager → **FuckThisCulling → 1. Hi-Z culling**.

The plugin declares `BepInIncompatibility` with the legacy research GUID. BepInEx refuses to load the new plugin while that legacy plugin is present. The installer also refuses to install while the legacy folder exists; it never deletes it for you. See [migration](docs/migration.md).

## Configuration

Fresh defaults are the author's tuned values, promoted from the research configuration—not a promise of safe or optimal tuning for every map, view, GPU, or visual preference. **Enable HiZ culling is on by default and saved; the overlay is off by default.** With Enable selected, preparation starts during raid loading and ownership transfers at a valid deployment countdown or after raid start. A runtime failure disables the checkbox rather than retrying forever.

On first run, if the new configuration file does not exist, the legacy configuration is copied once. Existing values therefore take precedence over fresh defaults; the old file is left untouched. Unknown/orphaned keys are not used.

| ConfigurationManager group | Important defaults and effects |
| --- | --- |
| **1. Hi-Z culling** | Enable checkbox, status, Actions captures; overlay **off**. |
| **2. What gets culled** | Ordinary panes, intact windows, settled loot and supported movables **on**. Preserve shadows **off**: hidden geometry may lose shadows entirely. If enabled, the **3 m** small-caster threshold still permits smaller hidden casters to lose shadows. |
| **3. Distance culling (approximate)** | Distance-only small-object removal **on**: diameter ≤ **0.5 m**, distance ≥ **75 m**. Tiny bounds/tiny visible-hole policy **on** beyond **50 m**, up to **16 px** bounds and **8 px²** visible area; held-renderer glimpse tolerance **32 px²**. Persisted `[Distant details] DecalVisibleSharePercent` is a float **0–100**, default **50%** (**0 = off/strict**); `DecalMinimumDistanceMetres` is a float **0–1000 m**, default **100 m**. Decal visible-share tolerance can hide partly visible mesh decals of any projected size, but never general meshes through this policy. Both settings apply on the next query, without restarting Hi-Z or rebuilding preparation. Approximate policies can remove genuinely visible details; collisions and gameplay remain active. |
| **4. Accuracy and stability** | **8** successive occluded checks, raised as needed for native jitter coverage; seed from current Perfect Culling desired visibility **on**. General padding **0.75 m**, static padding **0.1 m**. Stationary visibility stabilization **off**; disproved tiny-hole memory **on**. Advanced `Visibility.DepthBiasMaxMetres` defaults to **0.5 m** (range **0–10 m**), capping required view-depth separation; **0 = exact legacy** `DepthBias` comparison. A smaller `DepthBias` still applies near the camera; read when Hi-Z starts. |
| **5. Performance** | **Every frame** query to reduce interior pop-in; staged every-second/third/fourth-frame options remain available to trade more pop-in for lower per-frame cost. Experimental GPU word masks, disabled LOD groups of fully hidden objects **on**, **256** new hides/frame, **2086** late-object slots. Unsupported-driver recovery uses a nominal **10 s** sweep and **10 s** pause. |
| **6. Debug** | Keep-all-visible **off**, test depth flip **off**, GPU timestamps **off**. Debug visibility resets off at launch. |

Advanced `Visibility.OrientedBounds` defaults to **true** and is read when Hi-Z starts; **false restores axis-aligned boxes exactly**. Oriented queries retain conservative AABB gates and fall back to axis-aligned boxes when local bounds or transforms are unsuitable.

Persisted `[Near zone]` settings protect objects close to you from Hi-Z hiding, so items at doors and openings do not pop in while you peek: `DistanceMetres` (float **0–15 m**, default **7.5**; **0 = off**), `SidePaddingDegrees` (**5–25°**, default **15**, widens the protected view sideways), `BandBelowEyeMetres` (**0–5 m**, default **2.0**) and `BandAboveEyeMetres` (**0–5 m**, default **1.0**) limit it to roughly your own floor. They apply live. Objects inside the zone are always drawn, which gives up some culling near you; its in-game cost is unmeasured, and objects beyond the distance, very fast flicks and stairwells outside the band can still pop in. The scope view never uses the zone.

Existing BepInEx configs keep their persisted values for `DecalMinimumDistanceMetres` (previously 50 m) and `[Experiments] DisableHiddenLodGroups` (previously off); only fresh configs receive the new defaults (100 m and on).

Start-read settings require turning Hi-Z off and back on; some eligibility/detail changes safely rebuild it automatically. See the [setting lifetime table](docs/architecture.md#setting-lifetimes) before tuning advanced options. To avoid intentional detail removal, select `Conservative`, disable `CullSmallObjectsByDistance`, and set `DecalVisibleSharePercent=0`; to retain all hidden casters' shadows, enable `PreserveShadows` and set `PreservedShadowMinDiameterMetres=0`. This is distinct from disabling Hi-Z altogether. Decal settings are a clean cutover: obsolete general-object tolerance keys are ignored, not migrated.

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

See [known issues and validation gaps](docs/known-issues.md) before relying on the mod.

## Build from source

Install a .NET SDK supporting the solution/`netstandard2.1`, MSVC x64 tools, and an SPT install for references. Configure `SptInstallPath` through an MSBuild property, gitignored `Directory.Build.local.props`, or `SPT_INSTALL_PATH`.

```powershell
dotnet build FuckThisCulling.slnx -c Release
./scripts/Build.ps1
```

The first command builds the managed plugin; the second verifies the compute-bundle receipt, builds native timing, checks metadata and packages the distributable. Shader changes require the optional Unity 2022.3.43f1/TarkovRebuild bridge workflow. Installation is explicit (`-Install`) and must never target a running game. [Development guide](docs/development.md) covers prerequisites, fixtures, assets, packaging and measurement.

## Documentation

- [Architecture and runtime invariants](docs/architecture.md)
- [Development, fixtures and profiling](docs/development.md)
- [Known issues](docs/known-issues.md)
- [Historical research and version timeline](docs/history.md)
- [Migration from the research plugin](docs/migration.md)
- [Coding-agent instructions](AGENTS.md)

MIT licensed; see [LICENSE](LICENSE). No game assemblies or extracted game assets are distributed by this repository.
