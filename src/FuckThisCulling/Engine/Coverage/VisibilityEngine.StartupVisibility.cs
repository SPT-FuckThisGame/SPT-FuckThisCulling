using FuckThisCulling.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    internal int StartupSuppressed;
    private sealed partial class Entry
    {
        internal bool startupCandidate;
        internal bool startupDisabled;
        internal bool startupForced;
        internal bool handoffSeeded, handoffDirty;
    }

    // Claim desired-invisible PC geometry only after the ordinary coverage/bounds gates accept it.
    // Flags may be inherited from PC or written by the gate to get ahead of PC's switch queue.
    // The PC snapshot retains the exact pre-write native flags for exit/cancellation.
    private void SeedStartupVisibility(int index)
    {
        var e = _entries[index];
        var r = e.renderer;
        bool candidate = e.startupCandidate;
        e.startupCandidate = false;
        if (_pc == null || e.owned || _boxes[index].valid != 1 || r == null)
            return;
        if (!(candidate && _pc.ClaimStartupHidden(r)) && !_pc.Retained.ClaimRetainedHidden(r))
        {
            // Eligible visible details enter ordinary Hi-Z ownership, not retained PC control.
            _pc.Retained.ReleaseRetainedVisible(r);
            return;
        }
        e.startupDisabled = !r.enabled;
        e.startupForced = r.forceRenderingOff;
        e.oldForce = false;
        e.disabledHide = false;
        e.oldShadow = r.shadowCastingMode;
        e.appliedShadow = e.oldShadow;
        e.owned = true;
        SyncHeldBit(index);
        e.ownedIndex = _owned.Count;
        _owned.Add(index);
        DisabledLodOwned(index, true);
        _deltaCache?.SetOwned(index, true);
        ShadowOwnershipChanged(e, true);
        AddDesired(index);
        e.admitted = true;
        Suppressed[e.kind]++;
        HideTransitions++;
        StartupSuppressed++;
        if (PreserveEntryShadows(e) && e.oldShadow != ShadowCastingMode.Off)
        {
            // A claimed gate-held member can already sit in a disabled group: re-enable it before the member can draw shadows.
            if (e.lodGroup != null)
                ReleaseDisabledLod(e.lodGroup);
            // Hide colour first. Enabling an inherited disabled renderer must
            // never expose colour, even transiently during the handoff.
            e.appliedShadow = ShadowCastingMode.ShadowsOnly;
            if (r.shadowCastingMode != e.appliedShadow)
            {
                r.shadowCastingMode = e.appliedShadow;
                NativeWriteTrace.Record(r, NativeWriteTrace.ShadowCastingMode, (int)e.appliedShadow);
                StateWrites++;
            }
            if (e.startupDisabled)
            {
                r.enabled = true;
                NativeWriteTrace.Record(r, NativeWriteTrace.RendererEnabled, 1);
                StateWrites++;
                e.startupDisabled = false;
            }
            if (e.startupForced)
            {
                r.forceRenderingOff = false;
                NativeWriteTrace.Record(r, NativeWriteTrace.ForceRenderingOff, 0);
                StateWrites++;
                e.startupForced = false;
            }
        }
        else if (_settings.KeepShadows.Value && !PreserveEntryShadows(e) && !r.forceRenderingOff)
        {
            r.forceRenderingOff = true;
            NativeWriteTrace.Record(r, NativeWriteTrace.ForceRenderingOff, 1);
            StateWrites++;
        }
    }

    private void RestoreStartupFlags(Entry e, MeshRenderer r)
    {
        // As with ordinary HiZ ownership, only undo properties still bearing
        // our hidden value. Another writer changing a flag relinquishes it.
        _pc?.Retained.RelinquishRetainedStartupFlags(r, e.startupDisabled && r.enabled, e.startupForced && !r.forceRenderingOff);
        if (e.startupDisabled && !r.enabled)
        {
            r.enabled = true;
            NativeWriteTrace.Record(r, NativeWriteTrace.RendererEnabled, 1);
            StateWrites++;
        }
        if (e.startupForced && r.forceRenderingOff)
        {
            r.forceRenderingOff = false;
            NativeWriteTrace.Record(r, NativeWriteTrace.ForceRenderingOff, 0);
            StateWrites++;
        }
        e.startupDisabled = e.startupForced = false;
    }
}
