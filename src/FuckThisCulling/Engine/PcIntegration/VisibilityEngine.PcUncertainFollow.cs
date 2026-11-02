using System.Collections.Generic;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

// Hi-Z-uncertain PC details follow PC live desired visibility instead of staying drawn until the next proof.
// visible -> immediate reveal (unchanged); occluded -> ordinary confirmed hide, adopting an existing follower hide;
// uncertain/outside while unowned -> PcGeometryGate follower (hidden only while completed desired decode is ready and
// any bake group's completed desired decode hides it). The cache's follow lanes only add these unowned transitions
// to ChangedIndices.
internal sealed partial class VisibilityEngine
{
    private sealed partial class Entry
    {
        internal bool pcFollow;
        internal bool pcFollowQueued;
    }

    // New follows registered per consume; overflow lanes stay drawn until a later consume registers them from the
    // overflow queue below. The queue holds each follow lane at most once, so it is bounded by the lane population
    // and no lane is ever dropped while it remains uncertain/outside.
    private const int PcFollowPerConsume = 256;
    // Fixture-injectable per-consume limit; 0 keeps PcFollowPerConsume (reflection-built engines skip field initializers).
    internal int pcFollowPerConsumeOverride = 0;
    private int _pcFollowBudget;
    // Lazily created: reflection-built engines skip field initializers.
    private List<int> _pcFollowOverflow;

    private void SyncPcFollow(int index)
    {
        if (_deltaCache == null)
            return;
        var e = _entries[index];
        // Dynamic/late registrations, proxies, shadow-only casters and externally enabled renderers keep the old behaviour.
        bool follow = _pc != null && PcFollowEligible(e);
        e.pcFollow = follow;
        _deltaCache.SetFollow(index, follow);
        if (follow)
            _pc.Retained.RequestFollowLanes();
    }

    private bool PcFollowEligible(Entry e) => e.pc && !e.proxy && !e.dynamic && !e.retired && e.renderer != null && _pc.CanDisable(e.renderer);

    private void PcFollowBeginConsume(bool debugVisible)
    {
        _pcFollowBudget = pcFollowPerConsumeOverride > 0 ? pcFollowPerConsumeOverride : PcFollowPerConsume;
        var queue = _pcFollowOverflow;
        if (queue == null || queue.Count == 0)
            return;
        while (queue.Count > 0 && _pcFollowBudget > 0)
        {
            int index = queue[queue.Count - 1];
            queue.RemoveAt(queue.Count - 1);
            if (index >= _entries.Count)
                continue;
            var e = _entries[index];
            e.pcFollowQueued = false;
            byte state = _deltaCache.GetRawState(index);
            if (debugVisible || !e.pcFollow || _boxes[index].valid != 1 || (state != 2 && state != 3))
                continue;
            PcFollowTransition(index, e, state);
        }
    }

    private void PcFollowTransition(int index, Entry e, byte state)
    {
        var r = e.renderer;
        if (r == null || _pc == null)
            return;
        if (state == 1)
        {
            // A follower-hidden detail is already hidden: adopt that hide (no new hide, no reveal-rehide);
            // a drawn one leaves the follow and takes the ordinary confirmed-hide path.
            if (!e.owned)
            {
                _pc.Retained.BeginFollowerClaim();
                try
                {
                    SeedStartupVisibility(index);
                }
                finally
                {
                    _pc.Retained.EndFollowerClaim();
                }
            }
            _pc.Retained.EndUncertain(r);
            return;
        }
        if (state == 0)
        {
            _pc.Retained.EndUncertain(r);
            return;
        }
        // Held outside (state 3) stays held; an owned state-2 entry is restored first and followed right after.
        if (e.owned)
            return;
        // Promotion/retirement/proxy changes since the lane was configured end eligibility immediately.
        if (!PcFollowEligible(e))
            return;
        // PreserveShadows keeps hidden casters' shadows; the follower's enabled=false would drop them.
        if (PreserveEntryShadows(e) && r.shadowCastingMode != ShadowCastingMode.Off)
            return;
        if (_pcFollowBudget <= 0)
        {
            if (!e.pcFollowQueued)
            {
                e.pcFollowQueued = true;
                if (_pcFollowOverflow == null)
                    _pcFollowOverflow = new List<int>();
                _pcFollowOverflow.Add(index);
                _pc.Retained.DeferFollow();
            }
            return;
        }
        _pcFollowBudget--;
        _pc.Retained.FollowUncertain(r);
    }

    private void PcFollowAfterRestore(int index)
    {
        if (_pc == null || index < 0 || index >= _entries.Count)
            return;
        var e = _entries[index];
        if (!e.pcFollow || e.owned)
            return;
        // Raw 3 is reachable only after a behind-hide reveal (ordinary restores never leave a lane in state 3).
        byte state = _deltaCache.GetRawState(index);
        if (state == 2 || state == 3)
            PcFollowTransition(index, e, state);
    }
}
