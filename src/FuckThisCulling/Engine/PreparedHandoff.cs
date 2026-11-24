using System;
using System.Collections;
using System.Collections.Generic;
using EFT.Interactive;
using FuckThisCulling.PerfectCulling;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

/// <summary>
/// The staged steps of the engine's preparation and Perfect Culling handoff, each a resumable iterator that does one item of work per resume: the runtime build
/// (<see cref="PrepareRuntime"/>), the coverage initialization, the renderer snapshot, the owner-mutation absorption, the seed reconciliation, the PC membership and
/// shadow-topology refresh and the camera replacement. <see cref="StartupPreparation"/> and <see cref="TopologyRefresh"/> drive them through the engine root.
/// </summary>
/// <remarks>
/// The step order is the order of the handoff (see "Transition contracts" in the architecture notes); the drivers own the sequence, this class owns each step.
/// The root keeps every flag and every publication these steps depend on (the preparing and committed phases, the prepared camera, the failed flag, the delta cache,
/// the coverage lifecycle, the callback subscriptions): the steps read and write them only through <see cref="RootSeams"/>, at the positions the monolithic code did.
/// </remarks>
internal sealed class PreparedHandoff
{
    #region Seams

    /// <summary>The engine-root state and operations the steps need. Built once by the root constructor; no member allocates per call.</summary>
    internal readonly struct RootSeams
    {
        /// <summary>Whether the staged engine is still being prepared (no handoff has committed it).</summary>
        internal readonly Func<bool> Preparing;
        /// <summary>Whether the handoff has begun: partial seeding owns native flags and is synchronously disposable.</summary>
        internal readonly Func<bool> Committed;
        /// <summary>The engine's full restore.</summary>
        internal readonly Action RestoreAll;
        /// <summary>Discards the pending GPU results and the retained packet.</summary>
        internal readonly Action DiscardPendingResults;
        /// <summary>Replaces the prepared gameplay camera.</summary>
        internal readonly Action<Camera> SetCamera;
        /// <summary>Clears the failed flag after a camera replacement rebuilt the engine's GPU state.</summary>
        internal readonly Action ClearInvalid;
        /// <summary>The pre-mutation hook of the coverage lifecycle (restores before the owner changes).</summary>
        internal readonly Action<Component, bool> BeforeOwnerMutation;
        /// <summary>The post-mutation hook of the coverage lifecycle (rediscovers after the owner changed).</summary>
        internal readonly Action<Component, bool> AfterOwnerMutation;
        /// <summary>Walks a transform's subtree and registers what it finds (the blocked flag inherits a player-subtree veto).</summary>
        internal readonly Action<Transform, bool> Walk;
        /// <summary>Creates the engine's coverage lifecycle when no handoff hooks exist.</summary>
        internal readonly Action CreateCoverageLifecycle;
        /// <summary>The per-slot storage allocation (registry seal, tables, delta cache), one slice per resume.</summary>
        internal readonly Func<int, IEnumerator> AllocateStorage;

        /// <summary>Creates the seams; the parameters follow the field order.</summary>
        internal RootSeams(Func<bool> preparing, Func<bool> committed, Action restoreAll, Action discardPendingResults, Action<Camera> setCamera, Action clearInvalid,
            Action<Component, bool> beforeOwnerMutation, Action<Component, bool> afterOwnerMutation, Action<Transform, bool> walk, Action createCoverageLifecycle,
            Func<int, IEnumerator> allocateStorage)
        {
            Preparing = preparing;
            Committed = committed;
            RestoreAll = restoreAll;
            DiscardPendingResults = discardPendingResults;
            SetCamera = setCamera;
            ClearInvalid = clearInvalid;
            BeforeOwnerMutation = beforeOwnerMutation;
            AfterOwnerMutation = afterOwnerMutation;
            Walk = walk;
            CreateCoverageLifecycle = createCoverageLifecycle;
            AllocateStorage = allocateStorage;
        }
    }

    #endregion

    #region State

    private readonly IEngineHost _host;
    private readonly PluginSettings _settings;
    private readonly PcGeometryGate _pc;
    private readonly QueryPipeline _pipeline;
    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    private readonly SlotLifecycle _lifecycle;
    private readonly ShadowProxyController _shadows;
    private readonly DisabledLodController _disabledLods;
    private readonly CoverageAudit _audit;
    private readonly AuditLanes _auditLanes;
    private readonly ConfirmationPolicy _confirmation;
    private readonly RootSeams _seams;

