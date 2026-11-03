using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.Engine;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.PerfectCulling;

// Main-thread only. The caller must restore its own HiZ flags before any gate transition.
/// <summary>
/// The boundary owner of Perfect Culling's map geometry: discovered membership, the captured <see cref="Snapshot"/> and the restore. The work is split
/// along its seams into owned sub-objects: <see cref="PcTopologyCollector"/> (discovery), <see cref="PcDesiredSeed"/> (desired visibility),
/// <see cref="PcSnapshotCapture"/> (snapshot), <see cref="PcHandoff"/> (reconcile and unclaimed details) and <see cref="PcRestore"/> (exact restore).
/// The gate keeps the state they share and the surface the engine calls.
/// </summary>
internal sealed class PcGeometryGate
{
    #region Ownership lists and handoff outcomes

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
    internal void RecordHandoffOutcome(Renderer renderer, string outcome)
    {
        // Runtime transitions can update existing seeds only, never grow the map.
        if (renderer != null && _handoffOutcomes.ContainsKey(renderer))
            _handoffOutcomes[renderer] = outcome;
    }

    /// <summary>Seeds the renderer's handoff outcome as "none" unless it already has one.</summary>
    /// <param name="renderer">The seeded renderer.</param>
    internal void SeedHandoffOutcome(Renderer renderer)
    {
        if (!_handoffOutcomes.ContainsKey(renderer))
            _handoffOutcomes.Add(renderer, "none");
    }

    #endregion

    #region Hold observer

    // Engine DisabledLods observer (IPcGateHoldObserver) and the retained-detail log sink; bound and cleared together, null otherwise.
    private IPcGateHoldObserver _holdObserver;
    private Action<string> _retainedLog;
    internal IPcGateHoldObserver HoldObserver => _holdObserver;
    internal void BindHoldObserver(IPcGateHoldObserver observer, Action<string> retainedLog)
    {
        _holdObserver = observer;
        _retainedLog = retainedLog;
    }
    // Clears both only while `expected` is still the bound observer: a newer owner's binding survives the older owner's teardown.
    internal void UnbindHoldObserver(IPcGateHoldObserver expected)
    {
        if (expected == null || !ReferenceEquals(_holdObserver, expected))
            return;
        _holdObserver = null;
        _retainedLog = null;
    }
    // Observers and log sinks never throw into the gate or its callers (including native workers).
    internal void SafeLog(string message)
    {
        try
        {
            _retainedLog?.Invoke(message);
        }
        catch (Exception error)
        {
            Log.InfoOnce("pc-gate-log-sink", "PC gate log sink threw " + error.GetType().Name + "; the failing message was dropped.");
        }
    }

    #endregion

    #region Sub-owners

    internal PcRetainedDetails Retained { get; }
    internal PcLightEligibility Lights { get; }
    internal PcLodGroupOwnership LodGroups { get; }

    /// <summary>The desired-visibility seed: observed camera, readiness wait and the captured desired map.</summary>
    internal readonly PcDesiredSeed Seed;
    private readonly PcTopologyCollector _collector;
    private readonly PcSnapshotCapture _capture;
    private readonly PcHandoff _handoff;
    private readonly PcRestore _restore;

    internal PcGeometryGate()
    {
        Retained = new PcRetainedDetails(this);
        Lights = new PcLightEligibility(this);
        LodGroups = new PcLodGroupOwnership();
        Seed = new PcDesiredSeed(this);
        _collector = new PcTopologyCollector(Owned, Proxies, ShadowGroups, ShadowLods, _details, _externalEnabledWriters, _preparedGroups, _preparedLights);
        _capture = new PcSnapshotCapture(this);
        _handoff = new PcHandoff(this, _capture);
        _restore = new PcRestore(this);
    }

    #endregion

    /// <summary>One PC bake group's (or switcher's) detail and shadow renderers, with the suppression state the shadow policy mirrors into it.</summary>
    internal sealed class ShadowLodGroup
    {
        private readonly HashSet<Renderer> _details = new HashSet<Renderer>();
        private readonly HashSet<Renderer> _shadows = new HashSet<Renderer>();

        /// <summary>A group with no switcher children.</summary>
        internal ShadowLodGroup() { }

        /// <summary>A group over a switcher's renderers or a bake group's.</summary>
        /// <param name="switcherChildren">Whether the members are a switcher's children.</param>
        internal ShadowLodGroup(bool switcherChildren) => SwitcherChildren = switcherChildren;

