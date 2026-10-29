# Architecture

This describes the standalone implementation, not every historical experiment. Runtime authority is `src/FuckThisCulling/`; shader authority is `assets/Visibility.compute`. Paths below are relative to those directories unless qualified. Public identity and version come from root `Directory.Build.props` and generated `PluginInfo.g.cs`. The migration preserves research 0.1.36 algorithms while changing identity, promoting tuned defaults and adding config import/incompatibility handling.

## Ownership and operating modes

`Plugin` coordinates two persisted metric values: `TestMode.A=0` (vanilla) and `TestMode.D=3` (Hi-Z suppression). Do not renumber them: CSV consumers use these values. `Controls.cs` exposes one saved Enable checkbox, not a four-mode selector. A has no Hi-Z geometry ownership. D replaces supported static-geometry visibility writers, **not the whole Perfect Culling system**. Hi-Z never owns players/bots or their equipment.

The capability gate in `VisibilityEngine` requires D3D11, compute, async readback and a perspective deferred camera. `Plugin.TryPreparationCamera` prefers the EFT camera manager/controller agreement for the local player, with a guarded `Camera.main` fallback requiring active `FPS Camera`. Unsupported layouts refuse ownership rather than silently use an unverified depth source.

## Startup, loading, and activation

`Plugin.AdvancePreparation`, `VisibilityEngine.StartupPreparation` (`StartupPreparation.cs`) and `PcGeometryGate` separate expensive discovery from the native ownership boundary:

1. **Step A, one blocking Update:** `Hooks` resolves/installs the lifecycle router; `GateTopology` collects Perfect Culling membership; `Map` walks loaded `/Locations/` scenes. Player-owned subtrees are pruned before walking their many gear descendants. The cursor explicitly stops at `WaitLoot`, even if loot is already ready.
2. **Wait with vanilla active:** the raid must be `Running` or `Started`. The gameplay camera activation contract prevents scanning loot before its spawn phase is ready. Ordinary PC samplers and queues keep operating between Updates.
3. **Step B, another blocking Update once ready:** `Loot` scans spawned owners, `Owners` revalidates mutation journals, `WaitCamera` waits for a supported FPS camera, `Bundle` loads the compute bundle. `PrepareRuntime` performs `Ambient`, `Candidates`, `Coverage`, `Storage`, `ShadowTopology`, `Audit`, and `GPU` initialization into a detached engine. No active camera commands or Hi-Z renderer suppression are committed yet. Topology/camera changes refresh their affected phases instead of discarding all registration.
4. **Activation readiness:** `ActivationWindow` accepts `Started`, or `Running` with an actual final-countdown screen and camera/controller/local-player agreement. Missing optional countdown contracts retain the Started route. PC decode observation supplies seed readiness; the UI gate is activation-only, not ongoing raid liveness.
5. **Step C, blocking handoff:** `BeginHandoff` pauses/drains native static writers and pending jobs, then advances `Snapshot`, `Lights`, `ReconcileSeed`, mutation absorption, and `ShadowFinalize` cursors. `FinishStartupHandoff` drains the handoff/commit synchronously in the same runtime call (except waiting for a camera). The cursors can be sliced by fixtures, but production does **not** have a per-frame millisecond startup budget.
6. `CommitHandoff` attaches commands/camera callbacks, transfers lifecycle hooks and publishes the active engine. Preparation releases metadata only after ownership transfer. Cancellation at any partial stage disposes staged ownership and restores the gate.

`ObserveStartup`, phase totals, restart messages and the startup timeline distinguish Running, loot readiness, camera activation, countdown, Started, preparation, handoff and active time. Loading work is still blocking work, not background execution.

### Desired-visibility seed

`PcDynamicGridPassthrough` observes completed native packed-cell decode and zlib completion without replacing the decoder. `PcGeometryGate.CaptureDesiredVisibility` reconstructs desired visibility from group `updateCounter` membership, runtime group prefixes, distance-switcher delegates and `AutocullLODGroupCell._lodGroups`. Every source combines with **AND**: a renderer is desired-visible only when all its bake groups are visible and no distance switcher (`forceRenderingOff`) or static LOD cell (`LODGroup.enabled`) vetoes it. For shared bake groups this follows installed native order: group toggles are last-writer-wins, `UpdateSwitchQueues` applies deactivations before activations, and a group that stays visible never rewrites its renderers, so from converged state any occluded group hides a shared renderer. A history-dependent over-hide (a later activation that re-enabled a shared renderer) is corrected by Hi-Z's immediate visible/uncertain reveal. Renderers known only to a veto source take that source's value. The status line reports `shared-group-mixed`, the number of details with both visible and occluded bake groups.

