using FuckThisCulling.PerfectCulling;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

/// <summary>
/// The consume's handling of the lanes that follow the Perfect Culling gate or the off-screen behind queue: an uncertain follower's transition into or out
/// of the follow, its hand-back after a restore and the slow behind-hide queue drain. It writes the tables only through their owners
/// (<see cref="PcFollowLanes"/>, <see cref="RendererSuppression"/>, <see cref="BehindHides"/>, <see cref="HideQueue"/>). Main thread only.
/// </summary>
internal sealed class BehindFollowLanes
{
    #region Construction

    // Null when the engine runs without a PC gate: no uncertain follower exists.
    private readonly PcGeometryGate _gate;
    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    private readonly SuppressionLedger _ledger;
    private readonly HideQueue _hideQueue;
    // Validates a dequeued behind hide's geometry.
    private readonly SlotLifecycle _lifecycle;
    private readonly RendererSuppression _suppression;
    private readonly PcFollowLanes _pcFollow;
    private readonly ShadowProxyController _shadows;
    private readonly BehindHides _behind;
    // Created late by the staged engine; null until AttachDeltaCache.
    private VisibilityDeltaCache _deltaCache;

    /// <summary>Creates the lane handler.</summary>
    /// <param name="gate">The Perfect Culling gate; null when the engine has none.</param>
    /// <param name="registry">The slot registry.</param>
    /// <param name="boxes">The query boxes whose validity gates an overflow lane.</param>
    /// <param name="ledger">The suppression ledger (read only).</param>
    /// <param name="hideQueue">The pending-hide queue; its metric session is cleared before a behind hide.</param>
    /// <param name="lifecycle">The slot lifecycle: it validates a dequeued behind hide's geometry.</param>
    /// <param name="suppression">The one writer of renderer flags for Hi-Z hides.</param>
    /// <param name="pcFollow">The uncertain-follow lanes.</param>
    /// <param name="shadows">The shadow policy a follower transition consults.</param>
    /// <param name="behind">The off-screen behind hides.</param>
    internal BehindFollowLanes(PcGeometryGate gate, RendererRegistry registry, QueryBoxes boxes, SuppressionLedger ledger, HideQueue hideQueue, SlotLifecycle lifecycle,
        RendererSuppression suppression, PcFollowLanes pcFollow, ShadowProxyController shadows, BehindHides behind)
    {
        _gate = gate;
        _registry = registry;
        _boxes = boxes;
        _ledger = ledger;
        _hideQueue = hideQueue;
        _lifecycle = lifecycle;
        _suppression = suppression;
        _pcFollow = pcFollow;
        _shadows = shadows;
        _behind = behind;
    }

    /// <summary>Binds the delta cache the engine creates when the staged preparation allocates it.</summary>
    /// <param name="cache">The delta cache.</param>
    internal void AttachDeltaCache(VisibilityDeltaCache cache) => _deltaCache = cache;

    #endregion

    #region Follow lanes

    /// <summary>Arms the follow budget of this consume and takes the transitions the previous consume left over.</summary>
    /// <param name="debugVisible">Whether the visible-debug overlay is on.</param>
    internal void BeginConsume(bool debugVisible)
    {
        _pcFollow.BeginConsume();
        while (_pcFollow.TryTakeOverflow(_deltaCache, debugVisible, out int index, out byte state))
        {
            if (_boxes.Valid(index) != 1)
                continue;
            Transition(index, state);
        }
    }

