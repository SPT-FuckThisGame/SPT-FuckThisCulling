using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private static readonly int HeldMaskId = Shader.PropertyToID("HeldMask");
    private static readonly int HeldMaskValidId = Shader.PropertyToID("HeldMaskValid");
    private static readonly int HeldGlimpseMaxAreaId = Shader.PropertyToID("HeldGlimpseMaxArea");
    private uint[] _heldBits;
    private ComputeBuffer _heldMask;
    private int _heldDirtyMin = int.MaxValue, _heldDirtyMax = -1;
    private float _heldGlimpseArea;

    // Two bits per lane (shader LaneHeld/LaneHidden): word index>>4, shift 2*(index&15). Bit 0 = held (engine-owned non-behind hide or desired: held-glimpse, tiny-hole and decal policies).
    // Bit 1 = hidden (engine-owned hide of any kind, behind hides included, or held hidden by the PC gate's own write, Entry.lodGateHidden; never merely desired): Hi-Z actor pixels never reveal such a lane.
    private void EnsureHeldMask()
    {
        int wordCount = Math.Max(1, (_boxes.Length + 15) / 16);
        if (_heldBits == null || _heldBits.Length < wordCount)
        {
            _heldBits = new uint[wordCount];
            for (int i = 0; i < _entries.Count; i++)
                SyncHeldBit(i);
            _heldDirtyMin = 0;
            _heldDirtyMax = _heldBits.Length - 1;
        }
        if (_heldMask == null || _heldMask.count < _heldBits.Length)
        {
            var replacement = new ComputeBuffer(_heldBits.Length, 4);
            _heldMask?.Release();
            _heldMask = replacement;
            _heldDirtyMin = 0;
            _heldDirtyMax = _heldBits.Length - 1;
        }
    }
    private void SyncHeldBit(int index)
    {
        int word = index >> 4;
        if (_heldBits == null || word >= _heldBits.Length)
            return;
        var e = _entries[index];
        int shift = (index & 15) * 2;
        uint previous = _heldBits[word];
        // A behind hide has no occlusion proof, so it never counts as held (previously proven); it is still hidden, so actor pixels cannot reveal it either.
        // lodGateHidden is maintained by the gate hooks (DisabledLods.cs) regardless of DisableHiddenLodGroups; every change there calls SyncHeldBit.
        uint pair = (e.owned && !e.behindHide || e.desired ? 1u : 0u) | (e.owned || e.lodGateHidden ? 2u : 0u);
        uint next = (previous & ~(3u << shift)) | (pair << shift);
        if (previous == next)
            return;
        _heldBits[word] = next;
        _heldDirtyMin = Math.Min(_heldDirtyMin, word);
        _heldDirtyMax = Math.Max(_heldDirtyMax, word);
    }
    private void FlushHeldMask(CommandBuffer cb)
    {
        EnsureHeldMask();
        if (_heldDirtyMax >= _heldDirtyMin)
        {
            _heldMask.SetData(_heldBits, _heldDirtyMin, _heldDirtyMin, _heldDirtyMax - _heldDirtyMin + 1);
            _heldDirtyMin = int.MaxValue;
            _heldDirtyMax = -1;
        }
        cb.SetComputeIntParam(_shader, HeldMaskValidId, _host.Mode == TestMode.D ? 1 : 0);
        cb.SetComputeFloatParam(_shader, HeldGlimpseMaxAreaId, _detailMode >= 2 ? _heldGlimpseArea : 0);
    }
}