With `StartDFromCurrentPerfectCullingVisibility=true`, reconciliation seeds the **union of applied-hidden and desired-hidden details**: baseline `!renderer.enabled || renderer.forceRenderingOff`, OR hidden in the matching completed desired decode. Handoff never reveals what PC currently hides; desired-only hides use `forceRenderingOff`, while applied-hidden details retain their exact baseline flags. Live Streets activations showed why. Under the former shared-OR reconstruction, a mid-raid desired decode hid only **39,881** versus **307,959** applied-hidden out of **326,025** details, revealing 268,078 at handoff under the earlier desired-only policy. With the union but OR reconstruction, a countdown activation seeded only **121,556**, because PC's throttled switch queues had applied just 112,501 hides. With AND reconstruction, a countdown activation seeded **313,946** (193,937 desired-only), and a converged mid-raid decode matched PC almost exactly: 319,959 desired-hidden versus 319,955 applied-hidden, with about 279k `shared-group-mixed` details.

Missing/mismatched decode proof uses the logged **applied-flags fallback**, not invented visibility. Status reports seed source, total seeded hidden, applied-hidden, desired-hidden, desired-only-hidden and shared-group-mixed counts. `StartupVisibility.cs` owns startup claims and restores them separately. The first complete Hi-Z snapshot immediately reveals visible/uncertain details without the new-hide cap, correcting stale PC hides with brief accepted pop-in; hidden occluders only remove depth, which is conservative for occlusion. Remaining visible geometry supplies initial depth, and new hides follow normal proof. `StartDFromCurrentPerfectCullingVisibility=false` instead starts by making eligible geometry available. Live union hidden counts, transition pop-in and countdown cost remain to be measured.

## Renderer coverage

`CoverageRegistry.cs` maintains fixed-slot `Entry` metadata, owner membership, versions, bounds, invalidations and dirty uploads. `StartupPreparation` captures shared traversal context to avoid repeated hierarchy queries. Queries use `MeshRenderer` + valid `MeshFilter`/mesh/materials, not CPU mesh vertices.

| Family | Implementation and policy |
| --- | --- |
| Static map meshes | `PcGeometryGate` collects baked detail ownership; scene discovery also covers eligible map renderers. Static bounds use `StaticMeshBoundsPaddingMetres` when nonnegative; otherwise general padding. Moved static entries are promoted/invalidate proof. |
| Trees/foliage | Material shader names containing `SpeedTree` classify kind 1. They retain general moving/wind padding rather than the smaller static override; padding is not a formal wind-motion bound. |
| Ordinary panes/windows | Glass material detection and `WindowBreaker` classify kind 2. Panes and intact windows have separate settings. Damage, mesh changes and native procedural-glass activation revoke eligibility/restore. Transparency need not write usable depth, so glass is not guaranteed to occlude objects behind it. |
| Loot | `LootItem`/`ObservedLootItem` membership; settled ordinary loot may be tested. Active physics, rigidbody/platform attachment, corpse and player ownership prevent suppression. Pickup/pool/motion hooks restore before mutation; dropped world loot can be rediscovered. |
| Doors/interactives/movables | `WorldInteractiveObject`, `SlidingDoor`, `Door` and tracked motion use owner hooks/pose validation. Unsupported unowned rigidbody, animator or legacy animation drivers stay visible. |
| PC proxies and LODs | `PcGeometryGate` distinguishes detail renderers, baked replacement proxies and authored shadow-only members. D disables native replacement proxies while managing details; normal Unity LOD membership is not flattened into a new renderer. Original gate flags are captured for restoration. |
| Shadow-only inheritance | `ShadowLods.cs` links PC shadow LODs to detail ownership and discovers eligible standalone same-parent sibling shadow proxies; these are not independent colour queries. See shadow policy below. |

Exclusions include every `EFT.Player` subtree (local/observed players, bots, held/worn gear), unsupported drivers, invalid bounds/materials/meshes, disallowed layers, non-map ambient objects and procedural glass owned by active `WindowsManager`. Capacity exhaustion keeps new objects visible. `DynamicRendererReserve` adds fixed spare slots; it is not an expanding spatial structure or guarantee of discovering every late renderer.

