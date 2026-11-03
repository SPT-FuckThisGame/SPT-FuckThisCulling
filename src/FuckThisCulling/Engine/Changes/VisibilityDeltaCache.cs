using System;
using FuckThisCulling.Diagnostics;

namespace FuckThisCulling.Engine;

/// <summary>
/// Packed canonical state and consumer-action deltas. No packet storage is mutated: a scan only reads the packet and rewrites the cache's own copy of it.
/// </summary>
/// <remarks>
/// <para>
/// A lane is a registry slot. Four lanes share one <see cref="uint"/> word with one result byte per lane: the raw state in bits 0-1 (0 visible, 1 occluded,
/// 2 uncertain, 3 outside the frustum) and the reason in bits 2-7. <see cref="Update"/> is the full linear scan (the first packet, a token gap and the dense-mask
/// fallback); <see cref="UpdateGpuMask"/> visits only the words that the GPU change mask, forced revisits and repair words name. Both leave their result in
/// <see cref="ChangedIndices"/>, <see cref="PreviousStates"/>, <see cref="CurrentStates"/> and <see cref="FrustumCounts"/>.
/// </para>
/// <para>
/// The per-lane flags (eligibility and kind, ownership, follow, behind) are set by the engine's lifecycle, suppression, PC-follow and behind-hide components;
/// the packet decoder drives the scans. Not thread-safe; main thread only. Unity-free, so the unit-test project links this file and its partial files.
/// </para>
/// </remarks>
internal sealed partial class VisibilityDeltaCache
{
    private const uint StateMask = 0x03030303u;
    private const uint LaneMask = 0x01010101u;
    private readonly int _count;
    private readonly uint[] _previousWords;
    private readonly uint[] _forcedWordBits;
    private readonly uint[] _dirtyWordBits;
    private uint[] _gpuRepairs;
    private uint[] _previousGpuRepairs;

    /// <summary>The per-word lane flags. One record covers one word of four lanes; a lane's flag is bit 0 of its byte, and multi-bit fields use the bits above it.</summary>
    /// <remarks>
    /// Eleven uints, 44-byte stride. Category k occupies bit k in each byte.
    /// Follow marks PC-follow lanes; FollowAction is the last emitted "uncertain/outside while unowned" bit.
    /// Behind marks lanes whose behind/margin reason transitions are reported (see <see cref="SetBehind"/>); BehindHidden marks owned lanes held by a behind hide.
    /// </remarks>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct WordMetadata
    {
        /// <summary>The lane is tracked by the consumer (set through <see cref="Configure"/>; never set for a kind of 3 or more).</summary>
        internal uint Eligible;

        /// <summary>The engine owns the lane's hide (<see cref="SetOwned"/>); raw state 3 maps to a hold action only while this is set.</summary>
        internal uint Owned;

        /// <summary>The action bit last emitted for the lane: raw state 1, or raw state 3 while owned. A change of this bit reports the lane.</summary>
        internal uint Action;

        /// <summary>The lane is revisited by the next scan regardless of its state; the bits are consumed by that scan.</summary>
        internal uint Forced;

        /// <summary>The tiny-hole history, two bits per lane: claim seen, then contradicted by visibility. Bit 31 is <see cref="TinyTouched"/>.</summary>
        internal uint Tiny;

        /// <summary>The lane's frustum-count kind: kind k of an eligible lane sets bit k in the lane's byte.</summary>
        internal uint Kinds;

        /// <summary>The kind bits of the lanes currently included in <see cref="FrustumCounts"/>.</summary>
        internal uint Counted;

        /// <summary>The lane is a PC-follow lane: its unowned uncertain/outside state is a consumer action (<see cref="SetFollow"/>).</summary>
        internal uint Follow;

        /// <summary>The "uncertain/outside while unowned" action bit last emitted for a follow lane.</summary>
        internal uint FollowAction;

        /// <summary>The lane reports behind/margin reason transitions (<see cref="SetBehind"/>).</summary>
        internal uint Behind;

        /// <summary>The owned lane is held by a behind hide (<see cref="SetBehindHidden"/>).</summary>
        internal uint BehindHidden;
    }
    private readonly WordMetadata[] _wordMetadata;
    private readonly uint _lastWordMask;
    private int _forcedWordCount;
    private bool _initialized;
    private bool _actionFiltering;

