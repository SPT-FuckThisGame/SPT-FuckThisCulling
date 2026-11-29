using System.Collections.Generic;
using System.Runtime.CompilerServices;
using EFT.Interactive;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// Slot identity for every registered mesh renderer. The slot index is the only shared address: a dynamic slot is retired, pushed on the free list and
/// reused by a different renderer, so identity across time is (slot, <see cref="Version(int)"/>). Owns staging adds, <see cref="Seal"/>(capacity), the dynamic reserve
/// and free list, the renderer index, owner membership and its queues, retire/promote/rebind, version/incarnation and the per-kind eligible counters.
/// No member exposes owned storage: reads are per-slot accessors, writes are explicit mutators.
/// </summary>
/// <remarks>
/// <para>
/// Lifecycle: registration appends to staging (<see cref="Admit"/>, <see cref="Stage"/>, in arrival order) until <see cref="Open"/>; <see cref="IndexStaged"/> indexes each
/// staged slot first. Afterwards every addition is a dynamic slot placed through <see cref="Reserve"/>, <see cref="Place"/>, <see cref="Index"/> and <see cref="TrackDynamic"/>.
/// <see cref="Seal"/> fixes the capacity, so a late addition at capacity with an empty free list is dropped (counted by <see cref="DynamicCapacityDrops"/>) and the renderer stays visible.
/// </para>
/// <para>
/// Two counters distinguish occupants of a slot. <see cref="Incarnation(int)"/> is a registration serial: <see cref="Admit"/> stamps every admitted candidate with a new one,
/// it is never reused, and a mutation of the same renderer keeps it. <see cref="Version(int)"/> is the occupant's revision: it starts at 1, <see cref="BumpVersion"/> increments it
/// whenever metadata or geometry changes (invalidating proof and queued hides validated against it), and <see cref="Place"/> continues it from the previous occupant of a reused slot.
/// </para>
/// <para>Main thread only: the registry reads Unity components and is mutated from the engine's lifecycle code.</para>
/// </remarks>
internal sealed class RendererRegistry
{
    #region Slot records and staging input

    /// <summary>
    /// Staging input produced by preparation (and by late registration) before a slot exists. Registration copies it into a private <see cref="Record"/>.
    /// </summary>
    /// <remarks>
    /// The constructor captures the renderer's geometry and owners; <see cref="RefreshOwners"/> and <see cref="RefreshGeometry"/> re-read them,
    /// and <see cref="Stamp"/> (called by <see cref="RendererRegistry.Admit"/>) adds the membership flags and incarnation. Not read again after the registry copies it.
    /// </remarks>
    internal sealed class Candidate
    {
        /// <summary>The renderer.</summary>
        internal MeshRenderer Renderer { get; private set; }

        /// <summary>The renderer's <c>MeshFilter</c>.</summary>
        internal MeshFilter Filter { get; private set; }

        /// <summary>The renderer's transform.</summary>
        internal Transform Transform { get; private set; }

        /// <summary>The renderer's GameObject.</summary>
        internal GameObject GameObject { get; private set; }

        /// <summary>The renderer's Unity instance id.</summary>
        internal int RendererId { get; private set; }

        /// <summary>Whether a material uses a <c>Time of Day/</c> shader. Fixed at initialization.</summary>
        internal bool Sky { get; private set; }

        /// <summary>The material kind (0 mesh, 1 tree, 2 pane); forced to 2 under a <c>WindowBreaker</c>.</summary>
        internal byte Kind { get; private set; }

        /// <summary>Whether every shared material is a <c>Decal/</c> shader (see <see cref="CoverageClassifier.Classify"/>).</summary>
        internal bool Decal { get; private set; }

        /// <summary>Whether the renderer has an owner and so may move; also forced true by <see cref="Stamp"/> for a candidate added after the registry opened.</summary>
        internal bool Dynamic { get; private set; }

        /// <summary>Whether an unowned rigidbody, animator or legacy animation drives the renderer. Evaluated with the owners when the candidate is classified, not when it is admitted.</summary>
        internal bool UnsupportedDriver { get; private set; }

        /// <summary>The owner snapshot the classification used.</summary>
        internal CoverageClassifier.Owners Owners { get; private set; }

        /// <summary>The nearest owner's transform (loot first), else the renderer's own.</summary>
        internal Transform Anchor { get; private set; }

        /// <summary>The anchor's parent when it was resolved, kept to detect re-parenting.</summary>
        internal Transform AnchorParent { get; private set; }

        /// <summary>The renderer's parent when it was read, kept to detect re-parenting.</summary>
        internal Transform Parent { get; private set; }

        /// <summary>The filter's shared mesh when it was read.</summary>
        internal Mesh Mesh { get; private set; }

        /// <summary>The local-to-world matrix when it was read.</summary>
        internal Matrix4x4 Matrix { get; private set; }

        /// <summary>The renderer's world-space bounds when they were read.</summary>
        internal Bounds RawBounds { get; private set; }

        /// <summary>The renderer's local-space bounds when they were read.</summary>
        internal Bounds LocalBounds { get; private set; }

        /// <summary>Whether the renderer is part of a static batch (rules out an oriented box).</summary>
        internal bool StaticBatched { get; private set; }

        /// <summary>Whether the Perfect Culling gate owns the renderer as geometry. Set by <see cref="Stamp"/>.</summary>
        internal bool Pc { get; private set; }

        /// <summary>Whether the renderer is a Perfect Culling proxy. Set by <see cref="Stamp"/>.</summary>
        internal bool Proxy { get; private set; }

        /// <summary>The registration serial from <see cref="Stamp"/>; 0 until the candidate is admitted.</summary>
        internal int Incarnation { get; private set; }

        /// <summary>Captures the renderer's geometry, material classification and the given owners, then classifies the candidate.</summary>
        /// <param name="renderer">The renderer; must have a <paramref name="filter"/>.</param>
        /// <param name="filter">The renderer's <c>MeshFilter</c>, from which the shared mesh is read.</param>
        /// <param name="materials">The renderer's shared materials, from which sky, kind and decal are derived. Read during the call only (a recycled scratch list is fine).</param>
        /// <param name="owners">The owner snapshot, read by the caller (possibly from a shared traversal context).</param>
        internal Candidate(MeshRenderer renderer, MeshFilter filter, IReadOnlyList<Material> materials, in CoverageClassifier.Owners owners)
        {
            Initialize(renderer, filter, materials, in owners);
        }

