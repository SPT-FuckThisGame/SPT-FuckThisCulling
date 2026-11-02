using System;
using System.Collections;
using System.Collections.Generic;
using FuckThisCulling.Diagnostics;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;

namespace FuckThisCulling.PerfectCulling;

internal sealed class PcRetainedDetails
{
    // Membership is captured once at handoff, through the same traversal as the seed.
    // Runtime refresh visits only retained/followed memberships; it never scans the registry/topology.
    internal struct RetainedSource
    {
        internal PerfectCullingCrossSceneGroup Component;
        internal PerfectCullingBakeGroup Group;
        internal ScreenDistanceSwitcher Switcher;
        internal AutocullLODGroupCell Cell;
        internal object SyncRoot;
    }
    internal sealed class RetainedDetail
    {
        internal PcGeometryGate.Flags Baseline;
        internal bool Transferred;
        internal bool ExpectedEnabled;
        internal bool ExpectedForced;
        internal bool OwnEnabled = true;
        internal bool OwnForced = true;
        // Uncertain follower: Hi-Z reported uncertain/outside for an unowned PC detail, so live bake-group
        // desired visibility decides it. Uncertain is the engine's current request; Transferred means the engine owns it.
        internal bool Follower;
        internal bool Uncertain;
        internal bool InFollowOrder;
        internal List<RetainedSource> Sources = EmptySources;
    }
    private readonly PcGeometryGate _gate;
    // retainedDetails holds every renderer the gate currently controls: startup-retained and followed details.
    private readonly Dictionary<Renderer, RetainedDetail> _retainedDetails = new Dictionary<Renderer, RetainedDetail>();
    // Keep restoration provenance after fail-open, relinquishment and engine transfer.
    private readonly Dictionary<Renderer, RetainedDetail> _retainedHistory = new Dictionary<Renderer, RetainedDetail>();
    private readonly List<Renderer> _retainedOrder = new List<Renderer>();
    private readonly List<Renderer> _retainedMutationRenderers = new List<Renderer>();
    private readonly List<Renderer> _retainedRearmBuffer = new List<Renderer>();
    private readonly List<RetainedSource> _followScratch = new List<RetainedSource>();
    // retainedStopped is permanent for this D boundary; retainedSuspended is a readiness fail-open that resumes.
    private bool _buildingRetainedSources;
    private bool _retainedStopped;
    private bool _retainedSuspended;
    private bool _retainedHasStartup;
    private RetainedRefreshCursor _retainedRefresh;
    private long _retainedGeneration = -1;
    private long _retainedRearmGeneration = -1;
    private long _retainedRefreshPasses;
    private long _retainedReveals;
    private long _retainedRehides;
    private long _retainedVetoOnlyReveals;
    private long _retainedResumptions;
    private Func<PerfectCullingCrossSceneGroup, int> _retainedGroupCounter;
    private double _retainedNotReadySince = double.NaN;
    private string _retainedFailure;
    private const int RetainedStepsPerFrame = 64;
    // Release and resume follow log lines are each limited to one per interval (seconds).
    private const double FollowLogInterval = 5d;
    // Uncertain followers: bounded state, paced evaluation and a small per-frame step budget.
    private struct FollowNode
    {
        internal PerfectCullingCrossSceneGroup Component;
        internal PerfectCullingBakeGroup Group;
        internal int Next;
    }
    private readonly Dictionary<Renderer, int> _followHeads = new Dictionary<Renderer, int>();
    private readonly List<FollowNode> _followNodes = new List<FollowNode>();
    private readonly Dictionary<PerfectCullingCrossSceneGroup, object> _followSyncRoots = new Dictionary<PerfectCullingCrossSceneGroup, object>();
    private readonly List<Renderer> _followOrder = new List<Renderer>();
    private RetainedRefreshCursor _followRefresh;
    private bool _followArmed;
    private bool _followDirty;
    private long _followGeneration = -1;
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
    private bool _membershipUndecoded;
    private bool _buildingFollowIndex;
    // Renderers mutated by a lifecycle owner this boundary are never followed, even without prior history.
    private readonly HashSet<Renderer> _followTombstones = new HashSet<Renderer>();
    private readonly Stack<List<RetainedSource>> _followListPool = new Stack<List<RetainedSource>>();
    private static readonly List<RetainedSource> EmptySources = new List<RetainedSource>();
    // The engine sets this only around its explicit Hi-Z-occluded claim of a follower-hidden detail.
    private bool _claimFollowers;
    // Follow registrations the engine deferred (per-consume budget) and retries from its overflow queue; a deferred lane is never dropped.
    private long _followDeferred;
    private const int FollowerStepsPerFrame = 512;
    internal string RetainedStatus => $"; retained={_retainedDetails.Count}, retained passes={_retainedRefreshPasses}, reveals={_retainedReveals}, " +
        $"re-hides={_retainedRehides}, veto-only revealed {_retainedVetoOnlyReveals}, fail-open={_retainedFailure ?? "none"}, " +
        $"resumed={_retainedResumptions}, uncertain follow={(_followArmed ? "armed" : "idle")} tracked={_followOrder.Count} " +
        $"started={_followStarted} ended={_followEnded} passes={_followPasses} unresolved-revealed={_followUnresolved} capped={_followDeferred}";

