using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FuckThisCulling.Engine;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.PerfectCulling;

// Main-thread only. The caller must restore its own HiZ flags before any gate transition.
internal sealed partial class PcGeometryGate
{
    internal readonly HashSet<Renderer> Owned = new HashSet<Renderer>();
    internal readonly HashSet<Renderer> Proxies = new HashSet<Renderer>();
    internal readonly List<ShadowLodGroup> ShadowGroups = new List<ShadowLodGroup>();
    internal readonly HashSet<Renderer> ShadowLods = new HashSet<Renderer>();
    // One bounded entry per renderer seeded at the current/last D boundary.
    // Restore retains diagnostic history for A; scene/world end explicitly clears it.
    private readonly Dictionary<Renderer, string> _handoffOutcomes = new Dictionary<Renderer, string>();
    internal string CensusHandoffOutcome(Renderer renderer) => renderer != null && _handoffOutcomes.TryGetValue(renderer, out string outcome) ? outcome : "none";
    internal bool HasCensusHandoffHistory => _handoffOutcomes.Count != 0;
    internal void ClearCensusHandoffHistory() => _handoffOutcomes.Clear();
    private void RecordHandoffOutcome(Renderer renderer, string outcome)
    {
        // Runtime transitions can update existing seeds only, never grow the map.
        if (renderer != null && _handoffOutcomes.ContainsKey(renderer))
            _handoffOutcomes[renderer] = outcome;
    }
    // Engine DisabledLods hooks (bound by VisibilityEngine, null otherwise). A disabled LODGroup draws every level of any drawable member, so
    // DetailDrawable runs BEFORE every gate write that stops holding a detail hidden or makes it drawable, DetailHidden AFTER a gate hide,
    // and AllDetailsDrawable before Restore writes the exact baselines. They never fail the gate: the engine side is exception-contained.
    internal Action<Renderer> DetailHidden;
    internal Action<Renderer> DetailDrawable;
    internal Action AllDetailsDrawable;

    internal sealed class ShadowLodGroup
    {
        internal readonly HashSet<Renderer> Details = new HashSet<Renderer>();
        internal readonly HashSet<Renderer> Shadows = new HashSet<Renderer>();
        internal bool SwitcherChildren;
        internal bool Suppressed;
    }
    internal bool IsOff => _snapshot != null;
    private string _status = "PC geometry gate not discovered";
    internal string Status { get => _status + RetainedStatus + LightStatus; private set => _status = value; }

    private const BindingFlags Fields = BindingFlags.Public | BindingFlags.NonPublic |
                                        BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
    private readonly HashSet<Renderer> _details = new HashSet<Renderer>();
    // Renderers with enabled writers other than PC bake groups/FTC (windows manager, culling-object toggles,
    // GPU instancing). Hiding them with enabled=false would fight those writers, so they keep forceRenderingOff.
    private readonly HashSet<Renderer> _externalEnabledWriters = new HashSet<Renderer>();
    private readonly HashSet<Renderer> _startupHidden = new HashSet<Renderer>();
    private readonly Dictionary<Renderer, bool> _desiredVisibility = new Dictionary<Renderer, bool>();
    private readonly HashSet<Renderer> _seedSharedMixed = new HashSet<Renderer>();
    private Camera _decodeCamera;
    private double _seedWaitStart = double.NaN;
    private double _seedWaited;
    private bool _desiredSeedRequested;
    private bool _useDesiredSeed;
    private string _seedFallback = "decode readiness not observed";
    private long _seedDecodeGeneration;
    private int _seedCell = -1;
    private int _seedGroupsVisible;
    private int _seedGroupsTotal;

    internal void ObserveGameplayCamera(Camera camera)
    {
        if (camera == null || ReferenceEquals(camera, _decodeCamera))
            return;
        _dynamicGrid.Observe();
        var layout = _preparedLayout ?? new Layout();
        RefreshPreparedWriters();
        var samplers = _preparedSamplers ?? Resources.FindObjectsOfTypeAll<PerfectCullingCrossSceneSampler>();
        foreach (var sampler in samplers)
            if (SceneObject(sampler) && layout.RecomputeJob.GetValue(sampler) is JobHandle pending && !pending.IsCompleted)
                return;
        foreach (var sampler in samplers)
            if (SceneObject(sampler))
                Complete(sampler, layout.RecomputeJob);
        _decodeCamera = camera;
        _seedWaitStart = double.NaN;
        _desiredSeedRequested = false;
        PcDynamicGridPassthrough.NewObserver();
        // A stationary spawn camera may already have selected this cell before observation began.
        // Invalidate only the native cell cache: its next ordinary job must decode it again.
        PerfectCullingCrossSceneSampler.SetCullingCellLocked(null);
    }

