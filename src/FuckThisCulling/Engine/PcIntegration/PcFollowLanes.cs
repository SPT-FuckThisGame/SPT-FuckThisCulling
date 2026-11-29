using System.Collections.Generic;
using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The uncertain-follow lanes: Hi-Z-uncertain PC details follow PC live desired visibility instead of staying drawn until the next proof.
/// </summary>
/// <remarks>
/// <para>
/// visible -> immediate reveal (unchanged); occluded -> ordinary confirmed hide, adopting an existing follower hide;
/// uncertain/outside while unowned -> <see cref="PcGeometryGate"/> follower (hidden only while completed desired decode is ready and
/// any bake group's completed desired decode hides it). The cache's follow lanes only add these unowned transitions
/// to ChangedIndices.
/// </para>
/// <para>
/// Owns the per-slot follow flag and queued flag, the per-consume registration budget and the overflow queue. It never reads the suppression
/// ledger, the query boxes or the renderer flags: the consumer decides whether a lane may follow (owned, shadow preservation, box validity) and
/// calls <see cref="Follow"/> only when it may. The overflow queue stores bare slot indices and is never purged. The consumer side
/// revalidates every dequeued slot (<see cref="TryTakeOverflow"/> plus the consumer's box check), so a slot reused by another renderer is
/// either dropped or re-evaluated from its current state. Main thread only.
/// </para>
/// </remarks>
internal sealed class PcFollowLanes
{
    #region Construction

    /// <summary>The production budget of new follows registered per consume.</summary>
    internal const int DefaultPerConsume = 256;

    // Null when the engine runs without a PC gate: no lane ever follows.
    private readonly PcGeometryGate _gate;
    private readonly RendererRegistry _registry;
    private readonly int _perConsume;
    private bool[] _follow;
    private bool[] _queued;
    // New follows registered per consume; overflow lanes stay drawn until a later consume registers them from the
    // overflow queue below. The queue holds each follow lane at most once, so it is bounded by the lane population
    // and no lane is ever dropped while it remains uncertain/outside.
    private readonly List<int> _overflow = [];
    private int _budget;

    /// <summary>Creates lanes with no per-slot storage; <see cref="Allocate"/> sizes them.</summary>
    /// <param name="gate">The PC gate whose <c>Retained</c> details are followed and whose <c>CanDisable</c> decides eligibility; null when the engine has no gate.</param>
    /// <param name="registry">The slot registry the eligibility and the overflow revalidation read.</param>
    /// <param name="perConsume">New follows registered per consume (production <see cref="DefaultPerConsume"/>); fixtures construct a replacement component with a different value.</param>
    internal PcFollowLanes(PcGeometryGate gate, RendererRegistry registry, int perConsume)
    {
        _gate = gate;
        _registry = registry;
        _perConsume = perConsume;
    }

    /// <summary>Sizes the per-slot flags to the sealed slot capacity. Every slot starts as a non-follow, non-queued lane.</summary>
    /// <param name="capacity">The registry capacity.</param>
    internal void Allocate(int capacity)
    {
        _follow = new bool[capacity];
        _queued = new bool[capacity];
    }

    /// <summary>
    /// A slot reused by a different renderer starts as a non-follow, non-queued lane. A copy of the slot may still sit in the overflow queue; it is
    /// revalidated when it is dequeued, never purged.
    /// </summary>
    /// <param name="slot">The reused slot.</param>
    internal void ResetSlot(int slot)
    {
        _follow[slot] = false;
        _queued[slot] = false;
    }

    #endregion

    #region Registration

    /// <summary>Whether the slot is a registered follow lane.</summary>
    /// <param name="slot">The slot.</param>
    internal bool IsFollow(int slot) => _follow[slot];

    /// <summary>
    /// Whether the slot may follow now: a static, non-proxy PC detail the gate can disable. Promotion, retirement and proxy changes since
    /// the lane was configured end eligibility immediately.
    /// </summary>
    /// <param name="slot">The slot.</param>
    internal bool IsEligible(int slot) =>
        _registry.IsPc(slot) && !_registry.IsProxy(slot) && !_registry.IsDynamic(slot) && !_registry.IsRetired(slot) && _registry.Renderer(slot) != null && _gate.CanDisable(_registry.Renderer(slot));