        /// <summary>Whether the members are a switcher's children.</summary>
        internal bool SwitcherChildren { get; }

        /// <summary>Whether the shadow policy currently suppresses the group's shadow renderers.</summary>
        internal bool Suppressed { get; private set; }

        /// <summary>The detail (non-ShadowsOnly) renderers.</summary>
        internal PcViews.SetView<Renderer> Details => new PcViews.SetView<Renderer>(_details);

        /// <summary>The ShadowsOnly renderers.</summary>
        internal PcViews.SetView<Renderer> Shadows => new PcViews.SetView<Renderer>(_shadows);

        /// <summary>Adds a detail renderer.</summary>
        /// <param name="renderer">The renderer.</param>
        internal void AddDetail(Renderer renderer) => _details.Add(renderer);

        /// <summary>Adds a ShadowsOnly renderer.</summary>
        /// <param name="renderer">The renderer.</param>
        internal void AddShadow(Renderer renderer) => _shadows.Add(renderer);

        /// <summary>Removes a detail renderer.</summary>
        /// <param name="renderer">The renderer.</param>
        internal void RemoveDetail(Renderer renderer) => _details.Remove(renderer);

        /// <summary>Removes a ShadowsOnly renderer.</summary>
        /// <param name="renderer">The renderer.</param>
        internal void RemoveShadow(Renderer renderer) => _shadows.Remove(renderer);

        /// <summary>Records whether the group's shadow renderers are suppressed.</summary>
        /// <param name="value">The new state.</param>
        internal void SetSuppressed(bool value) => Suppressed = value;
    }

    #region Membership and status

    internal bool IsOff => _snapshot != null;
    private string _status = "PC geometry gate not discovered";
    internal string Status => _status + Retained.RetainedStatus + Lights.LightStatus;

    /// <summary>Replaces the gate's own status text.</summary>
    /// <param name="status">The new text.</param>
    internal void SetStatus(string status) => _status = status;

    /// <summary>Appends to the gate's own status text.</summary>
    /// <param name="text">The text to append.</param>
    internal void AppendStatus(string text) => _status += text;

    private readonly HashSet<Renderer> _details = new HashSet<Renderer>();
    // Renderers with enabled writers other than PC bake groups/FTC (windows manager, culling-object toggles,
    // GPU instancing). Hiding them with enabled=false would fight those writers, so they keep forceRenderingOff.
    private readonly HashSet<Renderer> _externalEnabledWriters = new HashSet<Renderer>();
    private readonly HashSet<Renderer> _startupHidden = new HashSet<Renderer>();

    /// <summary>The PC detail renderers.</summary>
    internal PcViews.SetView<Renderer> Details => new PcViews.SetView<Renderer>(_details);

    /// <summary>The details the handoff hid that the engine has not claimed yet.</summary>
    internal PcViews.SetView<Renderer> StartupHidden => new PcViews.SetView<Renderer>(_startupHidden);

    /// <summary>The discovered bake groups, in discovery order.</summary>
    internal PcViews.ListView<PerfectCullingBakeGroup> PreparedGroups => new PcViews.ListView<PerfectCullingBakeGroup>(_preparedGroups);

    /// <summary>The discovered PC light objects.</summary>
    internal PcViews.SetView<CullingObject> PreparedLights => new PcViews.SetView<CullingObject>(_preparedLights);

    /// <summary>Marks a detail as hidden by the handoff and not yet claimed by the engine.</summary>
    /// <param name="renderer">The detail.</param>
    internal void HoldAtStartup(Renderer renderer) => _startupHidden.Add(renderer);

    /// <summary>Forgets every unclaimed startup-hidden detail.</summary>
    internal void ClearStartupHidden() => _startupHidden.Clear();

    #endregion

    #region Decode observation and readiness

    internal void ObserveGameplayCamera(Camera camera)
    {
        if (camera == null || Seed.IsObserving(camera))
            return;
        PcDecodeObserver.Observe(this);
        var layout = _preparedLayout ?? new PcLayout();
        RefreshPreparedWriters();
        var samplers = _preparedSamplers ?? Resources.FindObjectsOfTypeAll<PerfectCullingCrossSceneSampler>();
        foreach (var sampler in samplers)
            if (SceneObject(sampler) && layout.RecomputeJob.GetValue(sampler) is JobHandle pending && !pending.IsCompleted)
                return;
        foreach (var sampler in samplers)
            if (SceneObject(sampler))
                PcNativeDrain.Complete(sampler, layout.RecomputeJob);
        Seed.BeginObserving(camera);
        PcDecodeObserver.NewObserver();
        // A stationary spawn camera may already have selected this cell before observation began.
        // Invalidate only the native cell cache: its next ordinary job must decode it again.
        PerfectCullingCrossSceneSampler.SetCullingCellLocked(null);
    }

