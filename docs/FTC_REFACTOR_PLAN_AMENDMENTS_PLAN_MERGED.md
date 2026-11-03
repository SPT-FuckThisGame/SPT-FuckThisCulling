# FuckThisCulling: dismantle the god classes (architecture refactor plan, review amendments merged)

## Context

The owner wants the god classes and partial-class sprawl replaced by cohesive components with clear ownership: `VisibilityEngine` (27 partial files), `Plugin` (6) and `PcGeometryGate` (4). Each piece of mutable state gets one owner, components talk through explicit contracts, and invariants are enforced by code where C# allows it. Behavior, algorithms, performance, persisted contracts and measurement formats must not change. Every step is incremental and independently verifiable.

Baseline: `main` at `aac2d6a` ("some refactoring"), clean tree. The 0.4.0 cleanup is fully committed: Phases A–E in `002605f` and Phase F (style plus folder moves) in `aac2d6a`. This plan starts from that tree and does not touch the 0.4.0 work. The `SPT-FuckThisCulling-motion` worktree (`motion-prediction` branch) is a failed spike. Ignore it.

This document merges the original refactor plan with the six review amendments. The amendments are applied in place; §8 records each review finding, its verdict and the evidence behind it.

Non-negotiable throughout (from `AGENTS.md`, restated here only where a work package depends on it): `TestMode` A=0/D=3, GUID, config section/key names, the FTFX contract (`Plugin.Config` must still contain `Controls/EnableHiZCulling`, read via `Chainloader…Instance.Config.TryGetEntry`), census reason numbers, CSV/census columns, Harmony owner ids, and fail-open/exact-restore semantics.

## 1. Current architecture assessment

### 1.1 Size and shape (measured on `aac2d6a`)

| Unit | Files | Lines | Notes |
|---|---:|---:|---|
| `VisibilityEngine` (partial) | 27 | 9,388 | 385 fields/properties, 279 methods in one type |
| `PcGeometryGate` (partial) | 4 | 3,097 | plus `PcDynamicGridPassthrough` (437, process-static) |
| `Plugin` (partial) | 6 | 2,435 | 62 `ConfigEntry` fields on the MonoBehaviour |
| `src/` total | | 20,716 | |

`VisibilityEngine.Entry` is one per-renderer record with **82 fields declared across 11 partial files**. `Slot` is extended in 4 files.

### 1.2 Findings

**A1. `Entry` is a shared mutable record, not an ownership boundary.** The fields are declared where a feature needed them, and any partial writes any field. Measured write sites (file → fields written outside the declaring file):
- `admitted` (declared `VisibilityEngine.cs`) is written in 4 files: `VisibilityEngine.cs`, `CoverageRegistry.cs`, `StartupVisibility.cs`, `ConfirmationQueue.cs`.
- `owned`, `oldForce`, `oldShadow`, `appliedShadow`, `disabledHide`, `ownedIndex` are written in `VisibilityEngine.cs` and `StartupVisibility.cs`.
- `kind`, `dynamic`, `mesh`, `parent`, `loot`, `interactive`, `window`, `body`, `animator`, `animation` are written by `CoverageRegistry.cs`, `StartupPreparation.cs`, `VisibilityEngine.cs` and `CullingCensus.cs`. The census builds a scratch `Entry` and re-implements registration classification at `CullingCensus.cs:152-158`, duplicating `CoverageRegistry`/`StartupPreparation.MaterialKind`.
- `coldAuditRemaining` is written in 3 files, `shadowGroups` in 3, and `metricSession` in 2 (`VisibilityEngine.cs`, `OffscreenBehind.cs`).

**A2. Ownership transitions fan out by hand.** `Hide` (`VisibilityEngine.cs:1263-1303`) and `Restore` (`:897-945`) each update 9–11 derived structures: `_owned`, `Suppressed[]`, `SyncHeldBit`, `_deltaCache.SetOwned`, `DisabledLodOwned`, `ShadowOwnershipChanged`, `SyncAuditLane`, `EndBehindHide`, `_auditStudy`, metrics, and `admitted`. Their order (LOD group re-enabled **before** member reveal) is enforced only by call placement and comments (`DisabledLods.cs` ~179, `ShadowLods.cs` ~139). `SyncHeldBit` and `SyncAuditLane` are derived projections that every mutator must remember to call. `SyncAuditLane` reads `owned/pending/desired/waiting/retry/admitted/occludedSamples` (`ColdRecovery.cs:59-61`).

**A3. `Plugin` is a service locator.** Engine partials read **137** `_host.*` references (77 distinct members) covering settings, `Mode`, `EngineLive`, `Report`, `Diagnostic`, `Directory`, `TryPreparationCamera`, `PrepareShader` and others. **42** reads are null-tolerant (`_host.X?.Value ?? default`) only because fixtures build `Plugin` with `GetUninitializedObject`. Settings lifetime ("Applies when Hi-Z starts" vs live) is a documentation convention (`docs/architecture.md` "Setting lifetimes"), not a code structure.

**A4. Production code bends to reflection-built test objects.** Seven sites say "reflection-built engines skip field initializers" and lazily allocate because of it (`VisibilityEngine.cs:1443`, `DisabledLods.cs`, `PcUncertainFollow.cs:23,26`, `ActorMask.cs`, `NearOccluderIgnore.cs`, `OffscreenBehind.cs`). There is also a fixture-injection field, `pcFollowPerConsumeOverride`.

**A5. The fixtures pin the god-class layout.** 60 of 89 bridge snippets reach **288 distinct `VisibilityEngine` members** and **58 `Entry` fields** by string. They build engines with `GetUninitializedObject` plus ~25 `Set(engine,"_x",…)` calls (e.g. `ConsumerFixture.cs:15-22`). The most reflected are `_entries` (33), `Suppressed` (32), `_host` (32), `_owned` (31), `_boxes` (30), `_desired` (28) and `_pc` (27). There is no shared helper; each fixture redeclares `Empty/Get/Set/Call`. Without a test seam, any field move breaks dozens of fixtures.

**A6. Construction, preparation and lifecycle are entangled.** The nested `VisibilityEngine.StartupPreparation` (964 lines) constructs the engine (`_staged = new VisibilityEngine(...)`), writes engine timing fields, and clears `CoverageLifecycle.ChangedOwners`. The engine calls back into preparation (`PrepareRuntime(preparation)` → `preparation.ConsumeSteps(this)`). There are three engine constructors (`VisibilityEngine.cs:239-281`), and lifecycle phase is encoded in the flags `_preparing/_committed/_invalid/_disposed/_applied`. `StartupPreparation.Cancelled` is also set on **successful** commit (`AdvanceHandoff` calls `Cancel()`).

**A7. The PC handoff order is hard-coded twice.** `PrepareTopology → SnapshotSteps → LightSteps → ReconcileSteps(false) → RefreshPcMembershipSteps → ShadowFinalizeSteps` appears in `Plugin.Update` (`Plugin.cs:638-652`) and in `StartupPreparation` (`:741-750`).

**A8. The engine writes `PcGeometryGate` internals.** It sets `FollowRequested`, `ClaimFollowers`, `FollowDeferred` and `RetainedLog` (`PcUncertainFollow.cs:39,76-83,111`; `VisibilityEngine.cs:269`), writes `ShadowLodGroup.Suppressed` (`ShadowLods.cs` ~277, ~360), and binds three loose delegates `DetailHidden/DetailDrawable/AllDetailsDrawable` (`DisabledLods.cs:417-427`). Inside the gate, `RetainedDetails` (1,116 lines) mixes the retained-detail ledger, the uncertain-follower index and readiness. `PcDynamicGridPassthrough` mixes Harmony writer suppression, the decode observer and reflection layout. `_recomputeVisibilityJobHandle` is looked up twice.

**A9. `Plugin` mixes nine concerns.** These are: config bag; mode state machine; activation window; raid/camera probes; preparation driver; startup timeline logging; bundle/shader loading; controls menu; and overlay, JIT resolution and the measurement registry. `Mode` and the persisted checkbox have several writers: `SetMode`, `FinishStartupHandoff`, `ReturnToVanilla`, and `RequestBenchmarkMode` (`Plugin.Controls.cs:160`). The static `Plugin.ActiveRuntimeMeasurement` is reached from the engine and from `VisibilityDeltaCache.cs:326-329`.

**A10. Diagnostics are engine partials.** `CullingCensus`, `AuditPopulation`, `ChurnTrace`, `OverlayMetrics` and `RuntimeMetrics` read private engine state directly (`ExportCullingCensusCore(Plugin, PcGeometryGate, Camera, VisibilityEngine, Slot)`). Counters are public mutable fields (`internal long Submitted, Accepted, …`) that the overlay, `Benchmark.cs:488-551` and fixtures read.

**A11. The optic path is fused with the main dispatch.** `OpticCamera.cs` uses 46 members declared in `VisibilityEngine.cs`: shader ids, `_shader`, `_levels`, `_renderCommands`, `Slot` and kernels.

### 1.3 Leave intact (current design is appropriate)

- `VisibilityDeltaCache` and its partials (`Engine/Changes/`): cohesive, Unity-free, unit-tested, with a narrow API. It stays a partial of its own class. Only its `Plugin.ActiveRuntimeMeasurement` reference changes (WP1.2).
- `ColdRecoverySchedule`, `ColdRecoveryPhase`, `AuditLane`, `JitterConfirmation`, `GpuTiming`, `VisibleReason`, `FtfxActorMask`, `Log`, `ModPaths`, `OverlayPanel`/`OverlayHistory`/`OverlayCorner`, the `Diagnostics/*Recorders`, `MatchedArmSchedule`, `StepCostHistogram`, `ConfigDump` and `DiagnosticFormat`.
- `NativeCullingManager`: all-static process-global Harmony interception that is independent of the engine.
- `CoverageLifecycle` (Harmony hook installer and journal, static single-install guard). It only moves folder.
- `assets/Visibility.compute`, the native timing DLL, and all algorithms, constants and budgets.
- `PcLodGroupOwnership` logic: a partial-to-class conversion only.

## 2. Target architecture

### 2.1 Structural rules (each enforced by the compiler or by construction)

1. **No `partial` types** except the existing `VisibilityDeltaCache`. One top-level type per file.
2. **Every mutable field is `private`, and no read API leaks owned mutable storage.** Cross-component reads use methods or get-only properties that return values. No non-private member returns or exposes an array, `List<>`, `HashSet<>`, `Dictionary<>`, `Queue<>`, `DenseSlotSet`, `SlotFifo`, or another mutable object that the declaring component owns. The per-kind counters that are `internal readonly int[]` today (`Eligible`, `InFrustum`, `Suppressed`, `AlreadyDisabled`, `VisibilityEngine.cs:164-167`) become accessor methods `int EligibleCount(int kind)`, `int InFrustumCount(int kind)`, `int SuppressedCount(int kind)` and `int AlreadyDisabledCount(int kind)` on their owners (§2.2). Slot sets expose `Count`, `Contains(int slot)` and `int At(int position)`; only the owner mutates them. Scalar counters are `internal long X { get; private set; }`. Exception: the passive records `ShadowLodState`, `ShadowGroupState` and `DisabledLodGroup` keep `internal` fields because two components link them by reference (`ShadowLodState.lodGroup` ↔ `DisabledLodGroup.shadowMembers`). Their field-level writers are fixed in §2.2 and checked by criterion 4c. The compiler enforces `private`/`readonly` per type only. Criteria 4, 4b and 4c (§5) check that no owned mutable reference escapes.
3. **The slot index (`int`) is the only shared address, not an identity.** A dynamic slot is retired and reused by a different renderer: `AddPreparedCandidate` pops `_freeDynamicEntries` and sets `version = old + 1` (`CoverageRegistry.cs:131-141`). Identity across time is `(slot, version)`. `RendererRegistry` owns `version`/`incarnation`, and `QueryPipeline` owns the packet `generation`. No component stores per-slot state for another component. `Entry` and the `Slot` partial extensions are deleted.
3a. **Deferred slot references.** Every structure that stores a slot and acts on it later uses the mechanism listed for it in §2.6, unchanged:
   - **Purge:** removed synchronously by `SlotLifecycle.Invalidate(slot)` before `version++` (§2.5).
   - **Stamp:** `version`/`generation` stored at enqueue and compared at consume, before any mutation.
   - **Revalidate:** the consumer re-checks per-slot state that reuse resets (`valid`, `retired`, flags).

   The refactor adds no stamp checks and removes none. A new deferred structure must add its row to §2.6 in the same change. Suspected gaps are filed as kata issues and fixed outside the refactor (§7 "Baseline").
4. **Layering is acyclic** (§2.3). A component never holds a reference to a component in a higher layer. Composition roots (`EngineCore`, `VisibilityEngine`, `HiZController`) are never passed to the components they compose, so no component can act as a service locator.
5. **Writer capabilities** for state whose corruption leaks native state. `SuppressionLedger` and `GateHoldTable` expose reads publicly. Mutation goes through a nested `Writer` class with a private constructor, obtained only from `static SuppressionLedger Create(int capacity, out SuppressionLedger.Writer writer)` (same shape for `GateHoldTable`). The compiler guarantees one `Writer` per table instance. It does not guarantee who holds it, so that is a construction rule:
   - `EngineCore` calls each `Create` exactly once, keeps the writer only in a local, and passes it to exactly one constructor (`RendererSuppression`, `GateHoldTracker`). That constructor stores it in a `private readonly` field.
   - Transitional holders: `VisibilityEngine` holds `SuppressionLedger.Writer` from WP2.3c to WP2.5, and `GateHoldTable.Writer` from WP2.3d to WP2.4.
   - Criterion 11 (§5) checks the final holders.
6. **Interfaces only at real boundaries.** There are two:
   - `IEngineHost`: engine to plugin layer. It removes the `Plugin` dependency and gives fixtures a fake host.
   - `IPcGateHoldObserver`: gate to engine, so the gate never knows the engine. The three hooks bind and unbind atomically.
   No other interfaces, no events, no DI container. Hot paths use sealed concrete classes, so there is no virtual dispatch per renderer.
7. **Transitions that must be atomic** (renderer hide/restore, LOD release-before-reveal, gate hold changes, slot retirement) live in one method of one coordinator, and the step order is copied verbatim from today (§2.5).
8. **Settings lifetime is structural.** Live settings are read from `PluginSettings` entries at the existing read sites. Each captured group is an immutable snapshot: a `readonly struct` with `readonly` fields and a `static Capture(...)` factory (§2.4). A snapshot is created only at today's capture call sites, never earlier. In particular, no snapshot is taken in a component constructor that runs before today's capture point. The field holding a snapshot is `private`, non-`readonly` wherever today re-captures, and assigned only inside the owner's `Capture…` method. Only `_disableLods` is truly constructor-captured, so it alone is a `private readonly` constructor argument.

### 2.2 Component map

Namespaces stay coarse, as today: engine types are in `FuckThisCulling.Engine`, the PC types in `FuckThisCulling.PerfectCulling`, and the plugin layer in `FuckThisCulling`. Folders below are file locations under `src/FuckThisCulling/`. All classes are `internal sealed` unless noted.

**Plugin layer**

| Component | File | Responsibility | Owns | Contract / deps |
|---|---|---|---|---|
| `Plugin` (public, BepInEx) | `Plugin.cs` | Unity entry: `Awake/Update/LateUpdate/OnGUI/OnDisable/OnDestroy`, scene events, wiring | references to the components below | Keeps the type name, GUID and attributes. Under 250 lines. |
| `PluginSettings` | `Settings/PluginSettings.cs` | All binds on `Plugin.Config`, `RemovedSettings`, descriptions, the `KeepAllResearchGeometryVisible` reset | the 62 `ConfigEntry` fields, renamed only where WP-B3 names already apply (no key changes) | `static PluginSettings Bind(ConfigFile config)`. `SettingDefaults.cs` moves next to it. |
| `HiZController` | `Raid/HiZController.cs` | Mode state machine, preparation driver, activation, handoff finish, `Reset`/`ReturnToVanilla` teardown chain, topology refresh; implements `IEngineHost` | `Mode`, `_engine`, `_preparation`, `_gate`, `_engineWorld`, `_world`, `_camera`, `_coveragePolicyChanged` | **The only writer of `Mode` and of `EnableHiZCulling.Value`.** API: `RequestMode(TestMode)`, `Update()`, `Reset(string,bool)`, `Engine`, `Gate`. |
| `RaidState` | `Raid/RaidState.cs` | `TryLiveRaid`, `ActivationWindow` (static, unchanged signature), `ActivationReady`, `CountdownReady`, `TryPreparationCamera`, `ActiveRaidCamera`, `LootPreparationReady` | none (probes) | Pure reads of EFT singletons. |
| `StartupTimeline` | `Raid/StartupTimeline.cs` | `ObserveStartup*`, `LogStartup*`, `StartupNumber/Offset`, timeline fields | the startup timestamps | Debug log lines byte-identical. |
| `BundleAssets` | `Raid/BundleAssets.cs` | Bundle load/unload, `PrepareShader`, `ResolveActorMaskShader` | `_bundle`, `_shader`, actor-mask shader | |
| `StatusNotice` | `Ui/StatusNotice.cs` | `_notice` text sink (`Report`, `ReportFailure`, `ReportBenchmarkProgress`) | notice string, `_nextOverlay` reset | Shared by controller, menu and overlay. |
| `ControlsMenu` | `Ui/ControlsMenu.cs` | Content of the former `Plugin.Controls.cs` | menu state | Mode requests go through `HiZController.RequestMode`. `Benchmark` no longer writes the checkbox. |
| `OverlayController` | `Overlay/OverlayController.cs` | Content of the former `Plugin.Overlay.cs` | overlay fields | Reads `VisibilityEngine.Statistics`. |
| `JitAddressResolution` | `Diagnostics/JitAddressResolution.cs` | Content of the former `Plugin.JitResolution.cs` | resolver state | |
| `RuntimeMeasurement` (static) | `Diagnostics/RuntimeMeasurement.cs` | Former `Plugin.RuntimeMeasurement.cs`: `Active`, `Start`, `Sample`, `Stop` | static active capture | Replaces `Plugin.ActiveRuntimeMeasurement` everywhere, including `tests/unit/Plugin.cs` (the stub becomes `tests/unit/RuntimeMeasurement.cs`). |
| `RuntimeMetrics` | `Diagnostics/RuntimeMetrics.cs` | One explicit capture: counters, sampled rows, provenance text, CSV header, row and totals, `Sample`, `Stop`, `Dispose`. Composes the seven classes below | `_ledger`, `_rows`, `_profilers`, `_callbacks`, `_cameraLog`, `_audit`, output path, timing and epoch fields (18 instance fields at M4; 59 before the split) | Non-private surface unchanged. Takes `HiZController` and a `VisibilityEngine` (plugin-layer consumer, flagged in §2.3). |
| `CounterLedger` | `Diagnostics/CounterLedger.cs` | Cumulative counters, chunked per-row deltas, the totals sidecar | `_backgroundAuditReasons`, `_total`, `_previous`, `_deltaChunks` | Field `_ledger` of `RuntimeMetrics`. |
| `SampleRows` | `Diagnostics/SampleRows.cs` | The per-row column arrays and the GC baselines | the 12 column arrays, `_count`, `_lastGc0/1/2` | Capacity 72,000 rows; `RuntimeMetrics.Sample` returns -1 beyond it. |
| `ProfilerRecorderSet` | `Diagnostics/ProfilerRecorderSet.cs` | The four profiler recorders and their unit flags | 4 `ProfilerRecorder`, 4 unit flags | `IDisposable`. |
| `CameraEventLog` | `Diagnostics/CameraEventLog.cs` | Camera log and camera events | `_cameras`, `_events`, `_cameraCount`, `_eventCount` | |
| `CallbackThreadTracker` | `Diagnostics/CallbackThreadTracker.cs` | Callback thread identities | `_identities`, `_last` | |
| `AuditCapture` | `Diagnostics/AuditCapture.cs` | The audit population studies of the capture: engine attach and detach, the study list, the export | `_studies`, `_policy`, `_engine`, `_epoch`, `_subjects`, `_exportError` | Holds the attached `VisibilityEngine` (plugin-layer diagnostics → L4, as before). |
| `AuditPolicySnapshot` | `Diagnostics/AuditPolicySnapshot.cs` | The cold-recovery and shared-audit-budget policy of the last attached engine, snapshotted at the attach/detach boundary for the provenance text | the snapshot fields | Owned by `AuditCapture`. |

`IEngineHost` (`Engine/IEngineHost.cs`): `bool EngineLive { get; }`, `TestMode Mode { get; }`, `bool DebugVisible { get; }`, `void Report(string message)`, `void ReportFailure(string message)`, `void Diagnostic(string message)`. `RequiredConfirmation` and `NativeJitterCycleFrames` move to static `JitterConfirmation` helpers that take `PluginSettings`. `Directory` is replaced by `ModPaths.PluginDir` for `GpuTiming` (same directory: the plugin DLL folder). Preparation-only needs (`TryPreparationCamera`, `LootPreparationReady`, `PrepareShader`) are passed to `StartupPreparation` as `RaidState` and `BundleAssets` constructor arguments, not through the host.

**Perfect Culling layer** (`PerfectCulling/`)