    /// <summary>Recomputes the slot's follow flag, mirrors it into the delta cache's follow lanes and asks the gate to build its follow lanes.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="cache">The engine's delta cache; null before the staged allocation creates it, which leaves the lane untouched.</param>
    internal void Sync(int slot, VisibilityDeltaCache cache)
    {
        if (cache == null)
            return;
        // Dynamic/late registrations, proxies, shadow-only casters and externally enabled renderers keep the old behaviour.
        bool follow = _gate != null && IsEligible(slot);
        _follow[slot] = follow;
        cache.SetFollow(slot, follow);
        if (follow)
            _gate.Retained.RequestFollowLanes();
    }

    #endregion

    #region Consume

    /// <summary>Starts a consume: restores the per-consume registration budget. The overflow drain follows through <see cref="TryTakeOverflow"/>.</summary>
    internal void BeginConsume() => _budget = _perConsume;

    /// <summary>
    /// Pops the next overflowed lane that still needs a transition, while budget remains. A popped slot beyond the registry, no longer a follow lane,
    /// or whose raw state is no longer uncertain/outside is dropped. The caller additionally drops slots without a valid query box (boxes are not a
    /// dependency of the lanes) and then runs the transition, which may spend budget; call again for the next one.
    /// </summary>
    /// <param name="cache">The engine's delta cache.</param>
    /// <param name="debugVisible">Debug-visible consumes never register follows; the queue is still drained.</param>
    /// <param name="slot">The dequeued slot.</param>
    /// <param name="state">The slot's current raw state, 2 (uncertain) or 3 (outside).</param>
    /// <returns>False once the queue is empty or the budget is spent.</returns>
    internal bool TryTakeOverflow(VisibilityDeltaCache cache, bool debugVisible, out int slot, out byte state)
    {
        while (_overflow.Count > 0 && _budget > 0)
        {
            int index = _overflow[^1];
            _overflow.RemoveAt(_overflow.Count - 1);
            if (index >= _registry.Count)
                continue;
            _queued[index] = false;
            byte raw = cache.GetRawState(index);
            if (debugVisible || !_follow[index] || (raw != 2 && raw != 3))
                continue;
            slot = index;
            state = raw;
            return true;
        }
        slot = 0;
        state = 0;
        return false;
    }

    /// <summary>
    /// Registers an eligible lane with the gate's follower, or queues it for a later consume once this consume's budget is spent.
    /// The caller has already excluded owned, ineligible and shadow-preserved lanes.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="renderer">The slot's renderer.</param>
    internal void Follow(int slot, Renderer renderer)
    {
        if (_budget <= 0)
        {
            if (!_queued[slot])
            {
                _queued[slot] = true;
                _overflow.Add(slot);
                _gate.Retained.DeferFollow();
            }
            return;
        }
        _budget--;
        _gate.Retained.FollowUncertainAt(ref _registry.RetainedHandle(slot), renderer);
    }

    /// <summary>Hi-Z decided (visible, or occluded without an engine claim): the follow ends and the engine lane owns the renderer.</summary>
    /// <remarks>A renderer that never followed, or whose follow already ended, is answered from the slot's history memo without a dictionary lookup.</remarks>
    /// <param name="slot">The slot.</param>
    /// <param name="renderer">The slot's renderer.</param>
    internal void EndUncertain(int slot, Renderer renderer) => _gate.Retained.EndUncertainAt(ref _registry.RetainedHandle(slot), renderer);

    /// <summary>Opens the bracket in which the engine claims a follower-hidden detail's hide as its own. Pair with <see cref="EndFollowerClaim"/> in a finally.</summary>
    internal void BeginFollowerClaim() => _gate.Retained.BeginFollowerClaim();

    /// <summary>Closes the bracket opened by <see cref="BeginFollowerClaim"/>.</summary>
    internal void EndFollowerClaim() => _gate.Retained.EndFollowerClaim();

    #endregion
}
