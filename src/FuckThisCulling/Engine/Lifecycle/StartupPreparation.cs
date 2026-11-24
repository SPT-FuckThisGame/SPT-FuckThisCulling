using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using EFT.Interactive;
using FuckThisCulling.PerfectCulling;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FuckThisCulling.Engine;

// Main-thread preparation never changes renderer flags or global PC gates.
// Unity discovery calls and individual Harmony/GPU operations are indivisible;
// traversal, topology processing, entries and installation yield between items.
/// <summary>
/// The startup preparation state machine: the phase cursor, the staged engine build and the handoff cursors. Discovery is <see cref="PreparationWalker"/>'s,
/// timings are <see cref="PreparationTimings"/>'s; this type owns only the order of the work and its cancellation.
/// <para>
/// Terminal states: <see cref="Committed"/> means the staged engine was published and now owns the hooks; <see cref="Cancelled"/> means every staged
/// resource was released and nothing was published. Both release the preparation's own state; exactly one of them is set by a normal ending.
/// </para>
/// The parameterless constructor is the map-only walker used for late additions: it has no host, camera or gate and ends in <see cref="Consume"/>.
/// </summary>
internal sealed class StartupPreparation
{
    private readonly PreparationWalker _walker = new();
    private readonly PreparationTimings _timings = new();
    private readonly IEngineHost _host;
    private readonly PluginSettings _settings;
    private readonly RaidState _raid;
    private readonly BundleAssets _assets;
    private readonly StartupTimeline _timeline;
    private readonly PcGeometryGate _gate;
    private CoverageLifecycle _hooks;
    private VisibilityEngine _staged;
    private IEnumerator _runtimeWork;
    private IEnumerator _lootWork;
    private bool _runtimeDone;
    private bool _lootScanned;
    private int _ownerGeneration;
    private IEnumerator _handoffWork;
    private bool _handoffReady;
    // Snapshot of the registration total taken when the staged engine finished building; the engine reports it at commit.
    private double _registrationMs;

    #region Construction and state

    /// <summary>Creates the map-only preparation: discovery and <see cref="Consume"/> only, no engine, gate or camera.</summary>
    internal StartupPreparation() { }

    /// <summary>Creates the full startup preparation that builds a staged engine and hands it off.</summary>
    internal StartupPreparation(IEngineHost host, PluginSettings settings, RaidState raid, BundleAssets assets, StartupTimeline timeline, PcGeometryGate geometry)
    {
        _host = host;
        _settings = settings;
        _raid = raid;
        _assets = assets;
        _timeline = timeline;
        _gate = geometry;
    }

    /// <summary>Phase and step timings. Read by the controller, the startup timeline and logging.</summary>
    internal PreparationTimings Timings => _timings;

    /// <summary>True from <see cref="BeginHandoff"/> until the handoff commits or is cancelled.</summary>
    internal bool IsHandoff { get; private set; }

    /// <summary>The current phase name.</summary>
    internal string Phase
    {
        get => _timings.Phase;
        private set => _timings.EnterPhase(value, IsHandoff);
    }

    /// <summary>The number of discovered renderer candidates.</summary>
    internal int Count => _walker.Count;

    /// <summary>True when the owner journal recorded mutations after the last owner revalidation.</summary>
    internal bool OwnersDirty => _hooks != null && _ownerGeneration != _hooks.MutationGeneration;

    /// <summary>True once the preparation is ready to hand off (full) or consume (map-only).</summary>
    internal bool Complete => !IsHandoff && (_host == null ? _walker.Complete && _lootWork == null :
        _runtimeDone && _walker.Complete && _gate.TopologyValid && _staged != null && _staged.PreparationCameraAvailable &&
        (!_raid.TryPreparationCamera(out var current) || _staged.PreparedCameraMatches(current)));

    /// <summary>True after the staged engine was published by <see cref="AdvanceHandoff"/>. The engine owns the hooks from then on.</summary>
    internal bool Committed { get; private set; }

    /// <summary>True after <see cref="Cancel"/>, including the end of the map-only <see cref="Consume"/>: all staged resources are released.</summary>
    internal bool Cancelled { get; private set; }

    // Either ending closes the preparation to every further request.
    private bool Closed => Committed || Cancelled;

