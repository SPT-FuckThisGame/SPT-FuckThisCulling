using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.PostProcessing;
using static FuckThisCulling.Diagnostics.DiagnosticFormat;

namespace FuckThisCulling.Engine;

/// <summary>
/// The culling census: one renderer-state snapshot of every scene renderer against a consumed Hi-Z query (mode D) or the active camera's pose (mode A),
/// written to <c>renderers.csv</c>, <c>shader_summary.csv</c> and <c>summary.txt</c> under the captures directory. Renderer-state evidence, not GPU draw counts.
/// </summary>
/// <remarks>
/// <para>
/// A mode D census is built over the engine's components handed to the constructor, never over the engine root; a mode A census (<see cref="ExportModeA"/>)
/// has none and reports -1 for every engine column. It modifies no renderer state. The static policy, hash and AA-policy helpers are shared with the
/// benchmark and the runtime metrics. Reason numbers and every persisted header and summary line are byte-stable.
/// </para>
/// <para>The export allocates freely: it runs on demand, never per frame. Main thread only.</para>
/// </remarks>
internal sealed class CullingCensus
{
    #region State

    private readonly PluginSettings _settings;
    private readonly IEngineHost _host;
    private readonly PcGeometryGate _pc;
    private readonly Camera _camera;
    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    private readonly PacketGuards _guards;
    private readonly CandidateTable _candidates;
    private readonly HideQueue _hideQueue;
    private readonly SuppressionLedger _ledger;
    private readonly BehindHides _behind;
    private readonly DisabledLodController _disabledLods;
    private readonly ShadowProxyController _shadows;
    private readonly GateHoldTracker _gateHolds;
    private readonly SlotLifecycle _lifecycle;
    private readonly VisibilityDeltaCache _deltaCache;
    private readonly int _queryMask;
    private readonly bool _frozen;
    private readonly Func<bool> _disabledLodApplyBlocked;

    private static readonly string CensusSessionId = Guid.NewGuid().ToString("N");

    #endregion

    #region Construction

    /// <summary>Creates a mode A census, which has no engine: every entry, query, box and proof column reports -1.</summary>
    /// <param name="settings">The plugin settings, for the policy text and its hash.</param>
    /// <param name="pc">The Perfect Culling gate whose ownership lists classify each renderer.</param>
    /// <param name="camera">The active FPS camera; its AA policy goes into the policy text.</param>
    private CullingCensus(PluginSettings settings, PcGeometryGate pc, Camera camera)
    {
        _settings = settings;
        _pc = pc;
        _camera = camera;
    }

    /// <summary>Creates a mode D census over the engine's components.</summary>
    /// <param name="settings">The plugin settings, for the policy text, the hash and the eligibility policies.</param>
    /// <param name="host">The engine host; its mode decides whether panes are excluded.</param>
    /// <param name="pc">The Perfect Culling gate whose ownership lists classify each renderer.</param>
    /// <param name="camera">The gameplay camera; its AA policy goes into the policy text.</param>
    /// <param name="registry">Slot identity, kind and the dynamic flag.</param>
    /// <param name="boxes">The registered boxes and the captured bounds policy.</param>
    /// <param name="guards">The packet guards deciding whether a lane's recorded version still matches.</param>
    /// <param name="candidates">The proof state per slot.</param>
    /// <param name="hideQueue">The pending hides.</param>
    /// <param name="ledger">The engine's owned hides.</param>
    /// <param name="behind">The off-screen behind hides, for the queued count.</param>
    /// <param name="disabledLods">The disabled-LOD controller whose block reasons the census reports.</param>
    /// <param name="shadows">The shadow policy's sibling proxy figures.</param>
    /// <param name="gateHolds">The tracker whose held count is the PC gate's own hides.</param>
    /// <param name="lifecycle">The slot lifecycle that evaluates current coverage eligibility.</param>
    /// <param name="deltaCache">The delta cache holding the tiny-hole memory, or null before it exists.</param>
    /// <param name="queryMask">The gameplay camera's query culling mask.</param>
    /// <param name="frozen">Whether the engine is frozen.</param>
    /// <param name="disabledLodApplyBlocked">Evaluates, on demand, whether applying disabled LOD groups is blocked right now.</param>
    internal CullingCensus(PluginSettings settings, IEngineHost host, PcGeometryGate pc, Camera camera, RendererRegistry registry, QueryBoxes boxes, PacketGuards guards,
        CandidateTable candidates, HideQueue hideQueue, SuppressionLedger ledger, BehindHides behind, DisabledLodController disabledLods, ShadowProxyController shadows,
        GateHoldTracker gateHolds, SlotLifecycle lifecycle, VisibilityDeltaCache deltaCache, int queryMask, bool frozen, Func<bool> disabledLodApplyBlocked)
    {
        _settings = settings;
        _host = host;
        _pc = pc;
        _camera = camera;
        _registry = registry;
        _boxes = boxes;
        _guards = guards;
        _candidates = candidates;
        _hideQueue = hideQueue;
        _ledger = ledger;
        _behind = behind;
        _disabledLods = disabledLods;
        _shadows = shadows;
        _gateHolds = gateHolds;
        _lifecycle = lifecycle;
        _deltaCache = deltaCache;
        _queryMask = queryMask;
        _frozen = frozen;
        _disabledLodApplyBlocked = disabledLodApplyBlocked;
    }

    #endregion

    #region Policy and hash