        /// <summary>
        /// Captures a renderer into this candidate, overwriting every field a previous use left (membership flags and the registration serial included), so a
        /// candidate the walker recycles is indistinguishable from a new one. Only <see cref="PreparationWalker"/> re-initializes, and only candidates it knows
        /// nothing else references.
        /// </summary>
        /// <param name="renderer">The renderer; must have a <paramref name="filter"/>.</param>
        /// <param name="filter">The renderer's <c>MeshFilter</c>, from which the shared mesh is read.</param>
        /// <param name="materials">The renderer's shared materials, from which sky, kind and decal are derived. Read during the call only (a recycled scratch list is fine).</param>
        /// <param name="owners">The owner snapshot, read by the caller (possibly from a shared traversal context).</param>
        internal void Initialize(MeshRenderer renderer, MeshFilter filter, IReadOnlyList<Material> materials, in CoverageClassifier.Owners owners)
        {
            Kind = CoverageClassifier.Classify(materials, out bool decal, out bool sky);
            Sky = sky;
            Transform = renderer.transform;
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
            Pc = false;
            Proxy = false;
            Incarnation = 0;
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

        /// <summary>Whether the captured owners or anchor no longer match the hierarchy (see <see cref="CoverageClassifier.OwnersStale"/>).</summary>
        internal bool NeedsOwnerRevalidation() => CoverageClassifier.OwnersStale(Transform, Parent, Anchor, AnchorParent, Owners);

        /// <summary>Re-reads owners and material kind after a lifecycle mutation, then re-derives dynamic and the anchor.</summary>
        internal void RefreshOwners()
        {
            Owners = CoverageClassifier.Owners.Read(Renderer);
            Kind = CoverageClassifier.Classify(CoverageClassifier.ReadMaterials(Renderer), out bool decal, out _);
            Decal = decal;
            Classify();
        }

        /// <summary>Re-reads the matrix, world and local bounds, static-batch flag, parent and shared mesh.</summary>
        internal void RefreshGeometry()
        {
            Matrix = Renderer.localToWorldMatrix;
            RawBounds = Renderer.bounds;
            LocalBounds = Renderer.localBounds;
            StaticBatched = Renderer.isPartOfStaticBatch;
            Parent = Transform.parent;
            Mesh = Filter.sharedMesh;
        }

        /// <summary>Records the Perfect Culling membership and registration serial. A candidate added after the registry opened is always dynamic.</summary>
        /// <param name="pc">Whether the gate owns the renderer as geometry.</param>
        /// <param name="proxy">Whether the renderer is a Perfect Culling proxy.</param>
        /// <param name="incarnation">The new registration serial.</param>
        /// <param name="open">Whether the registry is open; every late or reused slot needs incarnation validation, so such candidates become dynamic.</param>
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

    /// <summary>
    /// Read-only identity handle on one slot's record. It keeps reading the same record after the slot is retired and reused, which is how
    /// diagnostics that outlive a slot observe the retired occupant. It carries values only; there is no way to write through it.
    /// </summary>
    /// <remarks>
    /// Values are live reads of the record, not a snapshot: they reflect later mutations of that occupant, but never a later occupant of the slot.
    /// </remarks>
    internal readonly struct View
    {
        private readonly Record _record;

        /// <summary>Wraps a record. The record type is private to the registry; only the registry constructs views.</summary>
        /// <param name="record">The registry's private record for a slot.</param>
        internal View(object record)
        {
            _record = (Record)record;
        }

        /// <summary>The occupant's renderer.</summary>
        internal MeshRenderer Renderer => _record.renderer;

        /// <summary>The occupant's GameObject.</summary>
        internal GameObject GameObject => _record.gameObject;

        /// <summary>The occupant's transform.</summary>
        internal Transform Transform => _record.transform;

        /// <summary>The occupant's mesh filter.</summary>
        internal MeshFilter Filter => _record.filter;

        /// <summary>Whether the occupant was retired.</summary>
        internal bool Retired => _record.retired;

        /// <summary>The occupant's registration serial; unique across the registry's lifetime, so it names this occupant after the slot is reused.</summary>
        internal int Incarnation => _record.incarnation;

        /// <summary>The occupant's renderer instance id.</summary>
        internal int RendererId => _record.rendererId;

        /// <summary>The occupant's rigidbody owner, or null.</summary>
        internal Rigidbody Body => _record.owners.Body;

        /// <summary>The occupant's animator owner, or null.</summary>
        internal Animator Animator => _record.owners.Animator;

        /// <summary>The occupant's legacy animation owner, or null.</summary>
        internal Animation Animation => _record.owners.Animation;
    }

    /// <summary>Private mutable per-slot record. The registry is its only writer; <see cref="View"/> reads it.</summary>
    private sealed class Record
    {
        /// <summary>The renderer; compare with the Unity comparison for liveness.</summary>
        internal MeshRenderer renderer;

        /// <summary>The renderer's transform.</summary>
        internal Transform transform;

        /// <summary>The renderer's GameObject.</summary>
        internal GameObject gameObject;

        /// <summary>The renderer's mesh filter.</summary>
        internal MeshFilter filter;

        /// <summary>The shared mesh as last read.</summary>
        internal Mesh mesh;

        /// <summary>The material kind: 0 mesh, 1 tree, 2 pane.</summary>
        internal byte kind;

        /// <summary>Whether the Perfect Culling gate owns the renderer as geometry.</summary>
        internal bool pc;

        /// <summary>Whether the renderer is a Perfect Culling proxy.</summary>
        internal bool proxy;

        /// <summary>Whether a material uses a <c>Time of Day/</c> shader.</summary>
        internal bool sky;

        /// <summary>Whether every shared material is a <c>Decal/</c> shader.</summary>
        internal bool decal;

        /// <summary>Whether the slot is in the dynamic list (owned or late-registered renderers).</summary>
        internal bool dynamic;

        /// <summary>Whether the slot was retired by <see cref="RendererRegistry.MarkRetired"/>.</summary>
        internal bool retired;

        /// <summary>The owner snapshot bound to this record.</summary>
        internal CoverageClassifier.Owners owners;

        /// <summary>Whether the renderer is under an <c>EFT.Player</c> subtree.</summary>
        internal bool attachedToPlayer;

        /// <summary>The renderer's parent as last read.</summary>
        internal Transform parent;

        /// <summary>The anchor transform (nearest owner, else the renderer).</summary>
        internal Transform anchor;

        /// <summary>The anchor's parent as last read.</summary>
        internal Transform anchorParent;

        /// <summary>The renderer's world bounds as last read.</summary>
        internal Bounds rawBounds;

        /// <summary>The renderer's local bounds as last read.</summary>
        internal Bounds localBounds;

        /// <summary>Whether the renderer is part of a static batch.</summary>
        internal bool staticBatched;

        /// <summary>The local-to-world matrix as last read.</summary>
        internal Matrix4x4 matrix;

        /// <summary>The occupant's revision, starting at 1. See <see cref="RendererRegistry.Version(int)"/>.</summary>
        internal int version = 1;

        /// <summary>The registration serial copied from the candidate.</summary>
        internal int incarnation;

        /// <summary>The renderer's Unity instance id.</summary>
        internal int rendererId;

        /// <summary>Whether the record was built from a candidate whose metadata was already captured. Set by the constructor and never cleared.</summary>
        internal bool preparedMetadata;

        /// <summary>The position of this slot in the dynamic list, the back-pointer that makes tail-swap removal O(1). Meaningful only while <c>dynamic</c> is set and the slot is listed.</summary>
        internal int dynamicIndex;

        /// <summary>The audit pass that last checked this record; -1 when none or cleared.</summary>
        internal int checkedPass = -1;

        /// <summary>The <see cref="version"/> at the last check; the check only counts while it still equals the current version.</summary>
        internal int checkedVersion;

        /// <summary>Whether the slot is a startup-hidden or retained-hidden candidate awaiting the startup claim.</summary>
        internal bool startupCandidate;

        /// <summary>
        /// Whether <see cref="RendererRegistry.At"/> handed out a <see cref="View"/> of this occupant. A viewed record is never recycled, because its view must keep
        /// reading this occupant after the slot is reused.
        /// </summary>
        internal bool viewed;

        /// <summary>The slot's memo of its renderer's PC restoration history, resolved and validated by the retained ledger.</summary>
        internal FuckThisCulling.PerfectCulling.PcRetainedDetails.SlotHandle retained;

        /// <summary>Copies the candidate's captured state into a fresh record (version 1).</summary>
        /// <param name="c">The admitted candidate.</param>
        internal Record(Candidate c)
        {
            Reset(c);
        }

        /// <summary>
        /// Overwrites every field with the candidate's captured state and the defaults of a fresh record (version 1, not retired, no check, no view). The one
        /// place that lists the record's fields, shared by the constructor and the in-place reuse of a retired slot's record.
        /// </summary>
        /// <param name="c">The admitted candidate.</param>
        internal void Reset(Candidate c)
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
            retired = false;
            owners = c.Owners;
            attachedToPlayer = false;
            parent = c.Parent;
            anchor = c.Anchor;
            anchorParent = c.AnchorParent;
            rawBounds = c.RawBounds;
            localBounds = c.LocalBounds;
            staticBatched = c.StaticBatched;
            matrix = c.Matrix;
            version = 1;
            incarnation = c.Incarnation;
            rendererId = c.RendererId;
            preparedMetadata = true;
            dynamicIndex = 0;
            checkedPass = -1;
            checkedVersion = 0;
            startupCandidate = false;
            retained = default;
            viewed = false;
        }
    }