    #endregion

    /// <summary>Creates the steps over the engine's components.</summary>
    /// <param name="host">The plugin layer; its mode decides whether shadow policy and coverage capture run.</param>
    /// <param name="settings">The plugin settings the storage capacity and the coverage capture read.</param>
    /// <param name="pc">The Perfect Culling gate whose renderers, proxies and baselines the steps snapshot and reconcile.</param>
    /// <param name="pipeline">The GPU producer built by the GPU phase of <see cref="PrepareRuntime"/> and rebuilt by a camera replacement.</param>
    /// <param name="registry">The renderer registry candidates are registered in.</param>
    /// <param name="boxes">The query boxes the coverage capture and the box rebuild write.</param>
    /// <param name="lifecycle">The slot lifecycle that registers, reconciles and invalidates slots.</param>
    /// <param name="shadows">The shadow policy whose topology the steps rebuild and finalize.</param>
    /// <param name="disabledLods">The disabled-LOD controller that defers resolution while the shadow topology is rebuilt.</param>
    /// <param name="audit">The background audit whose lanes the audit phase initializes.</param>
    /// <param name="auditLanes">The audit lanes whose staged slots follow the registry's static-before-dynamic partition.</param>
    /// <param name="confirmation">The admission policy reset by a camera replacement.</param>
    /// <param name="seams">The engine-root state and operations the steps need.</param>
    internal PreparedHandoff(IEngineHost host, PluginSettings settings, PcGeometryGate pc, QueryPipeline pipeline, RendererRegistry registry, QueryBoxes boxes,
        SlotLifecycle lifecycle, ShadowProxyController shadows, DisabledLodController disabledLods, CoverageAudit audit, AuditLanes auditLanes,
        ConfirmationPolicy confirmation, RootSeams seams)
    {
        _host = host;
        _settings = settings;
        _pc = pc;
        _pipeline = pipeline;
        _registry = registry;
        _boxes = boxes;
        _lifecycle = lifecycle;
        _shadows = shadows;
        _disabledLods = disabledLods;
        _audit = audit;
        _auditLanes = auditLanes;
        _confirmation = confirmation;
        _seams = seams;
    }

    #region Runtime build

    /// <summary>
    /// Builds the staged engine's runtime: the ambient layers, the candidates, the coverage initialization, the storage, the shadow topology, the audit lanes and the
    /// GPU resources, one slice per resume.
    /// </summary>
    /// <param name="preparation">The preparation that discovered the candidates and records the phase.</param>
    /// <param name="engine">The engine the preparation registers its candidates with.</param>
    internal IEnumerator PrepareRuntime(StartupPreparation preparation, VisibilityEngine engine)
    {
        preparation.SetPhase("Ambient");
        var ambients = Resources.FindObjectsOfTypeAll<AmbientLight>();
        yield return null;
        foreach (var ambient in ambients)
        {
            if (PcGeometryGate.SceneObject(ambient))
                _registry.ReserveLayers(ambient.CullingMask);
            yield return null;
        }
        preparation.SetPhase("Candidates");
        var consume = preparation.ConsumeSteps(engine);
        while (consume.MoveNext())
            yield return null;
        preparation.SetPhase("Coverage");
        var coverage = InitializeCoverageSteps(true);
        while (coverage.MoveNext())
            yield return null;
        _shadows.CaptureShadowPolicy(_host.Mode, _seams.Preparing());
        if (_registry.Count == 0)
            throw new InvalidOperationException("No loaded map renderer registry; wait for raid start");
        preparation.SetPhase("Storage");
        int capacity = _registry.Count + _settings.DynamicReserve.Value;
        var storage = _seams.AllocateStorage(capacity);
        while (storage.MoveNext())
            yield return null;
        preparation.SetPhase("ShadowTopology");
        yield return null; // Publish even an empty shadow topology as a cancellable phase.
        var shadows = PrepareShadowLods();
        while (shadows.MoveNext())
            yield return null;
        preparation.SetPhase("Audit");
        _audit.InitializeLanes();
        yield return null;
        preparation.SetPhase("GPU");
        _pipeline.AllocateBounds(capacity);
        yield return null;
        _pipeline.AllocateAxes(capacity);
        yield return null;
        _pipeline.AllocateHeldMask();
        yield return null;
        _pipeline.AllocateInfo();
        yield return null;
        _pipeline.AllocateChangeScan(capacity);
        yield return null;
        var ring = _pipeline.AllocateRingSteps();
        while (ring.MoveNext())
            yield return null;
        var hierarchy = _pipeline.PrepareCameraHierarchySteps();
        while (hierarchy.MoveNext())
            yield return null;
        _pipeline.CheckHierarchyCapacity();
        _pipeline.ResolveKernels();
        yield return null;
        _pipeline.CreateTiming();
        _pipeline.CreateCommands();
    }