    #region Scan results

    /// <summary>
    /// The lane indices the last scan reported, in ascending order. Only the first <see cref="ChangedCount"/> entries are valid. Sized to the lane count and
    /// rewritten by every scan.
    /// </summary>
    internal readonly int[] ChangedIndices;

    /// <summary>
    /// The raw state (0..3) each reported lane had before the change, indexed by position in <see cref="ChangedIndices"/>, not by lane. 255 when the lane had no
    /// previous state (first observation or a forced revisit).
    /// </summary>
    internal readonly byte[] PreviousStates;

    /// <summary>The raw state (0..3) of each reported lane after the change, indexed by position in <see cref="ChangedIndices"/>.</summary>
    internal readonly byte[] CurrentStates;

    /// <summary>
    /// The per-kind (0..2, see <see cref="Configure"/>) counts of eligible lanes that are not outside the frustum (state 3) after the last scan. The engine
    /// mirrors them into its candidate table after each scan and lane change.
    /// </summary>
    internal readonly int[] FrustumCounts = new int[3];

    /// <summary>The number of lanes the last scan reported in <see cref="ChangedIndices"/>.</summary>
    internal int ChangedCount { get; private set; }

    /// <summary>
    /// The lanes whose raw state changed in the last scan, before the action filter (forced revisits included). Counts only eligible lanes once
    /// <see cref="EnableActionFiltering"/> has been called.
    /// </summary>
    internal int RawChangedCount { get; private set; }

    /// <summary>The words the last scan handed to the word processor: changed words, forced words and tiny-hole observations.</summary>
    internal int ExaminedWords { get; private set; }

    /// <summary>The words the last scan looked at: every word for a linear scan, the dirty words for a GPU-mask scan.</summary>
    internal int ScannedWords { get; private set; }

    /// <summary>
    /// How the last scan ran: 0 linear scan of an initialized cache with nothing forced, 1 linear scan of an uninitialized cache or with forced words, 2 GPU-mask
    /// scan, 3 dense-mask fallback to the linear scan.
    /// </summary>
    internal int LastScanMode { get; private set; }

    /// <summary>The words with a pending forced revisit when the last scan started.</summary>
    internal int LastForcedWords { get; private set; }

    /// <summary>The number of packed words (four lanes each) the cache covers: the minimum packet length after the offset.</summary>
    internal int PackedWordCapacity => _previousWords.Length;

    #endregion

    #region Lane configuration

    /// <summary>
    /// Creates an uninitialized cache: no lane is eligible, owned, follow or behind-flagged, and the first scan is a full first observation.
    /// </summary>
    /// <param name="count">The lane count (the registry slot capacity).</param>
    internal VisibilityDeltaCache(int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        _count = count;
        int words = count / 4 + (count % 4 == 0 ? 0 : 1);
        _previousWords = new uint[words];
        _wordMetadata = new WordMetadata[words];
        _forcedWordBits = new uint[(words + 31) / 32];
        _gpuRepairs = new uint[_forcedWordBits.Length];
        _previousGpuRepairs = new uint[_forcedWordBits.Length];
        _dirtyWordBits = new uint[_forcedWordBits.Length];
        int tail = count & 3;
        _lastWordMask = tail == 0 ? StateMask : StateMask & ((1u << (tail * 8)) - 1u);
        ChangedIndices = new int[count];
        PreviousStates = new byte[count];
        CurrentStates = new byte[count];
    }

    /// <summary>
    /// Switches reporting from every raw change to consumer actions. From then on a lane reaches <see cref="ChangedIndices"/> only when it is eligible and its
    /// action bit, follow action bit, behind transition or a forced revisit changes. One-way; the engine calls it when it makes classification ready.
    /// </summary>
    internal void EnableActionFiltering()
    {
        _actionFiltering = true;
    }