## Perfect Culling integration

`PcDynamicGridPassthrough.Targets` resolves exact method signatures before patching. `Priority.First` prefixes return false only while engaged, suppressing these static writer paths (including callers to protect against previously JIT-inlined leaves):

- `PerfectCullingCamera.CamPreCullOptimized`;
- `PerfectCullingCrossSceneSampler.UpdateScreenDistanceSwitchMT`;
- `CullingGridContentSwitcher.LateUpdate`, `UpdateStaticObjectsSwitchQueue`, `UpdateStaticObjects`;
- `PerfectCullingCrossSceneGroup.UpdateSwitchQueues`;
- `PerfectCullingBakeGroup.set_IsEnabled`, `Toggle`, `RuntimeSetForceRenderingOff`;
- `PerfectCullingBakingBehaviour.ToggleAllRenderers`;
- `ScreenDistanceSwitcher.Show`, `EnableScreenDistanceSwitcher`.

The geometry gate drains outstanding camera/sampler/content jobs before snapshots. It does **not** stop adaptive sampling globally: `PerfectCullingCamera` and `PerfectCullingCrossSceneSampler` remain active, observation points/callbacks remain registered, and `disableWorkThread` is not used to freeze the grid. Data-only packed visibility updates and decode callbacks are not suppressed.

The decode observer (`DecodePrefix`, `DecodePostfix`, `DecodeFinalizer`, `InflatePostfix`, `DecodeCallbackPostfix`) tracks valid completed decoding and reconstructs counters/active-cell progress needed by the native dynamic path. `ObservedCullingObject`/bot/player eligibility therefore continues through PC rather than Hi-Z. Observer exceptions invalidate readiness evidence and do not throw into/skip the original worker decoder.

`PcGeometryGate.Snapshot` records renderer enabled/forced/shadow flags, group state, writer enabled state, native light autocull and global switches. Exit restores captured state and finishes owned continuations before native writers resume. Harmony instances use `PluginInfo.Guid + ".pc-static-writers"`, its `.decode` suffix, and `PluginInfo.Guid + ".coverage"`; unpatch only those owners. Never substitute a global unpatch or a continuously running full-registry flag override.

## GPU producer pipeline

`VisibilityEngine.AttachCameraCommands` inserts its `CommandBuffer` first at `CameraEvent.BeforeReflections`, preserving the prior order of other buffers. FPS `PreRender` builds the next query dispatch; FPS `PostRender` clears its recorded commands. CPU result consumption occurs earlier, in that gameplay camera's `PreCull`. `OpticCamera.cs` attaches a separate static depth-pyramid command buffer first at the optic camera's `BeforeReflections`: recorded once per camera instance/pixel size, it builds the optic pyramid from `ResolvedDepth` every optic frame.

