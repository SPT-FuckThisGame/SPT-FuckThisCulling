using System;
using System.Collections;
using System.Collections.Generic;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// Follows the <c>AnalyticSource</c> fill lights (EFT <c>AmbientLight</c> doorway/opening sources) listed by the gate's bake groups and drives their
/// <c>IsAutocullVisible</c> from the desired-visibility decode: a source is eligible when any of its bake groups is visible (conservative OR).
/// </summary>
/// <remarks>
/// Native PC writes the flag only from <c>PerfectCullingBakeGroup.Toggle</c>, which <see cref="PcWriterSuppression"/> intercepts while the gate is
/// engaged. Without this follower every source keeps its handoff value for the whole D session; a source that was off leaves its linked
/// <c>StencilShadow</c> volume drawn without its fill light, which shows as a dark box. The flag is a plain field read by
/// <c>AmbientLight.DrawAnalyticSourceOptimized</c>; there is no native worker to drain. Originals are captured into the gate's snapshot before the
/// first write and restored at exit for still-owned sources. Another writer (for example <c>AmbientLight.RuntimeForceAnalyticSourceVisibility</c>)
/// relinquishes ownership instead of being overwritten. Readiness failure or timeout, gameplay-camera loss, topology change or an exception fails
/// open: still-owned sources go eligible and following stops. Main-thread only; one paced budget per frame with no catch-up.
/// </remarks>
internal sealed class PcAnalyticEligibility
{
    #region Followed state

    /// <summary>One bake-group membership of a followed source, captured once per topology.</summary>
    private readonly struct AnalyticMembership
    {
        /// <summary>The cross-scene group component that owns <see cref="Group"/>.</summary>
        internal readonly PerfectCullingCrossSceneGroup Component;
        /// <summary>The bake group that lists the source.</summary>
        internal readonly PerfectCullingBakeGroup Group;
        /// <summary>The component's visibility-queue lock, held while the group's visibility is read.</summary>
        internal readonly object SyncRoot;

        /// <summary>Captures one membership.</summary>
        /// <param name="component">The owning cross-scene group component.</param>
        /// <param name="group">The bake group that lists the source.</param>
        /// <param name="syncRoot">The component's visibility-queue lock.</param>
        internal AnalyticMembership(PerfectCullingCrossSceneGroup component, PerfectCullingBakeGroup group, object syncRoot)
        {
            Component = component;
            Group = group;
            SyncRoot = syncRoot;
        }
    }

    /// <summary>One followed source: its captured memberships and the ownership bookkeeping of this plugin's writes.</summary>
    private sealed class FollowedSource
    {
        private readonly List<AnalyticMembership> _memberships = [];
        private bool _expectedVisible;
        private bool _owned = true;
        private bool _written;

        /// <summary>Starts following a source.</summary>
        /// <param name="expectedVisible">The source's eligibility at first sight.</param>
        internal FollowedSource(bool expectedVisible)
        {
            _expectedVisible = expectedVisible;
        }

        /// <summary>The eligibility this plugin last wrote, or the value at first sight; a different live value means another owner took the source.</summary>
        internal bool ExpectedVisible => _expectedVisible;

        /// <summary>Whether this plugin still owns the source's eligibility.</summary>
        internal bool Owned => _owned;

        /// <summary>Whether this plugin ever wrote the source, so exit has something to restore.</summary>
        internal bool Written => _written;

        /// <summary>The number of captured memberships.</summary>
        internal int MembershipCount => _memberships.Count;

        /// <summary>The captured membership at <paramref name="index"/>, in capture order.</summary>
        internal AnalyticMembership MembershipAt(int index) => _memberships[index];

        /// <summary>Appends a captured membership.</summary>
        /// <param name="membership">The membership.</param>
        internal void AddMembership(in AnalyticMembership membership) => _memberships.Add(membership);

        /// <summary>Drops every membership so a topology rebuild can capture them again.</summary>
        internal void ClearMemberships() => _memberships.Clear();

        /// <summary>Records the eligibility this plugin is about to write.</summary>
        /// <param name="visible">The written eligibility.</param>
        internal void Expect(bool visible)
        {
            _expectedVisible = visible;
            _written = true;
        }

        /// <summary>Stops owning the source's eligibility because another owner changed it.</summary>
        internal void Relinquish() => _owned = false;
    }

    #endregion