    internal PcRetainedDetails(PcGeometryGate gate)
    {
        _gate = gate;
    }

    // Engine follow-lane protocol: the engine never writes these flags directly.
    internal void RequestFollowLanes() => _followRequested = true;
    internal void BeginFollowerClaim() => _claimFollowers = true;
    internal void EndFollowerClaim() => _claimFollowers = false;
    internal void DeferFollow() => _followDeferred++;

    // Membership capture hooks of the gate's desired-visibility traversal.
    internal bool BuildingSources => _buildingRetainedSources;
    internal void MarkMembershipUndecoded() => _membershipUndecoded = true;
    internal void AddMembershipSource(Renderer renderer, RetainedSource source)
    {
        if (_retainedDetails.TryGetValue(renderer, out var retained))
            retained.Sources.Add(source);
        AddFollowSource(renderer, source);
    }

    internal RetainedDetail History(Renderer renderer)
    {
        _retainedHistory.TryGetValue(renderer, out var retained);
        return retained;
    }

    // Startup retention (active or suspended) stops for this boundary; followers only lose their stale index:
    // they are revealed and a later valid preparation re-derives the membership.
    internal void ReleaseForTopologyReconciliation()
    {
        if (_retainedSuspended || AnyStartupActive())
            FailOpenRetained("PC topology reconciliation");
        else if (_followOrder.Count > 0 || _followHeads.Count > 0 || _retainedDetails.Count > 0)
            ClearFollowers();
    }

    internal void RetainDetail(Renderer renderer)
    {
        if (_retainedStopped || _retainedDetails.ContainsKey(renderer))
            return;
        var snapshot = _gate.CurrentSnapshot;
        if (snapshot == null || !snapshot.Renderers.TryGetValue(renderer, out var baseline))
            throw new InvalidOperationException("Retained PC detail has no captured baseline");
        // Mirror the seed: applied-hidden baselines are restored verbatim; a desired-only (visible baseline) seed is
        // enabled=false/unforced for CanDisable details and force-off/enabled otherwise.
        bool desiredOnly = baseline.Enabled && !baseline.Forced;
        bool viaEnabled = desiredOnly && _gate.CanDisable(renderer);
        var state = new RetainedDetail
        {
            Baseline = baseline,
            ExpectedEnabled = baseline.Enabled && !viaEnabled,
            Sources = new List<RetainedSource>(),
            ExpectedForced = desiredOnly ? !viaEnabled : baseline.Forced
        };
        _retainedDetails.Add(renderer, state);
        _retainedHistory[renderer] = state;
        _retainedOrder.Add(renderer);
        _retainedHasStartup = true;
        _gate.RecordHandoffOutcome(renderer, "retained");
        ValidateRetainedOwnership(renderer, state);
        NotifyDetailHidden(renderer);
    }

    private void ClearFollowIndex()
    {
        _followHeads.Clear();
        _followNodes.Clear();
        _followSyncRoots.Clear();
    }

