using System.Collections.Generic;
using System.Runtime.CompilerServices;
using EFT.Interactive;
using UnityEngine;

namespace FuckThisCulling.Engine;

// Slot identity for every registered mesh renderer. The slot index is the only shared address: a dynamic slot is retired, pushed on the free list and
// reused by a different renderer, so identity across time is (slot, Version). Owns staging adds, Seal(capacity), the dynamic reserve and free list, the
// renderer index, owner membership and its queues, retire/promote/rebind, version/incarnation and the per-kind eligible counters.
// No member exposes owned storage: reads are per-slot accessors, writes are explicit mutators.
internal sealed class RendererRegistry
{
    // Staging input produced by preparation (and by late registration) before a slot exists. Registration copies it into a private Record.
    internal sealed class Candidate
    {
        internal MeshRenderer Renderer { get; }
        internal MeshFilter Filter { get; }
        internal Transform Transform { get; }
        internal GameObject GameObject { get; }
        internal int RendererId { get; }
        internal bool Sky { get; }
        internal byte Kind { get; private set; }
        internal bool Decal { get; private set; }
        internal bool Dynamic { get; private set; }
        // Evaluated with the owners when the candidate is classified, not when it is admitted.
        internal bool UnsupportedDriver { get; private set; }
        internal CoverageClassifier.Owners Owners { get; private set; }
        internal Transform Anchor { get; private set; }
        internal Transform AnchorParent { get; private set; }
        internal Transform Parent { get; private set; }
        internal Mesh Mesh { get; private set; }
        internal Matrix4x4 Matrix { get; private set; }
        internal Bounds RawBounds { get; private set; }
        internal Bounds LocalBounds { get; private set; }
        internal bool StaticBatched { get; private set; }
        internal bool Pc { get; private set; }
        internal bool Proxy { get; private set; }
        internal int Incarnation { get; private set; }

        internal Candidate(MeshRenderer renderer, MeshFilter filter, Material[] materials, in CoverageClassifier.Owners owners)
        {
            Sky = CoverageClassifier.IsSky(materials);
            Transform = renderer.transform;
            Kind = CoverageClassifier.MaterialKind(materials, out bool decal);
            Renderer = renderer;
            Filter = filter;
            Mesh = filter.sharedMesh;
            Parent = Transform.parent;
            GameObject = renderer.gameObject;
            RendererId = renderer.GetInstanceID();
            Matrix = renderer.localToWorldMatrix;
            RawBounds = renderer.bounds;
            LocalBounds = renderer.localBounds;
            StaticBatched = renderer.isPartOfStaticBatch;
            Decal = decal;
            Owners = owners;
            Classify();
        }

        private void Classify()
        {
            Dynamic = Owners.Dynamic;
            UnsupportedDriver = Owners.UnsupportedDriver;
            if (Owners.Window != null)
                Kind = 2;
            CoverageClassifier.ResolveAnchor(Owners, Transform, out var anchor, out var anchorParent);
            Anchor = anchor;
            AnchorParent = anchorParent;
        }

        internal bool NeedsOwnerRevalidation() => CoverageClassifier.OwnersStale(Transform, Parent, Anchor, AnchorParent, Owners);

        // Re-reads owners and material kind after a lifecycle mutation, then re-derives dynamic and the anchor.
        internal void RefreshOwners()
        {
            Owners = CoverageClassifier.Owners.Read(Renderer);
            Kind = CoverageClassifier.MaterialKind(Renderer.sharedMaterials, out bool decal);
            Decal = decal;
            Classify();
        }

        internal void RefreshGeometry()
        {
            Matrix = Renderer.localToWorldMatrix;
            RawBounds = Renderer.bounds;
            LocalBounds = Renderer.localBounds;
            StaticBatched = Renderer.isPartOfStaticBatch;
            Parent = Transform.parent;
            Mesh = Filter.sharedMesh;
        }

        internal void Stamp(bool pc, bool proxy, int incarnation, bool open)
        {
            Pc = pc;
            Proxy = proxy;
            Incarnation = incarnation;
            // Every late/reused slot needs incarnation validation.
            if (open)
                Dynamic = true;
        }
    }