    private const int StepsPerFrame = 512;
    private readonly PcGeometryGate _gate;
    private readonly Dictionary<AnalyticSource, FollowedSource> _followed = [];
    // History survives topology rebuilds and fail-open, for exact, ownership-aware restoration.
    private readonly Dictionary<AnalyticSource, FollowedSource> _history = [];
    private readonly List<AnalyticSource> _order = [];
    private Func<PerfectCullingCrossSceneGroup, int> _groupCounter;
    private RefreshCursor _refresh;
    private long _generation = -1;
    private long _passes;
    private long _enables;
    private long _disables;
    private long _relinquished;
    private int _followedCount;
    private bool _stopped;
    private string _failure;
    private double _notReadySince = double.NaN;

    /// <summary>The status suffix (beginning with <c>"; "</c>): sources followed, passes, enables, disables, relinquished and the fail-open reason or <c>none</c>.</summary>
    internal string AnalyticStatus => $"; analytic sources followed {_followedCount}, analytic passes={_passes}, enables={_enables}, " +
        $"disables={_disables}, relinquished={_relinquished}, analytic fail-open={_failure ?? "none"}";

    /// <summary>Binds the follower to its gate.</summary>
    /// <param name="gate">The owning gate.</param>
    internal PcAnalyticEligibility(PcGeometryGate gate)
    {
        _gate = gate;
    }

    #region Membership and ownership

    /// <summary>
    /// Captures every analytic source's bake-group memberships in the scene components and records each source's original eligibility in the snapshot
    /// before any write, then (re)starts following. A source remembered from an earlier topology keeps its history and is re-validated. Any exception
    /// fails open.
    /// </summary>
    /// <param name="components">The cross-scene group components.</param>
    /// <param name="layout">The PC reflection layout; supplies the visibility locks and the compiled group counter.</param>
    /// <param name="saved">The snapshot that receives the baselines.</param>
    internal void PrepareAnalyticEligibility(PerfectCullingCrossSceneGroup[] components, PcLayout layout, PcGeometryGate.Snapshot saved)
    {
        _followed.Clear();
        _order.Clear();
        _refresh = null;
        _followedCount = 0;
        _stopped = false;
        _generation = -1;
        _notReadySince = double.NaN;
        try
        {
            _groupCounter = layout.GroupCounterAccessor;
            foreach (var component in components ?? [])
            {
                if (!PcGeometryGate.SceneObject(component))
                    continue;
                object syncRoot = layout.VisibilityLock.GetValue(component);
                foreach (var group in component.bakeGroups ?? [])
                {
                    if (group == null)
                        continue;
                    foreach (var source in group.analyticSources ?? [])
                    {
                        if (!PcGeometryGate.SceneObject(source))
                            continue;
                        saved.CaptureAnalytic(source);
                        if (!_followed.TryGetValue(source, out var state))
                        {
                            if (!_history.TryGetValue(source, out state))
                            {
                                state = new FollowedSource(source.IsAutocullVisible);
                                _history.Add(source, state);
                            }
                            else
                            {
                                ValidateOwnership(source, state);
                                state.ClearMemberships();
                            }
                            _followed.Add(source, state);
                            _order.Add(source);
                            if (state.Owned)
                                _followedCount++;
                        }
                        state.AddMembership(new AnalyticMembership(component, group, syncRoot));
                    }
                }
            }
            _refresh = new RefreshCursor(this);
        }
        catch (Exception error)
        {
            FailOpenAnalytics("membership capture: " + error.GetType().Name + ": " + error.Message);
        }
    }

    private bool ValidateOwnership(AnalyticSource source, FollowedSource state)
    {
        if (!state.Owned)
            return false;
        if (source != null && source.IsAutocullVisible == state.ExpectedVisible)
            return true;
        state.Relinquish();
        _relinquished++;
        if (!_stopped && _followedCount > 0 && source != null && _followed.ContainsKey(source))
            _followedCount--;
        return false;
    }

    private void Apply(AnalyticSource source, FollowedSource state, bool visible)
    {
        if (!ValidateOwnership(source, state) || source.IsAutocullVisible == visible)
            return;
        state.Expect(visible);
        source.IsAutocullVisible = visible;
        if (visible)
            _enables++;
        else
            _disables++;
    }

    #endregion

    #region Refresh cursor