    /// <summary>
    /// True for a loaded scene of the raid map: a scene under <c>/Locations/</c>, or one hosting an EFT <c>LocationScene</c> component. Reworked and custom maps
    /// (for example the Manimal Lighthouse rework's <c>Assets/Lighthouse/TestScenes/*_ML.unity</c>) load their geometry from other paths; every vanilla
    /// non-Arena location scene hosts exactly one <c>LocationScene</c>, the menu and UI scenes none.
    /// </summary>
    /// <param name="scene">The scene.</param>
    /// <returns>True when the scene belongs to the map.</returns>
    internal static bool MapScene(Scene scene)
    {
        if (!scene.isLoaded)
            return false;
        if (LocationsPath(scene))
            return true;
        // LocationScene registers itself in Awake and leaves in OnDestroy, so the list is current before sceneLoaded fires.
        var hosts = global::LocationScene.LoadedScenes;
        for (int i = 0; i < hosts.Count; i++)
        {
            var host = hosts[i];
            if (host != null && host.gameObject.scene == scene)
                return true;
        }
        return false;
    }

    /// <summary>True when the scene's asset path lies under <c>/Locations/</c>; needs no loaded scene, so unload callbacks can use it.</summary>
    /// <param name="scene">The scene.</param>
    /// <returns>True for a <c>/Locations/</c> path.</returns>
    internal static bool LocationsPath(Scene scene) => scene.path.Replace('\\', '/').IndexOf("/Locations/", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>Sets the current phase; the engine publishes its own build phases through this.</summary>
    internal void SetPhase(string phase)
    {
        Phase = phase;
    }

    #endregion

    #region Discovery

    /// <summary>Queues a map scene for the map walk, once per scene.</summary>
    internal void AddScene(Scene scene)
    {
        if (!Closed && MapScene(scene))
            _walker.AddScene(scene);
    }

    /// <summary>Queues a subtree for the map walk.</summary>
    internal void AddRoot(Transform root, bool blocked)
    {
        if (Closed)
            return;
        _walker.AddRoot(root, blocked);
    }

    /// <summary>Starts a loot discovery pass once spawned loot exists. Returns whether a pass started.</summary>
    internal bool BeginLootPass(bool spawned)
    {
        if (Closed || !spawned || _lootScanned || _lootWork != null)
            return false;
        _lootWork = LootSteps();
        return true;
    }

    #endregion

    #region Advance

    /// <summary>Reports owner-journal mutations to the host.</summary>
    internal void ObserveMutations() => ReportMutations();

    /// <summary>Runs preparation steps until <paramref name="milliseconds"/> elapsed, the next blocking wait, or completion.</summary>
    internal void Advance(double milliseconds)
    {
        if (Closed || IsHandoff)
            return;
        ReportMutations();
        if (_host != null && _runtimeDone && !Complete)
        {
            _runtimeDone = false;
            _runtimeWork = RefreshSteps();
        }
        if (Complete)
            return;
        long start = Stopwatch.GetTimestamp();
        if (!_timings.BeginFrame(start) && _host == null)
            SetPhase(Phase);
        do
        {
            // Phase transitions split CPU accounting even when a cursor crosses several phases.
            long stepStart;
            if (_host == null)
            {
                if (_lootWork != null)
                {
                    stepStart = Stopwatch.GetTimestamp();
                    AdvanceLootStep();
                }
                else
                {
                    stepStart = Stopwatch.GetTimestamp();
                    _walker.Step();
                }
            }
            else
            {
                _runtimeWork ??= RuntimeSteps();
                stepStart = Stopwatch.GetTimestamp();
                if (!_runtimeWork.MoveNext())
                    _runtimeDone = true;
            }
            _timings.EndStep(stepStart);
            if (Phase is "WaitLoot" or "WaitCamera")
                break;
            if (_runtimeDone)
                break;
        } while (!Complete && (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency < milliseconds);
        _timings.EndFrame(start);
        if (Complete)
            _timings.FinishPhase(Time.realtimeSinceStartupAsDouble);
    }

    private void ReportMutations()
    {
        _hooks?.ReportMutations(_host);
    }

    private IEnumerator RefreshSteps()
    {
        if (!_gate.TopologyValid)
        {
            _timeline?.LogStartupPhaseRestart("map bake topology", PcGeometryGate.TopologyMutationSource, "GateTopology, ShadowTopology", Phase, _timings.TotalMs);
            Phase = "GateTopology";
            do
            {
                foreach (var ignored in Slices(_gate.PrepareTopology()))
                    yield return null;
            } while (!_gate.TopologyValid);
            if (_staged != null)
            {
                Phase = "ShadowTopology";
                foreach (var ignored in Slices(_staged.RefreshPcMembershipSteps()))
                    yield return null;
            }
        }
        if (_staged != null && _host != null && _raid.TryPreparationCamera(out var current) && !_staged.PreparedCameraMatches(current))
        {
            _timeline.LogStartupPhaseRestart(_staged.PreparedCameraObjectMatches(current) ? "gameplay camera layout" : "gameplay camera replacement",
                CoverageLifecycle.Describe(current), "GPU", Phase, _timings.TotalMs);
            Phase = "GPU";
            foreach (var ignored in Slices(_staged.RefreshPreparedCameraSteps(current)))
                yield return null;
        }
        Phase = "Ready";
    }

    private IEnumerator RuntimeSteps()
    {
        Phase = "Hooks";
        _hooks ??= CoverageLifecycle.Prepare();
        while (_hooks.InstallStep())
            yield return null;
        _ownerGeneration = _hooks.MutationGeneration;
        Phase = "GateTopology";
        while (!_gate.TopologyValid)
        {
            var topology = _gate.PrepareTopology();
            try
            {
                while (topology.MoveNext())
                    yield return null;
            }
            finally
            {
                (topology as IDisposable)?.Dispose();
            }
        }
        Phase = "Map";
        while (!_walker.Complete)
        {
            _walker.Step();
            yield return null;
        }
        Phase = "WaitLoot";
        yield return null; // Blocking step A ends even if loot is already available.
        while (!_raid.LootPreparationReady)
            yield return null;
        Phase = "Loot";
        BeginLootPass(true);
        while (_lootWork != null)
        {
            AdvanceLootStep();
            yield return null;
        }
        Phase = "Owners";
        var owners = RevalidateOwners();
        while (owners.MoveNext())
            yield return null;
        Phase = "WaitCamera";
        Camera gameplay;
        while (!_raid.TryPreparationCamera(out gameplay))
            yield return null;
        Phase = "Bundle";
        var compute = _assets.PrepareShader();
        yield return null;
        _staged = new VisibilityEngine(_host, _settings, () => _assets.ActorMaskShader, gameplay, compute, _gate);
        var build = _staged.PrepareRuntime(this);
        try
        {
            while (build.MoveNext())
                yield return null;
        }
        finally
        {
            (build as IDisposable)?.Dispose();
        }
        yield return null; // Account the final GPU allocation step before publishing timings.
        _registrationMs = _timings.RegistrationMs();
        foreach (var ignored in Slices(RefreshSteps()))
            yield return null;
        Phase = "Ready";
    }

    /// <summary>
    /// Re-walks owners the journal reported as changed and refreshes the candidates of renderers it reported as dirty.
    /// </summary>
    internal IEnumerator RevalidateOwners()
    {
        _ownerGeneration = _hooks.MutationGeneration;
        var changed = new List<Component>();
        var dirty = new List<MeshRenderer>();
        _hooks.DrainChanged(changed, dirty);
        foreach (var owner in changed)
        {
            if (PcGeometryGate.SceneObject(owner) && !_hooks.Retiring(owner) && !CoverageLifecycle.PlayerOwner(owner))
            {
                AddRoot(owner.transform, false);
                while (!_walker.Complete)
                {
                    _walker.Step();
                    yield return null;
                }
            }
            yield return null;
        }
        // Capture descendants before destruction/reparenting; only affected
        // entries need expensive component/material/native bounds reads.
        foreach (var renderer in dirty)
        {
            if (renderer != null && !CoverageLifecycle.PlayerOwner(renderer) && _walker.TryGetCandidate(renderer, out var e) && e.Filter != null)
            {
                e.RefreshOwners();
                e.RefreshGeometry();
                _hooks.NoteRevalidated();
            }
            yield return null;
        }
    }

    private void AdvanceLootStep()
    {
        Phase = "Loot";
        if (_lootWork.MoveNext())
            return;
        (_lootWork as IDisposable)?.Dispose();
        _lootWork = null;
        _lootScanned = true;
    }

    private IEnumerator LootSteps()
    {
        var loot = Resources.FindObjectsOfTypeAll<LootItem>();
        yield return null;
        foreach (var owner in loot)
        {
            if (PcGeometryGate.SceneObject(owner) && owner.gameObject.activeInHierarchy && owner.GetComponentInParent<EFT.Player>(true) == null)
            {
                AddRoot(owner.transform, false);
                while (!_walker.Complete)
                {
                    _walker.Step();
                    yield return null;
                }
            }
            yield return null;
        }
    }

    private static IEnumerable Slices(IEnumerator work)
    {
        try
        {
            while (work.MoveNext())
                yield return null;
        }
        finally
        {
            (work as IDisposable)?.Dispose();
        }
    }

    #endregion

    #region Registration

    /// <summary>Registers the discovered candidates and shadows-only renderers with <paramref name="engine"/>, one item per step.</summary>
    internal IEnumerator ConsumeSteps(VisibilityEngine engine)
    {
        for (int i = 0; i < _walker.Count; i++)
        {
            var e = _walker.CandidateAt(i);
            if (e.Renderer != null && e.Filter != null && e.Mesh != null && e.Renderer.GetComponentInParent<EFT.Player>(true) == null)
                engine.AddPreparedCandidate(e);
            yield return null;
        }
        for (int i = 0; i < _walker.ShadowCount; i++)
        {
            var shadow = _walker.ShadowAt(i);
            if (shadow != null)
                engine.CollectSiblingShadowProxy(shadow);
            yield return null;
        }
    }

    /// <summary>
    /// Map-only path: registers everything discovered with <paramref name="engine"/> at once and ends the preparation as cancelled.
    /// </summary>
    internal void Consume(VisibilityEngine engine)
    {
        if (Closed || !Complete)
            throw new InvalidOperationException("Hi-Z preparation is not complete");
        Register(_walker, engine);
        // Objects instantiated under already-walked scenes are not rediscovered.
        // As with the old one-shot map walk, late loot is handled by coverage init/hooks.
        Cancel();
    }

    /// <summary>
    /// Registers every candidate and shadows-only renderer a completed walker discovered with <paramref name="engine"/> at once, revalidating the owners a
    /// candidate captured and re-reading its geometry first. The late owner walk calls it on a walker it reuses; the walker is left as it is.
    /// </summary>
    /// <param name="walker">A walker whose traversal is complete.</param>
    /// <param name="engine">The engine that registers the candidates.</param>
    internal static void Register(PreparationWalker walker, VisibilityEngine engine)
    {
        for (int i = 0; i < walker.Count; i++)
        {
            var e = walker.CandidateAt(i);
            if (e.Renderer == null || e.Filter == null || e.Filter.sharedMesh == null)
                continue;
            if (e.NeedsOwnerRevalidation())
            {
                if (e.Renderer.GetComponentInParent<EFT.Player>(true) != null)
                    continue;
                e.RefreshOwners();
            }
            e.RefreshGeometry();
            engine.AddPreparedCandidate(e, true);
        }
        for (int i = 0; i < walker.ShadowCount; i++)
        {
            var shadow = walker.ShadowAt(i);
            if (shadow != null)
                engine.CollectSiblingShadowProxy(shadow);
        }
    }

    #endregion

    #region Handoff

    /// <summary>
    /// Starts the blocking pause/drain frame of the handoff. Any failure cancels the preparation and rethrows.
    /// </summary>
    internal void BeginHandoff()
    {
        if (!Complete || _staged == null)
            throw new InvalidOperationException("Prepared engine is not ready");
        _timings.BeginHandoff(Count);
        IsHandoff = true;
        long start = Stopwatch.GetTimestamp();
        try
        {
            Phase = "PauseDrain";
            _staged.BeginPreparedHandoff(_hooks);
            _gate.BeginHandoff();
            _handoffWork = HandoffSteps(true);
        }
        catch
        {
            Cancel();
            throw;
        }
        finally
        {
            _timings.AccountHandoffFrame(start, "PauseDrain");
        }
    }

    private bool HandoffValid => _staged != null;

    /// <summary>
    /// Advances the handoff for up to <paramref name="milliseconds"/>. Returns the committed engine (and sets <see cref="Committed"/>) when the handoff
    /// finished, or null while it continues, waits for the camera, or is closed. Any failure cancels the preparation and rethrows.
    /// </summary>
    internal VisibilityEngine AdvanceHandoff(double milliseconds)
    {
        if (!IsHandoff || Closed)
            return null;
        long start = Stopwatch.GetTimestamp();
        _timings.CountHandoffFrame();
        string atomic = null;
        try
        {
            if (!HandoffValid)
                throw new InvalidOperationException("Prepared engine missing during handoff");
            if (!_staged.PreparationCameraAvailable && !_raid.TryPreparationCamera(out _))
            {
                Phase = "WaitCamera";
                return null;
            }
            if (_staged.Invalid)
                throw new InvalidOperationException("Hi-Z handoff hook failed");
            if (_handoffReady && (!_gate.TopologyValid || _raid.TryPreparationCamera(out var refreshed) && !_staged.PreparedCameraMatches(refreshed)))
            {
                _handoffReady = false;
                _handoffWork = HandoffSteps(true);
            }
            if (_handoffReady)
            {
                atomic = "Commit";
                Phase = atomic;
                var result = _staged;
                result.CommitHandoff(_hooks, _registrationMs);
                _staged = null;
                _hooks = null;
                IsHandoff = false;
                Committed = true;
                // Ownership and hooks have transferred. Release only preparation metadata.
                try
                {
                    Release();
                }
                catch
                {
                    result.Dispose();
                    throw;
                }
                return result;
            }
            do
            {
                long step = Stopwatch.GetTimestamp();
                bool more = _handoffWork.MoveNext();
                double elapsed = (Stopwatch.GetTimestamp() - step) * 1000d / Stopwatch.Frequency;
                _timings.AddHandoffTime(Phase, elapsed);
                // Topology events are journaled and refreshed by the retained cursor.
                if (_staged.Invalid)
                    throw new InvalidOperationException("Hi-Z handoff hook failed");
                if (!more)
                {
                    (_handoffWork as IDisposable)?.Dispose();
                    _handoffWork = null;
                    _handoffReady = true;
                    break; // Commit always owns its own Update, even with an unlimited slice.
                }
            } while ((Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency < milliseconds);
            return null;
        }
        catch
        {
            Cancel();
            throw;
        }
        finally
        {
            _timings.AccountHandoffFrame(start, atomic);
        }
    }

    private IEnumerator HandoffSteps(bool initial)
    {
        // Refresh only topology/camera-bound work; never throw away registration.
        foreach (var ignored in Slices(RefreshSteps()))
            yield return null;
        if (initial)
        {
            Phase = "Snapshot";
            foreach (var ignored in Slices(_gate.SnapshotSteps()))
                yield return null;
            foreach (var ignored in Slices(_staged.SnapshotRendererSteps()))
                yield return null;
            Phase = "Lights";
            foreach (var ignored in Slices(_gate.LightSteps()))
                yield return null;
            Phase = "ReconcileSeed";
            _gate.RefreshDesiredSeed();
            foreach (var ignored in Slices(_gate.ReconcileSteps(true)))
                yield return null;
        }
        Phase = "ReconcileSeed";
        foreach (var ignored in Slices(_staged.AbsorbPreparedMutationsSteps(_hooks)))
            yield return null;
        foreach (var ignored in Slices(_staged.ReconcileSeedSteps(!initial)))
            yield return null;
        // A finite final dirty snapshot absorbs mutations during a sliced fixture
        // handoff. Further mutations already revoke proof and enter the active queue.
        foreach (var ignored in Slices(_staged.AbsorbPreparedMutationsSteps(_hooks)))
            yield return null;
        foreach (var ignored in Slices(_staged.ReconcileSeedSteps(true)))
            yield return null;
        // Only now can every final reconciled eligible entry have claimed its seed.
        if (initial)
        {
            foreach (var ignored in Slices(_gate.RestoreUnclaimedSteps()))
                yield return null;
        }

        Phase = "ShadowFinalize";
        foreach (var ignored in Slices(_staged.ShadowFinalizeSteps()))
            yield return null;
        ReportMutations();
    }

    #endregion

    #region Release

    /// <summary>
    /// Releases the staged engine, the hooks and every preparation cursor, restoring the gate when a handoff was running, and marks the
    /// preparation <see cref="Cancelled"/>. Safe to repeat.
    /// </summary>
    internal void Cancel()
    {
        Cancelled = true;
        Release();
    }

    // Shared by Cancel and a successful commit: the commit has already moved the engine and the hooks out, so only metadata and cursors remain.
    private void Release()
    {
        _timings.Stop();
        var work = _runtimeWork as IDisposable;
        _runtimeWork = null;
        var handoff = _handoffWork as IDisposable;
        _handoffWork = null;
        bool restoreGate = IsHandoff;
        IsHandoff = false;
        var loot = _lootWork as IDisposable;
        _lootWork = null;
        var pending = _staged;
        _staged = null;
        var router = _hooks;
        _hooks = null;
        try
        {
            handoff?.Dispose();
        }
        finally
        {
            try
            {
                work?.Dispose();
            }
            finally
            {
                try
                {
                    loot?.Dispose();
                }
                finally
                {
                    try
                    {
                        pending?.Dispose();
                    }
                    finally
                    {
                        try
                        {
                            router?.Dispose();
                        }
                        finally
                        {
                            // Engine flags are already released. Drain native light
                            // continuations, restore exact baselines, then resume writers.
                            try
                            {
                                if (restoreGate)
                                    _gate?.Restore();
                            }
                            finally
                            {
                                try
                                {
                                    if (_gate != null && !_gate.IsOff)
                                        _gate.ForgetTopology();
                                }
                                finally
                                {
                                    _walker.Clear();
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    #endregion
}