1. `CopyDepth` then `ReduceDepth` create separately sized, ceil-reduced Hi-Z levels from the bound source depth. Farthest reduction handles reversed and ordinary Z. NPOT edges and invalid/nonfinite samples fail open toward far depth. Source width/height/error/token metadata are checked again on readback.
2. `TestCompact` classifies bounding boxes into compact state/reason bytes (four entries per uint plus a four-word header). `TestBounds` is the fuller diagnostic/reference lane. Near-plane, invalid projection/bounds and uncertain depth cases must not become unsupported new hides.
3. Strict `Conservative` requires full occlusion. When `Evaluate`'s coarse test fails, exact fine-level refinement retests the same guarded rectangle at the finest finer Hi-Z level fitting <=16 cells per axis, if one exists. Every cell must occlude under the unchanged conservative farthest-depth rule; success emits state 1 / reason 36. After exact refinement fails, held-glimpse hysteresis may emit state 1 / reason 37 only for held renderers (owned or currently classified occluded), under `TinyBoundsAndTinyVisibilityHoles` beyond the tiny-detail minimum distance. It conservatively counts visible area at render resolution against `HeldGlimpseAreaPixels` in display pixels, with at most 1024 texel reads; exceeding the tolerance or read cap keeps the visible result eligible for subsequent approximate tiny-visible-hole refinement. `RefineDetailHoles` counts visible pixels of the unpadded raster bound: <= `MaximumVisibleAreaPixels` emits reason 33; for a held renderer, when `HeldGlimpseAreaPixels` is larger, the same count up to that tolerance emits reason 37, so tiny details get a hide/keep hysteresis band measured on identical pixels (the padded, guarded glimpse count is much larger for tiny objects). The CPU uploads dirty ranges of the held bitmask before each dispatch. `RefineDetailHoles` permits <=32 H0 cells per axis and <=256 total. Approximate modes also permit tiny projected bounds. `DisplayPixelSpace.cs` maps limits into **display pixels**, not render-resolution pixels. Distance-only tags bypass the occlusion requirement for small distant entries; raw unpadded size is reconstructed using per-entry padding tags.
4. When the recognized optic has rendered this frame, `MergeOptic` runs after `TestCompact` and before `MarkChangedWords` (the staged lane uses the corresponding `Range` kernels). It merges optic evaluation into the same packet: hide only if neither view reports visible/uncertain and at least one reports occluded. In the widened optic margin ring, FPS-occluded boxes that the optic reports outside return hold state 3 / reason 34 while the FPS query position remains within `MotionDistance` of its scope-in position (`OpticRingHold=1`), otherwise fail-open state 0 / reason 34. FPS-outside boxes that the optic reports outside keep their FPS byte unchanged. Invalid optic source metadata is uncertain (reason 35). Optic small-object distance is scaled by zoom; optic evaluation has no approximate tiny-hole refinement.
5. `MarkChangedWords` optionally appends dirty-word masks. `GpuChangeScan.cs` and `RangedChangeScan.cs` preserve predecessor/token/ownership repair rules; missing chain data triggers a safe scan rather than assuming no changes.
6. Requests use buffered `AsyncGPUReadback`. Callbacks validate source metadata and copy compact data into retained slot storage; only the FPS consumer applies the combined packet. No normal-query image/TSV readback or synchronous GPU wait is permitted. `WaitAllRequests` is confined to teardown/resource replacement, not steady state.

### Cadence and staged cohorts

`QueryExperiments.cs` controls `QueryCadence`. `EveryFrame` (N1) produces a whole fresh query. N2–N4 (`StagedQueries.cs`) freeze one source depth hierarchy, distribute complete **32-word groups** across interleaved cohorts, and dispatch `TestCompactRange`/`MarkChangedWordsRange`. Tiny-hole refinement additionally needs `CopyDepthSnapshot` and a full-resolution GPU snapshot texture; this texture is not read back as an image.

Slots retain the **original source frame, pose, projection, geometry membership and cycle token** across later cohorts. Do not relabel a later cohort with its submission frame. Ordered packet selection never overtakes a busy predecessor. Each source cycle advances confirmation only when all valid slices have arrived once; incomplete/duplicate/invalid cycles abort that proof. `StagedHideBudget` apportions nonurgent work across slices, including gap-frame budget sharing. Trace diagnostics may deliberately request the whole-query lane and must be identified as observer work.

The effective source-age limit is `MaxResultAgeFrames + interval - 1`, where `interval` is the query cadence in frames. Staged results already carry the age of their original source snapshot, so the default 6 becomes 8 at approximately every 3 frames; `EveryFrame` keeps the configured limit unchanged.

## CPU consumer and temporal stability

`VisibilityDeltaCache` (`VisibilityDeltaCache.cs`, `GpuChangeScan.cs`, `RangedChangeScan.cs`) maps raw state/reason bytes to actionable deltas, ownership bits, frustum counts and forced repairs. `CpuPackedScan` is the full packed baseline; `ExperimentalGpuWordMask` skips unchanged GPU words while unioning CPU-forced/invalidated words and falling back to dense scans where appropriate. Immutable packet input, tail handling and predecessor/version validation are essential.

`ConfirmationQueue` schedules due admissions rather than scanning every waiting renderer each frame. Occluded proof must be successive and accepted; visible/uncertain results cancel pending hides and restore immediately. `JitterConfirmation` raises the configured count to cover the native TAA/DLSS/FSR jitter cycle using the actual postprocessing static values. A change of the native jitter position count restores/discards prior proof. A repeat-count-only change keeps existing ownership and applies the new requirement to new admissions. While the optic is live the FPS policy is held: the optic renders with its own TAA (the FPS camera may use DLSS/FSR) through the same postprocessing statics, and EFT sets `JitterSamplesGeneratorRepeatCount` 1→2 on optic activation. Optic evaluation uses its non-jittered projection with the two-pixel guard and no tiny-hole refinement, so it needs no jitter-cycle confirmation of its own. Staged confirmation counts complete snapshots, not individual cohorts.