    /// <summary>Moves a follow lane through a classification: adopts or ends the follow, or starts following a drawn detail.</summary>
    /// <param name="index">The slot.</param>
    /// <param name="state">The lane's classification state.</param>
    internal void Transition(int index, byte state)
    {
        var r = _registry.Renderer(index);
        if (r == null || _gate == null)
            return;
        if (state == 1)
        {
            // A follower-hidden detail is already hidden: adopt that hide (no new hide, no reveal-rehide);
            // a drawn one leaves the follow and takes the ordinary confirmed-hide path.
            if (!_ledger.IsOwned(index))
            {
                _pcFollow.BeginFollowerClaim();
                try
                {
                    _suppression.SeedStartupVisibility(index);
                }
                finally
                {
                    _pcFollow.EndFollowerClaim();
                }
            }
            _pcFollow.EndUncertain(index, r);
            return;
        }
        if (state == 0)
        {
            _pcFollow.EndUncertain(index, r);
            return;
        }
        // Held outside (state 3) stays held; an owned state-2 entry is restored first and followed right after.
        if (_ledger.IsOwned(index))
            return;
        // Promotion/retirement/proxy changes since the lane was configured end eligibility immediately.
        if (!_pcFollow.IsEligible(index))
            return;
        // A casting detail inside the preserved-shadow radius is not followed: the follower's enabled=false would drop its shadow. The decision is made once
        // here; a followed detail the player later approaches stays shadowless until its lane state changes (the sweep walks owned entries only).
        // Both terms are pure, so the radius test goes first: a lane beyond the radius never pays the native shadowCastingMode read.
        if (_shadows.InRadius(index, false) && ShadowProxyController.CastsShadow(r.shadowCastingMode))
            return;
        _pcFollow.Follow(index, r);
    }

    /// <summary>Hands a restored follow lane back to the follower when its raw state allows it.</summary>
    /// <param name="index">The restored slot.</param>
    internal void AfterRestore(int index)
    {
        if (_gate == null || index < 0 || index >= _registry.Count)
            return;
        if (!_pcFollow.IsFollow(index) || _ledger.IsOwned(index))
            return;
        // Raw 3 is reachable only after a behind-hide reveal (ordinary restores never leave a lane in state 3).
        byte state = _deltaCache.GetRawState(index);
        if (state is 2 or 3)
            Transition(index, state);
    }

    #endregion

    #region Behind hides

    /// <summary>
    /// Requeues a restored behind hide while its lane still reports far-behind, otherwise hands it back. An entry that was a behind hide and has just been
    /// restored without proof loss (age expiry) goes back to its queue while its lane still reports far-behind; otherwise the renderer is drawn and
    /// unowned and PC follow lanes go back to the follower.
    /// </summary>
    /// <param name="index">The restored slot.</param>
    /// <param name="ctx">The engine-root values.</param>
    internal void RequeueOrHandBack(int index, in ConsumeContext ctx)
    {
        _behind.Requeue(index, _deltaCache, ctx.Generation);
        if (!_behind.IsQueued(index))
            HandBack(index, ctx.Disposed, ctx.DebugVisible);
    }

    /// <summary>
    /// After a restore (not a reveal through the consume loop) the renderer is drawn and unowned: PC follow lanes go back to the follower.
    /// </summary>
    /// <param name="index">The restored slot.</param>
    /// <param name="disposed">Whether the engine was disposed.</param>
    /// <param name="debugVisible">Whether the visible-debug overlay is on.</param>
    internal void HandBack(int index, bool disposed, bool debugVisible)
    {
        if (_gate != null && !disposed && !debugVisible)
            AfterRestore(index);
    }

    /// <summary>Applies the queued behind hides the pump budget allows. The caller has begun the suppression budget and checked the guards.</summary>
    /// <param name="ctx">The engine-root values.</param>
    internal void DrainBehindQueue(in ConsumeContext ctx)
    {
        _behind.BeginPump();
        while (_behind.TryDequeue(_deltaCache, ctx.Generation, out int index, out bool valid))
        {
            if (!valid || !_lifecycle.ValidatePendingGeometry(index))
                continue;
            // A drawn uncertain follower is released first (single owner); Hide then uses the ordinary PC-detail flavour.
            // Hide's own preconditions are checked beforehand so a release is never followed by a refusal.
            var r = _registry.Renderer(index);
            bool released = false;
            if (_gate != null && _pcFollow.IsFollow(index) && r.enabled && !r.forceRenderingOff && (_registry.GameObject(index) ?? r.gameObject).activeInHierarchy)
            {
                released = _gate.Retained.TryReleaseDrawnFollower(r);
                if (released)
                    _behind.RecordFollowerTakeover();
            }
            // Hide with the behind flavour sets it before the held mask syncs, so the held-glimpse bit never covers a hide without occlusion proof;
            // a stale metric session reports "age unknown" instead of a bogus queue age.
            _hideQueue.ClearMetricSession(index);
            if (!_suppression.Hide(index, HideKind.Behind))
            {
                if (released)
                    HandBack(index, ctx.Disposed, ctx.DebugVisible);
                continue;
            }
            _behind.RecordApplied();
        }
    }

    #endregion
}