    // Read-only identity handle on one slot's record. It keeps reading the same record after the slot is retired and reused, which is how
    // diagnostics that outlive a slot observe the retired occupant. It carries values only; there is no way to write through it.
    internal readonly struct View
    {
        private readonly Record _record;

        // The record type is private to the registry; only the registry constructs views.
        internal View(object record)
        {
            _record = (Record)record;
        }

        internal MeshRenderer Renderer => _record.renderer;
        internal GameObject GameObject => _record.gameObject;
        internal Transform Transform => _record.transform;
        internal MeshFilter Filter => _record.filter;
        internal bool Retired => _record.retired;
        internal int Incarnation => _record.incarnation;
        internal int RendererId => _record.rendererId;
        internal Rigidbody Body => _record.owners.Body;
        internal Animator Animator => _record.owners.Animator;
        internal Animation Animation => _record.owners.Animation;
    }

    private sealed class Record
    {
        internal MeshRenderer renderer;
        internal Transform transform;
        internal GameObject gameObject;
        internal MeshFilter filter;
        internal Mesh mesh;
        internal byte kind;
        internal bool pc;
        internal bool proxy;
        internal bool sky;
        internal bool decal;
        internal bool dynamic;
        internal bool retired;
        internal CoverageClassifier.Owners owners;
        internal bool attachedToPlayer;
        internal Transform parent;
        internal Transform anchor;
        internal Transform anchorParent;
        internal Bounds rawBounds;
        internal Bounds localBounds;
        internal bool staticBatched;
        internal Matrix4x4 matrix;
        internal int version = 1;
        internal int incarnation;
        internal int rendererId;
        internal bool preparedMetadata;
        internal int dynamicIndex;
        internal int checkedPass = -1;
        internal int checkedVersion;
        internal bool startupCandidate;

        internal Record(Candidate c)
        {
            renderer = c.Renderer;
            transform = c.Transform;
            gameObject = c.GameObject;
            filter = c.Filter;
            mesh = c.Mesh;
            kind = c.Kind;
            pc = c.Pc;
            proxy = c.Proxy;
            sky = c.Sky;
            decal = c.Decal;
            dynamic = c.Dynamic;
            owners = c.Owners;
            parent = c.Parent;
            anchor = c.Anchor;
            anchorParent = c.AnchorParent;
            rawBounds = c.RawBounds;
            localBounds = c.LocalBounds;
            staticBatched = c.StaticBatched;
            matrix = c.Matrix;
            incarnation = c.Incarnation;
            rendererId = c.RendererId;
            preparedMetadata = true;
        }
    }

    private readonly List<Record> _records = new List<Record>();
    private readonly Dictionary<MeshRenderer, int> _rendererIndex = new Dictionary<MeshRenderer, int>();
    private readonly HashSet<MeshRenderer> _scanSeen = new HashSet<MeshRenderer>();
    private readonly List<int> _dynamicSlots = new List<int>();
    private readonly List<int> _freeDynamicSlots = new List<int>();
    private readonly Dictionary<Component, List<int>> _ownerSlots = new Dictionary<Component, List<int>>();
    private readonly Queue<Component> _ownerQueue = new Queue<Component>();
    private readonly HashSet<Component> _queuedOwners = new HashSet<Component>();
    private readonly HashSet<Component> _retiredOwners = new HashSet<Component>();
    private readonly Dictionary<Component, float> _activationDeadline = new Dictionary<Component, float>();
    // Callers finish consuming a gathered snapshot before another lookup: retiring mutates the owner membership lists.
    private readonly List<int> _gathered = new List<int>();
    private readonly List<MeshRenderer> _ownerRenderers = new List<MeshRenderer>();
    private readonly int[] _eligible = new int[3];
    private int _registrationSerial;
    private int _capacity;
    private int _reservedLayerMask;
    private int _eligibleLayerMask;
    private bool _open;
    private bool _sealed;

    internal int Count => _records.Count;
    internal int Capacity => _capacity;
    // Registration appends to staging until the registry opens; afterwards every addition is a dynamic slot.
    internal bool IsOpen => _open;
    internal bool IsSealed => _sealed;
    internal bool AtCapacity => _sealed && _records.Count >= _capacity && _freeDynamicSlots.Count == 0;
    internal int DynamicCount => _dynamicSlots.Count;
    internal int FreeDynamicCount => _freeDynamicSlots.Count;
    internal long DynamicCapacityDrops { get; private set; }
    internal int OwnerLookupScans { get; private set; }
    internal int ReservedLayerMask => _reservedLayerMask;
    internal int EligibleLayerMask => _eligibleLayerMask;
    internal int OwnerQueueCount => _ownerQueue.Count;