`VisibilityStability.cs` optionally latches static visible outcomes after a failed occlusion claim at a stationary view; its default is off. `TinyHoleStability.cs` remembers disproved approximate tiny-gap hides (default on), without weakening the pixel threshold or blocking definite occlusion. Camera, generation and geometry changes invalidate these caches. They are temporal bookkeeping, not a CPU spatial index.

`Stale` checks packet generation, camera layout, source age, translation, rotation, projection and jitter envelope. Routine walk/turn/projection-lag results may **reveal but cannot initiate new hides or advance new proof**. Existing valid suppression is retained while fresh data arrives, rather than a full restore/re-hide on every movement. Age expiry restores at most the configured hide budget of held renderers per frame. Once fresh results permit new hides, only the renderers restored by expiry are re-queued, without a full desired-set requeue. Hard faults/layout mismatches fail open; per-entry version/geometry checks prevent applying proof to a changed/reused slot. Sparse packet invalidations cover busy, ready and retained data.

## Native renderer state ownership

Normal Hi-Z hiding never toggles `GameObject.activeSelf` or indiscriminately writes `renderer.enabled`:

- `Hide` refuses already disabled/forced/inactive/external-owned renderers.
- If shadows should remain, it changes the original casting mode to `ShadowsOnly`; otherwise it sets `forceRenderingOff`.
- Each entry captures its old force/shadow state and the exact applied shadow state. `Restore` writes a shadow property only if it still equals the plugin's applied value; an externally changed property is relinquished. Startup enabled/force claims have their own restoration bookkeeping.
- New hides are queued, generation/version checked, revalidated just before application and capped by `MaxNewHidesPerFrame`. A live `StartupHideWarmupSeconds` window (default 5 s, 0 disables), measured from each successful engine activation at raid start, midraid enable or fresh engine rebuild, raises the cap to `max(MaxNewHidesPerFrame, StartupMaxNewHidesPerFrame)` (warm-up cap default 2048), still divided across staged slices; confirmation requirements and urgent reveals are unchanged. Repeated identical results do not repeat native writes. Newer results cancel obsolete queued work.
- Visible/uncertain/lifecycle safety restores are urgent and uncapped; aged held-state recovery is deliberately paced. Bounded external-status checks notice native re-enables without stealing another owner's disable.

These ordinary engine rules are distinct from the gate's one-time PC handoff/rollback, which necessarily captures and changes native PC enabled flags/proxy state. Preserve that distinction in changes and tests.

### Shadow policy and proxies

`ShadowLods.cs` tracks PC shadow-LOD groups and standalone sibling proxies. A linked proxy is force-off only when **all** relevant details are suppressed and none requires preserved shadows; shared groups combine visibility conservatively. Standalone proxies require same-parent structural linkage, map eligibility and no PC/player ownership. Unlinked or visible-sibling groups stay drawn. Membership changes/reparenting detach and reattach dependencies, and restore original force state.

`PreserveShadows=true` normally keeps shadows while hiding colour, but `PreservedShadowMinDiameterMetres` can fully hide casters smaller than the captured threshold. Diameter is unpadded; zero preserves all sizes. Dynamic size/policy dependency changes revoke proof. Proxy paths use `forceRenderingOff`, not `enabled`, and restore it on mode exit. Shadow cost may remain substantial even when colour occlusion is tight; disabling shadows is a visual tradeoff, not a correctness fix.

### Native lights

`PcGeometryGate` collects only PC-baked `CullingLightObject`/`CullingAdvancedLightObject` references. It snapshots all original `IsAutocullVisible` values **before** setters with side effects, drains native component-switch continuations and releases PC eligibility once. Native `CullingManager` still owns distance/frustum, fades, intensity and shadow policy; lamp switches are not forced on or rewound. Restoration drains displaced/replacement workers and restores autocull before static writers resume. Unsupported continuations fail the handoff rather than silently abandoning ownership. This is not a per-frame light scan or GPU light-occlusion system; recovered lights can add native CPU/GPU work outside Hi-Z timing spans.

### Secondary cameras

