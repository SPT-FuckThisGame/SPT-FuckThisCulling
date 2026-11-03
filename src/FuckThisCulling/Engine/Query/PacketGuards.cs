using System.Collections.Generic;

namespace FuckThisCulling.Engine;

/// <summary>
/// The packet-validity guards of the GPU query ring: for each ring slot the set of registry slots a geometry mutation invalidated while the packet was in
/// flight or retained, the optional per-slot version snapshot, and the packet generation. A recorded packet's lane is rewritten to reason-coded uncertainty
/// (reason 22) before the consumer decodes it when its slot was invalidated, so a mutation synchronously marks every captured packet and the consume never
/// sweeps the dynamic registry.
/// </summary>
/// <remarks>
/// <para>
/// Layer 1: it reads the registry and the query boxes and references no query-pipeline or engine-root type. The ring is unknown to it: the engine root calls
/// <see cref="Bind"/> with the ring size when it creates the ring, and addresses every call by the slot's ring position (the packet slot's <c>index</c>).
/// There is no unbind: the guards live exactly as long as the engine core that owns them, and a disposed engine's late readers (the retained
/// sample's shared set) keep a valid set, as the slot-owned sets were.
/// </para>
/// <para>
/// The generation lives here because the layer-2 readers (the hide scheduler's enqueue stamp) and the consumer context cannot reference the pipeline that
/// advances it. Main thread only.
/// </para>
/// </remarks>
internal sealed class PacketGuards
{
    #region Construction

    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    // Per ring slot; null until Bind. The sets are never replaced, so a RetainedSample may share one.
    private HashSet<int>[] _invalidatedEntries;
    // Per ring slot; an entry is allocated on the first traced snapshot only.
    private int[][] _entryVersions;
    private bool[] _versionSnapshotValid;
    private bool[] _coverageRecorded;
    // The packet generation: queued hides and packets are stamped with it, and a mismatch discards them.
    private int _generation = 1;

    /// <summary>Creates the guards with no per-slot state; <see cref="Bind"/> sizes it to the ring.</summary>
    /// <param name="registry">The slot registry whose versions and dynamic slots the version snapshot and the legacy validation read.</param>
    /// <param name="boxes">The query boxes whose capacity sizes a version snapshot.</param>
    internal PacketGuards(RendererRegistry registry, QueryBoxes boxes)
    {
        _registry = registry;
        _boxes = boxes;
    }

    /// <summary>
    /// Allocates the per-slot state for a ring of <paramref name="ringSize"/> slots. Called by the engine root when it creates the ring, before any slot is
    /// snapshotted; until then <see cref="Invalidate"/> does nothing.
    /// </summary>
    /// <param name="ringSize">The number of ring slots; every slot starts with no recorded snapshot.</param>
    internal void Bind(int ringSize)
    {
        _invalidatedEntries = new HashSet<int>[ringSize];
        _entryVersions = new int[ringSize][];
        _versionSnapshotValid = new bool[ringSize];
        _coverageRecorded = new bool[ringSize];
        for (int slot = 0; slot < ringSize; slot++)
            _invalidatedEntries[slot] = new HashSet<int>();
    }

    #endregion

    #region Generation

    /// <summary>The current packet generation. A queued hide, a behind-hide entry or a packet stamped with another value is stale.</summary>
    internal int Generation => _generation;

    /// <summary>Starts a new packet generation: every packet and queued hide stamped with the old one is stale. Call before discarding the ring's ready flags.</summary>
    internal void Advance() => _generation++;

    #endregion

    #region Per-slot state

    /// <summary>Whether the ring slot's packet carries a coverage snapshot, so its invalidated set (not a version sweep) decides validity.</summary>
    /// <param name="slot">The ring position.</param>
    internal bool IsRecorded(int slot) => _coverageRecorded[slot];

    /// <summary>
    /// The registry slots a geometry mutation invalidated since the ring slot's packet was recorded. The live set: the retained sample shares it, and
    /// <see cref="Snapshot"/> clears it when the ring slot is reused.
    /// </summary>
    /// <param name="slot">The ring position.</param>
    internal HashSet<int> Invalidated(int slot) => _invalidatedEntries[slot];