    // Completed desired decode gets this long to become ready (startup seed wait, retained details, uncertain followers, lights)
    // before the gate fails open to the applied/native state. Per-frame step budgets stay separate.
    private const double ReadinessTimeout = 5d;
    internal static bool SeedWaitDecision(bool ready, double waited) => ready || waited >= ReadinessTimeout;
    internal bool SeedReady(double now, Camera camera, double windowStart)
    {
        if (double.IsNaN(_seedWaitStart))
            _seedWaitStart = double.IsNaN(windowStart) ? now : windowStart;
        _seedWaited = Math.Max(0d, now - _seedWaitStart);
        bool decoded = PcDynamicGridPassthrough.DesiredReadyAt(camera.transform.position, out _seedDecodeGeneration, out _seedCell, out _seedFallback);
        bool ready = ReferenceEquals(camera, _decodeCamera) && decoded;
        if (!ReferenceEquals(camera, _decodeCamera))
            _seedFallback = "gameplay camera not active";
        if (ready && _preparedComponents != null)
            foreach (var component in _preparedComponents)
            {
                if (!SceneObject(component) || !component.AllowAdaptiveGridMapping)
                    continue;
                lock (_preparedLayout.VisibilityLock.GetValue(component))
                    if (!PcDynamicGridPassthrough.GroupDecoded(component, _preparedLayout.GroupCounterAccessor(component)))
                    {
                        ready = false;
                        _seedFallback = "cross-scene group has no matching completed decode";
                        break;
                    }
            }
        _desiredSeedRequested = ready;
        return SeedWaitDecision(ready, _seedWaited);
    }
    private Snapshot _snapshot;
    private readonly PcDynamicGridPassthrough _dynamicGrid = new PcDynamicGridPassthrough();
    private Snapshot _preparedSnapshot;
    private Layout _preparedLayout;
    private PerfectCullingCamera[] _preparedCameras;
    private PerfectCullingCrossSceneSampler[] _preparedSamplers;
    private PerfectCullingCrossSceneGroup[] _preparedComponents;
    private ScreenDistanceSwitcher[] _preparedSwitchers;
    private readonly List<PerfectCullingBakeGroup> _preparedGroups = new List<PerfectCullingBakeGroup>();
    private readonly HashSet<CullingObject> _preparedLights = new HashSet<CullingObject>();
    private int _preparedGeneration = -1;
    internal static int TopologyGeneration { get; private set; }
    // Camera/sampler lifecycle never changes baked map membership: it only makes the prepared writer arrays stale.
    internal static int WriterGeneration { get; private set; }
    internal static string TopologyMutationSource { get; private set; } = "explicit topology invalidation";
    private static readonly HashSet<PerfectCullingBakeGroup> MapGroups = new HashSet<PerfectCullingBakeGroup>();
    private static PcGeometryGate _activeGate;
    private int _preparedWriterGeneration = -1;
    internal static void TopologyChanged()
    {
        unchecked
        {
            TopologyGeneration++;
        }
    }
    // Cheap refresh of the prepared camera/sampler arrays after writer lifecycle events; never touches bake topology.
    internal bool RefreshPreparedWriters()
    {
        if (_preparedLayout == null || _preparedWriterGeneration == WriterGeneration)
            return false;
        _preparedWriterGeneration = WriterGeneration;
        _preparedCameras = Resources.FindObjectsOfTypeAll<PerfectCullingCamera>();
        _preparedSamplers = Resources.FindObjectsOfTypeAll<PerfectCullingCrossSceneSampler>();
        return true;
    }
    internal static void RecordTopologyMutation(object instance, string method)
    {
        // CullingObject/light/player lifetimes do not change baked map membership.
        // Camera/sampler writers are journalled but stay live: Update feeds the dynamic grid's observation point,
        // and sampler Start only wires its camera/worker state. Neither changes bake groups, renderers or switchers.
        if (instance is PerfectCullingCamera || instance is PerfectCullingCrossSceneSampler)
        {
            unchecked
            {
                WriterGeneration++;
            }
            if (_activeGate?._snapshot != null && instance is Behaviour writer && SceneObject(writer) && method != "OnDestroy")
            {
                var saved = _activeGate._snapshot;
                if (!saved.Writers.ContainsKey(writer))
                    saved.Writers.Add(writer, writer.enabled);
                var layout = _activeGate._preparedLayout;
                if (writer is PerfectCullingCamera)
                    Complete(writer, layout.CameraJob);
                else
                {
                    Complete(writer, layout.WorkerJob);
                    Complete(writer, layout.RecomputeJob);
                }
            }
            return;
        }
        if (instance is PerfectCullingBakeGroup group)
        {
            if (!MapGroups.Contains(group) && !MapGroup(group))
                return;
            string example = "previously registered group (no surviving map renderer)";
            foreach (var renderer in group.renderers ?? Array.Empty<Renderer>())
                if (MapComponent(renderer))
                {
                    example = CoverageLifecycle.Describe(renderer);
                    break;
                }
            TopologyMutationSource = group.GetType().Name + "." + method + ": " + example;
        }
        else if (instance is Component component &&
            (component is PerfectCullingCrossSceneGroup || component is ScreenDistanceSwitcher) && MapComponent(component))
            TopologyMutationSource = CoverageLifecycle.Describe(component) + "." + method;
        else
            return;
        TopologyChanged();
    }
    private static bool MapComponent(Component component) => SceneObject(component) &&
        VisibilityEngine.StartupPreparation.LocationScene(component.gameObject.scene) && component.GetComponentInParent<EFT.Player>(true) == null;
    private static bool MapGroup(PerfectCullingBakeGroup group)
    {
        foreach (var renderer in group.renderers ?? Array.Empty<Renderer>())
            if (MapComponent(renderer))
                return true;
        foreach (var content in group.RuntimeGroupData ?? Array.Empty<PerfectCullingBakeGroup.RuntimeGroupContent>())
            if (MapComponent(content.Renderer))
                return true;
        return false;
    }
    internal bool TopologyValid => _preparedLayout != null && _preparedGeneration == TopologyGeneration;
    internal void ReserveHandoffRenderers(int candidates, int shadows)
    {
        _preparedSnapshot?.Renderers.EnsureCapacity(Owned.Count + candidates + shadows);
    }
    internal void ForgetTopology()
    {
        if (IsOff)
            return;
        _preparedLayout = null;
        _preparedCameras = null;
        _preparedSamplers = null;
        _preparedComponents = null;
        _preparedSwitchers = null;
        _preparedGeneration = -1;
        Owned.Clear();
        Proxies.Clear();
        _details.Clear();
        _externalEnabledWriters.Clear();
        ShadowGroups.Clear();
        ShadowLods.Clear();
        _preparedGroups.Clear();
        _preparedLights.Clear();
        _desiredVisibility.Clear();
        _seedSharedMixed.Clear();
        _decodeCamera = null;
        _seedWaitStart = double.NaN;
        _desiredSeedRequested = _useDesiredSeed = false;
        _dynamicGrid.StopObserving();
        MapGroups.Clear();
        _preparedSnapshot = null;
        _startupHidden.Clear();
        Owned.TrimExcess();
        Proxies.TrimExcess();
        _details.TrimExcess();
        _externalEnabledWriters.TrimExcess();
        ShadowLods.TrimExcess();
        _startupHidden.TrimExcess();
        ShadowGroups.TrimExcess();
        _preparedGroups.TrimExcess();
        _preparedLights.TrimExcess();
    }

    private struct Flags
    {
        internal bool Enabled;
        internal bool Forced;
        internal ShadowCastingMode Shadow;
        internal bool ShadowCaptured;
    }

    private sealed class Snapshot
    {
        internal readonly Dictionary<Behaviour, bool> Writers;
        internal readonly Dictionary<Renderer, Flags> Renderers;
        internal readonly Dictionary<PerfectCullingBakeGroup, bool> Groups;
        internal readonly Dictionary<CullingObject, bool> LightAutocull;
        internal readonly HashSet<CullingObject> WrittenLights;
        internal bool WorkerDisabled;
        internal bool SwitchersAllowed;
        internal Snapshot() : this(0, 0, 0, 0) { }
        internal Snapshot(int writers, int renderers, int groups, int lights)
        {
            Writers = new Dictionary<Behaviour, bool>(writers);
            Renderers = new Dictionary<Renderer, Flags>(renderers);
            Groups = new Dictionary<PerfectCullingBakeGroup, bool>(groups);
            LightAutocull = new Dictionary<CullingObject, bool>(lights);
            WrittenLights = new HashSet<CullingObject>(lights);
        }
    }

    private static class NativeLightLayout
    {
        internal static readonly FieldInfo Worker = RequireField(typeof(CullingObject), "_setComponentsEnabledWorker", typeof(IEnumerator));
    }

    private sealed class Layout
    {
        internal readonly FieldInfo Threads = RequireField(typeof(PerfectCullingCrossSceneSampler), "_workThreads", typeof(Thread[]));
        internal readonly FieldInfo AdaptiveTask = RequireField(typeof(PerfectCullingCrossSceneSampler), "_adaptiveGridUpdateTask", typeof(Task));
        internal readonly FieldInfo CameraJob = RequireField(typeof(PerfectCullingCamera), "lastJobHandle", typeof(JobHandle?));
        internal readonly FieldInfo WorkerJob = RequireField(typeof(PerfectCullingCrossSceneSampler), "_lastWorkerJob", typeof(JobHandle?));
        internal readonly FieldInfo RecomputeJob = RequireField(typeof(PerfectCullingCrossSceneSampler), "_recomputeVisibilityJobHandle", typeof(JobHandle));
        internal readonly FieldInfo Content = RequireField(typeof(PerfectCullingCrossSceneSampler), "_cullingGridContentSwitcher", typeof(CullingGridContentSwitcher), true);
        internal readonly FieldInfo DynamicJob = RequireField(typeof(CullingGridContentSwitcher), "_dynamicVisibilityUpdateJobHandle", typeof(JobHandle));
        internal readonly FieldInfo StaticJob = RequireField(typeof(CullingGridContentSwitcher), "_staticVisibilityJobUpdateHandle", typeof(JobHandle));
        internal readonly FieldInfo SwitcherRenderers = RequireField(typeof(ScreenDistanceSwitcher), "_runtimeRenderers", typeof(Renderer[]));
        internal readonly FieldInfo SwitcherDelegates = RequireField(typeof(ScreenDistanceSwitcher), "_runtimeDelegates", typeof(IBakedLODDelegate[]));
        internal readonly FieldInfo GroupCounter = RequireField(typeof(PerfectCullingCrossSceneGroup), "int_0", typeof(int));
        internal readonly FieldInfo VisibilityLock = RequireField(typeof(PerfectCullingCrossSceneGroup), "lockUpdateVisibilityQueues", typeof(object));
        private Func<PerfectCullingCrossSceneGroup, int> _groupCounterAccessor;
        // Compiled lazily, once per Layout. PrepareTopology builds a new Layout for every TopologyGeneration, so the accessor never
        // outlives it. FieldInfo.GetValue would box an Int32 per read.
        internal Func<PerfectCullingCrossSceneGroup, int> GroupCounterAccessor => _groupCounterAccessor ??= CompileGroupCounter(GroupCounter);