    #endregion

    private readonly List<Record> _records = [];
    private readonly Dictionary<MeshRenderer, int> _rendererIndex = [];
    private readonly HashSet<MeshRenderer> _scanSeen = [];
    private readonly List<int> _dynamicSlots = [];
    private readonly List<int> _freeDynamicSlots = [];
    private readonly Dictionary<Component, List<int>> _ownerSlots = [];
    private readonly Queue<Component> _ownerQueue = new();
    private readonly HashSet<Component> _queuedOwners = [];
    private readonly HashSet<Component> _retiredOwners = [];
    private readonly Dictionary<Component, float> _activationDeadline = [];
    private readonly Dictionary<Component, OwnerHookState> _ownerHooks = [];
    private readonly List<Component> _settlingOwners = [];
    private readonly List<Component> _hookPrune = [];
    private float _nextHookPrune;
    // Callers finish consuming a gathered snapshot before another lookup: retiring mutates the owner membership lists.
    private readonly List<int> _gathered = [];
    private readonly List<MeshRenderer> _ownerRenderers = [];
    private readonly int[] _eligible = new int[3];
    private int _registrationSerial;
    private int _capacity;
    private int _reservedLayerMask;
    private int _eligibleLayerMask;
    private bool _open;
    private bool _sealed;

    #region Registry state

    /// <summary>The number of slots, staged or placed, including retired and free ones. Valid slot indices are 0 up to this value.</summary>
    internal int Count => _records.Count;

    /// <summary>The slot capacity fixed by <see cref="Seal"/>; 0 before it.</summary>
    internal int Capacity => _capacity;

    /// <summary>Whether the registry is open. Registration appends to staging until then; afterwards every addition is a dynamic slot.</summary>
    internal bool IsOpen => _open;

    /// <summary>Whether <see cref="Seal"/> has fixed the capacity.</summary>
    internal bool IsSealed => _sealed;

    /// <summary>Whether sealed with every slot in use and no freed dynamic slot to reuse, so the next addition is dropped.</summary>
    internal bool AtCapacity => _sealed && _records.Count >= _capacity && _freeDynamicSlots.Count == 0;

    /// <summary>The number of slots currently in the dynamic list.</summary>
    internal int DynamicCount => _dynamicSlots.Count;

    /// <summary>The number of retired dynamic slots waiting for reuse.</summary>
    internal int FreeDynamicCount => _freeDynamicSlots.Count;

    /// <summary>The cumulative number of additions dropped by <see cref="Reserve"/> at capacity. Those renderers stay visible.</summary>
    internal long DynamicCapacityDrops { get; private set; }

    /// <summary>The cumulative number of owner lookups that fell back to scanning the owner's child renderers (see <see cref="GatherOwnerSlots"/>).</summary>
    internal int OwnerLookupScans { get; private set; }

    /// <summary>The union of the culling masks reserved by ambient cameras (<see cref="ReserveLayers"/>); renderers on those layers are not eligible.</summary>
    internal int ReservedLayerMask => _reservedLayerMask;

    /// <summary>The bit mask (<c>1 &lt;&lt; layer</c>) of every layer that has held an eligible renderer (<see cref="NoteEligibleLayer"/>). Only grows.</summary>
    internal int EligibleLayerMask => _eligibleLayerMask;

    /// <summary>The number of owners waiting for inspection in the owner queue.</summary>
    internal int OwnerQueueCount => _ownerQueue.Count;

