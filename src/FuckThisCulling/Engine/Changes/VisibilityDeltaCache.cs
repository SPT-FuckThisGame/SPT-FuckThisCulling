using System;
using FuckThisCulling.Diagnostics;

namespace FuckThisCulling.Engine;

// Packed canonical state and consumer-action deltas. No packet storage is mutated.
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
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct WordMetadata
    {
        // Eleven uints, 44-byte stride. Category k occupies bit k in each byte.
        // Follow marks PC-follow lanes; FollowAction is the last emitted "uncertain/outside while unowned" bit.
        // Behind marks lanes whose behind/margin reason transitions are reported (see SetBehind); BehindHidden marks owned lanes held by a behind hide.
        internal uint Eligible;
        internal uint Owned;
        internal uint Action;
        internal uint Forced;
        internal uint Tiny;
        internal uint Kinds;
        internal uint Counted;
        internal uint Follow;
        internal uint FollowAction;
        internal uint Behind;
        internal uint BehindHidden;
    }
    private readonly WordMetadata[] _wordMetadata;
    private readonly uint _lastWordMask;
    private int _forcedWordCount;
    private bool _initialized;
    private bool _actionFiltering;

    internal readonly int[] ChangedIndices;
    internal readonly byte[] PreviousStates;
    internal readonly byte[] CurrentStates;
    internal readonly int[] FrustumCounts = new int[3];
    internal int ChangedCount { get; private set; }
    internal int RawChangedCount { get; private set; }
    internal int ExaminedWords { get; private set; }
    internal int ScannedWords { get; private set; }
    internal int LastScanMode { get; private set; }
    internal int LastForcedWords { get; private set; }
    internal int PackedWordCapacity => _previousWords.Length;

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

    internal void EnableActionFiltering()
    {
        _actionFiltering = true;
    }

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

    // Marks lanes whose unowned uncertain/outside state is a consumer action (PC detail hand-back).
    // The flag only adds follow transitions to ChangedIndices; ordinary action mapping is unchanged.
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

    // Behind lanes: static hide candidates plus any lane that may currently be behind-hidden. The flag only adds
    // behind/margin/hold reason transitions to ChangedIndices; ordinary action mapping is unchanged.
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

    // Owned lanes report behind/margin/hold transitions only while a behind hide holds them (it must reveal when the lane leaves behind).
    // A lane hidden by occlusion proof does nothing with those transitions, so they stay silent. Ownership changes force a revisit
    // (SetOwned), so a lane released while outside is re-observed with its current behind bits.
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

    // Tracking folds two extra bits per lane into the cached word: bit2 behind-hold (reasons 48..56), bit3 behind-far (48..55).
    // With tracking off the cached word and every scan are exactly the state-only form. Callers re-flag lanes through SetBehind
    // after enabling, which forces one revisit of each so words the GPU change mask would not list are still resynchronized.
    internal void SetBehindTracking(bool enabled)
    {
        _behindTracking = enabled;
    }
    internal bool IsBehindHold(int index)
    {
        if (!_behindTracking || index < 0 || index >= _count || !_initialized)
            return false;
        return ((_previousWords[index / 4] >> ((index & 3) * 8 + 2)) & 1u) != 0;
    }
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

    internal byte GetRawState(int index)
    {
        if (index < 0 || index >= _count || !_initialized)
            return 255;
        return (byte)((_previousWords[index / 4] >> ((index & 3) * 8)) & 3u);
    }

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
            metrics.Add(RuntimeMetrics.Counter.CanonicalStateTransitions,
                CountLanes((difference | (difference >> 1)) & valid & (_actionFiltering ? metadata.Eligible : LaneMask)));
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
            if ((counted & (bit << k)) != 0)
                FrustumCounts[k]--;
        metadata.Counted = counted & ~(bit * 7u);
    }
    private void ConsumeForce(int word)
    {
        ref var metadata = ref _wordMetadata[word];
        metadata.Forced = 0;
        _forcedWordCount--;
        _forcedWordBits[word / 32] &= ~(1u << (word & 31));
    }
    internal void MarkGpuRepair(int index)
    {
        if (index >= 0 && index < _count)
        {
            int word = index / 4;
            _gpuRepairs[word / 32] |= 1u << (word & 31);
        }
    }
    internal void AdvanceGpuRepairs()
    {
        var old = _previousGpuRepairs;
        _previousGpuRepairs = _gpuRepairs;
        _gpuRepairs = old;
        Array.Clear(_gpuRepairs, 0, _gpuRepairs.Length);
    }
    private void ClearCounts()
    {
        Array.Clear(FrustumCounts, 0, FrustumCounts.Length);
        for (int word = 0; word < _wordMetadata.Length; word++)
        {
            ref var metadata = ref _wordMetadata[word];
            metadata.Counted = 0;
        }
    }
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
}

