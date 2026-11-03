using System;
using System.Collections.Generic;
using FuckThisCulling.Diagnostics;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// Retained-detail ledger of the PC gate: every renderer the gate currently controls (startup-retained and followed details), their exact baselines,
/// the ownership validation and the single reveal choke point, plus the hold-observer notifications. Readiness suspend/rearm lives in
/// <see cref="RetainedReadiness"/>, the uncertain-follower index and lifecycle in <see cref="UncertainFollowers"/>, and the paced refresh in
/// <see cref="RetainedRefreshCursor"/>. This class keeps the surface the gate and the engine call.
/// </summary>
internal sealed class PcRetainedDetails
{
    #region Records

    // Membership is captured once at handoff, through the same traversal as the seed.
    // Runtime refresh visits only retained/followed memberships; it never scans the registry/topology.
    /// <summary>Passive record of one captured bake-group (or frozen switcher/cell) membership; only the gate's capture traversal and the retained preparation write it.</summary>
    internal struct RetainedSource
    {
        internal PerfectCullingCrossSceneGroup Component;
        internal PerfectCullingBakeGroup Group;
        internal ScreenDistanceSwitcher Switcher;
        internal AutocullLODGroupCell Cell;
        internal object SyncRoot;
    }
    /// <summary>Passive per-renderer provenance record (baseline, expected and owned flags, follower state); only the retained components write it.</summary>
    internal sealed class RetainedDetail
    {
        /// <summary>Shared marker for "no pooled source list"; never mutated.</summary>
        internal static readonly List<RetainedSource> EmptySources = new List<RetainedSource>();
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

    #endregion

    private readonly PcGeometryGate _gate;
    private readonly RetainedReadiness _readiness;
    private readonly UncertainFollowers _followers;
    // retainedDetails holds every renderer the gate currently controls: startup-retained and followed details.
    private readonly Dictionary<Renderer, RetainedDetail> _retainedDetails = new Dictionary<Renderer, RetainedDetail>();
    // Keep restoration provenance after fail-open, relinquishment and engine transfer.
    private readonly Dictionary<Renderer, RetainedDetail> _retainedHistory = new Dictionary<Renderer, RetainedDetail>();
    private readonly List<Renderer> _retainedOrder = new List<Renderer>();
    private readonly List<Renderer> _retainedMutationRenderers = new List<Renderer>();
    private bool _buildingRetainedSources;
    private bool _membershipUndecoded;
    private RetainedRefreshCursor _retainedRefresh;
    private long _retainedRefreshPasses;
    private long _retainedReveals;
    private long _retainedRehides;
    private long _retainedVetoOnlyReveals;
    private Func<PerfectCullingCrossSceneGroup, int> _retainedGroupCounter;
    private const int RetainedStepsPerFrame = 64;
    internal string RetainedStatus => $"; retained={_retainedDetails.Count}, retained passes={_retainedRefreshPasses}, reveals={_retainedReveals}, " +
        $"re-hides={_retainedRehides}, veto-only revealed {_retainedVetoOnlyReveals}, fail-open={_readiness.Failure ?? "none"}, " +
        $"resumed={_readiness.Resumptions}, {_followers.Status}";

    internal PcRetainedDetails(PcGeometryGate gate)
    {
        _gate = gate;
        _readiness = new RetainedReadiness(this, gate);
        _followers = new UncertainFollowers(this, gate);
    }

    #region Engine follow-lane protocol

    // Engine follow-lane protocol: the engine never writes these flags directly.
    internal void RequestFollowLanes() => _followers.RequestFollowLanes();
    internal void BeginFollowerClaim() => _followers.BeginFollowerClaim();
    internal void EndFollowerClaim() => _followers.EndFollowerClaim();
    internal void DeferFollow() => _followers.DeferFollow();

    #endregion

    #region Ledger access for the retained parts

    /// <summary>True once retention stopped permanently for this D boundary.</summary>
    internal bool RetentionStopped => _readiness.Stopped;

    /// <summary>The compiled group-counter accessor of the prepared layout; null before <see cref="PrepareRetainedSources"/>.</summary>
    internal Func<PerfectCullingCrossSceneGroup, int> GroupCounter => _retainedGroupCounter;

    /// <summary>How many startup-retained renderers the ordered ledger list holds.</summary>
    internal int StartupOrderCount => _retainedOrder.Count;

    /// <summary>The startup-retained renderer at <paramref name="index"/> of the ordered ledger list.</summary>
    /// <param name="index">Position, below <see cref="StartupOrderCount"/>.</param>
    internal Renderer StartupOrderAt(int index) => _retainedOrder[index];

    /// <summary>Looks up the live (currently controlled) record of a renderer.</summary>
    /// <param name="renderer">The renderer.</param>
    /// <param name="state">The live record when found.</param>
    internal bool TryGetLive(Renderer renderer, out RetainedDetail state) => _retainedDetails.TryGetValue(renderer, out state);