Global `Camera.onPreCull/onPreRender/onPostRender` callbacks are explicitly attributed. EFT's optic is recognized by reference to `CameraManager.Instance.OpticCameraManager.Camera`, not by tag or arbitrary secondary-camera identity. With Hi-Z enabled in D, supported perspective deferred Game optics share a combined FPS+optic packet; they do not acquire independent visibility ownership. The optic renders before FPS, captures a stable query projection and a 1.15× FOV margin, and supplies its separate depth pyramid to the FPS merge.

On optic activation, pending hides are cleared once; existing hidden state is held and FPS-only packets are consumed reveal-only while the optic is live. Only optic-merged packets may create new hides then. The margin is a cone from the FPS eye along the optic axis covering the larger of 1.15× the optic FOV and 1.1× the current `OpticSight.LensRenderer` footprint. FPS-occluded boxes outside the optic hold existing ownership (state 3 / reason 34) while the FPS query position stays within `MotionDistance` of the FPS position captured at scope-in, then fall back to reveal (state 0 / reason 34); FPS-outside boxes also outside the optic retain their FPS byte. A fixed eye position's occlusion is independent of view direction, while FPS depth behind the eyepiece contains only the housing. When the optic switches off EFT's lens shows the world at 1x immediately. Leaving ADS clears pending hides and keeps FPS-only packets reveal-only for 0.4 s while the weapon lowers. Optic transitions never restore all geometry; merged packets remain valid after leaving ADS. Camera replacement rebuilds the optic resources, and teardown detaches/releases them.

Unsupported optics (including missing merge kernels) retain the old fail-open restore path. Other non-gameplay **Game** cameras whose masks overlap eligible layers still trigger conditional full restoration; non-Game and mask-excluded callbacks do not. FPS can later reapply retained, freshly validated desired state. Freeze remains a deliberate diagnostic exception, not secondary-camera acceptance evidence. Optic visuals and `ResolvedDepth` binding still require in-game validation; no performance result is established.

## Dynamic lifecycle and recovery

`CoverageLifecycle` resolves base/derived managed implementations and installs `Priority.First` pre-mutation/pre-retirement restores plus post-mutation discovery. Target families include:

- Loot init, physics start/stop, rigidbody stop, component caching, item/rigidbody assignment, moving-platform board/get-off, shift/reset, shadow disable/restore, MakeVisible, Kill and pool return.
- `ObservedLootItem.ApplyNetPacket`.
- Interactive angle/state setters, smooth/open/sync state, enable, pool return, destroy; sliding-door shifts; door kick-open.
- Window hit/blast/break/mesh-update/piece-cleanup.
- Player init/dispose/destroy, used to filter/retire player-owned coverage—not to admit player renderers.
- PC topology mutation hooks for changed bake/scene membership.

Mutation journaling captures affected descendants before reparent/destruction. `CoverageRegistry` restores, cancels proof, bumps incarnation/version, invalidates only affected packets, refreshes bounds/membership and queues bounded rediscovery. Hook-covered settled loot/doors/windows are not repeatedly full-polled. A static audit is incremental; unsupported unowned dynamic fallback respects count/time budgets.

`ColdRecoverySchedule` (`ColdRecovery.cs`) moves unsupported visible physics/animated entries into a stamped nonspatial FIFO cohort. Default sweep/pause are nominal 10 s/10 s; the shared audit budget and a cold per-frame cap can extend completion. New entries may wait for the next cohort. There is no catch-up burst after a hitch. Active proof, hidden entries, dependency invalidation and recognized lifecycle events stay fast. Cold subjects remain visible and pin linked shadow groups drawing; delayed recovery is delayed eligibility/savings, never permission to cull unsupported motion.

## Exit, cancellation, and failure-open

`Plugin.Reset`/`ReturnToVanilla`, `VisibilityEngine.Dispose`, `StartupPreparation.Cancel` and `PcGeometryGate.Restore` are the cleanup chain. World/raid end, location scene load/unload, disable/destroy, A switch, partial handoff failure and readback/validation errors must all restore owned state. Active topology changes refresh membership after restoring; camera replacements/layout changes rebuild camera-bound resources. Stale callbacks cannot cross generations. Teardown unregisters callbacks, removes only owned command buffers/Harmony patches, fences outstanding readbacks before freeing GPU/native resources, cancels queues, restores entries/proxies/lights/writers/globals and releases metadata/bundle as appropriate.

Ordinary raid transitions retain the saved Enable choice for the next raid. **Failures** clear it to stop per-frame retries. A failed config import logs a warning and continues with defaults. Never suppress the exception while leaving partial native ownership active.

