# Experiments and measurements

This file records dated measurements, observations and their limits for features described in [architecture](architecture.md). Architecture describes what the code does; this file describes what was observed and what is still unmeasured. Dated entries are not updated in place: a later measurement is added as a new entry. Historical decisions and removals are in [history](history.md).

Census figures are observations of one pose each and are not controlled A/D performance results unless stated.

## Disabled LOD groups (`[Experiments] DisableHiddenLodGroups`, default on)

Feature description: [architecture, Disabled LOD groups](architecture.md#disabled-lod-groups).

- **2026-10-31, same-session on/off, hand-walked Streets path, empty raid, 3840x2160, GPU-bound:** `Camera::PrepareLODCullingData` main-thread inclusive 1.13 -> 0.31 ms/frame; mean frame 7.43 -> 7.18 ms. Native mechanism and symbols: [unityplayer-layout](unityplayer-layout.md#lod-group-enable-state-native-evidence).
- **2026-10-31, Editor census, Customs (90,128 LODGroups):** 32,684 groups disabled; 31,107 enabled groups drew no colour or shadow, and 31,095 of them had a gate-held member. The gate-held counting change followed; see [history](history.md#disabled-lod-groups-pc-gate-held-members-2026-11-02).
- **2026-11-02, follow-up census after the change:** 43.4k disabled groups after spinning (35.9k at baseline). 39,339 groups were still enabled with no colour or shadow drawn: 19,152 with unregistered members (20,068 sibling shadow proxies and 1,425 PC shadow LODs among the members), the rest with inactive or externally hidden members, which are deliberately not counted. The census columns `lod_member_block` and `lod_group_block` are intended to confirm the cause. No in-game re-measurement of frame cost after this change is recorded.
- **Dwell rationale (first recorded in the docs 2026-11-02):** before the 0.75 s dwell, a standing 360-degree spin produced about 120k LODGroup releases and 118k re-disables over 37 s.
- **2026-11-02, user's preliminary in-game check:** no visual problems reported. Visual only; no performance acceptance was recorded for that check.

Unmeasured: frame cost after the 2026-11-02 change; behaviour on maps other than Customs and Streets.

## Off-screen behind hides (`[Experiments] OffscreenBehindHides`, default on)

Feature description: [architecture, Off-screen behind hides](architecture.md#off-screen-behind-hides).

Status: the default is on in 0.4.0. The user's preliminary in-game check on 2026-11-02 is visual only and reported no visible problems. No performance measurement, shadow, optic or other-map acceptance exists.

Known limits from the design: no occlusion proof, so fast flicks can pop in; hidden shadow casters behind the camera lose shadows unless the preserved-shadow radius (`PreservedShadowRadiusMetres`) or the small-caster policy applies.

## Actor mask hidden-only hold (`[Near occluders] IgnoreActors`, default on)

Feature description: [architecture, Actor mask and hidden-only hold](architecture.md#actor-mask-and-hidden-only-hold).

- **2026-11-02, in-raid, fast spin:** fast-spin loss 61k -> 15k; stepped and slow turns recover fully. The hidden bit was later extended to PC-gate-held lanes; that case is not yet measured in game.

Unmeasured: the risks listed in architecture (live deferred camera, render-scale mismatch, MSAA) have no Editor or in-game evidence.

## Decal visible-share tolerance (`[Distant details] DecalVisibleSharePercent`, default 50)

Feature description: [architecture, Decal visible-share tolerance](architecture.md#decal-visible-share-tolerance).

- **2026-10-29, Customs, one unscoped pose, census D only:** `DecalVisibleSharePercent` 0 -> 50 hid 185 more decals (median 343 m), 8 newly drawn (described as snapshot noise); estimated draws 3,207 -> 3,003 (-6.4%); no visible difference reported. Source: [history, In-game matched A/D results (2026-10-29)](history.md#in-game-matched-ad-results-2026-10-29).
- A broader general-object visible-share experiment (5%) was removed: at the same pose, 71 large occluders hidden exposed 575 objects behind them, and estimated draws rose 3,341 -> 3,902 (+17%). The decal-only policy is the result of that removal.

Unmeasured: decal-only visual quality over longer play, other maps and poses, and a matched A/D benchmark with the policy on and off.

## Depth bias cap (`Visibility.DepthBiasMaxMetres`, default 0.5 m)

Feature description: [architecture, Depth bias cap](architecture.md#depth-bias-cap).

- **2026-10-29, Customs, one unscoped pose, census D only:** `DepthBiasMaxMetres` 0 -> 0.5 hid 444 more renderers (median 204 m, 2 under 50 m), 12 newly drawn; estimated draws 3,967 -> 3,311 (-17%).
- **2026-10-29, matched A/D benchmark:** whole-process CPU busy cycles about 20% lower in D with the cap in place (matched benchmark; see [history](history.md#in-game-matched-ad-results-2026-10-29)).

Unmeasured: other maps and poses, and a matched benchmark with the cap on and off.

## Oriented boxes (`Visibility.OrientedBounds`, default on)

Feature description: [architecture, Renderer coverage](architecture.md#renderer-coverage).

- **2026-10-29, Customs, one unscoped pose, census D only:** `OrientedBounds` off -> on hid 99 more renderers (median 300 m), 6 newly drawn; estimated draws 3,324 -> 3,199 (-3.8%); 154,355 oriented and 18,891 fallback boxes.

Unmeasured: GPU acceptance per view (an oriented projection can fall back near the camera), other maps, and a matched benchmark.

## Forced LOD skip (removed 2026-10-30)

The experimental forced LOD skip was implemented and removed. Findings and the reason for removal: [history, Forced LOD skip experiment](history.md#forced-lod-skip-experiment-2026-10-30-removed). The implementation is no longer in the repository.

## Shadow proxy and shadow LOD cost (WPR capture)

Feature description: [architecture, Shadow policy and proxies](architecture.md#shadow-policy-and-proxies).

- An indoor WPR capture with several shadowed lights showed `RendererScene::SceneAfterCullingOutputReady` growing from 0.28 to 1.40 ms/frame while about 153k suppressed proxies were still force-off. This is why suppressed proxies and PC shadow LODs are disabled (`enabled=false`) rather than force-off.

No post-change WPR figure is recorded.

## Desired-visibility seed (Streets activations)

Feature description: [architecture, Desired-visibility seed](architecture.md#desired-visibility-seed).

- **Live Streets activations (first recorded in the docs 2026-10-29):** under a shared-OR reconstruction, a mid-raid desired decode hid only 39,881 details versus 307,959 applied-hidden, out of 326,025. A countdown activation with OR seeded only 121,556, because PC's throttled switch queues had applied just 112,501 hides. With AND reconstruction, a countdown activation seeded 313,946 (193,937 desired-only), and a converged mid-raid decode matched PC almost exactly: 319,959 desired-hidden versus 319,955 applied-hidden, with about 279k `shared-group-mixed` details.
- **Removed opt-out (first recorded 2026-10-30):** starting from all-visible geometry instead of the PC state redrew roughly 324k PC-hidden Streets details until Hi-Z re-proved them. The `StartDFromCurrentPerfectCullingVisibility` opt-out was removed for that reason.

Unmeasured: live union hidden counts, transition pop-in and countdown cost.

## PC detail hide flavour: enabled=false versus force-off

Feature description: [architecture, Native renderer state ownership](architecture.md#native-renderer-state-ownership).

- **Streets (first recorded in the docs 2026-10-31):** PC details that were revealed and re-hidden during play migrated from PC's disabled state to force-off, about 222k details, before `CanDisable` details were hidden with `enabled=false` like PC's own writer. `forceRenderingOff` keeps a renderer in the culling scene, so every camera and shadow-caster cull still visits it.

Unmeasured: the whole-frame effect of the flavour change.

## Census tooling

The `CullingCensus` export (`renderers.csv`, `shader_summary.csv`, `summary.txt`) is the measurement tool for the entries above. Its columns and the meaning of `isVisible` are described in [architecture, Diagnostics](architecture.md#diagnostics-and-evidence-boundaries).