    /// <summary>
    /// Replaces the prepared gameplay camera. The registry, the bounds buffers and the ownership survive: an active engine restores, discards its results and rebuilds
    /// every box under the new layout, a staged one only rebuilds the camera-dependent GPU state.
    /// </summary>
    /// <param name="gameplay">The new gameplay camera.</param>
    /// <exception cref="InvalidOperationException">The camera is not a perspective deferred camera.</exception>
    internal IEnumerator RefreshPreparedCameraSteps(Camera gameplay)
    {
        if (gameplay == null || gameplay.orthographic || gameplay.actualRenderingPath != RenderingPath.DeferredShading)
            throw new InvalidOperationException("Perspective deferred FPS camera required");
        // Registry, bounds buffers and ownership survive a camera replacement.
        bool active = !_seams.Preparing();
        if (active)
        {
            _seams.RestoreAll();
            _seams.DiscardPendingResults();
            _pipeline.WaitBusyReadbacks();
            _pipeline.DetachCameraCommands();
        }
        // Loading/handoff has never dispatched queries or attached camera commands.
        _seams.SetCamera(gameplay);
        _pipeline.SetLayout(gameplay.pixelWidth, gameplay.pixelHeight, gameplay.cullingMask);
        _pipeline.ResetActorMaskForCamera();
        _boxes.RefreshDetailOutputSize(_pipeline.DetailDisplaySize());
        _pipeline.ResetHierarchy();
        var work = _pipeline.PrepareCameraHierarchySteps();
        while (work.MoveNext())
            yield return null;
        _pipeline.CheckHierarchyCapacity();
        _pipeline.CreateTiming();
        if (active)
        {
            _seams.ClearInvalid();
            _confirmation.ResetClassification();
            for (int i = 0; i < _registry.Count; i++)
            {
                if (_registry.IsRetired(i))
                    continue;
                if (_boxes.Valid(i) == 1)
                    _registry.RemoveEligible(_registry.Kind(i));
                _boxes.Set(i, _lifecycle.MakeBox(i, _registry.RawBounds(i)));
                if (_boxes.Valid(i) == 1)
                    _registry.AddEligible(_registry.Kind(i));
                _lifecycle.MarkBoundsDirty(i);
                yield return null;
            }
            _pipeline.AttachCameraCommands();
        }
    }

    #endregion

    #region Coverage initialization

    /// <summary>
    /// Captures the coverage settings, optionally walks the loot, then partitions the staged slots static before dynamic and indexes them, one swap or slot per resume.
    /// </summary>
    /// <param name="prepared">True when the preparation already discovered the candidates; false walks the loaded loot here.</param>
    internal IEnumerator InitializeCoverageSteps(bool prepared)
    {
        _boxes.Capture(QueryBoxes.CoverageCapture.Capture(_settings, _host.Mode, _seams.Preparing(), _pipeline.DetailDisplaySize()));
        _lifecycle.CaptureNativeGlass();
        if (!prepared && (_seams.Preparing() || _host.Mode == TestMode.D) && _settings.CullLoot.Value)
        {
            foreach (var loot in Resources.FindObjectsOfTypeAll<LootItem>())
            {
                if (PcGeometryGate.SceneObject(loot) && loot.gameObject.activeInHierarchy && loot.GetComponentInParent<EFT.Player>(true) == null)
                    _seams.Walk(loot.transform, false);
            }
        }
        // Match the original static-before-dynamic ordering without sorting,
        // allocating a second registry or making an unbudgeted bulk copy.
        int left = 0;
        int right = _registry.Count - 1;
        while (left < right)
        {
            if (!_registry.IsDynamic(left))
            {
                left++;
            }
            else if (_registry.IsDynamic(right))
            {
                right--;
            }
            else
            {
                _registry.Swap(left, right);
                _auditLanes.SwapStaged(left, right);
                left++;
                right--;
            }
            yield return null;
        }
        for (int i = 0; i < _registry.Count; i++)
        {
            if (_registry.IndexStaged(i))
                _lifecycle.SyncCoverageAudit(i);
            yield return null;
        }
        _registry.Open();
        if (!_seams.Preparing() && _host.Mode == TestMode.D)
            _seams.CreateCoverageLifecycle();
    }