    /// <summary>True when the renderer is currently controlled.</summary>
    /// <param name="renderer">The renderer.</param>
    internal bool IsLive(Renderer renderer) => _retainedDetails.ContainsKey(renderer);

    /// <summary>Adds a live record; the renderer must not be live yet.</summary>
    /// <param name="renderer">The renderer.</param>
    /// <param name="state">Its provenance record.</param>
    internal void AddLive(Renderer renderer, RetainedDetail state) => _retainedDetails.Add(renderer, state);

    /// <summary>Re-arms a live record from the restoration history; the renderer must have history and must not be live yet.</summary>
    /// <param name="renderer">The renderer.</param>
    internal void AddLiveFromHistory(Renderer renderer) => _retainedDetails.Add(renderer, _retainedHistory[renderer]);

    /// <summary>Adds or replaces a live record.</summary>
    /// <param name="renderer">The renderer.</param>
    /// <param name="state">Its provenance record.</param>
    internal void SetLive(Renderer renderer, RetainedDetail state) => _retainedDetails[renderer] = state;

    /// <summary>Drops a live record; its history stays.</summary>
    /// <param name="renderer">The renderer.</param>
    internal void RemoveLive(Renderer renderer) => _retainedDetails.Remove(renderer);

    /// <summary>Looks up the restoration provenance of a renderer.</summary>
    /// <param name="renderer">The renderer.</param>
    /// <param name="state">The history record when found.</param>
    internal bool TryGetHistory(Renderer renderer, out RetainedDetail state) => _retainedHistory.TryGetValue(renderer, out state);

    /// <summary>Adds or replaces restoration provenance.</summary>
    /// <param name="renderer">The renderer.</param>
    /// <param name="state">Its provenance record.</param>
    internal void SetHistory(Renderer renderer, RetainedDetail state) => _retainedHistory[renderer] = state;

    /// <summary>True while any live record is a startup-retained detail rather than a follower.</summary>
    internal bool HasLiveStartupDetail()
    {
        foreach (var state in _retainedDetails.Values)
            if (!state.Follower)
                return true;
        return false;
    }

    /// <summary>Ends the startup refresh pass in progress (suspension).</summary>
    internal void StopStartupRefresh()
    {
        if (_retainedRefresh != null)
            _retainedRefresh.Stop();
    }

    /// <summary>Makes the next paced startup step restart even for the same decode generation.</summary>
    internal void RequestStartupRepass() => _retainedRefresh?.Invalidate();

    /// <summary>Releases every startup-retained hide through the reveal choke point.</summary>
    internal void ReleaseStartupRetained() => ReleaseRetainedKind(_retainedOrder, false);

    #endregion

    #region Membership capture

    // Membership capture hooks of the gate's desired-visibility traversal.
    internal bool BuildingSources => _buildingRetainedSources;
    internal void MarkMembershipUndecoded() => _membershipUndecoded = true;
    internal void AddMembershipSource(Renderer renderer, RetainedSource source)
    {
        if (_retainedDetails.TryGetValue(renderer, out var retained))
            retained.Sources.Add(source);
        _followers.AddFollowSource(renderer, source);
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
        if (_readiness.Suspended || _readiness.AnyStartupActive())
            FailOpenRetained("PC topology reconciliation");
        else if (_followers.HasOrderOrIndex || _retainedDetails.Count > 0)
            _followers.ClearFollowers();
    }

    internal void RetainDetail(Renderer renderer)
    {
        if (_readiness.Stopped || _retainedDetails.ContainsKey(renderer))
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
        _readiness.NoteStartupRetained();
        _gate.RecordHandoffOutcome(renderer, "retained");
        ValidateRetainedOwnership(renderer, state);
        NotifyDetailHidden(renderer);
    }

