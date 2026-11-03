using System;
using System.Collections.Generic;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;
using RetainedDetail = FuckThisCulling.PerfectCulling.PcRetainedDetails.RetainedDetail;
using RetainedSource = FuckThisCulling.PerfectCulling.PcRetainedDetails.RetainedSource;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// Uncertain-follower half of <see cref="PcRetainedDetails"/>: the capped-free membership index captured at handoff, the follow order, arm/disarm on
/// decode readiness, the paced refresh stepping and the follow counters. Followers are ledger entries (<see cref="RetainedDetail.Follower"/>); every
/// ledger read, write and reveal goes through the owning <see cref="PcRetainedDetails"/>, so restoration provenance stays in one place.
/// </summary>
internal sealed class UncertainFollowers
{
    private readonly PcGeometryGate _gate;
    private readonly PcRetainedDetails _owner;
    // Release and resume follow log lines are each limited to one per interval (seconds).
    private const double FollowLogInterval = 5d;
    // Uncertain followers: bounded state, paced evaluation and a small per-frame step budget.
    private readonly struct FollowNode
    {
        internal readonly PerfectCullingCrossSceneGroup Component;
        internal readonly PerfectCullingBakeGroup Group;
        internal readonly int Next;
        internal FollowNode(PerfectCullingCrossSceneGroup component, PerfectCullingBakeGroup group, int next)
        {
            Component = component;
            Group = group;
            Next = next;
        }
    }
    private readonly Dictionary<Renderer, int> _followHeads = new Dictionary<Renderer, int>();
    private readonly List<FollowNode> _followNodes = new List<FollowNode>();
    private readonly Dictionary<PerfectCullingCrossSceneGroup, object> _followSyncRoots = new Dictionary<PerfectCullingCrossSceneGroup, object>();
    private readonly List<Renderer> _followOrder = new List<Renderer>();
    private RetainedRefreshCursor _followRefresh;
    private bool _followArmed;
    private bool _followDirty;
    private long _followPasses;
    private long _followStarted;
    private long _followEnded;
    private long _followUnresolved;
    private long _followDisarms;
    private int _followCompactAt = 1024;
    private double _followLogNextRelease;
    private double _followLogNextResume;
    // Engine registered at least one follow lane; only then does handoff capture the follower membership index.
    private bool _followRequested;
    private bool _buildingFollowIndex;
    // Renderers mutated by a lifecycle owner this boundary are never followed, even without prior history.
    private readonly HashSet<Renderer> _followTombstones = new HashSet<Renderer>();
    private readonly Stack<List<RetainedSource>> _followListPool = new Stack<List<RetainedSource>>();
    private readonly List<RetainedSource> _followScratch = new List<RetainedSource>();
    // The engine sets this only around its explicit Hi-Z-occluded claim of a follower-hidden detail.
    private bool _claimFollowers;
    // Follow registrations the engine deferred (per-consume budget) and retries from its overflow queue; a deferred lane is never dropped.
    private long _followDeferred;
    private const int FollowerStepsPerFrame = 512;

    /// <summary>Creates the follower state of <paramref name="owner"/>.</summary>
    /// <param name="owner">The ledger the followers live in.</param>
    /// <param name="gate">The gate that supplies the prepared layout, ownership queries and logging.</param>
    internal UncertainFollowers(PcRetainedDetails owner, PcGeometryGate gate)
    {
        _owner = owner;
        _gate = gate;
    }

    #region Status and engine protocol

    /// <summary>The follower fragment of the gate status line.</summary>
    internal string Status => $"uncertain follow={(_followArmed ? "armed" : "idle")} tracked={_followOrder.Count} " +
        $"started={_followStarted} ended={_followEnded} passes={_followPasses} unresolved-revealed={_followUnresolved} capped={_followDeferred}";

    /// <summary>How many renderers the follow order currently tracks.</summary>
    internal int TrackedCount => _followOrder.Count;

    /// <summary>True when the follow order or the membership index still holds entries (topology reconciliation must clear them).</summary>
    internal bool HasOrderOrIndex => _followOrder.Count > 0 || _followHeads.Count > 0;

    /// <summary>True when the engine registered at least one follow lane.</summary>
    internal bool Requested => _followRequested;

