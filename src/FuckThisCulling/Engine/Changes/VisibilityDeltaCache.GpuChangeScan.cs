using System;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityDeltaCache
{
    /// <summary>
    /// The repair words (see <see cref="MarkGpuRepair"/>, current and previous generation) the last GPU-mask scan visited in addition to the mask's own words.
    /// 0 after a linear scan, including the dense-mask fallback.
    /// </summary>
    internal int LastRepairWords { get; private set; }
    private static readonly int[] BitIndex = [0, 1, 28, 2, 29, 14, 24, 3, 30, 22, 20, 15, 25, 17, 4, 8, 31, 27, 13, 23, 21, 19, 16, 7, 26, 12, 18, 6, 11, 5, 10, 9];

    /// <summary>
    /// The sparse scan: visits only the words that the packet's GPU change mask, a pending forced revisit or a repair word names, instead of every word.
    /// Falls back to the linear <see cref="Update"/> when the cache is uninitialized or more than the larger of 32 and one eighth of the words are dirty
    /// (<see cref="LastScanMode"/> 3).
    /// </summary>
    /// <remarks>
    /// The mask is valid only against the packet the cache last consumed. The caller verifies that chain and calls <see cref="Update"/> on a gap.
    /// </remarks>
    /// <param name="packed">The packet. Only read.</param>
    /// <param name="maskOffset">The index of the first mask word: one bit per packed word, after the lane words.</param>
    /// <param name="offset">The index of the first lane word; the default skips the packet's four header words.</param>
    /// <returns>True when the sparse scan ran; false when the linear scan ran instead.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="packed"/> is null.</exception>
    /// <exception cref="ArgumentException">The lane words or the mask lie outside the packet, overlap, or the mask sets bits beyond the word count.</exception>
    internal bool UpdateGpuMask(uint[] packed, int maskOffset, int offset = 4)
    {
        if (packed == null)
            throw new ArgumentNullException(nameof(packed));
        int words = _previousWords.Length, maskWords = (words + 31) / 32;
        if (offset < 0 || offset > packed.Length || words > packed.Length - offset)
            throw new ArgumentException("Invalid packed range");
        if (maskOffset < offset + words || maskOffset > packed.Length || maskWords > packed.Length - maskOffset)
            throw new ArgumentException("Invalid GPU mask range");
        int tail = words & 31;
        if (tail != 0 && (packed[maskOffset + maskWords - 1] & ~((1u << tail) - 1)) != 0)
            throw new ArgumentException("GPU mask exceeds packed capacity");
        if (!_initialized)
        {
            Update(packed, offset);
            return false;
        }
        int dirty = 0;
        LastRepairWords = 0;
        for (int i = 0; i < maskWords; i++)
        {
            uint repair = _gpuRepairs[i] | _previousGpuRepairs[i];
            if (repair != 0)
                LastRepairWords += PopCount(repair);
            uint v = packed[maskOffset + i] | _forcedWordBits[i] | repair;
            _dirtyWordBits[i] = v;
            if (v != 0)
                dirty += PopCount(v);
        }
        // Iterating dense bit lists can cost more than the existing linear
        // scan. Keep the complete packet as an inexpensive dense fallback.
        if (dirty > Math.Max(32, words / 8))
        {
            Update(packed, offset);
            LastScanMode = 3;
            return false;
        }
        LastScanMode = 2;
        LastForcedWords = _forcedWordCount;
        ChangedCount = RawChangedCount = ExaminedWords = ScannedWords = 0;
        for (int group = 0; group < maskWords; group++)
        {
            uint bits = _dirtyWordBits[group];
            while (bits != 0)
            {
                uint low = bits & unchecked(0u - bits);
                int lane = BitIndex[(low * 0x077CB531u) >> 27];
                bits &= bits - 1;
                int word = group * 32 + lane;
                ScannedWords++;
                ref var metadata = ref _wordMetadata[word];
                uint current = Fold(packed[offset + word]) & Wide(word == words - 1 ? _lastWordMask : StateMask);
                uint forced = metadata.Forced;
                if (forced != 0)
                    ConsumeForce(word);
                // Reason-only transitions out of tiny-hole occlusion can clear
                // a canonical held-visible decision; the GPU marks those too.
                if (current != _previousWords[word] || forced != 0 || _tinyHoleFiltering)
                    ProcessWord(word, current, forced, packed[offset + word]);
            }
        }
        return true;
    }
    private static int PopCount(uint v)
    {
        v -= v >> 1 & 0x55555555u;
        v = (v & 0x33333333u) + (v >> 2 & 0x33333333u);
        return (int)(((v + (v >> 4) & 0x0F0F0F0Fu) * 0x01010101u) >> 24);
    }
}