        internal Layout()
        {
            // A new job/thread/task field means this gate no longer proves all writers are drained.
            RequireWorkerLayout(typeof(PerfectCullingCamera), CameraJob);
            RequireWorkerLayout(typeof(PerfectCullingCrossSceneSampler), Threads, AdaptiveTask, WorkerJob, RecomputeJob);
            RequireWorkerLayout(typeof(CullingGridContentSwitcher), DynamicJob, StaticJob);
        }
    }

    internal static bool SceneObject(Component component)
    {
        return component != null && component.gameObject.scene.IsValid() && component.gameObject.scene.isLoaded;
    }

    // Typed field read for PerfectCullingCrossSceneGroup's live visibility counter. Compiled because FieldInfo.GetValue boxes; it is
    // also read from PC's native decode workers, where it must neither allocate nor touch Unity APIs.
    internal static Func<PerfectCullingCrossSceneGroup, int> CompileGroupCounter(FieldInfo counter)
    {
        var component = Expression.Parameter(typeof(PerfectCullingCrossSceneGroup), "component");
        return Expression.Lambda<Func<PerfectCullingCrossSceneGroup, int>>(Expression.Field(component, counter), component).Compile();
    }

    // One live read of a bake membership shared by retained details (label "retained") and light eligibility ("light").
    // False is a transient decode miss (a replacement decode is in flight); a lost membership throws so the caller fails open.
    private static bool TryGroupVisible(PerfectCullingCrossSceneGroup component, PerfectCullingBakeGroup group, object syncRoot,
        Func<PerfectCullingCrossSceneGroup, int> counterOf, string label, out bool visible)
    {
        if (!SceneObject(component) || group == null || syncRoot == null)
            throw new InvalidOperationException(label + " bake membership lost");
        lock (syncRoot)
        {
            int counter = counterOf(component);
            // DecodePrefix invalidates GroupDecoded before callbacks update the live counters.
            // A replacement decode is transient, not a lost-membership/ownership error.
            if (component.AllowAdaptiveGridMapping && !PcDynamicGridPassthrough.GroupDecoded(component, counter))
            {
                visible = false;
                return false;
            }
            visible = group.updateCounter == counter;
            return true;
        }
    }


    private static FieldInfo RequireField(Type type, string name, Type valueType, bool isStatic = false)
    {
        var field = type.GetField(name, Fields);
        if (field == null || field.FieldType != valueType || field.IsStatic != isStatic)
            throw new NotSupportedException("Unsupported PC layout: " + type.FullName + "." + name);
        return field;
    }

    private static void RequireWorkerLayout(Type type, params FieldInfo[] expected)
    {
        foreach (var field in type.GetFields(Fields))
        {
            var t = field.FieldType;
            bool worker = t == typeof(JobHandle) || t == typeof(JobHandle?) ||
                          typeof(Task).IsAssignableFrom(t) || t == typeof(Thread) || t == typeof(Thread[]);
            if (worker && !expected.Contains(field))
                throw new NotSupportedException("Unknown PC worker field: " + type.FullName + "." + field.Name);
        }
    }

    private void Collect(PerfectCullingCrossSceneGroup[] groups, ScreenDistanceSwitcher[] switchers, Layout layout)
    {
        var work = CollectSteps(groups, switchers, layout);
        while (work.MoveNext())
        { }
    }