    /// <summary>
    /// Enumerates the slot positions in order. Like the list it replaces (the former entry list), the enumeration throws <see cref="System.InvalidOperationException"/>
    /// when a slot is staged, placed or swapped during it: the shadow topology passes rely on that to fail a preparation that is racing a registration.
    /// </summary>
    /// <returns>A struct cursor for <c>foreach</c>; it allocates nothing.</returns>
    internal SlotCursor Slots() => new SlotCursor(this);

    /// <summary>Struct enumerator over the slot positions; wraps the record list's own enumerator so its mutation check is the list's.</summary>
    internal struct SlotCursor
    {
        private List<Record>.Enumerator _records;
        private int _slot;

        internal SlotCursor(RendererRegistry registry)
        {
            _records = registry._records.GetEnumerator();
            _slot = -1;
        }

        /// <summary>The slot at the cursor.</summary>
        public int Current => _slot;

        /// <summary>Advances to the next slot.</summary>
        /// <returns>False after the last slot.</returns>
        public bool MoveNext()
        {
            if (!_records.MoveNext())
                return false;
            _slot++;
            return true;
        }

        /// <summary>Returns this cursor, so it can be the target of <c>foreach</c>.</summary>
        public SlotCursor GetEnumerator() => this;
    }

    // ---- Per-slot reads ---------------------------------------------------------------------------------------------------------

    internal MeshRenderer Renderer(int slot) => _records[slot].renderer;
    internal Transform Transform(int slot) => _records[slot].transform;
    internal GameObject GameObject(int slot) => _records[slot].gameObject;
    internal MeshFilter Filter(int slot) => _records[slot].filter;
    internal Mesh Mesh(int slot) => _records[slot].mesh;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal byte Kind(int slot) => _records[slot].kind;
    internal bool IsPc(int slot) => _records[slot].pc;
    internal bool IsProxy(int slot) => _records[slot].proxy;
    internal bool IsSky(int slot) => _records[slot].sky;
    internal bool IsDecal(int slot) => _records[slot].decal;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsDynamic(int slot) => _records[slot].dynamic;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsRetired(int slot) => _records[slot].retired;
    internal LootItem Loot(int slot) => _records[slot].owners.Loot;
    internal WorldInteractiveObject Interactive(int slot) => _records[slot].owners.Interactive;
    internal WindowBreaker Window(int slot) => _records[slot].owners.Window;
    internal Rigidbody Body(int slot) => _records[slot].owners.Body;
    internal Animator Animator(int slot) => _records[slot].owners.Animator;
    internal Animation Animation(int slot) => _records[slot].owners.Animation;
    internal bool AttachedToPlayer(int slot) => _records[slot].attachedToPlayer;
    internal Transform Parent(int slot) => _records[slot].parent;
    internal Transform Anchor(int slot) => _records[slot].anchor;
    internal Transform AnchorParent(int slot) => _records[slot].anchorParent;
    internal Bounds RawBounds(int slot) => _records[slot].rawBounds;
    internal Bounds LocalBounds(int slot) => _records[slot].localBounds;
    internal bool StaticBatched(int slot) => _records[slot].staticBatched;
    internal Matrix4x4 Matrix(int slot) => _records[slot].matrix;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int Version(int slot) => _records[slot].version;
    internal int Incarnation(int slot) => _records[slot].incarnation;
    internal int RendererId(int slot) => _records[slot].rendererId;
    internal bool PreparedMetadata(int slot) => _records[slot].preparedMetadata;
    internal bool IsStartupCandidate(int slot) => _records[slot].startupCandidate;
    internal bool HasUnsupportedDriver(int slot) => _records[slot].owners.UnsupportedDriver;
    internal bool LacksMappedOwners(int slot) => _records[slot].owners.LacksMappedOwners;
    internal bool NeedsOwnerRevalidation(int slot)
    {
        var r = _records[slot];
        return CoverageClassifier.OwnersStale(r.transform, r.parent, r.anchor, r.anchorParent, r.owners);
    }
    internal View At(int slot) => new View(_records[slot]);

    internal CoverageClassifier.Facts CoverageFacts(int slot)
    {
        var r = _records[slot];
        return new CoverageClassifier.Facts(r.renderer, r.gameObject, r.retired, r.proxy, r.sky, r.dynamic, r.attachedToPlayer, r.kind, r.owners);
    }