    /// <summary>
    /// Reads one entry of the ring slot's registry-version snapshot without exposing the snapshot array. False, with <paramref name="version"/> 0, when no traced
    /// snapshot allocated one or <paramref name="index"/> lies outside it.
    /// </summary>
    /// <param name="slot">The ring position.</param>
    /// <param name="index">The registry slot whose recorded version is read.</param>
    /// <param name="version">The version the snapshot recorded for <paramref name="index"/>.</param>
    internal bool TryGetVersion(int slot, int index, out int version)
    {
        var versions = _entryVersions[slot];
        if (versions == null || (uint)index >= (uint)versions.Length)
        {
            version = 0;
            return false;
        }
        version = versions[index];
        return true;
    }

    /// <summary>Whether the ring slot's last snapshot filled the version snapshot; false when it was taken without a trace.</summary>
    /// <param name="slot">The ring position.</param>
    internal bool VersionsValid(int slot) => _versionSnapshotValid[slot];

    #endregion

    #region Guards

    /// <summary>
    /// Marks a registry slot invalid in every recorded packet, in flight or retained, synchronously with the mutation. Does nothing before <see cref="Bind"/>.
    /// </summary>
    /// <param name="index">The registry slot whose geometry or identity changed.</param>
    internal void Invalidate(int index)
    {
        if (_invalidatedEntries == null)
            return;
        for (int slot = 0; slot < _invalidatedEntries.Length; slot++)
            if (_coverageRecorded[slot])
                _invalidatedEntries[slot].Add(index);
    }

    /// <summary>
    /// Records the coverage state a ring slot's query was submitted under: clears the invalidated set and marks the packet recorded. The version snapshot is
    /// diagnostic-only: normal gameplay neither walks the dynamic slots here nor allocates a version array.
    /// </summary>
    /// <param name="slot">The ring position.</param>
    /// <param name="trace">Whether a churn trace is armed, which is what asks for the version snapshot.</param>
    internal void Snapshot(int slot, bool trace)
    {
        _invalidatedEntries[slot].Clear();
        _coverageRecorded[slot] = true;
        _versionSnapshotValid[slot] = trace;
        if (!trace)
            return;
        var versions = _entryVersions[slot];
        if (versions == null)
            versions = _entryVersions[slot] = new int[_boxes.Capacity];
        for (int position = 0; position < _registry.DynamicCount; position++)
        {
            int index = _registry.DynamicSlot(position);
            versions[index] = _registry.Version(index);
        }
    }

    /// <summary>
    /// Rewrites the lanes of a packet whose registry slots were invalidated since it was recorded to reason-coded uncertainty. A recorded packet applies its
    /// invalidated set; a packet without a snapshot (isolated fixtures build versioned packets directly) is checked against the registry versions of the
    /// dynamic slots.
    /// </summary>
    /// <param name="slot">The ring position of the packet.</param>
    /// <param name="data">The packet's CPU data; its lanes are rewritten in place.</param>
    internal void Validate(int slot, uint[] data)
    {
        if (_coverageRecorded[slot])
        {
            // Mutations mark all captured packets synchronously, including
            // busy readbacks and retained data. No full dynamic sweep.
            foreach (int index in _invalidatedEntries[slot])
                GuardLane(data, index);
            return;
        }
        // Legacy isolated fixtures construct versioned packets directly.
        var versions = _entryVersions[slot];
        for (int position = 0; position < _registry.DynamicCount; position++)
        {
            int index = _registry.DynamicSlot(position);
            if (versions != null && versions[index] == _registry.Version(index))
                continue;
            GuardLane(data, index);
        }
    }

    /// <summary>Rewrites one lane to uncertainty with reason 22; a lane outside the packet is left alone.</summary>
    /// <param name="data">The packet's CPU data.</param>
    /// <param name="index">The registry slot.</param>
    internal void GuardLane(uint[] data, int index)
    {
        int word = 4 + index / 4;
        int shift = (index & 3) * 8;
        if (word >= data.Length)
            return;
        data[word] = (data[word] & ~(255u << shift)) | ((22u << 2 | 2u) << shift);
    }

    #endregion
}
