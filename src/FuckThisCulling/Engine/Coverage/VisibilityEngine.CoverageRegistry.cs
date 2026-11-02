using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using EFT.Interactive;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private sealed partial class Entry
    {
        internal bool dynamic;
        internal bool retired;
        internal bool boundsDirty;
        internal bool attachedToPlayer;
        internal MeshFilter filter;
        internal Mesh mesh;
        internal Bounds rawBounds;
        internal Transform parent;
        internal LootItem loot;
        internal WorldInteractiveObject interactive;
        internal WindowBreaker window;
        internal Rigidbody body;
        internal Animator animator;
        internal Animation animation;
        internal Transform anchor;
        internal Transform anchorParent;
        internal int dynamicIndex;
        internal int auditIndex = -1;
        internal int rendererId;
        internal int incarnation;
        internal int checkedPass = -1;
        internal int checkedVersion;
        internal byte lastState = 255;
        internal byte coldAuditRemaining;
        internal Transform transform;
        internal GameObject gameObject;
        internal bool preparedMetadata;
        internal bool decal;
    }

    private readonly Dictionary<MeshRenderer, int> _rendererIndex = new Dictionary<MeshRenderer, int>();
    private readonly Dictionary<Component, List<int>> _ownerEntries = new Dictionary<Component, List<int>>();
    private readonly HashSet<MeshRenderer> _scanSeen = new HashSet<MeshRenderer>();
    private readonly List<int> _dynamicEntries = new List<int>();
    private readonly List<int> _dirtyBounds = new List<int>();
    private readonly List<int> _freeDynamicEntries = new List<int>();
    private List<int> _coverageAuditEntries = new List<int>();
    private readonly Queue<Component> _ownerQueue = new Queue<Component>();
    private readonly HashSet<Component> _queuedOwners = new HashSet<Component>();
    private readonly HashSet<Component> _retiredOwners = new HashSet<Component>();
    private readonly Dictionary<Component, float> _activationDeadline = new Dictionary<Component, float>();
    private static readonly List<int> EmptyOwnerIndices = new List<int>(0);
    private List<int> _ownerIndexBuffer;
    private List<MeshRenderer> _ownerRendererBuffer;
    internal int OwnerLookupScans;
    private CoverageLifecycle _coverageLifecycle;
    private bool _registryReady;
    private bool _nativeGlassActive;
    private bool _coverageAuditScope;
    private int _coverageFrame = -1;
    private int _coveragePass;
    private int _refreshCursor;
    private int _unownedRefreshes;
    private int _ownerInspections;
    private int _registrationSerial;
    private bool _smallDistanceEnabled;
    private float _smallDiameter;
    private float _smallDistance;
    private bool _boxSettingsCaptured;
    private float _boxScale;
    private float _boxPadding;
    private float _staticBoxPadding = -1;
    private float _depthBiasMaxMetres;
    private int _detailMode;
    private float _detailDistance;
    private float _detailDiameter;
    private float _detailVisibleArea;
    private Vector2 _detailOutputSize;
    internal double CoverageMs;
    private double _coverageAuditMs;
    internal int CoverageAuditChecks;
    internal int CoverageAuditCheapChecks;
    internal int CoverageAuditBoundsReads;
    internal long CoverageInvalidations;
    internal long CoverageRestorations;
    internal long DynamicCapacityDrops;
    internal int DynamicCount => _dynamicEntries.Count;
    internal int AuditedDynamicCount => _coverageAuditEntries?.Count ?? 0;
    internal bool NativeGlassActive => _nativeGlassActive;
    internal int ActiveDetailPolicy => _detailMode;
    internal Vector2 DetailDisplayPixels => _detailOutputSize;

    private void AddCandidate(MeshRenderer renderer, MeshFilter filter, Material[] materials)
    {
        if (_scanSeen.Contains(renderer))
            return;
        AddPreparedCandidate(CandidateMetadata(renderer, filter, materials, AncestorContext.Above(renderer.transform)));
    }

    private void AddPreparedCandidate(Entry e)
    {
        var renderer = e.renderer;
        if (!_scanSeen.Add(renderer))
            return;
        if (!e.preparedMetadata)
        {
            CaptureBounds(e);
            e.parent = e.transform.parent;
            e.mesh = e.filter.sharedMesh;
        }
        e.pc = _pc.Owned.Contains(renderer);
        e.proxy = _pc.Proxies.Contains(renderer);
        e.incarnation = ++_registrationSerial;
        if (_registryReady)
            e.dynamic = true; // Every late/reused slot needs incarnation validation.
        if (e.dynamic && !_preparing && _host.Mode != TestMode.D)
            return;
        if (!e.preparedMetadata)
            SetAnchor(e);
        if (!_registryReady)
        {
            _entries.Add(e);
            return;
        }
        int index;
        if (_freeDynamicEntries.Count > 0)
        {
            int last = _freeDynamicEntries.Count - 1;
            index = _freeDynamicEntries[last];
            _freeDynamicEntries.RemoveAt(last);
            DetachDisabledLod(index, _entries[index]);
            e.version = _entries[index].version + 1;
            e.boundsDirty = _entries[index].boundsDirty;
            _entries[index] = e;
        }
        else
        {
            if (_entries.Count >= _boxes.Length)
            {
                _scanSeen.Remove(renderer);
                DynamicCapacityDrops++;
                return;
            }
            index = _entries.Count;
            _entries.Add(e);
        }
        SyncHeldBit(index);
        CaptureBounds(e);
        _rendererIndex.Add(renderer, index);
        BindOwners(index);
        if (_preparing)
        {
            // Late preparation/handoff additions already contributed their initial
            // box count; reconciliation must replace, not double-count, that box.
            e.handoffSeeded = true;
            MarkHandoffDirty(index);
            if (_pc.IsOff)
                _pc.CaptureRendererBaseline(renderer);
        }
        Metrics?.Add(RuntimeMetrics.Counter.BoundsReads);
        AttachShadowGroups(e);
        // A gate hide that happened before this entry existed (startup retention, proxies, rebuilt engine) is counted now.
        if (_pc.Retained.HidesDetail(renderer))
            PcDetailHidden(renderer);
        if (e.dynamic)
        {
            e.dynamicIndex = _dynamicEntries.Count;
            _dynamicEntries.Add(index);
        }

        _boxes[index] = MakeBox(e, e.rawBounds);
        if (_boxes[index].valid == 1)
        {
            Eligible[e.kind]++;
            _eligibleLayerMask |= 1 << renderer.gameObject.layer;
        }
        if (e.dynamic)
            SyncCoverageAudit(index);
        InvalidateCoveragePackets(index);
        _deltaCache.Invalidate(index);
        MarkBoundsDirty(index);
    }

    private void InitializeCoverage()
    {
        var work = InitializeCoverageSteps(false);
        while (work.MoveNext())
        {
        }
    }

    private System.Collections.IEnumerator InitializeCoverageSteps(bool prepared)
    {
        _boxScale = _settings.BoundsScale.Value;
        _boxPadding = _settings.BoundsPadding.Value;
        _staticBoxPadding = _settings.StaticBoundsPadding.Value;
        _boxSettingsCaptured = true;
        _orientedBounds = _settings.OrientedBounds.Value;
        _depthBiasMaxMetres = _settings.DepthBiasMaxMetres.Value;
        _detailMode = (_preparing || _host.Mode == TestMode.D)
            ? Math.Min(2, Math.Max(0, (int)_settings.DetailPolicy.Value))
            : 0;
        _detailDistance = _settings.DetailDistance.Value;
        _detailDiameter = _settings.DetailDiameter.Value;
        _detailVisibleArea = _settings.DetailVisibleArea.Value;
        _heldGlimpseArea = _settings.HeldGlimpseArea.Value;
        _detailOutputSize = DetailDisplaySize();
        if (_detailOutputSize.x <= 0 || _detailOutputSize.y <= 0)
            _detailMode = 0;
        _smallDistanceEnabled = _settings.SmallObjectDistanceCull.Value;
        _smallDiameter = _settings.SmallObjectDiameter.Value;
        _smallDistance = _settings.SmallObjectDistance.Value;
        _nativeGlassActive = WindowsManager.Instance != null && WindowsManager.Instance.isActiveAndEnabled;
        if (!prepared && (_preparing || _host.Mode == TestMode.D) && _settings.CullLoot.Value)
            foreach (var loot in Resources.FindObjectsOfTypeAll<LootItem>())
                if (PcGeometryGate.SceneObject(loot) && loot.gameObject.activeInHierarchy && loot.GetComponentInParent<EFT.Player>(true) == null)
                    Walk(loot.transform, false);
        // Match the original static-before-dynamic ordering without sorting,
        // allocating a second registry or making an unbudgeted bulk copy.
        int left = 0;
        int right = _entries.Count - 1;
        while (left < right)
        {
            if (!_entries[left].dynamic)
                left++;
            else if (_entries[right].dynamic)
                right--;
            else
            {
                var swap = _entries[left];
                _entries[left++] = _entries[right];
                _entries[right--] = swap;
            }
            yield return null;
        }
        for (int i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            _rendererIndex.Add(e.renderer, i);
            if (e.dynamic)
            {
                e.dynamicIndex = _dynamicEntries.Count;
                _dynamicEntries.Add(i);
                BindOwners(i);
                SyncCoverageAudit(i);
            }
            yield return null;
        }
        _registryReady = true;
        if (!_preparing && _host.Mode == TestMode.D)
            _coverageLifecycle = new CoverageLifecycle(BeforeOwnerMutation, AfterOwnerMutation, Fail);
    }

    private IEnumerable<Component> Owners(Entry e)
    {
        if (e.loot != null)
            yield return e.loot;
        if (e.interactive != null)
            yield return e.interactive;
        if (e.window != null)
            yield return e.window;
        if (e.body != null)
            yield return e.body;
        if (e.animator != null)
            yield return e.animator;
        if (e.animation != null)
            yield return e.animation;
    }

    private void BindOwners(int index)
    {
        foreach (var owner in Owners(_entries[index]))
        {
            if (!_ownerEntries.TryGetValue(owner, out var indices))
                _ownerEntries.Add(owner, indices = new List<int>());
            indices.Add(index);
        }
    }

    private static void SetAnchor(Entry e)
    {
        Component owner = (Component)e.loot ?? (Component)e.interactive ?? (Component)e.window ?? (Component)e.body ?? (Component)e.animator ?? e.animation;
        e.anchor = owner != null ? owner.transform : e.transform;
        e.anchorParent = e.anchor.parent;
    }

    private void RebindOwners(int index)
    {
        var e = _entries[index];
        e.coldAuditRemaining = 0;
        DetachDisabledLod(index, e);
        // The body only edits ownerEntries, never e's owner fields, so the lazy sequence needs no copy.
        foreach (var owner in Owners(e))
        {
            if (_ownerEntries.TryGetValue(owner, out var list))
            {
                list.Remove(index);
                if (list.Count == 0)
                    _ownerEntries.Remove(owner);
            }
        }
        var r = e.renderer;
        ReadOwners(e);
        e.unsupportedRecoveryDriver = HasUnsupportedDriver(e);
        e.kind = MaterialKind(r.sharedMaterials, out e.decal);
        if (e.window != null)
            e.kind = 2;
        BindOwners(index);
        SetAnchor(e);
        SyncCoverageAudit(index);
    }

    private void SyncCoverageAudit(int index)
    {
        if (_coverageAuditEntries == null)
            _coverageAuditEntries = new List<int>(); // Isolated CPU fixtures.
        var e = _entries[index];
        bool audit = e.dynamic && !e.retired && e.loot == null && e.interactive == null && e.window == null;
        if (audit && e.auditIndex < 0)
        {
            e.auditIndex = _coverageAuditEntries.Count;
            _coverageAuditEntries.Add(index);
            SyncAuditLane(index);
            _auditStudy?.Added(index);
        }
        else if (!audit)
            RemoveCoverageAudit(index);
        else
            SyncAuditLane(index);
    }

    private void RemoveCoverageAudit(int index)
    {
        var e = _entries[index];
        e.coldAuditRemaining = 0;
        if (e.auditIndex < 0)
            return;
        _auditStudy?.Removed(e);
        int tail = _coverageAuditEntries[_coverageAuditEntries.Count - 1];
        _coverageAuditEntries[e.auditIndex] = tail;
        _entries[tail].auditIndex = e.auditIndex;
        _coverageAuditEntries.RemoveAt(_coverageAuditEntries.Count - 1);
        e.auditIndex = -1;
        SyncAuditLane(index);
    }

    private List<int> OwnerIndices(Component owner) => GatherOwnerIndices(owner, false);

    private List<int> GatherOwnerIndices(Component owner, bool descendants)
    {
        if (owner == null)
            return EmptyOwnerIndices;
        bool bound = _ownerEntries.TryGetValue(owner, out var membership);
        bool blocked = CoverageLifecycle.PlayerOwner(owner) || owner is LootItem && !owner.gameObject.activeInHierarchy;
        if (blocked && !bound)
            return EmptyOwnerIndices;
        // Callers finish consuming this snapshot before another lookup. RetireEntry
        // mutates ownerEntries, so returning its binding list directly is unsafe.
        var indices = _ownerIndexBuffer ?? (_ownerIndexBuffer = new List<int>());
        indices.Clear();
        if (bound)
            indices.AddRange(membership);
        if (blocked || bound && !descendants)
            return indices;
        // A native Init can adopt renderers already tracked under a different
        // owner. Use Unity's list overload; warmed hook paths allocate no arrays.
        var renderers = _ownerRendererBuffer ?? (_ownerRendererBuffer = new List<MeshRenderer>());
        renderers.Clear();
        OwnerLookupScans++;
        owner.GetComponentsInChildren<MeshRenderer>(true, renderers);
        foreach (var renderer in renderers)
        {
            if (_rendererIndex.TryGetValue(renderer, out int index) && !indices.Contains(index))
                indices.Add(index);
        }

        renderers.Clear();
        return indices;
    }

    private static bool HasUnsupportedDriver(Entry e) =>
        e.loot == null && e.interactive == null && e.window == null && (e.body != null || e.animator != null || e.animation != null);

    private bool CoverageEligible(Entry e) => CoverageReason(e, true) == AuditReason.Eligible;

    private AuditReason CoverageReason(Entry e, bool count)
    {
        var metrics = count ? Metrics : null;
        if (e.attachedToPlayer)
        {
            metrics?.Add(RuntimeMetrics.Counter.CoveragePlayer);
            return AuditReason.Player;
        }

        // Unknown drivers retain the original native short-circuit query order.
        if (e.loot == null && e.interactive == null && e.window == null &&
            (e.body != null || e.animator != null || e.animation != null))
        {
            metrics?.Add(RuntimeMetrics.Counter.CoverageUnknownDriver);
            return AuditReason.UnknownDriver;
        }

        if (e.kind == 2 && _nativeGlassActive)
        {
            metrics?.Add(RuntimeMetrics.Counter.CoverageNativeGlass);
            return AuditReason.NativeGlass;
        }

        // WindowBreaker mutates only its own Renderer and spawns pieces after damage; sibling panes under
        // the same intact owner are untouched and restore with the owner before any break.
        if (e.window != null && (!_settings.CullWindows.Value || e.window.IsDamaged || e.window.BrakeByDefault))
        {
            metrics?.Add(RuntimeMetrics.Counter.CoverageWindow);
            return AuditReason.Window;
        }

        if (e.loot != null && (!_settings.CullLoot.Value || e.loot.IsPhysicsOn || e.loot.RigidBody != null || e.loot.Platform != null || e.loot is EFT.Interactive.Corpse))
        {
            metrics?.Add(RuntimeMetrics.Counter.CoverageLoot);
            return AuditReason.Loot;
        }

        if (e.dynamic && e.loot == null && e.window == null && !_settings.CullMovables.Value)
        {
            metrics?.Add(RuntimeMetrics.Counter.CoverageMovable);
            return AuditReason.Movable;
        }

        return AuditReason.Eligible;
    }

    private Box MakeBox(Entry e, Bounds b)
    {
        uint tag = e.kind;
        if (e.decal)
            tag |= 1024u;
        if (_smallDistanceEnabled && b.extents.magnitude * 2 <= _smallDiameter)
            tag |= 256;
        // An owned entry stays a candidate whatever its flags: our own hide may be enabled=false.
        bool visibleCandidate = EligibleNow(e)
            && (!e.dynamic || e.startupCandidate || e.owned || _pc?.Retained.HasRetainedHidden(e.renderer) == true || e.renderer.enabled && !e.renderer.forceRenderingOff);
        float staticPadding = _boxSettingsCaptured ? _staticBoxPadding : _settings.StaticBoundsPadding.Value;
        bool useStaticPadding = staticPadding >= 0 && !e.dynamic && (e.kind == 0 || e.kind == 2);
        if (useStaticPadding)
            tag |= 512;
        float scale = _boxSettingsCaptured ? _boxScale : _settings.BoundsScale.Value;
        float padding = useStaticPadding ? staticPadding : _boxSettingsCaptured ? _boxPadding : _settings.BoundsPadding.Value;
        e.orientedBox = TryOrientedAxes(e.localBounds, e.matrix, b, scale, padding, _orientedBounds, e.staticBatched, out e.axes);
        return new Box { center = b.center, extent = b.extents * scale + Vector3.one * padding, tag = tag, valid = visibleCandidate ? 1u : 0u };
    }

    private void MarkBoundsDirty(int index)
    {
        if (_boxAxes != null)
            _boxAxes[index] = _entries[index].axes;
        ConfigureClassification(index);
        // All runtime validity transitions (including cold recovery) pass here.
        // Adopt retained PC flags before either owner can write another hide.
        if (!_preparing)
            SeedStartupVisibility(index);
        _auditStudy?.Query(_entries[index], _boxes[index].valid);
        SyncAuditLane(index);
        var e = _entries[index];
        if (e.boundsDirty)
            return;
        e.boundsDirty = true;
        _dirtyBounds.Add(index);
    }

    private void FlushBounds()
    {
        if (_dirtyBounds.Count == 0)
            return;
        Metrics?.Add(RuntimeMetrics.Counter.DirtyBoundsEntries, _dirtyBounds.Count);
        _dirtyBounds.Sort();
        int first = _dirtyBounds[0];
        int last = first;
        for (int i = 1; i < _dirtyBounds.Count; i++)
        {
            int next = _dirtyBounds[i];
            if (next - last <= 16)
            {
                last = next;
                continue;
            }

            _bounds.SetData(_boxes, first, first, last - first + 1);
            _axesBounds?.SetData(_boxAxes, first, first, last - first + 1);
            Metrics?.Add(RuntimeMetrics.Counter.BoundsUploadRanges);
            Metrics?.Add(RuntimeMetrics.Counter.BoundsUploadElements, last - first + 1);
            first = last = next;
        }
        _bounds.SetData(_boxes, first, first, last - first + 1);
        _axesBounds?.SetData(_boxAxes, first, first, last - first + 1);
        Metrics?.Add(RuntimeMetrics.Counter.BoundsUploadRanges);
        Metrics?.Add(RuntimeMetrics.Counter.BoundsUploadElements, last - first + 1);
        foreach (int index in _dirtyBounds)
            _entries[index].boundsDirty = false;
        _dirtyBounds.Clear();
    }

    private void InvalidateEntry(int index)
    {
        WakeColdRecovery(index);
        var e = _entries[index];
        bool wasOwned = e.owned;
        Restore(index);
        if (wasOwned)
            CoverageRestorations++;
        BehindDequeue(index);
        CancelHide(index);
        RemoveDesired(index);
        RemoveWaiting(index);
        RemoveRetry(index);
        _auditStudy?.Change(e, 0);
        e.lastState = 255;
        e.coldAuditRemaining = 0;
        e.admitted = false;
        e.occludedSamples = 0;
        e.version++;
        InvalidateCoveragePackets(index);
        _deltaCache.Invalidate(index);
        CoverageInvalidations++;
        CopyFrustumCounts();
    }

    private void PromoteDynamic(int index)
    {
        var e = _entries[index];
        if (e.dynamic)
            return;
        _pc?.Retained.ReleaseRetainedForMutation(e.renderer);
        InvalidateEntry(index);
        e.dynamic = true;
        e.dynamicIndex = _dynamicEntries.Count;
        _dynamicEntries.Add(index);
        SyncPcFollow(index);
        SyncBehind(index);
        SyncCoverageAudit(index);
        if ((_boxes[index].tag & 512u) != 0)
        {
            // A promoted static mesh must use the dynamic proof volume,
            // not retain a static-only padding override.
            uint valid = _boxes[index].valid;
            _boxes[index] = MakeBox(e, e.rawBounds);
            _boxes[index].valid = valid;
            MarkBoundsDirty(index);
        }
    }

    private void RetireEntry(int index)
    {
        var e = _entries[index];
        if (e.retired)
            return;
        _pc?.Retained.ReleaseRetainedForMutation(e.renderer);
        InvalidateEntry(index);
        if (_boxes[index].valid == 1)
            Eligible[e.kind]--;
        DetachDisabledLod(index, e);
        DetachShadowGroups(e);
        _boxes[index].valid = 20;
        MarkBoundsDirty(index);
        e.retired = true;
        _auditStudy?.Change(e, 4);
        RemoveCoverageAudit(index);
        if (!ReferenceEquals(e.renderer, null))
        {
            _rendererIndex.Remove(e.renderer);
            _scanSeen.Remove(e.renderer);
        }

        foreach (var owner in Owners(e))
        {
            if (_ownerEntries.TryGetValue(owner, out var indices))
            {
                indices.Remove(index);
                if (indices.Count == 0)
                    _ownerEntries.Remove(owner);
            }
        }
        if (e.dynamic)
        {
            int tail = _dynamicEntries[_dynamicEntries.Count - 1];
            _dynamicEntries[e.dynamicIndex] = tail;
            _entries[tail].dynamicIndex = e.dynamicIndex;
            _dynamicEntries.RemoveAt(_dynamicEntries.Count - 1);
            _freeDynamicEntries.Add(index);
        }
    }

    private void BeforeOwnerMutation(Component owner, bool retire)
    {
        if (_disposed || ReferenceEquals(owner, null))
            return;
        if (CoverageLifecycle.PlayerOwner(owner))
        {
            // Held equipment that was never world loot has no membership. In
            // particular, do not add every bot weapon/ammo owner to retiredOwners.
            if (_ownerEntries.TryGetValue(owner, out var held))
                while (held.Count > 0)
                    RetireEntry(held[held.Count - 1]);
            _activationDeadline.Remove(owner);
            return;
        }
        _pc?.Retained.ReleaseRetainedOwner(owner);
        if (retire)
            _retiredOwners.Add(owner);
        if (retire)
            _activationDeadline.Remove(owner);
        var indices = OwnerIndices(owner);
        // Retiring modifies the binding list. Mutations retain the existing
        // incarnation but immediately revoke every queued/applied proof.
        if (retire)
        {
            foreach (int index in indices)
                RetireEntry(index);
        }
        else
            foreach (int index in indices)
                InvalidateEntry(index);
    }

    private void AfterOwnerMutation(Component owner, bool initialized)
    {
        if (_disposed || owner == null)
            return;
        if (CoverageLifecycle.PlayerOwner(owner))
        {
            BeforeOwnerMutation(owner, true);
            return;
        }
        if (initialized)
            _retiredOwners.Remove(owner);
        if (_retiredOwners.Contains(owner))
            return;
        if (initialized || !owner.gameObject.activeInHierarchy)
            _activationDeadline[owner] = Time.unscaledTime + 5;
        if (!_queuedOwners.Add(owner))
            return;
        _ownerQueue.Enqueue(owner);
    }

    private void InspectOwner(Component owner)
    {
        if (owner == null || _retiredOwners.Contains(owner) || !PcGeometryGate.SceneObject(owner))
            return;
        if (CoverageLifecycle.PlayerOwner(owner))
        {
            BeforeOwnerMutation(owner, true);
            return;
        }
        // Inactive pooled equipment cannot contribute candidates. Its bound
        // membership still retires, without descendant discovery.
        var indices = GatherOwnerIndices(owner, true);
        foreach (int index in indices)
            RetireEntry(index);
        if (!owner.gameObject.activeInHierarchy)
            return;
        if (owner is WindowBreaker window && (window.IsDamaged || window.BrakeByDefault))
            return;
        Walk(owner.transform, false);
    }

    private void RefreshCoverage()
    {
        if (_dynamicEntries == null)
        {
            // Isolated uninitialized CPU fixtures.
            Metrics?.Add(RuntimeMetrics.Counter.CoverageNoRegistry);
            return;
        }
        AttachAuditPopulation(Metrics);
        _auditStudy?.Batch();
        _coverageLifecycle?.ReportMutations(_host);
        long start = Stopwatch.GetTimestamp();
        if (_coverageFrame != Time.frameCount)
        {
            _coverageFrame = Time.frameCount;
            CoverageMs = _coverageAuditMs = 0;
            CoverageAuditChecks = CoverageAuditCheapChecks = CoverageAuditBoundsReads = 0;
            _unownedRefreshes = _ownerInspections = _coldRecoveryFrameVisits = 0;
        }
        _coveragePass++;
        try
        {
            bool manager = WindowsManager.Instance != null && WindowsManager.Instance.isActiveAndEnabled;
            if (manager != _nativeGlassActive)
            {
                _nativeGlassActive = manager;
                // Ownership transitions are rare; invalidate every pane,
                // including static panes, before the native path can take over.
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (!_entries[i].retired && _entries[i].kind == 2)
                    {
                        _pc?.Retained.ReleaseRetainedForMutation(_entries[i].renderer);
                        InvalidateEntry(i);
                        uint valid = EligibleNow(_entries[i]) ? 1u : 0u;
                        if (_boxes[i].valid == 1)
                            Eligible[2]--;
                        _boxes[i].valid = valid;
                        if (valid == 1)
                            Eligible[2]++;
                        MarkBoundsDirty(i);
                    }
                }
            }
            if (!Frozen)
                for (int n = 0, limit = Math.Min(Math.Max(0, 4 - _ownerInspections), _ownerQueue.Count); n < limit; n++)
                {
                    _ownerInspections++;
                    Metrics?.Add(RuntimeMetrics.Counter.OwnerInspections);
                    var owner = _ownerQueue.Dequeue();
                    _queuedOwners.Remove(owner);
                    if (owner != null
                        && !_retiredOwners.Contains(owner)
                        && !owner.gameObject.activeInHierarchy
                        && _activationDeadline.TryGetValue(owner, out float deadline)
                        && Time.unscaledTime < deadline)
                    {
                        Metrics?.Add(RuntimeMetrics.Counter.OwnerDeferred);
                        _queuedOwners.Add(owner);
                        _ownerQueue.Enqueue(owner);
                        continue;
                    }
                    if (!ReferenceEquals(owner, null))
                        _activationDeadline.Remove(owner);
                    InspectOwner(owner);
                }
            // Hook-covered loot/doors/windows never enter this audit list:
            // they retain cached bounds until a native lifecycle mutation.
            // Only unrecognized entries have a bounded fallback audit.
            // A queued hide still checks its actual geometry before writing.
            if (!_auditLanesReady)
                InitializeAuditLanes();
            RunBackgroundAudit(ColdRecoveryCount > 0 || _coldRecovery.Phase != FuckThisCulling.Engine.ColdRecoveryPhase.Idle ? Time.unscaledTimeAsDouble : 0);
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally
        {
            double elapsed = MillisecondsSince(start);
            CoverageMs += elapsed;
            Metrics?.Duration(RuntimeMetrics.Counter.CoverageMs, elapsed);
            Metrics?.Add(RuntimeMetrics.Counter.CoverageCalls);
        }
    }

    private void RefreshDynamicEntry(int index)
    {
        bool audit = _coverageAuditScope;
        _coverageAuditScope = false;
        try
        {
            RefreshDynamicEntryCore(index);
        }
        finally
        {
            _coverageAuditScope = audit;
        }
    }

    private bool RefreshDynamicEntryCore(int index)
    {
        var e = _entries[index];
        bool fullRefresh = false;
        try
        {
            if (e.retired)
            {
                e.coldAuditRemaining = 0;
                Metrics?.Add(RuntimeMetrics.Counter.AuditRetired);
                return false;
            }

            if (e.coldAuditRemaining != 0
                && (!_coverageAuditScope
                    || !e.dynamic
                    || e.attachedToPlayer
                    || _boxes[index].valid != 0
                    || e.owned
                    || e.pending
                    || e.desired
                    || e.waiting
                    || e.retry
                    || e.admitted))
                e.coldAuditRemaining = 0;
            if (e.checkedPass == _coveragePass && e.checkedVersion == e.version)
            {
                Metrics?.Add(RuntimeMetrics.Counter.AuditAlreadyChecked);
                return false;
            }
            var r = e.renderer;
            if (r == null)
            {
                Metrics?.Add(RuntimeMetrics.Counter.AuditMissingRenderer);
                RetireEntry(index);
                return false;
            }
            bool playerChecked = e.owned || e.attachedToPlayer;
            if (playerChecked && RejectPlayerAncestry(index))
            {
                Metrics?.Add(RuntimeMetrics.Counter.AuditPlayer);
                e.checkedPass = _coveragePass;
                e.checkedVersion = e.version;
                return false;
            }
            var transform = e.transform ?? r.transform;
            var parent = transform.parent;
            var anchor = e.anchor;
            if (e.coldAuditRemaining != 0)
            {
                // Only anchor-parent/eligibility metadata may wait. Renderer
                // liveness and the actual sibling-group parent retain cadence.
                if (parent == e.parent && anchor != null && HasUnsupportedDriver(e))
                {
                    e.coldAuditRemaining--;
                    Metrics?.Add(RuntimeMetrics.Counter.AuditColdDeferred);
                    _auditStudy?.Deferred(e);
                    // Do not dedupe a later direct/pending validation this pass.
                    return false;
                }
                e.coldAuditRemaining = 0;
            }
            bool ownerChanged = parent != e.parent || anchor == null || (ReferenceEquals(anchor, transform) ? parent : anchor.parent) != e.anchorParent;
            if (ownerChanged)
            {
                if (parent != e.parent)
                    _auditStudy?.Change(e, 1);
                _auditStudy?.Change(e, 2);
                _pc?.Retained.ReleaseRetainedForMutation(r);
                InvalidateEntry(index);
                if (_boxes[index].valid == 1)
                    Eligible[e.kind]--;
                DetachShadowGroups(e);
                DetachDisabledLod(index, e);
                _boxes[index].valid = 0;
                RebindOwners(index);
                e.parent = parent;
                e.attachedToPlayer = !playerChecked && r.GetComponentInParent<EFT.Player>(true) != null;
                playerChecked = true;
                MarkBoundsDirty(index);
                AttachShadowGroups(e);
            }
            fullRefresh = true;
            e.unsupportedRecoveryDriver = HasUnsupportedDriver(e);
            bool eligible = EligibleNow(e);
            if (!eligible || !e.owned && (!r.enabled || r.forceRenderingOff) && _pc?.Retained.HasRetainedHidden(r) != true)
            {
                Metrics?.Add(RuntimeMetrics.Counter.AuditIneligibleOrDisabled);
                Metrics?.Add(eligible ? RuntimeMetrics.Counter.AuditExternalDisabled : RuntimeMetrics.Counter.AuditIneligible);
                if (_boxes[index].valid == 1 || e.owned || e.pending || e.desired)
                {
                    InvalidateEntry(index);
                    if (_boxes[index].valid == 1)
                        Eligible[e.kind]--;
                    _boxes[index].valid = 0;
                    MarkBoundsDirty(index);
                }

                if (_coverageAuditScope
                    && !_scheduledColdRecovery
                    && e.dynamic
                    && !e.attachedToPlayer
                    && _boxes[index].valid == 0
                    && !e.owned
                    && !e.pending
                    && !e.desired
                    && !e.waiting
                    && !e.retry
                    && !e.admitted
                    && e.anchor != null
                    && HasUnsupportedDriver(e))
                    e.coldAuditRemaining = 3;
                e.checkedPass = _coveragePass;
                e.checkedVersion = e.version;
                return false;
            }
            // Unity permits custom world bounds independent of matrix, sharedMesh
            // and localBounds. Unchanged cached geometry cannot skip this read.
            var b = r.bounds;
            var matrix = r.localToWorldMatrix;
            var mesh = e.filter == null ? null : e.filter.sharedMesh;
            var local = r.localBounds;
            bool staticBatched = r.isPartOfStaticBatch;
            Metrics?.Add(RuntimeMetrics.Counter.AuditBoundsRead);
            Metrics?.Add(RuntimeMetrics.Counter.BoundsReads);
            Metrics?.Add(
                !e.owned && !e.pending && !e.desired && !e.waiting
                    ? RuntimeMetrics.Counter.AuditColdBoundsRead
                    : RuntimeMetrics.Counter.AuditActiveProofBoundsRead);
            if (ownerChanged || matrix != e.matrix || parent != e.parent)
            {
                if (!playerChecked)
                    e.attachedToPlayer = r.GetComponentInParent<EFT.Player>(true) != null;
                if (e.attachedToPlayer)
                    eligible = false;
            }
            uint valid = mesh != null && eligible ? 1u : 0u;
            bool axesChanged = _orientedBounds && (!local.Equals(e.localBounds) || staticBatched != e.staticBatched);
            if (ownerChanged || matrix != e.matrix || parent != e.parent || mesh != e.mesh || !b.Equals(e.rawBounds) || axesChanged || valid != _boxes[index].valid)
            {
                if (matrix != e.matrix || parent != e.parent || mesh != e.mesh || !b.Equals(e.rawBounds) || axesChanged)
                    _pc?.Retained.ReleaseRetainedForMutation(r);
                if (_auditStudy != null && (matrix != e.matrix || mesh != e.mesh || !b.Equals(e.rawBounds) || axesChanged))
                    _auditStudy.Change(e, 3);
                var tested = _boxes[index];
                var volume = new Bounds(tested.center, tested.extent * 2);
                bool smallTag = _smallDistanceEnabled && b.extents.magnitude * 2 <= _smallDiameter;
                // Proof belongs to the tested world-space volume. Ordinary
                // movement inside that volume does not invalidate occlusion of
                // the entire region. Mesh/owner/eligibility changes still do.
                // AABB containment cannot retain a changed oriented proof.
                bool withinProof = !e.orientedBox
                    && !axesChanged
                    && !ownerChanged
                    && mesh == e.mesh
                    && valid == 1
                    && tested.valid == 1
                    && volume.Contains(b.min)
                    && volume.Contains(b.max)
                    && ((tested.tag & 256u) != 0) == smallTag;
                if (withinProof)
                {
                    Metrics?.Add(RuntimeMetrics.Counter.AuditWithinProof);
                    e.matrix = matrix;
                    e.parent = parent;
                    UpdateShadowBounds(index, b, local, staticBatched);
                    e.checkedPass = _coveragePass;
                    e.checkedVersion = e.version;
                    return true;
                }
                if (!ownerChanged)
                {
                    InvalidateEntry(index);
                    if (_boxes[index].valid == 1)
                        Eligible[e.kind]--;
                }
                e.matrix = matrix;
                e.parent = parent;
                e.mesh = mesh;
                UpdateShadowBounds(index, b, local, staticBatched);
                _boxes[index] = MakeBox(e, b);
                _boxes[index].valid = valid;
                if (valid == 1)
                {
                    Eligible[e.kind]++;
                    _eligibleLayerMask |= 1 << (e.gameObject ?? r.gameObject).layer;
                }
                MarkBoundsDirty(index);
                Metrics?.Add(RuntimeMetrics.Counter.AuditRebuilt);
            }
            else
                Metrics?.Add(RuntimeMetrics.Counter.AuditUnchanged);
            e.localBounds = local;
            e.staticBatched = staticBatched;
            _auditStudy?.Query(e, _boxes[index].valid);
            e.checkedPass = _coveragePass;
            e.checkedVersion = e.version;
            return true;
        }
        finally
        {
            if (fullRefresh)
                e.coldRecoveryWake = false;
            // Never-cold supported entries cannot change lanes; membership events synchronize separately.
            if (ColdRecoveryEnabled && (e.unsupportedRecoveryDriver || e.coldRecoveryNode != null))
                SyncAuditLane(index);
        }
    }

    private bool ValidatePendingGeometry(int index)
    {
        var e = _entries[index];
        if (!e.dynamic)
            return true;
        long start = Stopwatch.GetTimestamp();
        int version = e.version;
        try
        {
            if (RejectPlayerAncestry(index))
                return false;
            RefreshDynamicEntry(index);
            return !e.retired && e.version == version && _boxes[index].valid == 1;
        }
        finally
        {
            double elapsed = MillisecondsSince(start);
            CoverageMs += elapsed;
            Metrics?.Duration(RuntimeMetrics.Counter.CoverageMs, elapsed);
            Metrics?.Add(RuntimeMetrics.Counter.CoverageCalls);
        }
    }

    private bool RejectPlayerAncestry(int index)
    {
        var e = _entries[index];
        if (e.renderer == null)
            return true;
        bool player = e.renderer.GetComponentInParent<EFT.Player>(true) != null;
        if (player)
        {
            _pc?.Retained.ReleaseRetainedForMutation(e.renderer);
            DetachDisabledLod(index, e);
            if (!e.attachedToPlayer || e.owned || e.pending || e.desired || _boxes[index].valid == 1)
            {
                InvalidateEntry(index);
                if (_boxes[index].valid == 1)
                    Eligible[e.kind]--;
                _boxes[index].valid = 0;
                MarkBoundsDirty(index);
            }
            e.attachedToPlayer = true;
            return true;
        }
        if (e.attachedToPlayer)
        {
            InvalidateEntry(index);
            if (_boxes[index].valid == 1)
                Eligible[e.kind]--;
            _boxes[index].valid = 0;
            e.attachedToPlayer = false;
            RebindOwners(index);
            MarkBoundsDirty(index);
        }
        return false;
    }

    private void ValidateCoverageResult(Slot slot)
    {
        if (slot.coverageRecorded)
        {
            // Mutations mark all captured packets synchronously, including
            // busy readbacks and retained data. No full dynamic sweep.
            foreach (int index in slot.invalidatedEntries)
                GuardCoverageLane(slot, index);
            return;
        }
        // Legacy isolated fixtures construct versioned packets directly.
        foreach (int index in _dynamicEntries)
        {
            var e = _entries[index];
            if (slot.entryVersions != null && slot.entryVersions[index] == e.version)
                continue;
            GuardCoverageLane(slot, index);
        }
    }

    private void GuardCoverageLane(Slot slot, int index)
    {
        int word = 4 + index / 4;
        int shift = (index & 3) * 8;
        if (word >= slot.data.Length)
            return;
        slot.data[word] = (slot.data[word] & ~(255u << shift)) | ((22u << 2 | 2u) << shift);
    }

    private void InvalidateCoveragePackets(int index)
    {
        if (_slots == null)
            return;
        foreach (var slot in _slots)
            if (slot != null && slot.coverageRecorded)
                slot.invalidatedEntries.Add(index);
    }

    private void SnapshotCoverage(Slot slot)
    {
        slot.invalidatedEntries.Clear();
        slot.coverageRecorded = true;
        // Version snapshots are diagnostic-only. Normal gameplay neither
        // walks dynamicEntries here nor allocates a version array.
        slot.versionSnapshotValid = _trace != null;
        if (!slot.versionSnapshotValid)
            return;
        if (slot.entryVersions == null)
            slot.entryVersions = new int[_boxes.Length];
        foreach (int index in _dynamicEntries)
            slot.entryVersions[index] = _entries[index].version;
    }
}