| Component | Responsibility | Owns | Contract |
|---|---|---|---|
| `PcGeometryGate` | Boundary owner: topology (`PrepareTopology`, `TopologyGeneration`/`WriterGeneration` statics), snapshot, handoff cursors, `CanDisable`/`HasExternalEnabledWriter`/`IsPcLodGroup`, `Status` composition | `Owned`, `Proxies`, `ShadowGroups`, `ShadowLods`, `_details`, `_snapshot`, prepared arrays, `_startupHidden`; the seed fields live in `PcDesiredSeed` | Composes the sub-owners below and exposes them as get-only properties `Retained`, `Lights`, `LodGroups` and the field `Seed`. The engine calls sub-owners directly for their concerns. Split at M4 along its seams (topology discovery, seed, snapshot, handoff, restore, native drain, views) into the classes in the rows below; the gate keeps the boundary state and forwards by name. |
| `PcLayout` | Reflection layout (`Layout` nested type moved out), group-counter accessor, single `_recomputeVisibilityJobHandle` lookup | cached `FieldInfo`/compiled accessors | Shared by the gate, the observer and the sub-owners |
| `PcRetainedDetails` | Retained-detail ledger (`_retainedDetails`, `_retainedHistory`, `_retainedOrder`), baselines, validation and the `RevealRetained` choke point, hold-observer notification, paced refresh | `_retained*` (ledger, history, order, reveal counters) | Replaces the engine's field writes with methods `RequestFollowLanes()`, `BeginFollowerClaim()`/`EndFollowerClaim()` and `DeferFollow()`, whose bodies are the current assignments. Logging goes through `Log`/`IEngineHost.Report` passed at construction, replacing the `RetainedLog` delegate. Notifies `IPcGateHoldObserver`. Split at M4: readiness, the uncertain-follower index and the refresh cursor are the three classes in the rows below; this class keeps the non-private surface and forwards `RequestFollowLanes`, `BeginFollowerClaim`, `EndFollowerClaim`, `DeferFollow`, `FollowUncertain` and `EndUncertain`. Every `Renderer` flag write of the retained component stays here, each followed by `NativeWriteTrace.Record`. |
| `PcLightEligibility` | Light follower | `_light*`, `FollowedLight` | from `.LightEligibility.cs` |
| `PcLodGroupOwnership` | Static-cell LODGroup capture/enable/restore | `_lodGroup*` | from `.LodGroupOwnership.cs` |
| `PcWriterSuppression` (static Harmony) | `Targets`, `StaticWriterPrefix`, engage/release | `_engaged`, the `.pc-static-writers` Harmony | split from `PcDynamicGridPassthrough` |
| `PcDecodeObserver` (static Harmony) | Decode prefix/postfix/finalizer, `DesiredReady`/`DesiredReadyAt`/`GroupDecoded` | decode epoch/cell/generation statics, the `.decode` Harmony | split from `PcDynamicGridPassthrough` |
| `IPcGateHoldObserver` | `DetailHidden(Renderer)`, `DetailDrawable(Renderer)`, `AllDetailsDrawable()` | n/a | `gate.BindHoldObserver(observer)` / `UnbindHoldObserver()` |
| `ShadowLodGroup.Suppressed` | becomes get-only plus `internal void SetSuppressed(bool)` called only by `ShadowProxyController` | | |
| `PcTopologyCollector` | Topology discovery: `CollectSteps`, group renderer and proxy collection, external-enabled-writer collection, GPU-instancer probe | none; it is the only filler of the gate's eight membership collections, handed in by reference | Built by the gate. |
| `PcDesiredSeed` | Desired-visibility seed: capture and refresh, `SeedReady`, the seed status suffix | `_useDesiredSeed`, `_desiredVisibility`, `_decodeCamera`, `_seedWaitStart` and the other seed fields | Gate field `Seed`. Seed union and applied-hidden semantics unchanged. |
| `PcSnapshotCapture` | `SnapshotGeometrySteps` and `LightSteps`: the Snapshot phase of the handoff | none; writes the gate's `Snapshot` through its `Capture…` methods | Built by the gate. |
| `PcHandoff` | `HandoffGeometry`, `ReconcileGeometrySteps`, `RestoreUnclaimedSteps`, `ClearHideFlags`: the reconcile at handoff | `_restoredDetails` | Built by the gate over the gate and `PcSnapshotCapture`. |
| `PcRestore` | The exact `Restore` body | none | Statement order unchanged (`AGENTS.md`, "Ownership and restoration invariants"). |
| `PcNativeDrain` (static) | `Complete`, `PauseDrain`, `DrainLightAutocull`, `SettleLightAutocull`, `DrainNativeLightWorker` and its `…Steps` | none | Settles PC's pending jobs and the native light worker before the gate reads or writes flags. |
| `PcViews` (static) | `SetView<T>`, `ListView<T>`, `MapView<K,V>`: read-only struct windows over collections an owner keeps private | none | The gate's read APIs return these instead of the collections (criterion 4b). |
| `RetainedReadiness` | Stop and suspend flags, failure text, `RetainedReadinessLost`, `SuspendRetained`, `TryRearmRetained`, `AnyStartupActive` | `_retainedStopped`, `_retainedSuspended`, `_retainedFailure`, `_retainedResumptions` | Field `_readiness` of `PcRetainedDetails`. |
| `UncertainFollowers` | Follower index and order, `FollowUncertain`, `EndUncertain`, `EndWant`, the follower-claim bracket, the follow-lane protocol, tombstones | `_follow*`, `_claimFollowers` | Field `_followers` of `PcRetainedDetails`. |
| `RetainedRefreshCursor` | The former nested paced refresh cursor, now top-level | its pass generation (`_passGeneration`) | One cursor over the retained order (`PcRetainedDetails._retainedRefresh`) and one over the follow order (`UncertainFollowers._followRefresh`). |

Harmony owner ids (`PluginInfo.Guid + ".pc-static-writers"`, `".decode"`) and the gate status substrings are unchanged.

**Engine layer** (`Engine/`)