    internal bool TryGetSlot(MeshRenderer renderer, out int slot) => _rendererIndex.TryGetValue(renderer, out slot);
    internal bool IsScanned(MeshRenderer renderer) => _scanSeen.Contains(renderer);
    internal int DynamicSlot(int position) => _dynamicSlots[position];
    internal int EligibleCount(int kind) => _eligible[kind];

    // ---- Per-slot writes --------------------------------------------------------------------------------------------------------

    internal void SetPcMembership(int slot, bool pc, bool proxy)
    {
        var r = _records[slot];
        r.pc = pc;
        r.proxy = proxy;
    }

    internal void SetAttachedToPlayer(int slot, bool attached) => _records[slot].attachedToPlayer = attached;
    internal void SetParent(int slot, Transform parent) => _records[slot].parent = parent;
    internal void SetMesh(int slot, Mesh mesh) => _records[slot].mesh = mesh;
    internal void SetMatrix(int slot, in Matrix4x4 matrix) => _records[slot].matrix = matrix;
    internal void SetStartupCandidate(int slot, bool candidate) => _records[slot].startupCandidate = candidate;
    internal void BumpVersion(int slot) => _records[slot].version++;

    internal void SetBounds(int slot, in Bounds raw, in Bounds local, bool staticBatched)
    {
        var r = _records[slot];
        r.rawBounds = raw;
        r.localBounds = local;
        r.staticBatched = staticBatched;
    }

    internal void SetLocalBounds(int slot, in Bounds local, bool staticBatched)
    {
        var r = _records[slot];
        r.localBounds = local;
        r.staticBatched = staticBatched;
    }

    // Re-reads the renderer's matrix and world/local bounds.
    internal void RefreshBounds(int slot)
    {
        var r = _records[slot];
        var renderer = r.renderer;
        r.matrix = renderer.localToWorldMatrix;
        r.rawBounds = renderer.bounds;
        r.localBounds = renderer.localBounds;
        r.staticBatched = renderer.isPartOfStaticBatch;
    }

    // Audit pass dedupe: a slot is checked once per pass and version.
    internal bool IsChecked(int slot, int pass)
    {
        var r = _records[slot];
        return r.checkedPass == pass && r.checkedVersion == r.version;
    }

    internal void MarkChecked(int slot, int pass)
    {
        var r = _records[slot];
        r.checkedPass = pass;
        r.checkedVersion = r.version;
    }

    internal void ClearChecked(int slot) => _records[slot].checkedPass = -1;

    // ---- Eligible counters and layer masks ---------------------------------------------------------------------------------------

    internal void AddEligible(int kind) => _eligible[kind]++;
    internal void RemoveEligible(int kind) => _eligible[kind]--;
    internal void NoteEligibleLayer(int layer) => _eligibleLayerMask |= 1 << layer;
    internal void ReserveLayers(int mask) => _reservedLayerMask |= mask;

    // ---- Registration -----------------------------------------------------------------------------------------------------------

    internal bool TryScan(MeshRenderer renderer) => _scanSeen.Add(renderer);

    // Stamps the incoming candidate. False when a dynamic candidate may not register (outside a D-mode registry); the scan mark and incarnation stay consumed.
    internal bool Admit(Candidate candidate, bool pc, bool proxy, bool dynamicAllowed)
    {
        candidate.Stamp(pc, proxy, ++_registrationSerial, _open);
        return !candidate.Dynamic || dynamicAllowed;
    }

    // Before the registry opens, additions append to staging in arrival order.
    internal void Stage(Candidate candidate) => _records.Add(new Record(candidate));

    // Picks the slot for an addition after the registry opened: the last freed dynamic slot, else the next unused one. -1 at capacity (counted as a drop,
    // the scan mark is released so a later rediscovery retries). A reused slot keeps its old record until Place.
    internal int Reserve(MeshRenderer renderer)
    {
        if (_freeDynamicSlots.Count > 0)
        {
            int last = _freeDynamicSlots.Count - 1;
            int slot = _freeDynamicSlots[last];
            _freeDynamicSlots.RemoveAt(last);
            return slot;
        }
        if (_records.Count >= _capacity)
        {
            _scanSeen.Remove(renderer);
            DynamicCapacityDrops++;
            return -1;
        }
        return _records.Count;
    }

