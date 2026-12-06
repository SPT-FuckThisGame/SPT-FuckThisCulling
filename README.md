# Fuck This Culling (FTC)

An experimental, fan-made **SPT 4.1** mod that replaces Perfect Culling's visibility decisions for map geometry with a live GPU occlusion test. It is not an official SPT, EFT, Unity, or Perfect Culling product.

Tarkov decides what to draw from visibility baked ahead of time into map cells. That is cheap, but it describes a whole region rather than what your camera can actually see, so the game still draws plenty of stuff behind the wall right in front of you. FTC tests map objects against the depth your camera actually rendered and stops drawing the ones that are hidden behind walls and other solid surfaces. The main gain is CPU time in places where the game is CPU-limited. **It is not proven faster everywhere**, and results depend on the map, the view and your hardware.

By default FTC is a little more aggressive than strict occlusion: it also drops tiny distant details and objects behind you. Collisions and gameplay are untouched; only drawing changes.

## Requirements

- **SPT 4.1 / EFT build 40743**, Windows x64
- **Direct3D 11** (the game's default renderer)
- **BepInEx ConfigurationManager** to change settings through F12

## Installation

1. Close the game.
2. Download a release ZIP from [GitHub Releases](https://github.com/rootdarkarchon/SPT-FuckThisCulling/releases).
3. Extract it into your SPT installation folder, merging the `BepInEx` folder. You should end up with `BepInEx/plugins/FuckThisCulling/`.
4. Start the game and open **F12 > Fuck This Culling > 1. General**.

When updating, replace the whole `BepInEx/plugins/FuckThisCulling` folder. Your settings stay in `BepInEx/config/com.rootdarkarchon.fuckthisculling.cfg`.

If you used the old research plugin, delete its `BepInEx/plugins/TarkovHiZCulling/` folder first. Running both breaks culling.

## Settings

FTC is on by default. Everything you normally need is on the **1. General** page:

| Setting | Default | What it does |
| --- | --- | --- |
| **Read me first** | | Short notes, including which Smoothie settings to turn off when Smoothie is installed. |
| **Enable HiZ culling** | on | Turns FTC on or off. Off gives you the vanilla game's culling back; switching it on again mid-raid prepares again and can hitch. |
| **Status** | | Shows whether FTC is preparing, active or switched off after an error. |
| **Keep shadows of hidden objects within (m)** | 50 | Hidden objects closer than this still cast their shadow. Higher keeps more shadows and costs more; 0 drops all shadows of hidden objects. |
| **Near zone distance (m)** | 0 (off) | Always draws objects this close to you, which reduces pop-in when peeking around doors and corners, at the cost of some culling. |
| **Show overlay** | off | Shows an on-screen readout of what FTC is doing. |

**Recommended: turn on NVIDIA Reflex** in EFT's graphics settings, or **AMD Anti-Lag** in AMD Software. FTC's results come back from the GPU a few frames late; a shorter frame queue makes hidden objects reappear sooner, so you see less pop-in.

All other settings are advanced and appear only after ticking **Advanced settings** in F12. They are described in the [configuration reference](docs/configuration.md). To make FTC less aggressive about small and distant details, see [Saved values and less aggressive culling](docs/configuration.md#saved-values-and-less-aggressive-culling).

## What to expect

- **Pop-in.** Objects that come into view need a few frames before they are drawn again. You may notice it on fast turns, quick peeks, and while flicking through a scope. Reflex/Anti-Lag and the near zone help.
- **Missing small details and shadows.** Tiny distant objects, some decals and the shadows of hidden objects farther than the shadow radius can disappear on purpose.
- **Loading.** FTC prepares during raid loading, which adds some loading time. Turning it on mid-raid can cause a hitch.
- **Players, bots and their gear are never culled by FTC.** The game keeps handling them as usual.
- **Fails safe.** On an unsupported setup or after an error, FTC switches itself off and hands everything back to the game's own culling.

To judge whether it helps on your machine, compare the same spot with **Enable HiZ culling** off and on, with the overlay off. Shadow, scope, lighting and late-loot edge cases are still experimental.

## Compatibility

- **Smoothie:** turn off `3. Other fixes` → `Hide objects covered by nearer ones (experimental)`. It hides the same objects FTC does, from its own depth test, and the two can leave objects stuck hidden. Also turn off `Skip LOD work for objects you cannot see` (which also disables `Skip LOD work for objects too far to draw`). Change them before the raid. When Smoothie is installed, FTC's **Read me first** note lists these settings with their current state. Found by reading both mods' code, not reproduced in a raid; [details](docs/configuration.md#smoothie-code-reading-details).
- **ODT-EngineFixes:** works with FTC's default settings. Only if you turn on `6. Native CullingManager` → `Skip untouched objects (state mirror)` or the CullingManager timing options in `9. Debug`, also turn off EngineFixes' `2. Visibility, Lighting, and Shadows` → `Speed up visibility and light range checks` (tick **Advanced settings** in F12). Found by reading EngineFixes 0.21.4's code.
- **COTI thermal:** supported. COTI's thermal views use FTC's culling instead of resetting it every frame.
- **Fuck These FX:** FTC reuses FTFX's character mask when its XeGTAO is on.
- Other mods that render the map through extra cameras may make FTC show hidden objects again for those cameras, which costs performance but does not break visuals.

## Fika

Works with Fika. Each player's own FTC decides what to draw for their own camera, so install it on every client that wants it. A Fika host and joining clients were tested. Headless hosting is not tested and FTC has no special handling for it.

## Bug reports

Report problems on [GitHub Issues](https://github.com/rootdarkarchon/SPT-FuckThisCulling/issues). Include your FTC version, map, what you saw and where, whether turning **Enable HiZ culling** off fixes it, a screenshot if it helps, and `BepInEx/LogOutput.log`.

## Build from source

Requires a .NET SDK that supports the solution (`netstandard2.1`), MSVC x64 tools and an SPT install for references. The `TARKOV_SPT_INSTALL` environment variable names the SPT install; override it for one build with `-p:SptInstallPath=<SPT-root>`.

```powershell
dotnet build FuckThisCulling.slnx -c Release
./scripts/Build.ps1
```

The first command builds the managed plugin; the second verifies the compute-bundle receipt, builds native timing, checks metadata and packages the release ZIP. Shader changes need the Unity 2022.3.43f1 bridge workflow. The [development guide](docs/development.md) covers prerequisites, fixtures, assets, packaging and measurement.

## Documentation

- [Configuration reference](docs/configuration.md)
- [Architecture and runtime invariants](docs/architecture.md)
- [Development, fixtures and profiling](docs/development.md)
- [Historical research and version timeline](docs/history.md)
- [Changelog](CHANGELOG.md)

MIT licensed; see [LICENSE](LICENSE). No game assemblies or extracted game assets are distributed by this repository.