    /// <summary>
    /// The census policy text: every configuration value, plus the AA policy; changing jitter offsets are excluded. Includes the mode and UI-only entries as provenance.
    /// </summary>
    /// <param name="settings">The plugin settings whose entries are dumped.</param>
    /// <param name="gameplay">The gameplay camera the caller resolves (preparation camera, else the measurement camera); its AA policy is appended.</param>
    internal static string CensusPolicy(PluginSettings settings, Camera gameplay) => CensusPolicyText(settings, gameplay, false);
    private static string CensusPolicyText(PluginSettings settings, Camera gameplay, bool comparable)
    {
        var b = new StringBuilder();
        foreach (var entry in ConfigDump.Entries)
        {
            // Mode and UI-only entries are provenance, not matched rendering policy.
            if (comparable && (entry.Name == "hiZSetting" || entry.Name == "Mode" || entry.Name == "Status" || entry.Name == "Actions"))
                continue;
            b.Append(entry.Name).Append('=').Append(entry.Read(settings)).Append(';');
        }
        b.Append("cycle=").Append(JitterConfirmation.NativeCycleFrames()).Append(";confirm=").Append(JitterConfirmation.RequiredFor(settings)).Append(';').Append(CensusAaPolicy(gameplay));
        return b.ToString();
    }
    /// <summary>The lowercase hex SHA-256 of the policy text without the mode and UI-only entries (<c>hiZSetting</c>, <c>Mode</c>, <c>Status</c>, <c>Actions</c>), which are provenance rather than matched rendering policy.</summary>
    /// <param name="settings">The plugin settings whose entries are hashed.</param>
    /// <param name="gameplay">The gameplay camera whose AA policy is hashed.</param>
    internal static string CensusConfigSha256(PluginSettings settings, Camera gameplay)
    {
        using (var hash = SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(CensusPolicyText(settings, gameplay, true)))).Replace("-", "").ToLowerInvariant();
    }
    /// <summary>The native camera AA policy text. The same policy is reused in A and D; an absent engine is not an AA policy.</summary>
    /// <param name="camera">The camera whose AA components are dumped; null yields <c>camera unavailable</c>.</param>
    internal static string CensusAaPolicy(Camera camera)
    {
        if (camera == null)
            return "camera unavailable";
        var text = new StringBuilder();
        foreach (var component in camera.GetComponents<Behaviour>())
        {
            if (component == null)
                continue;
            string name = component.GetType().Name;
            if (name is not "SSAA" and not "SSAAImpl" and not "SSAAPropagator" and not "PostProcessLayer")
                continue;
            text.Append(name).Append(':').Append(component.isActiveAndEnabled).Append(';');
            var impl = component.GetType().GetField("_impl", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(component);
            foreach (var value in new object[] { component, impl })
            {
                if (value == null)
                    continue;
                foreach (string fieldName in new[]
                {
                    "EnableDLSS", "EnableFSR2", "EnableFSR3", "DLSSOutputFlipY", "SwapDLSSUpDown", "FlippedV", "UseProjectionMatrix", "DepthCopyMode",
                    "DLSSJitterXScale", "DLSSJitterYScale", "DLSSMVScale", "antialiasingMode", "_currentSSRatio", "_SSRatio"
                })
                {
                    var info = value.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (info != null)
                        text.Append(fieldName).Append('=').Append(Convert.ToString(info.GetValue(value), CultureInfo.InvariantCulture)).Append(';');
                }
            }
            if (component is PostProcessLayer layer)
                text.Append("jitterSpread=").Append(R(layer.temporalAntialiasing.jitterSpread)).Append(';');
        }
        return text.ToString();
    }

    #endregion

    #region Helpers

    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    private static string CensusHierarchyPath(Transform t)
    {
        var names = new List<string>();
        for (; t != null; t = t.parent)
            names.Add(t.name);
        names.Reverse();
        return string.Join("/", names);
    }
    private static string CensusMatrix(Matrix4x4 m) => Csv(string.Join(";", Enumerable.Range(0, 16).Select(i => R(m[i]))));
    private static string VisibleReasonSummary(int reasonZero, int[] counts)
    {
        var text = new StringBuilder("0:" + reasonZero);
        for (int slot = 0; slot < counts.Length; slot++)
            text.Append(' ').Append(VisibleReason.Names[slot]).Append('(').Append(VisibleReason.Reason(slot)).Append("):").Append(counts[slot]);
        return text.ToString();
    }
    private static Vector4[] CensusPlanes(Matrix4x4 vp)
    {
        var w = vp.GetRow(3);
        var z = vp.GetRow(2);
        return [w + vp.GetRow(0), w - vp.GetRow(0), w + vp.GetRow(1), w - vp.GetRow(1), z, w - z];
    }
    private static string CensusFrustum(Vector4[] planes, Bounds b)
    {
        bool intersects = false;
        foreach (var plane in planes)
        {
            var normal = new Vector3(plane.x, plane.y, plane.z);
            float distance = Vector3.Dot(normal, b.center) + plane.w;
            float radius = Vector3.Dot(new Vector3(Mathf.Abs(plane.x), Mathf.Abs(plane.y), Mathf.Abs(plane.z)), b.extents);
            if (!Finite(distance) || !Finite(radius) || normal.sqrMagnitude <= 0)
                return "unavailable";
            if (distance + radius < 0)
                return "outside";
            if (distance - radius < 0)
                intersects = true;
        }
        return intersects ? "intersect" : "inside";
    }
    private string CensusEligibility(Renderer renderer, in CoverageClassifier.Facts f, MeshFilter filter, Mesh mesh, bool registered)
    {
        var reasons = new List<string>();
        if (f.Retired)
            reasons.Add("retired");
        if (!registered && renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
            reasons.Add("preexisting ShadowsOnly");
        if (f.AttachedToPlayer || renderer.GetComponentInParent<EFT.Player>(true) != null)
            reasons.Add("player subtree");
        if (filter == null || mesh == null)
            reasons.Add("no mesh");
        var materials = renderer.sharedMaterials;
        if (materials.Length == 0 || materials.Any(m => m == null || m.shader == null))
            reasons.Add("no material/shader");
        if (f.Proxy)
            reasons.Add("PC proxy");
        if (f.Sky)
            reasons.Add("sky shader");
        if (!renderer.gameObject.activeInHierarchy)
            reasons.Add("inactive");
        int layer = 1 << renderer.gameObject.layer;
        if ((_queryMask & layer) == 0)
            reasons.Add("excluded query layer");
        if ((_registry.ReservedLayerMask & layer) != 0)
            reasons.Add("reserved ambient layer");
        if (!_lifecycle.CoverageEligible(f))
        {
            var owners = f.Owners;
            if (owners.UnsupportedDriver)
                reasons.Add("ineligible physics/animation driver");
            if (f.Kind == 2 && _lifecycle.NativeGlassActive)
                reasons.Add("native glass active");
            if (owners.Window != null && (!_settings.CullWindows.Value || owners.Window.IsDamaged || owners.Window.BrakeByDefault))
                reasons.Add("window policy/native state");
            if (owners.Loot != null && (!_settings.CullLoot.Value || owners.Loot.IsPhysicsOn || owners.Loot.RigidBody != null || owners.Loot.Platform != null || owners.Loot is EFT.Interactive.Corpse))
                reasons.Add("loot policy/native state");
            if (f.Dynamic && owners.Loot == null && owners.Window == null && !_settings.CullMovables.Value)
                reasons.Add("movables policy");
        }
        if (_host.Mode == TestMode.D && f.Kind == 2 && !_settings.IncludePanes.Value)
            reasons.Add("panes excluded");
        if (reasons.Count == 0 && _lifecycle.EligibilityReason(f, true) != AuditReason.Eligible)
            reasons.Add("ineligible current coverage");
        if (!registered && reasons.Count == 0)
        {
            bool mapScene = StartupPreparation.MapScene(renderer.gameObject.scene);
            if (!mapScene && f.Owners.Loot == null)
                reasons.Add("outside initial map-scene scan");
            else if (_boxes.IsAllocated && _registry.Count >= _boxes.Capacity && _registry.FreeDynamicCount == 0)
                reasons.Add("unregistered; registry at capacity");
            else
                reasons.Add("unregistered; not yet discovered/owner-scanned");
        }
        return string.Join("; ", reasons);
    }
    private static string CensusPcRole(Renderer renderer, HashSet<Renderer> switcherChildren, PcGeometryGate pc, ShadowProxyController shadows)
    {
        if (pc.Proxies.Contains(renderer))
            return "proxy";
        if (pc.ShadowLods.Contains(renderer))
            return "shadow LOD";
        if (switcherChildren.Contains(renderer))
            return "switcher child";
        if (pc.Owned.Contains(renderer))
            return "owned detail";
        if (renderer is MeshRenderer mesh && shadows != null && shadows.IsSiblingProxy(mesh))
            return "sibling shadow proxy";
        return "none";
    }
    // Diagnostic estimate of Unity's LODGroup selection for the retained query pose, using the
    // LODGroupGUI relative-height formula with global lodBias/maximumLODLevel. Cross-fade overlap,
    // per-frame bias changes by other code and LODGroups disabled by native owners are not modelled.
    private static Dictionary<Renderer, string> CensusLodStates(QuerySlot query, Dictionary<Renderer, Tuple<LODGroup, int>> memberships)
    {
        var states = new Dictionary<Renderer, string>();
        float m11 = query.queryProjection.m11, tanHalf = m11 > 0 ? 1f / m11 : float.NaN, bias = QualitySettings.lodBias;
        int minimum = Math.Max(0, QualitySettings.maximumLODLevel);
        foreach (var group in Resources.FindObjectsOfTypeAll<LODGroup>())
        {
            if (!PcGeometryGate.SceneObject(group))
                continue;
            var lods = group.GetLODs();
            int active = -1;
            string fixedState = null;
            if (!group.enabled || !group.gameObject.activeInHierarchy)
            {
                fixedState = "lodgroup-disabled";
            }
            else if (!Finite(tanHalf) || !(bias > 0))
            {
                fixedState = "lod-unavailable";
            }
            else
            {
                var scale = group.transform.lossyScale;
                float size = group.size * Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
                float distance = Vector3.Distance(query.position, group.transform.TransformPoint(group.localReferencePoint)) / bias;
                float height = distance > 0 ? size * .5f / (distance * tanHalf) : float.PositiveInfinity;
                for (int i = 0; i < lods.Length; i++)
                {
                    if (height >= lods[i].screenRelativeTransitionHeight)
                    {
                        active = Math.Min(Math.Max(i, minimum), lods.Length - 1);
                        break;
                    }
                }
            }
            for (int i = 0; i < lods.Length; i++)
            {
                if (lods[i].renderers == null)
                    continue;
                foreach (var renderer in lods[i].renderers)
                {
                    if (renderer == null)
                        continue;
                    string state = fixedState ?? (i == active ? "lod-active" : active < 0 ? "lod-culled" : "lod-inactive");
                    if (!memberships.ContainsKey(renderer) || state == "lod-active" && states[renderer] != "lod-active")
                        memberships[renderer] = Tuple.Create(group, i);
                    // A renderer shared by several levels/groups draws if any membership selects it.
                    if (!states.TryGetValue(renderer, out string prior) || state == "lod-active" || state == "lodgroup-disabled" && prior != "lod-active")
                        states[renderer] = state;
                }
            }
        }
        return states;
    }

    #endregion

    #region Export

    /// <summary>
    /// Exports a mode A census: no engine, the active FPS camera's non-jittered pose stands in for the query. Reports a failure as text instead of throwing.
    /// </summary>
    /// <param name="settings">The plugin settings, for the policy text and its hash.</param>
    /// <param name="pc">The Perfect Culling gate whose ownership lists classify each renderer.</param>
    /// <param name="camera">The active FPS camera; null yields a "needs an active FPS camera" message.</param>
    internal static string ExportModeA(PluginSettings settings, PcGeometryGate pc, Camera camera)
    {
        if (camera == null)
            return "Culling census needs an active FPS camera";
        var projection = camera.nonJitteredProjectionMatrix;
        var query = new QuerySlot
        {
            position = camera.transform.position,
            rotation = camera.transform.rotation,
            queryProjection = projection,
            censusQueryVP = GL.GetGPUProjectionMatrix(projection, false) * camera.worldToCameraMatrix,
            frame = Time.frameCount
        };
        return new CullingCensus(settings, pc, camera).Export(query);
    }

    /// <summary>Exports the census against a consumed query slot and returns the result line (the saved directory, or the failure message).</summary>
    /// <param name="query">The consumed query whose pose, projection and packet the census compares against.</param>
    internal string Export(QuerySlot query)
    {
        var settings = _settings;
        var pc = _pc;
        var camera = _camera;
        bool hasEngine = _registry != null;
        string mode = hasEngine ? "D" : "A";
        try
        {
            string directory = Path.Combine(
                ModPaths.EnsureCaptures(),
                "census-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(directory);
            var switcherChildren = new HashSet<Renderer>();
            foreach (var group in pc.ShadowGroups)
            {
                if (group.SwitcherChildren)
                {
                    switcherChildren.UnionWith(group.Details);
                    switcherChildren.UnionWith(group.Shadows);
                }
            }

            var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var drawCounts = new SortedDictionary<string, long[]>(StringComparer.Ordinal);
            var shaderCounts = new SortedDictionary<string, long[]>(StringComparer.Ordinal);
            var instanceGroups = new Dictionary<Tuple<int, int, int>, HashSet<int>>();
            var drawnInstanceMembers = new HashSet<int>();
            var memberships = new Dictionary<Renderer, Tuple<LODGroup, int>>();
            var cellVisibility = new Dictionary<LODGroup, bool>();
            var groupDraws = new Dictionary<LODGroup, bool>();
            var lodGroupBlocks = new Dictionary<LODGroup, string>();
            string staticCells = PcLodGroupOwnership.CensusStaticCells(cellVisibility);
            var planes = CensusPlanes(query.censusQueryVP);
            var lodStates = CensusLodStates(query, memberships);
            int behindFarCount = 0, behindNearCount = 0;
            int total = 0, rawAvailable = 0, orientedCount = 0, fallbackCount = 0, decalCount = 0, decalVisibleShareToleranceCount = 0, nearZoneCount = 0, visibleReason0Count = 0;
            long estimatedDraws = 0;
            var visibleReasonCounts = new int[VisibleReason.Count];
            using (var writer = new StreamWriter(Path.Combine(directory, "renderers.csv"), false, Encoding.UTF8))
            {
                writer.WriteLine("renderer_id,scene,path,type,layer,layer_name,active_self,active_in_hierarchy,enabled,force_rendering_off,shadow_casting_mode,is_visible,center_x,center_y,center_z,extent_x,extent_y,extent_z,unpadded_diameter_m,distance_to_query_camera_m,in_query_frustum,pc_role,entry_index,kind,dynamic,unregistered_or_ineligible_reason,raw,state,reason,desired,waiting,admitted,pending,owned,applied_shadow,tiny_hole_held,drawn_colour_state,casts_shadow_state,category,material_slots,static_batched,lod_state,live_particles,estimated_query_colour_draws,mode,shader_bucket,shaders,material_instancing,render_queue_min,lod_group_id,lod_index,lod_group_enabled,pc_cell_visible,padded_extent_x,padded_extent_y,padded_extent_z,padded_diameter_m,box_valid,box_tag,handoff_seed,proof_remaining_snapshots,proof_age_frames,oriented_box,decal,lod_member_block,lod_group_block");
                foreach (var renderer in Resources.FindObjectsOfTypeAll<Renderer>())
                {
                    if (!PcGeometryGate.SceneObject(renderer))
                        continue;
                    var meshRenderer = renderer as MeshRenderer;
                    var registry = _registry;
                    var candidates = _candidates;
                    var hideQueue = _hideQueue;
                    var ledger = _ledger;
                    var guards = _guards;
                    int index = -1;
                    if (hasEngine && meshRenderer != null && registry.TryGetSlot(meshRenderer, out int found))
                        index = found;
                    bool registered = index >= 0;
                    var b = renderer.bounds;
                    // Re-evaluate native membership/material predicates without
                    // altering the registered slot or its cached ownership flags.
                    bool assessable = hasEngine && meshRenderer != null;
                    var facts = default(CoverageClassifier.Facts);
                    MeshFilter assessedFilter = null;
                    Mesh assessedMesh = null;
                    if (assessable)
                    {
                        facts = CoverageClassifier.Assess(meshRenderer, pc.Proxies.Contains(meshRenderer), out assessedFilter, out assessedMesh);
                        if (registered)
                            facts = facts.WithDynamic(facts.Dynamic | registry.IsDynamic(index)); // Late slots remain incarnation-guarded.
                    }
                    string frustum = CensusFrustum(planes, b), role = CensusPcRole(renderer, switcherChildren, pc, _shadows),
                        eligibility = !hasEngine ? "engine unavailable (mode A)"
                            : meshRenderer == null ? "unsupported renderer type"
                            : CensusEligibility(renderer, facts, assessedFilter, assessedMesh, registered);
                    int raw = -1;
                    bool sameVersion = registered && !registry.IsRetired(index) && index < query.censusBoxCount &&
                        (guards.IsRecorded(query.index)
                            ? !guards.Invalidated(query.index).Contains(index)
                            : !registry.IsDynamic(index) || guards.TryGetVersion(query.index, index, out int recordedVersion) && recordedVersion == registry.Version(index));
                    if (sameVersion && query.data != null && QuerySlot.TryPacketRaw(query, index, out int packetRaw))
                        raw = packetRaw;
                    int state = raw < 0 ? -1 : raw & 3, reason = raw < 0 ? -1 : raw >> 2;
                    if (raw >= 0)
                        rawAvailable++;
                    if (reason == 39)
                        decalVisibleShareToleranceCount++;
                    if (reason == 40)
                        nearZoneCount++;
                    if (reason is >= 48 and <= 55)
                        behindFarCount++;
                    if (reason == 56)
                        behindNearCount++;
                    if (state == 0)
                    {
                        if (reason == 0)
                        {
                            visibleReason0Count++;
                        }
                        else
                        {
                            int visibleSlot = VisibleReason.Slot(reason);
                            if (visibleSlot >= 0)
                                visibleReasonCounts[visibleSlot]++;
                        }
                    }
                    bool active = renderer.gameObject.activeInHierarchy && renderer.enabled && !renderer.forceRenderingOff;
                    bool colour = active && renderer.shadowCastingMode != ShadowCastingMode.ShadowsOnly;
                    bool shadow = active && renderer.shadowCastingMode != ShadowCastingMode.Off;
                    string category = !hasEngine ? "native-A"
                        : role == "sibling shadow proxy" ? "sibling shadow proxy " + (!renderer.enabled || renderer.forceRenderingOff ? "suppressed" : "drawn")
                        : role == "proxy" ? "PC proxy"
                        : role == "shadow LOD" && shadow ? "PC shadow LOD drawn"
                        : !registered ? "unregistered-by-reason(" + eligibility + ")"
                        : ledger.IsOwned(index) && renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly ? "registered-shadows-only"
                        : !colour ? "registered-suppressed-colour-off"
                        : candidates.IsWaiting(index) || hideQueue.IsPending(index) ? "waiting/pending"
                        : "registered-visible-by-reason(" + state + "," + reason + ")";
                    string key = string.Join(",", Csv(frustum), Csv(category), colour ? 1 : 0, shadow ? 1 : 0);
                    counts.TryGetValue(key, out int count);
                    counts[key] = count + 1;
                    total++;
                    var materials = renderer.sharedMaterials;
                    int materialSlots = materials.Length;
                    string shaderBucket = materials.Length > 0 && materials[0] != null && materials[0].shader != null ? materials[0].shader.name : "";
                    string shaders = string.Join("|", materials.Where(m => m != null && m.shader != null).Select(m => m.shader.name).Distinct().OrderBy(n => n, StringComparer.Ordinal));
                    bool instanced = materials.Any(m => m != null && m.enableInstancing);
                    int renderQueue = materials.Where(m => m != null).Select(m => m.renderQueue).DefaultIfEmpty(-1).Min();
                    if (!lodStates.TryGetValue(renderer, out string lod))
                        lod = "no-lodgroup";
                    // Particle renderers submit nothing without live particles; -1 = not a particle renderer.
                    var particles = renderer is ParticleSystemRenderer ? renderer.GetComponent<ParticleSystem>() : null;
                    int liveParticles = particles != null ? particles.particleCount : -1;
                    int draws = colour && frustum != "outside" && lod != "lod-inactive" && lod != "lod-culled" && liveParticles != 0 ? materialSlots : 0;
                    if (draws > 0)
                    {
                        estimatedDraws += draws;
                        string drawKey = string.Join(",", Csv(category), Csv(renderer.GetType().Name), Csv(lod), renderer.isPartOfStaticBatch ? 1 : 0);
                        if (!drawCounts.TryGetValue(drawKey, out var sums))
                            drawCounts[drawKey] = sums = new long[2];
                        sums[0]++;
                        sums[1] += draws;
                    }
                    string shaderKey = string.Join(",", mode, Csv(shaderBucket), Csv(category), Csv(lod), renderer.isPartOfStaticBatch ? 1 : 0, instanced ? 1 : 0);
                    if (!shaderCounts.TryGetValue(shaderKey, out var shaderSums))
                        shaderCounts[shaderKey] = shaderSums = new long[3];
                    shaderSums[0]++;
                    if (colour)
                        shaderSums[1]++;
                    shaderSums[2] += draws;
                    if (instanced && meshRenderer != null)
                    {
                        var filter = meshRenderer.GetComponent<MeshFilter>();
                        var mesh = filter == null ? null : filter.sharedMesh;
                        if (mesh != null)
                        {
                            for (int slot = 0; slot < materials.Length; slot++)
                            {
                                var material = materials[slot];
                                if (material == null)
                                    continue;
                                var groupKey = Tuple.Create(mesh.GetInstanceID(), material.GetInstanceID(), slot);
                                if (!instanceGroups.TryGetValue(groupKey, out var members))
                                    instanceGroups[groupKey] = members = [];
                                members.Add(renderer.GetInstanceID());
                                if (draws > 0)
                                    drawnInstanceMembers.Add(renderer.GetInstanceID());
                            }
                        }
                    }
                    bool hasBox = registered && _boxes.IsAllocated && index < _boxes.Capacity;
                    var box = hasBox ? _boxes.Get(index) : default;
                    int oriented = !hasEngine ? -1 : hasBox && _boxes.Coverage.OrientedBounds && _boxes.AxesAllocated && _boxes.IsOriented(index) ? 1 : 0;
                    if (hasBox)
                    {
                        if (oriented == 1)
                            orientedCount++;
                        else
                            fallbackCount++;
                    }
                    int decal = !hasBox ? -1 : (box.tag & 1024u) != 0 ? 1 : 0;
                    if (decal == 1)
                        decalCount++;
                    memberships.TryGetValue(renderer, out var membership);
                    var lodGroup = membership?.Item1;
                    int cellVisible = lodGroup != null && cellVisibility.TryGetValue(lodGroup, out bool visible) ? visible ? 1 : 0 : -1;
                    string lodMemberBlock = "-1", lodGroupBlock = "-1";
                    if (lodGroup != null)
                    {
                        groupDraws.TryGetValue(lodGroup, out bool groupDrawn);
                        groupDraws[lodGroup] = groupDrawn || colour || shadow;
                        if (hasEngine)
                        {
                            lodMemberBlock = _disabledLods.CensusMember(renderer);
                            if (!lodGroupBlocks.TryGetValue(lodGroup, out lodGroupBlock))
                                lodGroupBlocks[lodGroup] = lodGroupBlock = _disabledLods.CensusGroup(lodGroup, _disabledLodApplyBlocked());
                        }
                    }
                    writer.WriteLine(string.Join(",",
                        renderer.GetInstanceID(),
                        Csv(renderer.gameObject.scene.path.Length > 0 ? renderer.gameObject.scene.path : renderer.gameObject.scene.name),
                        Csv(CensusHierarchyPath(renderer.transform)),
                        Csv(renderer.GetType().FullName),
                        renderer.gameObject.layer,
                        Csv(LayerMask.LayerToName(renderer.gameObject.layer)),
                        renderer.gameObject.activeSelf ? 1 : 0,
                        renderer.gameObject.activeInHierarchy ? 1 : 0,
                        renderer.enabled ? 1 : 0,
                        renderer.forceRenderingOff ? 1 : 0,
                        Csv(renderer.shadowCastingMode.ToString()),
                        renderer.isVisible ? 1 : 0,
                        R(b.center.x), R(b.center.y), R(b.center.z),
                        R(b.extents.x), R(b.extents.y), R(b.extents.z),
                        R(b.extents.magnitude * 2),
                        R(Vector3.Distance(query.position, b.center)),
                        Csv(frustum),
                        Csv(role),
                        index,
                        registered ? registry.Kind(index) : assessable ? facts.Kind : -1,
                        registered ? (registry.IsDynamic(index) ? 1 : 0) : assessable ? (facts.Dynamic ? 1 : 0) : -1,
                        Csv(eligibility),
                        raw,
                        state,
                        reason,
                        registered ? (candidates.IsDesired(index) ? 1 : 0) : -1,
                        registered ? (candidates.IsWaiting(index) ? 1 : 0) : -1,
                        registered ? (candidates.IsAdmitted(index) ? 1 : 0) : -1,
                        registered ? (hideQueue.IsPending(index) ? 1 : 0) : -1,
                        registered ? (ledger.IsOwned(index) ? 1 : 0) : -1,
                        Csv(registered ? ledger.AppliedShadow(index).ToString() : hasEngine ? "unavailable" : "-1"),
                        registered && _deltaCache != null ? (_deltaCache.CensusTinyHoleHeld(index) ? 1 : 0) : -1,
                        colour ? 1 : 0,
                        shadow ? 1 : 0,
                        Csv(category),
                        materialSlots,
                        renderer.isPartOfStaticBatch ? 1 : 0,
                        Csv(lod),
                        liveParticles,
                        draws,
                        mode,
                        Csv(shaderBucket),
                        Csv(shaders),
                        instanced ? 1 : 0,
                        renderQueue,
                        lodGroup == null ? -1 : lodGroup.GetInstanceID(),
                        membership == null ? -1 : membership.Item2,
                        lodGroup == null ? -1 : lodGroup.enabled ? 1 : 0,
                        cellVisible,
                        hasBox ? R(box.extent.x) : "-1",
                        hasBox ? R(box.extent.y) : "-1",
                        hasBox ? R(box.extent.z) : "-1",
                        hasBox ? R(box.extent.magnitude * 2) : "-1",
                        hasBox ? (long)box.valid : -1,
                        hasBox ? (long)box.tag : -1,
                        Csv(pc.CensusHandoffOutcome(renderer)),
                        registered && candidates.IsWaiting(index) ? candidates.ConfirmationDeadline(index) - candidates.ConfirmationClock : -1,
                        registered && (candidates.IsWaiting(index) || candidates.IsAdmitted(index) || hideQueue.IsPending(index)) && candidates.CensusProofStartFrame(index) >= 0 ? Time.frameCount - candidates.CensusProofStartFrame(index) : -1,
                        oriented,
                        decal,
                        Csv(lodMemberBlock),
                        Csv(lodGroupBlock)));
                }
            }
            using (var writer = new StreamWriter(Path.Combine(directory, "shader_summary.csv"), false, Encoding.UTF8))
            {
                writer.WriteLine("mode,shader_bucket,category,lod_state,static_batched,material_instancing,renderers,drawn_colour,estimated_query_colour_draws");
                foreach (var sums in shaderCounts)
                    writer.WriteLine(sums.Key + "," + string.Join(",", sums.Value));
            }
            var summary = new StringBuilder("CULLING CENSUS: renderer-state evidence, NOT GPU draw counts. No renderer state is modified.\n");
            summary.AppendLine("Policy=" + CensusPolicy(settings, camera));
            summary.AppendLine("Captured bounds policy: scale=" + (hasEngine ? R(_boxes.Coverage.BoxScale) : "-1") + " generalPadding=" + (hasEngine ? R(_boxes.Coverage.BoxPadding) : "-1") +
                " staticMeshPadding=" + (hasEngine ? R(_boxes.Coverage.StaticBoxPadding) : "-1") + " depthBiasMaxMetres=" + (hasEngine ? R(_boxes.Coverage.DepthBiasMaxMetres) : "-1"));
            summary.AppendLine("oriented_boxes=enabled:" + (hasEngine && _boxes.Coverage.OrientedBounds ? 1 : 0) + ",oriented:" + orientedCount + ",fallback:" + fallbackCount);
            summary.AppendLine("decal_entries=" + (hasEngine ? decalCount : -1));
            summary.AppendLine("Mode=" + mode + " frozen=" + (hasEngine && _frozen) + " queryToken=" + query.token + " queryFrame=" + query.frame +
                " queryAgeFrames=" + (Time.frameCount - query.frame) + " captureFrame=" + Time.frameCount + " renderers=" + total);
            summary.AppendLine("mode=" + mode);
            summary.AppendLine("session_id=" + CensusSessionId);
            summary.AppendLine("optic_merged=" + (hasEngine ? (query.opticMerged ? 1 : 0) : -1));
            summary.AppendLine("camera_position=" + R(query.position.x) + "," + R(query.position.y) + "," + R(query.position.z));
            summary.AppendLine("camera_rotation=" + R(query.rotation.x) + "," + R(query.rotation.y) + "," + R(query.rotation.z) + "," + R(query.rotation.w));
            summary.AppendLine("camera_fov=" + (camera == null ? "-1" : R(2 * Mathf.Atan(1 / query.queryProjection.m11) * Mathf.Rad2Deg)));
            summary.AppendLine("detail_threshold_scale=" + (hasEngine ? R(query.detailThresholdScale) : "-1") +
                " (dispatched DetailDiameter x scale, area thresholds x scale^2; reference " + R(DetailPixelSpace.ReferenceDisplayHeight) + "px at " +
                R(DetailPixelSpace.ReferenceVerticalFovDegrees) + " deg vertical, capped at 1)");
            summary.AppendLine("camera_pixels=" + (camera == null ? "-1x-1" : camera.pixelWidth + "x" + camera.pixelHeight));
            summary.AppendLine("config_sha256=" + CensusConfigSha256(settings, camera));
            summary.AppendLine("pc_static_cells=" + staticCells);
            summary.AppendLine("instanced_groups=groups:" + instanceGroups.Count +
                ",last_member_groups:" + instanceGroups.Values.Count(members => members.Count(drawnInstanceMembers.Contains) == 1));
            summary.AppendLine("RawClassificationAvailable=" + rawAvailable +
                "; raw values require matching source version and packet coverage; other raw states are unavailable (-1), not visible. Native renderer-state census remains complete.");
            summary.AppendLine("DecalVisibleShareToleranceReason39=" + decalVisibleShareToleranceCount + "; decal visible-share tolerance; matching consumed raw reason=39.");
            summary.AppendLine("NearZoneReason40=" + nearZoneCount + "; near zone; matching consumed raw reason=40.");
            summary.AppendLine("VisibleReasons(state 0): " + VisibleReasonSummary(visibleReason0Count, visibleReasonCounts) +
                "; diagnostic why-visible reasons of the FPS evaluate path, matching consumed raw reason (state is unchanged; counts cover lanes with a matching raw packet only). " +
                "0 = state 0 without any diagnostic (EvaluateBox no longer emits it; unwritten/legacy packet bytes); 19 oriented projection rejected, fail-open before approximate refinements; " +
                "23 coarse Hi-Z test failed at level 0 and no refinement ran/concluded; 24 exact walk reached a nonoccluding level-0 cell (visibility proven at the finest source); " +
                "25 exact walk exhausted its 1024-cell read budget (inconclusive); 26 held-glimpse visible area beyond tolerance; 27 held-glimpse 1024-read cap (inconclusive); " +
                "28 decal visible share exceeded; 29 tiny-hole visible. The last stage that ran wins. Reason 40 (near zone, counted above) is a separate state-0 value; optic ring 34 is a state-3 hold only.");
            summary.AppendLine("BehindReasons48To55=" + behindFarCount + " BehindReason56=" + behindNearCount + " BehindHiddenEntries=" + (hasEngine ? _ledger.BehindHiddenCount : -1) +
                " BehindQueued=" + (hasEngine ? _behind.QueuedCount : -1) +
                "; off-screen behind classification: 48..55 far behind (bucket = 8*angle from directly behind/(180-cone half)), 56 behind within the keep-clear radius; matching consumed raw reason. " +
                "Behind hides are renderer-state evidence of hiding WITHOUT occlusion proof.");
            summary.AppendLine("SiblingShadowGroups=" + (hasEngine ? _shadows.SiblingShadowGroups : -1) + " SiblingShadowProxies=" + (hasEngine ? _shadows.SiblingShadowProxies : -1) +
                " SiblingShadowSuppressed=" + (hasEngine ? _shadows.SiblingShadowSuppressed : -1));
            summary.AppendLine("QueryPosition=" + query.position.ToString("R", CultureInfo.InvariantCulture) + " QueryRotation=" + query.rotation.ToString("R", CultureInfo.InvariantCulture));
            summary.AppendLine("QueryVP=" + CensusMatrix(query.censusQueryVP));
            summary.AppendLine("Frustum uses CURRENT unpadded world AABBs against the retained D query's exact D3D clip planes, or the active FPS camera non-jittered pose in A (x/y=-w..w, z=0..w). " +
                "Outside is deliberately not newly hidden by Hi-Z; freecam visibility outside the frozen frustum is not an occlusion failure.");
            summary.AppendLine("Colour/shadow columns mean active + enabled + !forceRenderingOff + compatible shadow mode, not a draw submission. " +
                "isVisible is Unity's last-camera visibility signal; materials, other cameras, distance/LOD and GPU state may further restrict actual drawing.");
            summary.AppendLine("raw/state/reason=-1 means no matching consumed lane (including dynamic version changes); state=raw&3, reason=raw>>2. " +
                "Entry flags and renderer state are current; raw is from the query packet. tiny_hole_held is current memory, not a GPU reason. applied_shadow is meaningful only while owned=1. " +
                "Diameter is twice the magnitude of the current UNPADDED world bounds extents; distance is camera-to-center.");
            summary.AppendLine("oriented_box is current registered box construction: 1 = oriented, 0 = AABB fallback or no registered box, -1 = no engine. oriented_boxes counts registered boxes only. " +
                "A per-view invalid/near-plane oriented projection still falls back to AABB on the GPU; this column is not per-query shader evidence.");
            summary.AppendLine("decal is current registered box classification: 1 = nonempty shared materials whose shaders all start with Decal/ (ordinal), 0 = registered box without the decal tag, " +
                "-1 = no registered entry/box (including mode A). decal_entries counts registered boxes carrying bit 1024, independently of kind.");
            summary.AppendLine("Mode A has no engine: entry/query/box/proof columns are -1. handoff_seed preserves the last D session's recorded seed outcome until the next handoff or scene/world end. " +
                "shader_bucket is slot zero's shader; shaders lists sorted unique slot shaders. pc_cell_visible ANDs shared static-cell memberships. " +
                "instanced_groups keys mesh/material/slot; last_member_groups counts exactly one estimated drawn member, not actual instanced submissions. " +
                "proof_age_frames starts on proof admission and is unavailable for entries not in a proof/admitted/pending state.");
            summary.AppendLine("config_sha256 hashes CensusPolicy with mode/UI state excluded (hiZSetting/Mode/Status/Actions); visible-share percent and minimum distance remain matched rendering policy. " +
                "Full Policy above retains all configuration provenance.");
            summary.AppendLine("Categories are exclusive: PC proxy; drawn PC shadow LOD; sibling shadow proxy drawn/suppressed; unregistered by eligibility; registered owned ShadowsOnly; registered colour off; " +
                "waiting/pending; registered visible by raw state/reason. All per-entry flags remain available in CSV. " +
                "Unregistered capacity denotes observed capacity, not proof that discovery attempted this renderer.");
            summary.AppendLine("in_query_frustum,category,drawn_colour_state,casts_shadow_state,count");
            foreach (var count in counts)
                summary.AppendLine(count.Key + "," + count.Value);
            summary.AppendLine("EstimatedQueryColourDraws=" + estimatedDraws + ": material slots of colour-drawn renderers not outside the query frustum and not deselected by the estimated LOD level. " +
                "An upper-bound renderer-side ESTIMATE for comparison with captured G-buffer draw counts, not a draw count: static batching merges, multi-pass/forward materials, cross-fade, " +
                "per-camera layer culling and non-Renderer draws (GPU instancing, command buffers, decals, terrain) are not modelled.");
            summary.AppendLine("category,renderer_type,lod_state,static_batched,renderers,estimated_query_colour_draws");
            foreach (var sums in drawCounts)
                summary.AppendLine(sums.Key + "," + sums.Value[0] + "," + sums.Value[1]);
            if (hasEngine)
            {
                // Enabled LODGroups whose census members draw no colour and cast no shadow: the first reason DisabledLods does not disable them.
                var blockCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
                int nondrawing = 0;
                foreach (var pair in groupDraws)
                {
                    var group = pair.Key;
                    if (pair.Value || group == null || !group.enabled)
                        continue;
                    nondrawing++;
                    if (!lodGroupBlocks.TryGetValue(group, out string block))
                        lodGroupBlocks[group] = block = _disabledLods.CensusGroup(group, _disabledLodApplyBlocked());
                    blockCounts.TryGetValue(block, out int blocked);
                    blockCounts[block] = blocked + 1;
                }
                summary.AppendLine("lod_groups_enabled_nondrawing=" + nondrawing + " disabled_lod_groups_engine=" + _disabledLods.DisabledGroupCount + " tracked=" + _disabledLods.TrackedGroupCount +
                    " ineligible=" + _disabledLods.IneligibleGroupCount + " pc_gate_held=" + _gateHolds.HeldCount);
                summary.AppendLine("Enabled LODGroups whose census members draw no colour and cast no shadow, by FIRST blocking reason (lod_group_block column of renderers.csv; " +
                    "lod_member_block is the per-member view): reason,groups");
                foreach (var pair in blockCounts)
                    summary.AppendLine("lod_block," + Csv(pair.Key) + "," + pair.Value);
            }
            File.WriteAllText(Path.Combine(directory, "summary.txt"), summary.ToString());
            return "Saved culling census (" + total + " renderers; state evidence, not GPU draw counts): " + directory;
        }
        catch (Exception error)
        {
            return "Culling census export failed: " + error.Message;
        }
    }

    #endregion
}