    /// <summary>The number of owners waiting out their quiet period in the settling list; they join <see cref="OwnerQueueCount"/> when released.</summary>
    internal int SettlingOwnerCount => _settlingOwners.Count;

    #endregion

    #region Slot enumeration

    /// <summary>
    /// Enumerates the slot positions in order. Like the list it replaces (the former entry list), the enumeration throws <see cref="System.InvalidOperationException"/>
    /// when a slot is staged, placed or swapped during it: the shadow topology passes rely on that to fail a preparation that is racing a registration.
    /// </summary>
    /// <returns>A struct cursor for <c>foreach</c>; it allocates nothing.</returns>
    internal SlotCursor Slots() => new(this);

    /// <summary>Struct enumerator over the slot positions; wraps the record list's own enumerator so its mutation check is the list's.</summary>
    internal struct SlotCursor
    {
        private List<Record>.Enumerator _records;
        private int _slot;

        /// <summary>Starts before the first slot.</summary>
        /// <param name="registry">The registry whose record list is enumerated.</param>
        internal SlotCursor(RendererRegistry registry)
        {
            _records = registry._records.GetEnumerator();
            _slot = -1;
        }

        /// <summary>The slot at the cursor.</summary>
        public readonly int Current => _slot;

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
        public readonly SlotCursor GetEnumerator() => this;
    }

    #endregion

    #region Per-slot reads

    /// <summary>The slot's renderer; may be a destroyed Unity object.</summary>
    internal MeshRenderer Renderer(int slot) => _records[slot].renderer;

    /// <summary>The slot's renderer transform.</summary>
    internal Transform Transform(int slot) => _records[slot].transform;

    /// <summary>The slot's GameObject as captured at registration.</summary>
    internal GameObject GameObject(int slot) => _records[slot].gameObject;

    /// <summary>The slot's mesh filter.</summary>
    internal MeshFilter Filter(int slot) => _records[slot].filter;

    /// <summary>The slot's shared mesh as last read; update it with <see cref="SetMesh"/>.</summary>
    internal Mesh Mesh(int slot) => _records[slot].mesh;

    /// <summary>The slot's material kind: 0 mesh, 1 tree, 2 pane. Indexes the per-kind eligible counters.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal byte Kind(int slot) => _records[slot].kind;

    /// <summary>Whether the Perfect Culling gate owns the slot's renderer as geometry.</summary>
    internal bool IsPc(int slot) => _records[slot].pc;

    /// <summary>Whether the slot's renderer is a Perfect Culling proxy.</summary>
    internal bool IsProxy(int slot) => _records[slot].proxy;

    /// <summary>Whether the slot's renderer uses a <c>Time of Day/</c> shader.</summary>
    internal bool IsSky(int slot) => _records[slot].sky;

    /// <summary>Whether every shared material of the slot is a <c>Decal/</c> shader.</summary>
    internal bool IsDecal(int slot) => _records[slot].decal;

    /// <summary>Whether the slot is in the dynamic list (it has an owner, was promoted, or registered after the registry opened).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsDynamic(int slot) => _records[slot].dynamic;

    /// <summary>Whether the slot was retired by <see cref="MarkRetired"/>. The flag stays until a new occupant replaces the record.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsRetired(int slot) => _records[slot].retired;

    /// <summary>The slot's loot owner, or null (Unity comparison).</summary>
    internal LootItem Loot(int slot) => _records[slot].owners.Loot;

    /// <summary>The slot's interactive owner, or null (Unity comparison).</summary>
    internal WorldInteractiveObject Interactive(int slot) => _records[slot].owners.Interactive;

    /// <summary>The slot's window owner, or null (Unity comparison).</summary>
    internal WindowBreaker Window(int slot) => _records[slot].owners.Window;

    /// <summary>The slot's rigidbody owner, or null (Unity comparison).</summary>
    internal Rigidbody Body(int slot) => _records[slot].owners.Body;

    /// <summary>The slot's animator owner, or null (Unity comparison).</summary>
    internal Animator Animator(int slot) => _records[slot].owners.Animator;

    /// <summary>The slot's legacy animation owner, or null (Unity comparison).</summary>
    internal Animation Animation(int slot) => _records[slot].owners.Animation;

    /// <summary>Whether the slot's renderer is under an <c>EFT.Player</c> subtree; written with <see cref="SetAttachedToPlayer"/>.</summary>
    internal bool AttachedToPlayer(int slot) => _records[slot].attachedToPlayer;

    /// <summary>The renderer's parent as last recorded; compared with the live parent to detect re-parenting.</summary>
    internal Transform Parent(int slot) => _records[slot].parent;

    /// <summary>The anchor transform: the nearest owner's (loot first), else the renderer's own.</summary>
    internal Transform Anchor(int slot) => _records[slot].anchor;

    /// <summary>The anchor's parent as last recorded.</summary>
    internal Transform AnchorParent(int slot) => _records[slot].anchorParent;

    /// <summary>The renderer's world-space bounds as last recorded.</summary>
    internal Bounds RawBounds(int slot) => _records[slot].rawBounds;

    /// <summary>The renderer's local-space bounds as last recorded.</summary>
    internal Bounds LocalBounds(int slot) => _records[slot].localBounds;

    /// <summary>Whether the renderer is part of a static batch, as last recorded.</summary>
    internal bool StaticBatched(int slot) => _records[slot].staticBatched;

    /// <summary>The renderer's local-to-world matrix as last recorded.</summary>
    internal Matrix4x4 Matrix(int slot) => _records[slot].matrix;

    /// <summary>
    /// The occupant's revision, starting at 1. Increases by <see cref="BumpVersion"/> on every change that invalidates proof and by <see cref="Place"/> when
    /// a new renderer takes over the slot, so a (slot, version) pair captured earlier no longer matches after either.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int Version(int slot) => _records[slot].version;

    /// <summary>
    /// The occupant's registration serial, unique across the registry's lifetime. Unlike <see cref="Version(int)"/>, a mutation of the same renderer keeps it;
    /// a different renderer in a reused slot never shares it.
    /// </summary>
    internal int Incarnation(int slot) => _records[slot].incarnation;

    /// <summary>The renderer's Unity instance id, still readable after the renderer is destroyed.</summary>
    internal int RendererId(int slot) => _records[slot].rendererId;

    /// <summary>Whether the record was built from a candidate whose metadata was already captured. Set when the record is created; never cleared.</summary>
    internal bool PreparedMetadata(int slot) => _records[slot].preparedMetadata;