    /// <summary>
    /// Sets a lane's frustum-count kind and whether the consumer tracks it. A change drops the lane's tiny-hole history and frustum count and forces a revisit,
    /// so the next scan re-reports the lane with no previous state. An out-of-range index is ignored.
    /// </summary>
    /// <param name="index">The lane.</param>
    /// <param name="kind">The frustum-count category 0..2; a larger value makes the lane ineligible.</param>
    /// <param name="eligible">Whether the consumer tracks the lane.</param>
    internal void Configure(int index, byte kind, bool eligible)
    {
        if (index < 0 || index >= _count)
            return;
        if (kind >= 3)
            eligible = false;
        int word = index / 4;
        uint bit = 1u << ((index & 3) * 8);
        ref var metadata = ref _wordMetadata[word];
        uint kinds = eligible ? bit << kind : 0u;
        bool same = ((metadata.Eligible & bit) != 0) == eligible && (metadata.Kinds & (bit * 7u)) == kinds;
        if (same)
            return;
        ClearTinyHoleLane(word, bit);
        RemoveCount(word, bit);
        metadata.Eligible &= ~bit;
        metadata.Kinds = (metadata.Kinds & ~(bit * 7u)) | kinds;
        if (eligible)
            metadata.Eligible |= bit;
        Force(word, bit * 3u);
    }

    /// <summary>
    /// Marks lanes whose unowned uncertain/outside state is a consumer action (PC detail hand-back).
    /// The flag only adds follow transitions to <see cref="ChangedIndices"/>; ordinary action mapping is unchanged. Forces a revisit once the cache is initialized.
    /// </summary>
    /// <param name="index">The lane.</param>
    /// <param name="follow">Whether the lane is a follow lane.</param>
    internal void SetFollow(int index, bool follow)
    {
        if (index < 0 || index >= _count)
            return;
        int word = index / 4, shift = (index & 3) * 8;
        uint bit = 1u << shift;
        ref var metadata = ref _wordMetadata[word];
        if (((metadata.Follow & bit) != 0) == follow)
            return;
        if (follow)
            metadata.Follow |= bit;
        else
            metadata.Follow &= ~bit;
        if (_initialized)
            Force(word, bit * 3u);
    }

    /// <summary>
    /// Behind lanes: static hide candidates plus any lane that may currently be behind-hidden. The flag only adds
    /// behind/margin/hold reason transitions to <see cref="ChangedIndices"/>; ordinary action mapping is unchanged. Forces a revisit once the cache is initialized.
    /// </summary>
    /// <param name="index">The lane.</param>
    /// <param name="behind">Whether the lane is a behind lane.</param>
    internal void SetBehind(int index, bool behind)
    {
        if (index < 0 || index >= _count)
            return;
        int word = index / 4;
        uint bit = 1u << ((index & 3) * 8);
        ref var metadata = ref _wordMetadata[word];
        if (((metadata.Behind & bit) != 0) == behind)
            return;
        if (behind)
            metadata.Behind |= bit;
        else
            metadata.Behind &= ~bit;
        if (_initialized)
            Force(word, bit * 3u);
    }

    /// <summary>
    /// Owned lanes report behind/margin/hold transitions only while a behind hide holds them (it must reveal when the lane leaves behind).
    /// A lane hidden by occlusion proof does nothing with those transitions, so they stay silent. Ownership changes force a revisit
    /// (<see cref="SetOwned"/>), so a lane released while outside is re-observed with its current behind bits.
    /// </summary>
    /// <param name="index">The lane.</param>
    /// <param name="hidden">Whether a behind hide holds the owned lane.</param>
    internal void SetBehindHidden(int index, bool hidden)
    {
        if (index < 0 || index >= _count)
            return;
        uint bit = 1u << ((index & 3) * 8);
        ref var metadata = ref _wordMetadata[index / 4];
        if (hidden)
            metadata.BehindHidden |= bit;
        else
            metadata.BehindHidden &= ~bit;
    }

    #endregion

    #region Behind tracking and state folding

    /// <summary>
    /// Tracking folds two extra bits per lane into the cached word: bit2 behind-hold (reasons 48..56), bit3 behind-far (48..55).
    /// With tracking off the cached word and every scan are exactly the state-only form. Callers re-flag lanes through <see cref="SetBehind"/>
    /// after enabling, which forces one revisit of each so words the GPU change mask would not list are still resynchronized.
    /// </summary>
    /// <param name="enabled">Whether to fold the behind bits.</param>
    internal void SetBehindTracking(bool enabled)
    {
        _behindTracking = enabled;
    }

    /// <summary>Whether the lane's cached result is behind-hold: state 3 with reason 48..56. False when tracking is off, the lane is out of range or the cache is uninitialized.</summary>
    /// <param name="index">The lane.</param>
    internal bool IsBehindHold(int index)
    {
        if (!_behindTracking || index < 0 || index >= _count || !_initialized)
            return false;
        return ((_previousWords[index / 4] >> ((index & 3) * 8 + 2)) & 1u) != 0;
    }

