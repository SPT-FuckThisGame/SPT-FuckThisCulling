using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using EFT.Interactive;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private struct AncestorContext
    {
        internal LootItem loot;
        internal WorldInteractiveObject interactive;
        internal WindowBreaker window;
        internal Rigidbody body;
        internal Animator animator;
        internal Animation animation;
        internal bool blocked;
        internal void Visit(Transform t)
        {
            // GetComponent includes disabled components and inactive GameObjects. Taking
            // self first is exactly the nearest-owner rule of GetComponentInParent(true).
            loot = t.GetComponent<LootItem>() ?? loot;
            interactive = t.GetComponent<WorldInteractiveObject>() ?? interactive;
            window = t.GetComponent<WindowBreaker>() ?? window;
            body = t.GetComponent<Rigidbody>() ?? body;
            animator = t.GetComponent<Animator>() ?? animator;
            animation = t.GetComponent<Animation>() ?? animation;
            blocked |= t.GetComponent<EFT.Player>() != null;
        }
        internal static AncestorContext Above(Transform t)
        {
            if (t == null)
                return default;
            return new AncestorContext
            {
                loot = t.GetComponentInParent<LootItem>(true),
                interactive = t.GetComponentInParent<WorldInteractiveObject>(true),
                window = t.GetComponentInParent<WindowBreaker>(true),
                body = t.GetComponentInParent<Rigidbody>(true),
                animator = t.GetComponentInParent<Animator>(true),
                animation = t.GetComponentInParent<Animation>(true),
                blocked = t.GetComponentInParent<EFT.Player>(true) != null
            };
        }
    }
    private static bool ValidMaterials(Material[] materials)
    {
        if (materials.Length == 0)
            return false;
        for (int i = 0; i < materials.Length; i++)
            if (materials[i] == null || materials[i].shader == null)
                return false;
        return true;
    }
    private static byte MaterialKind(Material[] materials, out bool decal)
    {
        bool glass = materials.Length > 0;
        bool tree = false;
        decal = materials.Length > 0;
        for (int i = 0; i < materials.Length; i++)
        {
            var m = materials[i];
            var shader = m == null ? null : m.shader;
            string name = shader == null ? null : shader.name;
            if (name != null && name.Contains("SpeedTree"))
                tree = true;
            if (name == null || !name.StartsWith("Decal/", StringComparison.Ordinal))
                decal = false;
            if (!Glass(m))
                glass = false;
        }
        return (byte)(tree ? 1 : glass ? 2 : 0);
    }
    private static void ReadOwners(Entry e)
    {
        var r = e.renderer;
        e.loot = r.GetComponentInParent<LootItem>(true);
        e.interactive = r.GetComponentInParent<WorldInteractiveObject>(true);
        e.window = r.GetComponentInParent<WindowBreaker>(true);
        e.body = r.GetComponentInParent<Rigidbody>(true);
        e.animator = r.GetComponentInParent<Animator>(true);
        e.animation = r.GetComponentInParent<Animation>(true);
    }
    private static void ClassifyOwners(Entry e)
    {
        e.dynamic = e.loot != null || e.interactive != null || e.window != null || e.body != null || e.animator != null || e.animation != null;
        e.unsupportedRecoveryDriver = HasUnsupportedDriver(e);
        if (e.window != null)
            e.kind = 2;
        SetAnchor(e);
    }
    private static Entry CandidateMetadata(MeshRenderer renderer, MeshFilter filter, Material[] materials, AncestorContext owners)
    {
        bool sky = false;
        for (int i = 0; i < materials.Length; i++)
            if (materials[i].shader.name.StartsWith("Time of Day/", StringComparison.Ordinal))
            {
                sky = true;
                break;
            }
        var t = renderer.transform;
        byte kind = MaterialKind(materials, out bool decal);
        var e = new Entry
        {
            renderer = renderer,
            filter = filter,
            mesh = filter.sharedMesh,
            parent = t.parent,
            transform = t,
            gameObject = renderer.gameObject,
            rendererId = renderer.GetInstanceID(),
            matrix = renderer.localToWorldMatrix,
            rawBounds = renderer.bounds,
            localBounds = renderer.localBounds,
            staticBatched = renderer.isPartOfStaticBatch,
            preparedMetadata = true,
            kind = kind,
            decal = decal,
            sky = sky,
            loot = owners.loot,
            interactive = owners.interactive,
            window = owners.window,
            body = owners.body,
            animator = owners.animator,
            animation = owners.animation
        };
        ClassifyOwners(e);
        return e;
    }
    private static bool DestroyedOwner(Component owner) => !ReferenceEquals(owner, null) && owner == null;
    private static bool NeedsOwnerRevalidation(Entry e) => e.transform.parent != e.parent || e.anchor == null || e.anchor.parent != e.anchorParent ||
        DestroyedOwner(e.loot) || DestroyedOwner(e.interactive) || DestroyedOwner(e.window) || DestroyedOwner(e.body) ||
        DestroyedOwner(e.animator) || DestroyedOwner(e.animation);

    // Main-thread preparation never changes renderer flags or global PC gates.
    // Unity discovery calls and individual Harmony/GPU operations are indivisible;
    // traversal, topology processing, entries and installation yield between items.
    internal sealed class StartupPreparation
    {
        private struct Frame
        {
            internal Transform transform;
            internal AncestorContext owners;
            internal int child;
            internal bool visited;
        }
        private readonly List<Frame> _stack = new List<Frame>();
        private readonly Queue<Scene> _scenes = new Queue<Scene>();
        private readonly HashSet<int> _sceneHandles = new HashSet<int>();
        private readonly List<GameObject> _roots = new List<GameObject>();
        private int _rootIndex;
        private readonly List<Entry> _candidates = new List<Entry>();
        private readonly List<MeshRenderer> _shadows = new List<MeshRenderer>();
        private readonly Dictionary<MeshRenderer, Entry> _seen = new Dictionary<MeshRenderer, Entry>();
        private IEngineHost _host;
        private PluginSettings _settings;
        private RaidState _raid;
        private BundleAssets _assets;
        private StartupTimeline _timeline;
        private PcGeometryGate _gate;
        private CoverageLifecycle _hooks;
        private VisibilityEngine _staged;
        private IEnumerator _runtimeWork;
        private IEnumerator _lootWork;
        private bool _runtimeDone;
        private bool _lootScanned;
        private int _ownerGeneration;
        private IEnumerator _handoffWork;
        private bool _handoffReady;
        internal bool IsHandoff { get; private set; }
        internal int HandoffFrames { get; private set; }
        internal int HandoffCandidateCount { get; private set; }
        internal double HandoffCpuMs { get; private set; }
        internal double HandoffMaxFrameMs { get; private set; }
        private readonly Dictionary<string, double> _handoffTimes = new Dictionary<string, double>();
        internal string HandoffTotals
        {
            get
            {
                var text = new System.Text.StringBuilder();
                foreach (string step in new[] { "PauseDrain", "GateTopology", "GPU", "Snapshot", "Lights", "ReconcileSeed", "ShadowTopology", "ShadowFinalize", "Commit" })
                {
                    if (text.Length > 0)
                        text.Append(", ");
                    text.Append(step).Append('=').Append(HandoffMs(step).ToString("F1"));
                }
                return text.ToString();
            }
        }
        private double HandoffMs(string step) => _handoffTimes.TryGetValue(step, out double value) ? value : 0d;
        private sealed class PhaseTiming
        {
            internal string Name;
            internal double Started;
            internal double Ended;
            internal double CpuMs;
            internal int Frames;
            internal int LastFrame = -1;
        }
        private readonly List<PhaseTiming> _phaseTimeline = new List<PhaseTiming>();
        private PhaseTiming _currentTiming;
        private string _currentPhase = "Map";
        private long _phaseCpuStart;
        internal string Phase
        {
            get => _currentPhase;
            private set
            {
                if (_currentPhase == value && _currentTiming != null)
                    return;
                double now = Time.realtimeSinceStartupAsDouble;
                FinishPhase(now);
                _currentPhase = value;
                if (IsHandoff)
                    return;
                _currentTiming = new PhaseTiming { Name = value, Started = now, Ended = now };
                _phaseTimeline.Add(_currentTiming);
                CountPhaseFrame();
            }
        }
        private void CountPhaseFrame()
        {
            if (_currentTiming != null && _currentTiming.LastFrame != Frames)
            {
                _currentTiming.LastFrame = Frames;
                _currentTiming.Frames++;
            }
        }
        private void AccountPhaseCpu()
        {
            long now = Stopwatch.GetTimestamp();
            if (_phaseCpuStart != 0 && _currentTiming != null)
            {
                double elapsed = (now - _phaseCpuStart) * 1000d / Stopwatch.Frequency;
                _currentTiming.CpuMs += elapsed;
                _phaseTimes.TryGetValue(_currentTiming.Name, out double previous);
                _phaseTimes[_currentTiming.Name] = previous + elapsed;
            }
            if (_phaseCpuStart != 0)
                _phaseCpuStart = now;
        }
        private void FinishPhase(double now)
        {
            AccountPhaseCpu();
            if (_currentTiming != null)
            {
                _currentTiming.Ended = now;
                _currentTiming = null;
            }
        }
        internal string PhaseTimeline
        {
            get
            {
                var text = new System.Text.StringBuilder();
                foreach (var item in _phaseTimeline)
                {
                    if (text.Length > 0)
                        text.Append(", ");
                    double end = ReferenceEquals(item, _currentTiming) ? Time.realtimeSinceStartupAsDouble : item.Ended;
                    text.Append(item.Name).Append('=').Append(StartupTimeline.StartupNumber(end - item.Started)).Append(" s/")
                        .Append(StartupTimeline.StartupNumber(item.CpuMs)).Append(" ms/").Append(item.Frames).Append('f');
                }
                return text.ToString();
            }
        }
        private readonly Dictionary<string, double> _phaseTimes = new Dictionary<string, double>();
        private readonly Dictionary<string, double> _reportedPhaseTimes = new Dictionary<string, double>();
        internal string TakeStepPhaseTotals()
        {
            var text = new System.Text.StringBuilder();
            foreach (var item in _phaseTimes)
            {
                _reportedPhaseTimes.TryGetValue(item.Key, out double previous);
                double delta = item.Value - previous;
                _reportedPhaseTimes[item.Key] = item.Value;
                if (delta <= 0)
                    continue;
                if (text.Length > 0)
                    text.Append(", ");
                text.Append(item.Key).Append('=').Append(StartupTimeline.StartupNumber(delta));
            }
            return text.ToString();
        }
        internal string PhaseTotals
        {
            get
            {
                var text = new System.Text.StringBuilder();
                foreach (var item in _phaseTimes)
                {
                    if (text.Length > 0)
                        text.Append(", ");
                    text.Append(item.Key).Append('=').Append(item.Value.ToString("F1"));
                }
                return text.ToString();
            }
        }
        private readonly Dictionary<string, StepCostHistogram> _stepCosts = new Dictionary<string, StepCostHistogram>();
        private readonly List<string> _stepCostOrder = new List<string>();
        internal string StepCostSummary
        {
            get
            {
                var text = new System.Text.StringBuilder();
                foreach (string phase in _stepCostOrder)
                {
                    var cost = _stepCosts[phase];
                    if (text.Length > 0)
                        text.Append("; ");
                    text.Append(phase).Append("=n:").Append(cost.Count).Append(" total:").Append(cost.TotalMs.ToString("F1"))
                        .Append(" p50:").Append(cost.PercentileMs(.5d).ToString("F3")).Append(" p95:").Append(cost.PercentileMs(.95d).ToString("F3"))
                        .Append(" p99:").Append(cost.PercentileMs(.99d).ToString("F3")).Append(" max:").Append(cost.MaxMs.ToString("F3"));
                }
                return text.ToString();
            }
        }
        internal StartupPreparation() { }
        internal void ObserveMutations() => ReportMutations();
        internal StartupPreparation(IEngineHost host, PluginSettings settings, RaidState raid, BundleAssets assets, StartupTimeline timeline, PcGeometryGate geometry)
        {
            _host = host;
            _settings = settings;
            _raid = raid;
            _assets = assets;
            _timeline = timeline;
            _gate = geometry;
        }
        private bool MapComplete => _stack.Count == 0 && _scenes.Count == 0 && _rootIndex >= _roots.Count;
        internal double TotalMs { get; private set; }
        internal int Frames { get; private set; }
        internal int Count => _candidates.Count;
        internal bool OwnersDirty => _hooks != null && _ownerGeneration != _hooks.MutationGeneration;
        internal bool Complete => !IsHandoff && (_host == null ? MapComplete && _lootWork == null :
            _runtimeDone && MapComplete && _gate.TopologyValid && _staged != null && _staged.PreparationCameraAvailable &&
            (!_raid.TryPreparationCamera(out var current) || _staged.PreparedCameraMatches(current)));
        internal bool Cancelled { get; private set; }
        internal static bool LocationScene(Scene scene) => scene.isLoaded && scene.path.Replace('\\', '/').IndexOf("/Locations/", StringComparison.OrdinalIgnoreCase) >= 0;
        internal void AddScene(Scene scene)
        {
            if (!Cancelled && LocationScene(scene) && _sceneHandles.Add(scene.handle))
                _scenes.Enqueue(scene);
        }
        internal void AddRoot(Transform root, bool blocked)
        {
            if (Cancelled || root == null)
                return;
            var owners = AncestorContext.Above(root.parent);
            owners.blocked |= blocked;
            if (owners.blocked || root.GetComponent<EFT.Player>() != null)
                return;
            _stack.Add(new Frame { transform = root, owners = owners });
        }
        internal void Advance(double milliseconds)
        {
            if (Cancelled || IsHandoff)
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
            Frames++;
            _phaseCpuStart = start;
            if (_currentTiming != null)
                CountPhaseFrame();
            else if (_host == null)
                Phase = _currentPhase;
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
                        Step();
                    }
                }
                else
                {
                    if (_runtimeWork == null)
                        _runtimeWork = RuntimeSteps();
                    stepStart = Stopwatch.GetTimestamp();
                    if (!_runtimeWork.MoveNext())
                        _runtimeDone = true;
                }
                double stepMs = (Stopwatch.GetTimestamp() - stepStart) * 1000d / Stopwatch.Frequency;
                if (!_stepCosts.TryGetValue(Phase, out var cost))
                {
                    cost = new StepCostHistogram();
                    _stepCosts.Add(Phase, cost);
                    _stepCostOrder.Add(Phase);
                }
                cost.Add(stepMs);
                AccountPhaseCpu();
                if (Phase == "WaitLoot" || Phase == "WaitCamera")
                    break;
                if (_runtimeDone)
                    break;
            } while (!Complete && (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency < milliseconds);
            TotalMs += (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
            _phaseCpuStart = 0;
            if (Complete)
                FinishPhase(Time.realtimeSinceStartupAsDouble);
        }
        private void ReportMutations()
        {
            _hooks?.ReportMutations(_host);
        }
        private IEnumerator RefreshSteps()
        {
            if (!_gate.TopologyValid)
            {
                _timeline?.LogStartupPhaseRestart("map bake topology", PcGeometryGate.TopologyMutationSource, "GateTopology, ShadowTopology", Phase, TotalMs);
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
                    CoverageLifecycle.Describe(current), "GPU", Phase, TotalMs);
                Phase = "GPU";
                foreach (var ignored in Slices(_staged.RefreshPreparedCameraSteps(current)))
                    yield return null;
            }
            Phase = "Ready";
        }

        private IEnumerator RuntimeSteps()
        {
            Phase = "Hooks";
            if (_hooks == null)
                _hooks = CoverageLifecycle.Prepare();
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
            while (!MapComplete)
            {
                Step();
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
            _staged = new VisibilityEngine(_host, _settings, () => _assets.ActorMaskShader, gameplay, compute, _gate, true);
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
            _staged.DiscoveryMs = PhaseMs("Ambient") + PhaseMs("Candidates");
            _staged.CoverageInitMs = PhaseMs("Coverage");
            _staged.BoundsInitMs = PhaseMs("Storage");
            _staged.ShadowInitMs = PhaseMs("ShadowTopology");
            _staged.AuditInitMs = PhaseMs("Audit");
            _staged.GpuInitMs = PhaseMs("GPU");
            _staged.RegistrationMs = _staged.DiscoveryMs + _staged.CoverageInitMs + _staged.BoundsInitMs + _staged.ShadowInitMs +
                _staged.AuditInitMs + _staged.GpuInitMs;
            foreach (var ignored in Slices(RefreshSteps()))
                yield return null;
            Phase = "Ready";
        }
        private double PhaseMs(string phase) => _phaseTimes.TryGetValue(phase, out double elapsed) ? elapsed : 0d;
        internal IEnumerator RevalidateOwners()
        {
            _ownerGeneration = _hooks.MutationGeneration;
            var changed = new List<Component>(_hooks.ChangedOwners);
            var dirty = new HashSet<MeshRenderer>(_hooks.ChangedRenderers);
            _hooks.ChangedOwners.Clear();
            _hooks.ChangedRenderers.Clear();
            foreach (var owner in changed)
            {
                if (PcGeometryGate.SceneObject(owner) && !_hooks.Retiring(owner) && !CoverageLifecycle.PlayerOwner(owner))
                {
                    AddRoot(owner.transform, false);
                    while (!MapComplete)
                    {
                        Step();
                        yield return null;
                    }
                }
                yield return null;
            }
            // Capture descendants before destruction/reparenting; only affected
            // entries need expensive component/material/native bounds reads.
            foreach (var renderer in dirty)
            {
                if (renderer != null && !CoverageLifecycle.PlayerOwner(renderer) && _seen.TryGetValue(renderer, out var e) && e != null && e.filter != null)
                {
                    ReadOwners(e);
                    e.kind = MaterialKind(renderer.sharedMaterials, out e.decal);
                    ClassifyOwners(e);
                    e.parent = e.transform.parent;
                    e.mesh = e.filter.sharedMesh;
                    CaptureBounds(e);
                    _hooks.RevalidatedEntries++;
                }
                yield return null;
            }
        }
        internal bool BeginLootPass(bool spawned)
        {
            if (Cancelled || !spawned || _lootScanned || _lootWork != null)
                return false;
            _lootWork = LootSteps();
            return true;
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
                    while (!MapComplete)
                    {
                        Step();
                        yield return null;
                    }
                }
                yield return null;
            }
        }
        internal void SetPhase(string phase)
        {
            Phase = phase;
        }
        internal IEnumerator ConsumeSteps(VisibilityEngine engine)
        {
            foreach (var e in _candidates)
            {
                if (e.renderer != null && e.filter != null && e.mesh != null && e.renderer.GetComponentInParent<EFT.Player>(true) == null)
                    engine.AddPreparedCandidate(ResetStagingMembership(e));
                yield return null;
            }
            foreach (var shadow in _shadows)
            {
                if (shadow != null)
                    engine.CollectSiblingShadowProxy(shadow);
                yield return null;
            }
        }
        internal void BeginHandoff()
        {
            if (!Complete || _staged == null)
                throw new InvalidOperationException("Prepared engine is not ready");
            HandoffCandidateCount = Count;
            IsHandoff = true;
            HandoffFrames = 1;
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
                AccountHandoffFrame(start, "PauseDrain");
            }
        }
        private void AccountHandoffFrame(long start, string atomic = null)
        {
            double elapsed = (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
            HandoffCpuMs += elapsed;
            HandoffMaxFrameMs = Math.Max(HandoffMaxFrameMs, elapsed);
            if (atomic != null)
                _handoffTimes[atomic] = HandoffMs(atomic) + elapsed;
        }
        private bool HandoffValid => _staged != null;
        internal VisibilityEngine AdvanceHandoff(double milliseconds)
        {
            if (!IsHandoff || Cancelled)
                return null;
            long start = Stopwatch.GetTimestamp();
            HandoffFrames++;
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
                    result.CommitHandoff(_hooks);
                    _staged = null;
                    _hooks = null;
                    IsHandoff = false;
                    // Ownership and hooks have transferred. Release only preparation metadata.
                    try
                    {
                        Cancel();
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
                    _handoffTimes[Phase] = HandoffMs(Phase) + elapsed;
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
                AccountHandoffFrame(start, atomic);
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
                foreach (var ignored in Slices(_gate.RestoreUnclaimedSteps()))
                    yield return null;
            Phase = "ShadowFinalize";
            foreach (var ignored in Slices(_staged.ShadowFinalizeSteps()))
                yield return null;
            ReportMutations();
        }
        private static Entry ResetStagingMembership(Entry entry)
        {
            // A journal/camera invalidation may discard a detached engine. Its
            // managed memberships are cheap to reset; never clone 400k entries.
            entry.auditIndex = entry.fastAuditIndex = -1;
            entry.dynamicIndex = 0;
            entry.coldRecoveryNode = null;
            entry.coldRecoveryWake = false;
            entry.coldAuditRemaining = 0;
            entry.shadowGroups = null;
            entry.shadowPreservedSize = false;
            return entry;
        }
        private void Step()
        {
            if (_stack.Count == 0)
            {
                if (_rootIndex < _roots.Count)
                {
                    var root = _roots[_rootIndex++];
                    if (root != null)
                        AddRoot(root.transform, false);
                    return;
                }
                _roots.Clear();
                _rootIndex = 0;
                if (_scenes.Count > 0)
                {
                    var scene = _scenes.Dequeue();
                    if (scene.isLoaded)
                        scene.GetRootGameObjects(_roots);
                }
                return;
            }
            int last = _stack.Count - 1;
            var frame = _stack[last];
            var t = frame.transform;
            if (t == null)
            {
                _stack.RemoveAt(last);
                return;
            }
            if (!frame.visited)
            {
                // A player blocks the entire branch, not merely its renderers.
                // Do not visit thousands of bot weapon/ammo descendants.
                if (frame.owners.blocked || t.GetComponent<EFT.Player>() != null)
                {
                    _stack.RemoveAt(last);
                    return;
                }
                frame.owners.Visit(t);
                frame.visited = true;
                _stack[last] = frame;
                var r = t.GetComponent<MeshRenderer>();
                if (!frame.owners.blocked && r != null && _seen.TryAdd(r, null))
                {
                    var filter = t.GetComponent<MeshFilter>();
                    var materials = r.sharedMaterials;
                    if (filter != null && filter.sharedMesh != null && ValidMaterials(materials))
                    {
                        if (r.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                            _shadows.Add(r);
                        else
                        {
                            var entry = CandidateMetadata(r, filter, materials, frame.owners);
                            _candidates.Add(entry);
                            _seen[r] = entry;
                        }
                    }
                }
                return;
            }
            if (frame.child < t.childCount)
            {
                var child = t.GetChild(frame.child++);
                _stack[last] = frame;
                _stack.Add(new Frame { transform = child, owners = frame.owners });
            }
            else
                _stack.RemoveAt(last);
        }
        internal void Cancel()
        {
            FinishPhase(Time.realtimeSinceStartupAsDouble);
            _phaseCpuStart = 0;
            Cancelled = true;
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
                                        _stack.Clear();
                                        _scenes.Clear();
                                        _sceneHandles.Clear();
                                        _roots.Clear();
                                        _rootIndex = 0;
                                        _candidates.Clear();
                                        _shadows.Clear();
                                        _seen.Clear();
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        internal void Consume(VisibilityEngine engine)
        {
            if (Cancelled || !Complete)
                throw new InvalidOperationException("Hi-Z preparation is not complete");
            foreach (var e in _candidates)
            {
                if (e.renderer == null || e.filter == null || e.filter.sharedMesh == null)
                    continue;
                if (NeedsOwnerRevalidation(e))
                {
                    if (e.renderer.GetComponentInParent<EFT.Player>(true) != null)
                        continue;
                    ReadOwners(e);
                    e.kind = MaterialKind(e.renderer.sharedMaterials, out e.decal);
                    ClassifyOwners(e);
                }
                CaptureBounds(e);
                e.parent = e.transform.parent;
                e.mesh = e.filter.sharedMesh;
                engine.AddPreparedCandidate(e);
            }
            foreach (var shadow in _shadows)
                if (shadow != null)
                    engine.CollectSiblingShadowProxy(shadow);
            // Objects instantiated under already-walked scenes are not rediscovered.
            // As with the old one-shot map walk, late loot is handled by coverage init/hooks.
            Cancel();
        }
    }
    private void ConsumePrepared(StartupPreparation preparation) => preparation.Consume(this);
}
