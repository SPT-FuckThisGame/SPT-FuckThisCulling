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
            _tinyTouchedWords = new int[_previousWords.Length];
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
    /// Clears the tiny-hole history of every touched word and zeroes <see cref="tinyHeld"/>.
    /// </summary>
    /// <param name="revisit">Whether lanes that were held visible are forced to be re-reported with their unfiltered state; the cache reset and prime paths pass false.</param>
    internal void ResetTinyHoleHistory(bool revisit = true)
    {
        for (int n = 0; n < _tinyTouchedCount; n++)
        {
            int word = _tinyTouchedWords[n];
            ref var metadata = ref _wordMetadata[word];
            uint held = (metadata.Tiny >> 1) & LaneMask;
            if (revisit && held != 0)
                Force(word, held * 3u);
            metadata.Tiny = 0;
        }
        _tinyTouchedCount = tinyHeld = 0;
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