    private IEnumerator CollectSteps(PerfectCullingCrossSceneGroup[] groups, ScreenDistanceSwitcher[] switchers, Layout layout)
    {
        Owned.Clear();
        Proxies.Clear();
        _details.Clear();
        _externalEnabledWriters.Clear();
        ShadowGroups.Clear();
        ShadowLods.Clear();
        _preparedGroups.Clear();
        _preparedLights.Clear();
        // Fill before any detail is added: a detail is never visible to CanDisable without its writer set.
        var external = CollectExternalEnabledWritersSteps();
        while (external.MoveNext())
            yield return null;
        var collected = new HashSet<PerfectCullingBakeGroup>();
        foreach (var component in groups)
        {
            if (!SceneObject(component))
                continue;
            foreach (var group in component.bakeGroups ?? Array.Empty<PerfectCullingBakeGroup>())
            {
                if (group == null || !collected.Add(group))
                    continue;
                _preparedGroups.Add(group);
                if (MapComponent(component))
                    MapGroups.Add(group);
                foreach (var light in group.cullingLightObjects ?? Array.Empty<CullingObject>())
                {
                    if ((light is CullingLightObject || light is CullingAdvancedLightObject) && SceneObject(light))
                        _preparedLights.Add(light);
                    yield return null;
                }
                var shadowGroup = new ShadowLodGroup();
                ShadowGroups.Add(shadowGroup);
                foreach (var renderer in group.renderers ?? Array.Empty<Renderer>())
                {
                    AddGroupRenderer(renderer, shadowGroup);
                    yield return null;
                }

                foreach (var item in group.RuntimeGroupData ?? Array.Empty<PerfectCullingBakeGroup.RuntimeGroupContent>())
                {
                    AddGroupRenderer(item.Renderer, shadowGroup);
                    yield return null;
                }

                foreach (var renderer in group.runtimeProxies ?? Array.Empty<Renderer>())
                {
                    AddProxy(renderer);
                    yield return null;
                }
                yield return null;
            }
        }
        var children = new HashSet<Renderer>();
        foreach (var switcher in switchers)
        {
            if (!SceneObject(switcher))
                continue;
            var group = new ShadowLodGroup { SwitcherChildren = true };
            ShadowGroups.Add(group);
            foreach (var renderer in (Renderer[])layout.SwitcherRenderers.GetValue(switcher) ?? Array.Empty<Renderer>())
            {
                AddProxy(renderer);
                yield return null;
            }
            foreach (var renderer in switcher.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (SceneObject(renderer))
                {
                    Owned.Add(renderer);
                    children.Add(renderer);
                    if (renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                        group.Shadows.Add(renderer);
                    else
                        group.Details.Add(renderer);
                }
                yield return null;
            }
        }
        foreach (var renderer in children)
        {
            if (renderer != null && !Proxies.Contains(renderer) && renderer.shadowCastingMode != ShadowCastingMode.ShadowsOnly)
                _details.Add(renderer);
            yield return null;
        }
        foreach (var group in ShadowGroups)
        {
            foreach (var renderer in group.Details.ToArray())
            {
                if (Proxies.Contains(renderer))
                    group.Details.Remove(renderer);
                yield return null;
            }
            foreach (var renderer in group.Shadows.ToArray())
            {
                if (Proxies.Contains(renderer))
                    group.Shadows.Remove(renderer);
                else
                    ShadowLods.Add(renderer);
                yield return null;
            }
        }
        int overlaps = 0;
        foreach (var renderer in _details)
        {
            if (Proxies.Contains(renderer))
                overlaps++;
            yield return null;
        }
        if (overlaps != 0)
            throw new InvalidOperationException("Ambiguous PC detail/proxy ownership: " + overlaps);
    }

    private void AddGroupRenderer(Renderer renderer, ShadowLodGroup group)
    {
        if (!SceneObject(renderer))
            return;
        Owned.Add(renderer);
        if (renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
            group.Shadows.Add(renderer);
        else
        {
            _details.Add(renderer);
            group.Details.Add(renderer);
        }
    }

    private void AddProxy(Renderer renderer)
    {
        if (!SceneObject(renderer))
            return;
        Owned.Add(renderer);
        Proxies.Add(renderer);
    }

    internal void Discover()
    {
        if (IsOff)
            throw new InvalidOperationException("Restore PC before rediscovering scene ownership.");
        var work = PrepareTopology();
        while (work.MoveNext())
        { }
        Status = $"PC on: owned={Owned.Count}, details={_details.Count}, proxies={Proxies.Count}";
    }

    // True only for PC details (not shadow proxies/ShadowsOnly casters/loot/panes) whose sole enabled writers are
    // PC's bake groups, which FTC suppresses in D. Everything else must keep forceRenderingOff.
    internal bool CanDisable(Renderer renderer) => renderer != null && _details.Contains(renderer) && !_externalEnabledWriters.Contains(renderer);
    // Shadow-only proxies/LODs may also hide via enabled=false unless another known writer toggles enabled.
    internal bool HasExternalEnabledWriter(Renderer renderer) => renderer != null && _externalEnabledWriters.Contains(renderer);
    // LODGroups written by PC static cells are a separate ownership boundary; hidden-LOD disabling never touches them.
    // The set is captured by CaptureLodGroupsSteps (handoff Snapshot phase); see VisibilityEngine.ResolveDisabledLod for the ordering contract.
    internal bool IsPcLodGroup(LODGroup group) => group != null && _lodGroupOriginals.ContainsKey(group);

    private static Type _gpuInstancerPrefabType;
    private static Type GpuInstancerPrefabType()
    {
        if (_gpuInstancerPrefabType != null)
            return _gpuInstancerPrefabType;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            try
            {
                var type = assembly.GetType("GPUInstancer.GPUInstancerPrefab", false);
                if (type != null)
                    return _gpuInstancerPrefabType = type;
            }
            catch (Exception error)
            {
                // An unreadable assembly cannot hold the type we need; keep probing the rest.
                Log.InfoOnce("pc-gpu-instancer-probe", "GPU Instancer type probe skipped an unreadable assembly (" +
                    assembly.FullName + ": " + error.GetType().Name + "); other assemblies are still probed.");
            }
        return null;
    }

    // Windows manager, CullingObject component/GameObject toggles and GPU-instanced prefabs write enabled/active
    // state outside PC's bake groups, so those renderers are never hidden through enabled.
    private IEnumerator CollectExternalEnabledWritersSteps()
    {
        var buffer = new List<Renderer>();
        foreach (var meshes in Resources.FindObjectsOfTypeAll<PerfectCullingCrossSceneContentMeshes>())
        {
            if (SceneObject(meshes))
                foreach (var renderer in meshes.Windows ?? Array.Empty<Renderer>())
                    if (SceneObject(renderer))
                        _externalEnabledWriters.Add(renderer);
            yield return null;
        }
        foreach (var culling in Resources.FindObjectsOfTypeAll<CullingObject>())
        {
            if (SceneObject(culling))
            {
                if (culling._componentsToTurnOff != null)
                    foreach (var component in culling._componentsToTurnOff)
                        if (component is Renderer renderer && SceneObject(renderer))
                            _externalEnabledWriters.Add(renderer);
                if (culling._gameObjectsToTurnOff != null)
                    foreach (var target in culling._gameObjectsToTurnOff)
                    {
                        if (target == null)
                            continue;
                        target.GetComponentsInChildren<Renderer>(true, buffer);
                        foreach (var renderer in buffer)
                            if (SceneObject(renderer))
                                _externalEnabledWriters.Add(renderer);
                        yield return null;
                    }
            }
            yield return null;
        }
        // DisablerCullingObjectBase has no lists; DisablerCullingObject (its only subclass with them) toggles the same way.
        foreach (var disabler in Resources.FindObjectsOfTypeAll<DisablerCullingObject>())
        {
            if (SceneObject(disabler))
            {
                if (disabler._componentsToTurnOff != null)
                    foreach (var component in disabler._componentsToTurnOff)
                        if (component is Renderer renderer && SceneObject(renderer))
                            _externalEnabledWriters.Add(renderer);
                if (disabler._compsToTurnOffWhoIgnoreInversedColliders != null)
                    foreach (var component in disabler._compsToTurnOffWhoIgnoreInversedColliders)
                        if (component is Renderer renderer && SceneObject(renderer))
                            _externalEnabledWriters.Add(renderer);
                if (disabler._gameObjectsToTurnOff != null)
                    foreach (var target in disabler._gameObjectsToTurnOff)
                    {
                        if (target == null)
                            continue;
                        target.GetComponentsInChildren<Renderer>(true, buffer);
                        foreach (var renderer in buffer)
                            if (SceneObject(renderer))
                                _externalEnabledWriters.Add(renderer);
                        yield return null;
                    }
            }
            yield return null;
        }
        var prefabType = GpuInstancerPrefabType();
        if (prefabType == null)
            yield break;
        foreach (var item in Resources.FindObjectsOfTypeAll(prefabType))
        {
            if (item is Component prefab && SceneObject(prefab))
            {
                prefab.GetComponentsInChildren<Renderer>(true, buffer);
                foreach (var renderer in buffer)
                    if (SceneObject(renderer))
                        _externalEnabledWriters.Add(renderer);
            }
            yield return null;
        }
    }

    internal IEnumerator PrepareTopology()
    {
        // During handoff retain the original snapshot; only membership/writer cursors change.
        if (_snapshot != null)
            FailOpenLights("PC topology changed");
        var previousOwned = _snapshot != null ? new HashSet<Renderer>(Owned) : null;
        _preparedGeneration = -1;
        int generation = TopologyGeneration;
        _preparedLayout = new Layout();
        yield return null;
        _ = NativeLightLayout.Worker;
        yield return null;
        _preparedWriterGeneration = WriterGeneration;
        _preparedCameras = Resources.FindObjectsOfTypeAll<PerfectCullingCamera>();
        yield return null;
        _preparedSamplers = Resources.FindObjectsOfTypeAll<PerfectCullingCrossSceneSampler>();
        yield return null;
        _preparedComponents = Resources.FindObjectsOfTypeAll<PerfectCullingCrossSceneGroup>();
        yield return null;
        _preparedSwitchers = Resources.FindObjectsOfTypeAll<ScreenDistanceSwitcher>();
        yield return null;
        var work = CollectSteps(_preparedComponents, _preparedSwitchers, _preparedLayout);
        while (work.MoveNext())
            yield return null;
        if (_snapshot == null)
            _preparedSnapshot = new Snapshot(_preparedCameras.Length + _preparedSamplers.Length + _preparedComponents.Length + _preparedSwitchers.Length,
                Owned.Count, _preparedGroups.Count, _preparedLights.Count);
        else
        {
            foreach (var renderer in previousOwned)
            {
                if (renderer != null && !Owned.Contains(renderer) && _snapshot.Renderers.TryGetValue(renderer, out var original))
                {
                    DetailDrawable?.Invoke(renderer);
                    renderer.enabled = original.Enabled;
                    renderer.forceRenderingOff = original.Forced;
                    if (original.ShadowCaptured)
                        renderer.shadowCastingMode = original.Shadow;
                    _startupHidden.Remove(renderer);
                }
                yield return null;
            }
            foreach (var writer in _preparedCameras.Cast<Behaviour>().Concat(_preparedSamplers).Concat(_preparedComponents).Concat(_preparedSwitchers))
                if (SceneObject(writer) && !_snapshot.Writers.ContainsKey(writer))
                    _snapshot.Writers.Add(writer, writer.enabled);
            PauseDrain(_snapshot, _preparedCameras, _preparedSamplers, _preparedLayout);
        }
        yield return null;
        _startupHidden.EnsureCapacity(_details.Count);
        yield return null;
        _preparedGeneration = generation;
    }

    private static void Complete(object target, FieldInfo field)
    {
        // Nullable<JobHandle> boxes as either null or JobHandle.
        if (field.GetValue(target) is JobHandle handle)
            handle.Complete();
    }

    private static void DrainLightAutocull(Snapshot saved)
    {
        // Eligibility already reflects PC's applied state. Finish pending component work
        // without replacing that state; the live follower takes over desired eligibility.
        foreach (var pair in saved.LightAutocull)
            if (pair.Key != null)
            {
                saved.WrittenLights.Add(pair.Key);
                DrainNativeLightWorker(pair.Key, NativeLightLayout.Worker);
            }
    }

    private static void SettleLightAutocull(CullingObject light, bool visible)
    {
        var field = NativeLightLayout.Worker;
        for (int attempt = 0; light != null; attempt++)
        {
            if (attempt >= 64)
                throw new NotSupportedException("Native light eligibility replacement did not settle.");
            try
            {
                // Drain before replacing a worker, then verify after callbacks from
                // BOTH drains: a replacement may have changed eligibility again.
                DrainNativeLightWorker(light, field);
                if (light != null && light.IsAutocullVisible != visible)
                    light.SetAutocullVisibility(visible);
            }
            finally
            {
                DrainNativeLightWorker(light, field);
            }
            if (light == null || light.IsAutocullVisible == visible)
                return;
        }
    }

    private static void DrainNativeLightWorker(CullingObject light, FieldInfo field)
    {
        // Only this native iterator is supported: each yield is a per-frame component-switch budget boundary.
        // Bound callback-driven replacement/churn; never leave a scheduled writer behind final renderer flags.
        const int maxWorkers = 64;
        const int maxYields = 65536;
        int yields = 0;
        for (int replacement = 0; light != null; replacement++)
        {
            var worker = (IEnumerator)field.GetValue(light);
            if (worker == null)
                return;
            try
            {
                if (replacement >= maxWorkers)
                    throw new NotSupportedException("Native light component worker replacement did not settle.");
                // Inactive owners never scheduled this worker, or Unity already stopped it on deactivation.
                // Advancing an inert worker could activate children that native code deliberately left inactive.
                if (!light.gameObject.activeInHierarchy)
                    return;
                while (light != null && light.gameObject.activeInHierarchy)
                {
                    if (!worker.MoveNext())
                        break;
                    if (worker.Current != null || ++yields > maxYields)
                        throw new NotSupportedException("Unsupported native light component worker continuation.");
                }
            }
            finally
            {
                if (light != null)
                {
                    // Drain BEFORE stopping: stopping/disposal first can invalidate the continuation.
                    if (light.gameObject.activeInHierarchy)
                        light.StopCoroutine(worker);
                    if (ReferenceEquals(field.GetValue(light), worker))
                        field.SetValue(light, null);
                }
            }
            // Native component callbacks can install a replacement. Settle it too, without clearing it as the old worker.
        }
    }

    internal bool HasStartupHidden(Renderer renderer) => renderer != null && _startupHidden.Contains(renderer);
    internal bool ClaimStartupHidden(Renderer renderer)
    {
        if (renderer == null || !_startupHidden.Remove(renderer))
            return false;
        RecordHandoffOutcome(renderer, "claimed");
        return true;
    }

    // Applied-flags reveal: a disabled LODGroup is re-enabled first (DetailDrawable), then both hide flags are cleared.
    private void ClearHideFlags(Renderer renderer)
    {
        if (!renderer.enabled || renderer.forceRenderingOff)
            DetailDrawable?.Invoke(renderer);
        if (!renderer.enabled)
            renderer.enabled = true;
        if (renderer.forceRenderingOff)
            renderer.forceRenderingOff = false;
    }

    private static int CountSceneObjects(Component[] components)
    {
        int count = 0;
        foreach (var component in components)
            if (SceneObject(component))
                count++;
        return count;
    }

    internal void RestoreUnclaimedStartupVisibility()
    {
        var work = RestoreUnclaimedSteps();
        while (work.MoveNext())
        { }
    }
    internal IEnumerator RestoreUnclaimedSteps()
    {
        foreach (var renderer in _startupHidden)
        {
            if (renderer != null)
            {
                if (_useDesiredSeed)
                    RetainDetail(renderer);
                else
                {
                    // Applied-flags fallback has no certified native desired state:
                    // preserve its previous fail-open unclaimed-detail policy.
                    ClearHideFlags(renderer);
                    RecordHandoffOutcome(renderer, "revealed-unclaimed");
                }
            }
            yield return null;
        }
        _startupHidden.Clear();
        PrepareRetainedSources();
    }

    internal void BeginHandoff()
    {
        BeginPauseDrain();
    }

    private void BeginPauseDrain()
    {
        if (IsOff)
            return;
        if (!TopologyValid)
            Discover();
        // Camera Awake/OnEnable is intentionally not a bake topology mutation.
        // Capture the live writer set at the actual ownership boundary.
        _preparedWriterGeneration = WriterGeneration;
        _preparedCameras = Resources.FindObjectsOfTypeAll<PerfectCullingCamera>();
        _preparedSamplers = Resources.FindObjectsOfTypeAll<PerfectCullingCrossSceneSampler>();
        var layout = _preparedLayout;
        var cameras = _preparedCameras;
        var samplers = _preparedSamplers;
        var components = _preparedComponents;
        var switchers = _preparedSwitchers;
        foreach (var sampler in samplers)
        {
            if (!SceneObject(sampler))
                continue;
            var threads = (Thread[])layout.Threads.GetValue(sampler);
            if (threads != null && threads.Any(t => t != null && t.IsAlive))
                throw new NotSupportedException("Live legacy PC worker threads: reversible runtime gate refused.");
            var task = (Task)layout.AdaptiveTask.GetValue(sampler);
            if (task != null && !task.IsCompleted)
                throw new InvalidOperationException("PC adaptive grid task is pending; retry after initialization settles.");
            if (task != null && (task.IsFaulted || task.IsCanceled))
                throw new InvalidOperationException("PC adaptive grid initialization failed; geometry gate refused.");
        }
        var saved = _preparedSnapshot ??
            new Snapshot(cameras.Length + samplers.Length + components.Length + switchers.Length, Owned.Count, _preparedGroups.Count, _preparedLights.Count);
        _preparedSnapshot = null;
        saved.WorkerDisabled = PerfectCullingCrossSceneSampler.disableWorkThread;
        saved.SwitchersAllowed = ScreenDistanceSwitcher.AllowRuntimeUpdate;
        foreach (var writer in cameras.Cast<Behaviour>().Concat(samplers).Concat(components).Concat(switchers))
            if (SceneObject(writer) && !saved.Writers.ContainsKey(writer))
                saved.Writers.Add(writer, writer.enabled);
        _snapshot = saved;
        ResetRetainedBoundary();
        ResetLightEligibility();
        _handoffOutcomes.Clear();
        _handoffOutcomes.EnsureCapacity(_details.Count);
        _activeGate = this;
        try
        {
            PauseDrain(saved, cameras, samplers, layout);
            SafeLog("PC static cell inventory at D handoff: pc_static_cells=" + CensusStaticCells());
            _dynamicGrid.Engage();
            _useDesiredSeed = _desiredSeedRequested && _decodeCamera != null &&
                PcDynamicGridPassthrough.DesiredReadyAt(_decodeCamera.transform.position, out _seedDecodeGeneration, out _seedCell, out _seedFallback);
            CaptureDesiredVisibility(components, switchers, layout);
            Log.Debug("PC dynamic grid kept live for observed players/bots: samplers=" + CountSceneObjects(samplers) +
                ", cameras=" + CountSceneObjects(cameras) + ", suppressed static writers=[" + PcDynamicGridPassthrough.SuppressedWriters + "]");
        }
        catch
        {
            Restore();
            throw;
        }
    }

    private static void PauseDrain(Snapshot saved, PerfectCullingCamera[] cameras, PerfectCullingCrossSceneSampler[] samplers, Layout layout)
    {
        // Keep camera membership/callbacks, observation points and sampler Update/LateUpdate alive.
        // Main-thread transitions cannot submit new jobs while these existing jobs are drained.
        // In particular, never change disableWorkThread: RecomputeVisibilityJob must advance CullingCellId.
        foreach (var pair in saved.Writers)
            if (pair.Key != null && !(pair.Key is PerfectCullingCamera) && !(pair.Key is PerfectCullingCrossSceneSampler) && pair.Key.enabled)
                pair.Key.enabled = false;
        ScreenDistanceSwitcher.AllowRuntimeUpdate = false;
        foreach (var camera in cameras)
            if (SceneObject(camera))
                Complete(camera, layout.CameraJob);
        foreach (var sampler in samplers)
        {
            if (!SceneObject(sampler))
                continue;
            Complete(sampler, layout.WorkerJob);
            Complete(sampler, layout.RecomputeJob);
        }
        var content = layout.Content.GetValue(null);
        if (content != null)
        {
            Complete(content, layout.DynamicJob);
            Complete(content, layout.StaticJob);
        }
    }

    // Native writers compose: bake-group occlusion writes renderer.enabled, switcher content writes
    // forceRenderingOff and static cells write LODGroup.enabled. Shared bake groups are last-writer-wins
    // (UpdateSwitchQueues deactivates before activating, and a group that stays visible never rewrites),
    // so from a converged state any non-visible group hides a shared renderer. Every source therefore
    // combines with AND; over-hides are corrected by Hi-Z's immediate visible/uncertain reveal.
    private void AddDesiredMembership(Renderer renderer, bool visible, bool bakeGroup = false, RetainedSource source = default)
    {
        if (renderer == null || !_details.Contains(renderer))
            return;
        if (_buildingRetainedSources)
        {
            if (_retainedDetails.TryGetValue(renderer, out var retained))
                retained.Sources.Add(source);
            AddFollowSource(renderer, source);
        }
        // Membership-only capture (retained/follower sources) must never rewrite the seed's desired map or counters.
        if (_buildingRetainedSources)
            return;
        if (_desiredVisibility.TryGetValue(renderer, out bool previous))
        {
            if (bakeGroup && previous != visible)
                _seedSharedMixed.Add(renderer);
            visible &= previous;
        }
        _desiredVisibility[renderer] = visible;
    }

    private void AddDesiredGroup(PerfectCullingBakeGroup group, bool visible, bool bakeGroup = false, RetainedSource source = default)
    {
        // Toggle consumes the live RuntimeGroupData prefix, not spare array capacity.
        var content = group.RuntimeGroupData;
        if (content != null)
            for (int i = 0; i < group.runtimeGroupDataSize; i++)
                AddDesiredMembership(content[i].Renderer, visible, bakeGroup, source);
        else
            foreach (var renderer in group.renderers ?? Array.Empty<Renderer>())
                AddDesiredMembership(renderer, visible, bakeGroup, source);
    }

    private void CaptureDesiredVisibility(PerfectCullingCrossSceneGroup[] components, ScreenDistanceSwitcher[] switchers, Layout layout)
    {
        if (!_buildingRetainedSources)
        {
            _desiredVisibility.Clear();
            _seedSharedMixed.Clear();
            _seedGroupsVisible = _seedGroupsTotal = 0;
        }
        foreach (var component in components ?? Array.Empty<PerfectCullingCrossSceneGroup>())
        {
            if (!SceneObject(component))
                continue;
            lock (layout.VisibilityLock.GetValue(component))
            {
                int counter = layout.GroupCounterAccessor(component);
                if (component.AllowAdaptiveGridMapping && (_buildingRetainedSources || _useDesiredSeed) && !PcDynamicGridPassthrough.GroupDecoded(component, counter))
                {
                    if (_buildingRetainedSources)
                        _membershipUndecoded = true;
                    else
                    {
                        _useDesiredSeed = false;
                        _seedFallback = "cross-scene group has no matching completed decode";
                    }
                }
                foreach (var group in component.bakeGroups ?? Array.Empty<PerfectCullingBakeGroup>())
                {
                    if (group == null)
                        continue;
                    bool visible = group.updateCounter == counter;
                    if (!_buildingRetainedSources)
                    {
                        _seedGroupsTotal++;
                        if (visible)
                            _seedGroupsVisible++;
                    }
                    AddDesiredGroup(group, visible, true, new RetainedSource { Component = component, Group = group });
                }
            }
        }
        // Switcher and static-cell sources can hide but never reveal what bake groups hide.
        foreach (var switcher in switchers ?? Array.Empty<ScreenDistanceSwitcher>())
        {
            if (!SceneObject(switcher))
                continue;
            if (ScreenDistanceSwitcher.IsRuntimeModeUpdate)
            {
                // Runtime delegates address content groups which can live outside the switcher's
                // hierarchy. BakedLodContent overrides this callback with a no-op.
                foreach (var item in (IBakedLODDelegate[])layout.SwitcherDelegates.GetValue(switcher) ?? Array.Empty<IBakedLODDelegate>())
                    if (item is PerfectCullingCrossSceneContent content && !(content is BakedLodContent) && content.RuntimeCullingGroup != null)
                        foreach (var group in content._bakeGroups ?? Array.Empty<PerfectCullingBakeGroup>())
                            if (group != null)
                                AddDesiredGroup(group, !switcher.IsAutocullVisible, false, new RetainedSource { Switcher = switcher });
            }
            else
            {
                // Native Show(proxyVisible) forces detail children OFF when the proxy is visible.
                foreach (var renderer in switcher.GetComponentsInChildren<MeshRenderer>(true))
                    AddDesiredMembership(renderer, !switcher.IsAutocullVisible, false, new RetainedSource { Switcher = switcher });
            }
        }
        // Content-switcher static entries carry eligibility independently of the bake-group queues.
        // A null native list_0 (before PrepareStaticContent and after Dispose) walks as empty; UpdateStaticObjects skips it too.
        foreach (var cell in StaticCellWalk.Open())
            foreach (var lodGroup in cell._lodGroups)
                if (SceneObject(lodGroup))
                    foreach (var lod in lodGroup.GetLODs())
                        foreach (var renderer in lod.renderers)
                            AddDesiredMembership(renderer, cell.IsAutocullVisible, false, new RetainedSource { Cell = cell });
    }

    internal void RefreshDesiredSeed()
    {
        if (!_useDesiredSeed)
            return;
        if (_decodeCamera != null && !PcDynamicGridPassthrough.DesiredReadyAt(_decodeCamera.transform.position, out _seedDecodeGeneration, out _seedCell, out _seedFallback))
        {
            _useDesiredSeed = false;
            return;
        }
        CaptureDesiredVisibility(_preparedComponents, _preparedSwitchers, _preparedLayout);
    }

    private void HandoffGeometry(Snapshot saved, PerfectCullingCrossSceneGroup[] components,
        ScreenDistanceSwitcher[] switchers, Layout layout, bool keepVisibility)
    {
        // Fixture callers may provide their own arrays; runtime reuses prepared topology.
        if (ReferenceEquals(components, _preparedComponents))
        {
            if (!TopologyValid)
                throw new InvalidOperationException("PC topology changed while pausing native writers.");
        }
        else
            Collect(components, switchers, layout);
        var snapshotWork = SnapshotGeometrySteps(saved);
        while (snapshotWork.MoveNext())
        { }
        PrepareLightEligibility(components, layout, saved);
        Lights(saved);
        ReconcileGeometry(saved, keepVisibility);
    }

    internal void CaptureRendererBaseline(Renderer renderer)
    {
        CaptureRendererBaseline(_snapshot, renderer);
    }
    private static void CaptureRendererBaseline(Snapshot saved, Renderer renderer)
    {
        if (renderer != null && !saved.Renderers.ContainsKey(renderer))
            saved.Renderers.Add(renderer, new Flags
            {
                Enabled = renderer.enabled,
                Forced = renderer.forceRenderingOff,
                Shadow = renderer.shadowCastingMode,
                ShadowCaptured = true
            });
    }
    internal IEnumerator SnapshotSteps() => SnapshotGeometrySteps(_snapshot);
    private IEnumerator SnapshotGeometrySteps(Snapshot saved)
    {
        var lods = CaptureLodGroupsSteps();
        while (lods.MoveNext())
            yield return null;
        foreach (var group in _preparedGroups)
        {
            if (group != null && !saved.Groups.ContainsKey(group))
                saved.Groups.Add(group, group.isGroupEnabled);
            yield return null;
        }
        foreach (var renderer in _details)
        {
            CaptureRendererBaseline(saved, renderer);
            yield return null;
        }
        foreach (var renderer in Proxies)
        {
            CaptureRendererBaseline(saved, renderer);
            yield return null;
        }
        foreach (var renderer in ShadowLods)
        {
            CaptureRendererBaseline(saved, renderer);
            yield return null;
        }
        foreach (var light in _preparedLights)
        {
            if (SceneObject(light) && !saved.LightAutocull.ContainsKey(light))
                saved.LightAutocull.Add(light, light.IsAutocullVisible);
            yield return null;
            if (SceneObject(light) && light._componentsToTurnOff != null)
                foreach (var component in light._componentsToTurnOff)
                {
                    if (component is Renderer renderer)
                        CaptureRendererBaseline(saved, renderer);
                    yield return null;
                }
        }
    }
    internal IEnumerator LightSteps()
    {
        var saved = _snapshot;
        PrepareLightEligibility(_preparedComponents, _preparedLayout, saved);
        foreach (var pair in saved.LightAutocull)
        {
            var light = pair.Key;
            if (light == null)
            {
                yield return null;
                continue;
            }
            saved.WrittenLights.Add(light);
            // Drain existing/replacement native continuations, but never release eligibility.
            var work = DrainNativeLightWorkerSteps(light, NativeLightLayout.Worker);
            try
            {
                while (work.MoveNext())
                    yield return null;
            }
            finally
            {
                (work as IDisposable)?.Dispose();
            }
            if (_lightHistory.TryGetValue(light, out var state))
                ValidateLightOwnership(light, state, saved);
            yield return null;
        }
    }
    private static IEnumerator DrainNativeLightWorkerSteps(CullingObject light, FieldInfo field)
    {
        const int maxWorkers = 64;
        const int maxYields = 65536;
        int yields = 0;
        for (int replacement = 0; light != null; replacement++)
        {
            var worker = (IEnumerator)field.GetValue(light);
            if (worker == null)
                yield break;
            if (replacement >= maxWorkers)
                throw new NotSupportedException("Native light component worker replacement did not settle.");
            // Take scheduling ownership while retaining the native iterator identity.
            // Unity must not also advance it between our budgeted continuations.
            if (light.gameObject.activeInHierarchy)
                light.StopCoroutine(worker);
            bool settled = false;
            try
            {
                // Retain ownership even after the field changes: the displaced
                // iterator still contains writes and must finish before its replacement.
                while (light != null && light.gameObject.activeInHierarchy)
                {
                    if (!worker.MoveNext())
                        break;
                    if (worker.Current != null || ++yields > maxYields)
                        throw new NotSupportedException("Unsupported native light component worker continuation.");
                    var next = (IEnumerator)field.GetValue(light);
                    if (next != null && !ReferenceEquals(next, worker))
                        light.StopCoroutine(next);
                    yield return null;
                }
                settled = true;
            }
            finally
            {
                if (light != null)
                {
                    // Disposal is the emergency cancellation path. Exhaust this
                    // exact iterator BEFORE losing the only reference to it, even
                    // when native callbacks replaced the worker field mid-slice.
                    try
                    {
                        if (!settled && light.gameObject.activeInHierarchy)
                            while (light != null && light.gameObject.activeInHierarchy && worker.MoveNext())
                                if (worker.Current != null || ++yields > maxYields)
                                    throw new NotSupportedException("Unsupported native light component worker continuation.");
                    }
                    finally
                    {
                        if (light != null)
                        {
                            if (light.gameObject.activeInHierarchy)
                                light.StopCoroutine(worker);
                            if (ReferenceEquals(field.GetValue(light), worker))
                                field.SetValue(light, null);
                            var replacementWorker = (IEnumerator)field.GetValue(light);
                            if (replacementWorker != null && !ReferenceEquals(replacementWorker, worker) && light.gameObject.activeInHierarchy)
                                light.StopCoroutine(replacementWorker);
                        }
                    }
                }
            }
            yield return null;
        }
    }
    internal IEnumerator ReconcileSteps(bool keepVisibility) => ReconcileGeometrySteps(_snapshot, keepVisibility);
    private void Lights(Snapshot saved)
    {
        DrainLightAutocull(saved);
        foreach (var pair in _lightHistory)
            ValidateLightOwnership(pair.Key, pair.Value, saved);
    }
    private int ReconcileGeometry(Snapshot saved, bool keepVisibility)
    {
        var work = ReconcileGeometrySteps(saved, keepVisibility);
        while (work.MoveNext())
        { }
        return _restoredDetails;
    }
    private int _restoredDetails;
    private IEnumerator ReconcileGeometrySteps(Snapshot saved, bool keepVisibility)
    {
        _restoredDetails = 0;
        int appliedHidden = 0;
        int seedHidden = 0;
        int desiredHidden = 0;
        int desiredOnlyHidden = 0;
        if (!keepVisibility)
        {
            // Startup retention (active or suspended) stops for this boundary; followers only lose their stale index:
            // they are revealed and a later valid preparation re-derives the membership.
            if (_retainedSuspended || AnyStartupActive())
                FailOpenRetained("PC topology reconciliation");
            else if (_followOrder.Count > 0 || _followHeads.Count > 0 || _retainedDetails.Count > 0)
                ClearFollowers();
        }
        foreach (var renderer in _details)
        {
            if (renderer != null)
            {
                _retainedHistory.TryGetValue(renderer, out var retained);
                if (retained != null && (retained.Transferred || !retained.OwnEnabled || !retained.OwnForced || !ValidateRetainedOwnership(renderer, retained)))
                {
                    yield return null;
                    continue;
                }
                var original = saved.Renderers[renderer];
                bool applied = !original.Enabled || original.Forced;
                if (applied)
                    appliedHidden++;
                bool desired = _useDesiredSeed && _desiredVisibility.TryGetValue(renderer, out bool visible) && !visible;
                if (desired)
                {
                    desiredHidden++;
                    if (!applied)
                        desiredOnlyHidden++;
                }
                // Desired visibility can over-report: native group toggles are last-writer-wins.
                // Never reveal PC hides at handoff; the first complete Hi-Z snapshot reveals
                // visible/uncertain details immediately without a cap (brief pop-in accepted).
                // Hidden occluders only remove depth, so retaining stale hides is conservative.
                // Desired-only seeds of PC details use PC's own enabled=false (renderer leaves Unity's cull scene);
                // details with other enabled writers keep forceRenderingOff. Engine ShadowsOnly preservation applies after the claim.
                bool hidden = applied || desired;
                if (keepVisibility && hidden)
                {
                    // Baseline was captured before any writes. Own newly hidden flags ourselves;
                    // never wait for PC's throttled renderer queue to catch up.
                    if (applied)
                    {
                        if (renderer.enabled != original.Enabled)
                            renderer.enabled = original.Enabled;
                        if (renderer.forceRenderingOff != original.Forced)
                            renderer.forceRenderingOff = original.Forced;
                    }
                    else if (CanDisable(renderer))
                    {
                        if (renderer.enabled)
                            renderer.enabled = false;
                    }
                    else if (!renderer.forceRenderingOff)
                        renderer.forceRenderingOff = true;
                    seedHidden++;
                    _startupHidden.Add(renderer);
                    if (!_handoffOutcomes.ContainsKey(renderer))
                        _handoffOutcomes.Add(renderer, "none");
                }
                else
                {
                    if (applied)
                        _restoredDetails++;
                    if (!RevealRetainedHistory(renderer))
                        ClearHideFlags(renderer);
                }
                if (retained != null)
                {
                    retained.ExpectedEnabled = renderer.enabled;
                    retained.ExpectedForced = renderer.forceRenderingOff;
                }
            }
            yield return null;
        }
        foreach (var renderer in Proxies)
        {
            if (renderer != null && renderer.enabled)
                renderer.enabled = false;
            // Proxies stay suppressed for the whole D boundary; tell the engine so their LODGroups can count them (HidesDetail).
            if (renderer != null && !renderer.enabled)
                DetailHidden?.Invoke(renderer);
            yield return null;
        }
        var lods = EnableLodGroupsSteps();
        while (lods.MoveNext())
            yield return null;
        Status = $"PC geometry off: writers={saved.Writers.Count}, details={_details.Count}, proxies={Proxies.Count}, " +
            $"lights={saved.LightAutocull.Count}, restoredSuppressedDetails={_restoredDetails}, startupHidden={_startupHidden.Count}";
        if (keepVisibility)
            _status += $"; seed source={(_useDesiredSeed ? "pc-desired" : "applied-flags(fallback: " + _seedFallback + ")")}, " +
                $"groups desired-visible {_seedGroupsVisible}/{_seedGroupsTotal}, details hidden {seedHidden}, applied-hidden {appliedHidden}, " +
                $"desired-hidden {desiredHidden}, desired-only-hidden {desiredOnlyHidden}, shared-group-mixed {_seedSharedMixed.Count}, " +
                $"decode generation {_seedDecodeGeneration} cell {_seedCell}, waited {_seedWaited:F3} s";
        _status += LodGroupStatus;
        _seedSharedMixed.Clear();
        _seedSharedMixed.TrimExcess();
    }

    internal void Restore()
    {
        _startupHidden.Clear();
        var saved = _snapshot;
        if (saved == null)
            return;
        // The baseline writes below make hidden details drawable: every disabled LODGroup is re-enabled first.
        AllDetailsDrawable?.Invoke();
        int destroyedRenderers = 0;
        int destroyedWriters = 0;
        int destroyedLights = 0;
        int failures = 0;
        int mismatches = 0;
        bool liveGrid = _dynamicGrid.IsInstalled;
        try
        {
            // Unlike the old all-writers freeze, dynamic jobs can have run since engagement.
            // Keep interception active until they settle and the final native renderer flags are restored.
            if (liveGrid)
            {
                try
                {
                    RefreshPreparedWriters();
                    PauseDrain(saved, _preparedCameras, _preparedSamplers, _preparedLayout);
                }
                catch (Exception)
                {
                    failures++;
                }
            }
            // Restore native eligibility before final renderer flags, and always before PC writers resume.
            foreach (var pair in saved.LightAutocull)
            {
                if (pair.Key == null)
                {
                    destroyedLights++;
                    continue;
                }
                if (!NeedsLightDrain(pair.Key, saved))
                    continue;
                try
                {
                    // Even a relinquished light can retain a displaced/replacement worker.
                    // Finish its native component writes without changing external eligibility
                    // before restoring final renderer baselines.
                    DrainNativeLightWorker(pair.Key, NativeLightLayout.Worker);
                    if (!saved.WrittenLights.Contains(pair.Key) || !CanRestoreLight(pair.Key, saved))
                        continue;
                    SettleLightAutocull(pair.Key, pair.Value);
                    if (pair.Key.IsAutocullVisible != pair.Value)
                        mismatches++;
                }
                catch (Exception)
                {
                    failures++;
                }
            }
            foreach (var pair in saved.Renderers)
            {
                if (pair.Key == null)
                {
                    destroyedRenderers++;
                    continue;
                }
                try
                {
                    if (!RestoreRetainedBaseline(pair.Key))
                    {
                        if (pair.Key.enabled != pair.Value.Enabled)
                            pair.Key.enabled = pair.Value.Enabled;
                        if (pair.Key.forceRenderingOff != pair.Value.Forced)
                            pair.Key.forceRenderingOff = pair.Value.Forced;
                        if (pair.Key.enabled != pair.Value.Enabled || pair.Key.forceRenderingOff != pair.Value.Forced)
                            mismatches++;
                        if (pair.Value.ShadowCaptured && pair.Key.shadowCastingMode != pair.Value.Shadow)
                            pair.Key.shadowCastingMode = pair.Value.Shadow;
                    }
                }
                catch (Exception)
                {
                    failures++;
                }
            }
            foreach (var pair in saved.Groups)
            {
                try
                {
                    if (pair.Key.isGroupEnabled != pair.Value)
                        pair.Key.isGroupEnabled = pair.Value;
                    if (pair.Key.isGroupEnabled != pair.Value)
                        mismatches++;
                }
                catch (Exception)
                {
                    failures++;
                }
            }
        }
        finally
        {
            failures += RestoreLodGroups();
            // Scene unload may destroy snapshot objects. Never retain global freezes because of that loss.
            if (ReferenceEquals(_activeGate, this))
                _activeGate = null;
            if (liveGrid)
            {
                // Data continued advancing, but PC's applied flags/queues may differ from the exact
                // restored baseline. Force a fresh desired-set/queue rebuild at the current observer.
                try
                {
                    PerfectCullingCrossSceneSampler.SetCullingCellLocked(null);
                }
                catch (Exception)
                {
                    failures++;
                }
            }
            try
            {
                _dynamicGrid.Release();
            }
            catch (Exception)
            {
                failures++;
            }
            ScreenDistanceSwitcher.AllowRuntimeUpdate = saved.SwitchersAllowed;
            PerfectCullingCrossSceneSampler.disableWorkThread = saved.WorkerDisabled;
            foreach (var pair in saved.Writers.OrderBy(p => p.Key is PerfectCullingCamera ? 1 : 0))
            {
                if (pair.Key == null)
                {
                    destroyedWriters++;
                    continue;
                }
                try
                {
                    if (pair.Key.enabled != pair.Value)
                        pair.Key.enabled = pair.Value;
                    // Previously OnEnable did this when cameras resumed; live cameras never left AllCameras.
                    if (liveGrid && pair.Value && pair.Key is PerfectCullingCamera camera)
                        camera.SetDirty();
                }
                catch (Exception)
                {
                    failures++;
                }
            }
            _snapshot = null;
            ClearRetainedDetails();
            ClearLightEligibility();
            Status = $"PC restored: flags={saved.Renderers.Count}, lights={saved.LightAutocull.Count}, destroyedLights={destroyedLights}, " +
                $"destroyedRenderers={destroyedRenderers}, destroyedWriters={destroyedWriters}, mismatches={mismatches}, failures={failures}; " +
                "global gates released, cameras restored last" + LodGroupStatus;
        }
    }
}