    /// <summary>
    /// One paced refresh pass over the followed sources, stepped with <see cref="MoveNext"/>. Each step visits one captured membership (or retires one
    /// dead/relinquished source). Native PC writes last-writer-wins; OR across all groups is deliberately conservative.
    /// </summary>
    private sealed class RefreshCursor : IEnumerator
    {
        private readonly PcAnalyticEligibility _owner;
        private int _index;
        private int _membershipIndex;
        private bool _visible;
        private long _readGeneration = -1;
        private bool _running;
        private bool _interrupted;
        // Last component proven live in the current paced slice; reset by BeginSlice, never carried across frames.
        private PerfectCullingCrossSceneGroup _liveComponent;

        /// <summary>Binds the cursor to its follower.</summary>
        /// <param name="owner">The follower whose sources it walks.</param>
        internal RefreshCursor(PcAnalyticEligibility owner)
        {
            _owner = owner;
        }

        /// <summary>Whether a refresh pass is in progress; false once it completes, aborts or is stopped.</summary>
        internal bool Running => _running;

        /// <summary>Whether the last pass ended in <see cref="Abort"/> rather than completing.</summary>
        internal bool Interrupted => _interrupted;

        /// <summary>Always null; the cursor yields no values.</summary>
        public object Current => null;

        /// <summary>Ends the pass without marking it interrupted (fail-open).</summary>
        internal void Stop() => _running = false;

        /// <summary>Starts one frame's run of steps: the liveness memo is dropped so every frame re-proves its components.</summary>
        internal void BeginSlice() => _liveComponent = null;

        /// <summary>Starts a new pass from the first source.</summary>
        public void Reset()
        {
            _index = _membershipIndex = 0;
            _visible = false;
            _readGeneration = -1;
            _running = true;
            _interrupted = false;
        }

        /// <summary>Ends the pass as interrupted and clears the follower's generation so the next ready decode starts a new pass.</summary>
        internal void Abort()
        {
            _index = _membershipIndex = 0;
            _visible = false;
            _readGeneration = -1;
            _running = false;
            _interrupted = true;
            _owner._generation = -1;
        }

        /// <summary>Binds the pass to a decode generation; a different generation restarts the walk from the first source.</summary>
        /// <param name="generation">The current decode generation.</param>
        internal void ObserveGeneration(long generation)
        {
            if (generation == _readGeneration)
                return;
            _readGeneration = generation;
            _index = _membershipIndex = 0;
            _visible = false;
            _owner._generation = generation;
        }

        /// <summary>
        /// Advances one step: retires a dead or relinquished source, reads one membership's visibility, or applies the combined eligibility once a
        /// source's memberships are read. Aborts when a group has no matching complete decode or a replacement decode landed between reads.
        /// </summary>
        /// <returns>False when the pass completed or aborted; see <see cref="Interrupted"/>.</returns>
        public bool MoveNext()
        {
            if (_index >= _owner._order.Count)
            {
                _running = false;
                return false;
            }
            var source = _owner._order[_index];
            if (source == null || !_owner._followed.TryGetValue(source, out var state) || !state.Owned)
            {
                _index++;
                _membershipIndex = 0;
                _visible = false;
                return true;
            }
            if (_membershipIndex < state.MembershipCount)
            {
                var membership = state.MembershipAt(_membershipIndex);
                if (!PcGeometryGate.TryGroupVisible(membership.Component, membership.Group, membership.SyncRoot, _owner._groupCounter, "analytic",
                    ref _liveComponent, out bool groupVisible))
                {
                    Abort();
                    return false;
                }
                _visible |= groupVisible;
                _membershipIndex++;
            }
            if (_membershipIndex == state.MembershipCount)
            {
                // A worker may complete a replacement decode between membership reads.
                if (_owner._gate.DecodeCamera != null)
                {
                    bool ready = PcDecodeObserver.DesiredReady(out long current, out _, out _);
                    if (!ready || current != _readGeneration)
                    {
                        Abort();
                        return false;
                    }
                }
                _owner.Apply(source, state, _visible);
                _index++;
                _membershipIndex = 0;
                _visible = false;
            }
            return true;
        }
    }

    #endregion

    #region Follower update and fail-open

    /// <summary>Fails open when the gameplay camera that observes the decode is lost or replaced.</summary>
    /// <param name="camera">The current gameplay camera.</param>
    internal void CheckAnalyticCamera(Camera camera)
    {
        if (!_stopped && _followedCount > 0 && (camera == null || !ReferenceEquals(camera, _gate.DecodeCamera)))
            FailOpenAnalytics("gameplay camera observer lost or replaced");
    }