    /// <summary>Registers one discovered candidate, unless its renderer is already scanned.</summary>
    /// <param name="renderer">The candidate's renderer.</param>
    /// <param name="filter">The renderer's mesh filter.</param>
    /// <param name="materials">The renderer's shared materials; read during the call only.</param>
    internal void AddCandidate(MeshRenderer renderer, MeshFilter filter, IReadOnlyList<Material> materials)
    {
        if (_registry.IsScanned(renderer))
            return;
        _lifecycle.AddPreparedCandidate(new RendererRegistry.Candidate(renderer, filter, materials, PreparationWalker.AncestorContext.Above(renderer.transform).ToOwners()), true);
    }

    #endregion

    #region Handoff steps

    /// <summary>Captures every registered renderer's native baseline in the gate, then the shadow policy's handoff baselines.</summary>
    internal IEnumerator SnapshotRendererSteps()
    {
        for (int i = 0; i < _registry.Count; i++)
        {
            _pc.CaptureRendererBaseline(_registry.Renderer(i));
            yield return null;
        }
        var baselines = _shadows.CaptureHandoffBaselines();
        while (baselines.MoveNext())
            yield return null;
    }

    /// <summary>
    /// Absorbs the owner mutations journaled during the handoff: renderers marked dirty, owners that retired restored, and newly spawned owners rediscovered with a
    /// resumable local walk. Mutations arriving after this finite snapshot are serviced by the active owner queue.
    /// </summary>
    /// <param name="hooks">The handoff journal.</param>
    /// <param name="engine">The engine the local walks register their candidates with.</param>
    internal IEnumerator AbsorbPreparedMutationsSteps(CoverageLifecycle hooks, VisibilityEngine engine)
    {
        var owners = new List<Component>();
        var renderers = new List<MeshRenderer>();
        hooks.DrainChanged(owners, renderers);
        foreach (var renderer in renderers)
        {
            if (!ReferenceEquals(renderer, null) && _registry.TryGetSlot(renderer, out int index))
            {
                _lifecycle.MarkHandoffDirty(index);
                hooks.NoteRevalidated();
            }
            yield return null;
        }
        foreach (var owner in owners)
        {
            if (owner == null)
            {
                yield return null;
                continue;
            }
            if (hooks.Retiring(owner))
            {
                _seams.BeforeOwnerMutation(owner, true);
                yield return null;
                continue;
            }
            // Keep a resumable local walk: newly spawned loot need not have existed
            // in the original map/loot snapshot. Never traverse player equipment.
            if (PcGeometryGate.SceneObject(owner) && owner.GetComponentInParent<EFT.Player>(true) == null)
            {
                var additions = new StartupPreparation();
                try
                {
                    additions.AddRoot(owner.transform, false);
                    while (!additions.Complete)
                    {
                        additions.Advance(0);
                        yield return null;
                    }
                    var consume = additions.ConsumeSteps(engine);
                    while (consume.MoveNext())
                        yield return null;
                }
                finally
                {
                    additions.Cancel();
                }
            }
            // Mutations arriving after this finite snapshot are serviced by the
            // existing active owner queue, not a startup quiescence requirement.
            _seams.AfterOwnerMutation(owner, true);
            yield return null;
        }
    }

    /// <summary>Reconciles the registered slots with the seed the gate captured: only the dirty ones, or every slot.</summary>
    /// <param name="dirtyOnly">True to reconcile only the slots marked dirty during the handoff.</param>
    internal IEnumerator ReconcileSeedSteps(bool dirtyOnly)
    {
        _disabledLods.BeginShadowTopology();
        _lifecycle.CaptureNativeGlass();
        _shadows.CaptureShadowPolicy(_host.Mode, _seams.Preparing());
        if (dirtyOnly)
        {
            int remaining = _lifecycle.HandoffDirtyCount;
            while (remaining-- > 0)
            {
                _lifecycle.ReconcileNextDirty();
                yield return null;
            }
        }
        else
        {
            for (int i = 0; i < _registry.Count; i++)
            {
                _lifecycle.ReconcileSeedEntry(i);
                yield return null;
            }
        }
    }