    // Called while the seed traversal captures membership: every CanDisable detail keeps its live bake-group
    // memberships so a later Hi-Z uncertain classification can be handed back to PC visibility.
    private void AddFollowSource(Renderer renderer, RetainedSource source)
    {
        if (!_buildingFollowIndex || source.Group == null || ReferenceEquals(source.Component, null) || _gate.HasExternalEnabledWriter(renderer))
            return;
        _followHeads.TryGetValue(renderer, out int next);
        _followNodes.Add(new FollowNode { Component = source.Component, Group = source.Group, Next = next });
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

    internal void PrepareRetainedSources()
    {
        if (_retainedStopped)
            return;
        bool hasRetained = _retainedDetails.Count > 0;
        var layout = _gate.PreparedLayout;
        var components = _gate.PreparedComponents;
        // The follower index is only captured when the engine registered follow lanes and a desired seed exists.
        bool wantFollow = _followRequested && _gate.UseDesiredSeed && layout != null && components != null && components.Length > 0;
        if (!hasRetained && !wantFollow)
            return;
        try
        {
            // Compiled once per Layout: reflection would box an Int32 per source step.
            _retainedGroupCounter = layout.GroupCounterAccessor;
            foreach (var state in _retainedDetails.Values)
                if (!state.Follower)
                    state.Sources.Clear();
            ClearFollowers();
            _membershipUndecoded = false;
            _buildingFollowIndex = wantFollow;
            _buildingRetainedSources = true;
            // Membership-only: the seed's desired map and counters are not rewritten.
            _gate.CaptureDesiredVisibility(components, _gate.PreparedSwitchers, layout);
            if (_membershipUndecoded)
            {
                if (hasRetained)
                    FailOpenRetained("cross-scene group has no matching completed decode");
                else
                    ClearFollowIndex();
                return;
            }
            foreach (var state in _retainedDetails.Values)
            {
                // Static switcher/cell writers are suppressed in D; their handoff vetoes cannot
                // supply live visibility. Preserve all-source AND only for the initial seed.
                state.Sources.RemoveAll(source => ReferenceEquals(source.Component, null));
                for (int i = 0; i < state.Sources.Count; i++)
                {
                    var source = state.Sources[i];
                    source.SyncRoot = layout.VisibilityLock.GetValue(source.Component);
                    state.Sources[i] = source;
                }
            }
            ReleaseVetoOnlyRetained();
            _retainedRefresh = new RetainedRefreshCursor(this, _retainedOrder, false);
            _followRefresh = new RetainedRefreshCursor(this, _followOrder, true);
            // Also correct stale applied-hidden flags on the first paced pass.
            _retainedGeneration = -1;
            _followGeneration = -1;
        }
        catch (Exception error)
        {
            FailOpenRetained("membership capture: " + error.GetType().Name + ": " + error.Message);
        }
        finally
        {
            _buildingRetainedSources = false;
            _buildingFollowIndex = false;
        }
    }

    private void ReleaseVetoOnlyRetained()
    {
        foreach (var renderer in _retainedOrder)
        {
            if (renderer == null || !_retainedDetails.TryGetValue(renderer, out var state) || state.Sources.Count != 0)
                continue;
            if (ValidateRetainedOwnership(renderer, state))
            {
                RevealRetained(renderer, state);
                _retainedVetoOnlyReveals++;
                _gate.RecordHandoffOutcome(renderer, "veto-only-revealed");
            }
            _retainedDetails.Remove(renderer);
        }
    }

    internal bool ValidateRetainedOwnership(Renderer renderer, RetainedDetail state)
    {
        if (renderer == null)
        {
            _retainedDetails.Remove(renderer);
            return false;
        }
        bool changed = false;
        if (state.OwnEnabled && renderer.enabled != state.ExpectedEnabled)
        {
            state.OwnEnabled = false;
            changed = true;
        }
        if (state.OwnForced && renderer.forceRenderingOff != state.ExpectedForced)
        {
            state.OwnForced = false;
            changed = true;
        }
        if (!changed)
            return true;
        // Relinquish the changed property, and release only the other flag still ours.
        RevealRetained(renderer, state);
        _gate.RecordHandoffOutcome(renderer, "released");
        if (state.Follower)
        {
            EndWant(state);
            RecycleSources(state);
        }
        _retainedDetails.Remove(renderer);
        return false;
    }

    private void RevealRetained(Renderer renderer, RetainedDetail state)
    {
        // Single choke point of every retained/follower exit (reveal, relinquish, fail-open, suspension, lifecycle release, end of follow):
        // the engine re-enables a disabled LODGroup first, before any flag below makes the member drawable.
        _gate.HoldObserver?.DetailDrawable(renderer);
        bool hidden = !renderer.enabled || renderer.forceRenderingOff;
        if (state.OwnForced && renderer.forceRenderingOff)
        {
            renderer.forceRenderingOff = false;
            NativeWriteTrace.Record(renderer, NativeWriteTrace.ForceRenderingOff, 0);
            state.ExpectedForced = false;
        }
        if (state.OwnEnabled && !renderer.enabled)
        {
            renderer.enabled = true;
            NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, 1);
            state.ExpectedEnabled = true;
        }
        if (hidden && renderer.enabled && !renderer.forceRenderingOff)
            _retainedReveals++;
    }

