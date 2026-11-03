using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

/// <summary>
/// The two-bit-per-lane held/hidden mirror the query shader reads, and the GPU buffer it is uploaded to. A derived projection: every bit is recomputed from the
/// suppression ledger, the candidate table and the gate hold table by <see cref="Sync"/>, so the mask never holds state of its own beyond the cached words and
/// the dirty range.
/// </summary>
/// <remarks>
/// Layout (shader <c>LaneHeld</c>/<c>LaneHidden</c>): word <c>slot &gt;&gt; 4</c>, shift <c>2 * (slot &amp; 15)</c>.
/// Bit 0 is held: an engine-owned non-behind hide, or a desired lane (held-glimpse, tiny-hole and decal policies).
/// Bit 1 is hidden: an engine-owned hide of any kind (behind hides included) or a slot the PC gate holds hidden with its own write
/// (<see cref="GateHoldTable.IsHeld"/>); never merely desired. Hi-Z actor pixels never reveal a hidden lane.
/// The engine calls <see cref="Sync"/> at every statement that changes one of the three tables for a slot. Not thread-safe; main thread only.
/// </remarks>
internal sealed class HeldMask
{
    private static readonly int MaskId = Shader.PropertyToID("HeldMask");
    private static readonly int MaskValidId = Shader.PropertyToID("HeldMaskValid");
    private static readonly int GlimpseMaxAreaId = Shader.PropertyToID("HeldGlimpseMaxArea");

    private readonly SuppressionLedger _ledger;
    private readonly CandidateTable _candidates;
    private readonly GateHoldTable _gateHolds;
    private uint[] _bits;
    private ComputeBuffer _buffer;
    private int _dirtyMin = int.MaxValue, _dirtyMax = -1;

    /// <summary>
    /// Creates an empty mask. No words or buffer exist until <see cref="Ensure"/>; <see cref="Sync"/> is a no-op before that.
    /// </summary>
    /// <param name="ledger">The engine's owned hides; read for bits 0 and 1.</param>
    /// <param name="candidates">The proof state; read for bit 0 (desired).</param>
    /// <param name="gateHolds">The slots the PC gate holds hidden; read for bit 1.</param>
    internal HeldMask(SuppressionLedger ledger, CandidateTable candidates, GateHoldTable gateHolds)
    {
        _ledger = ledger;
        _candidates = candidates;
        _gateHolds = gateHolds;
    }

    #region Sizing and release

    /// <summary>
    /// Sizes the cached words and the GPU buffer for the registry capacity. A larger capacity replaces the words (recomputing every registered slot) or the
    /// buffer and marks the whole mask dirty; an equal or smaller one changes nothing.
    /// </summary>
    /// <param name="capacity">The sealed registry slot capacity.</param>
    /// <param name="slotCount">The number of registered slots, which are recomputed when the words are replaced.</param>
    internal void Ensure(int capacity, int slotCount)
    {
        int wordCount = Math.Max(1, (capacity + 15) / 16);
        if (_bits == null || _bits.Length < wordCount)
        {
            _bits = new uint[wordCount];
            for (int i = 0; i < slotCount; i++)
                Sync(i);
            _dirtyMin = 0;
            _dirtyMax = _bits.Length - 1;
        }
        if (_buffer == null || _buffer.count < _bits.Length)
        {
            var replacement = new ComputeBuffer(_bits.Length, 4);
            _buffer?.Release();
            _buffer = replacement;
            _dirtyMin = 0;
            _dirtyMax = _bits.Length - 1;
        }
    }

    /// <summary>
    /// Releases the GPU buffer and drops the cached words and dirty range. <see cref="Sync"/> is a no-op afterwards; <see cref="Ensure"/> starts over.
    /// </summary>
    internal void Release()
    {
        _buffer?.Release();
        _buffer = null;
        _bits = null;
        _dirtyMin = int.MaxValue;
        _dirtyMax = -1;
    }

    #endregion

    #region Projection

    /// <summary>
    /// Recomputes the slot's two bits from the ledger, the candidate table and the gate hold table, and widens the dirty range when they changed.
    /// Does nothing before <see cref="Ensure"/> or for a slot beyond the words.
    /// </summary>
    /// <param name="slot">A registry slot.</param>
    internal void Sync(int slot)
    {
        int word = slot >> 4;
        if (_bits == null || word >= _bits.Length)
            return;
        int shift = (slot & 15) * 2;
        uint previous = _bits[word];
        // A behind hide has no occlusion proof, so it never counts as held (previously proven); it is still hidden, so actor pixels cannot reveal it either.
        // The gate hold is maintained by the gate hooks (DisabledLods.cs) regardless of DisableHiddenLodGroups; every change there calls Sync.
        uint pair = (_ledger.IsOwned(slot) && !_ledger.IsBehindHide(slot) || _candidates.IsDesired(slot) ? 1u : 0u) | (_ledger.IsOwned(slot) || _gateHolds.IsHeld(slot) ? 2u : 0u);
        uint next = (previous & ~(3u << shift)) | (pair << shift);
        if (previous == next)
            return;
        _bits[word] = next;
        _dirtyMin = Math.Min(_dirtyMin, word);
        _dirtyMax = Math.Max(_dirtyMax, word);
    }

    #endregion

    #region GPU upload

    /// <summary>
    /// Brings the buffer up to date and records the two mask parameters on the command buffer: <see cref="Ensure"/>, upload of the dirty word range, then the
    /// valid flag and the glimpse area.
    /// </summary>
    /// <param name="cb">The command buffer the query dispatch is recorded on.</param>
    /// <param name="shader">The query compute shader.</param>
    /// <param name="capacity">The sealed registry slot capacity.</param>
    /// <param name="slotCount">The number of registered slots.</param>
    /// <param name="valid">1 when the mask applies to this query, otherwise 0.</param>
    /// <param name="glimpseMaxArea">The held-glimpse area limit, 0 to disable the policy.</param>
    internal void Flush(CommandBuffer cb, ComputeShader shader, int capacity, int slotCount, int valid, float glimpseMaxArea)
    {
        Ensure(capacity, slotCount);
        if (_dirtyMax >= _dirtyMin)
        {
            _buffer.SetData(_bits, _dirtyMin, _dirtyMin, _dirtyMax - _dirtyMin + 1);
            _dirtyMin = int.MaxValue;
            _dirtyMax = -1;
        }
        cb.SetComputeIntParam(shader, MaskValidId, valid);
        SetGlimpseMaxArea(cb, shader, glimpseMaxArea);
    }

    /// <summary>Records the held-glimpse area limit parameter.</summary>
    /// <param name="cb">The command buffer the query dispatch is recorded on.</param>
    /// <param name="shader">The query compute shader.</param>
    /// <param name="area">The held-glimpse area limit, 0 to disable the policy.</param>
    internal void SetGlimpseMaxArea(CommandBuffer cb, ComputeShader shader, float area) => cb.SetComputeFloatParam(shader, GlimpseMaxAreaId, area);

    /// <summary>Binds the mask buffer to a kernel. Call after <see cref="Flush"/>.</summary>
    /// <param name="cb">The command buffer the query dispatch is recorded on.</param>
    /// <param name="shader">The query compute shader.</param>
    /// <param name="kernel">The kernel that reads the mask.</param>
    internal void Bind(CommandBuffer cb, ComputeShader shader, int kernel) => cb.SetComputeBufferParam(shader, kernel, MaskId, _buffer);

    #endregion
}