    /// <summary>Whether the slot is a startup-hidden or retained-hidden candidate awaiting the startup claim; written with <see cref="SetStartupCandidate"/>.</summary>
    internal bool IsStartupCandidate(int slot) => _records[slot].startupCandidate;

    /// <summary>
    /// The slot's memo of its renderer's PC restoration history. The retained ledger (<c>PcRetainedDetails.HistoryAt</c>) is its only reader and writer;
    /// the slot reset clears it with the record.
    /// </summary>
    /// <param name="slot">The slot.</param>
    internal ref FuckThisCulling.PerfectCulling.PcRetainedDetails.SlotHandle RetainedHandle(int slot) => ref _records[slot].retained;

    /// <summary>Whether an unowned rigidbody, animator or legacy animation drives the slot (<see cref="CoverageClassifier.Owners.UnsupportedDriver"/>).</summary>
    internal bool HasUnsupportedDriver(int slot) => _records[slot].owners.UnsupportedDriver;

    /// <summary>Whether no loot, interactive or window owner was ever resolved for the slot (a reference comparison: a destroyed owner still counts as present).</summary>
    internal bool LacksMappedOwners(int slot) => _records[slot].owners.LacksMappedOwners;

    /// <summary>Whether the slot's recorded owners or anchor no longer match the hierarchy (see <see cref="CoverageClassifier.OwnersStale"/>).</summary>
    internal bool NeedsOwnerRevalidation(int slot)
    {
        var r = _records[slot];
        return CoverageClassifier.OwnersStale(r.transform, r.parent, r.anchor, r.anchorParent, r.owners);
    }

    /// <summary>A read-only handle on the slot's current record. It keeps reading that occupant after the slot is retired and reused.</summary>
    internal View At(int slot)
    {
        var record = _records[slot];
        record.viewed = true;
        return new View(record);
    }

    /// <summary>The slot's facts for the eligibility and coverage policy (<see cref="CoverageClassifier.Coverage"/>).</summary>
    internal CoverageClassifier.Facts CoverageFacts(int slot)
    {
        var r = _records[slot];
        return new CoverageClassifier.Facts(r.renderer, r.gameObject, r.retired, r.proxy, r.sky, r.dynamic, r.attachedToPlayer, r.kind, r.owners);
    }

    /// <summary>Looks up the slot a renderer is indexed under. Unregistered renderers are absent; a retired slot stays indexed until <see cref="Unregister"/>.</summary>
    /// <param name="renderer">The renderer.</param>
    /// <param name="slot">The slot, or 0 when absent.</param>
    /// <returns>True when the renderer is indexed.</returns>
    internal bool TryGetSlot(MeshRenderer renderer, out int slot) => _rendererIndex.TryGetValue(renderer, out slot);

    /// <summary>Whether the renderer was already seen by registration (<see cref="TryScan"/>), whether or not it got a slot.</summary>
    internal bool IsScanned(MeshRenderer renderer) => _scanSeen.Contains(renderer);

    /// <summary>The slot at a position of the dynamic list (insertion order with tail-swap removal).</summary>
    /// <param name="position">A position below <see cref="DynamicCount"/>.</param>
    internal int DynamicSlot(int position) => _dynamicSlots[position];

    /// <summary>The number of eligible slots of a kind, as maintained by <see cref="AddEligible"/> and <see cref="RemoveEligible"/>.</summary>
    /// <param name="kind">The material kind, 0 to 2.</param>
    internal int EligibleCount(int kind) => _eligible[kind];

    #endregion

    #region Per-slot writes

    /// <summary>Sets the Perfect Culling membership flags.</summary>
    internal void SetPcMembership(int slot, bool pc, bool proxy)
    {
        var r = _records[slot];
        r.pc = pc;
        r.proxy = proxy;
    }

    /// <summary>Records whether the renderer is under an <c>EFT.Player</c> subtree.</summary>
    internal void SetAttachedToPlayer(int slot, bool attached) => _records[slot].attachedToPlayer = attached;

    /// <summary>Records the renderer's current parent.</summary>
    internal void SetParent(int slot, Transform parent) => _records[slot].parent = parent;

    /// <summary>Records the renderer's current shared mesh.</summary>
    internal void SetMesh(int slot, Mesh mesh) => _records[slot].mesh = mesh;

    /// <summary>Records the renderer's current local-to-world matrix.</summary>
    internal void SetMatrix(int slot, in Matrix4x4 matrix) => _records[slot].matrix = matrix;

    /// <summary>Marks or clears the startup-claim candidate flag.</summary>
    internal void SetStartupCandidate(int slot, bool candidate) => _records[slot].startupCandidate = candidate;

    /// <summary>Starts a new revision of the occupant. Revokes every proof or queued hide that captured the previous version; the incarnation is unchanged.</summary>
    internal void BumpVersion(int slot) => _records[slot].version++;

    /// <summary>Records the world and local bounds and the static-batch flag.</summary>
    internal void SetBounds(int slot, in Bounds raw, in Bounds local, bool staticBatched)
    {
        var r = _records[slot];
        r.rawBounds = raw;
        r.localBounds = local;
        r.staticBatched = staticBatched;
    }

    /// <summary>Records the local bounds and the static-batch flag, leaving the world bounds as they are.</summary>
    internal void SetLocalBounds(int slot, in Bounds local, bool staticBatched)
    {
        var r = _records[slot];
        r.localBounds = local;
        r.staticBatched = staticBatched;
    }

    /// <summary>Re-reads the renderer's matrix and world/local bounds.</summary>
    internal void RefreshBounds(int slot)
    {
        var r = _records[slot];
        var renderer = r.renderer;
        r.matrix = renderer.localToWorldMatrix;
        r.rawBounds = renderer.bounds;
        r.localBounds = renderer.localBounds;
        r.staticBatched = renderer.isPartOfStaticBatch;
    }

    /// <summary>
    /// Audit pass dedupe: a slot is checked once per pass and version. True when <see cref="MarkChecked"/> ran for this pass at the slot's current version.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="pass">The audit pass number.</param>
    internal bool IsChecked(int slot, int pass)
    {
        var r = _records[slot];
        return r.checkedPass == pass && r.checkedVersion == r.version;
    }

    /// <summary>Records that the slot was checked in this pass at its current version.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="pass">The audit pass number.</param>
    internal void MarkChecked(int slot, int pass)
    {
        var r = _records[slot];
        r.checkedPass = pass;
        r.checkedVersion = r.version;
    }

    /// <summary>Forgets the slot's check so the next pass visits it again.</summary>
    internal void ClearChecked(int slot) => _records[slot].checkedPass = -1;