    internal void PrepareRetainedSources()
    {
        if (_readiness.Stopped)
            return;
        bool hasRetained = _retainedDetails.Count > 0;
        var layout = _gate.PreparedLayout;
        var components = _gate.PreparedComponents;
        // The follower index is only captured when the engine registered follow lanes and a desired seed exists.
        bool wantFollow = _followers.Requested && _gate.UseDesiredSeed && layout != null && components != null && components.Length > 0;
        if (!hasRetained && !wantFollow)
            return;
        try
        {
            // Compiled once per Layout: reflection would box an Int32 per source step.
            _retainedGroupCounter = layout.GroupCounterAccessor;
            foreach (var state in _retainedDetails.Values)
                if (!state.Follower)
                    state.Sources.Clear();
            _followers.ClearFollowers();
            _membershipUndecoded = false;
            _followers.SetIndexCapture(wantFollow);
            _buildingRetainedSources = true;
            // Membership-only: the seed's desired map and counters are not rewritten.
            _gate.CaptureDesiredVisibility(components, _gate.PreparedSwitchers, layout);
            if (_membershipUndecoded)
            {
                if (hasRetained)
                    FailOpenRetained("cross-scene group has no matching completed decode");
                else
                    _followers.ClearFollowIndex();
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
            // Also correct stale applied-hidden flags on the first paced pass: both cursors start with a forgotten pass generation.
            _retainedRefresh = new RetainedRefreshCursor(this, _gate, null, _retainedOrder);
            _followers.BindRefresh();
        }
        catch (Exception error)
        {
            FailOpenRetained("membership capture: " + error.GetType().Name + ": " + error.Message);
        }
        finally
        {
            _buildingRetainedSources = false;
            _followers.SetIndexCapture(false);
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

    #endregion

    #region Ownership validation and reveal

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
            _followers.EndWant(state);
            _followers.RecycleSources(state);
        }
        _retainedDetails.Remove(renderer);
        return false;
    }

    internal void RevealRetained(Renderer renderer, RetainedDetail state)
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

    internal void ReleaseRetainedKind(List<Renderer> order, bool followers)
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

    #endregion

    #region Hold queries, claims and releases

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
    /// <summary>Tells the hold observer about a gate hide that is already in place for <paramref name="renderer"/>.</summary>
    /// <param name="renderer">The renderer just retained or re-armed.</param>
    internal void NotifyDetailHidden(Renderer renderer)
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
        if (state.Follower && !_followers.ClaimPermitted)
            return false;
        // Startup ownership restores to visible before the gate's native baseline restore.
        // After transfer only the engine writes; our history is used exclusively on exit.
        state.ExpectedEnabled = true;
        state.ExpectedForced = false;
        state.Transferred = true;
        if (state.Follower)
            _followers.EndWant(state);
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
        if (_readiness.Suspended && _retainedHistory.TryGetValue(renderer, out state) && !state.Follower && !state.Transferred && state.OwnEnabled && state.OwnForced &&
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
            _followers.Tombstone(renderer);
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
            _followers.EndWant(state);
            _followers.RecycleSources(state);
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

    // Hi-Z decided (visible, or occluded without an engine claim): the follow ends and the engine lane owns the renderer.
    internal void EndUncertain(Renderer renderer) => _followers.EndUncertain(renderer);

    // Hi-Z reported an unowned CanDisable detail uncertain/outside: live PC desired visibility decides it.
    internal void FollowUncertain(Renderer renderer) => _followers.FollowUncertain(renderer);

    #endregion

    #region Paced update and fail-open

    internal void CheckRetainedCamera(Camera camera)
    {
        if ((_retainedDetails.Count > 0 || _followers.TrackedCount > 0 || _readiness.Suspended) && (camera == null || !ReferenceEquals(camera, _gate.DecodeCamera)))
            FailOpenRetained("gameplay camera observer lost or replaced");
    }

    internal void UpdateRetainedDetails(double now)
    {
        if (_gate.CurrentSnapshot == null || _readiness.Stopped)
            return;
        if (_retainedDetails.Count == 0 && !_readiness.Suspended && _followers.TrackedCount == 0)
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
                _followers.AbortRefresh();
                // Uncertain follows never outlive their decode: reveal immediately, resume when ready again.
                _followers.DisarmFollowers(now, reason);
                _readiness.RetainedReadinessLost(now, reason);
                return;
            }
            if (_readiness.Suspended)
                _readiness.TryRearmRetained(generation);
            _followers.ArmFollowers(now);
            bool startupHealthy = StepStartupRetained(now, generation);
            if (startupHealthy)
                _followers.StepFollowers(generation);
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
            if (generation == _retainedRefresh.PassGeneration)
                return true;
            _retainedRefresh.BeginPass(generation);
        }
        _retainedRefresh.ObserveGeneration(generation);
        // Exactly one fixed budget, even after a hitch or several completed generations.
        for (int step = 0; step < RetainedStepsPerFrame; step++)
            if (!_retainedRefresh.MoveNext())
            {
                if (_retainedRefresh.Interrupted)
                {
                    PcDecodeObserver.DesiredReady(out _, out _, out string interruptedReason);
                    _readiness.RetainedReadinessLost(now, interruptedReason);
                    return false;
                }
                _retainedRefreshPasses++;
                break;
            }
        _readiness.ConfirmReady();
        return true;
    }

    internal void FailOpenRetained(string reason)
    {
        if (!_readiness.Stop(reason))
            return;
        if (_retainedRefresh != null)
            _retainedRefresh.Stop();
        _followers.Halt();
        ReleaseRetainedKind(_retainedOrder, false);
        _followers.ClearFollowers();
        _retainedDetails.Clear();
        _gate.SafeLog("PC retained details failed open: " + reason + "; all retained hides released, retention stopped");
    }

    #endregion

    #region Baseline restore and boundary reset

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
        _retainedRefreshPasses = _retainedReveals = _retainedRehides = _retainedVetoOnlyReveals = 0;
        _readiness.ResetBoundary();
        _followers.ResetCounters();
    }
    internal void ClearRetainedDetails()
    {
        _retainedDetails.Clear();
        _retainedHistory.Clear();
        _retainedOrder.Clear();
        _retainedRefresh = null;
        _retainedGroupCounter = null;
        _buildingRetainedSources = false;
        _readiness.ClearBoundary();
        _followers.ClearBoundary();
    }

    #endregion
}