    /// <summary>Whether the lane's cached result is behind-far: state 3 with reason 48..55. False when tracking is off, the lane is out of range or the cache is uninitialized.</summary>
    /// <param name="index">The lane.</param>
    internal bool IsBehindFar(int index)
    {
        if (!_behindTracking || index < 0 || index >= _count || !_initialized)
            return false;
        return ((_previousWords[index / 4] >> ((index & 3) * 8 + 3)) & 1u) != 0;
    }

    private bool _behindTracking;
    private static uint Wide(uint mask)
    {
        uint lane = mask & LaneMask;
        return mask | (lane << 2) | (lane << 3);
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private uint Fold(uint raw)
    {
        uint value = raw & StateMask;
        if (!_behindTracking)
            return value;
        // State 3 with reason 110xxx (48..55, far) or 111000 (56, within the radius).
        uint outside = raw & (raw >> 1) & LaneMask;
        uint top = (raw >> 7) & (raw >> 6) & outside;
        uint far = top & ~(raw >> 5) & LaneMask;
        uint near = top & (raw >> 5) & ~((raw >> 4) | (raw >> 3) | (raw >> 2)) & LaneMask;
        return value | (far << 3) | ((far | near) << 2);
    }

    #endregion

    #region Ownership and state reads

    /// <summary>
    /// Records whether the engine owns the lane's hide. Ownership changes the action mapping only for outside state, so a lane currently in raw state 3 (or a
    /// follow lane in raw 2 or 3) is forced to be revisited. Kept in sync by hide, restore and startup seeding.
    /// </summary>
    /// <param name="index">The lane.</param>
    /// <param name="owned">Whether the engine owns the lane.</param>
    internal void SetOwned(int index, bool owned)
    {
        if (index < 0 || index >= _count)
            return;
        int word = index / 4, shift = (index & 3) * 8;
        uint bit = 1u << shift;
        ref var metadata = ref _wordMetadata[word];
        if (((metadata.Owned & bit) != 0) == owned)
            return;
        if (owned)
            metadata.Owned |= bit;
        else
            metadata.Owned &= ~bit;
        // Ownership changes the mapping only for outside-frustum state.
        if (_initialized && (((_previousWords[word] >> shift) & 3u) == 3u || (metadata.Follow & bit) != 0 && ((_previousWords[word] >> shift) & 2u) != 0))
            Force(word, bit * 3u);
    }

    /// <summary>The raw state (0..3) the cache last stored for the lane; 255 for an out-of-range lane or an uninitialized cache.</summary>
    /// <param name="index">The lane.</param>
    internal byte GetRawState(int index)
    {
        if (index < 0 || index >= _count || !_initialized)
            return 255;
        return (byte)((_previousWords[index / 4] >> ((index & 3) * 8)) & 3u);
    }

    #endregion

    #region Scanning

    /// <summary>
    /// The full linear scan: compares every word with the cached state, always processes forced words, and appends the changed lanes to
    /// <see cref="ChangedIndices"/>. It is the resync of the first packet, a token gap and a dense GPU change mask, and the only scan an uninitialized cache can run.
    /// </summary>
    /// <param name="packed">The packet. Only read.</param>
    /// <param name="offset">The index of the first lane word; the default skips the packet's four header words.</param>
    /// <exception cref="ArgumentNullException"><paramref name="packed"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is negative or beyond the packet.</exception>
    /// <exception cref="ArgumentException">The packet is too short for <see cref="PackedWordCapacity"/> words after <paramref name="offset"/>.</exception>
    internal unsafe void Update(uint[] packed, int offset = 4)
    {
        // Validate all bounds before pinning, including empty buffers and arbitrary offsets.
        if (packed == null)
            throw new ArgumentNullException(nameof(packed));
        if (offset < 0 || offset > packed.Length)
            throw new ArgumentOutOfRangeException(nameof(offset));
        int words = _previousWords.Length;
        bool observeTiny = _tinyHoleFiltering;
        LastRepairWords = 0;
        LastForcedWords = _forcedWordCount;
        LastScanMode = _initialized && _forcedWordCount == 0 ? 0 : 1;
        if (words > packed.Length - offset)
            throw new ArgumentException("Packed visibility buffer is too short.", nameof(packed));
        ChangedCount = RawChangedCount = ExaminedWords = 0;
        ScannedWords = words;
        if (words == 0)
        {
            _initialized = true;
            return;
        }
        if (_initialized)
        {
            // Only bitmap-marked blocks need force array loads. Keep
            // ordinary blocks on the unrolled compare path even while stationary.
            bool special = _forcedWordCount != 0;
            fixed (uint* packetBase = packed)
            fixed (uint* previous = _previousWords)
            {
                uint* packet = packetBase + offset;
                int word = 0, full = words - 1;
                for (; word + 3 < full; word += 4)
                {
                    uint ra = packet[word], rb = packet[word + 1], rc = packet[word + 2], rd = packet[word + 3];
                    uint a = Fold(ra), b = Fold(rb), c = Fold(rc), d = Fold(rd);
                    if (special && ((_forcedWordBits[word / 32] >> (word & 31)) & 15u) != 0)
                    {
                        ScanWord(word, ra, StateMask, observeTiny);
                        ScanWord(word + 1, rb, StateMask, observeTiny);
                        ScanWord(word + 2, rc, StateMask, observeTiny);
                        ScanWord(word + 3, rd, StateMask, observeTiny);
                        continue;
                    }
                    // Bit7 shortlists reasons32-63, not just tiny-hole claims.
                    // Only exact reason33/state1 starts history; other high-bit
                    // reasons must still revisit active history to reset it.
                    if (observeTiny && ((ra | rb | rc | rd) & 0x80808080u) != 0)
                    {
                        if (a != previous[word] || NeedsTinyHoleObservation(word, ra))
                            ProcessWord(word, a, 0, ra);
                        if (b != previous[word + 1] || NeedsTinyHoleObservation(word + 1, rb))
                            ProcessWord(word + 1, b, 0, rb);
                        if (c != previous[word + 2] || NeedsTinyHoleObservation(word + 2, rc))
                            ProcessWord(word + 2, c, 0, rc);
                        if (d != previous[word + 3] || NeedsTinyHoleObservation(word + 3, rd))
                            ProcessWord(word + 3, d, 0, rd);
                    }
                    else
                    {
                        if (a != previous[word])
                            ProcessWord(word, a, 0, ra);
                        if (b != previous[word + 1])
                            ProcessWord(word + 1, b, 0, rb);
                        if (c != previous[word + 2])
                            ProcessWord(word + 2, c, 0, rc);
                        if (d != previous[word + 3])
                            ProcessWord(word + 3, d, 0, rd);
                    }
                }
                for (; word < full; word++)
                    ScanWord(word, packet[word], StateMask, observeTiny);
                ScanWord(full, packet[full], _lastWordMask, observeTiny);
            }
        }
        else
        {
            for (int word = 0; word < words; word++)
                ScanWord(word, packed[offset + word], word == words - 1 ? _lastWordMask : StateMask, observeTiny);
        }
        _initialized = true;
    }
    private bool NeedsTinyHoleObservation(int word, uint raw)
    {
        if ((raw & 0x80808080u) == 0)
            return false;
        ref var metadata = ref _wordMetadata[word];
        if ((metadata.Tiny & StateMask) != 0)
            return true;
        uint diff = raw ^ 0x85858585u;
        uint equal = ~(((diff & 0x7F7F7F7Fu) + 0x7F7F7F7Fu) | diff | 0x7F7F7F7Fu);
        return ((equal >> 7) & metadata.Eligible & metadata.Kinds & LaneMask) != 0;
    }

    private void ScanWord(int word, uint raw, uint mask, bool observeTiny)
    {
        uint current = Fold(raw) & Wide(mask);
        uint bit = 1u << (word & 31);
        int group = word / 32;
        ref var metadata = ref _wordMetadata[word];
        uint forced = 0;
        if ((_forcedWordBits[group] & bit) != 0)
        {
            forced = metadata.Forced;
            ConsumeForce(word);
        }
        if (!_initialized || current != _previousWords[word] || forced != 0 || (observeTiny && NeedsTinyHoleObservation(word, raw)))
            ProcessWord(word, current, forced, raw);
    }

    private void ProcessWord(int word, uint current, uint forced, uint raw)
    {
        ref var metadata = ref _wordMetadata[word];
        if (_tinyHoleFiltering)
            current = FilterTinyHoleWord(word, current, raw);
        uint previous = _previousWords[word];
        bool wasInitialized = _initialized;
        // Configure/Invalidate force count changes; SetOwned forces raw3,
        // the only state whose action mapping depends on ownership.
        ExaminedWords++;
        if (wasInitialized && forced == 0 && current == previous)
            return;
        uint valid = (word == _previousWords.Length - 1 ? _lastWordMask : StateMask) & LaneMask;
        uint difference = wasInitialized ? current ^ previous : valid * 3u;
        uint rawChanges = (difference | (difference >> 1) | forced) & valid;
        RawChangedCount += CountLanes(_actionFiltering ? rawChanges & metadata.Eligible : rawChanges);
        var metrics = RuntimeMeasurement.Active;
        if (metrics != null && wasInitialized)
        {
            metrics.Add(RuntimeMetrics.Counter.CanonicalStateTransitions,
                CountLanes((difference | (difference >> 1)) & valid & (_actionFiltering ? metadata.Eligible : LaneMask)));
        }

        _previousWords[word] = current;
        uint inFrustum = ~(current & (current >> 1)) & metadata.Eligible & valid;
        uint next = (inFrustum * 7u) & metadata.Kinds, old = metadata.Counted;
        uint added = next & ~old, removed = old & ~next;
        for (int k = 0; k < 3; k++)
            FrustumCounts[k] += CountLanes((added >> k) & LaneMask) - CountLanes((removed >> k) & LaneMask);
        metadata.Counted = next;
        // Raw 1 always requests hiding; raw 3 does so only while owned.
        uint actions = current & ~(current >> 1) & LaneMask;
        actions |= current & (current >> 1) & metadata.Owned & LaneMask;
        // Follow lanes additionally report unowned uncertain (2) / outside (3) transitions.
        uint follows = (current >> 1) & LaneMask & metadata.Follow & ~metadata.Owned;
        uint behindChanges = 0;
        if (_behindTracking)
        {
            // Reason-only transitions between margin/behind-far/behind-hold surface for flagged lanes that are unowned (behind candidates) or held by a
            // behind hide (they reveal on leaving behind); a lane hidden by occlusion proof stays silent.
            uint behindDifference = wasInitialized ? current ^ previous : uint.MaxValue;
            behindChanges = ((behindDifference >> 2) | (behindDifference >> 3)) & LaneMask & metadata.Behind & (~metadata.Owned | metadata.BehindHidden) & valid;
        }
        // A reset retains ownership, so every eligible first observation must
        // reach the consumer before action deltas can suppress zero actions.
        uint changes = _actionFiltering
            ? (wasInitialized ? (actions ^ metadata.Action) | (follows ^ metadata.FollowAction) | forced | behindChanges : valid) & metadata.Eligible & valid
            : rawChanges | behindChanges;
        metadata.Action = actions;
        metadata.FollowAction = follows;
        // Frustum-only raw changes finish above without visiting entries.
        if (changes == 0)
            return;
        int first = word * 4;
        for (int lane = 0; lane < 4; lane++)
        {
            int shift = lane * 8;
            uint bit = 1u << shift;
            if ((changes & bit) == 0)
                continue;
            int change = ChangedCount++;
            ChangedIndices[change] = first + lane;
            PreviousStates[change] = wasInitialized && (forced & bit) == 0 ? (byte)((previous >> shift) & 3u) : (byte)255;
            CurrentStates[change] = (byte)((current >> shift) & 3u);
        }
    }

    private static int CountLanes(uint bits)
    {
        return (int)((bits * 0x01010101u) >> 24);
    }

    #endregion

    #region Forced revisits and repairs

    private void Force(int word, uint bits)
    {
        ref var metadata = ref _wordMetadata[word];
        if (metadata.Forced == 0)
        {
            _forcedWordCount++;
            _forcedWordBits[word / 32] |= 1u << (word & 31);
        }
        metadata.Forced |= bits;
    }
    private void RemoveCount(int word, uint bit)
    {
        ref var metadata = ref _wordMetadata[word];
        uint counted = metadata.Counted;
        for (int k = 0; k < 3; k++)
        {
            if ((counted & (bit << k)) != 0)
                FrustumCounts[k]--;
        }

        metadata.Counted = counted & ~(bit * 7u);
    }
    private void ConsumeForce(int word)
    {
        ref var metadata = ref _wordMetadata[word];
        metadata.Forced = 0;
        _forcedWordCount--;
        _forcedWordBits[word / 32] &= ~(1u << (word & 31));
    }

    /// <summary>
    /// Flags the lane's word as a repair word: the GPU-mask scan visits it in the next scan and the one after (see <see cref="AdvanceGpuRepairs"/>) even when the
    /// GPU change mask does not list it. An out-of-range lane is ignored.
    /// </summary>
    /// <param name="index">The lane.</param>
    internal void MarkGpuRepair(int index)
    {
        if (index >= 0 && index < _count)
        {
            int word = index / 4;
            _gpuRepairs[word / 32] |= 1u << (word & 31);
        }
    }

    /// <summary>
    /// Ends a decode's repair generation: the words marked since the last call become the previous generation, which the next scan still visits, and the older
    /// generation is dropped.
    /// </summary>
    internal void AdvanceGpuRepairs()
    {
        (_gpuRepairs, _previousGpuRepairs) = (_previousGpuRepairs, _gpuRepairs);
        Array.Clear(_gpuRepairs, 0, _gpuRepairs.Length);
    }

    #endregion

    #region Reset and invalidation

    private void ClearCounts()
    {
        Array.Clear(FrustumCounts, 0, FrustumCounts.Length);
        for (int word = 0; word < _wordMetadata.Length; word++)
        {
            ref var metadata = ref _wordMetadata[word];
            metadata.Counted = 0;
        }
    }

    /// <summary>
    /// Initializes the cache as if every lane had been observed outside the frustum: cached state is all outside, emitted action bits equal the current ownership and
    /// follow flags, frustum counts are zero and nothing is pending. The first packet then reports lanes by their difference from outside instead of as first
    /// observations. The engine calls it when it makes classification ready.
    /// </summary>
    internal void PrimeOutside()
    {
        for (int i = 0; i < _previousWords.Length; i++)
        {
            _previousWords[i] = i == _previousWords.Length - 1 ? _lastWordMask : StateMask;
            ref var metadata = ref _wordMetadata[i];
            metadata.Action = metadata.Owned;
            metadata.FollowAction = metadata.Follow & ~metadata.Owned & LaneMask;
            metadata.Forced = 0;
        }
        _forcedWordCount = 0;
        ClearCounts();
        _initialized = true;
        ClearSparseMetadata();
        ChangedCount = RawChangedCount = ExaminedWords = ScannedWords = 0;
    }

    /// <summary>
    /// Returns the cache to the uninitialized state: the next scan is a full first observation. Drops pending forced revisits, emitted action bits, frustum
    /// counts, repair words and tiny-hole history; the lane flags (eligibility, kind, ownership, follow, behind) are kept.
    /// </summary>
    internal void Reset()
    {
        _initialized = false;
        ChangedCount = RawChangedCount = ExaminedWords = ScannedWords = 0;
        for (int word = 0; word < _wordMetadata.Length; word++)
        {
            ref var metadata = ref _wordMetadata[word];
            metadata.Forced = metadata.Action = metadata.FollowAction = 0;
        }
        _forcedWordCount = 0;
        ClearCounts();
        ClearSparseMetadata();
    }

    /// <summary>
    /// Forces the next scan to re-report the lane with no previous state and drops its tiny-hole history and frustum count. Called when the lifecycle invalidates
    /// a slot, and by the behind-hide queue when a queued lane's packet generation is stale.
    /// </summary>
    /// <param name="index">The lane.</param>
    internal void Invalidate(int index)
    {
        if (index < 0 || index >= _count)
            return;
        int word = index / 4;
        uint bit = 1u << ((index & 3) * 8);
        ClearTinyHoleLane(word, bit);
        RemoveCount(word, bit);
        Force(word, bit * 3u);
    }
    private void ClearSparseMetadata()
    {
        Array.Clear(_forcedWordBits, 0, _forcedWordBits.Length);
        Array.Clear(_gpuRepairs, 0, _gpuRepairs.Length);
        Array.Clear(_previousGpuRepairs, 0, _previousGpuRepairs.Length);
        ResetTinyHoleHistory(false);
    }

    #endregion
}