    /// <summary>True only inside the engine's explicit Hi-Z-occluded claim bracket.</summary>
    internal bool ClaimPermitted => _claimFollowers;

    // Engine follow-lane protocol: the engine never writes these flags directly.
    internal void RequestFollowLanes() => _followRequested = true;
    internal void BeginFollowerClaim() => _claimFollowers = true;
    internal void EndFollowerClaim() => _claimFollowers = false;
    internal void DeferFollow() => _followDeferred++;

    #endregion

    #region Index capture

    /// <summary>Opens or closes the follower-index part of a membership capture.</summary>
    /// <param name="building">True while the seed traversal should record follower memberships.</param>
    internal void SetIndexCapture(bool building) => _buildingFollowIndex = building;

    /// <summary>Creates a fresh refresh cursor over the follow order.</summary>
    internal void BindRefresh() => _followRefresh = new RetainedRefreshCursor(_owner, _gate, this, _followOrder);

    internal void ClearFollowIndex()
    {
        _followHeads.Clear();
        _followNodes.Clear();
        _followSyncRoots.Clear();
    }

    // Called while the seed traversal captures membership: every CanDisable detail keeps its live bake-group
    // memberships so a later Hi-Z uncertain classification can be handed back to PC visibility.
    internal void AddFollowSource(Renderer renderer, RetainedSource source)
    {
        if (!_buildingFollowIndex || source.Group == null || ReferenceEquals(source.Component, null) || _gate.HasExternalEnabledWriter(renderer))
            return;
        _followHeads.TryGetValue(renderer, out int next);
        _followNodes.Add(new FollowNode(source.Component, source.Group, next));
        _followHeads[renderer] = _followNodes.Count;
    }

    private void AppendFollowSources(Renderer renderer, List<RetainedSource> into)
    {
        var layout = _gate.PreparedLayout;
        if (layout == null || !_followHeads.TryGetValue(renderer, out int node))
            return;
        for (; node != 0; node = _followNodes[node - 1].Next)
        {
            var item = _followNodes[node - 1];
            if (!_followSyncRoots.TryGetValue(item.Component, out var root))
            {
                root = layout.VisibilityLock.GetValue(item.Component);
                _followSyncRoots[item.Component] = root;
            }
            if (root != null)
                into.Add(new RetainedSource { Component = item.Component, Group = item.Group, SyncRoot = root });
        }
    }

    #endregion

    #region Follow lifecycle

    /// <summary>Marks a renderer mutated by a lifecycle owner: it is never followed later in this boundary.</summary>
    /// <param name="renderer">The mutated renderer.</param>
    internal void Tombstone(Renderer renderer) => _followTombstones.Add(renderer);

    // ---- Hi-Z uncertain PC details follow PC live desired visibility ----
    // The engine reports unowned CanDisable details whose Hi-Z lane is uncertain/outside. While completed matching
    // desired decode is ready the gate hides them while any bake group's completed desired decode hides them (the same
    // AND-visibility rule as retained details; switcher/cell terms stay frozen in D); otherwise they stay drawn exactly
    // as before. Visible reveals immediately; occluded follower-hidden details transfer to the engine through ClaimRetainedHidden.
    internal void FollowUncertain(Renderer renderer)
    {
        var snapshot = _gate.CurrentSnapshot;
        if (renderer == null || snapshot == null || _owner.RetentionStopped || _followHeads.Count == 0 || _followTombstones.Contains(renderer))
            return;
        if (_owner.TryGetLive(renderer, out var active) && active.Follower)
            return;
        // Engine-owned, externally hidden or inactive renderers are not drawn: nothing to hand back.
        if (!renderer.enabled || renderer.forceRenderingOff || !renderer.gameObject.activeInHierarchy || !_gate.CanDisable(renderer))
            return;
        // A detail without a live bake membership has nothing to follow; never create provenance for it.
        _followScratch.Clear();
        AppendFollowSources(renderer, _followScratch);
        if (_followScratch.Count == 0)
            return;
        bool wanted = false;
        // No state cap: follower state is keyed by renderer and only renderers with a captured bake membership
        // (followHeads) reach here, so it is bounded by the follow-eligible PC detail population.
        if (!_owner.TryGetHistory(renderer, out var state))
        {
            if (!snapshot.Renderers.TryGetValue(renderer, out var baseline))
                return;
            state = new RetainedDetail { Baseline = baseline, Follower = true };
            _owner.SetHistory(renderer, state);
        }
        // Lifecycle/ownership loss is permanent; an unclaimed startup-retained detail still belongs to startup retention.
        else if (!state.OwnEnabled || !state.OwnForced || !state.Transferred && !state.Follower)
            return;
        else if (state.Follower && state.Uncertain && !state.Transferred)
            wanted = true;
        if (ReferenceEquals(state.Sources, RetainedDetail.EmptySources))
            state.Sources = _followListPool.Count > 0 ? _followListPool.Pop() : new List<RetainedSource>(2);
        state.Sources.Clear();
        state.Sources.AddRange(_followScratch);
        _followScratch.Clear();
        state.Follower = true;
        state.Transferred = false;
        state.Uncertain = true;
        state.ExpectedEnabled = true;
        state.ExpectedForced = false;
        if (!wanted)
            _followStarted++;
        bool restart = true;
        if (!state.InFollowOrder)
        {
            _followOrder.Add(renderer);
            state.InFollowOrder = true;
            restart = _followRefresh == null || !_followRefresh.Running;
        }
        if (restart)
            _followDirty = true;
        if (_followArmed)
            _owner.SetLive(renderer, state);
    }