    internal void Place(int slot, Candidate candidate)
    {
        var record = new Record(candidate);
        if (slot < _records.Count)
        {
            record.version = _records[slot].version + 1;
            _records[slot] = record;
        }
        else
            _records.Add(record);
    }

    // Indexes a placed slot by renderer and binds its owner membership.
    internal void Index(int slot)
    {
        _rendererIndex.Add(_records[slot].renderer, slot);
        BindOwners(slot);
    }

    // Opening step for one staged slot: indexes it and, if dynamic, tracks it and binds owners. True when the slot is dynamic.
    internal bool IndexStaged(int slot)
    {
        var r = _records[slot];
        _rendererIndex.Add(r.renderer, slot);
        if (!r.dynamic)
            return false;
        r.dynamicIndex = _dynamicSlots.Count;
        _dynamicSlots.Add(slot);
        BindOwners(slot);
        return true;
    }

    // Tracks a dynamic slot in the dynamic list (a no-op for static slots).
    internal void TrackDynamic(int slot)
    {
        var r = _records[slot];
        if (!r.dynamic)
            return;
        r.dynamicIndex = _dynamicSlots.Count;
        _dynamicSlots.Add(slot);
    }

    // Staging partition step: exchanges two staged slots.
    internal void Swap(int a, int b)
    {
        (_records[a], _records[b]) = (_records[b], _records[a]);
    }

    internal void Open() => _open = true;

    internal void Seal(int capacity)
    {
        _capacity = capacity;
        _sealed = true;
    }

    // ---- Retire, promote, rebind --------------------------------------------------------------------------------------------------

    internal void MarkRetired(int slot) => _records[slot].retired = true;

    // Removes a retired slot from the renderer index, the scan set, owner membership and the dynamic list; a dynamic slot becomes reusable.
    internal void Unregister(int slot)
    {
        var r = _records[slot];
        if (!ReferenceEquals(r.renderer, null))
        {
            _rendererIndex.Remove(r.renderer);
            _scanSeen.Remove(r.renderer);
        }
        UnbindOwners(slot);
        if (r.dynamic)
        {
            int tail = _dynamicSlots[_dynamicSlots.Count - 1];
            _dynamicSlots[r.dynamicIndex] = tail;
            _records[tail].dynamicIndex = r.dynamicIndex;
            _dynamicSlots.RemoveAt(_dynamicSlots.Count - 1);
            _freeDynamicSlots.Add(slot);
        }
    }

    // Static slot becomes dynamic (late owner discovery).
    internal void Promote(int slot)
    {
        var r = _records[slot];
        r.dynamic = true;
        r.dynamicIndex = _dynamicSlots.Count;
        _dynamicSlots.Add(slot);
    }

    // Re-derives dynamic, the window kind override and the anchor from the already-read owners, reconciling the dynamic list.
    internal void Reclassify(int slot)
    {
        var r = _records[slot];
        bool wasDynamic = r.dynamic;
        r.dynamic = r.owners.Dynamic;
        if (r.owners.Window != null)
            r.kind = 2;
        CoverageClassifier.ResolveAnchor(r.owners, r.transform, out r.anchor, out r.anchorParent);
        if (r.dynamic && !wasDynamic)
        {
            r.dynamicIndex = _dynamicSlots.Count;
            _dynamicSlots.Add(slot);
        }
        else if (!r.dynamic && wasDynamic)
        {
            int tail = _dynamicSlots[_dynamicSlots.Count - 1];
            _dynamicSlots[r.dynamicIndex] = tail;
            _records[tail].dynamicIndex = r.dynamicIndex;
            _dynamicSlots.RemoveAt(_dynamicSlots.Count - 1);
        }
    }

    // Owner change: unbinds the old membership, re-reads owners and material kind, rebinds and re-anchors.
    internal void Rebind(int slot)
    {
        var r = _records[slot];
        UnbindOwners(slot);
        r.owners = CoverageClassifier.Owners.Read(r.renderer);
        r.kind = CoverageClassifier.MaterialKind(r.renderer.sharedMaterials, out r.decal);
        if (r.owners.Window != null)
            r.kind = 2;
        BindOwners(slot);
        CoverageClassifier.ResolveAnchor(r.owners, r.transform, out r.anchor, out r.anchorParent);
    }