| Layer | Component | File | Responsibility | Owned per-slot state (former `Entry` fields) | Other owned state |
|---|---|---|---|---|---|
| L0 | `SlotCollections` | `Engine/Slots/DenseSlotSet.cs`, `SlotFifo.cs` | `DenseSlotSet`: swap-remove set with a position array (exact `List.Add` / tail-swap `RemoveAt` semantics of today). `SlotFifo`: intrusive doubly linked FIFO over `int[] previous/next` (exact semantics of `QueueHide`/`CancelHide`). | replaces `ownedIndex`, `desiredIndex`, `retryIndex`, `behindHiddenIndex`, `fastAuditIndex`, `pendingPrevious/Next` | Unity-free, linked into `tests/unit` |
| L0 | `ShaderIds` | `Engine/Query/ShaderIds.cs` | every `Shader.PropertyToID` static | | |
| L1 | `RendererRegistry` | `Engine/Registry/RendererRegistry.cs` | Slot identity: staging adds, `Seal(capacity)`, dynamic reserve and free list, `_rendererIndex`, owner membership index, retire/promote/rebind, version/incarnation, `EligibleCount(int kind)` (private `int[3]`) | private nested `Record`: `renderer, transform, gameObject, filter, mesh, kind, pc, proxy, sky, decal, dynamic, retired, loot, interactive, window, body, animator, animation, attachedToPlayer, parent, anchor, anchorParent, rawBounds, localBounds, matrix, version, incarnation, rendererId, preparedMetadata, dynamicIndex, checkedPass, checkedVersion, startupCandidate` | `_ownerEntries`, `_ownerQueue`, `_queuedOwners`, `_retiredOwners`, `_activationDeadline`, `_reservedLayerMask`, `_eligibleLayerMask` |
| L1 | `CoverageClassifier` (static) | `Engine/Registry/CoverageClassifier.cs` | material kind, decal, sky, glass, driver detection, `CoverageReason` | | Shared by registration and census (removes A1 duplication) |
| L1 | `QueryBoxes` | `Engine/Registry/QueryBoxes.cs` | `Box[]`/`BoxAxes[]`, `MakeBox`, oriented bounds, dirty range, `Flush(ComputeBuffer bounds, ComputeBuffer axes)` | `boundsDirty`, `orientedBox`, `axes` | Box policy captured at today's `InitializeCoverageSteps` point (`_boxScale`, `_boxPadding`, `_staticBoxPadding`, small-object and detail fields), as the `CoverageCapture` snapshot (§2.4) |
| L1 | `SuppressionLedger` (+`Writer`) | `Engine/Suppression/SuppressionLedger.cs` | Engine-owned hides and their exact native baselines | `owned` (as `DenseSlotSet`), `oldForce`, `oldShadow`, `appliedShadow`, `disabledHide`, `behindHide` (as a `HideKind` byte: `Proven=0`, `Behind=1`), the behind-hidden `DenseSlotSet`, `startupDisabled`, `startupForced` | `SuppressedCount(int kind)` and `StartupSuppressed` (private storage) |
| L1 | `CandidateTable` | `Engine/Classification/CandidateTable.cs` | Proof state | `desired` (`DenseSlotSet`), `admitted`, `occludedSamples`, `waiting`, `confirmationPrevious`, `confirmationDeadline`, `censusProofStartFrame`, `metricProofSession/Frame`, `lastState` | confirmation FIFO head/tail/clock (from `ConfirmationQueue.cs`); `InFrustumCount(int kind)`/`SetInFrustum(int kind, int count)`; its only writer is `SlotLifecycle.CopyFrustumCounts()` (former `CopyFrustumCounts`, `ClassificationBookkeeping.cs:12-19`), which `ResultConsumer` calls at today's call sites |
| L1 | `HideQueue` | `Engine/Classification/HideQueue.cs` | Pending hides and external-disable retries | `pending*` (as `SlotFifo`), `pendingGeneration`, `pendingVersion`, `metricSession`, `metricEnqueueFrame`, `retry` (`DenseSlotSet`), `nextStatusCheck` | `AlreadyDisabledCount(int kind)` (private `int[3]`) |
| L1 | `GateHoldTable` (+`Writer`) | `Engine/PcIntegration/GateHoldTable.cs` | Registered slots the PC gate holds hidden | `lodGateHidden` | `PcGateHidden` count |
| L1 | `PacketGuards` | `Engine/Query/PacketGuards.cs` | Packet validity of the GPU query ring: `Invalidate(slot)` (called by `SlotLifecycle.Invalidate` step 11), `Snapshot(ringSlot, trace)` at submit, `Validate(ringSlot, data)` and `GuardLane` (reason 22) at consume, the packet generation (`Generation`, `Advance()`), `TryGetVersion`, `VersionsValid`, `Invalidated(ringSlot)` | per-ring-slot invalidated entries, version snapshot and `versionSnapshotValid` (former `QuerySlot` fields) | `_generation`, the recorded flags. Constructed by `EngineCore` over `RendererRegistry` and `QueryBoxes`; L1 although it lives in `Engine/Query/`. |
| L1 | `IAuditStudyObserver` | `Engine/Coverage/IAuditStudyObserver.cs` | The slot-keyed events the audit population study observes (`Added`, `Removed`, `Query`, `Deferred`, `Policy`, `Change`, `Visit`, `VisitLane`); bound through `SlotLifecycle.BindAuditObserver`, `CoverageAudit.BindAuditObserver` and `RendererSuppression.BindAuditObserver`, each holding one nullable reference | | Replaces the old audit-study delegate seams. Implemented by `AuditStudy` (L5). |
| L1 | `VisibilityDeltaCache` | unchanged | | | |
| L1.5 | `HeldMask` | `Engine/Query/HeldMask.cs` | 2-bit GPU held/hidden mirror: `Sync(slot)` reads ledger, candidates and gate hold; `Flush(CommandBuffer)` | | `_heldBits`, `_heldMask` buffer, dirty range |
| L1.5 | `AuditLanes` | `Engine/Coverage/AuditLanes.cs` | Fast/cold lane membership: `Sync(slot)` (body of today's `SyncAuditLane`/`QualifiesForColdRecovery`, reading L1 tables) | `auditIndex`, `fastAuditIndex`, `coldRecoveryNode`, `coldRecoveryWake`, `unsupportedRecoveryDriver`, `coldAuditRemaining` | `_coverageAuditEntries`, `_fastAuditEntries`, `_coldRecovery` |
| L2 | `DisabledLodController` | `Engine/PcIntegration/DisabledLodController.cs` | Facade of the LODGroup disable state machine: the budget, dwell and catch-up constants, the shadow-topology phase, ownership transitions (`OwnerChanged`, `ResolveForHold`, `CountHeld`, `GateHoldReleased`, `ReleaseSlot`, `Detach`), the catch-up cursor, one-line forwarders. Builds the four parts below | none itself (`lodGroup` and `lodResolved` are the per-slot links in `LodMembership`) | `DisabledLodStatus`; `DisabledLodGroup` is in `Engine/PcIntegration/DisabledLodGroup.cs` (passive record, `internal` fields). Writers: all `DisabledLodGroup` fields from `DisabledLodController.cs`, `LodGroupResolver.cs` and `LodGroupSwitch.cs`; `ShadowLodState.lodGroup` from `DisabledLodController.cs` and `LodGroupResolver.cs` (criterion 4c). |
| L2 | `LodMembership` | `Engine/PcIntegration/LodMembership.cs` | Per-slot group links, the shadow-state index, the only holder of the gate (`HasGate`, `IsPcLodGroup`, `GateHidesDetail`), the hidden predicates (`MemberHidden`, `ShadowMemberHidden`, `MembersHidden`, `ValidateMembers`) | `_slotGroups`, `_slotResolved` (replace `lodGroup`, `lodResolved`) | `_shadowStates`. Writes no group or shadow field. |
| L2 | `LodGroupResolver` | `Engine/PcIntegration/LodGroupResolver.cs` | Tracked groups, `Resolve`, `Forget`/`ForgetTopologyDependent`, `RequeueAll` | | `_groups`, resolution scratch, `TrackedGroupCount` |
| L2 | `LodGroupSwitch` | `Engine/PcIntegration/LodGroupSwitch.cs` | The write side: the dwell queue, the active list, `Release`, `Invalidate`, `QueueGroup`, `MarkForgotten`, `ReleaseAll`, `RequeueRestored`, the private `Audit` and `Apply`. Both `LODGroup.enabled` writes of the engine are here, each followed by `NativeWriteTrace.Record` | | `_queue`, `_queueHead`, `_active`, `_restored`, budget and audit cursors, counters `Applies`, `Releases`, `AuditReleases`, `Relinquished`, `IneligibleGroupCount`, `DisabledGroupCount` |
| L2 | `LodGroupCensus` | `Engine/PcIntegration/LodGroupCensus.cs` | Read-only census view of members and groups (`CensusMember`, `CensusGroup`) | | |
| L2 | `ShadowProxyController` | `Engine/PcIntegration/ShadowProxyController.cs` | PC shadow LODs, sibling shadow proxies, group inheritance, `WriteShadowLod` | `shadowGroups`, `shadowPreservedSize` | `ShadowLodState`/`ShadowGroupState` (passive records in their own files with `internal` fields; only `ShadowProxyController.cs` writes their fields, except `ShadowLodState.lodGroup`), sibling sets, counters |
| L2 | `GateHoldTracker` | `Engine/PcIntegration/GateHoldTracker.cs` | Implements `IPcGateHoldObserver` (former `PcDetailHidden/Drawable/sDrawable`), catch-up replay. Extracted in WP2.4, after DisabledLodController. | (writes `GateHoldTable`) | |
| L2 | `PcFollowLanes` | `Engine/PcIntegration/PcFollowLanes.cs` | Uncertain-follow lane registration, per-consume budget, overflow | `pcFollow`, `pcFollowQueued` | budget and overflow. The constructor takes `int perConsume` (production 256); `pcFollowPerConsumeOverride` is deleted. |
| L2 | `RendererSuppression` | `Engine/Suppression/RendererSuppression.cs` | **The only engine writer of `renderer.enabled/forceRenderingOff/shadowCastingMode` for Hi-Z hides:** `Hide(slot, HideKind)`, `Restore(slot)`, `ConvertBehindToProven(slot)`, startup claims (`SeedStartupVisibility`, `RestoreStartupFlags`, from `StartupVisibility.cs`) | (writes `SuppressionLedger`) | `StateWrites`, `HideTransitions`, `RestoreTransitions` |
| L2 | `BehindHides` | `Engine/Policies/BehindHides.cs` | Off-screen behind candidates: bucket queues, `Observe`, `Pump(budget)`, requeue/hand-back, `TryBehindCone` (static), dispatch bind values | `behindLane`, `behindQueued`, `behindPrevious/Next`, `behindVersion`, `behindGeneration`, `behindBucket` | `_behindHeads/_behindTails`, counters |
| L2 | `TinyHoleStability` | `Engine/Classification/TinyHoleStability.cs` | View-change detector driving delta-cache tiny-hole filtering | | `_tiny*` |
| L2 | `HideScheduler` | `Engine/Classification/HideScheduler.cs` | `QueueHide/CancelHide/ClearPending`, per-frame budgets (`HideBudgets.cs` content), the external-status retry pass, the pending-hide pump | | `_hideAttempts`, `_queueVisits`, `_statusChecks`, `_budgetFrame`, `_retryCursor`, `hideWarmupStartedAt` |
| L2 | `ConfirmationPolicy` | `Engine/Classification/ConfirmationPolicy.cs` | Admission: `AddWaiting/RemoveWaiting/DrainConfirmations`, `RefreshConfirmationPolicy`, `ResetClassification` | (writes `CandidateTable`) | `_admissionToken`, `_reapplyDesired`, `_reconfirmDesired`, `_classificationInvalid`, `_expiredRequeue`, `EffectiveConfirmationQueries` |
| L3 | `ResultConsumer` | `Engine/Classification/ResultConsumer.cs` | Facade and orchestration of a consume: `ConsumeData`, `Outcome`, `IncrementalPoseReason`, `BeginRetained`, `DecodeRetained`, one-line forwarders for the timings, counters and entry points. Builds the five parts below | | `_lastConsumed`, `_applied`, `_holdNewOcclusion`. The retained packet `_retained` lives in `VisibilityEngine` and goes to `RetainedConsumeEntry` by `ref`; the consumer reads `RetainedSample` copies and `ConsumeContext` values. |
| L3 | `ConsumeStatistics` | `Engine/Classification/ConsumeStatistics.cs` | All consume timings and counters, get-only outside the type, with event-named mutators; `MillisecondsSince` | | 35 get-only properties |
| L3 | `PacketDecoder` | `Engine/Classification/PacketDecoder.cs` | `UpdateVisibilityCache` (the delta-cache scan), `EnsureClassificationCache`, `SyncBehindSetting`, `MarkClassificationReady`, the trace lane loop | | `_lastDecodedToken`, `_classificationCacheReady` |
| L3 | `LaneClassifier` | `Engine/Classification/LaneClassifier.cs` | The per-changed-lane loop of `ConsumeData` (statement order unchanged), `RestoreQueued`, `Allocate` | | `_applyQueue` |
| L3 | `BehindFollowLanes` | `Engine/Classification/BehindFollowLanes.cs` | PC-follow and behind apply: `BeginConsume`, `Transition`, `AfterRestore`, `HandBack`, `RequeueOrHandBack`, `DrainBehindQueue` | | the gate, `PcFollowLanes` and delta-cache references it shares with the classifier and the decoder |
| L3 | `SuppressionPump` | `Engine/Classification/SuppressionPump.cs` | The end-of-pump sequence (`PumpSuppression`, `PumpSuppressionOnly`: pending hides, behind pump, LOD catch-up, LOD apply), `BeginSuppressionBudget`, the confirmation drains, `RestoreAllMeasured`/`RestoreAllApplied`, `ApplyBehindHides`, `ApplyDisabledLods` | | `_restoreAll` |
| L3 | `RestoreTriggers` | `Engine/Classification/RestoreTriggers.cs` | `Stale`, `ExpireHeldVisibility`, the other-camera restore (`BeginOtherCamera`, `RecordOtherRestoration`, `EndOtherCamera`) | | `_expiryFrame`, `_lastOtherCamera` |
| L3 | `SlotLifecycle` | `Engine/Lifecycle/SlotLifecycle.cs` | Registration (`AddPreparedCandidate`), invalidation, retire/promote/reuse, `BeforeOwnerMutation`/`AfterOwnerMutation`, `RefreshCoverage` drain, owner mutations (`InspectOwner`, `DrainOwnerQueue`), box rebuild, one-line forwarders for the three parts below | | the gate, delta-cache, audit-observer and coverage-pass references the parts read at each use |
| L3 | `SlotEligibility` | `Engine/Lifecycle/SlotEligibility.cs` | `EligibilityReason(in Facts, bool)`, `CoverageEligible`, `CoverageReason`/`RecordCoverageReason`, the native-glass flag (`CaptureNativeGlass`, `SyncNativeGlass`) | | `_nativeGlassActive`. A leaf: it reads the registry, the settings and `SlotLifecycle.EngineSeams`. |
| L3 | `DynamicGeometryRefresh` | `Engine/Lifecycle/DynamicGeometryRefresh.cs` | `ValidatePendingGeometry`, `RefreshDynamicEntryCore`, `RejectPlayerAncestry` | | stateless; calls back into its `SlotLifecycle` owner |
| L3 | `HandoffReconciler` | `Engine/Lifecycle/HandoffReconciler.cs` | The handoff dirty journal and the seed reconciliation: `Allocate`, `Reset`, `MarkSeeded`, `MarkDirty`, `ReconcileNext`, `ReconcileSeedEntry`, `DirtyCount` | `handoff` (`seeded`, `dirty`; former `handoffDirty`) | `_handoffDirty` journal queue |
| L3 | `CoverageAudit` | `Engine/Coverage/CoverageAudit.cs` | `Audit()` and `RunBackgroundAudit` budgets, cold-recovery tick | | `_auditCursor`, `_nextAudit`, `_unownedRefreshes`, `_coverageAuditMs`, `_coldRecoveryFrameVisits` |
| L3 | `CoverageLifecycle` | `Engine/Lifecycle/CoverageLifecycle.cs` | unchanged (move only) | | |
| L3 | `QueryPipeline` | `Engine/Query/QueryPipeline.cs` | GPU resources (`_levels`, `_info`, `_bounds`, `_axesBounds`, `_previousVisibility`), kernels, `_renderCommands`, `GpuTiming`, slot ring, `BeginSubmit`/`CompleteSubmit` (former `PreRender` body), `RecordQueryCommands`, readback completion, `TakeNewest`, layout validation. Packets are checked against `PacketGuards.Generation`; the root's `DiscardPacketGeneration` calls `PacketGuards.Advance()` | | `_serial`, `_lastQuery`, `_width/_height/_mask/_words/...`, counters `Submitted`/`BusyDrops`/`ReadbackErrors` (get-only properties), `_depthMapping` (live-tracked, not captured: set in the constructor, in `Commit`, and by `SyncDepthMapping` per `VisibilityEngine.cs:1365-1372` at `aac2d6a`), `_timing` (created at both `GpuTiming` sites, `:387-390` and `:455-458` at `aac2d6a`) |
| L3 | `QuerySlot` | `Engine/Query/QuerySlot.cs` | the `Slot` class with its 4 partial extensions merged | | |
| L3 | `DispatchBindings` | `Engine/Query/NearZone.cs`, `NearOccluderIgnore.cs`, `DecalPolicy.cs`, `DetailPixelSpace.cs`, `StableProjection.cs` | One small class or static per dispatch policy: settings read plus a bind method (`BindNearZone`, `BindNearIgnore`, `BindDecalPolicy`; the `Bind` methods take the `CommandBuffer`, the `ComputeShader` and the dimensions they read, see the Phase 3 notes). `DecalPolicy.SyncDecalPolicy` keeps its invalidate-once behavior and calls the root's invalidation through its `Action`. `StableProjection` and `DetailPixelSpace` hold projection and pixel-space helpers. | | |
| L3 | `ActorMask` | `Engine/Query/ActorMask.cs` | Own stencil pass, FTFX source, lifetime | | actor-mask fields |
| L3 | `OpticView` | `Engine/Query/OpticView.cs` | Optic recognition, optic pyramid command buffer and resources, view capture, `RecordMerge(CommandBuffer, QuerySlot, int groups)`, live/hold state | | `_optic*` |
| L4 | `EngineCore` | `Engine/EngineCore.cs` | CPU composition root: builds the L0–L3 CPU components in dependency order and exposes each as a get-only property (`Registry`, `Boxes`, `Guards`, `Candidates`, `HideQueue`, `Ledger`, `GateHolds`, `HeldMask`, `AuditLanes`, `TinyHoleStability`, `DisabledLods`, `PcFollow`, `Shadows`, `GateHoldTracker`, `Suppression`, `Behind`, `Scheduler`, `Confirmation`, `Lifecycle`, `Audit`, `Consumer`). API: `Seal` and `BeginRestoreAll`/`FinishRestoreAll`, the two phases of `RestoreAll`, which spans the root's freeze and packet generation | none of its own besides references | Never passed to its components. This is the fixture entry point. |
| L4 | `StartupPreparation` | `Engine/Lifecycle/StartupPreparation.cs` (top-level; no longer nested) | Phase state machine and handoff cursors. Builds the staged `VisibilityEngine` and passes it to `ConsumeSteps`/`Consume` and returns it from `AdvanceHandoff` (accepted L4→L4 edge, see "Accepted edges") | | Split: `PreparationWalker.cs` (discovery, `AncestorContext`, no engine dependency), `PreparationTimings.cs` (phase and step timings, returned as a value instead of written into engine fields). The `Cancelled` meaning is split into `Committed` and `Cancelled`. |
| L4 | `TopologyRefresh` (static) | `Engine/Lifecycle/TopologyRefresh.cs` | The single copy of the PC handoff step order (A7), used by `HiZController` and `StartupPreparation` | | |
| L4 | `PreparedHandoff` | `Engine/PreparedHandoff.cs` | The staged preparation and handoff steps moved out of the root: `PrepareRuntime` orchestration, `RefreshPreparedCameraSteps`, `AbsorbPreparedMutationsSteps`, `RefreshPcMembershipSteps`, `SnapshotRendererSteps`, `ReconcileSeedSteps`, `ShadowFinalizeSteps`, `InitializeCoverageSteps`, `AddCandidate`, `CollectSiblingShadowProxy`, `InitializeShadowLods`, `PrepareShadowLods` | none | Built by the root over components plus a `RootSeams` struct of delegates (preparing, committed, restore, camera, owner-mutation hooks, `AllocateStorage`). `PrepareRuntime` and `AbsorbPreparedMutationsSteps` take the `VisibilityEngine` as a method parameter and forward it to `StartupPreparation.ConsumeSteps`. The storage fan-out (`AllocateStorageSteps`) stays in the root. |
| L4 | `RetainedConsumeEntry` | `Engine/RetainedConsumeEntry.cs` | The gameplay-camera retained-result consume: `BeginGameplay`, `TakeRetained`, `ConsumeRetained`, `OtherCamera`, `Stale`, `SampleOf`, and the churn trace (`StartTrace`, `ExportTrace`, `TraceActive`, `TraceComplete`, `TraceFrameBegin`, `TraceClassification`) | `_trace`, `_traceSlot`, the diagnostic stale/inactive/restoring state | Built by the root over components plus a `RootSeams` struct (camera, diagnostics, restore, fail). The root keeps `_retained`, `Rejection` and `ResultAge` and passes them by `ref`. Takes `ChurnTrace` and `EngineStatistics` (L5). |
| L4 | `VisibilityEngine` | `Engine/VisibilityEngine.cs` (non-partial; 747 lines and 30 instance fields at M4) | Root: owns `EngineCore`, `QueryPipeline`, `OpticView`, `RetainedConsumeEntry` and `PreparedHandoff`; constructs `ActorMask` and the dispatch bindings; capability gate; camera callback routing (`PreCull/PreRender/PostRender`); freeze; `Fail`; `Dispose` order; one-line forwarders over the components | `_disposed`, `_invalid`, `_committed`, `Rejection`, `Frozen*`, `_retained`, `_deltaCache`, `_coverageLifecycle` | The external API keeps today's names (`RestoreAll`, `Dispose`, `Invalid`, `CameraLayoutInvalid`, `Rejection`, `PreparedCameraMatches`, `PreparedCameraObjectMatches`, `RefreshPreparedCameraSteps`, `RefreshPcMembershipSteps`, `ShadowFinalizeSteps`, `SyncDepthMapping`, `ToggleFreeze`, `StartTrace`, `TraceActive`, `TraceComplete`, `ExportTrace`, `ExportCullingCensus`, `DisabledLodStatus`, `OverlayMetrics`). `OverlayMetrics()` builds the overlay input through `EngineStatistics`; no separate `Statistics` property exists, because nothing reads one. |
| L5 | `CullingCensus` | `Engine/Diagnostics/CullingCensus.cs` | Census export over the components handed to its constructor (no engine reference): static `CensusPolicy`, `CensusConfigSha256`, `CensusAaPolicy`, `ExportModeA(settings, pc, camera)`; instance `Export(QuerySlot)` | | Census uses `CoverageClassifier` instead of a scratch `Entry`. Output bytes are unchanged. |
| L5 | `AuditStudy` | `Engine/Diagnostics/AuditStudy.cs` (from `AuditPopulation`) | The audit population study (former nested `AuditPopulationStudy`); implements `IAuditStudyObserver`; `Close(status)` | per-subject records (private) | Built over `RuntimeMetrics` and the component tables, with no `VisibilityEngine` parameter. |
| L5 | `ChurnTrace` | `Engine/Diagnostics/ChurnTrace.cs` | The churn trace session (former `TraceSession` plus the trace methods): `FrameBegin`, `Classify`, `Export(registry, boxes)`, `Complete` | per-slot flip counters, frames | The armed instance is held by `RetainedConsumeEntry`. |
| L5 | `EngineStatistics` | `Engine/Diagnostics/EngineStatistics.cs` | The four overlay accumulators `OverlayPrepareMs`/`OverlayConsumeMs`/`OverlayCallbackMs`/`OverlayOtherMs` (get-only, `Add…` mutators) and `OverlayInput(...)`, which builds `OverlayHistory.Input` on demand | the four accumulators | A class, not a struct. The overlay reaches it through `VisibilityEngine.OverlayMetrics()`. |
| L5 | `DiagnosticFormat` (static) | `Diagnostics/DiagnosticFormat.cs` (namespace `FuckThisCulling.Diagnostics`; not under `Engine/`) | Round-trip number formatters and the always-quoted CSV field `Csv(string)` shared by the census and the churn trace | | Output bytes are unchanged. |

### 2.3 Allowed dependencies (acyclic; "→" means "may reference")

- L0/L1 tables → nothing in the engine except `SlotCollections`. `RendererRegistry` → `CoverageClassifier`.
- `HeldMask` → `SuppressionLedger`, `CandidateTable`, `GateHoldTable`. `AuditLanes` → `RendererRegistry`, `QueryBoxes`, `SuppressionLedger`, `CandidateTable`, `HideQueue`.
- `DisabledLodController` → `RendererRegistry`, `SuppressionLedger`, `GateHoldTable`, `ShadowLodState` (data type only), `PcGeometryGate` (read queries).
- `ShadowProxyController` → `DisabledLodController`, `RendererRegistry`, `PluginSettings`, gate.
- `GateHoldTracker` → `GateHoldTable.Writer`, `DisabledLodController`, `HeldMask`, `RendererRegistry`.
- `RendererSuppression` → `SuppressionLedger.Writer`, `DisabledLodController`, `ShadowProxyController`, `HeldMask`, `AuditLanes`, `VisibilityDeltaCache`, `CandidateTable`, `RendererRegistry`, gate (`CanDisable`).
- `BehindHides` → `RendererSuppression`, `PcFollowLanes`, tables. Its pump also needs `ValidatePendingGeometry`, so it uses the same split: `BehindHides.TryDequeue` plus a `ResultConsumer` loop that validates through `SlotLifecycle`, in today's `ApplyBehindHides` statement order. `PcFollowLanes` → gate `Retained`, `VisibilityDeltaCache`, `RendererRegistry`.
- `HideScheduler` → `HideQueue`, `RendererSuppression`, `CandidateTable`, `QueryBoxes`. It never references `SlotLifecycle`. `ValidatePendingGeometry` (`CoverageRegistry.cs:981`) calls `RefreshDynamicEntry`, a lifecycle operation, so it moves to `SlotLifecycle`. The pending-hide pump loop is split: `HideScheduler.TryDequeue(out int slot, out bool valid)` pops the head, applies today's generation/version/desired/admitted/owned/box checks and charges the visit budget. `ResultConsumer` runs the loop and calls `SlotLifecycle.ValidatePendingGeometry(slot)` and then `HideScheduler.ApplyHide(slot)` (hide plus retry bookkeeping, charging the hide budget only when the slot became owned). Statement order is identical to `PumpSuppressionOnly` (`VisibilityEngine.cs:1241-1257`).
- `ConfirmationPolicy` → `CandidateTable`, `HideScheduler`, `HeldMask`, `AuditLanes`.
- `ResultConsumer` → all L2, `SlotLifecycle`, `VisibilityDeltaCache`. `SlotLifecycle` → all L1/L2 plus `CoverageLifecycle`. `CoverageAudit` → `AuditLanes`, `SlotLifecycle`. `SlotLifecycle` never references `ResultConsumer`.
- `QueryPipeline` → `QueryBoxes`, `HeldMask`, `DispatchBindings`, `ActorMask`, `OpticView`, `BehindHides` (read-only bind values), `PacketGuards`. `OpticView` → `ShaderIds`, `QuerySlot` (no reference to `QueryPipeline`).
- `PacketGuards` (L1, `Engine/Query/PacketGuards.cs`) owns the per-ring-slot `invalidatedEntries`, the `entryVersions` snapshot and `versionSnapshotValid`, which today live on `Slot` (`VisibilityEngine.cs:72-75` at `aac2d6a`), and the packet generation (`Generation`, `Advance()`). `SlotLifecycle` calls `PacketGuards.Invalidate(slot)` (former `InvalidateCoveragePackets`). `QueryPipeline` calls `Snapshot` at submit; at consume `RetainedConsumeEntry` calls `Validate`, which calls `GuardLane` (former `SnapshotCoverage`/`ValidateCoverageResult`/`GuardCoverageLane`). `HideScheduler`, `QueryPipeline` and `RetainedConsumeEntry` read `Generation`; the root's `DiscardPacketGeneration` advances it. This removes the `SlotLifecycle` ↔ `QueryPipeline` edge.
- `QueryPipeline` never calls the audit. `VisibilityEngine.PreRender` splits today's body in order:
  1. `QueryPipeline.BeginSubmit(camera)`: the guards, layout check, `SyncDecalPolicy` and `_lastQuery`. It returns false to stop.
  2. `EngineCore.Audit()`.
  3. `QueryPipeline.CompleteSubmit()`: `FlushBounds`, timing drain, slot pick, record, readback.
  This keeps the order of `VisibilityEngine.cs:2006-2049`.
- `VisibilityEngine` → `EngineCore`, `QueryPipeline`, `OpticView`, `IEngineHost`, `PluginSettings`, gate.
- Where the bullets above say that `ResultConsumer` runs a loop, the M4 code runs it in the consumer's parts: the pending-hide loop in `SuppressionPump.PumpSuppressionOnly`, the behind-queue loop in `BehindFollowLanes.DrainBehindQueue` (reached through `SuppressionPump.ApplyBehindHides`), and the PC-follow overflow loop in `BehindFollowLanes.BeginConsume`. The first two call `SlotLifecycle.ValidatePendingGeometry` (which forwards to `DynamicGeometryRefresh`) in the statement order recorded above; the overflow loop checks `QueryBoxes.Valid`.

#### Dependency comparison at M4

Compared against `src/` after WP4.2 (grep of constructors, fields, static calls and method parameters over `Engine/` and `PerfectCulling/`; LSP was not used). Shorthand: *settings* is `PluginSettings`, *host* is `IEngineHost` (both allowed by §2.4), *metrics* is the static `RuntimeMeasurement.Active` and `RuntimeMetrics.Counter` (plugin-layer `Diagnostics/`, replacing `Plugin.ActiveRuntimeMeasurement` since WP1.2), *seams* is a nested `RootSeams`/`EngineSeams` struct of root delegates (no type edge). Every edge that is not in the bullets above is named in "Accepted edges".

| Class | Constructor parameter types | Other referenced engine / PC / diagnostics types |
|---|---|---|
| `DenseSlotSet`, `SlotFifo` | `int` | none |
| `ShaderIds` (static) | n/a | none |
| `RendererRegistry` | none | `CoverageClassifier` (nested `Owners`, `Facts`) |
| `CoverageClassifier` (static) | n/a | `AuditReason`, settings (parameter of `Coverage`) |
| `QueryBoxes` | settings | none |
| `SuppressionLedger` (+`Writer`) | none (`Create(int, out Writer)`) | `DenseSlotSet`, `HideKind` |
| `CandidateTable` | none | `DenseSlotSet`, `SlotFifo` |
| `HideQueue` | none | `DenseSlotSet`, `SlotFifo`, metrics |
| `GateHoldTable` (+`Writer`) | none (`Create(int, out Writer)`) | none |
| `PacketGuards` | `RendererRegistry`, `QueryBoxes` | none |
| `VisibilityDeltaCache` | `int` | metrics |
| `HeldMask` | `SuppressionLedger`, `CandidateTable`, `GateHoldTable` | `ShaderIds` |
| `AuditLanes` | `RendererRegistry`, `QueryBoxes`, `SuppressionLedger`, `CandidateTable`, `HideQueue` | `ColdRecoverySchedule`, `ColdRecoveryPolicy`, metrics |
| `IAuditStudyObserver` | n/a | `AuditLane`, `AuditReason` |
| `DisabledLodController` | `RendererRegistry`, `SuppressionLedger`, `GateHoldTable`, `PcGeometryGate`, `bool` | `LodMembership`, `LodGroupResolver`, `LodGroupSwitch`, `LodGroupCensus`, `DisabledLodGroup`, `ShadowLodState` |
| `LodMembership` | `RendererRegistry`, `SuppressionLedger`, `GateHoldTable`, `PcGeometryGate`, `bool` | `DisabledLodGroup`, `ShadowLodState` |
| `LodGroupResolver` | `RendererRegistry`, `SuppressionLedger`, `GateHoldTable`, `LodMembership`, `LodGroupSwitch` | `DisabledLodGroup`, `ShadowLodState` |
| `LodGroupSwitch` | `LodMembership`, `GateHoldTable`, `bool` | `DisabledLodController` (constants), `DisabledLodGroup`, metrics |
| `LodGroupCensus` | `RendererRegistry`, `SuppressionLedger`, `GateHoldTable`, `LodMembership`, `LodGroupResolver`, `bool` | `DisabledLodController` (`DwellSeconds`), `DisabledLodGroup`, `ShadowLodState` |
| `DisabledLodGroup`, `ShadowLodState`, `ShadowGroupState` (passive records) | n/a | each other; `ShadowGroupState` → `PcGeometryGate.ShadowLodGroup` |
| `ShadowProxyController` | settings, `RendererRegistry`, `SuppressionLedger`, `DisabledLodController`, `PcGeometryGate` | `ShadowPolicy`, `ShadowLodState`, `ShadowGroupState`, metrics |
| `ShadowPolicy` (struct) | n/a | settings (`Capture`) |
| `GateHoldTracker` | `GateHoldTable`, `GateHoldTable.Writer`, `SuppressionLedger`, `RendererRegistry`, `HeldMask`, `DisabledLodController`, `PcGeometryGate` | `IPcGateHoldObserver` (implements) |
| `PcFollowLanes` | `PcGeometryGate`, `RendererRegistry`, `int` | `VisibilityDeltaCache` (method parameters) |
| `RendererSuppression` | settings, `PcGeometryGate`, `RendererRegistry`, `QueryBoxes`, `CandidateTable`, `HideQueue`, `SuppressionLedger`, `SuppressionLedger.Writer`, `HeldMask`, `AuditLanes`, `DisabledLodController`, `ShadowProxyController`, `GateHoldTracker` | `VisibilityDeltaCache`, `IAuditStudyObserver`, `HideKind`, metrics |
| `BehindHides` | settings, `RendererRegistry`, `QueryBoxes`, `SuppressionLedger`, `PcGeometryGate` | `VisibilityDeltaCache` (method parameters), `ShaderIds`, metrics |
| `TinyHoleStability` | `QueryBoxes`, settings | `VisibilityDeltaCache` (method parameters) |
| `HideScheduler` | settings, `RendererRegistry`, `QueryBoxes`, `CandidateTable`, `HideQueue`, `SuppressionLedger`, `AuditLanes`, `RendererSuppression`, `PacketGuards` | `VisibilityDeltaCache`, metrics |
| `ConfirmationPolicy` | `CandidateTable`, `HideScheduler`, `HeldMask`, `AuditLanes`, `BehindHides` | `VisibilityDeltaCache`, metrics |
| `ResultConsumer` | settings, `PcGeometryGate`, `RendererRegistry`, `QueryBoxes`, `CandidateTable`, `HideQueue`, `SuppressionLedger`, `AuditLanes`, `TinyHoleStability`, `DisabledLodController`, `GateHoldTracker`, `ShadowProxyController`, `PcFollowLanes`, `RendererSuppression`, `BehindHides`, `HideScheduler`, `ConfirmationPolicy`, `SlotLifecycle`, `Action` | its six parts, `VisibilityDeltaCache`, `RetainedSample`, `ConsumeContext`, metrics |
| `ConsumeStatistics` | none | none |
| `PacketDecoder` | `RendererRegistry`, `QueryBoxes`, `SuppressionLedger`, `PcFollowLanes`, `BehindHides`, `RendererSuppression`, `SlotLifecycle`, `BehindFollowLanes`, `ConsumeStatistics` | `VisibilityDeltaCache`, `RetainedSample`, metrics |
| `LaneClassifier` | `RendererRegistry`, `QueryBoxes`, `CandidateTable`, `HideQueue`, `SuppressionLedger`, `AuditLanes`, `PcFollowLanes`, `RendererSuppression`, `BehindHides`, `HideScheduler`, `ConfirmationPolicy`, `BehindFollowLanes`, `ConsumeStatistics` | `VisibilityDeltaCache` |
| `BehindFollowLanes` | `PcGeometryGate`, `RendererRegistry`, `QueryBoxes`, `SuppressionLedger`, `HideQueue`, `SlotLifecycle`, `RendererSuppression`, `PcFollowLanes`, `ShadowProxyController`, `BehindHides` | `VisibilityDeltaCache`, `ConsumeContext` |
| `SuppressionPump` | `RendererRegistry`, `HideScheduler`, `ConfirmationPolicy`, `BehindHides`, `SlotLifecycle`, `DisabledLodController`, `GateHoldTracker`, `BehindFollowLanes`, `ConsumeStatistics`, `Action` | `ConsumeContext`, metrics |
| `RestoreTriggers` | settings, `RendererRegistry`, `SuppressionLedger`, `RendererSuppression`, `ConfirmationPolicy`, `BehindFollowLanes`, `ConsumeStatistics` | `RetainedSample`, `ConsumeContext`, metrics |
| `ConsumeContext`, `RetainedSample` (data) | n/a | `RetainedSample` → `VisibilityDeltaCache` (`MarkGpuRepairs`) |
| `SlotLifecycle` | settings, `PcGeometryGate`, `RendererRegistry`, `QueryBoxes`, `CandidateTable`, `HideQueue`, `SuppressionLedger`, `HeldMask`, `AuditLanes`, `DisabledLodController`, `ShadowProxyController`, `GateHoldTracker`, `PcFollowLanes`, `RendererSuppression`, `BehindHides`, `HideScheduler`, `ConfirmationPolicy`, `PacketGuards`, `SlotLifecycle.EngineSeams` | `SlotEligibility`, `DynamicGeometryRefresh`, `HandoffReconciler`, `VisibilityDeltaCache`, `IAuditStudyObserver`, `CoverageLifecycle` (static `PlayerOwner`), metrics |
| `SlotEligibility` | settings, `RendererRegistry`, `SlotLifecycle.EngineSeams` | `CoverageClassifier`, `AuditReason`, metrics |
| `DynamicGeometryRefresh` | `SlotLifecycle` (owner), `RendererRegistry`, `QueryBoxes`, `CandidateTable`, `HideQueue`, `SuppressionLedger`, `AuditLanes` | `IAuditStudyObserver` (through the owner), metrics |
| `HandoffReconciler` | `SlotLifecycle` (owner), `RendererRegistry`, `QueryBoxes`, `CandidateTable`, `AuditLanes`, `PcFollowLanes`, `RendererSuppression` | none |
| `CoverageAudit` | settings, `RendererRegistry`, `QueryBoxes`, `CandidateTable`, `HideQueue`, `SuppressionLedger`, `AuditLanes`, `SlotLifecycle` | `IAuditStudyObserver`, `AuditLane`, `ColdRecoveryPhase`, metrics |
| `CoverageLifecycle` | three delegates (`Action<Component, bool>` ×2, `Action<Exception>`) | `PcGeometryGate` (static `RecordTopologyMutation`), host (`ReportMutations`) |
| `QueryPipeline` | settings, `QueryBoxes`, `HeldMask`, `BehindHides`, `PacketGuards`, `ActorMask`, `DecalPolicy`, `NearOccluderIgnore`, `NearZone`, `DetailPixelSpace`, `OpticView`, `ComputeShader`, `QueryPipeline.RootSeams` (13 delegates) | `QuerySlot`, `GpuTiming`, `ShaderIds`, `StableProjection`, `RuntimeMetrics` (seam result, `TakeNewest` parameter) |
| `QuerySlot` | none | none (plain data) |
| `OpticView` | settings, host, `QueryBoxes`, `HideScheduler`, `HeldMask`, `BehindHides`, `DecalPolicy`, `NearZone`, `NearOccluderIgnore`, `OpticView.RootSeams` | `QuerySlot`, `ShaderIds`, `StableProjection`, `ActorMask` (static `BindNoActorMask`) |
| `ActorMask`, `DecalPolicy` | settings, host, `Func<Shader>` / `Action` | `ShaderIds` |
| `NearZone`, `NearOccluderIgnore` | settings, host | `QuerySlot`, `ShaderIds`, `DecalPolicy` (static `ClampSetting`) |
| `DetailPixelSpace`, `StableProjection` | `Func<Camera>` / none | none |
| `EngineCore` | settings, `PcGeometryGate`, `bool`, `Action`, `SlotLifecycle.EngineSeams` | builds every L0–L3 CPU component above |
| `StartupPreparation` | map-only constructor: none. Full: host, settings, `RaidState`, `BundleAssets`, `StartupTimeline`, `PcGeometryGate` | `VisibilityEngine` (field, `new`, parameters, return type), `CoverageLifecycle`, `PreparationWalker`, `PreparationTimings`, `RendererRegistry.Candidate`, `PcGeometryGate` statics |
| `PreparationWalker`, `PreparationTimings` | none | `RendererRegistry.Candidate`, `CoverageClassifier.Owners` / `StartupTimeline` (static formatting) |
| `TopologyRefresh` (static) | n/a | `PcGeometryGate`, `VisibilityEngine` (parameter) |
| `PreparedHandoff` | host, settings, `PcGeometryGate`, `QueryPipeline`, `RendererRegistry`, `QueryBoxes`, `SlotLifecycle`, `ShadowProxyController`, `DisabledLodController`, `CoverageAudit`, `AuditLanes`, `ConfirmationPolicy`, `PreparedHandoff.RootSeams` | `StartupPreparation`, `VisibilityEngine` (method parameters), `CoverageLifecycle`, `VisibilityDeltaCache` |
| `RetainedConsumeEntry` | host, `QueryPipeline`, `OpticView`, `ResultConsumer`, `PacketGuards`, `RendererRegistry`, `QueryBoxes`, `SuppressionLedger`, `ConfirmationPolicy`, `EngineStatistics`, `RetainedConsumeEntry.RootSeams` | `ChurnTrace`, `QuerySlot`, `RetainedSample`, `ConsumeContext`, metrics |
| `VisibilityEngine` | host, settings, `Func<Shader>`, `Camera`, `ComputeShader`, `PcGeometryGate` | `EngineCore` and every component through it, `QueryPipeline`, `OpticView`, `PreparedHandoff`, `RetainedConsumeEntry`, the four dispatch bindings and `ActorMask`, `EngineStatistics`, `AuditStudy`, `CullingCensus`, `CoverageLifecycle`, `StartupPreparation`, `VisibilityDeltaCache`, `RuntimeMetrics` |
| `GpuTiming` | `string`, `RenderTexture` | none |
| `JitterConfirmation` (static), `IEngineHost` | n/a | settings, `TestMode` |
| `CullingCensus` | settings, host, `PcGeometryGate`, `Camera`, `RendererRegistry`, `QueryBoxes`, `PacketGuards`, `CandidateTable`, `HideQueue`, `SuppressionLedger`, `BehindHides`, `DisabledLodController`, `ShadowProxyController`, `GateHoldTracker`, `SlotLifecycle`, `VisibilityDeltaCache`, `int`, `bool`, `Func<bool>` | `QuerySlot`, `CoverageClassifier`, `DiagnosticFormat` |
| `AuditStudy` | `RuntimeMetrics`, `int`, `RendererRegistry`, `QueryBoxes`, `CandidateTable`, `HideQueue`, `SuppressionLedger`, `AuditLanes`, `SlotLifecycle`, `ShadowProxyController` | `IAuditStudyObserver` (implements), `AuditLane`, `AuditReason` |
| `ChurnTrace` | `string`, `int`, `int` | `QuerySlot`, `RendererRegistry`, `PacketGuards`, `QueryBoxes`, `DiagnosticFormat` |
| `EngineStatistics` | none | `RendererRegistry`, `SuppressionLedger`, `GateHoldTracker`, `RendererSuppression`, `ShadowProxyController`, `ResultConsumer`, `QueryPipeline` (parameters of `OverlayInput`), `OverlayHistory.Input` |

#### Accepted edges (amended at M4)

Every edge below exists in `src/` and is not in the bullets of §2.3. Edges 1–13 are the L1–L3 deviations (those recorded in the Phase 2 and Phase 3 notes and the M4 audits, plus the ones this comparison found); 14–18 are the sub-part and layer-boundary edges the WP4.2 splits created or left; 19–25 are the L4/L5 and cross-cutting edges.

1. `GateHoldTracker` → `GateHoldTable` (read side), `SuppressionLedger`, `PcGeometryGate` (catch-up replay).
2. `ShadowProxyController` → `SuppressionLedger`.
3. `RendererSuppression` → `QueryBoxes`, `HideQueue`, `PluginSettings`, `GateHoldTracker` (releases a claimed member's hold), gate `Retained`, `IAuditStudyObserver`.
4. `HideScheduler` → `RendererRegistry`, `SuppressionLedger`, `AuditLanes`, `PluginSettings`, `PacketGuards` (generation stamp), `VisibilityDeltaCache`.
5. `ConfirmationPolicy` → `BehindHides`, `VisibilityDeltaCache`.
6. `CoverageAudit` → `RendererRegistry`, `QueryBoxes`, `CandidateTable`, `HideQueue`, `SuppressionLedger`, `PluginSettings`, `IAuditStudyObserver`.
7. `BehindHides` → `VisibilityDeltaCache` (method parameters) and `ShaderIds`. §2.3 also allows `RendererSuppression` and `PcFollowLanes`, which it does not use (the loop lives in `BehindFollowLanes`).
8. `TinyHoleStability` → `QueryBoxes`, `VisibilityDeltaCache`. `PacketGuards` → `RendererRegistry`, `QueryBoxes` (L1 → L1). `HeldMask`, `BehindHides`, `ActorMask`, `DecalPolicy`, `NearZone`, `NearOccluderIgnore` → `ShaderIds`. `NearZone`, `NearOccluderIgnore` → `QuerySlot` and `DecalPolicy.ClampSetting`.
9. `OpticView` reads, beyond `ShaderIds` and `QuerySlot`: `QueryBoxes`, `HideScheduler`, `HeldMask`, `BehindHides`, `DecalPolicy`, `NearZone`, `NearOccluderIgnore`, the static `ActorMask.BindNoActorMask` and `StableProjection`; its root state arrives through `OpticView.RootSeams` (Phase 3 notes).
10. `QueryPipeline` → `GpuTiming`, `ShaderIds`, `StableProjection`, `RuntimeMetrics` (L3 → diagnostics type), and the root through the 13-delegate `RootSeams` (no type edge).
11. `ResultConsumer` → the L1 tables it takes by constructor (`RendererRegistry`, `QueryBoxes`, `CandidateTable`, `HideQueue`, `SuppressionLedger`, `AuditLanes`), `TinyHoleStability`, the gate, `RetainedSample` and `ConsumeContext`.
12. `SlotLifecycle` → `IAuditStudyObserver` and the root through `SlotLifecycle.EngineSeams`.
13. `CoverageLifecycle` → `PcGeometryGate.RecordTopologyMutation` (static) and `IEngineHost`.
14. Sub-part → owner back-references in the lifecycle split: `DynamicGeometryRefresh` and `HandoffReconciler` → `SlotLifecycle` (they call back into the owner for every mutation), `SlotEligibility` → `SlotLifecycle.EngineSeams`. `HandoffReconciler` → `RendererSuppression`, `PcFollowLanes`.
15. Sub-part edges in the LOD split: `LodGroupSwitch` and `LodGroupCensus` → `DisabledLodController` (constants `GroupsPerFrame`, `AuditGroupsPerFrame`, `MembershipChecksPerFrame`, `MembershipRevalidateSeconds`, `DwellSeconds`); `LodGroupResolver` → `LodGroupSwitch`; `LodGroupCensus` → `LodGroupResolver`; `LodGroupSwitch`, `LodGroupResolver`, `LodGroupCensus` → `LodMembership`. The controller → its four parts. Apart from the constants back-reference the order is membership, switch, resolver, census, with no cycle.
16. Sub-part edges in the consumer split: `ResultConsumer` → its six parts; `LaneClassifier`, `PacketDecoder`, `RestoreTriggers` → `BehindFollowLanes`; `PacketDecoder`, `BehindFollowLanes`, `SuppressionPump` → `SlotLifecycle`; all of them → `ConsumeStatistics`; `SuppressionPump` → `DisabledLodController`, `GateHoldTracker`; `BehindFollowLanes` → `ShadowProxyController` and the gate. No part references `ResultConsumer` (it appears only in XML doc crefs).
17. Perfect Culling sub-parts: `PcDesiredSeed`, `PcSnapshotCapture`, `PcHandoff`, `PcRestore` → `PcGeometryGate`; `PcHandoff` → `PcSnapshotCapture`; `RetainedReadiness`, `UncertainFollowers`, `RetainedRefreshCursor` → `PcRetainedDetails` and the gate; `UncertainFollowers` ↔ `RetainedRefreshCursor`. `PcTopologyCollector` holds only the collections it fills.
18. `GateHoldTracker` implements `IPcGateHoldObserver` (engine → PC interface); `PcGeometryGate.MapComponent` → `StartupPreparation.LocationScene` (a static call from the PC layer to an L4 type, pre-existing).
19. `StartupPreparation` → `VisibilityEngine`: the field `_staged`, `new VisibilityEngine(...)` in the staged build, the parameters of `ConsumeSteps` and `Consume`, and the return type of `AdvanceHandoff`. Decision 9 of the Phase 4 contract allowed only parameters; the field, the construction and the return type are accepted here. `TopologyRefresh.Steps(PcGeometryGate, VisibilityEngine)` takes the engine as a parameter. `StartupPreparation` also holds `CoverageLifecycle` and takes `RaidState`, `BundleAssets` and `StartupTimeline` (plugin layer) by constructor.
20. `PreparedHandoff` → `StartupPreparation` and `VisibilityEngine` (the parameters of `PrepareRuntime` and `AbsorbPreparedMutationsSteps`, which only forward the engine to `StartupPreparation.ConsumeSteps`), `CoverageLifecycle`, and the twelve component parameters of its constructor.
21. `RetainedConsumeEntry` → `QueryPipeline`, `OpticView`, `ResultConsumer`, `PacketGuards`, L1 tables, `ConfirmationPolicy`, and the L5 types `ChurnTrace` and `EngineStatistics` (an L4 → L5 edge, as the root had before).
22. `VisibilityEngine` → `PreparedHandoff`, `RetainedConsumeEntry`, `EngineStatistics`, `AuditStudy`, `CullingCensus`, `CoverageLifecycle`, `StartupPreparation`, `RuntimeMetrics` and, through `EngineCore` forwarders, every component, in addition to the §2.3 line.
23. L5 diagnostics → L1–L4: `CullingCensus`, `AuditStudy`, `ChurnTrace` and `EngineStatistics` read the components named in the table (§2.2 allows "read-only consumers of L1–L4 query APIs"; §2.3 did not list them). None takes `VisibilityEngine` or `EngineCore`.
24. Inversion edge: `IAuditStudyObserver` (declared in `Engine/Coverage/`) is bound by `SlotLifecycle`, `CoverageAudit` and `RendererSuppression` and implemented by `AuditStudy` (L5); the L1–L3 side references only the interface.
25. Static diagnostics: `HideQueue`, `AuditLanes`, `VisibilityDeltaCache`, `HideScheduler`, `ConfirmationPolicy`, `BehindHides`, `ShadowProxyController`, `LodGroupSwitch`, `SlotLifecycle`, `SlotEligibility`, `DynamicGeometryRefresh`, `CoverageAudit`, `ResultConsumer` and its parts reach the active capture through `RuntimeMeasurement.Active` and `RuntimeMetrics.Counter`, which live in the plugin-layer `Diagnostics/` folder, outside the layer map. `ShadowPolicy`, `ColdRecoveryPolicy`, `CoverageClassifier.Coverage` and `JitterConfirmation` take `PluginSettings` (L0/L1 → settings, which §2.4 allows).

**Flagged at M4 (reported, not changed)**

- **L1–L3 → L4/L5.** None found. A grep for `VisibilityEngine`, `EngineCore`, `HiZController`, `StartupPreparation`, `PreparedHandoff`, `RetainedConsumeEntry`, `CullingCensus`, `AuditStudy`, `ChurnTrace`, `EngineStatistics` and `TopologyRefresh` over `PcIntegration/`, `Classification/`, `Coverage/`, `Query/`, `Suppression/`, `Registry/`, `Policies/`, `Slots/`, `Changes/` and the lifecycle files `SlotLifecycle`, `SlotEligibility`, `DynamicGeometryRefresh`, `HandoffReconciler`, `CoverageLifecycle` found nothing.
- **Constructors taking `EngineCore`, `VisibilityEngine` or `HiZController`.** None among the engine components. Outside `Engine/`, the plugin-layer classes `Benchmark`, `OverlayController`, `ControlsMenu` and `RuntimeMetrics` take a `HiZController`, and `RuntimeMetrics`, `AuditCapture`, `AuditPolicySnapshot`, `Benchmark.Sample` and `OverlayController` hold or take a `VisibilityEngine`. They are consumers, not engine components, and were like that before the refactor.
- **L4 → L4 beyond decision 9.** `StartupPreparation` constructs and stores a `VisibilityEngine` (edge 19), and `PreparedHandoff` references `StartupPreparation` (edge 20). Both are accepted above and flagged here because the root and the preparation reference each other.
- **PC layer → engine.** `PcGeometryGate.MapComponent` calls `StartupPreparation.LocationScene` (edge 18).
- **Sub-part back-references.** Edges 14, 15 and 17 are the type-level cycles (`SlotLifecycle` ↔ its parts, `DisabledLodController` ↔ `LodGroupSwitch`/`LodGroupCensus` through constants, `PcGeometryGate` and `PcRetainedDetails` ↔ their parts); none introduces a call cycle between components.

### 2.4 Settings and host contract

- Live reads: `_settings.X.Value` at exactly today's read sites, with no `?.`/`??` fallbacks. Production always binds, and fixtures bind a real `ConfigFile` (WP0.2).
- Captured snapshots (rule 8). Every capture site, gate and fallback is kept exactly:

| Snapshot | Owner | Contents (today's fields) | Capture sites (unchanged) | Before first capture |
|---|---|---|---|---|
| `CoverageCapture` | `QueryBoxes` | every setting read in `InitializeCoverageSteps` lines 200-218: `_boxScale`, `_boxPadding`, `_staticBoxPadding`, `_orientedBounds`, `_depthBiasMaxMetres`, `_detailMode` (gated on `preparing \|\| mode == D`, zeroed when the display size is non-positive), `_detailDistance`, `_detailDiameter`, `_detailVisibleArea`, `_heldGlimpseArea`, `_detailOutputSize`, `_smallDistanceEnabled`, `_smallDiameter`, `_smallDistance` | top of `InitializeCoverageSteps` (`CoverageRegistry.cs:200-218`). `Capture(PluginSettings s, TestMode mode, bool preparing, <type of DetailDisplaySize()> detailOutputSize)`; the caller evaluates `DetailDisplaySize()` at the same position as today. | `QueryBoxes` keeps `private bool _captured` (former `_boxSettingsCaptured`), and `MakeBox` reads scale/padding/static padding live exactly as `CoverageRegistry.cs:448-453` does. Consumers of the detail/small-object fields (`DispatchBindings`) read `QueryBoxes.Coverage`, which returns the struct by value. |
| `ShadowPolicy` | `ShadowProxyController` | `_preservedShadowMinDiameter` | `CaptureShadowPolicy(TestMode mode, bool preparing)` called at today's two sites (`VisibilityEngine.cs:320` in `PrepareRuntime`, `:680` in the handoff refresh) | `0f`, as today |
| `ColdRecoveryPolicy` | `AuditLanes` | the settings read in `InitializeAuditLanes` (`ColdRecovery.cs:37-50`) | the Audit phase (`VisibilityEngine.cs:346`) and the lazy `!_auditLanesReady` paths (`ColdRecovery.cs:139-140`, `CoverageRegistry.cs:741-742`); `_auditLanesReady` is kept | lazy capture, as today |
| `_disableLods` (bool, not a struct) | `DisabledLodController` | `DisableHiddenLodGroups` | read in the `VisibilityEngine` constructor at today's position (`VisibilityEngine.cs:268`) and passed as a `bool disableLods` constructor argument; `private readonly` | n/a |

`_nativeGlassActive` (`CoverageRegistry.cs:219`, `VisibilityEngine.cs:679`) is not a setting. It stays a plain field of its current owner, assigned at the same positions. `FlipDepthY` and `GpuTimers` are not snapshots; see the `QueryPipeline` row in §2.2.
- `HiZController` owns the `SettingChanged` subscriptions now in `Plugin.Awake` (`_coveragePolicyChanged`).

### 2.5 Transition contracts (verbatim order; these become single methods)

`RendererSuppression.Hide(slot, kind)` keeps today's `Hide` order:
1. Guard: owned, null renderer, `!enabled`, `forceRenderingOff`, or inactive.
2. Baselines (`oldForce=false`, `oldShadow`).
3. Flavour: preserved-shadow `ShadowsOnly`; else PC `CanDisable` → `enabled=false`; else `forceRenderingOff`.
4. `StateWrites++`.
5. Ledger owned and kind.
6. `HeldMask.Sync`.
7. `deltaCache.SetOwned(true)`.
8. `Suppressed[kind]++`, `HideTransitions++`.
9. `DisabledLodController.OwnerChanged(slot, true)`.
10. Audit-study change event.
11. Metrics `HideApplied` plus queue age.
12. `ShadowProxyController.OwnershipChanged(slot, true)`.
13. `AuditLanes.Sync`.

The behind flavour is set before step 6, matching today's `ApplyBehindHides` (behind flag set before `Hide`), so held-glimpse never covers an unproven hide.

`RendererSuppression.Restore(slot)` keeps today's `Restore` order:
1. Return if not owned.
2. If behind: drop from the behind-hidden set (former `EndBehindHide`).
3. `DisabledLodController.OwnerChanged(slot, false)`. **The group is re-enabled before any renderer write.**
4. `RestoreStartupFlags`.
5. Shadow relinquish-or-restore.
6. `enabled`/`forceRenderingOff` relinquish-or-restore.
7. Clear `disabledHide` and owned.
8. `HeldMask.Sync`.
9. Audit-study change event.
10. `ShadowProxyController.OwnershipChanged(slot, false)`.
11. If raw state is 3: `CandidateTable` admitted=false.
12. `deltaCache.SetOwned(false)`.
13. `Suppressed--`, `RestoreTransitions++`.
14. Swap-remove.
15. `AuditLanes.Sync`.

`RestoreAll` keeps today's order (`VisibilityEngine.cs:989-1015`):
1. LOD release-all.
2. Unfreeze.
3. Flags.
4. Requeue clear.
5. Clear pending.
6. Pop-restore loop with behind requeue/hand-back.
7. Sibling proxies.
8. Requeue restored LOD groups.

It moves to `EngineCore.RestoreAll` because it spans components.

`SlotLifecycle.Invalidate(slot)` keeps today's `InvalidateEntry` order (`CoverageRegistry.cs:508-531`). It is the only place that purges a slot from deferred structures:
1. `AuditLanes` cold-recovery wake (former `WakeColdRecovery`).
2. Remember `wasOwned`; `RendererSuppression.Restore(slot)`; if `wasOwned`, `CoverageRestorations++`.
3. Behind-queue dequeue (former `BehindDequeue`).
4. Cancel the pending hide (former `CancelHide`).
5. Remove desired (former `RemoveDesired`).
6. Remove waiting (former `RemoveWaiting`).
7. Remove retry (former `RemoveRetry`).
8. Audit-study change event (kind 0).
9. `lastState = 255`, `coldAuditRemaining = 0`, `admitted = false`, `occludedSamples = 0`, in that order, each on its owning table.
10. `RendererRegistry` `version++`.
11. `PacketGuards.Invalidate(slot)` (former `InvalidateCoveragePackets`).
12. `deltaCache.Invalidate(slot)`.
13. `CoverageInvalidations++`, then `SlotLifecycle.CopyFrustumCounts()`.

Each "former" method keeps its body and lives on the owner of the state it changes (§2.2).

`GateHoldTracker`: `DetailDrawable` releases the LOD group **before** clearing the hold. `AllDetailsDrawable` releases all LOD groups first. This is today's `PcDetailDrawable`/`PcDetailsDrawable` order.

Dispose order: `VisibilityEngine.Dispose` keeps `VisibilityEngine.cs:2178-2242` exactly:
1. Audit study end.
2. LOD release.
3. `RestoreAll` if committed or not preparing.
4. Unbind the gate observer.
5. `CoverageLifecycle.Dispose`.
6. Camera callbacks.
7. Command buffers.
8. Readback fence.
9. Optic release.
10. Buffers, slots, timing, held mask, previous visibility, actor mask, levels.

Each step moves into the owning component's `Dispose`, and the root calls them in that order.

### 2.6 Deferred slot references (rule 3a; preserved verbatim)

| Structure | Owner (current code) | Mechanism | Guard (current code) |
|---|---|---|---|
| Pending hide queue | `HideQueue` (storage, stamp) / `HideScheduler` (queue operations) | Purge (`HideScheduler.CancelHide`, `SlotLifecycle.Invalidate` step 4) + Stamp | `HideScheduler.QueueHide` stamps `PacketGuards.Generation` and `RendererRegistry.Version(slot)` through `HideQueue.EnqueuePending`; `HideScheduler.TryDequeue` compares both plus desired/admitted/not-owned/`QueryBoxes.Valid == 1` and charges the visit; `SuppressionPump.PumpSuppressionOnly` then calls `SlotLifecycle.ValidatePendingGeometry` (forwarded to `DynamicGeometryRefresh.ValidatePendingGeometry`) and `HideScheduler.ApplyHide` |
| External-disable retry | `HideQueue` (set) / `HideScheduler` (pass) | Purge (`HideScheduler.RemoveRetry`, `Invalidate` step 7; `HideQueue.ResetSlot` on reuse) + Revalidate | `HideScheduler.RunRetryPass`: `desired && admitted`, `NextStatusCheck`, renderer `enabled`/`!forceRenderingOff`/`activeInHierarchy`; then `QueueHide` re-checks `pending/owned/retry/desired/admitted` (and skips delta-cache raw state 3) |
| Confirmation FIFO | `CandidateTable` (FIFO, deadline) / `ConfirmationPolicy` (`AddWaiting`, `RemoveWaiting`, `Drain`) | Purge (`ConfirmationPolicy.RemoveWaiting`, `Invalidate` step 6; `CandidateTable.ResetSlot` on reuse) | deadline fixed in `CandidateTable.EnqueueWaiting` as `ConfirmationClock` + `max(1, EffectiveConfirmationQueries)` vs the clock at the head in `ConfirmationPolicy.Drain`. Head order assumes `EffectiveConfirmationQueries` is constant while queued, which is not enforced (kata `t1we`, out of scope per §7) |
| Behind bucket queues | `BehindHides` | Purge (`BehindHides.Dequeue`, `Invalidate` step 3; `ResetSlot` on reuse) + Stamp | `Enqueue` stores `Registry.Version(slot)` and the packet generation; `BehindHides.TryDequeue` runs the private `StillValid` (candidate, version, generation, delta-cache raw state 3 and `IsBehindFar`); a generation mismatch drops the item and invalidates the delta-cache lane so it reports again; `SuppressionPump.ApplyBehindHides` runs `BehindFollowLanes.DrainBehindQueue`, which then calls `SlotLifecycle.ValidatePendingGeometry` |
| Behind-hidden set | `SuppressionLedger` (`_behindHidden`, only through `Writer`) | Purge (every end of a behind hide removes the slot) | `RendererSuppression.Restore` → private `EndBehindHide`, `ConvertBehindToProven`, `RevealNextBehind`; `Writer.RemoveBehindHidden` is a `DenseSlotSet.Remove`, which is a no-op for a non-member; `RendererSuppression.Restore` is the only `SetOwned(slot, false)` call |
| `_expiredRequeue` | `ConfirmationPolicy` | Revalidate (not purged; cleared by `ResetRequeue` and `ResetClassification`) | `RequeueDesired(registered)` skips `index >= registered`; `HideScheduler.QueueHide` guards |
| PC-follow overflow | `PcFollowLanes` (`_overflow`, `_queued`) | Revalidate (not purged; `ResetSlot` clears the flags on reuse) | `TryTakeOverflow`: `index >= Registry.Count` dropped, `_follow[index]`, raw state 2/3, then the `BehindFollowLanes.BeginConsume` overflow loop drops a slot whose `QueryBoxes.Valid != 1` |
| Disabled-LOD dwell queue | `LodGroupSwitch` (`_queue`, `_queueHead`) behind the `DisabledLodController` facade | Group-keyed; retirement invalidates the group (`DisabledLodController.Detach(slot)` → `LodGroupSwitch.Invalidate`, called by `SlotLifecycle.DetachDisabledLod` on retire, rebind and reuse) + Revalidate membership at apply | `LodGroupSwitch.Apply` (reached through `DisabledLodController.Apply`): `hiddenSince < 0` dropped, dwell (`DisabledLodController.DwellSeconds`), `ineligible`/`disabled`/hidden counts/`group == null`/`enabled`/`activeInHierarchy`, `LodMembership.IsPcLodGroup`, `MembersHidden`, `ValidateMembers` every `DisabledLodController.MembershipRevalidateSeconds`; the once-per-frame private `LodGroupSwitch.Audit` |
| Handoff dirty journal | `HandoffReconciler` (`_handoffDirty`, per-slot `Handoff.dirty`/`seeded`), reached through `SlotLifecycle` forwarders | Revalidate (not purged) | `SlotLifecycle.AddPreparedCandidate` calls `HandoffReconciler.Reset` on reuse (fresh flag); `HandoffReconciler.ReconcileNext` skips an entry whose flag is clear (`SlotLifecycle.ReconcileNextDirty` forwards); `ReconcileSeedEntry` returns when `RendererRegistry.IsRetired` |
| Cold-recovery schedule | `AuditLanes` | Purge (`AuditLanes.Wake`, `Invalidate` step 1; `SetColdRemaining(…, 0)`; `AuditLanes.ResetSlot` on reuse) + Revalidate | private `AuditLanes.QualifiesForCold`, evaluated by every `Sync` |
| GPU packets (incl. the retained packet `_retained`) | `PacketGuards` (per-ring-slot `invalidatedEntries`, `entryVersions`, `versionSnapshotValid`, `Generation`) with `QueryPipeline` (ring, readback, `TakeNewest`); the root holds the retained packet `_retained` and passes it by `ref` to `RetainedConsumeEntry`; `ResultConsumer` receives `RetainedSample` copies that share the `invalidatedEntries` set | Stamp (`generation`, `token`) + Purge (`PacketGuards.Invalidate` marks `invalidatedEntries` on every recorded ring slot, called from `SlotLifecycle.Invalidate` step 11 and from `AddPreparedCandidate`; `PacketGuards.Snapshot` clears them at submit). `entryVersions` is filled only when a trace is active | `QueryPipeline.TakeNewest` and the readback completion drop a packet whose `generation` differs from `PacketGuards.Generation` (the root's `DiscardPacketGeneration` calls `Advance()`); `RetainedConsumeEntry` calls `PacketGuards.Validate`, which calls `GuardLane` (reason 22) |
| Owner queue | `RendererRegistry` (`_ownerQueue`, `_queuedOwners`, `_activationDeadline`, `_retiredOwners`) drained by `SlotLifecycle.DrainOwnerQueue` | Component-keyed; slots resolved at inspection | `SlotLifecycle.InspectOwner` (retired owner and non-scene owner skipped, bound slots retired, subtree rediscovered) |
| Owner index lists (`_ownerSlots`) | `RendererRegistry` | Purge (`Unregister` calls `UnbindOwners`; `Rebind` unbinds first) | rebound by `BindOwners` in `Index` on reuse and in `Rebind` |
| Free dynamic slots (`_freeDynamicSlots`) | `RendererRegistry` | Purge (`Unregister` pushes once; `SlotLifecycle.Retire` returns first when `IsRetired`) + Stamp (`Place` writes the old record's `version + 1` on reuse; `Reserve` pops the last freed slot) | `RendererRegistry.Reserve`/`Place`; `AddPreparedCandidate` resets every component's per-slot state on a reused slot |
| Dirty bounds (`_dirty`) | `QueryBoxes` | Revalidate (`Flush` reads the current `_boxes[slot]`) | `_boundsDirty` flag carried on reuse (`Set` does not touch it); `AddPreparedCandidate` writes the box (`_boxes.Set`) before `MarkBoundsDirty` → `QueryBoxes.MarkDirty` |
| Coverage audit lists (`_audited`, `_fast`, cold schedule) | `AuditLanes` | Purge (`SlotLifecycle.RemoveCoverageAudit` on retire → `RemoveAudited` + `Sync`; `AuditLanes.ResetSlot` on reuse) | `DenseSlotSet` swap-remove over a position array; `Sync` drops a retired slot from both lanes |
| Sibling shadow sets | `ShadowProxyController` | Renderer-keyed (`_siblingProxies`, `_rendererGroups`); group map keyed by parent `Transform` (`_siblingGroups`, `_siblingRootGroup`) | null checks in `LodMembership.IndexShadowState`/`ShadowState`/`ValidateMembers`, `LodGroupResolver.Resolve` and in `ShadowProxyController.RestoreSiblings`/`FinalizeSteps`; none in `PrepareSiblingGroups` (kata `t9nt`) |
| Shadow group membership (`_slotGroups`, `_slotPreserved`, `ShadowGroupState.linked`/`visible`/`preservedSizes`) | `ShadowProxyController` | Purge (`Detach` through `SlotLifecycle.DetachShadowGroups` on retire; `ResetSlot` drops the link on reuse without touching the counters) + re-link (`Attach`) | `Detach` runs before the slot's ownership or size changes; the renderer stays in `_rendererGroups`, so a replacement re-attaches as one visible link |
| HeldMask dirty range (`_dirtyMin`/`_dirtyMax`, words of 16 slots) | `HeldMask` | Revalidate (`Flush` uploads the current `_bits`) | `Sync(slot)` recomputes from the ledger, `CandidateTable` and `GateHoldTable` at every transition and on reuse (`AddPreparedCandidate`) |

WP0.5 audit (2026-11-02, against `aac2d6a`): every row confirmed or corrected above. The suspected `ColdRecoverySchedule.Node.index` gap is not reachable: `SyncAuditLane` returns until `_auditLanesReady`, which `InitializeAuditLanes` (`VisibilityEngine.cs:346`) sets only after `InitializeCoverageSteps` (`:315`) finishes the swap, and the lazy paths run only from `PreCull`, bound later. Suspected gaps outside slot identity are filed as kata `t9nt`, `t1we` and `2097` (`_scanSeen` keeps renderers rejected by the `Mode != D` early return).

Phase 2 re-verification (2026-11-03, against `src/` after WP2.7, rule 3a): every row above names the component that now holds the structure and the member that guards it. `SlotLifecycle.Invalidate` runs the 13 steps of §2.5 in order, the same statement order as `InvalidateEntry` at `aac2d6a`; the one seam is step 11, which reaches `VisibilityEngine.InvalidateCoveragePackets` through `SlotLifecycle.EngineSeams` until `PacketGuards` exists (WP3.1). Cursors are not deferred references: `RendererRegistry.Slots()` (throws on stage, place or swap), `DisabledLodController.NextCatchupSlot`, `CoverageAudit` `_auditCursor`/`_refreshCursor` and `HideScheduler` `_retryCursor` are positions into live data that every visit re-reads. The rows for shadow group membership and the held-mask dirty range were added in this pass; the other rows existed at WP0.5.

M4 re-verification (2026-11-03, against `src/` after WP4.2, rule 3a): every row above names the class that holds the structure and the member that guards it. Since the Phase 2 pass the owners moved as follows. The packet generation and the packet guards live in `PacketGuards`, so `HideScheduler.SetGeneration` and the `SlotLifecycle.EngineSeams` packet-invalidation seam no longer exist: step 11 of `SlotLifecycle.Invalidate` calls `PacketGuards.Invalidate` directly. The handoff dirty journal moved to `HandoffReconciler`, the pending-geometry revalidation to `DynamicGeometryRefresh`, the dwell queue to `LodGroupSwitch`, and the consume loops that validate dequeued slots to `SuppressionPump` and `BehindFollowLanes`. `SlotLifecycle.Invalidate` still runs the 13 steps of §2.5 in order.

## 3. Migration plan

Every work package (WP) ends with:
- a zero-warning Release build;
- the unit harness;
- the full `safe` fixture group;
- `RefactorEquivalenceFixture` against the baseline DLL.

Phase 2/3 WPs also pass the perf gate (§4.3). Every WP updates, in the same change:
- the fixture kit accessors;
- every fixture, measurement or perf snippet string that names a moved member (grep the old name across `tests/`);
- `tests/unit/UnitTests.csproj` links.

No WP changes an algorithm, constant, budget, log string, CSV/census column or reason number. WPs run strictly in the listed order unless noted. File ownership inside a WP may be split across workers. GPU fixture runs are serial.

### Phase 0: safety net (one production change: the WP0.4 write-trace seam)

**WP0.1 Baseline artifact.** `git archive aac2d6a | tar -x -C artifacts/baseline/src`, then `dotnet build artifacts/baseline/src/FuckThisCulling.slnx -c Release`, then copy the DLL to `artifacts/baseline/aac2d6a/FuckThisCulling.dll`. Write `artifacts/baseline/aac2d6a/receipt.txt` with exactly two lines: `commit=aac2d6a` and `sha256=<64 lowercase hex>` (`(Get-FileHash -Algorithm SHA256 …).Hash.ToLowerInvariant()`). This is the frozen reference for all equivalence and perf comparisons.

**WP0.2 Fixture kit.**
- Add `tests/fixtures/kit/FixtureKit.cs`: a block of local functions and constants, with every identifier prefixed `Kit` to avoid collisions with fixtures' own helpers.
- Add the placeholder `@@FIXTURE_KIT@@` to `scripts/Invoke-Bridge.ps1`. It is replaced by the kit file's text **before** the other substitutions, so the kit may use `@@BIN@@` etc. Unresolved placeholders still throw.
- Kit API:
  - `KitGet(object, string dottedPath)`, `KitSet(object, string dottedPath, object)`, `KitCall(object, string, params object[])`, `KitEmpty(Type)`, `KitStatic(Type, string)`.
  - `KitSettings(Assembly, params (string name, object value)[] overrides)`: binds real settings into `new ConfigFile(@@OUT@@/kit-<guid>.cfg, false)`. It first calls `BepInEx.Paths.SetExecutablePath`, as `tests/measurement/LoadMeasurementPlugin.cs:10` does.
  - `KitHost(Assembly, Func<bool> engineLive, TestMode mode)`: before WP1.1, an uninitialized `Plugin` with `<Mode>k__BackingField` set; after WP1.1, a fake `IEngineHost` built with `System.Reflection.DispatchProxy`. If `DispatchProxy` is unavailable in the Editor runtime, use a small fixture-only host class compiled into the kit: snippets cannot declare types, so the fallback is `TestHost` in `src/FuckThisCulling/Engine/IEngineHost.cs` marked `// fixture host`. **Unverified, confirm first.**
  - `KitEngine(Assembly, int capacity, object settings, object host, object gate)`: today it reproduces the field-initialization block of `DisabledLodCpuFixture.cs` `Engine(...)` (the broadest one). Later WPs switch it to `EngineCore`.
  - Semantic accessors: `KitRegister(engine, Renderer)`, `KitConsume(engine, uint[] data, bool debug)`, `KitOwned(engine, int slot)`, `KitOwnedCount(engine)`, `KitDesired`, `KitAdmitted`, `KitWaiting`, `KitPending`, `KitPendingCount`, `KitOccludedSamples`, `KitSuppressed(engine)` (`int[]`), `KitInFrustum`, `KitAlreadyDisabled`, `KitEligible`, `KitStat(engine, string counterName)`, `KitRenderer(engine, slot)`, `KitVersion`, `KitRetired`, `KitKind`, `KitHide(engine, slot)`, `KitRestore(engine, slot)`, `KitRestoreAll(engine)`, `KitDispose(engine)`, `KitRetire(engine, slot)` (today `RetireEntry`), `KitAddCandidate(engine, MeshRenderer)` (today `AddCandidate(renderer, filter, sharedMaterials)`; returns the slot from the renderer index), `KitGateObserver(engine)` (today the engine's `PcDetailHidden`/`PcDetailDrawable`/`PcDetailsDrawable`; after WP1.3 the `IPcGateHoldObserver`), `KitGateHeld(engine, slot)` (today `Entry.lodGateHidden`), `KitPacket(engine, uint[] data, uint token)` and `KitConsumePacket(engine, object packet)` (the `Packet(...)` shape from `GpuChangeChainCpuFixture.cs` and `MotionPacketCpuFixture.cs`). Count accessors (`KitSuppressed` etc.) return fresh arrays built from the owner accessors once rule 2 applies.
- Migrate every fixture, perf snippet and measurement snippet that builds a `VisibilityEngine` or reads these concepts to the kit (the 60 files from A5). Their assertions stay identical. Delete each fixture's now-unused local helpers.

**WP0.3 Differential equivalence fixture.** Add `tests/fixtures/RefactorEquivalenceFixture.cs`: `safe` group, marker `REFACTOR_EQUIVALENCE_PASS`, registered in `Run-Fixtures.ps1`.
- Baseline identity:
  - Read `@@REPO@@/artifacts/baseline/aac2d6a/receipt.txt`. If it is missing, fail with `baseline receipt missing`.
  - Hash the `@@BASELINE_DLL@@` bytes with SHA-256. If the hash differs from the receipt, fail with `baseline DLL does not match frozen receipt`. This catches an omitted `-Baseline`, because `Invoke-Bridge.ps1:31` then defaults it to the current DLL.
- Loading:
  - Load each DLL with `Assembly.Load(byte[])`, the same way the other fixtures do.
  - Resolve every type for a world from that world's assembly object.
  - After construction, require `engine.GetType().Assembly`, the settings object's assembly and the host's assembly to be the intended assembly. Otherwise fail with `assembly isolation`.
  - If the two hashes differ, also require `!ReferenceEquals(baselineAssembly, currentAssembly)`.
- Equal hashes are legitimate (for example, an unchanged tree). The marker then reports `identical=1`. That run validates the harness only and is never cited as equivalence evidence (`AGENTS.md`).
- Marker: `REFACTOR_EQUIVALENCE_PASS steps=600 lanes=64 reuses=15 controls=2 identical=<0|1> baseline=<first 8 hex> current=<first 8 hex>`.
- It builds one CPU engine per assembly:
  - Baseline: a verbatim copy of the field-init block from `DisabledLodCpuFixture.cs` at `aac2d6a`, frozen in this fixture.
  - Current: `KitEngine`.
- Each engine gets its own 64 `MeshRenderer` cubes: kinds 0/1/2 round-robin, `ShadowCastingMode.On`. Lanes 0–7 sit in two `LODGroup`s of four. Settings are defaults plus `StableQueries=2`, `CoverJitterCycle=false`, `HideBudget=8`, `OffscreenBehindHidesPerFrame=4`, `DisableHiddenLodGroups=true` and `OffscreenBehindHides=true`.
- Script: 600 consume steps generated by xorshift32 with seed `0xC0FFEE`. Per-lane states: 40% `1`, 40% `0`, 10% `2`, 5% `3`/reason 10, 5% `3`/reason `48+bucket`.
  - Tokens increment, except every 50th step reuses the previous token and every 97th skips two.
  - Every 75th step externally sets `enabled=false` on lane `step % 64` and re-enables it 30 steps later.
  - Every 120th step calls `RestoreAll`. Every 200th step runs the other-camera restore with a disabled second `Camera`.
  - Slot reuse: on steps where `step % 40 == 20` (15 times), take lane `8 + (step / 40) % 56`. Lanes 0–7 keep their `LODGroup` membership, so they are excluded.
    - Before retirement, capture an in-flight packet for the current step with `KitPacket`.
    - Then call `KitRetire` and `KitAddCandidate` with a fresh cube (same kind and shadow mode).
    - Require the new slot to equal the retired lane in both worlds. Otherwise fail with `slot reuse not exercised`.
    - Then consume the captured pre-reuse packet with `KitConsumePacket`.
  - The external re-enable 30 steps after an external disable targets the same renderer object, even if it was retired since.
  - Packets are built with the `Packet(...)` helper shape from `GpuChangeChainCpuFixture.cs`.
- After every step it compares, per lane: `enabled`, `forceRenderingOff`, `shadowCastingMode`; per group: `LODGroup.enabled`; and the counters `StateWrites`, `HideTransitions`, `RestoreTransitions`, `Suppressed[0..2]`, `InFrustum[0..2]` and `AlreadyDisabled[0..2]`; and per lane `KitVersion`. Comparisons use each lane's current renderer. The first mismatch fails with step, lane and field.
- Contract checks in the same fixture:
  - Bind both DLLs' settings into separate `ConfigFile`s and require identical `(section, key, default value, description)` sets.
  - Require identical `RuntimeMetrics.CsvHeader` strings.
  - Require identical `Benchmark` CSV header strings. Locate the header member by grep for the column table in `Diagnostics/Benchmark.cs`.
- Two built-in negative controls, each a separate run. The fixture fails if either one does not trip.
  - (a) Comparator: at step 10, after both engines step, flip `forceRenderingOff` on lane 5's renderer in the current world only. The run must fail at step 10, lane 5, field `forceRenderingOff`.
  - (b) Behavior: run the current engine with `StableQueries=3` (baseline 2). The run must report a mismatch within 600 steps. If it does not trip on `aac2d6a`, use `HideBudget=1` (baseline 8) instead, and record which control setting is used in the fixture.

**WP0.4 Native write trace and `SuppressionOrderFixture`.**
- Add `src/FuckThisCulling/Diagnostics/NativeWriteTrace.cs`, namespace `FuckThisCulling.Diagnostics`:
  - `internal static class NativeWriteTrace` with constants `internal const int RendererEnabled = 0, ForceRenderingOff = 1, ShadowCastingMode = 2, LodGroupEnabled = 3;`.
  - `private static Action<UnityEngine.Object, int, int> _sink;`.
  - `internal static void Attach(Action<UnityEngine.Object, int, int> sink)`, which throws `InvalidOperationException("native write trace already attached")` if a sink is already attached.
  - `internal static void Detach()`.
  - `internal static void Record(UnityEngine.Object target, int write, int value) { var sink = _sink; if (sink != null) sink(target, write, value); }`.
  - Values: bool as 0/1, `ShadowCastingMode` as `(int)`. Production never attaches a sink. The cost is one static load and a null check per native write; writes are budgeted, so this stays off the per-lane loop.
- Call `NativeWriteTrace.Record` on the statement immediately after every write to `Renderer.enabled`, `Renderer.forceRenderingOff`, `Renderer.shadowCastingMode` and `LODGroup.enabled` under `src/FuckThisCulling/Engine` and `src/FuckThisCulling/PerfectCulling`. Find the sites with `grep -rnE "\.(enabled|forceRenderingOff|shadowCastingMode)\s*=" src/FuckThisCulling/Engine src/FuckThisCulling/PerfectCulling`, keeping only `Renderer`/`LODGroup` targets; light and `Behaviour` writes are not traced. Every later WP that moves a write moves its `Record` line with it.
- Add `tests/fixtures/SuppressionOrderFixture.cs` (§4.2), register it in `Run-Fixtures.ps1` in the `safe` group, and run it on this WP.

**WP0.5 Deferred-reference audit (no production change).**
- Confirm every §2.6 row against the code (enqueue site, stamp, consume guard, purge) and correct the table where it differs.
- Check one suspected gap. `ColdRecoverySchedule.Node.index` is `readonly`, but `InitializeCoverageSteps` (`CoverageRegistry.cs:226-238`) swaps `Entry` objects between indices. Verify whether any schedule node or `_fastAuditEntries` entry can exist before that swap (compare with `InitializeAuditLanes` at `VisibilityEngine.cs:346`).
- File each confirmed gap as a kata issue (project-scoped) with the evidence. Do not fix it in the refactor. A fix lands as its own functional commit, and the baseline is then rebuilt (§7 "Baseline").

**Milestone M0:** all `safe` fixtures pass on the kit; the equivalence fixture passes with both controls tripping (`identical=0` from WP0.4 on); `SuppressionOrderFixture` passes with its negative control tripping; the §2.6 table is confirmed; baseline perf numbers are recorded (§4.3).

### Phase 1: settings, plugin layer, PC gate (no engine hot-path change)

**WP1.1 `PluginSettings` and `IEngineHost`.**
- Move the bind code and the 62 entries from `Plugin.Settings.cs` (and the binds still in `Plugin.Controls.cs`/`Plugin.Overlay.cs`) into `Settings/PluginSettings.cs`, bound on `Plugin.Config`.
- `Plugin` implements `IEngineHost` temporarily; WP1.2 moves it to `HiZController`.
- `VisibilityEngine`, `StartupPreparation`, `Benchmark`, `RuntimeMetrics` and the census take `PluginSettings` plus `IEngineHost` instead of `Plugin`.
- Delete all 42 `?.Value ??` fallbacks and the now-unused `SettingDefaults` read-side uses. Binds keep using `SettingDefaults`.
- Fixtures: settings overrides via `KitSettings`; host via `KitHost`.
- Risk: an Edit-mode `ConfigFile` constructor failure. Contingency in §6.

**WP1.2 Plugin decomposition.**
- Create `HiZController`, `RaidState`, `StartupTimeline`, `BundleAssets`, `StatusNotice`, `ControlsMenu`, `OverlayController`, `JitAddressResolution` and `RuntimeMeasurement` as specified in §2.2. Move code verbatim.
- `Benchmark` gets `HiZController` (for `RequestMode`/`Mode`) and `PluginSettings` instead of `Plugin`. `RequestBenchmarkMode` becomes a call to `HiZController.RequestMode`.
- `Plugin` keeps the BepInEx attributes, `Awake` (binds, `Log.Init`, `TryStart`s), Unity callbacks and scene events. It delegates the rest.
- Update measurement snippets: `_engine`, `_gate`, `SetMode`, `Mode`, `_benchmark` and `ActiveRuntimeMeasurement` now resolve on `HiZController`, `Benchmark` and `RuntimeMeasurement`. `tests/measurement/LoadMeasurementPlugin.cs` still checks that `Awake` finished, now via `HiZController`/`_benchmark` on its new owner.
- Update `tests/unit` stub files and `VisibilityDeltaCache.cs:326-329`.
- Behavior check: `StartupPreparationFixture` (`ActivationWindow`), `CensusSmokeFixture`, `MatchedBenchmarkFixture`, plus one Editor-hosted raid start/A–D toggle (§4.4).

**WP1.3 PC gate decomposition.**
- Convert partials to `PcRetainedDetails`, `PcLightEligibility` and `PcLodGroupOwnership`. Extract `PcLayout`.
- Split `PcDynamicGridPassthrough` into `PcWriterSuppression` and `PcDecodeObserver`, keeping statics and Harmony ids. Delete `PcDynamicGridPassthrough`, then update the fixtures `PcDynamicGridFixture`/`PcDesiredSeedFixture`/`PcRetainedDetailsFixture`/`PcUncertainFollowFixture` (statics `_observerEpoch` etc. now on `PcDecodeObserver`).
- Replace the engine's field writes with the methods named in §2.2, and introduce `IPcGateHoldObserver`. For now `VisibilityEngine` implements it, by forwarding to its existing `PcDetail*` methods; WP2.4 moves it to `GateHoldTracker`.
- Add `TopologyRefresh.Steps(PcGeometryGate, VisibilityEngine)` and use it from `Plugin`/`HiZController` and `StartupPreparation`.
- Fixtures: the gate field strings (`_retainedDetails` → `Retained._details` etc.) via `KitGet` dotted paths. Status substrings are unchanged.
- Playmode fixtures run once (they touch the handoff paths): `PcDesiredSeed`, `PcDynamicGrid`, `PcLightChunked`, `PcLightHandoff`.

**Milestone M1:** `Plugin`, `PcGeometryGate` and `PcDynamicGridPassthrough` have no partials; the engine has no `Plugin` reference; all gates are green.

#### Phase 1 implementation notes

These notes describe the code as landed for WP1.1–1.3. Where they differ from the work-package text above, `src/FuckThisCulling/` is authoritative.

- `IEngineHost` does not expose camera or benchmark members. `Benchmark` and `RuntimeMetrics` take `HiZController`. Census policy and hash take `(PluginSettings, Camera)`.
- `RaidState.ActivationReady(double windowStart, PcGeometryGate gate)` takes the timeline's activation window start and the gate as arguments.
- `StartupPreparation`'s handoff and refresh sequences differ from the active-engine topology refresh. `TopologyRefresh.Steps(PcGeometryGate, VisibilityEngine)` (`Engine/Lifecycle/TopologyRefresh.cs`) serves the active engine only, via `HiZController`.
- `PcWriterSuppression` and `PcDecodeObserver` keep per-gate ownership through an owner token. `PcDecodeObserver` holds one Harmony handle per observing gate in `ObserverHarmonies`; all handles share `ObserverId`.
- Measurement: use one plugin build per fresh Play session. Unity binds `AddComponent(Type)` to the first loaded FuckThisCulling assembly, and `tests/measurement/LoadMeasurementPlugin.cs` refuses a mismatch.
- WP1.2 lifecycle check (2026-11-02, Editor Customs raid): the activation line is logged once per activation. A-mode renderer state is identical before and after off→on→off (disabled 101,116; forceRenderingOff 0). `isVisible` drifts 969→955 with no toggle, so it is not an equality signal. `FlipDepthYForTesting` is a live depth remap (`SyncDepthMapping`), not a validation failure, in both builds. Raid exit leaves only the `native-culling-manager` Harmony owner. A pre-existing defect is tracked as kata `7de5` (actor-mask shader lost after an off/on toggle).

### Phase 2: engine state ownership (bottom-up; each component lands before anything calls it)

The engine partials keep their behavior code until the WP that extracts it, and call down into the new components. Components never call the engine.

**WP2.1 Slot collections.** Add `DenseSlotSet` and `SlotFifo` (Unity-free) plus `tests/unit/SlotCollectionsTests.cs` (§4.2). No engine use yet.

**WP2.2 Registry.**
- Extract `RendererRegistry` (with the private `Record`), `CoverageClassifier` and `QueryBoxes`.
- The `Entry` registry fields listed in §2.2 are deleted from `Entry`. All readers use registry or box queries.
- `CullingCensus.CensusEntry` uses `CoverageClassifier`.
- Introduce `EngineCore` as the holder of extracted components. `VisibilityEngine` holds `_core`. `KitEngine` builds `EngineCore` through its constructor and assigns it.

Each WP2.3 package extracts one state system. Engine `Hide`/`Restore`/`AddDesired`/`QueueHide`/etc. stay in the engine, mutate through the new table, and keep today's statement positions.

**WP2.3a `CandidateTable`.** Proof state from §2.2. `DenseSlotSet` replaces `_desired`/`desiredIndex`. The confirmation FIFO head/tail/clock moves in. Add `InFrustumCount`/`SetInFrustum` and move `CopyFrustumCounts` (still on the engine until WP2.7, then `SlotLifecycle`).

**WP2.3b `HideQueue`.** `SlotFifo` replaces the pending list and `pendingPrevious/Next`. `DenseSlotSet` replaces `_retry`/`retryIndex`. `pendingGeneration`/`pendingVersion` stay stored with the queue entry, and the pump guard is unchanged (§2.6). `AlreadyDisabledCount`.

**WP2.3c `SuppressionLedger` (+`Writer`).** `DenseSlotSet` replaces `_owned`/`ownedIndex` and `_behindHidden`/`behindHiddenIndex`. Baselines, `HideKind`, `SuppressedCount`, `StartupSuppressed`. `VisibilityEngine` holds the writer in a `private readonly` field until WP2.5.

**WP2.3d `GateHoldTable` (+`Writer`).** `lodGateHidden` and the `PcGateHidden` count. `VisibilityEngine` holds the writer until WP2.4. The engine's `PcDetail*` methods mutate through it; `GateHoldTracker` is not extracted yet.

**WP2.3e `HeldMask` and `AuditLanes`.** These are the derived projections over the four tables above. `DenseSlotSet` replaces `_fastAuditEntries`/`fastAuditIndex`. `Sync` calls stay at today's exact positions. The `ColdRecoveryPolicy` snapshot moves to `AuditLanes` (§2.4).

**WP2.4 Leaf policies.**
- Extract `DisabledLodController`, `ShadowProxyController` (with `ShadowLodState`/`ShadowGroupState` in their own files), `PcFollowLanes` and `TinyHoleStability`.
- Then extract `GateHoldTracker`, which now implements `IPcGateHoldObserver` instead of `VisibilityEngine`. It depends on `DisabledLodController`, `HeldMask` and `RendererRegistry`, all of which exist at this point. `GateHoldTable.Writer` moves from the engine to `GateHoldTracker`. `ShadowPolicy` moves to `ShadowProxyController`, and `_disableLods` becomes its constructor argument (§2.4). `DisabledLodGroup`, `ShadowLodState` and `ShadowGroupState` move to their own files (§2.2).
- Delete the seven "reflection-built" lazy-allocation workarounds in the moved code: allocate in constructors.

**WP2.5 Suppression and behind.**
- Extract `RendererSuppression` (Hide/Restore/convert/startup claims, §2.5 order) and `BehindHides`.
- `SuppressionLedger.Writer` moves from the engine to `RendererSuppression`.
- The equivalence fixture plus `OwnershipFixture`, `DisabledLodCpuFixture`, `OffscreenBehindCpuFixture`, `ShadowPolicyCpuFixture`, `SiblingShadowCpuFixture`, `StartupVisibilityCpuFixture` and `PcUncertainFollowFixture` are the acceptance set.

**WP2.6 Classification and consumer.** Extract `HideScheduler`, `ConfirmationPolicy` and `ResultConsumer`. `EngineCore.RestoreAll` takes the §2.5 body. `VisibilityEngine.PreCull` routes to `ResultConsumer`.

**WP2.7 Lifecycle and preparation.**
- Extract `SlotLifecycle` and `CoverageAudit`, and move `CoverageLifecycle`.
- Make `StartupPreparation` top-level with `PreparationWalker` and `PreparationTimings`. Use a single `VisibilityEngine` constructor taking `(IEngineHost, PluginSettings, Camera, ComputeShader, PcGeometryGate)`; the staged prepare and commit remain methods.
- Replace `Cancelled`-on-success with `Committed`. `HiZController.FinishStartupHandoff` loops on `!Committed && !Cancelled && Phase != "WaitCamera"`.
- `SlotLifecycle.Invalidate` implements the §2.5 order; `SlotLifecycle.CopyFrustumCounts` becomes the only `SetInFrustum` caller.
- Delete `Entry`.

**Milestone M2:** `Entry` no longer exists. `EngineCore` constructs without GPU or camera. All fixtures build CPU engines through `KitEngine` → `EngineCore`. Perf gate passes.

#### Phase 2 implementation notes

These notes describe the code as landed for WP2.1–2.7 and Milestone M2. Where they differ from the work-package text above, `src/FuckThisCulling/` is authoritative.

- **Perf gate procedure.** `RefactorConsumerPerf` times 40 batches of 50 consumes. Editor noise is about ±3% per invocation (0.980–1.040 on the identical Phase 1 build), so each WP ran it three times and was judged on the median ratio, not on a single run. M0 was re-recorded this way: median 1.009. Medians per WP: 2.2 1.003, 2.3a 1.014, 2.3b 1.003, 2.3c 0.996, 2.3d 1.005, 2.3e 1.005, 2.4 1.013, 2.5 1.009, 2.6 1.021, 2.7 1.006.
- **WP2.2.**
  - `Entry` stays a parallel `List<Entry>` until WP2.7.
  - `RendererRegistry` adds `Candidate` (the staging input) and `View` (a read-only handle that keeps reading a retired slot's record for diagnostics).
  - `staticBatched` and an `Owners` struct live in the record. The oriented axes are one per-slot array in `QueryBoxes`. `Flush` returns `FlushStats`.
  - The unreachable `_dynamicEntries == null` branch is removed. The `CoverageNoRegistry` counter is kept and never incremented, as at HEAD. `CoverageClassifier.IsSky` is null-safe; callers already filter null materials.
- **WP2.3a/b.** `CandidateTable` and `HideQueue` keep a per-slot flag next to the `DenseSlotSet`, because `ResetClassification` clears flags while slots still hold list positions (the `Revoke*`/`Clear*` two-step). Waiting is a `DenseSlotSet` (today's `_waiting` order) plus a `SlotFifo` (the confirmation queue). `SlotFifo` gained `Tail`, `Previous(slot)` and `Next(slot)`.
- **WP2.3c.** `SuppressionLedger.Writer`'s constructor is `internal`, because C# does not let the enclosing type call a nested type's private constructor. The private `SuppressionLedger` constructor makes `Create` the only factory, and the `Writer` constructor throws when a writer was already issued, so one writer per ledger is enforced at run time. The writer is handed out through `EngineCore(PluginSettings, out SuppressionLedger.Writer)`, and `VisibilityEngine._ledgerWriter` was its only holder until WP2.5. Four fixtures and perf snippets seed ledger state through the private writer field by reflection, because no engine path produces that state.
- **WP2.4.**
  - `DisabledLodController.OwnerChanged(slot, owned, gateTransfer)`; the catch-up is split around the hold writes the engine and tracker own.
  - The engine's `_shadowTopologyPreparing` collapsed into `DisabledLodController`, its single owner.
  - `StateWrites` is a get-only total of `_stateWrites + Shadows.ShadowLodWrites`. `ShadowLodState` is top-level.
  - `pcFollowPerConsumeOverride` is deleted; fixtures swap `EngineCore.PcFollow` (`KitSetPcFollowBudget`).
  - Fixtures that swap the gate after construction must update every holder; `KitUseGate` (`tests/fixtures/kit/FixtureKit.cs`) now covers the engine, the disabled-LOD controller, the shadow policy, the follow lanes, the gate-hold tracker, the behind component, the suppression, the result consumer and the slot lifecycle. A shared helper for this is a WP4.2 candidate.
- **WP2.5.**
  - `RendererSuppression` holds the only ledger writer (`EngineCore` creates it locally), so criterion 11 holds. `BehindHides` is a further gate holder.
  - Seams: `AttachDeltaCache(cache)` (the engine creates the delta cache late) and `BindAuditObserver(Action<int,int>)` (the audit study is engine-private until WP4.1).
  - `RevealAllBehind` became `RevealNextBehind(out slot)`, looped by the engine, because the follow hand-back needs engine state.
  - `Hide` writes the hide kind right after `SetOwned` instead of the caller pre-setting it. This differs only on a guard refusal, where the kind stays `Proven`, as the old caller's reset ensured.
  - Editor raid (2026-11-03): playmode 4/4; off→on→off→on→off leaves an identical A-mode state (disabled 100,014, forceRenderingOff 0) and only the native-culling-manager Harmony owner.
- **WP2.6.**
  - `HideScheduler` keeps a generation copy (`SetGeneration`) until `QueryPipeline` owns the generation (WP3.1).
  - `ConfirmationPolicy` owns `AddDesired`/`RemoveDesired`, the requeue and expiry lists and `ResetClassification`. `RefreshConfirmationPolicy` stays on `VisibilityEngine`, because its diagnostic must precede the restore and it reads root state.
  - `ResultConsumer` takes the `ConsumeContext` and `RetainedSample` value structs (the packet `Slot` stays engine-owned until WP3.1). A `restoreAll` delegate into the root remains, because a debug-visible restore inside the end-of-pump sequence spans the freeze and the generation. The transitional `validatePendingGeometry` delegate was removed in WP2.7 (it calls `SlotLifecycle` directly).
  - `EngineCore.BeginRestoreAll`/`FinishRestoreAll` bracket the engine-root unfreeze and applied-flag steps, so the §2.5 `RestoreAll` order is kept.
- **WP2.7.**
  - `SlotLifecycle` also owns eligibility (`EligibleNow`, `EligibilityReason`, `CoverageEligible`), `MakeBox`/`MarkBoundsDirty`, the coverage-pass bookkeeping and the native-glass state, `ReconcileSeedEntry` and the handoff journal (`handoffSeeded`/`handoffDirty` per slot).
  - `EngineCore(settings, gate, disableLods, Action restoreAll, SlotLifecycle.EngineSeams seams)`: `EngineSeams` (preparing flag, camera mask, coverage-active predicate, subtree walk, packet invalidation) plus six audit-study delegates (`BindAuditStudy`) are transitional until `PacketGuards` (WP3.1) and the study extraction (WP4.1).
  - `Registry.Slots()` is a struct cursor whose enumeration throws on stage, place or swap, which preserves the old `foreach (_entries)` mutation semantics (kata `t9nt`).
  - `InitializeAuditLanes` became `CoverageAudit.InitializeLanes`.
  - `StartupPreparation`, `PreparationWalker` and `PreparationTimings` are top-level in `Engine/Lifecycle/`. The single engine constructor keeps the Phase 1 `Func<Shader>` actor-mask resolver, so it takes six parameters, not the five written in WP2.7 (`VisibilityEngine(IEngineHost, PluginSettings, Func<Shader>, Camera, ComputeShader, PcGeometryGate)`).
  - The synchronous construct-and-commit path (`CommitPrepared`, `ReconcileSeed()`, the null-preparation branch) was unreferenced and is removed. `Committed` and `Cancelled` are split; the private `Closed` means either.
  - The engine's registration timing fields are removed: timings come back through `PreparationTimings`, and the log lines are unchanged (verified in an Editor raid).
  - The audit-population study is keyed by registration incarnation instead of `Entry` identity; fixtures use `KitIncarnation` for identity checks.
- **§2.3 read-only edges actually taken, beyond the list above.**
  - `GateHoldTracker` also reads `GateHoldTable` (the writer has no reads), `SuppressionLedger.IsOwned` and the gate's `Retained.HidesDetail`.
  - `ShadowProxyController` also reads `SuppressionLedger.IsOwned`.
  - `RendererSuppression` also reads `GateHoldTracker` (the gate-hold release that precedes `OwnerChanged`), `QueryBoxes`, `HideQueue`, `PluginSettings` and the gate's `Retained`.
  - `HideScheduler` also reads `RendererRegistry`, `SuppressionLedger`, `AuditLanes` and `PluginSettings`.
  - `ConfirmationPolicy` also reaches `BehindHides`: `Behind.Clear()` runs inside the atomic `ResetClassification`.
  - `CoverageAudit` also reads `PluginSettings`, `RendererRegistry`, `QueryBoxes`, `CandidateTable`, `HideQueue` and `SuppressionLedger`.
- **Transitional seams and when they go.** The packet invalidation delegate in `EngineSeams`, the generation copy in `HideScheduler` and the `Slot`-owned `invalidatedEntries` go with `PacketGuards`/`QueryPipeline` (WP3.1). The six audit-study delegates and `BindAuditObserver` go with the study extraction (WP4.1). The `restoreAll` delegate into `ResultConsumer` stays until the freeze and the packet generation leave the engine root. `AttachDeltaCache` stays while the engine creates the delta cache during staged preparation.
- **§2.6 re-verification.** `SlotLifecycle.Invalidate` follows the §2.5 13-step order exactly. The §2.6 table was re-checked against the code after WP2.7, and two rows were added: shadow group membership and the held-mask dirty range.
- **Test infrastructure.** `RuntimeMetricsEngineFixture`'s check count depends on its time budget (334,907–334,945 across history), so it is excluded from count-equality comparison. `ActorMaskGpuFixture` intermittently leaves the bundle loaded after a raid session (kata `8kqm`); the gate unloads stray bundles before the safe run.
- **M2 verification (2026-11-03).** Release build 0 warnings. Unit tests 10 groups / 337,963 checks. `safe` fixtures 50/50 with check counts unchanged; `asset` 3/3; `playmode` 4/4. Editor raid: startup log lines unchanged, A-mode state identical across two off-toggles, and only the native-culling-manager Harmony owner remains after off.
- **Open for later WPs.**
  - Files over 800 lines (criterion 3, checked at M4): `PcGeometryGate` 1,514, `VisibilityEngine` 1,294, `SlotLifecycle` 1,183, `PcRetainedDetails` 1,161, `DisabledLodController` 1,091, `ResultConsumer` 1,033, `PluginSettings` 994.
  - `KitEngine` still builds an uninitialized `VisibilityEngine` shell around a constructed `EngineCore`, and `OverlayHistoryFixture`, `RuntimeMetricsRecorderFixture` and `GpuOptionCpuProbe` attach a core to a bare shell (criterion 7, WP4.2).
  - The "reflection-built" comments in `ActorMask` and `NearOccluderIgnore` go with WP3.1.

### Phase 3: GPU producer

**WP3.0** (tests only; added after Phase 2 because fixtures that reflect engine members by name were rewritten in several WPs). Route every test access to a member that WP3.1 moves through kit part helpers: `KitPart(engine, typeName)` (searches the engine, `_core` and the `QueryPipeline` instance; falls back to the engine for today's layout and the frozen `aac2d6a` build), `KitPipeline`, `KitGuards`, `KitOptic`, `KitActorMask`, `KitDecalPolicy`, `KitNearIgnore`, `KitNearZone`, `KitDetailPixels`, `KitPartType` for statics, `KitQuerySlotType`/`KitNewQuerySlot`, and the packet helpers (`KitPacketInvalidated`, `KitPacketVersions`, `KitPacketVersionValid`, `KitPacketCoverageRecorded`, `KitSnapshotCoverage`, `KitValidateCoverageResult`, `KitInvalidatePackets`, `KitGeneration`, `KitReadback`). Production is unchanged; the full gate passes with identical check counts. WP3.1 then edits the kit, not the fixtures.

**WP3.1** Extract `QueryPipeline`, `QuerySlot`, `ShaderIds`, the `DispatchBindings` classes, `ActorMask` and `OpticView`. `RecordQueryCommands` keeps its exact command order (`VisibilityEngine.cs:2073-2159`). `OpticView.RecordMerge` is called at the same position. GPU fixtures (`*GpuFixture`), `OpticCameraCpuFixture`, `StagedEngineNativeFixture` and `NativeTimingFixture` are the acceptance set. Run the playmode group once.

**Milestone M3:** `VisibilityEngine` is the root only. Perf gate passes, including the Editor-hosted raid capture.

#### Phase 3 implementation notes

- **WP3.0 paid off.** After it, none of the three WP3.1 steps edited a fixture; each step changed only `FixtureKit.cs` (part helpers, `KitAttachPipeline`). Three standalone fixtures (`ActorMaskGpuFixture`, `NearIgnoreGpuFixture`, `DisplayPixelSpaceCpuFixture`) do not load the kit and resolve the moved types inline.
- **WP3.1 ran in three gated steps.**
  1. `QuerySlot` (the `Slot` class with its partials merged, plus a ring `index`), `ShaderIds`, `PacketGuards`.
  2. `OpticView` and the binding classes (`ActorMask`, `DecalPolicy`, `NearOccluderIgnore`, `NearZone`, `DetailPixelSpace`, `StableProjection`), in parallel.
  3. `QueryPipeline`.
  Each step passed the full gate (safe 50/50 with check counts unchanged, asset 3/3).
- **Deviations.**
  - The packet generation lives in `PacketGuards` (`Generation`, `Advance()`), not in `QueryPipeline`: `HideScheduler`, `BehindHides` and the consume context are L2 and must read it without an edge to L3. `HideScheduler.SetGeneration` and its copy are gone.
  - `PacketGuards` methods take a ring position and data (`Snapshot(int, bool)`, `Validate(int, uint[])`, `GuardLane(uint[], int)`), not a `QuerySlot`, so the L1 type does not reference L3. The ring size is bound once in `PrepareRuntime`.
  - `HeldMask` and `BehindHides` shader ids were renamed inside `ShaderIds` (`HeldMaskId`, `BehindEnabledId`, ...); the property strings are unchanged.
  - `OpticView` also reads `QueryBoxes`, `HideScheduler`, `HeldMask`, `BehindHides` and three bindings (constructor arguments), beyond §2.3's "ShaderIds and QuerySlot". Its root state arrives through `OpticView.RootSeams`; the eight captured view values and five attach diagnostics are grouped in two private structs to stay at 37 fields.
  - The binding `Bind` methods take the `ComputeShader` and the dimensions/kernels they read, not the plan's `Bind(CommandBuffer, QuerySlot, bool optic)` shape.
  - `QueryPipeline` reaches the root through a 14-delegate `RootSeams` struct built once in the root constructor (permanent seam, no type edge).
  - On a submit exception the picked slot is reset inside `CompleteSubmit` before the root clears the commands and fails; the old order was clear, reset, fail. The `_fullSize` scratch array is gone (the full-size parameters reuse `_sourceSize` after the level loop; `SetComputeIntParams` copies at record time). Neither is observable.
  - `Submitted`, `BusyDrops` and `ReadbackErrors` are `internal long` fields on `QueryPipeline` (criterion 4 will list them at M4).
- **Sizes.** `QueryPipeline` 785 lines / 40 fields, `OpticView` 611 / 37, root `VisibilityEngine.cs` 897 lines (criterion 3 at M4: the consume/handoff code is still in the root). Remaining `VisibilityEngine` partials: `Coverage/` (2), `Diagnostics/` (5), `PcIntegration/` (2), `Policies/VisibilityEngine.OffscreenBehind.cs` (behind counters only); WP4.1/WP4.2 remove them.
- **Open for WP4.2.** The comment at `ResultConsumer.cs` "Uninitialized isolated fixtures initialize once on first consume" (criterion 7).
- **Perf gate.** The `RefactorConsumerPerf` medians per step were 1.019, 1.031 and 1.039, but six runs of the final DLL spanned 0.991–1.034 (median 1.020), the same as WP3.0 with production unchanged (1.021).
- **M3 Editor raid capture.** Stationary arms were not usable: the spawn pose is random per raid, and even at a fixed pose two raids of the same build gave core-envelope p50 0.204 and 0.118 ms. The capture was therefore changed to `RunSpinSweep` `slow` (camera teleported to the Customs hill pose, 48 s at 45°/s = six full turns), with interleaved arms in fresh Play sessions; every arm ran 60 fps-locked (dt p50 16.6 ms). Consume per frame over the spin (15 arms):
  - `aac2d6a` (6 arms): arm p50s 0.694–0.752 ms, median 0.715, mean 0.720; consume 43.9 ms per second; mean p99 2.08 ms.
  - Phase 2 commit `0f7d604` (3 arms): 0.691–0.764, median 0.705, mean 0.720; 43.9 ms/s; p99 2.07.
  - Phase 3 (6 arms): 0.684–0.787, median 0.765 (+7%), mean 0.752 (+4.4%); 45.0 ms/s (+2.5%); p99 2.03 (−2%).
  - Hidden counts, changed renderers and hide/restore transitions match across all arms (behavior unchanged).
  - A diff review of the Phase 3 consume path found no added per-lane work (estimated under 1 µs per frame). The within-build arm spread (up to 15%) is larger than the 5% gate, so the +5% median criterion is neither demonstrated nor clearly failed; the owner decides (recorded 2026-11-03).
  - Playmode group in an Editor raid: 4/4.
- **M3 accepted by the owner (2026-11-03)** with the measured raid performance as is. Before WP4.1 the CPU benchmark is extended to the full root consume entry (`PreCull` → `ConsumeRetained` → `ResultConsumer`), because Phase 3 changed the code around the consumer that `RefactorConsumerPerf` does not time, and WP4.x moves that code again. The in-game matched A/D benchmark at M4 remains the final arbiter.
- **Root consume benchmark (2026-11-03).** `tests/perf/RootConsumePerf.cs` times the root entry `ConsumeRetained` (root-side reads, `PacketGuards.Validate`, `SampleOf`, the context copy and the consumer) on both DLLs; `PreCull`'s camera dispatch, policy syncs and ring selection are not covered (they need a live camera). On the Phase 3 tree nine runs gave ratios 1.009–1.069, median 1.049; `RefactorConsumerPerf` interleaved with them gave median 1.035. The cumulative refactor cost on this synthetic consume is therefore about 4–5%, inside the 1.05 limit with little headroom. From WP4.0 on, each WP gate runs `RootConsumePerf` five times and is judged on the median.

### Phase 4: diagnostics and root closure

**WP4.1** Extract `CullingCensus`, `AuditStudy`, `ChurnTrace` and `EngineStatistics` as classes over query APIs. `Benchmark` and `OverlayController` read `EngineStatistics`. Census and trace outputs stay byte-identical; `CensusSmokeFixture`, `AuditPopulationFixture` and `OverlayHistoryFixture` cover them.

**WP4.2 Closure.**
- Remove every remaining partial file, and the `Engine/Policies`/`Engine/PcIntegration`/`Engine/Diagnostics` partial leftovers.
- Delete kit compatibility branches that only served pre-migration layouts. The baseline block inside `RefactorEquivalenceFixture` stays, because it targets the frozen DLL.
- Run the end-state audit (§5).

**Milestone M4:** end-state criteria met.

#### Phase 4 implementation notes

- **WP4.0 (tests only).** The fixture kit routes every access to a `VisibilityEngine` member that is not the root's external API through `KitOwner(engine, member)`: it returns the first object that declares the member (the engine, then the `EngineCore` components, then the `QueryPipeline` and its components, then the other engine-held `FuckThisCulling.Engine` objects), so a member that moves from the root to a component needs no fixture edit. `KitGetAny`, `KitSetAny` and `KitCallAny` are `KitGet`/`KitSet`/`KitCall` on that owner, and `KitStaticOwner(assembly, member, typeNames)` finds the type of a static member (`CullingCensus` for `CensusConfigSha256`/`CensusPolicy`). The root's external API and its root fields (`_core`, `_pipeline`, `_pc`, `_host`, `_settings`, `_camera`, `_disposed`, `_invalid`, `_committed`, `_preparing`, `_retained`, `_deltaCache`) stay addressed on the engine, `// FROZEN` blocks and baseline arms are untouched, and the engine-first lookup order keeps snippets that also run against the frozen `aac2d6a` DLL working. One name is ambiguous: `Stale` exists on `ResultConsumer` and `RestoreTriggers`, so `KitStale` addresses the consume entry explicitly.
- **WP4.1 (diagnostics).**
  - `CullingCensus`, `AuditStudy`, `ChurnTrace` and `EngineStatistics` live in `Engine/Diagnostics/`; `DiagnosticFormat.Csv` is the shared always-quoted CSV field. The six audit-study delegate seams (`SlotLifecycle.BindAuditStudy`, `RendererSuppression.BindAuditObserver`, `CoverageAudit.BindStudy` and the `_audit*` delegate fields) became one `IAuditStudyObserver` that `AuditStudy` implements; call sites and event order are unchanged. The audit-study detach (`RuntimeMetrics.DetachAuditEngine`) now runs from the root's `EndAuditPopulation`, right after `AuditStudy.Close`.
  - `CensusQueryMatrix` is a private method of `QueryPipeline`, so `RootSeams` has 13 delegates. `Submitted`, `BusyDrops` and `ReadbackErrors` are get-only properties. `PacketGuards.Versions(int)` is replaced by the allocation-free `TryGetVersion`.
  - The remaining engine partials folded into the root. The `Behind*` counters, `StartupSuppressed`, `PcGateHidden` and `DisabledLodApplyBlocked` stay as one-line root forwarders under the same names instead of being renamed onto their owners, because fixtures and `Benchmark` read those names. The dead `InitializeCoverage()` and the root `Finite` were deleted.
  - Deviations: the root has no `Statistics` property (nothing reads one); `OverlayController` reaches `EngineStatistics` through `VisibilityEngine.OverlayMetrics()`, and `Benchmark` reads no overlay accumulator. Passive-record exemptions relied on: `AuditStudy.Subject`, `ChurnTrace.Change`, `ChurnTrace.Frame`.
- **WP4.2 (closure): the moves.** Every moved member keeps its name; sizes are the workers' counts, not re-counted at M4.
  - **Root.** `VisibilityEngine` went from 1,162 to 747 lines and 30 instance fields. `RetainedConsumeEntry` (305 lines, 17 fields) took the gameplay-camera consume and the churn trace; `PreparedHandoff` (498 lines, 13 fields) took the staged preparation and handoff steps. Deviations: `Context()` stays on the root because it needs the live `Frozen`, `_disposed` and `_invalid`; `PrepareRuntime` is split, with the storage fan-out `AllocateStorageSteps` in the root, because moving it needed a roughly 20-parameter constructor or an `EngineCore` argument; two `PreparedHandoff` methods take the `VisibilityEngine` as a parameter and forward it to `StartupPreparation.ConsumeSteps`.
  - **`SlotLifecycle`** (1,161 → 775 lines): `SlotEligibility` (leaf), `DynamicGeometryRefresh` and `HandoffReconciler`. The parts read the gate, the delta cache, the audit observer and the coverage pass through internal read-only properties of the owner, so no copy goes stale. `DetachDisabledLod`, `AttachShadowGroups`, `DetachShadowGroups` and `UpdateShadowBounds` became `internal` for the parts, and the unused `_settings` field was removed.
  - **`ResultConsumer`** (1,033 → about 520 lines): `ConsumeStatistics`, `PacketDecoder`, `LaneClassifier`, `BehindFollowLanes`, `SuppressionPump` and `RestoreTriggers`; its constructor and non-private surface are unchanged. `RetainedSample.InvalidatedEntries` became private, with `MarkGpuRepairs(VisibilityDeltaCache)` enumerating the shared set (criterion 4b); the per-lane `ActionableRenderers++` became a local assigned once after the loop.
  - **`DisabledLodController`** is a facade of about 470 lines over `LodMembership`, `LodGroupResolver`, `LodGroupSwitch` and `LodGroupCensus`. Both `LODGroup.enabled` writes moved to `LodGroupSwitch`, which changed criteria 4c and 5. `Forget` is split at the `Release` boundary with the same effect order, and `_scratchRenderers` became two instances that were never used at the same time.
  - **`PcGeometryGate`** (1,514 → 784 lines, 30 fields) is split into `PcTopologyCollector`, `PcDesiredSeed`, `PcSnapshotCapture`, `PcHandoff`, `PcRestore`, `PcNativeDrain` and `PcViews`; the restore statement order, the Harmony owner ids and the status substrings are unchanged. `Snapshot` and `ShadowLodGroup` now hide their collections behind views and `Capture…` methods, `Status` is get-only (`SetStatus`, `AppendStatus`), and `PcGeometryGate.Flags` is the one passive-record exemption left in the gate files.
  - **`PcRetainedDetails`** (1,161 → 725 lines, 15 fields): `RetainedReadiness`, `UncertainFollowers` and `RetainedRefreshCursor`. `_retainedGeneration` and `_followGeneration` became one `_passGeneration` in the cursor. `RetainedSource` and `RetainedDetail` are the passive-record exemptions.
  - **`RuntimeMetrics`** (59 → 18 instance fields): `CounterLedger`, `SampleRows`, `ProfilerRecorderSet`, `CameraEventLog`, `CallbackThreadTracker`, `AuditCapture` and `AuditPolicySnapshot`. The non-private surface, the CSV header and rows, and the provenance text are unchanged; `_started` stays on `RuntimeMetrics`.
  - **Criteria 2, 4, 4b.** The `Entry` types in `ConfigDump`, `RenderRecorders` and `ShadowRecorders` became `DumpedSetting`, `RecorderMarker` and `ShadowProbe`. Converted to private fields behind get-only properties or mutator methods: `StepCostHistogram`, the `CoverageLifecycle` counters (with `NoteRevalidated()` and `DrainChanged(...)` replacing the outside writes and the exposed sets), `PreparationWalker.AncestorContext`, `GpuTiming`, the `NativeCullingManager` counters and the `PcLightEligibility` follower, source and cursor types. Passive-record exemptions relied on: `RecorderMarker`, `ShadowProbe`, `JitResolution`, `ThreadEntry`, `ThreadCounter`, `AuditLanes.Lane`, `ColdRecoverySchedule.Node`, `PhaseTiming`, `PreparationWalker.Frame`, `GpuTiming.Record`, `QueryBoxes.Box` and `BoxAxes`, `OverlayHistory.Input`/`Bin`/`Summary`.
  - **Tests (criterion 7).** `KitEngine` builds the engine through the production constructor (a disabled deferred camera is created and destroyed around it), and the shell paths `KitSeams`, `KitAttachCore`, `KitAttachPipeline` and `KitAttachRootParts` were deleted. The two production comments about uninitialized fixtures (`VisibilityEngine.cs`, `PacketDecoder.cs`) were reworded. The frozen `RefactorEquivalenceFixture` block and the baseline arms stay.
- **M4 verification.** What the worker notes and the two audits prove, and nothing more: the `partial` grep over `src/` returns only the four `VisibilityDeltaCache*.cs` files (criterion 1); no `Entry` type remains (criterion 2); no source file other than `Settings/PluginSettings.cs` exceeds 800 lines, the largest being `QueryPipeline.cs` at 792 (criterion 3, line clause); both criterion-4b greps and the method-return review are clean apart from the four exempt `PcGeometryGate` lists and the install-time `PcWriterSuppression.Targets()`; `Plugin.cs` is 134 lines and only `HiZController` writes `Mode` and `EnableHiZCulling.Value` (criterion 9); each ledger and gate-hold writer has one holder (criterion 11); `grep -rniE "uninitiali|reflection-built" src` is empty (criterion 7, production side). Criteria 4c and 5 failed against their earlier text and are amended in §5; criterion 8 is covered by the §2.3 comparison. Not established by any note: a compiling build, any fixture result, the `RefactorConsumerPerf` and `RootConsumePerf` gates, byte-identical census and trace output, the per-type 40-field count outside the split types, the §4.4 lifecycle checks and the matched A/D acceptance. The orchestrator appends the measured results after this bullet.
- **M4 measured results (2026-11-03, orchestrator).**
  - Gates on the final tree: Release build 0 warnings; unit 10 groups / 337,963 checks; `safe` 50/50 with check counts unchanged; `asset` 3/3; `RefactorConsumerPerf` median 1.035 (three runs, one at 1.058) and `RootConsumePerf` median 1.031 (five runs).
  - Re-run greps: criteria 1, 2, 3 (lines), 6, 7 and 11 pass. The 40-field cap was checked by count: `RuntimeMetrics` went from 59 to 18 fields; `QueryPipeline` is at 40; the only types above it are the passive records `Benchmark.Row` and `AuditStudy.Subject`.
  - Census, trace and audit output: a statement-level review of the moved export code against `HEAD` found no difference that can change output bytes (a run-to-run byte compare is not possible, because census output carries a session id).
  - Editor raid, playmode group: 4/4 on the split gate.
  - §4.4 lifecycle checks:
    1. Each of three activations logs exactly one `Hi-Z activation:` line.
    2. Both off-toggles and the post-dispose state agree exactly (disabled 99,989, forced 0). Pre-activation in A mode was 99,992 disabled of 181,748 renderers; the game removed 38 renderers before the first toggle. `isVisible` drifts with the camera.
    3. A live `FlipDepthY` toggle is handled by the depth-mapping sync; the engine stayed live and logged no failure, so it does not exercise a validation failure. No renderer stays `forceRenderingOff` after off or dispose.
    4. After exit no Harmony owner with this GUID remains; after off only `native-culling-manager` remains.
    The only warning is the known actor-mask loss after re-activation (kata `7de5`).
  - Spin capture (six interleaved arms; the Editor switched from uncapped to 60 fps-locked pacing mid-run, so only same-pacing arms compare):
    - Uncapped: consume p50 0.536 vs baseline 0.522/0.493, +5.3% ms/s.
    - 60 fps: 0.750/0.739 vs 0.726, +4.9% ms/s; p99 +7–8%, inside the +10% limit.
    - Behavior counters match.
    - This is the same cumulative ≈3–5% consume cost the owner accepted at M3.
  - Not established here: the owner's in-game matched A/D benchmark (criterion 10's last clause).

## 4. Verification strategy

Prerequisites: EFT is **not** running (no builds while it runs). Unity recomp Editor open with the bridge, paused Edit mode, no competing capture. `TARKOV_SPT_INSTALL` and `TARKOV_UNITY_RECOMP` are set. Commands run from the repo root with `pwsh`.

### 4.1 Per-WP gates

```
dotnet build FuckThisCulling.slnx -c Release
dotnet run --project tests/unit/UnitTests.csproj -c Release
pwsh ./scripts/Run-Fixtures.ps1 -UnityProject $env:TARKOV_UNITY_RECOMP -Baseline artifacts/baseline/aac2d6a/FuckThisCulling.dll
```

- The safe run includes `RefactorEquivalenceFixture`. It requires `REFACTOR_EQUIVALENCE_PASS steps=600 lanes=64 reuses=15 controls=2 identical=0` (from WP0.4 on), both negative controls tripped, `SUPPRESSION_ORDER_PASS` with `negative=tripped`, and identical config, metrics-header and benchmark-header contracts.
- Playmode group (`-Include playmode -IncludePlayModeFixtures`, in an already-paused Editor-hosted raid): after WP1.3, WP2.5, WP2.7, WP3.1 and WP4.2.
- The safe fixture count and markers must equal the pre-WP count plus any fixtures this plan adds. No fixture may be deleted to make a WP pass.

### 4.2 New permanent tests (boundaries this refactor establishes)

- `tests/unit/SlotCollectionsTests.cs`:
  - `DenseSlotSet` add/remove/contains and swap-tail order, compared against a `List<int>` reference model (random 10k ops, fixed seed).
  - `SlotFifo` FIFO order and middle removal, compared against a `LinkedList<int>` reference model.
  - Double-add and double-remove are no-ops, matching today's `if (e.desired) return` guards.
- `RefactorEquivalenceFixture` (above). It is permanent: the frozen baseline block stays valid as long as `artifacts/baseline/aac2d6a` exists, and the fixture fails loudly when the baseline is missing.
- `SuppressionOrderFixture` (`safe`, CPU, added in WP0.4).
  - Setup: real `LODGroup`s of four `MeshRenderer` members, built with `KitEngine` and `DisableHiddenLodGroups=true`.
  - It attaches a sink through `NativeWriteTrace.Attach` via reflection, with `Action<UnityEngine.Object,int,int>`, and always detaches it in `finally`.
  - The sink keeps an ordered log, appending `(instanceId, write, value)` for every record.
  - **Reveal check:** a member reveal is `RendererEnabled=1`, `ForceRenderingOff=0`, or `ShadowCastingMode` with a value other than `ShadowsOnly`, on a tracked member. When one arrives, the sink reads that member's `LODGroup.enabled` at that instant and records a violation if it is false.
  - **Hold check:** when a `LodGroupEnabled=1` record arrives during a gate path, the sink reads `KitGateHeld` for the group's held members and records a violation if a hold is already cleared. This pins "release the group before clearing the hold".
  - Paths. Each runs from a fresh setup whose precondition `!group.enabled` is asserted (`setup did not disable group`). Names are today's; the kit maps them to targets:
    - `Restore` (target `RendererSuppression.Restore`);
    - `RestoreAll` (`EngineCore.RestoreAll`);
    - gate `DetailDrawable` and `AllDetailsDrawable` (`GateHoldTracker`);
    - shadow proxy reveal through `Restore` of a linked detail, set up like `ShadowPolicyCpuFixture`'s PC shadow LOD group (`ShadowProxyController`);
    - `RetireEntry` of an owned member, set up like `DisabledLodCpuFixture.cs:415-422` (`SlotLifecycle`);
    - `Dispose` (`VisibilityEngine.Dispose`).
  - Every engine path must produce at least one member-reveal record, and every gate path at least one `LodGroupEnabled=1` record. Otherwise the fixture fails with `path not exercised: <name>`.
  - Negative control: with a group disabled, the fixture calls `NativeWriteTrace.Record(member, ForceRenderingOff, 0)` directly, and the checker must flag it.
  - Marker: `SUPPRESSION_ORDER_PASS paths=7 reveals=<n> negative=tripped`.

### 4.3 Performance gates

- **CPU consumer microbenchmark:** `tests/perf/RefactorConsumerPerf.cs`, run on demand through `Invoke-Bridge.ps1 -Snippet … -Baseline …`.
  - Both DLLs, 20,000 lanes, a deterministic 5% lane change rate per consume, 2,000 consumes per run, 9 interleaved old/new runs.
  - Pass: the current median per-consume time is at most 1.05× the baseline median.
  - `GC.CollectionCount(0)` is unchanged across the steady-state loop, and `Profiler.GetMonoUsedSizeLong()` does not grow after a pre-loop `GC.Collect()` (unverified as a precise allocation probe; see §6).
  - Runs after WP0.4, each of WP2.3a–WP2.3e, WP2.4, WP2.5, WP2.6, WP2.7, WP3.1 and WP4.2. Record the baseline at M0.
- **Editor-hosted raid capture** at M0 (baseline DLL), M3 and M4. Same map, pose and settings snapshot. Use `tests/measurement/LoadMeasurementPlugin.cs` → `RunMeasurementCapture.cs` (25 s, 5 s warmup), then `python tests/analysis/AnalyzeRuntimeMetrics.py`.
  - Pass: core envelope (Prepare+Consume+Callback+OtherCamera) median within +5% and p99 within +10% of baseline; `profilerAllocatedBytes` median not above baseline.
  - The baseline arm loads `@@BASELINE_DLL@@` (change `LoadMeasurementPlugin.cs:11` from `@@BIN@@/FuckThisCulling.dll` to `@@BASELINE_DLL@@`; `Invoke-Bridge` already defaults it to the current DLL).
  - Measurement snippets resolve the five entry points (load, mode switch, start/stop measurement, engine access) through a kit function `KitPluginApi(Assembly)` that probes the new names first, then the `aac2d6a` names.
- **Final user acceptance** (in-game, after M4 install): one matched A/D Actions benchmark on the user's usual map and pose with the `aac2d6a` build and the refactored build. Compare D-arm frame-time median and p99. The refactored build must be within run-to-run noise of the baseline (the same arm-to-arm spread the matched schedule reports). Read `LogOutput.log` afterwards for new warnings or errors.

### 4.4 Lifecycle checks (Editor-hosted raid, after WP1.2, WP2.7 and M4)

1. Start a raid with Enable on: Hi-Z activates at the countdown and the `Hi-Z activation:` line appears once.
2. Toggle Enable off then on mid-raid: no warnings; renderer census `isVisible` counts after the off-toggle equal the pre-activation census.
3. Force a validation failure (`Visibility/FlipDepthYForTesting` toggle): the restore path runs and no renderer stays `forceRenderingOff`.
4. Exit the raid: the gate restores and no Harmony owner with this GUID prefix remains except `NativeCullingManager`'s.

## 5. End-state criteria (objective, checked at M4)

1. `grep -rn "partial class\|partial struct" src/` returns only the four `VisibilityDeltaCache*.cs` files.
2. No type `Entry` exists. No class declares per-slot state for a slot concept it does not own (§2.2 table is authoritative).
3. No source file exceeds 800 lines, and no type has more than 40 instance fields.
4. `grep -rnE "^\s+internal\s+(?!const|static readonly|readonly)[\w<>\[\], ]+\s+\w+\s*(=|;)" src/FuckThisCulling` (PCRE) returns no mutable `internal` fields. Counters are get-only properties. Exempt: `Engine/PcIntegration/ShadowLodState.cs`, `ShadowGroupState.cs`, `DisabledLodGroup.cs` (passive records, rule 2) and `Engine/Changes/` (`VisibilityDeltaCache`, unchanged per §1.3).
   **Owner amendment (2026-11-03) to criteria 3 and 4.**
   - Criterion 4 and the 40-field cap also exempt *passive record types*: structs or classes with no behavior beyond trivial accessors, whose fields only their owning component writes. Examples are the per-slot table records (`CandidateTable.Proof`, `HideQueue.Hide`, `RendererRegistry.Record`, `SuppressionLedger.Claim`), `QuerySlot`, and the diagnostics/benchmark row and timing records. Real cross-class mutable state is still converted: component counters become get-only properties, as do `QueryPipeline`'s `Submitted`/`BusyDrops`/`ReadbackErrors` and similar fields that another class writes or a reader could write.
   - Criterion 3 exempts `Settings/PluginSettings.cs`, a flat bind list where a split would rewrite every `settings.X` call site. `PcGeometryGate.cs` is split along its existing seams (snapshot, handoff, restore) under the restore-order invariants. `SlotLifecycle`, `ResultConsumer`, `DisabledLodController`, `PcRetainedDetails` and the root are split as well.
4b. No owned mutable storage escapes through read APIs. Both greps return nothing outside the criterion-4 exemptions and the four `PcGeometryGate` lists `Owned`, `Proxies`, `ShadowGroups` and `ShadowLods`, which are unchanged by this refactor:
   - `grep -rnE "(internal|public)[^(=;]*(\[\]|List<|HashSet<|Dictionary<|Queue<|DenseSlotSet|SlotFifo)[^(=;]*\{\s*get" src/FuckThisCulling/Engine src/FuckThisCulling/PerfectCulling`
   - `grep -rnE "internal\s+readonly\s+[\w<>, ]*(\[\]|List<|HashSet<|Dictionary<|Queue<)" src/FuckThisCulling/Engine src/FuckThisCulling/PerfectCulling`

   Every non-private method in those folders whose return type is an array or collection either allocates or fills a caller-provided buffer; checked by reviewing `grep -rnE "^\s*(internal|public)\s+[\w<>, ]*(\[\]|List<|HashSet<|Dictionary<|Queue<)\s+\w+\(" src/FuckThisCulling/Engine src/FuckThisCulling/PerfectCulling`.
4c. Writes to the fields of `ShadowLodState`, `ShadowGroupState` and `DisabledLodGroup` come only from these files (checked at M4 by grep of `.field =`, `+=`, `-=`, `++`, `--` and object initializers; LSP find-references remains the stricter check, because the grep does not see `ref`/`out` arguments):
   - every `DisabledLodGroup` field: `DisabledLodController.cs`, `LodGroupResolver.cs` and `LodGroupSwitch.cs` (the LOD split gave the resolver the group fields it builds and the switch the queue and disable state);
   - `ShadowLodState.lodGroup`: `DisabledLodController.cs` and `LodGroupResolver.cs`;
   - every other `ShadowLodState` field and every `ShadowGroupState` field: `ShadowProxyController.cs`.

   Construction-time object initializers count as writes by the constructing file (`LodGroupResolver.cs` constructs `DisabledLodGroup`; `ShadowProxyController.cs` constructs the shadow records). `LodMembership.cs` and `LodGroupCensus.cs` only read.
5. `grep -rnE "\.(enabled|forceRenderingOff|shadowCastingMode)\s*=" src/FuckThisCulling/Engine` matches, for `Renderer` writes, only `RendererSuppression.cs` and `ShadowProxyController.cs`. `LODGroup` `.enabled =` writes match only `LodGroupSwitch.cs` (the engine's two writes: release and apply) and `PerfectCulling/PcLodGroupOwnership.cs`; `DisabledLodController.cs` also matches the grep, but only through the doc comment `LODGroup.enabled=false`, not a write. Every matched `Renderer`/`LODGroup` write, in these files and in `PerfectCulling/`, is followed on the next statement by `NativeWriteTrace.Record`.
   - **Out of scope:** `Behaviour.enabled` writes on Perfect Culling cameras and samplers (`PerfectCulling/PcRestore.cs`, `PerfectCulling/PcNativeDrain.cs`). They restore or pause PC's own writer components, are not `Renderer`/`LODGroup` flags, and carry no `Record`.
6. No engine file references `Plugin`. `grep -rn "_host\.\w*?\.Value\|?? SettingDefaults" src/` is empty.
7. No production comment or code mentions reflection-built or uninitialized objects. No `GetUninitializedObject(...VisibilityEngine...)` remains in `tests/` outside the frozen baseline block of `RefactorEquivalenceFixture`.
8. The component dependency graph matches §2.3. Check: for each engine file, its referenced engine types (LSP references or `using`-free type names) are within the allowed set. No component constructor takes `EngineCore`, `VisibilityEngine` or `HiZController`. Amended at M4: the comparison and the "Accepted edges" list in §2.3 are the allowed set, and the flagged edges are listed there.
9. `Plugin.cs` is under 250 lines. `HiZController` is the only writer of `Mode` and of `EnableHiZCulling.Value` (grep `\.Value = ` on that entry).
10. All gates in §4 pass at M4, including the user's matched A/D acceptance.
11. `grep -rn "SuppressionLedger.Writer\|GateHoldTable.Writer" src/` matches only `RendererSuppression.cs` and `GateHoldTracker.cs` (one `private readonly` field each, plus the constructor parameter and doc crefs). `EngineCore.cs` holds each writer only as an `out var` local and never names the type, so it does not match. `grep -rn "SuppressionLedger.Create\|GateHoldTable.Create" src/` returns exactly one call each, in `EngineCore.cs` (ignoring doc crefs).
   - **Phase 2 deviation:** the nested `Writer` constructors are `internal`, not `private`, because C# does not let the enclosing type call a nested type's private constructor. The private `SuppressionLedger` and `GateHoldTable` constructors make `Create` the only factory, and each `Writer` constructor throws when a writer was already issued (`_writerIssued`), so the one-writer rule is a run-time check, not a compile-time guarantee (WP2.3c; see the Phase 2 notes).
12. §2.6 matches the code. Every deferred slot structure has a row, and `SlotLifecycle.Invalidate` follows the §2.5 order.

## 6. Critical files and anchors

- `src/FuckThisCulling/Engine/VisibilityEngine.cs`: `Restore` (897), `RestoreAll` (989), `Hide` (1263), `ConsumeData` (1541), `RecordQueryCommands` (2073), `Dispose` (2178). These are the verbatim-order sources for §2.5.
- `src/FuckThisCulling/Engine/Coverage/VisibilityEngine.CoverageRegistry.cs`: `InvalidateEntry` (508-531) is the purge order for `SlotLifecycle.Invalidate`; `AddPreparedCandidate` reuse (131-141); `InitializeCoverageSteps` capture block (200-218) and partition swap (226-238).
- `src/FuckThisCulling/Engine/Coverage/VisibilityEngine.ColdRecovery.cs:30-104`: `AuditLaneFor`/`QualifiesForColdRecovery`/`SyncAuditLane`, the derived projection that becomes `AuditLanes`.
- `tests/fixtures/DisabledLodCpuFixture.cs`: the broadest engine field-init block; the source for `KitEngine` and the frozen baseline block.
- `scripts/Invoke-Bridge.ps1:33-45`: the placeholder substitution where `@@FIXTURE_KIT@@` is added. `Invoke-Bridge.ps1:31` defaults `@@BASELINE_DLL@@` to the current DLL, which is why WP0.3 checks the baseline receipt.
- `src/FuckThisCulling/Plugin.cs:478-800`: handoff finish, `SetMode`, `Reset`, `ReturnToVanilla`. The teardown order moves into `HiZController` unchanged.

## 7. Assumptions and contingencies

- **Version.** The refactor does not change `<Version>` (0.4.0). The user picks the release version afterwards. Intermediate builds are distinguished by tree hash.
- **Baseline.** `aac2d6a` is the behavioral reference. If a functional fix (e.g. kata `qehv`, `d3qa`) lands on `main` mid-refactor, rebuild the baseline from the fix commit and continue. Never fold fixes into a refactor WP.
- **Edit-mode `ConfigFile`.** If `KitSettings` cannot construct a `ConfigFile` in Edit mode after `Paths.SetExecutablePath`, keep the null-tolerant reads for this phase. In that case `KitSettings` fills uninitialized `ConfigEntry<T>` objects with `_typedValue` from `SettingDefaults`, and end-state criterion 6 is relaxed to "fallbacks only inside `PluginSettings` accessors".
- **Fake host.** If `DispatchProxy` is unavailable to snippets, use the `TestHost` fallback in WP0.2, a sealed class with settable fields. `TestHost` (if used) and `NativeWriteTrace` are the only test-support types allowed in production.
- **Allocation probe.** If `Profiler.GetMonoUsedSizeLong()` proves too noisy, use the `RuntimeMetrics` `profilerAllocatedBytes` column from the Editor-hosted capture as the allocation gate.
- **Perf gate failure.** If a WP fails the 1.05× gate, the implementer inspects the hot loop the WP touched (array access versus former field access in `ConsumeData`/pump) and applies batching inside the owning component (e.g. `CandidateTable` returning several flags in one call). Never move state back to a shared record. If the gate still fails, stop and report the measured numbers.
- **Write-trace seam.** `NativeWriteTrace` (WP0.4) is production code. The review proposed it, and no non-invasive observation exists (no setter callbacks; Harmony on Unity extern setters is unproven here). If the owner rejects any production seam, the fallback is: drop WP0.4's production part, and have `SuppressionOrderFixture` assert only the post-path states plus the existing counters. Then §4.2 must also say that order is not observed.
- **Confirmation-queue ordering.** The confirmation-queue head-only `break` (it assumes non-decreasing deadlines) is not a slot-identity issue. This plan does not cover it.

## 8. Review amendments record

A review raised six points against the original plan. All six hold against the code; point 3 is broader than reported, because two of the listed "start-captured" values are re-captured or live. Verdicts and the evidence behind each amendment:

1. **Unequal-hash rule: remove.** `Directory.Build.props` sets `<Deterministic>true</Deterministic>` without `PathMap`/`ContinuousIntegrationBuild`. Builds from `artifacts/baseline/src` and from the repo root therefore differ only in embedded paths. The rule either passes on path noise or rejects a legitimate identical build. `scripts/Invoke-Bridge.ps1:31` silently defaults `@@BASELINE_DLL@@` to the current DLL, so the real hazard is "baseline is not the frozen build". A receipt check catches that.
2. **Order observation: needs a seam.** Unity has no callback on `Renderer.enabled`/`forceRenderingOff`/`shadowCastingMode` or `LODGroup.enabled` writes. No existing trace records native writes: `ChurnTrace` records classification flips, and `StateWrites`/`ShadowLodWrites` are counts. Harmony does not patch these setters anywhere in the repo, and they are extern icalls. The fix is a synchronous, null-by-default write-trace sink. A sink called at the moment of a member reveal can read `LODGroup.enabled` right then, which is the exact invariant.
3. **`private readonly` captures: wrong in two ways.** C# allows `readonly` assignment only in constructors and initializers. Also, the capture sites are not single-shot:
   - `_depthMapping` is set at `VisibilityEngine.cs:267` (ctor), `:786` (`Commit`) and `:1369` (`SyncDepthMapping`, which restores on a live change).
   - `CaptureShadowPolicy()` runs at `:320` and `:680`.
   - Box settings are captured in the staged `InitializeCoverageSteps` (`CoverageRegistry.cs:200-218`). Before that point, `MakeBox` reads live values (`:448-453`, `_boxSettingsCaptured`).
   - `InitializeAuditLanes` also runs lazily (`ColdRecovery.cs:139-140`, `CoverageRegistry.cs:741-742`).
4. **Slot identity: valid.** Reuse pops `_freeDynamicEntries` and bumps `version` (`CoverageRegistry.cs:131-141`). Today's safety comes from three mechanisms:
   - a synchronous purge in `InvalidateEntry` (`CoverageRegistry.cs:508-531`);
   - stamps on pending hides, the behind queue and GPU packets;
   - state revalidation for the unpurged lists `_expiredRequeue`, PC-follow overflow and the handoff journal.

   Splitting `InvalidateEntry`'s fan-out across components is the main way the refactor could introduce a stale-slot bug. The amendment pins each mechanism and adds reuse to the differential script. Adding new stamp checks where a purge already guarantees safety would change hot-path cost and mix a behavior change into a refactor, so the amendment preserves mechanisms rather than adding checks.
5. **WP2.3 is too large: split it.** It also has an ordering defect. `GateHoldTracker` depends on `DisabledLodController` (§2.3), which does not exist until WP2.4, and components may not call the engine (§3 Phase 2 preamble). So `GateHoldTracker` moves to WP2.4.
6. **Leaky read APIs: valid.** `Eligible/InFrustum/Suppressed/AlreadyDisabled` are `internal readonly int[]` (`VisibilityEngine.cs:164-167`). `ShadowLodState` and `DisabledLodGroup` are mutable records shared by reference across both LOD and shadow code (`DisabledLods.cs:17-25`, `ShadowLods.cs:16-31`). A `Writer` with a private constructor guarantees one instance per table, but not who holds it.