    // Completed desired decode gets this long to become ready (startup seed wait, retained details, uncertain followers, lights)
    // before the gate fails open to the applied/native state. Per-frame step budgets stay separate.
    internal const double ReadinessTimeout = 5d;
    internal static bool SeedWaitDecision(bool ready, double waited) => ready || waited >= ReadinessTimeout;
    internal bool SeedReady(double now, Camera camera, double windowStart) =>
        Seed.SeedReady(now, camera, windowStart, _preparedComponents, _preparedLayout);

    #endregion

    #region Prepared topology state

    private Snapshot _snapshot;
    private Snapshot _preparedSnapshot;
    private PcLayout _preparedLayout;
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
                saved.CaptureWriter(writer);
                var layout = _activeGate._preparedLayout;
                if (writer is PerfectCullingCamera)
                    PcNativeDrain.Complete(writer, layout.CameraJob);
                else
                {
                    PcNativeDrain.Complete(writer, layout.WorkerJob);
                    PcNativeDrain.Complete(writer, layout.RecomputeJob);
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
    internal static bool MapComponent(Component component) => SceneObject(component) &&
        StartupPreparation.LocationScene(component.gameObject.scene) && component.GetComponentInParent<EFT.Player>(true) == null;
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

    /// <summary>Remembers a bake group of the map so a later mutation of it invalidates the topology.</summary>
    /// <param name="group">The group.</param>
    internal static void RegisterMapGroup(PerfectCullingBakeGroup group) => MapGroups.Add(group);

    internal bool TopologyValid => _preparedLayout != null && _preparedGeneration == TopologyGeneration;
    internal void ReserveHandoffRenderers(int candidates, int shadows)
    {
        _preparedSnapshot?.EnsureRendererCapacity(Owned.Count + candidates + shadows);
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
        Seed.Forget();
        PcDecodeObserver.StopObserving(this);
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

    #endregion

    #region Snapshot

    internal struct Flags
    {
        internal bool Enabled;
        internal bool Forced;
        internal ShadowCastingMode Shadow;
        internal bool ShadowCaptured;
    }

    /// <summary>
    /// Every native value the gate will write, captured before the first write: renderer flags, bake groups, writer enables, light eligibility and the
    /// two global switches. Captured entries are never replaced; the maps are only readable through views.
    /// </summary>
    internal sealed class Snapshot
    {
        private readonly Dictionary<Behaviour, bool> _writers;
        private readonly Dictionary<Renderer, Flags> _renderers;
        private readonly Dictionary<PerfectCullingBakeGroup, bool> _groups;
        private readonly Dictionary<CullingObject, bool> _lightAutocull;
        private readonly HashSet<CullingObject> _writtenLights;
        private bool _workerDisabled;
        private bool _switchersAllowed;

        internal Snapshot() : this(0, 0, 0, 0) { }

        /// <summary>Creates a snapshot with presized storage.</summary>
        /// <param name="writers">Expected writer count.</param>
        /// <param name="renderers">Expected renderer count.</param>
        /// <param name="groups">Expected bake group count.</param>
        /// <param name="lights">Expected light count.</param>
        internal Snapshot(int writers, int renderers, int groups, int lights)
        {
            _writers = new Dictionary<Behaviour, bool>(writers);
            _renderers = new Dictionary<Renderer, Flags>(renderers);
            _groups = new Dictionary<PerfectCullingBakeGroup, bool>(groups);
            _lightAutocull = new Dictionary<CullingObject, bool>(lights);
            _writtenLights = new HashSet<CullingObject>(lights);
        }

        /// <summary>PC's <c>disableWorkThread</c> at capture.</summary>
        internal bool WorkerDisabled => _workerDisabled;

        /// <summary>The <c>ScreenDistanceSwitcher.AllowRuntimeUpdate</c> value at capture.</summary>
        internal bool SwitchersAllowed => _switchersAllowed;

        /// <summary>The captured <c>enabled</c> of every PC writer behaviour.</summary>
        internal PcViews.MapView<Behaviour, bool> Writers => new PcViews.MapView<Behaviour, bool>(_writers);

        /// <summary>The captured native flags of every renderer the gate may write.</summary>
        internal PcViews.MapView<Renderer, Flags> Renderers => new PcViews.MapView<Renderer, Flags>(_renderers);

        /// <summary>The captured <c>isGroupEnabled</c> of every bake group.</summary>
        internal PcViews.MapView<PerfectCullingBakeGroup, bool> Groups => new PcViews.MapView<PerfectCullingBakeGroup, bool>(_groups);

        /// <summary>The captured native eligibility of every PC light.</summary>
        internal PcViews.MapView<CullingObject, bool> LightAutocull => new PcViews.MapView<CullingObject, bool>(_lightAutocull);

        /// <summary>The lights whose native workers or eligibility the gate wrote or drained; a relinquished light is removed.</summary>
        internal PcViews.SetView<CullingObject> WrittenLights => new PcViews.SetView<CullingObject>(_writtenLights);

        /// <summary>Captures PC's two global switches.</summary>
        /// <param name="workerDisabled">The current <c>disableWorkThread</c>.</param>
        /// <param name="switchersAllowed">The current <c>AllowRuntimeUpdate</c>.</param>
        internal void CaptureSwitches(bool workerDisabled, bool switchersAllowed)
        {
            _workerDisabled = workerDisabled;
            _switchersAllowed = switchersAllowed;
        }

        /// <summary>Captures a writer's <c>enabled</c> unless it is already captured.</summary>
        /// <param name="writer">The writer behaviour.</param>
        internal void CaptureWriter(Behaviour writer)
        {
            if (!_writers.ContainsKey(writer))
                _writers.Add(writer, writer.enabled);
        }

        /// <summary>Captures a renderer's native flags unless it is null or already captured.</summary>
        /// <param name="renderer">The renderer.</param>
        internal void CaptureBaseline(Renderer renderer)
        {
            if (renderer != null && !_renderers.ContainsKey(renderer))
                _renderers.Add(renderer, new Flags
                {
                    Enabled = renderer.enabled,
                    Forced = renderer.forceRenderingOff,
                    Shadow = renderer.shadowCastingMode,
                    ShadowCaptured = true
                });
        }

        /// <summary>Captures a bake group's <c>isGroupEnabled</c> unless it is already captured.</summary>
        /// <param name="group">The non-null group.</param>
        internal void CaptureGroup(PerfectCullingBakeGroup group)
        {
            if (!_groups.ContainsKey(group))
                _groups.Add(group, group.isGroupEnabled);
        }

        /// <summary>Captures a light's native eligibility unless it is already captured.</summary>
        /// <param name="light">The light.</param>
        internal void CaptureLight(CullingObject light)
        {
            if (!_lightAutocull.ContainsKey(light))
                _lightAutocull.Add(light, light.IsAutocullVisible);
        }

        /// <summary>Marks a light as written or drained by the gate.</summary>
        /// <param name="light">The light.</param>
        internal void MarkLightWritten(CullingObject light) => _writtenLights.Add(light);

        /// <summary>Whether the gate wrote or drained the light.</summary>
        /// <param name="light">The light.</param>
        internal bool IsLightWritten(CullingObject light) => _writtenLights.Contains(light);

        /// <summary>Relinquishes a light another owner changed, so restore leaves its eligibility alone.</summary>
        /// <param name="light">The light.</param>
        /// <returns>True when the light had been marked.</returns>
        internal bool RelinquishLight(CullingObject light) => _writtenLights.Remove(light);

        /// <summary>Presizes the renderer map for the expected handoff population.</summary>
        /// <param name="capacity">The expected renderer count.</param>
        internal void EnsureRendererCapacity(int capacity) => _renderers.EnsureCapacity(capacity);
    }

    #endregion

    #region Static helpers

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
    internal static bool TryGroupVisible(PerfectCullingCrossSceneGroup component, PerfectCullingBakeGroup group, object syncRoot,
        Func<PerfectCullingCrossSceneGroup, int> counterOf, string label, out bool visible)
    {
        if (!SceneObject(component) || group == null || syncRoot == null)
            throw new InvalidOperationException(label + " bake membership lost");
        lock (syncRoot)
        {
            int counter = counterOf(component);
            // DecodePrefix invalidates GroupDecoded before callbacks update the live counters.
            // A replacement decode is transient, not a lost-membership/ownership error.
            if (component.AllowAdaptiveGridMapping && !PcDecodeObserver.GroupDecoded(component, counter))
            {
                visible = false;
                return false;
            }
            visible = group.updateCounter == counter;
            return true;
        }
    }

    #endregion

    #region Discovery and surface

    /// <summary>Runs the whole discovery for caller-provided arrays in one call (fixtures); runtime uses the budgeted <see cref="PrepareTopology"/>.</summary>
    /// <param name="groups">The cross-scene group components.</param>
    /// <param name="switchers">The distance switchers.</param>
    /// <param name="layout">The PC reflection layout.</param>
    internal void Collect(PerfectCullingCrossSceneGroup[] groups, ScreenDistanceSwitcher[] switchers, PcLayout layout)
    {
        var work = _collector.CollectSteps(groups, switchers, layout);
        while (work.MoveNext())
        { }
    }

    internal void Discover()
    {
        if (IsOff)
            throw new InvalidOperationException("Restore PC before rediscovering scene ownership.");
        var work = PrepareTopology();
        while (work.MoveNext())
        { }
        _status = $"PC on: owned={Owned.Count}, details={_details.Count}, proxies={Proxies.Count}";
    }

    // True only for PC details (not shadow proxies/ShadowsOnly casters/loot/panes) whose sole enabled writers are
    // PC's bake groups, which FTC suppresses in D. Everything else must keep forceRenderingOff.
    internal bool CanDisable(Renderer renderer) => renderer != null && _details.Contains(renderer) && !_externalEnabledWriters.Contains(renderer);
    // Shadow-only proxies/LODs may also hide via enabled=false unless another known writer toggles enabled.
    internal bool HasExternalEnabledWriter(Renderer renderer) => renderer != null && _externalEnabledWriters.Contains(renderer);
    // LODGroups written by PC static cells are a separate ownership boundary; hidden-LOD disabling never touches them.
    // The set is captured by CaptureLodGroupsSteps (handoff Snapshot phase); see DisabledLodController.Resolve for the ordering contract.
    internal bool IsPcLodGroup(LODGroup group) => group != null && LodGroups.IsCaptured(group);
    internal bool IsPcDetail(Renderer renderer) => renderer != null && _details.Contains(renderer);

    // The prepared topology and handoff state the sub-owners read. Writes stay on the gate.
    internal Snapshot CurrentSnapshot => _snapshot;
    internal PcLayout PreparedLayout => _preparedLayout;
    internal PerfectCullingCrossSceneGroup[] PreparedComponents => _preparedComponents;
    internal ScreenDistanceSwitcher[] PreparedSwitchers => _preparedSwitchers;
    internal bool UseDesiredSeed => Seed.UseDesiredSeed;
    internal Camera DecodeCamera => Seed.DecodeCamera;

    #endregion

    #region Budgeted topology preparation

    internal IEnumerator PrepareTopology()
    {
        // During handoff retain the original snapshot; only membership/writer cursors change.
        if (_snapshot != null)
            Lights.FailOpenLights("PC topology changed");
        var previousOwned = _snapshot != null ? new HashSet<Renderer>(Owned) : null;
        _preparedGeneration = -1;
        int generation = TopologyGeneration;
        _preparedLayout = new PcLayout();
        yield return null;
        _ = PcLayout.NativeLightLayout.Worker;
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
        var work = _collector.CollectSteps(_preparedComponents, _preparedSwitchers, _preparedLayout);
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
                    _holdObserver?.DetailDrawable(renderer);
                    renderer.enabled = original.Enabled;
                    NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, original.Enabled ? 1 : 0);
                    renderer.forceRenderingOff = original.Forced;
                    NativeWriteTrace.Record(renderer, NativeWriteTrace.ForceRenderingOff, original.Forced ? 1 : 0);
                    if (original.ShadowCaptured)
                    {
                        renderer.shadowCastingMode = original.Shadow;
                        NativeWriteTrace.Record(renderer, NativeWriteTrace.ShadowCastingMode, (int)original.Shadow);
                    }
                    _startupHidden.Remove(renderer);
                }
                yield return null;
            }
            foreach (var writer in _preparedCameras.Cast<Behaviour>().Concat(_preparedSamplers).Concat(_preparedComponents).Concat(_preparedSwitchers))
                if (SceneObject(writer))
                    _snapshot.CaptureWriter(writer);
            PcNativeDrain.PauseDrain(_snapshot, _preparedCameras, _preparedSamplers, _preparedLayout);
        }
        yield return null;
        _startupHidden.EnsureCapacity(_details.Count);
        yield return null;
        _preparedGeneration = generation;
    }

    #endregion

    #region Handoff

    internal bool HasStartupHidden(Renderer renderer) => renderer != null && _startupHidden.Contains(renderer);
    internal bool ClaimStartupHidden(Renderer renderer)
    {
        if (renderer == null || !_startupHidden.Remove(renderer))
            return false;
        RecordHandoffOutcome(renderer, "claimed");
        return true;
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
    internal IEnumerator RestoreUnclaimedSteps() => _handoff.RestoreUnclaimedSteps();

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
        saved.CaptureSwitches(PerfectCullingCrossSceneSampler.disableWorkThread, ScreenDistanceSwitcher.AllowRuntimeUpdate);
        foreach (var writer in cameras.Cast<Behaviour>().Concat(samplers).Concat(components).Concat(switchers))
            if (SceneObject(writer))
                saved.CaptureWriter(writer);
        _snapshot = saved;
        Retained.ResetRetainedBoundary();
        Lights.ResetLightEligibility();
        _handoffOutcomes.Clear();
        _handoffOutcomes.EnsureCapacity(_details.Count);
        _activeGate = this;
        try
        {
            PcNativeDrain.PauseDrain(saved, cameras, samplers, layout);
            SafeLog("PC static cell inventory at D handoff: pc_static_cells=" + PcLodGroupOwnership.CensusStaticCells());
            PcWriterSuppression.Engage(this);
            Seed.Begin(components, switchers, layout);
            Log.Debug("PC dynamic grid kept live for observed players/bots: samplers=" + CountSceneObjects(samplers) +
                ", cameras=" + CountSceneObjects(cameras) + ", suppressed static writers=[" + PcWriterSuppression.SuppressedWriters + "]");
        }
        catch
        {
            Restore();
            throw;
        }
    }

    /// <summary>Recaptures the desired visibility, or only the retained membership while the retained sources are being built.</summary>
    /// <param name="components">The cross-scene group components.</param>
    /// <param name="switchers">The distance switchers.</param>
    /// <param name="layout">The PC reflection layout.</param>
    internal void CaptureDesiredVisibility(PerfectCullingCrossSceneGroup[] components, ScreenDistanceSwitcher[] switchers, PcLayout layout) =>
        Seed.CaptureDesiredVisibility(components, switchers, layout);

    internal void RefreshDesiredSeed() => Seed.Refresh(_preparedComponents, _preparedSwitchers, _preparedLayout);

    private void HandoffGeometry(Snapshot saved, PerfectCullingCrossSceneGroup[] components,
        ScreenDistanceSwitcher[] switchers, PcLayout layout, bool keepVisibility) =>
        _handoff.HandoffGeometry(saved, components, switchers, layout, keepVisibility);

    internal void CaptureRendererBaseline(Renderer renderer)
    {
        if (renderer != null)
            _snapshot.CaptureBaseline(renderer);
    }
    internal IEnumerator SnapshotSteps() => _capture.SnapshotGeometrySteps(_snapshot);
    internal IEnumerator LightSteps() => _capture.LightSteps();
    internal IEnumerator ReconcileSteps(bool keepVisibility) => _handoff.ReconcileGeometrySteps(_snapshot, keepVisibility);

    /// <summary>Settles the prepared cameras', samplers' and content's pending PC jobs against the held snapshot.</summary>
    /// <param name="saved">The held snapshot.</param>
    internal void DrainPreparedWriters(Snapshot saved) => PcNativeDrain.PauseDrain(saved, _preparedCameras, _preparedSamplers, _preparedLayout);

    #endregion

    #region Restore

    /// <summary>Restores every captured native value and releases the gate's global freezes; see <see cref="PcRestore"/> for the exact order.</summary>
    internal void Restore() => _restore.Restore();

    /// <summary>Forgets the held snapshot; the gate is no longer off.</summary>
    internal void ClearSnapshot() => _snapshot = null;

    /// <summary>Stops being the gate the topology journal feeds, when it was.</summary>
    internal void ReleaseActive()
    {
        if (ReferenceEquals(_activeGate, this))
            _activeGate = null;
    }

    #endregion
}
