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

    /// <summary>Passive record of one captured bake-group (or frozen switcher/cell) membership; only the gate's capture traversal and the retained preparation write it.</summary>
    /// <remarks>
    /// Membership is captured once at handoff, through the same traversal as the seed. Runtime refresh visits only retained/followed memberships;
    /// it never scans the registry/topology.
    /// </remarks>
    internal struct RetainedSource
    {
        /// <summary>The cross-scene group the membership was read through; null for a switcher or cell veto source, which the retained preparation drops.</summary>
        internal PerfectCullingCrossSceneGroup Component;

        /// <summary>The bake group whose visibility counter decides the renderer.</summary>
        internal PerfectCullingBakeGroup Group;

        /// <summary>The frozen distance switcher of a veto source; null for a bake group source.</summary>
        internal ScreenDistanceSwitcher Switcher;

        /// <summary>The frozen static LOD cell of a veto source; null for a bake group source.</summary>
        internal AutocullLODGroupCell Cell;

        /// <summary>The component's visibility lock, held while the group's counter is read; resolved by the retained preparation.</summary>
        internal object SyncRoot;
    }

    /// <summary>Passive per-renderer provenance record (baseline, expected and owned flags, follower state); only the retained components write it.</summary>
    internal sealed class RetainedDetail
    {
        /// <summary>Shared marker for "no pooled source list"; never mutated.</summary>
        internal static readonly List<RetainedSource> EmptySources = [];

        /// <summary>The renderer's native flags at handoff; the exit restore returns them exactly.</summary>
        internal PcGeometryGate.Flags Baseline;

        /// <summary>True once the engine (or a lifecycle release) owns the renderer: the gate no longer hides it and uses this record only for its exit restore.</summary>
        internal bool Transferred;

        /// <summary>The <c>enabled</c> value the gate expects the renderer to hold; a different live value means another owner wrote it.</summary>
        internal bool ExpectedEnabled;

        /// <summary>The <c>forceRenderingOff</c> value the gate expects the renderer to hold; a different live value means another owner wrote it.</summary>
        internal bool ExpectedForced;

        /// <summary>Whether the gate still owns <c>enabled</c>; cleared when another owner changed it, after which the gate never writes or restores that property.</summary>
        internal bool OwnEnabled = true;

        /// <summary>Whether the gate still owns <c>forceRenderingOff</c>; cleared when another owner changed it, after which the gate never writes or restores that property.</summary>
        internal bool OwnForced = true;

        /// <summary>Uncertain follower: Hi-Z reported uncertain/outside for an unowned PC detail, so live bake-group desired visibility decides it.</summary>
        internal bool Follower;

        /// <summary>The engine's current follow request; <see cref="Transferred"/> means the engine owns the renderer.</summary>
        internal bool Uncertain;

        /// <summary>True while the renderer is listed in the follow order.</summary>
        internal bool InFollowOrder;

        /// <summary>The live bake-group memberships that decide the renderer; <see cref="EmptySources"/> when none are pooled for it.</summary>
        internal List<RetainedSource> Sources = EmptySources;
    }

    /// <summary>
    /// One slot's memo of its renderer's restoration-history record (null when the renderer has none), so the engine's per-lane hot paths skip the
    /// <c>Dictionary&lt;Renderer,...&gt;</c> lookup. The engine stores it per slot (<see cref="FuckThisCulling.Engine.RendererRegistry.RetainedHandle(int)"/>); the ledger resolves and validates it.
    /// </summary>
    /// <remarks>
    /// Valid only while <see cref="Owner"/> is the resolving ledger and <see cref="Epoch"/> equals its history epoch. The default value is never valid (epochs start at 1).
    /// </remarks>
    internal struct SlotHandle
    {
        /// <summary>The ledger that resolved <see cref="Record"/>; a gate swapped under the engine invalidates the memo.</summary>
        internal PcRetainedDetails Owner;

        /// <summary>The ledger's history epoch when <see cref="Record"/> was resolved.</summary>
        internal int Epoch;

        /// <summary>The renderer's history record at <see cref="Epoch"/>; null when it had none.</summary>
        internal RetainedDetail Record;
    }

    #endregion

    private readonly PcGeometryGate _gate;
    private readonly RetainedReadiness _readiness;
    private readonly UncertainFollowers _followers;
    // retainedDetails holds every renderer the gate currently controls: startup-retained and followed details.
    private Dictionary<Renderer, RetainedDetail> _retainedDetails = [];
    // Keep restoration provenance after fail-open, relinquishment and engine transfer.
    private Dictionary<Renderer, RetainedDetail> _retainedHistory = [];
    // Bumped whenever a history entry is added for a renderer other than through AddHistoryAt, replaced or cleared; a SlotHandle resolved under an older epoch is stale.
    private int _historyEpoch = 1;
    // Entries both ledgers were last presized for; Clear keeps a Dictionary's buckets, so it stays valid across boundaries and a smaller population never rebuilds.
    private int _ledgerCapacity;
    private readonly List<Renderer> _retainedOrder = [];
    private readonly List<Renderer> _retainedMutationRenderers = [];
    private bool _buildingRetainedSources;
    private bool _membershipUndecoded;
    private RetainedRefreshCursor _retainedRefresh;
    private long _retainedRefreshPasses;
    private long _retainedReveals;
    private long _retainedRehides;
    private long _retainedVetoOnlyReveals;
    private Func<PerfectCullingCrossSceneGroup, int> _retainedGroupCounter;
    private const int RetainedStepsPerFrame = 64;

    /// <summary>The retained fragment of the gate status line: ledger size, refresh counters, fail-open reason, resumptions and the follower status.</summary>
    internal string RetainedStatus => $"; retained={_retainedDetails.Count}, retained passes={_retainedRefreshPasses}, reveals={_retainedReveals}, " +
        $"re-hides={_retainedRehides}, veto-only revealed {_retainedVetoOnlyReveals}, fail-open={_readiness.Failure ?? "none"}, " +
        $"resumed={_readiness.Resumptions}, {_followers.Status}";

    /// <summary>Creates the ledger and its readiness and follower parts for <paramref name="gate"/>.</summary>
    /// <param name="gate">The gate that owns the ledger.</param>
    internal PcRetainedDetails(PcGeometryGate gate)
    {
        _gate = gate;
        _readiness = new RetainedReadiness(this, gate);
        _followers = new UncertainFollowers(this, gate);
    }

    #region Engine follow-lane protocol

    /// <summary>Records that the engine registered a follow lane, so the handoff captures the follower membership index. Follow-lane protocol: the engine never writes the follow flags directly.</summary>
    internal void RequestFollowLanes() => _followers.RequestFollowLanes();

    /// <summary>Opens the engine's explicit Hi-Z-occluded claim bracket, the only time a follower-hidden detail may transfer to the engine (follow-lane protocol).</summary>
    internal void BeginFollowerClaim() => _followers.BeginFollowerClaim();

    /// <summary>Closes the claim bracket opened by <see cref="BeginFollowerClaim"/> (follow-lane protocol).</summary>
    internal void EndFollowerClaim() => _followers.EndFollowerClaim();

    /// <summary>Counts a follow registration the engine deferred to its overflow queue (follow-lane protocol).</summary>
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

    /// <summary>
    /// Resolves the renderer's restoration-history record through the slot's memo: a dictionary lookup only when the memo is stale. Live records always have
    /// history (the ledger adds both together), so a null result also means the renderer is not live.
    /// </summary>
    /// <param name="handle">The slot's memo; refreshed when stale.</param>
    /// <param name="renderer">The slot's non-null renderer.</param>
    /// <returns>The history record, or null when the renderer has none.</returns>
    internal RetainedDetail HistoryAt(ref SlotHandle handle, Renderer renderer)
    {
        if (!ReferenceEquals(handle.Owner, this) || handle.Epoch != _historyEpoch)
        {
            _retainedHistory.TryGetValue(renderer, out var record);
            handle.Owner = this;
            handle.Epoch = _historyEpoch;
            handle.Record = record;
        }
        return handle.Record;
    }

    /// <summary>
    /// Adds restoration provenance for a renderer that has none and refreshes the creating slot's memo. The one history writer that does not bump the epoch:
    /// only the follower creation path calls it, with the handle of the slot that owns the renderer, so every other slot's memo of this renderer stays valid.
    /// </summary>
    /// <param name="renderer">The renderer.</param>
    /// <param name="state">Its provenance record.</param>
    /// <param name="handle">The creating slot's memo.</param>
    internal void AddHistoryAt(Renderer renderer, RetainedDetail state, ref SlotHandle handle)
    {
        _retainedHistory[renderer] = state;
        handle.Owner = this;
        handle.Epoch = _historyEpoch;
        handle.Record = state;
    }

    /// <summary>True while any live record is a startup-retained detail rather than a follower.</summary>
    internal bool HasLiveStartupDetail()
    {
        foreach (var state in _retainedDetails.Values)
        {
            if (!state.Follower)
                return true;
        }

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

    /// <summary>True while the retained preparation's membership-only capture runs. Membership capture hook of the gate's desired-visibility traversal.</summary>
    internal bool BuildingSources => _buildingRetainedSources;

    /// <summary>Notes that a cross-scene group had no matching completed decode, so the capture cannot be trusted (hook of the gate's desired-visibility traversal).</summary>
    internal void MarkMembershipUndecoded() => _membershipUndecoded = true;

    /// <summary>Records a captured membership for a retained renderer and, when follow lanes are registered, for the follower index (hook of the gate's desired-visibility traversal).</summary>
    /// <param name="renderer">The renderer.</param>
    /// <param name="source">The membership.</param>
    internal void AddMembershipSource(Renderer renderer, RetainedSource source)
    {
        if (_retainedDetails.TryGetValue(renderer, out var retained))
            retained.Sources.Add(source);
        _followers.AddFollowSource(renderer, source);
    }

    /// <summary>The restoration provenance of a renderer, null when it never entered the ledger.</summary>
    /// <param name="renderer">The renderer.</param>
    internal RetainedDetail History(Renderer renderer)
    {
        _retainedHistory.TryGetValue(renderer, out var retained);
        return retained;
    }

    /// <summary>
    /// Reconciles the ledger with a topology change. Startup retention (active or suspended) stops for this boundary; followers only lose their stale
    /// index: they are revealed and a later valid preparation re-derives the membership.
    /// </summary>
    internal void ReleaseForTopologyReconciliation()
    {
        if (_readiness.Suspended || _readiness.AnyStartupActive())
            FailOpenRetained("PC topology reconciliation");
        else if (_followers.HasOrderOrIndex || _retainedDetails.Count > 0)
            _followers.ClearFollowers();
    }

    /// <summary>
    /// Takes over an applied-hidden or desired-hidden detail from the handoff as startup-retained. Its captured baseline is expected to exist; the
    /// expected flags mirror the seed (desired-only hides use <c>enabled=false</c> for <see cref="PcGeometryGate.CanDisable"/> details, force-off otherwise).
    /// </summary>
    /// <param name="renderer">The hidden detail.</param>
    /// <exception cref="InvalidOperationException">The detail has no captured baseline.</exception>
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
            Sources = [],
            ExpectedForced = desiredOnly ? !viaEnabled : baseline.Forced
        };
        _retainedDetails.Add(renderer, state);
        _retainedHistory[renderer] = state;
        _historyEpoch++;
        _retainedOrder.Add(renderer);
        _readiness.NoteStartupRetained();
        _gate.RecordHandoffOutcome(renderer, "retained");
        ValidateRetainedOwnership(renderer, state);
        NotifyDetailHidden(renderer);
    }

    /// <summary>
    /// Captures the live bake-group memberships of the retained (and, when registered, followed) details through a membership-only traversal that never
    /// rewrites the seed's desired map. Details with no bake-group source (veto-only) are revealed at once. A cross-scene group without a matching
    /// completed decode (retained details) or an exception stops retention through <see cref="FailOpenRetained"/>.
    /// </summary>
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
            {
                if (!state.Follower)
                    state.Sources.Clear();
            }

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
            if (wantFollow)
                ReserveLedgerCapacity(_followers.FollowEligibleCount);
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

    /// <summary>
    /// Presizes both ledgers for the retained details already held plus the follow-eligible population, so followers first seen later never grow (rehash)
    /// them one doubling at a time. Mono's Dictionary has no EnsureCapacity, so a larger ledger replaces the current one with the entries copied in
    /// insertion order; nothing else holds either dictionary, and the call runs outside any ledger enumeration. A population no larger than the last
    /// reservation does nothing.
    /// </summary>
    /// <param name="followEligible">The renderers with a captured follow membership, an upper bound of the followers this boundary can create.</param>
    private void ReserveLedgerCapacity(int followEligible)
    {
        int target = _retainedHistory.Count + followEligible;
        if (target <= _ledgerCapacity)
            return;
        _retainedHistory = Presized(_retainedHistory, target);
        _retainedDetails = Presized(_retainedDetails, target);
        _ledgerCapacity = target;
    }

    private static Dictionary<Renderer, RetainedDetail> Presized(Dictionary<Renderer, RetainedDetail> source, int capacity)
    {
        var presized = new Dictionary<Renderer, RetainedDetail>(capacity);
        foreach (var pair in source)
            presized.Add(pair.Key, pair.Value);
        return presized;
    }

    private void ReleaseVetoOnlyRetained()
    {
        foreach (var renderer in _retainedOrder)
        {
            if (renderer == null || !_retainedDetails.TryGetValue(renderer, out var state) || state.Sources.Count != 0)
                continue;
            if (ValidateAndReveal(renderer, state))
            {
                _retainedVetoOnlyReveals++;
                _gate.RecordHandoffOutcome(renderer, "veto-only-revealed");
            }
            _retainedDetails.Remove(renderer);
        }
    }

    #endregion

    #region Ownership validation and reveal

    /// <summary>
    /// Checks that the gate still owns what it wrote. When another owner changed a property it is relinquished (never overwritten), the property the gate
    /// still owns is released, and the record leaves the live set.
    /// </summary>
    /// <param name="renderer">The renderer.</param>
    /// <param name="state">Its live record.</param>
    /// <returns>True when ownership is intact; false when the renderer was destroyed or ownership was relinquished.</returns>
    internal bool ValidateRetainedOwnership(Renderer renderer, RetainedDetail state)
    {
        if (renderer == null)
        {
            _retainedDetails.Remove(renderer);
            return false;
        }
        return ValidateOwnership(renderer, state, renderer.enabled, renderer.forceRenderingOff);
    }

    /// <summary>
    /// <see cref="ValidateRetainedOwnership"/> for a non-null renderer whose native flags the caller already read, so one decision reads each flag once.
    /// </summary>
    /// <param name="renderer">The live, non-null renderer.</param>
    /// <param name="state">Its live record.</param>
    /// <param name="enabled">The renderer's current <c>enabled</c>.</param>
    /// <param name="forced">The renderer's current <c>forceRenderingOff</c>.</param>
    /// <returns>True when ownership is intact; false when ownership was relinquished.</returns>
    private bool ValidateOwnership(Renderer renderer, RetainedDetail state, bool enabled, bool forced)
    {
        bool changed = false;
        if (state.OwnEnabled && enabled != state.ExpectedEnabled)
        {
            state.OwnEnabled = false;
            changed = true;
        }
        if (state.OwnForced && forced != state.ExpectedForced)
        {
            state.OwnForced = false;
            changed = true;
        }
        if (!changed)
            return true;
        // Relinquish the changed property, and release only the other flag still ours.
        RevealWithFlags(renderer, state, enabled, forced);
        _gate.RecordHandoffOutcome(renderer, "released");
        if (state.Follower)
        {
            _followers.EndWant(state);
            _followers.RecycleSources(state);
        }
        _retainedDetails.Remove(renderer);
        return false;
    }

    /// <summary>
    /// Validates ownership and, while it is intact, reveals the renderer, reading each native flag once. Equivalent to
    /// <see cref="ValidateRetainedOwnership"/> followed by <see cref="RevealRetained"/>.
    /// </summary>
    /// <param name="renderer">The renderer.</param>
    /// <param name="state">Its live record.</param>
    /// <returns>True when ownership was intact and the reveal ran; false when the renderer was destroyed or ownership was relinquished.</returns>
    internal bool ValidateAndReveal(Renderer renderer, RetainedDetail state)
    {
        if (renderer == null)
        {
            _retainedDetails.Remove(renderer);
            return false;
        }
        bool enabled = renderer.enabled;
        bool forced = renderer.forceRenderingOff;
        if (!ValidateOwnership(renderer, state, enabled, forced))
            return false;
        RevealWithFlags(renderer, state, enabled, forced);
        return true;
    }

    /// <summary>
    /// The single choke point of every retained/follower exit (reveal, relinquish, fail-open, suspension, lifecycle release, end of follow): the engine
    /// re-enables a disabled LODGroup first, before any flag is written that makes the member drawable. Writes only the flags the gate still owns.
    /// </summary>
    /// <param name="renderer">The renderer.</param>
    /// <param name="state">Its record.</param>
    internal void RevealRetained(Renderer renderer, RetainedDetail state) =>
        RevealWithFlags(renderer, state, renderer.enabled, renderer.forceRenderingOff);

    /// <summary>
    /// <see cref="RevealRetained"/> with the renderer's native flags already read. The hold observer's <c>DetailDrawable</c> only re-enables a LODGroup and
    /// never writes a renderer flag, so flags read before it equal flags read after it.
    /// </summary>
    /// <param name="renderer">The non-null renderer.</param>
    /// <param name="state">Its record.</param>
    /// <param name="enabled">The renderer's current <c>enabled</c>.</param>
    /// <param name="forced">The renderer's current <c>forceRenderingOff</c>.</param>
    private void RevealWithFlags(Renderer renderer, RetainedDetail state, bool enabled, bool forced)
    {
        // Single choke point of every retained/follower exit (reveal, relinquish, fail-open, suspension, lifecycle release, end of follow):
        // the engine re-enables a disabled LODGroup first, before any flag below makes the member drawable.
        _gate.HoldObserver?.DetailDrawable(renderer);
        bool hidden = !enabled || forced;
        if (state.OwnForced && forced)
        {
            renderer.forceRenderingOff = false;
            NativeWriteTrace.Record(renderer, NativeWriteTrace.ForceRenderingOff, 0);
            state.ExpectedForced = false;
            forced = false;
        }
        if (state.OwnEnabled && !enabled)
        {
            renderer.enabled = true;
            NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, 1);
            state.ExpectedEnabled = true;
            enabled = true;
        }
        if (hidden && enabled && !forced)
            _retainedReveals++;
    }

    /// <summary>
    /// Applies a refresh decision to a live detail after validating ownership. A visible decision reveals; a hidden decision hides through
    /// <c>enabled=false</c> for <see cref="PcGeometryGate.CanDisable"/> details (as PC's own writer does) and <c>forceRenderingOff</c> otherwise, and leaves
    /// already hidden renderers untouched.
    /// </summary>
    /// <param name="renderer">The renderer.</param>
    /// <param name="visible">Whether the desired visibility is visible.</param>
    internal void ApplyRetainedVisibility(Renderer renderer, bool visible)
    {
        if (!_retainedDetails.TryGetValue(renderer, out var state))
            return;
        ApplyDecision(renderer, state, visible);
    }

    /// <summary>
    /// <see cref="ApplyRetainedVisibility"/> for a caller that already holds the renderer's live record (the paced cursors), so the ledger is not looked up
    /// again and each native flag is read once per decision. The caller guarantees <paramref name="state"/> is the renderer's current live record.
    /// </summary>
    /// <param name="renderer">The renderer.</param>
    /// <param name="state">Its live record.</param>
    /// <param name="visible">Whether the desired visibility is visible.</param>
    internal void ApplyDecision(Renderer renderer, RetainedDetail state, bool visible)
    {
        if (renderer == null)
        {
            _retainedDetails.Remove(renderer);
            return;
        }
        bool enabled = renderer.enabled;
        bool forced = renderer.forceRenderingOff;
        if (!ValidateOwnership(renderer, state, enabled, forced))
            return;
        if (visible)
        {
            RevealWithFlags(renderer, state, enabled, forced);
            return;
        }
        // PC detail MeshRenderers hide through enabled=false exactly like PC's own PerfectCullingBakeGroup.Toggle; Unity LOD
        // selection is unaffected (the original "never write enabled" concern covered LODGroup.enabled, not renderers).
        // Renderers with other enabled writers (CanDisable=false) keep forceRenderingOff. Already-hidden renderers are untouched.
        if (!enabled || forced)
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

    /// <summary>Releases every live record of one kind through the reveal choke point, then drops it from the live set; history stays so Restore can retry the exact baseline.</summary>
    /// <param name="order">The stable order list of the kind.</param>
    /// <param name="followers">True for followers, false for startup-retained details.</param>
    internal void ReleaseRetainedKind(List<Renderer> order, bool followers)
    {
        foreach (var renderer in order)
        {
            if (renderer == null || !_retainedDetails.TryGetValue(renderer, out var state) || state.Follower != followers)
                continue;
            try
            {
                // Validate without mutating enumeration; stable order permits relinquishment.
                if (ValidateAndReveal(renderer, state))
                {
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

    /// <summary>
    /// True while the gate holds this renderer in a way the off-screen behind path must not take over: startup-retained (seed baseline accounting,
    /// suspend/resume semantics), or an uncertain follower that is currently HIDDEN by PC desired visibility (it needs nothing). A follower that leaves
    /// the renderer drawn is releasable (<see cref="TryReleaseDrawnFollower"/>). Resolves the history through the slot's memo; the native flags are read
    /// only for a follower, whose hidden-ness is the answer.
    /// </summary>
    /// <param name="handle">The slot's memo.</param>
    /// <param name="renderer">The slot's renderer.</param>
    internal bool ControlsDetailAt(ref SlotHandle handle, Renderer renderer)
    {
        if (renderer == null)
            return false;
        var state = HistoryAt(ref handle, renderer);
        // No history means not live either, so neither branch below could hold.
        if (state == null)
            return false;
        // A live and a history-only uncertain follower both answer with hidden-ness.
        if (state.Follower && state.Uncertain && !state.Transferred)
            return !renderer.enabled || renderer.forceRenderingOff;
        return _retainedDetails.TryGetValue(renderer, out var active) && (!active.Follower || !renderer.enabled || renderer.forceRenderingOff);
    }

    /// <summary>
    /// Hands a DRAWN uncertain follower to the engine: the follow request ends exactly as for a Hi-Z decision (<see cref="EndUncertain"/>: no flag written
    /// while drawn, baseline untouched, state Transferred, removed from the live set), so the engine's Hide is the only owner. The engine hands the renderer
    /// back through <see cref="FollowUncertainAt"/> after its restore.
    /// </summary>
    /// <param name="renderer">The renderer.</param>
    /// <returns>False for hidden, startup or unfollowed renderers.</returns>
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

    /// <summary>True when the renderer is live, hidden and its ownership validates; validation relinquishes a property another owner changed.</summary>
    /// <param name="renderer">The renderer.</param>
    internal bool HasRetainedHidden(Renderer renderer)
    {
        return renderer != null && _retainedDetails.TryGetValue(renderer, out var state) &&
            ValidateRetainedOwnership(renderer, state) && (!renderer.enabled || renderer.forceRenderingOff);
    }

    /// <summary>
    /// O(1): the gate's own live hide of this detail is still in place: a startup-retained detail or uncertain follower whose flag the gate wrote and still
    /// owns, or a PC proxy the handoff suppressed with <c>enabled=false</c> for the whole D boundary. Pure query: never validates, relinquishes or writes.
    /// </summary>
    /// <param name="renderer">The renderer.</param>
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

    /// <summary>
    /// Transfers a live hidden detail to the engine's ownership: its expected flags become visible, it is marked Transferred and leaves the live set. A
    /// follower transfers only inside the engine's explicit Hi-Z-occluded claim bracket; ordinary revalidation never turns an uncertain follow into engine ownership.
    /// </summary>
    /// <param name="renderer">The renderer.</param>
    /// <returns>True when the detail was claimed.</returns>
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

    /// <summary>
    /// Marks a drawn startup-retained detail as transferred to the engine's visible lane; a follower stays followed. While retention is suspended an
    /// eligible drawn detail is adopted from history so resumption skips it.
    /// </summary>
    /// <param name="renderer">The renderer.</param>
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

    /// <summary>Marks startup flags of a transferred renderer as no longer owned, because the engine wrote them after the transfer.</summary>
    /// <param name="renderer">The renderer.</param>
    /// <param name="enabled">True to relinquish <c>enabled</c>.</param>
    /// <param name="forced">True to relinquish <c>forceRenderingOff</c>.</param>
    internal void RelinquishRetainedStartupFlags(Renderer renderer, bool enabled, bool forced)
    {
        if (renderer == null || !_retainedHistory.TryGetValue(renderer, out var state) || !state.Transferred)
            return;
        if (enabled)
            state.OwnEnabled = false;
        if (forced)
            state.OwnForced = false;
    }

    /// <summary>
    /// Releases a renderer a lifecycle owner is mutating: reveals what the gate still owns, tombstones PC details against later following, and relinquishes
    /// both flags. The native lifecycle is now authoritative, including future exit flags.
    /// </summary>
    /// <param name="renderer">The renderer; null is ignored.</param>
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
        if (!state.Transferred)
            ValidateAndReveal(renderer, state);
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

    /// <summary>Releases every renderer below a mutated owner, including omitted or unregistered descendants (an affected-owner walk, never a per-frame scan).</summary>
    /// <param name="owner">The mutated owner.</param>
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

    /// <summary>Reveals a renderer that has history, after validating ownership.</summary>
    /// <param name="renderer">The renderer.</param>
    /// <returns>False when the renderer has no history.</returns>
    internal bool RevealRetainedHistory(Renderer renderer)
    {
        if (!_retainedHistory.TryGetValue(renderer, out var state))
            return false;
        ValidateAndReveal(renderer, state);
        return true;
    }

    /// <summary>Hi-Z decided (visible, or occluded without an engine claim): the follow ends and the engine lane owns the renderer.</summary>
    /// <param name="renderer">The renderer.</param>
    internal void EndUncertain(Renderer renderer) => _followers.EndUncertain(renderer);

    /// <summary>
    /// <see cref="EndUncertain"/> for a slot's renderer: the history is resolved through the slot's memo, so a renderer that never followed (or whose follow
    /// already ended) costs no dictionary lookup.
    /// </summary>
    /// <param name="handle">The slot's memo.</param>
    /// <param name="renderer">The slot's renderer.</param>
    internal void EndUncertainAt(ref SlotHandle handle, Renderer renderer)
    {
        if (renderer == null)
            return;
        var state = HistoryAt(ref handle, renderer);
        if (state == null || !state.Follower || state.Transferred)
            return;
        _followers.EndUncertain(renderer);
    }

    /// <summary>Hi-Z reported an unowned <see cref="PcGeometryGate.CanDisable"/> detail uncertain/outside: live PC desired visibility decides it.</summary>
    /// <param name="handle">The slot's memo; refreshed when the follow creates the renderer's history.</param>
    /// <param name="renderer">The slot's renderer.</param>
    internal void FollowUncertainAt(ref SlotHandle handle, Renderer renderer) => _followers.FollowUncertain(renderer, ref handle);

    #endregion

    #region Paced update and fail-open

    /// <summary>Fails retained details open when the observed gameplay camera is lost or replaced.</summary>
    /// <param name="camera">The current gameplay camera.</param>
    internal void CheckRetainedCamera(Camera camera)
    {
        if ((_retainedDetails.Count > 0 || _followers.TrackedCount > 0 || _readiness.Suspended) && (camera == null || !ReferenceEquals(camera, _gate.DecodeCamera)))
            FailOpenRetained("gameplay camera observer lost or replaced");
    }

    /// <summary>
    /// The paced per-frame step. Fails open (and stops retention) on camera loss, topology change or any error; on lost decode readiness it aborts the
    /// passes, reveals followers at once and lets the readiness state suspend startup retention; otherwise it re-arms, then runs one fixed-budget
    /// startup pass and, only while that stays healthy, the follower pass.
    /// </summary>
    /// <param name="now">Realtime seconds.</param>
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
        _retainedRefresh.BeginSlice();
        // Exactly one fixed budget, even after a hitch or several completed generations.
        for (int step = 0; step < RetainedStepsPerFrame; step++)
        {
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
        }

        _readiness.ConfirmReady();
        return true;
    }

    /// <summary>Stops retention permanently for this boundary: releases every startup hide and follower, clears the ledger and logs the reason once. Provenance stays in history.</summary>
    /// <param name="reason">The failure text.</param>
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

    /// <summary>Restores a renderer's captured baseline, writing only properties the gate still owns whose live value is still the one it expects.</summary>
    /// <param name="renderer">The renderer.</param>
    /// <returns>False when the renderer has no history.</returns>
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
        {
            if (pair.Key != null)
                RestoreRetainedBaseline(pair.Key);
        }

        ClearRetainedDetails();
    }

    /// <summary>Starts a boundary: clears the ledger and history, the counters, the readiness failure and the follower counters.</summary>
    internal void ResetRetainedBoundary()
    {
        ClearRetainedDetails();
        _retainedRefreshPasses = _retainedReveals = _retainedRehides = _retainedVetoOnlyReveals = 0;
        _readiness.ResetBoundary();
        _followers.ResetCounters();
    }

    /// <summary>Clears the ledger, history, order, refresh cursor and per-boundary readiness and follower state; counters survive until <see cref="ResetRetainedBoundary"/>.</summary>
    internal void ClearRetainedDetails()
    {
        _retainedDetails.Clear();
        _retainedHistory.Clear();
        _historyEpoch++;
        _retainedOrder.Clear();
        _retainedRefresh = null;
        _retainedGroupCounter = null;
        _buildingRetainedSources = false;
        _readiness.ClearBoundary();
        _followers.ClearBoundary();
    }

    #endregion
}
