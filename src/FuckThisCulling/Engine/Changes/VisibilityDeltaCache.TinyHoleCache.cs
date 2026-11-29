using System;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityDeltaCache
{
    // Two bits per lane: approximate-hole claim seen, then contradicted by
    // visibility. Bit31 is unused by lanes and marks sparse reset membership.
    private const uint TinyTouched = 0x80000000u;
    private int[] _tinyTouchedWords;

    /// <summary>
    /// The number of lanes whose reason-33 claim was contradicted by visibility and are held visible; the engine publishes it as TinyHoleHeldVisible.
    /// Kept in step with the per-lane history and zeroed by <see cref="ResetTinyHoleHistory"/>.
    /// </summary>
    internal int tinyHeld;
    private int _tinyTouchedCount;

    // Held lanes whose reset revisit is decided against the next packet (see ApplyTinyHoleRevisits): word index and held lane bits (bit0 of each byte).
    private int[] _tinyRevisitWords;
    private uint[] _tinyRevisitHeld;
    private int _tinyRevisitCount;
    private bool _tinyHoleFiltering;

    /// <summary>
    /// Turns the held-visible filter on or off. While on, a lane whose reason-33 (approximate tiny hole) claim visibility has contradicted is held visible
    /// instead of occluded until definite occlusion, a guard or an outside result resets its history. Any change resets the history with a revisit, so held
    /// lanes re-report their unfiltered state; the touched-word list is allocated on first enable. Does nothing when the value is unchanged.
    /// </summary>
    /// <param name="enabled">Whether the filter is on.</param>
    internal void SetTinyHoleFiltering(bool enabled)
    {
        if (enabled == _tinyHoleFiltering)
            return;
        ResetTinyHoleHistory(true);
        _tinyHoleFiltering = enabled;
        if (enabled && _tinyTouchedWords == null)
        {
            _tinyTouchedWords = new int[_previousWords.Length];
            _tinyRevisitWords = new int[_previousWords.Length];
            _tinyRevisitHeld = new uint[_previousWords.Length];
        }
    }
    private void ClearTinyHoleLane(int word, uint bit)
    {
        if (_tinyTouchedWords == null)
            return;
        ref var metadata = ref _wordMetadata[word];
        if ((metadata.Tiny & (bit << 1)) != 0)
            tinyHeld--;
        metadata.Tiny &= ~(bit * 3u);
    }

    /// <summary>
    /// Clears the tiny-hole history of every touched word and zeroes <see cref="tinyHeld"/>. The held-visible lanes are not forced here: with
    /// <paramref name="revisit"/> they are remembered and <see cref="ApplyTinyHoleRevisits"/> forces only those whose state the next packet changes.
    /// </summary>
    /// <param name="revisit">Whether lanes that were held visible are re-reported when their unfiltered state differs from the applied one; the cache reset and prime paths pass false, which also drops pending revisits.</param>
    internal void ResetTinyHoleHistory(bool revisit = true)
    {
        for (int n = 0; n < _tinyTouchedCount; n++)
        {
            int word = _tinyTouchedWords[n];
            ref var metadata = ref _wordMetadata[word];
            uint held = (metadata.Tiny >> 1) & LaneMask;
            if (revisit && held != 0)
            {
                if (_tinyRevisitCount < _tinyRevisitWords.Length)
                {
                    _tinyRevisitWords[_tinyRevisitCount] = word;
                    _tinyRevisitHeld[_tinyRevisitCount++] = held;
                }
                else
                {
                    Force(word, held * 3u);
                }
            }
            metadata.Tiny = 0;
        }
        _tinyTouchedCount = tinyHeld = 0;
        if (!revisit)
            _tinyRevisitCount = 0;
    }

    /// <summary>
    /// Settles the revisits <see cref="ResetTinyHoleHistory"/> deferred, against the packet the next scan reads. A lane that was held visible resolves,
    /// with its history cleared, to exactly the folded raw state of that packet; when that equals the state already applied, the lane's action, follow and
    /// behind outputs cannot change, so it is not forced and never reaches the consumer. Every other held lane is forced as before. Call it once before each scan.
    /// </summary>
    /// <param name="packed">The packet the next scan reads.</param>
    /// <param name="offset">The index of the first lane word; the default skips the packet's four header words.</param>
    internal void ApplyTinyHoleRevisits(uint[] packed, int offset = 4)
    {
        int count = _tinyRevisitCount;
        if (count == 0)
            return;
        _tinyRevisitCount = 0;
        for (int n = 0; n < count; n++)
        {
            int word = _tinyRevisitWords[n];
            uint held = _tinyRevisitHeld[n];
            // Held lane bytes hold state plus the folded behind bits; compare the whole nibble so a behind-only change still forces.
            if (_initialized && packed != null && offset >= 0 && offset + word < packed.Length
                && ((Fold(packed[offset + word]) ^ _previousWords[word]) & (held * 0xFu)) == 0)
            {
                continue;
            }
            Force(word, held * 3u);
        }
    }
    private uint FilterTinyHoleWord(int word, uint current, uint raw)
    {
        ref var metadata = ref _wordMetadata[word];
        uint eligible = metadata.Eligible & metadata.Kinds & LaneMask;
        if (eligible == 0)
            return current;
        uint old = metadata.Tiny;
        uint next = old & StateMask;
        // Exact byte equality without cross-byte borrows: no history and no
        // eligible reason33/state1 byte means neither state nor history changes.
        uint diff = raw ^ 0x85858585u;
        uint equal = ~(((diff & 0x7F7F7F7Fu) + 0x7F7F7F7Fu) | diff | 0x7F7F7F7Fu);
        if (next == 0 && ((equal >> 7) & eligible) == 0)
            return current;
        for (int lane = 0; lane < 4; lane++)
        {
            int shift = lane * 8;
            uint bit = 1u << shift;
            if ((eligible & bit) == 0)
                continue;
            byte value = (byte)(raw >> shift);
            int state = value & 3;
            int reason = value >> 2;
            uint history = (old >> shift) & 3u;
            if (state == 1 && reason == 33)
            {
                history |= 1;
                if ((history & 2) != 0)
                    current &= ~(bit * 3u);
            }
            else if (state == 0 && VisibleReason.IsVisible(reason) && history != 0)
            {
                history = 2;
            }
            else
            {
                history = 0; // Definite depth occlusion, guards and outside reset this policy.
            }

            next = (next & ~(bit * 3u)) | (history << shift);
        }
        tinyHeld += CountLanes((next >> 1) & LaneMask) - CountLanes((old >> 1) & LaneMask);
        if (next != 0 && (old & TinyTouched) == 0)
        {
            _tinyTouchedWords[_tinyTouchedCount++] = word;
            old |= TinyTouched;
        }
        metadata.Tiny = next | (old & TinyTouched);
        return current;
    }
}