    #endregion

    #region Eligible counters and layer masks

    /// <summary>Counts one more eligible slot of a kind. The caller keeps it in step with the slot's query validity.</summary>
    /// <param name="kind">The material kind, 0 to 2.</param>
    internal void AddEligible(int kind) => _eligible[kind]++;

    /// <summary>Counts one fewer eligible slot of a kind.</summary>
    /// <param name="kind">The material kind, 0 to 2.</param>
    internal void RemoveEligible(int kind) => _eligible[kind]--;

    /// <summary>Records that a layer holds an eligible renderer, adding it to <see cref="EligibleLayerMask"/>.</summary>
    /// <param name="layer">The Unity layer index.</param>
    internal void NoteEligibleLayer(int layer) => _eligibleLayerMask |= 1 << layer;

    /// <summary>Reserves layers (an ambient camera's culling mask) so renderers on them are not eligible; adds to <see cref="ReservedLayerMask"/>.</summary>
    /// <param name="mask">The layer bit mask.</param>
    internal void ReserveLayers(int mask) => _reservedLayerMask |= mask;

    #endregion

    #region Registration

    /// <summary>Marks a renderer as seen by registration, so it is considered once.</summary>
    /// <param name="renderer">The renderer.</param>
    /// <returns>False when it was already marked. The mark is released again only by <see cref="Reserve"/> (capacity drop) or <see cref="Unregister"/>.</returns>
    internal bool TryScan(MeshRenderer renderer) => _scanSeen.Add(renderer);

    /// <summary>
    /// Stamps the incoming candidate with its membership flags and a new registration serial (<see cref="Incarnation(int)"/>).
    /// </summary>
    /// <param name="candidate">The candidate to stamp.</param>
    /// <param name="pc">Whether the gate owns the renderer as geometry.</param>
    /// <param name="proxy">Whether the renderer is a Perfect Culling proxy.</param>
    /// <param name="dynamicAllowed">Whether a dynamic candidate may register (only in a D-mode registry).</param>
    /// <returns>False when a dynamic candidate may not register; the scan mark and the incarnation stay consumed.</returns>
    internal bool Admit(Candidate candidate, bool pc, bool proxy, bool dynamicAllowed)
    {
        candidate.Stamp(pc, proxy, ++_registrationSerial, _open);
        return !candidate.Dynamic || dynamicAllowed;
    }

    /// <summary>Appends an admitted candidate as the next slot. Used before the registry opens: additions append to staging in arrival order.</summary>
    /// <param name="candidate">The admitted candidate.</param>
    internal void Stage(Candidate candidate) => _records.Add(new Record(candidate));

    /// <summary>
    /// Picks the slot for an addition after the registry opened: the last freed dynamic slot, else the next unused one. -1 at capacity (counted as a drop,
    /// the scan mark is released so a later rediscovery retries). A reused slot keeps its old record until <see cref="Place"/>.
    /// </summary>
    /// <param name="renderer">The renderer being added; its scan mark is released when the addition is dropped.</param>
    /// <returns>The slot, or -1 when the registry is at capacity.</returns>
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

    /// <summary>
    /// Stores an admitted candidate in a slot from <see cref="Reserve"/>. A reused slot's version continues from the previous occupant plus one, so earlier
    /// (slot, version) captures stop matching; <see cref="View"/> handles taken earlier keep reading the previous occupant's record.
    /// A slot equal to <see cref="Count"/> is appended with version 1.
    /// </summary>
    /// <remarks>
    /// A reused slot whose previous record nobody viewed is overwritten in place instead of allocating a new record: the retired occupant is unreachable
    /// (the slot is unregistered and no table holds a record, only (slot, version)). The record list is still written, so a running <see cref="Slots"/>
    /// enumeration fails exactly as it does for a replaced record.
    /// </remarks>
    /// <param name="slot">The reserved slot.</param>
    /// <param name="candidate">The admitted candidate.</param>
    internal void Place(int slot, Candidate candidate)
    {
        if (slot >= _records.Count)
        {
            _records.Add(new Record(candidate));
            return;
        }
        var previous = _records[slot];
        int version = previous.version + 1;
        if (previous.viewed)
        {
            var record = new Record(candidate) { version = version };
            _records[slot] = record;
            return;
        }
        previous.Reset(candidate);
        previous.version = version;
        _records[slot] = previous;
    }

    /// <summary>
    /// Indexes a placed slot by renderer and binds its owner membership. Throws when the renderer is already indexed.
    /// </summary>
    /// <param name="slot">The placed slot.</param>
    internal void Index(int slot)
    {
        _rendererIndex.Add(_records[slot].renderer, slot);
        BindOwners(slot);
    }

    /// <summary>
    /// Opening step for one staged slot: indexes it and, if dynamic, tracks it and binds owners. Static staged slots get no owner membership.
    /// </summary>
    /// <param name="slot">The staged slot.</param>
    /// <returns>True when the slot is dynamic.</returns>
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

    /// <summary>Tracks a dynamic slot in the dynamic list (a no-op for static slots). Does not bind owners.</summary>
    /// <param name="slot">The slot.</param>
    internal void TrackDynamic(int slot)
    {
        var r = _records[slot];
        if (!r.dynamic)
            return;
        r.dynamicIndex = _dynamicSlots.Count;
        _dynamicSlots.Add(slot);
    }

    /// <summary>
    /// Staging partition step: exchanges two staged slots. Only valid before <see cref="IndexStaged"/>, since neither the renderer index nor the
    /// dynamic list is updated; it also invalidates a running <see cref="Slots"/> enumeration.
    /// </summary>
    /// <param name="a">The first slot.</param>
    /// <param name="b">The second slot.</param>
    internal void Swap(int a, int b)
    {
        (_records[a], _records[b]) = (_records[b], _records[a]);
    }

    /// <summary>Opens the registry: later additions are dynamic slots placed one at a time instead of appended to staging.</summary>
    internal void Open() => _open = true;

    /// <summary>Fixes the slot capacity. <see cref="Reserve"/> drops additions beyond it once the free list is empty.</summary>
    /// <param name="capacity">The slot capacity, including the dynamic reserve.</param>
    internal void Seal(int capacity)
    {
        _capacity = capacity;
        _sealed = true;
    }

    #endregion

    #region Retire, promote, rebind

    /// <summary>Flags the slot retired, which makes its eligibility reason <see cref="AuditReason.Retired"/>. Call <see cref="Unregister"/> to release its membership.</summary>
    internal void MarkRetired(int slot) => _records[slot].retired = true;