    // ---- Owner membership and queues ----------------------------------------------------------------------------------------------

    private void BindOwners(int slot)
    {
        var owners = _records[slot].owners;
        if (owners.Loot != null)
            BindOwner(owners.Loot, slot);
        if (owners.Interactive != null)
            BindOwner(owners.Interactive, slot);
        if (owners.Window != null)
            BindOwner(owners.Window, slot);
        if (owners.Body != null)
            BindOwner(owners.Body, slot);
        if (owners.Animator != null)
            BindOwner(owners.Animator, slot);
        if (owners.Animation != null)
            BindOwner(owners.Animation, slot);
    }

    private void BindOwner(Component owner, int slot)
    {
        if (!_ownerSlots.TryGetValue(owner, out var slots))
            _ownerSlots.Add(owner, slots = new List<int>());
        slots.Add(slot);
    }

    private void UnbindOwners(int slot)
    {
        var owners = _records[slot].owners;
        if (owners.Loot != null)
            UnbindOwner(owners.Loot, slot);
        if (owners.Interactive != null)
            UnbindOwner(owners.Interactive, slot);
        if (owners.Window != null)
            UnbindOwner(owners.Window, slot);
        if (owners.Body != null)
            UnbindOwner(owners.Body, slot);
        if (owners.Animator != null)
            UnbindOwner(owners.Animator, slot);
        if (owners.Animation != null)
            UnbindOwner(owners.Animation, slot);
    }

    private void UnbindOwner(Component owner, int slot)
    {
        if (!_ownerSlots.TryGetValue(owner, out var slots))
            return;
        slots.Remove(slot);
        if (slots.Count == 0)
            _ownerSlots.Remove(owner);
    }

    // Last slot still bound to the owner (held equipment retires newest-first).
    internal bool TryLastOwnerSlot(Component owner, out int slot)
    {
        if (_ownerSlots.TryGetValue(owner, out var slots) && slots.Count > 0)
        {
            slot = slots[slots.Count - 1];
            return true;
        }
        slot = -1;
        return false;
    }

    // Snapshots the slots bound to an owner (and, with descendants, renderers under it that are registered under another owner) into the gather
    // buffer and returns the count; read them with GatheredSlot before the next gather. blocked: the owner may only report its bound slots.
    internal int GatherOwnerSlots(Component owner, bool blocked, bool descendants)
    {
        bool bound = _ownerSlots.TryGetValue(owner, out var membership);
        if (blocked && !bound)
            return 0;
        _gathered.Clear();
        if (bound)
            _gathered.AddRange(membership);
        if (blocked || bound && !descendants)
            return _gathered.Count;
        // A native Init can adopt renderers already tracked under a different
        // owner. Use Unity's list overload; warmed hook paths allocate no arrays.
        _ownerRenderers.Clear();
        OwnerLookupScans++;
        owner.GetComponentsInChildren<MeshRenderer>(true, _ownerRenderers);
        foreach (var renderer in _ownerRenderers)
        {
            if (_rendererIndex.TryGetValue(renderer, out int slot) && !_gathered.Contains(slot))
                _gathered.Add(slot);
        }
        _ownerRenderers.Clear();
        return _gathered.Count;
    }

    internal int GatheredSlot(int position) => _gathered[position];

    internal void MarkOwnerRetired(Component owner) => _retiredOwners.Add(owner);
    internal void ClearOwnerRetired(Component owner) => _retiredOwners.Remove(owner);
    internal bool IsOwnerRetired(Component owner) => _retiredOwners.Contains(owner);
    internal void SetActivationDeadline(Component owner, float deadline) => _activationDeadline[owner] = deadline;
    internal void ClearActivationDeadline(Component owner) => _activationDeadline.Remove(owner);
    internal bool TryGetActivationDeadline(Component owner, out float deadline) => _activationDeadline.TryGetValue(owner, out deadline);

    // False when the owner is already queued.
    internal bool EnqueueOwner(Component owner)
    {
        if (!_queuedOwners.Add(owner))
            return false;
        _ownerQueue.Enqueue(owner);
        return true;
    }

    internal Component DequeueOwner()
    {
        var owner = _ownerQueue.Dequeue();
        _queuedOwners.Remove(owner);
        return owner;
    }

    internal void RequeueOwner(Component owner)
    {
        _queuedOwners.Add(owner);
        _ownerQueue.Enqueue(owner);
    }
}