    /// <summary>
    /// The per-frame follower step. Fails open when the gameplay camera or the topology is lost. While the desired decode is not ready it aborts the
    /// pass and waits up to <see cref="PcGeometryGate.ReadinessTimeout"/>. Otherwise it runs one budget of refresh steps, starting a new pass for each
    /// new decode generation, with no catch-up after a hitch or skipped generations.
    /// </summary>
    /// <param name="now">The current time in seconds.</param>
    internal void UpdateAnalyticEligibility(double now)
    {
        if (_gate.CurrentSnapshot == null || _stopped || _followedCount == 0)
            return;
        try
        {
            if (_gate.DecodeCamera == null)
            {
                FailOpenAnalytics("gameplay camera lost");
                return;
            }
            if (!_gate.TopologyValid)
            {
                FailOpenAnalytics("PC topology changed");
                return;
            }
            if (!PcDecodeObserver.DesiredReady(out long generation, out _, out string reason))
            {
                _refresh?.Abort();
                ReadinessLost(now, reason);
                return;
            }
            if (_refresh == null)
                return;
            if (!_refresh.Running)
            {
                if (generation == _generation)
                    return;
                _generation = generation;
                _refresh.Reset();
            }
            _refresh.ObserveGeneration(generation);
            _refresh.BeginSlice();
            // One budget only; no catch-up work after a hitch or skipped generations.
            for (int step = 0; step < StepsPerFrame; step++)
            {
                if (!_refresh.MoveNext())
                {
                    if (_refresh.Interrupted)
                    {
                        PcDecodeObserver.DesiredReady(out _, out _, out string interruptedReason);
                        ReadinessLost(now, interruptedReason);
                        return;
                    }
                    _passes++;
                    break;
                }
            }
            _notReadySince = double.NaN;
        }
        catch (Exception error)
        {
            FailOpenAnalytics(error.GetType().Name + ": " + error.Message);
        }
    }

    private void ReadinessLost(double now, string reason)
    {
        if (double.IsNaN(_notReadySince))
            _notReadySince = now;
        if ((reason != null && reason.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0) || now - _notReadySince >= PcGeometryGate.ReadinessTimeout)
            FailOpenAnalytics(reason ?? "desired decode readiness timed out");
    }

    /// <summary>Stops following and releases every still-owned source to eligible, once. Sources another owner changed are left alone.</summary>
    /// <param name="reason">The reason, logged and kept in the status.</param>
    internal void FailOpenAnalytics(string reason)
    {
        if (_stopped)
            return;
        _stopped = true;
        _failure = reason;
        _refresh?.Stop();
        foreach (var source in _order)
        {
            if (source == null || !_followed.TryGetValue(source, out var state) || !ValidateOwnership(source, state))
                continue;
            if (!source.IsAutocullVisible)
            {
                state.Expect(true);
                source.IsAutocullVisible = true;
            }
        }
        _followedCount = 0;
        _gate.SafeLog("PC analytic source eligibility failed open: " + reason + "; followed sources released, following stopped");
    }

    #endregion

    #region Restore and reset

    /// <summary>
    /// Whether Restore must write the source's original eligibility: true only when this plugin wrote it and still owns it. A source never written
    /// still holds its original, and a relinquished one belongs to another owner.
    /// </summary>
    /// <param name="source">The live source.</param>
    internal bool NeedsAnalyticRestore(AnalyticSource source)
    {
        return _history.TryGetValue(source, out var state) && state.Written && ValidateOwnership(source, state);
    }

    /// <summary>Clears all following state and the status counters and failure; called when a new handoff starts.</summary>
    internal void ResetAnalyticEligibility()
    {
        ClearAnalyticEligibility();
        _passes = _enables = _disables = _relinquished = 0;
        _failure = null;
    }

    /// <summary>Clears all following state, including the history, but keeps the status counters; called after Restore.</summary>
    internal void ClearAnalyticEligibility()
    {
        _followed.Clear();
        _history.Clear();
        _order.Clear();
        _refresh = null;
        _groupCounter = null;
        _stopped = false;
        _generation = -1;
        _followedCount = 0;
        _notReadySince = double.NaN;
    }

    #endregion
}