    internal void ApplyRetainedVisibility(Renderer renderer, bool visible)
    {
        if (!_retainedDetails.TryGetValue(renderer, out var state) || !ValidateRetainedOwnership(renderer, state))
            return;
        if (visible)
        {
            RevealRetained(renderer, state);
            return;
        }
        // PC detail MeshRenderers hide through enabled=false exactly like PC's own PerfectCullingBakeGroup.Toggle; Unity LOD
        // selection is unaffected (the original "never write enabled" concern covered LODGroup.enabled, not renderers).
        // Renderers with other enabled writers (CanDisable=false) keep forceRenderingOff. Already-hidden renderers are untouched.
        if (!renderer.enabled || renderer.forceRenderingOff)
            return;
        if (state.OwnEnabled && _gate.CanDisable(renderer))
        {
            renderer.enabled = false;
            NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, 0);
            state.ExpectedEnabled = false;
            _retainedRehides++;
            _gate.HoldObserver?.DetailHidden(renderer);
        }
        else if (state.OwnForced)
        {
            renderer.forceRenderingOff = true;
            NativeWriteTrace.Record(renderer, NativeWriteTrace.ForceRenderingOff, 1);
            state.ExpectedForced = true;
            _retainedRehides++;
            _gate.HoldObserver?.DetailHidden(renderer);
        }
    }

    // True while the gate holds this renderer in a way the off-screen behind path must not take over: startup-retained
    // (seed baseline accounting, suspend/resume semantics), or an uncertain follower that is currently HIDDEN by PC desired
    // visibility (it needs nothing). A follower that leaves the renderer drawn is releasable (TryReleaseDrawnFollower).
    internal bool ControlsDetail(Renderer renderer)
    {
        if (renderer == null)
            return false;
        bool hidden = !renderer.enabled || renderer.forceRenderingOff;
        if (_retainedDetails.TryGetValue(renderer, out var active))
            return !active.Follower || hidden;
        return hidden && _retainedHistory.TryGetValue(renderer, out var state) && state.Follower && state.Uncertain && !state.Transferred;
    }
    // Hands a DRAWN uncertain follower to the engine: the follow request ends exactly as for a Hi-Z decision (EndUncertain: no flag
    // written while drawn, baseline untouched, state Transferred, removed from the live set), so the engine's Hide is the only owner.
    // The engine hands the renderer back through FollowUncertain after its restore. False for hidden, startup or unfollowed renderers.
    internal bool TryReleaseDrawnFollower(Renderer renderer)
    {
        if (renderer == null || !renderer.enabled || renderer.forceRenderingOff)
            return false;
        if (!_retainedHistory.TryGetValue(renderer, out var state) || !state.Follower || !state.Uncertain || state.Transferred)
            return false;
        if (_retainedDetails.TryGetValue(renderer, out var active) && !active.Follower)
            return false;
        EndUncertain(renderer);
        return state.Transferred;
    }
    internal bool HasRetainedHidden(Renderer renderer)
    {
        return renderer != null && _retainedDetails.TryGetValue(renderer, out var state) &&
            ValidateRetainedOwnership(renderer, state) && (!renderer.enabled || renderer.forceRenderingOff);
    }
    // O(1): the gate's own live hide of this detail is still in place: a startup-retained detail or uncertain follower whose flag the gate
    // wrote and still owns, or a PC proxy the handoff suppressed with enabled=false for the whole D boundary. Pure query: never
    // validates, relinquishes or writes.
    internal bool HidesDetail(Renderer renderer)
    {
        if (renderer == null)
            return false;
        if (!_retainedDetails.TryGetValue(renderer, out var state))
            return _gate.CurrentSnapshot != null && !renderer.enabled && _gate.Proxies.Contains(renderer);
        return state.OwnEnabled && !state.ExpectedEnabled && !renderer.enabled || state.OwnForced && state.ExpectedForced && renderer.forceRenderingOff;
    }
    private void NotifyDetailHidden(Renderer renderer)
    {
        var observer = _gate.HoldObserver;
        if (observer != null && HidesDetail(renderer))
            observer.DetailHidden(renderer);
    }
    internal bool ClaimRetainedHidden(Renderer renderer)
    {
        if (!HasRetainedHidden(renderer))
            return false;
        var state = _retainedDetails[renderer];
        // A follower-hidden detail transfers to the engine only through its explicit Hi-Z-occluded claim;
        // ordinary revalidation must not turn an uncertain follow into engine ownership.
        if (state.Follower && !_claimFollowers)
            return false;
        // Startup ownership restores to visible before the gate's native baseline restore.
        // After transfer only the engine writes; our history is used exclusively on exit.
        state.ExpectedEnabled = true;
        state.ExpectedForced = false;
        state.Transferred = true;
        if (state.Follower)
            EndWant(state);
        _retainedDetails.Remove(renderer);
        _gate.RecordHandoffOutcome(renderer, "claimed");
        return true;
    }
    internal void ReleaseRetainedVisible(Renderer renderer)
    {
        if (renderer == null)
            return;
        if (_retainedDetails.TryGetValue(renderer, out var state))
        {
            // A follower stays followed: its Hi-Z lane reports the transitions that end it.
            if (state.Follower)
                return;
            if (ValidateRetainedOwnership(renderer, state) && renderer.enabled && !renderer.forceRenderingOff)
            {
                state.Transferred = true;
                _retainedDetails.Remove(renderer);
                _gate.RecordHandoffOutcome(renderer, "released");
            }
            return;
        }
        // While retention is suspended its details are drawn; an eligible Hi-Z entry adopts them so resumption skips them.
        if (_retainedSuspended && _retainedHistory.TryGetValue(renderer, out state) && !state.Follower && !state.Transferred && state.OwnEnabled && state.OwnForced &&
            renderer.enabled && !renderer.forceRenderingOff && renderer.enabled == state.ExpectedEnabled && renderer.forceRenderingOff == state.ExpectedForced)
        {
            state.Transferred = true;
            _gate.RecordHandoffOutcome(renderer, "released");
        }
    }

    internal void RelinquishRetainedStartupFlags(Renderer renderer, bool enabled, bool forced)
    {
        if (renderer == null || !_retainedHistory.TryGetValue(renderer, out var state) || !state.Transferred)
            return;
        if (enabled)
            state.OwnEnabled = false;
        if (forced)
            state.OwnForced = false;
    }

    internal void ReleaseRetainedForMutation(Renderer renderer)
    {
        _gate.RecordHandoffOutcome(renderer, "released");
        if (renderer == null)
            return;
        // Tombstone even without history: a mutated renderer must never be followed later in this boundary.
        if (_gate.IsPcDetail(renderer))
            _followTombstones.Add(renderer);
        if (!_retainedHistory.TryGetValue(renderer, out var state))
            return;
        if (!state.Transferred && ValidateRetainedOwnership(renderer, state))
            RevealRetained(renderer, state);
        _retainedDetails.Remove(renderer);
        // The native lifecycle is now authoritative, including future exit flags.
        // Keeping the old PC baseline would re-hide picked-up/player-owned geometry.
        state.Transferred = true;
        state.OwnEnabled = state.OwnForced = false;
        if (state.Follower)
        {
            EndWant(state);
            RecycleSources(state);
        }
    }

    internal void ReleaseRetainedOwner(Component owner)
    {
        if (owner == null || _retainedHistory.Count == 0)
            return;
        // Include omitted/unregistered descendants, not just engine registry entries.
        // This is an affected-owner mutation walk, never a per-frame retained/registry scan.
        try
        {
            owner.GetComponentsInChildren<Renderer>(true, _retainedMutationRenderers);
            foreach (var renderer in _retainedMutationRenderers)
                ReleaseRetainedForMutation(renderer);
        }
        finally
        {
            _retainedMutationRenderers.Clear();
        }
    }

    internal bool RevealRetainedHistory(Renderer renderer)
    {
        if (!_retainedHistory.TryGetValue(renderer, out var state))
            return false;
        if (ValidateRetainedOwnership(renderer, state))
            RevealRetained(renderer, state);
        return true;
    }

    // One reusable cursor per order list (startup-retained, uncertain-followed); claims remove dictionary entries
    // without invalidating this stable list. Each step reads one source (or retires one empty/dead detail). The last AND
    // source applies its decision in the SAME step, never through a budgeted reveal queue.
    private sealed class RetainedRefreshCursor : IEnumerator
    {
        private readonly PcRetainedDetails _owner;
        private readonly List<Renderer> _order;
        private readonly bool _followers;
        private int _index;
        private int _sourceIndex;
        private long _readGeneration = -1;
        private bool _visible = true;
        internal bool Running;
        internal bool Interrupted;
        internal RetainedRefreshCursor(PcRetainedDetails owner, List<Renderer> order, bool followers)
        {
            _owner = owner;
            _order = order;
            _followers = followers;
        }

        public object Current => null;

        public void Reset()
        {
            _index = _sourceIndex = 0;
            _visible = true;
            Running = true;
            Interrupted = false;
            _readGeneration = -1;
        }

        internal void Abort()
        {
            _index = _sourceIndex = 0;
            _visible = true;
            _readGeneration = -1;
            Running = false;
            Interrupted = true;
            if (_followers)
                _owner._followGeneration = -1;
            else
                _owner._retainedGeneration = -1;
        }
        internal void ObserveGeneration(long generation)
        {
            if (generation == _readGeneration)
                return;
            _readGeneration = generation;
            _index = _sourceIndex = 0;
            _visible = true;
        }
        public bool MoveNext()
        {
            if (_index >= _order.Count)
            {
                Running = false;
                return false;
            }
            var renderer = _order[_index];
            RetainedDetail state = null;
            if (renderer == null || !_owner._retainedDetails.TryGetValue(renderer, out state))
            {
                _owner._retainedDetails.Remove(renderer);
                _index++;
                _sourceIndex = 0;
                _visible = true;
                return true;
            }
            // The other cursor owns the other kind; one renderer can sit in both orders over time.
            if (state.Follower != _followers)
            {
                _index++;
                _sourceIndex = 0;
                _visible = true;
                return true;
            }
            if (_sourceIndex < state.Sources.Count)
            {
                var source = state.Sources[_sourceIndex];
                if (!PcGeometryGate.TryGroupVisible(source.Component, source.Group, source.SyncRoot, _owner._retainedGroupCounter, "retained", out bool sourceVisible))
                {
                    // An undecoded group leaves one followed detail undecidable: fail it open, keep the pass going.
                    if (_followers)
                    {
                        _owner.RevealUnresolvedFollower(renderer, state);
                        _index++;
                        _sourceIndex = 0;
                        _visible = true;
                        return true;
                    }
                    Abort();
                    return false;
                }
                _visible &= sourceVisible;
                _sourceIndex++;
            }
            if (_sourceIndex == state.Sources.Count)
            {
                // A decoder can finish between source reads (including on a worker).
                // Never combine different generations into a supposedly visible AND.
                if (_owner._gate.DecodeCamera != null)
                {
                    bool ready = PcDecodeObserver.DesiredReady(out long current, out _, out _);
                    if (!ready || current != _readGeneration)
                    {
                        Abort();
                        return false;
                    }
                }
                _owner.ApplyRetainedVisibility(renderer, _visible);
                _index++;
                _sourceIndex = 0;
                _visible = true;
            }
            return true;
        }
    }

    internal void CheckRetainedCamera(Camera camera)
    {
        if ((_retainedDetails.Count > 0 || _followOrder.Count > 0 || _retainedSuspended) && (camera == null || !ReferenceEquals(camera, _gate.DecodeCamera)))
            FailOpenRetained("gameplay camera observer lost or replaced");
    }

    internal void UpdateRetainedDetails(double now)
    {
        if (_gate.CurrentSnapshot == null || _retainedStopped)
            return;
        if (_retainedDetails.Count == 0 && !_retainedSuspended && _followOrder.Count == 0)
            return;
        try
        {
            if (_gate.DecodeCamera == null)
            {
                FailOpenRetained("gameplay camera lost");
                return;
            }
            if (!_gate.TopologyValid)
            {
                FailOpenRetained("PC topology changed");
                return;
            }
            if (!PcDecodeObserver.DesiredReady(out long generation, out _, out string reason))
            {
                _retainedRefresh?.Abort();
                _followRefresh?.Abort();
                // Uncertain follows never outlive their decode: reveal immediately, resume when ready again.
                DisarmFollowers(now, reason);
                RetainedReadinessLost(now, reason);
                return;
            }
            if (_retainedSuspended)
                TryRearmRetained(generation);
            ArmFollowers(now);
            bool startupHealthy = StepStartupRetained(now, generation);
            if (startupHealthy)
                StepFollowers(generation);
        }
        catch (Exception error)
        {
            FailOpenRetained(error.GetType().Name + ": " + error.Message);
        }
    }

    // Returns false when the startup pass was interrupted (readiness handling already ran).
    private bool StepStartupRetained(double now, long generation)
    {
        if (_retainedRefresh == null)
            return true;
        if (!_retainedRefresh.Running)
        {
            if (generation == _retainedGeneration)
                return true;
            _retainedGeneration = generation;
            _retainedRefresh.Reset();
        }
        _retainedRefresh.ObserveGeneration(generation);
        // Exactly one fixed budget, even after a hitch or several completed generations.
        for (int step = 0; step < RetainedStepsPerFrame; step++)
            if (!_retainedRefresh.MoveNext())
            {
                if (_retainedRefresh.Interrupted)
                {
                    PcDecodeObserver.DesiredReady(out _, out _, out string interruptedReason);
                    RetainedReadinessLost(now, interruptedReason);
                    return false;
                }
                _retainedRefreshPasses++;
                break;
            }
        _retainedNotReadySince = double.NaN;
        return true;
    }

    private void RetainedReadinessLost(double now, string reason)
    {
        if (_retainedSuspended || !AnyStartupActive())
            return;
        if (double.IsNaN(_retainedNotReadySince))
            _retainedNotReadySince = now;
        if ((reason != null && reason.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0) || now - _retainedNotReadySince >= PcGeometryGate.ReadinessTimeout)
            SuspendRetained(reason ?? "desired decode readiness timed out");
    }

    private bool AnyStartupActive()
    {
        if (!_retainedHasStartup)
            return false;
        foreach (var state in _retainedDetails.Values)
            if (!state.Follower)
                return true;
        _retainedHasStartup = false;
        return false;
    }

    private void ReleaseRetainedKind(List<Renderer> order, bool followers)
    {
        foreach (var renderer in order)
        {
            if (renderer == null || !_retainedDetails.TryGetValue(renderer, out var state) || state.Follower != followers)
                continue;
            try
            {
                // Validate without mutating enumeration; stable order permits relinquishment.
                if (ValidateRetainedOwnership(renderer, state))
                {
                    RevealRetained(renderer, state);
                    _gate.RecordHandoffOutcome(renderer, "released");
                }
            }
            catch (Exception error)
            {
                Log.InfoOnce("pc-retained-release", "PC retained release threw " + error.GetType().Name +
                    "; provenance kept so Restore retries the exact baseline.");
            }
            _retainedDetails.Remove(renderer);
        }
    }

    // Readiness fail-open: release every startup retained hide (exact baselines stay in history) but remain
    // resumable. Camera loss, topology change and real refresh errors still stop retention (FailOpenRetained).
    private void SuspendRetained(string reason)
    {
        if (_retainedStopped || _retainedSuspended)
            return;
        _retainedSuspended = true;
        _retainedFailure = reason;
        _retainedRearmGeneration = -1;
        _retainedNotReadySince = double.NaN;
        if (_retainedRefresh != null)
            _retainedRefresh.Running = false;
        ReleaseRetainedKind(_retainedOrder, false);
        _retainedHasStartup = false;
        _gate.SafeLog("PC retained details failed open: " + reason + "; all retained hides released, retention suspended until completed desired decode is ready again");
    }

    // Re-derive the still-unclaimed bake-backed set once per completed decode: same eligibility as the original
    // retention, minus Hi-Z claims, lifecycle releases and renderers another owner wrote while suspended.
    private void TryRearmRetained(long generation)
    {
        if (generation == _retainedRearmGeneration)
            return;
        _retainedRearmGeneration = generation;
        var candidates = _retainedRearmBuffer;
        candidates.Clear();
        foreach (var renderer in _retainedOrder)
        {
            if (renderer == null || !_retainedHistory.TryGetValue(renderer, out var state) || state.Follower || state.Transferred || !state.OwnEnabled || !state.OwnForced ||
                state.Sources.Count == 0 || _retainedDetails.ContainsKey(renderer))
                continue;
            // A mismatch means the engine or another owner wrote the renderer after fail-open: not ours to re-hide.
            if (renderer.enabled != state.ExpectedEnabled || renderer.forceRenderingOff != state.ExpectedForced)
                continue;
            foreach (var source in state.Sources)
                if (!PcGeometryGate.TryGroupVisible(source.Component, source.Group, source.SyncRoot, _retainedGroupCounter, "retained", out _))
                {
                    candidates.Clear();
                    return;
                }
            candidates.Add(renderer);
        }
        // The whole membership read must belong to one completed decode.
        if (!PcDecodeObserver.DesiredReady(out long confirmed, out _, out _) || confirmed != generation)
        {
            candidates.Clear();
            _retainedRearmGeneration = -1;
            return;
        }
        int count = candidates.Count;
        foreach (var renderer in candidates)
        {
            _retainedDetails.Add(renderer, _retainedHistory[renderer]);
            _gate.RecordHandoffOutcome(renderer, "retained");
            NotifyDetailHidden(renderer);
        }
        candidates.Clear();
        _retainedSuspended = false;
        _retainedNotReadySince = double.NaN;
        if (count == 0)
            return;
        string previous = _retainedFailure;
        _retainedHasStartup = true;
        _retainedFailure = null;
        _retainedResumptions++;
        // Paced live bake-group refresh re-hides at the normal 64-step frame budget; nothing is hidden here.
        _retainedGeneration = -1;
        _gate.SafeLog("PC retained details resumed: " + count + " unclaimed bake-backed details re-armed at decode generation " + generation +
            " after readiness loss (" + previous + ")");
    }

    internal void FailOpenRetained(string reason)
    {
        if (_retainedStopped)
            return;
        _retainedStopped = true;
        _retainedFailure = reason;
        _retainedSuspended = false;
        if (_retainedRefresh != null)
            _retainedRefresh.Running = false;
        if (_followRefresh != null)
            _followRefresh.Running = false;
        _followArmed = false;
        ReleaseRetainedKind(_retainedOrder, false);
        ClearFollowers();
        _retainedDetails.Clear();
        _gate.SafeLog("PC retained details failed open: " + reason + "; all retained hides released, retention stopped");
    }

    // ---- Hi-Z uncertain PC details follow PC live desired visibility ----
    // The engine reports unowned CanDisable details whose Hi-Z lane is uncertain/outside. While completed matching
    // desired decode is ready the gate hides them while any bake group's completed desired decode hides them (the same
    // AND-visibility rule as retained details; switcher/cell terms stay frozen in D); otherwise they stay drawn exactly
    // as before. Visible reveals immediately; occluded follower-hidden details transfer to the engine through ClaimRetainedHidden.
    internal void FollowUncertain(Renderer renderer)
    {
        var snapshot = _gate.CurrentSnapshot;
        if (renderer == null || snapshot == null || _retainedStopped || _followHeads.Count == 0 || _followTombstones.Contains(renderer))
            return;
        if (_retainedDetails.TryGetValue(renderer, out var active) && active.Follower)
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
        if (!_retainedHistory.TryGetValue(renderer, out var state))
        {
            if (!snapshot.Renderers.TryGetValue(renderer, out var baseline))
                return;
            state = new RetainedDetail { Baseline = baseline, Follower = true };
            _retainedHistory[renderer] = state;
        }
        // Lifecycle/ownership loss is permanent; an unclaimed startup-retained detail still belongs to startup retention.
        else if (!state.OwnEnabled || !state.OwnForced || !state.Transferred && !state.Follower)
            return;
        else if (state.Follower && state.Uncertain && !state.Transferred)
            wanted = true;
        if (ReferenceEquals(state.Sources, EmptySources))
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
            _retainedDetails[renderer] = state;
    }

    // The follow request ends; counted once however it ends (claimed, revealed, relinquished or lifecycle-released).
    private void EndWant(RetainedDetail state)
    {
        if (!state.Follower || !state.Uncertain)
            return;
        state.Uncertain = false;
        _followEnded++;
    }

    // Followers keep a pooled source list only while followed; dead/ended states return it.
    private void RecycleSources(RetainedDetail state)
    {
        if (ReferenceEquals(state.Sources, EmptySources))
            return;
        state.Sources.Clear();
        _followListPool.Push(state.Sources);
        state.Sources = EmptySources;
    }

    // Reveal every follower, drop follower state and the membership index; history keeps exact baselines and a later
    // valid preparation (PrepareRetainedSources) re-derives the index.
    private void ClearFollowers()
    {
        ReleaseRetainedKind(_followOrder, true);
        foreach (var renderer in _followOrder)
            if (renderer != null && _retainedHistory.TryGetValue(renderer, out var state) && state.Follower)
            {
                state.Uncertain = false;
                state.InFollowOrder = false;
                state.Transferred = true;
                RecycleSources(state);
            }
        _followOrder.Clear();
        _followArmed = _followDirty = false;
        _followGeneration = -1;
        if (_followRefresh != null)
            _followRefresh.Running = false;
        ClearFollowIndex();
    }

    // Hi-Z decided (visible, or occluded without an engine claim): the follow ends and the engine lane owns the renderer.
    internal void EndUncertain(Renderer renderer)
    {
        if (renderer == null || !_retainedHistory.TryGetValue(renderer, out var state) || !state.Follower || state.Transferred)
            return;
        EndWant(state);
        if (_retainedDetails.TryGetValue(renderer, out var active) && ReferenceEquals(active, state))
        {
            if (ValidateRetainedOwnership(renderer, state))
                RevealRetained(renderer, state);
            _retainedDetails.Remove(renderer);
        }
        state.Transferred = true;
    }

    private void RevealUnresolvedFollower(Renderer renderer, RetainedDetail state)
    {
        _followUnresolved++;
        if (ValidateRetainedOwnership(renderer, state))
            RevealRetained(renderer, state);
    }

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

    private void DisarmFollowers(double now, string reason)
    {
        if (!_followArmed)
            return;
        _followArmed = false;
        _followDisarms++;
        int released = 0;
        foreach (var renderer in _followOrder)
        {
            if (renderer == null || !_retainedDetails.TryGetValue(renderer, out var state) || !state.Follower)
                continue;
            try
            {
                if (ValidateRetainedOwnership(renderer, state))
                {
                    RevealRetained(renderer, state);
                    released++;
                }
            }
            catch (Exception error)
            {
                Log.InfoOnce("pc-follow-release", "PC uncertain-follow release threw " + error.GetType().Name +
                    "; provenance kept so Restore retries the exact baseline.");
            }
            _retainedDetails.Remove(renderer);
        }
        if (released > 0)
            FollowLog(now, "released " + released + " details immediately: " + (reason ?? "desired decode readiness lost") +
                "; resumes when completed desired decode is ready", true);
    }

    private void ArmFollowers(double now)
    {
        if (_followArmed)
            return;
        _followArmed = true;
        int armed = 0;
        foreach (var renderer in _followOrder)
        {
            if (renderer == null || !_retainedHistory.TryGetValue(renderer, out var state) || !state.Follower || !state.Uncertain || state.Transferred ||
                !state.OwnEnabled || !state.OwnForced || _retainedDetails.ContainsKey(renderer))
                continue;
            // Hidden by the engine or an external owner while disarmed: not ours to follow.
            if (!renderer.enabled || renderer.forceRenderingOff)
                continue;
            state.ExpectedEnabled = true;
            state.ExpectedForced = false;
            _retainedDetails.Add(renderer, state);
            armed++;
        }
        _followDirty = true;
        if (armed > 0)
            FollowLog(now, "resumed for " + armed + " details", false);
    }

    private void StepFollowers(long generation)
    {
        if (!_followArmed || _followRefresh == null || _followOrder.Count == 0)
            return;
        if (!_followRefresh.Running)
        {
            if (generation == _followGeneration && !_followDirty)
                return;
            _followGeneration = generation;
            _followDirty = false;
            CompactFollowOrder();
            _followRefresh.Reset();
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
            if (renderer != null && _retainedHistory.TryGetValue(renderer, out state))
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

    internal bool RestoreRetainedBaseline(Renderer renderer)
    {
        if (!_retainedHistory.TryGetValue(renderer, out var state))
            return false;
        if (state.OwnEnabled && renderer.enabled == state.ExpectedEnabled && renderer.enabled != state.Baseline.Enabled)
        {
            renderer.enabled = state.Baseline.Enabled;
            NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, state.Baseline.Enabled ? 1 : 0);
        }
        if (state.OwnForced && renderer.forceRenderingOff == state.ExpectedForced && renderer.forceRenderingOff != state.Baseline.Forced)
        {
            renderer.forceRenderingOff = state.Baseline.Forced;
            NativeWriteTrace.Record(renderer, NativeWriteTrace.ForceRenderingOff, state.Baseline.Forced ? 1 : 0);
        }
        // Followers exist only for renderers the generic path would restore; keep its exact shadow baseline
        // unless ownership was relinquished or lifecycle-released.
        if (state.Follower && state.OwnEnabled && state.OwnForced && state.Baseline.ShadowCaptured && renderer.shadowCastingMode != state.Baseline.Shadow)
        {
            renderer.shadowCastingMode = state.Baseline.Shadow;
            NativeWriteTrace.Record(renderer, NativeWriteTrace.ShadowCastingMode, (int)state.Baseline.Shadow);
        }
        return true;
    }
    private void RestoreRetainedDetails()
    {
        foreach (var pair in _retainedHistory)
            if (pair.Key != null)
                RestoreRetainedBaseline(pair.Key);
        ClearRetainedDetails();
    }
    internal void ResetRetainedBoundary()
    {
        ClearRetainedDetails();
        _retainedRefreshPasses = _retainedReveals = _retainedRehides = _retainedVetoOnlyReveals = _retainedResumptions = 0;
        _retainedFailure = null;
        _followPasses = _followStarted = _followEnded = _followUnresolved = _followDisarms = 0;
        _followDeferred = 0;
        _followLogNextRelease = _followLogNextResume = 0;
    }
    internal void ClearRetainedDetails()
    {
        _retainedDetails.Clear();
        _retainedHistory.Clear();
        _retainedOrder.Clear();
        _retainedRefresh = null;
        _retainedGroupCounter = null;
        _retainedRearmBuffer.Clear();
        _buildingRetainedSources = false;
        _retainedStopped = false;
        _retainedSuspended = false;
        _retainedHasStartup = false;
        _retainedGeneration = -1;
        _retainedRearmGeneration = -1;
        _retainedNotReadySince = double.NaN;
        _followOrder.Clear();
        _followRefresh = null;
        _followArmed = _followDirty = false;
        _followGeneration = -1;
        _followCompactAt = 1024;
        _claimFollowers = false;
        _followTombstones.Clear();
        _followListPool.Clear();
        ClearFollowIndex();
    }
}
