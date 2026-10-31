# Migration from the research plugin

FuckThisCulling 0.2.0 promotes the standalone **Tarkov Hi-Z Culling Research 0.1.36** implementation into its own repository. Algorithms, safety/ownership logic, A/D metric values and restoration remain the same; identity/paths change, the author's tuned settings become fresh defaults, legacy config import is added, and simultaneous legacy loading is explicitly rejected. This is not a new measured performance result.

## Deploy without loading both plugins

1. Close EFT; do not replace loaded managed/native DLLs.
2. Remove **`BepInEx/plugins/TarkovHiZCulling/`** from the SPT installation. Keep any wanted captures/backups outside the plugin-loading tree. Also remove stray copies of the old plugin DLL elsewhere under `BepInEx/plugins`.
3. Extract the new release at the SPT root, producing `BepInEx/plugins/FuckThisCulling/` with the managed DLL, native timing DLL, extensionless compute bundle, LICENSE and build receipt.
4. Leave the old config in `BepInEx/config` if you want its values imported. Launch the game and inspect FuckThisCulling in ConfigurationManager. Check logs for import status, activation and any failure/fallback.

`Plugin` declares `[BepInIncompatibility(PluginInfo.LegacyGuid)]`. **BepInEx refuses to load the new plugin while the legacy GUID is present**; it is not safe to run both and rely on patch ordering. `scripts/Build.ps1 -Install` additionally refuses the legacy folder and a running game. It does not remove old files or close the game for you. Deployment always requires authorization.

## Configuration import

New file: `BepInEx/config/com.rootdarkarchon.fuckthisculling.cfg`.

In `Plugin.Awake`, before binding settings:

- If the new cfg is **absent** and `com.rootdarkarchon.tarkovhiz.research.cfg` exists beside it, copy the legacy file and reload it.
- If the new cfg already exists, do not overwrite/merge it and do not reimport on every launch.
- The legacy file is untouched. Import errors log a warning and continue with defaults.
- Matching persisted section/key names retain their old values, even where those values differ from promoted defaults. Unknown/orphaned keys are ignored by runtime binding, not emulated.

Old `Controls/Mode`, `General/Enabled`, `Eligibility/TreesOnlyInB` and removed `Startup/*BudgetMs` keys do not control the current plugin. Current mode is the saved `Controls/EnableHiZCulling` checkbox. `Controls/KeepAllResearchGeometryVisible` is deliberately retained by name but resets false at launch.

Fresh configs enable Hi-Z, approximate distance/detail culling, the every-frame/GPU-mask path and disabled LOD groups of fully hidden objects (`DisableHiddenLodGroups`); shadow preservation, the overlay and GPU timestamps default off. Staged cadence options remain available to trade more interior pop-in for lower per-frame cost. Existing configs keep their persisted values for `DecalMinimumDistanceMetres` (previously 50 m) and `DisableHiddenLodGroups` (previously off). An imported configuration may differ. Review [README defaults](../README.md#configuration) rather than assuming import resets every setting.

## Renamed payloads and identifiers

The legacy column below names the old plugin only. The new identity is defined once in `Directory.Build.props`; the table is a deployment reference, not another source of code constants.

| Item | Legacy research plugin | Standalone |
| --- | --- | --- |
| Install folder | `BepInEx/plugins/TarkovHiZCulling/` | `BepInEx/plugins/FuckThisCulling/` |
| Managed DLL / namespace | `TarkovHiZCulling.dll` / `TarkovHiZCulling` | `FuckThisCulling.dll` / `FuckThisCulling` |
| Native DLL / DllImport | `TarkovHiZTiming.dll` / `TarkovHiZTiming` | `FuckThisCullingTiming.dll` / `FuckThisCullingTiming` |
| Bundle file / bundle name | `tarkovhiz` | `fuckthisculling` |
| Bundle asset key | `Assets/Editor/TarkovHiZCullingBuild/Visibility.compute` | `Assets/Editor/FuckThisCullingBuild/Visibility.compute` |
| Plugin GUID | `com.rootdarkarchon.tarkovhiz.research` | `com.rootdarkarchon.fuckthisculling` |
| Coverage Harmony owner | `com.rootdarkarchon.tarkovhiz.coverage` | `PluginInfo.Guid + ".coverage"` |
| PC static-writer Harmony owner | `com.rootdarkarchon.tarkovhiz.pc-static-writers` | `PluginInfo.Guid + ".pc-static-writers"` |
| PC decode Harmony observer | Legacy static-writer owner + `.decode` | New static-writer owner + `.decode` |
| Config file | `com.rootdarkarchon.tarkovhiz.research.cfg` | `com.rootdarkarchon.fuckthisculling.cfg` |
| Asset build output variable | `TARKOV_HIZ_ASSET_OUTPUT` | `FTC_ASSET_OUTPUT` |
| Editor builder class | `TarkovHiZBuildAssets` | `FuckThisCullingBuildAssets` |

Do not rename an old bundle on disk as a migration shortcut: its internal compute asset key must also match. Build/use the new package and matching bundle receipt.

## Intentionally unchanged

- Persisted config **sections and keys**, including `KeepAllResearchGeometryVisible`, so existing values map directly. ConfigurationManager display categories may be clearer than those persisted names.
- A=0 and D=3 metric values. B/C modes were already removed in 0.1.28; no compatibility menu is added.
- Compute kernel names, native `ftfx25_*` exports, EFT/Perfect Culling type/member names and their external contracts.
- Plugin-relative `captures/`, capture schemas and runtime algorithms/safety thresholds except the explicitly promoted default values.
- The original research repository, historical captures, old source snapshots and old comparison binaries. They are history, not required runtime inputs or new live-validation receipts.

See [architecture](architecture.md) for current behavior, [history](history.md) for the research record and [development](development.md) for portable build/test paths and receipts.