    // The follow request ends; counted once however it ends (claimed, revealed, relinquished or lifecycle-released).
    internal void EndWant(RetainedDetail state)
    {
        if (!state.Follower || !state.Uncertain)
            return;
        state.Uncertain = false;
        _followEnded++;
    }

    // Followers keep a pooled source list only while followed; dead/ended states return it.
    internal void RecycleSources(RetainedDetail state)
    {
        if (ReferenceEquals(state.Sources, RetainedDetail.EmptySources))
            return;
        state.Sources.Clear();
        _followListPool.Push(state.Sources);
        state.Sources = RetainedDetail.EmptySources;
    }

    // Reveal every follower, drop follower state and the membership index; history keeps exact baselines and a later
    // valid preparation (PrepareRetainedSources) re-derives the index.
    internal void ClearFollowers()
    {
        _owner.ReleaseRetainedKind(_followOrder, true);
        foreach (var renderer in _followOrder)
            if (renderer != null && _owner.TryGetHistory(renderer, out var state) && state.Follower)
            {
                state.Uncertain = false;
                state.InFollowOrder = false;
                state.Transferred = true;
                RecycleSources(state);
            }
        _followOrder.Clear();
        _followArmed = _followDirty = false;
        if (_followRefresh != null)
        {
            _followRefresh.Stop();
            _followRefresh.Invalidate();
        }
        ClearFollowIndex();
    }

    // Hi-Z decided (visible, or occluded without an engine claim): the follow ends and the engine lane owns the renderer.
    internal void EndUncertain(Renderer renderer)
    {
        if (renderer == null || !_owner.TryGetHistory(renderer, out var state) || !state.Follower || state.Transferred)
            return;
        EndWant(state);
        if (_owner.TryGetLive(renderer, out var active) && ReferenceEquals(active, state))
        {
            if (_owner.ValidateRetainedOwnership(renderer, state))
                _owner.RevealRetained(renderer, state);
            _owner.RemoveLive(renderer);
        }
        state.Transferred = true;
    }

    internal void RevealUnresolvedFollower(Renderer renderer, RetainedDetail state)
    {
        _followUnresolved++;
        if (_owner.ValidateRetainedOwnership(renderer, state))
            _owner.RevealRetained(renderer, state);
    }

    #endregion

    #region Arm, step and compact

    // Release and resume are rate limited independently so a start-up resume line never hides the first release line.
    private void FollowLog(double now, string message, bool release)
    {
        if (release)
        {
            if (now < _followLogNextRelease)
                return;
            _followLogNextRelease = now + FollowLogInterval;
        }
        else
        {
            if (now < _followLogNextResume)
                return;
            _followLogNextResume = now + FollowLogInterval;
        }
        _gate.SafeLog("PC uncertain-detail follow " + message);
    }