    /// <summary>
    /// Rebuilds the PC membership after a gate topology change: clears the shadow topology, registers the gate's owned renderers the registry has not scanned, updates
    /// each slot's PC and proxy flags (rebuilding the box of an active slot), then prepares the shadow LODs.
    /// </summary>
    internal IEnumerator RefreshPcMembershipSteps()
    {
        _disabledLods.BeginShadowTopology();
        if (_seams.Committed())
            _seams.RestoreAll();
        _shadows.ResetTopology();
        foreach (int clearSlot in _registry.Slots())
        {
            _shadows.ClearSlot(clearSlot);
            yield return null;
        }
        foreach (var renderer in _pc.Owned)
        {
            if (renderer is MeshRenderer mesh && mesh != null && !_registry.IsScanned(mesh) && mesh.GetComponentInParent<EFT.Player>(true) == null)
            {
                var filter = mesh.GetComponent<MeshFilter>();
                var materials = CoverageClassifier.ReadMaterials(mesh);
                if (filter != null && filter.sharedMesh != null && PreparationWalker.ValidMaterials(materials) && mesh.shadowCastingMode != ShadowCastingMode.ShadowsOnly)
                    AddCandidate(mesh, filter, materials);
            }
            yield return null;
        }
        for (int i = 0; i < _registry.Count; i++)
        {
            var entryRenderer = _registry.Renderer(i);
            bool ownedNow = _pc.Owned.Contains(entryRenderer);
            bool proxyNow = _pc.Proxies.Contains(entryRenderer);
            if (_registry.IsPc(i) != ownedNow || _registry.IsProxy(i) != proxyNow)
            {
                _registry.SetPcMembership(i, ownedNow, proxyNow);
                _lifecycle.MarkHandoffDirty(i);
                if (_seams.Committed())
                {
                    _lifecycle.Invalidate(i);
                    if (_boxes.Valid(i) == 1)
                        _registry.RemoveEligible(_registry.Kind(i));
                    _boxes.Set(i, _lifecycle.MakeBox(i, _registry.RawBounds(i)));
                    if (_boxes.Valid(i) == 1)
                        _registry.AddEligible(_registry.Kind(i));
                    _lifecycle.MarkBoundsDirty(i);
                }
            }
            yield return null;
        }
        var work = PrepareShadowLods();
        while (work.MoveNext())
            yield return null;
    }

    /// <summary>The shadow policy's finalize steps; closes the shadow-topology phase.</summary>
    internal IEnumerator ShadowFinalizeSteps() => _shadows.FinalizeSteps();

    /// <summary>Runs <see cref="ShadowFinalizeSteps"/> to completion in one call.</summary>
    internal void ShadowFinalize()
    {
        var work = _shadows.FinalizeSteps();
        while (work.MoveNext())
        { }
    }

    #endregion

    #region Shadow policy glue

    /// <summary>Hands a discovered shadows-only renderer to the shadow policy as a sibling proxy candidate; only the initial map walk adopts them.</summary>
    /// <remarks>
    /// The shadow policy's engine-side glue: the state and the shadow renderer writes live in <see cref="ShadowProxyController"/>. What stays in this region reads engine
    /// state the controller must not reference (the preparation flags and the camera mask).
    /// </remarks>
    /// <param name="renderer">The shadows-only renderer.</param>
    internal void CollectSiblingShadowProxy(MeshRenderer renderer)
    {
        if (!_seams.Preparing() && _host.Mode != TestMode.D)
            return;
        _shadows.CollectSibling(renderer, _pipeline.Mask);
    }

    /// <summary>Prepares the shadow LODs in one call, after all raw bounds and inherited startup hides have been seeded.</summary>
    internal void InitializeShadowLods()
    {
        var work = PrepareShadowLods();
        while (work.MoveNext())
        { }
    }

    /// <summary>Prepares the shadow LODs one slice per resume; nothing when the engine is neither preparing nor in mode D.</summary>
    internal IEnumerator PrepareShadowLods()
    {
        if (!_seams.Preparing() && _host.Mode != TestMode.D)
            yield break;
        var work = _shadows.Prepare();
        while (work.MoveNext())
            yield return null;
    }

    #endregion
}