## Diagnostics and evidence boundaries

- `RuntimeMetrics.cs`: interval counters, phase timings, provenance, audit lane/reason/outcome conservation and camera attribution. Core Hi-Z CPU excludes overlay UI and does not cover resumed native-light work.
- `GpuTiming.cs` + `native/GpuTiming.cpp`: optional D3D11 timestamp/disjoint ranges through `FuckThisCullingTiming.dll`; Hi-Z/query cost, not whole-frame savings. Defaults off.
- `Overlay.cs`, `OverlayPanel`, `OverlayHistory`, `OverlayMetrics`: read-only IMGUI, roughly five-second complete-bin numeric statistics and 30-second graphs; optional observer/repaint overhead. Defaults off; failures disable the overlay.
- `Benchmark.cs` and `ShadowRecorders.cs`: Actions frame CSV plus `.metrics.csv`, recorder provenance and shadow-related recorder data under plugin-relative `captures/`.
- `ChurnTrace.cs`: bounded 128-query trace with deliberate diagnostic cost; never enable per-query file/image readback in ordinary play.
- `CullingCensus.cs` and `AuditPopulation.cs`: renderer inventory/reasons, PC roles, raw states, audit populations and CSV/summary exports. `isVisible` is last-camera/shadow-inclusive renderer state, **not a draw count or controlled A/D performance measurement**. The census also writes material slots, static-batch membership, an estimated LOD level for the query pose, live particle counts and an `estimated_query_colour_draws` upper bound per renderer, with a summary table by category/renderer type/LOD state. That table exists to attribute captured G-buffer draw counts (e.g. Nsight zero-pixel draws) to coverage categories; it does not model static-batch merging, multi-pass materials, cross-fade or non-Renderer draws (GPU instancing, command buffers, decals).
- `ShadowExperiment.cs`: manual vanilla-A-only upper-bound experiment, all eligible ShadowsOnly casters or the click-time outside-frustum set. Intentionally visual-breaking; retains restore and blocks D until stopped.

## Setting lifetimes

Persisted section/key names remain compatible; ConfigurationManager category names are presentation only. `Settings.cs`, `Controls.cs` and `Overlay.cs` define defaults. Restart below means **turn Enable off then on**, not necessarily restart the process.

| Lifetime | Settings |
| --- | --- |
| Captured when preparing/starting | `MaximumSmallObjectDiameterMetres`, `SmallObjectMinimumDistanceMetres`, `DynamicRendererReserve`, `PreservedShadowMinDiameterMetres`, `BoundsPaddingMetres`, `StaticMeshBoundsPaddingMetres`, `BoundsScale`, `SlowUnsupportedRecovery`, `ColdRecoverySweepSeconds`, `ColdRecoveryPauseSeconds`, `GpuTimestamps`, `StartDFromCurrentPerfectCullingVisibility`. Restart after changing. |
| Cached policy; explicitly restart | `CullSmallObjectsByDistance` (as its UI description instructs). |
| Live change triggers safe preparation rebuild | `IncludePanesInD`, `CullIntactWindowsInD`, `CullLootInD`, `CullMovablesInD`, distant-detail `Policy`/`MinimumDistanceMetres`/`MaximumBoundsDiameterPixels`/`MaximumVisibleAreaPixels`/`HeldGlimpseAreaPixels`, `ChangeDetection`. Distant-detail ranges now allow `MaximumBoundsDiameterPixels` up to 32 and `MaximumVisibleAreaPixels` up to 64. |
| Live scheduling/proof/suppression | `QueryCadence`, `OccludedConfirmationQueries`, `CoverNativeJitterCycle`, `PreserveShadows`, `StabilizeStationaryVisibilityInD`, `RememberDisprovedTinyHoleHides`, motion tolerances, `MaxResultAgeFrames`, `DepthBias`, `StartupHideWarmupSeconds`, `StartupMaxNewHidesPerFrame`, hide/external-status/dynamic-refresh/time budgets. Proof-affecting changes have explicit invalidation paths; cadence changes do not restore all geometry. |
| Live UI/control | Enable, overlay/corner/scale, Actions, keep-all-visible debug. `FlipDepthYForTesting` restores/discards old results when changed. Shadow experiment scope is captured on the next experiment start. |

`KeepAllResearchGeometryVisible` intentionally retains its historical key but is forced false at launch. Imported values replace fresh defaults where keys match; orphan keys have no runtime effect.