    internal void DisarmFollowers(double now, string reason)
    {
        if (!_followArmed)
            return;
        _followArmed = false;
        _followDisarms++;
        int released = 0;
        foreach (var renderer in _followOrder)
        {
            if (renderer == null || !_owner.TryGetLive(renderer, out var state) || !state.Follower)
                continue;
            try
            {
                if (_owner.ValidateRetainedOwnership(renderer, state))
                {
                    _owner.RevealRetained(renderer, state);
                    released++;
                }
            }
            catch (Exception error)
            {
                Log.InfoOnce("pc-follow-release", "PC uncertain-follow release threw " + error.GetType().Name +
                    "; provenance kept so Restore retries the exact baseline.");
            }
            _owner.RemoveLive(renderer);
        }
        if (released > 0)
            FollowLog(now, "released " + released + " details immediately: " + (reason ?? "desired decode readiness lost") +
                "; resumes when completed desired decode is ready", true);
    }

    internal void ArmFollowers(double now)
    {
        if (_followArmed)
            return;
        _followArmed = true;
        int armed = 0;
        foreach (var renderer in _followOrder)
        {
            if (renderer == null || !_owner.TryGetHistory(renderer, out var state) || !state.Follower || !state.Uncertain || state.Transferred ||
                !state.OwnEnabled || !state.OwnForced || _owner.IsLive(renderer))
                continue;
            // Hidden by the engine or an external owner while disarmed: not ours to follow.
            if (!renderer.enabled || renderer.forceRenderingOff)
                continue;
            state.ExpectedEnabled = true;
            state.ExpectedForced = false;
            _owner.AddLive(renderer, state);
            armed++;
        }
        _followDirty = true;
        if (armed > 0)
            FollowLog(now, "resumed for " + armed + " details", false);
    }

    internal void StepFollowers(long generation)
    {
        if (!_followArmed || _followRefresh == null || _followOrder.Count == 0)
            return;
        if (!_followRefresh.Running)
        {
            if (generation == _followRefresh.PassGeneration && !_followDirty)
                return;
            _followDirty = false;
            CompactFollowOrder();
            _followRefresh.BeginPass(generation);
        }
        _followRefresh.ObserveGeneration(generation);
        for (int step = 0; step < FollowerStepsPerFrame; step++)
            if (!_followRefresh.MoveNext())
            {
                if (!_followRefresh.Interrupted)
                    _followPasses++;
                break;
            }
    }

    // Drop entries that no longer want following; their history stays for exact exit restoration.
    private void CompactFollowOrder()
    {
        if (_followOrder.Count < _followCompactAt)
            return;
        int kept = 0;
        RetainedDetail state;
        for (int i = 0; i < _followOrder.Count; i++)
        {
            var renderer = _followOrder[i];
            if (renderer != null && _owner.TryGetHistory(renderer, out state))
            {
                if (state.Follower && state.Uncertain && !state.Transferred && state.OwnEnabled && state.OwnForced)
                {
                    _followOrder[kept++] = renderer;
                    continue;
                }
                state.InFollowOrder = false;
            }
        }
        _followOrder.RemoveRange(kept, _followOrder.Count - kept);
        _followCompactAt = Math.Max(1024, kept * 2);
    }

    #endregion

    #region Interruption and reset

    /// <summary>Aborts the in-progress follower pass (readiness lost); its partial state and pass generation are cleared.</summary>
    internal void AbortRefresh() => _followRefresh?.Abort();

    /// <summary>Stops follower refresh and disarms without releasing anything (fail-open prelude; the caller releases through <see cref="ClearFollowers"/>).</summary>
    internal void Halt()
    {
        if (_followRefresh != null)
            _followRefresh.Stop();
        _followArmed = false;
    }

    /// <summary>Clears the per-boundary follower state; the registration flag and counters survive until <see cref="ResetCounters"/>.</summary>
    internal void ClearBoundary()
    {
        _followOrder.Clear();
        _followRefresh = null;
        _followArmed = _followDirty = false;
        _followCompactAt = 1024;
        _claimFollowers = false;
        _followTombstones.Clear();
        _followListPool.Clear();
        ClearFollowIndex();
    }

    /// <summary>Resets the follow counters and log throttles for a new boundary.</summary>
    internal void ResetCounters()
    {
        _followPasses = _followStarted = _followEnded = _followUnresolved = _followDisarms = 0;
        _followDeferred = 0;
        _followLogNextRelease = _followLogNextResume = 0;
    }

    #endregion
}