    /// <summary>
    /// Removes a retired slot from the renderer index, the scan set, owner membership and the dynamic list; a dynamic slot becomes reusable.
    /// A static slot is not pushed on the free list, so it is never reused. The record itself stays readable until <see cref="Place"/> replaces it.
    /// </summary>
    /// <remarks>
    /// The renderer is checked with a reference comparison, so a destroyed renderer is still removed from the index and the scan set. Owner membership is
    /// released only for owners that still compare non-null; an owner destroyed since binding is skipped.
    /// </remarks>
    /// <param name="slot">The retired slot.</param>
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
            int tail = _dynamicSlots[^1];
            _dynamicSlots[r.dynamicIndex] = tail;
            _records[tail].dynamicIndex = r.dynamicIndex;
            _dynamicSlots.RemoveAt(_dynamicSlots.Count - 1);
            _freeDynamicSlots.Add(slot);
        }
    }

    /// <summary>
    /// Static slot becomes dynamic (late owner discovery). Appends it to the dynamic list without checking that it is static, so the caller must not promote a
    /// dynamic slot; owner membership is not changed.
    /// </summary>
    /// <param name="slot">The static slot.</param>
    internal void Promote(int slot)
    {
        var r = _records[slot];
        r.dynamic = true;
        r.dynamicIndex = _dynamicSlots.Count;
        _dynamicSlots.Add(slot);
    }

    /// <summary>
    /// Re-derives dynamic, the window kind override and the anchor from the already-read owners, reconciling the dynamic list. Does not re-read owners
    /// or change owner membership (see <see cref="Rebind"/>), and never touches the free list.
    /// </summary>
    /// <param name="slot">The slot.</param>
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
            int tail = _dynamicSlots[^1];
            _dynamicSlots[r.dynamicIndex] = tail;
            _records[tail].dynamicIndex = r.dynamicIndex;
            _dynamicSlots.RemoveAt(_dynamicSlots.Count - 1);
        }
    }

    /// <summary>
    /// Owner change: unbinds the old membership, re-reads owners and material kind, rebinds and re-anchors. Does not change the dynamic flag or list
    /// (see <see cref="Reclassify"/>) and does not bump the version; the caller revokes proof.
    /// </summary>
    /// <param name="slot">The slot.</param>
    internal void Rebind(int slot)
    {
        var r = _records[slot];
        UnbindOwners(slot);
        r.owners = CoverageClassifier.Owners.Read(r.renderer);
        r.kind = CoverageClassifier.Classify(CoverageClassifier.ReadMaterials(r.renderer), out r.decal, out _);
        if (r.owners.Window != null)
            r.kind = 2;
        BindOwners(slot);
        CoverageClassifier.ResolveAnchor(r.owners, r.transform, out r.anchor, out r.anchorParent);
    }

    #endregion

    #region Owner membership and queues

    /// <summary>
    /// How long an owner must go without a mutation hook before a coalesced inspection runs, in <c>Time.unscaledTime</c> seconds. A door's or container's
    /// <c>set_CurrentAngle</c> fires every frame of its animation and network sync packets arrive every few tens of milliseconds, so 0.25 s spans several
    /// gaps (15 frames at 60 fps, 7 at 30 fps) without a burst splitting in two, yet is short against the seconds a newly spawned or reparented owner's
    /// renderers may stay unregistered. Unregistered renderers are never hidden, so the delay costs savings, never correctness.
    /// </summary>
    internal const float OwnerQuietSeconds = 0.25f;

    /// <summary>
    /// The longest an owner that keeps receiving hooks goes without an inspection, in <c>Time.unscaledTime</c> seconds: a burst that never goes quiet is
    /// still inspected about once per second, so descendants it spawns are not left unregistered indefinitely.
    /// </summary>
    internal const float OwnerMaxDeferSeconds = 1f;

    /// <summary>Per-owner hook bookkeeping for coalescing: when the owner last received a hook, when it was last inspected and whether it waits in the settling list.</summary>
    private struct OwnerHookState
    {
        /// <summary>The <c>Time.unscaledTime</c> of the owner's latest hook.</summary>
        internal float lastHook;

        /// <summary>The <c>Time.unscaledTime</c> of the owner's latest inspection, or of its first hook before it has been inspected.</summary>
        internal float lastInspection;

        /// <summary>Whether the owner is in <c>_settlingOwners</c> instead of the inspection queue.</summary>
        internal bool settling;
    }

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
            _ownerSlots.Add(owner, slots = []);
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

    /// <summary>The last slot still bound to the owner (held equipment retires newest-first).</summary>
    /// <param name="owner">The owner component.</param>
    /// <param name="slot">The slot, or -1 when the owner has no bound slot.</param>
    /// <returns>True when a slot was found.</returns>
    internal bool TryLastOwnerSlot(Component owner, out int slot)
    {
        if (_ownerSlots.TryGetValue(owner, out var slots) && slots.Count > 0)
        {
            slot = slots[^1];
            return true;
        }
        slot = -1;
        return false;
    }

    /// <summary>
    /// Snapshots the slots bound to an owner (and, with descendants, renderers under it that are registered under another owner) into the gather
    /// buffer and returns the count; read them with <see cref="GatheredSlot"/> before the next gather.
    /// </summary>
    /// <remarks>
    /// Callers finish consuming a gathered snapshot before another lookup, because retiring mutates the owner membership lists and the buffer is reused.
    /// When the owner has bound slots and <paramref name="descendants"/> is false, or <paramref name="blocked"/> is set, only the bound slots are reported. Otherwise
    /// the owner's child renderers are scanned (counted by <see cref="OwnerLookupScans"/>) and every indexed one is added, so a native Init that adopts renderers already
    /// tracked under another owner is found. The scan uses Unity's list overload, so warmed hook paths allocate no arrays.
    /// </remarks>
    /// <param name="owner">The owner component.</param>
    /// <param name="blocked">The owner may only report its bound slots (no scan, and none at all when it has none).</param>
    /// <param name="descendants">Also scan child renderers even when the owner has bound slots.</param>
    /// <returns>The number of slots in the gather buffer.</returns>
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

    /// <summary>A slot from the last <see cref="GatherOwnerSlots"/> snapshot.</summary>
    /// <param name="position">A position below the count that gather returned.</param>
    internal int GatheredSlot(int position) => _gathered[position];

    /// <summary>Marks an owner retired, so it is not queued for inspection again.</summary>
    internal void MarkOwnerRetired(Component owner) => _retiredOwners.Add(owner);

    /// <summary>Clears an owner's retired mark.</summary>
    internal void ClearOwnerRetired(Component owner) => _retiredOwners.Remove(owner);

    /// <summary>Whether the owner was marked retired.</summary>
    internal bool IsOwnerRetired(Component owner) => _retiredOwners.Contains(owner);

    /// <summary>Sets the time before which an inactive owner's inspection is deferred.</summary>
    /// <param name="owner">The owner component.</param>
    /// <param name="deadline">The deadline in <c>Time.unscaledTime</c> seconds.</param>
    internal void SetActivationDeadline(Component owner, float deadline) => _activationDeadline[owner] = deadline;

    /// <summary>Removes the owner's activation deadline.</summary>
    internal void ClearActivationDeadline(Component owner) => _activationDeadline.Remove(owner);

    /// <summary>Reads the owner's activation deadline.</summary>
    /// <param name="owner">The owner component.</param>
    /// <param name="deadline">The deadline in <c>Time.unscaledTime</c> seconds, or 0 when none is set.</param>
    /// <returns>True when a deadline is set.</returns>
    internal bool TryGetActivationDeadline(Component owner, out float deadline) => _activationDeadline.TryGetValue(owner, out deadline);

    /// <summary>
    /// Records a mutation hook of the owner and queues it for inspection, coalescing a burst. The first hook after a quiet spell queues the owner at once. A hook
    /// that follows the owner's previous hook within <see cref="OwnerQuietSeconds"/> belongs to the same burst: the owner is not queued but waits in the settling
    /// list, where every further hook only renews its quiet period, until <see cref="PromoteSettledOwners"/> releases it. An <paramref name="immediate"/> hook (an
    /// initialization) never waits and pulls a settling owner into the queue.
    /// </summary>
    /// <param name="owner">The owner component.</param>
    /// <param name="now">The current <c>Time.unscaledTime</c>.</param>
    /// <param name="immediate">True for a hook that must not wait out a quiet period.</param>
    /// <returns>True when the owner was newly queued; false when it was already queued or is waiting out its quiet period.</returns>
    internal bool EnqueueOwner(Component owner, float now, bool immediate)
    {
        bool known = _ownerHooks.TryGetValue(owner, out var state);
        bool burst = known && now - state.lastHook < OwnerQuietSeconds;
        state.lastHook = now;
        if (!known)
            state.lastInspection = now;
        bool enqueue;
        if (_queuedOwners.Contains(owner))
        {
            enqueue = false;
        }
        else if (state.settling)
        {
            enqueue = immediate;
            if (immediate)
            {
                state.settling = false;
                _settlingOwners.Remove(owner);
            }
        }
        else if (burst && !immediate)
        {
            state.settling = true;
            _settlingOwners.Add(owner);
            enqueue = false;
        }
        else
        {
            enqueue = true;
        }

        _ownerHooks[owner] = state;
        if (!enqueue)
            return false;
        _queuedOwners.Add(owner);
        _ownerQueue.Enqueue(owner);
        return true;
    }

    /// <summary>Records that the owner was inspected now, which anchors its <see cref="OwnerMaxDeferSeconds"/> cap.</summary>
    /// <param name="owner">The owner component.</param>
    /// <param name="now">The current <c>Time.unscaledTime</c>.</param>
    internal void NoteOwnerInspected(Component owner, float now)
    {
        if (!_ownerHooks.TryGetValue(owner, out var state))
            return;
        state.lastInspection = now;
        _ownerHooks[owner] = state;
    }

    /// <summary>
    /// Moves every settling owner whose quiet period has elapsed (or whose last inspection is older than <see cref="OwnerMaxDeferSeconds"/>, or that was
    /// destroyed) into the inspection queue, in the order they began settling, and drops the hook state of owners that are neither queued nor settling and
    /// have been hook-free for the quiet period. Releasing only queues: the inspection budget still decides how many run per frame.
    /// </summary>
    /// <param name="now">The current <c>Time.unscaledTime</c>.</param>
    /// <returns>The number of owners released into the queue.</returns>
    internal int PromoteSettledOwners(float now)
    {
        int released = 0;
        int kept = 0;
        for (int i = 0; i < _settlingOwners.Count; i++)
        {
            var owner = _settlingOwners[i];
            // Missing hook state cannot happen today (pruning skips settling owners); release rather than lose the owner if it ever does.
            if (!_ownerHooks.TryGetValue(owner, out var state))
            {
                if (_queuedOwners.Add(owner))
                    _ownerQueue.Enqueue(owner);
                released++;
                continue;
            }
            bool due = owner == null || now - state.lastHook >= OwnerQuietSeconds || now - state.lastInspection >= OwnerMaxDeferSeconds;
            if (!due)
            {
                _settlingOwners[kept++] = owner;
                continue;
            }
            state.settling = false;
            _ownerHooks[owner] = state;
            if (_queuedOwners.Add(owner))
                _ownerQueue.Enqueue(owner);
            released++;
        }

        if (kept < _settlingOwners.Count)
            _settlingOwners.RemoveRange(kept, _settlingOwners.Count - kept);
        if (now >= _nextHookPrune)
        {
            _nextHookPrune = now + 1f;
            PruneOwnerHooks(now);
        }

        return released;
    }

    private void PruneOwnerHooks(float now)
    {
        _hookPrune.Clear();
        foreach (var entry in _ownerHooks)
        {
            if (!entry.Value.settling && now - entry.Value.lastHook >= OwnerQuietSeconds && !_queuedOwners.Contains(entry.Key))
                _hookPrune.Add(entry.Key);
        }

        foreach (var owner in _hookPrune)
            _ownerHooks.Remove(owner);
        _hookPrune.Clear();
    }

    /// <summary>Takes the oldest queued owner and clears its queued mark. Throws <see cref="System.InvalidOperationException"/> when the queue is empty; check <see cref="OwnerQueueCount"/> first.</summary>
    /// <returns>The owner, which may have been destroyed since it was queued.</returns>
    internal Component DequeueOwner()
    {
        var owner = _ownerQueue.Dequeue();
        _queuedOwners.Remove(owner);
        return owner;
    }

    /// <summary>Puts an owner just taken by <see cref="DequeueOwner"/> back at the end of the queue (a deferred inspection). Does not check for an existing entry.</summary>
    internal void RequeueOwner(Component owner)
    {
        _queuedOwners.Add(owner);
        _ownerQueue.Enqueue(owner);
    }

    #endregion
}
