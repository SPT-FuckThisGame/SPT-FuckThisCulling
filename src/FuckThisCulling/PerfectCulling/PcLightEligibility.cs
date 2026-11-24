using System;
using System.Collections;
using System.Collections.Generic;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// Follows the PC-baked lights (exact <c>CullingLightObject</c> and <c>CullingAdvancedLightObject</c>) of one gate and drives their native
/// eligibility (<c>IsAutocullVisible</c>) from the desired-visibility decode: a light is eligible when any of its bake groups is visible
/// (conservative OR, unlike native PC's last-writer-wins).
/// </summary>
/// <remarks>
/// Main-thread only. Original eligibility is captured into the gate's snapshot before any setter with side effects. Only changed eligibility is
/// written; native workers, distance/frustum/fade and component budgets keep running. If another owner changes a light's eligibility the plugin
/// relinquishes it instead of overwriting. Follower history survives topology rebuilds and fail-open for exact, ownership-aware restoration.
/// Readiness failure or timeout, gameplay-camera loss, topology change or an exception fails open: still-owned lights go eligible and following stops.
/// Refresh is paced by one budget per frame with no catch-up after a hitch.
/// </remarks>
internal sealed class PcLightEligibility
{
    #region Followed state

    /// <summary>One bake-group membership of a followed light, captured once per topology so refresh steps never re-read the component.</summary>
    private readonly struct LightSource
    {
        /// <summary>The cross-scene group component that owns <see cref="Group"/>.</summary>
        internal readonly PerfectCullingCrossSceneGroup Component;
        /// <summary>The bake group that lists the light.</summary>
        internal readonly PerfectCullingBakeGroup Group;
        /// <summary>The component's visibility-queue lock, held while the group's visibility is read.</summary>
        internal readonly object SyncRoot;

        /// <summary>Captures one membership.</summary>
        /// <param name="component">The owning cross-scene group component.</param>
        /// <param name="group">The bake group that lists the light.</param>
        /// <param name="syncRoot">The component's visibility-queue lock.</param>
        internal LightSource(PerfectCullingCrossSceneGroup component, PerfectCullingBakeGroup group, object syncRoot)
        {
            Component = component;
            Group = group;
            SyncRoot = syncRoot;
        }
    }

    /// <summary>
    /// One followed light: its captured memberships and the ownership bookkeeping of this plugin's writes.
    /// Only <see cref="PcLightEligibility"/> reaches it; the membership list never leaves it.
    /// </summary>
    private sealed class FollowedLight
    {
        private readonly List<LightSource> _sources = [];
        private bool _expectedVisible;
        private bool _owned = true;
        private bool _drainOwned;

        /// <summary>Starts following a light.</summary>
        /// <param name="expectedVisible">The light's native eligibility at first sight.</param>
        internal FollowedLight(bool expectedVisible)
        {
            _expectedVisible = expectedVisible;
        }

        /// <summary>The eligibility this plugin last wrote, or the native value at first sight; a different native value means another owner took the light.</summary>
        internal bool ExpectedVisible => _expectedVisible;

        /// <summary>Whether this plugin still owns the light's eligibility.</summary>
        internal bool Owned => _owned;

        /// <summary>Whether a written light was relinquished and its displaced native worker still needs draining.</summary>
        internal bool DrainOwned => _drainOwned;

        /// <summary>The number of captured memberships.</summary>
        internal int SourceCount => _sources.Count;

        /// <summary>The captured membership at <paramref name="index"/>, in capture order.</summary>
        internal LightSource SourceAt(int index) => _sources[index];

        /// <summary>Appends a captured membership.</summary>
        /// <param name="source">The membership.</param>
        internal void AddSource(in LightSource source) => _sources.Add(source);

        /// <summary>Drops every membership so a topology rebuild can capture them again.</summary>
        internal void ClearSources() => _sources.Clear();

        /// <summary>Records the eligibility this plugin is about to write.</summary>
        /// <param name="visible">The written eligibility.</param>
        internal void Expect(bool visible) => _expectedVisible = visible;

        /// <summary>Stops owning the light's eligibility because another owner changed it.</summary>
        internal void Relinquish() => _owned = false;

        /// <summary>Records that a written light was relinquished and its displaced native worker still needs draining.</summary>
        internal void MarkDrainOwned() => _drainOwned = true;
    }

    #endregion

    private readonly PcGeometryGate _gate;
    private readonly Dictionary<CullingObject, FollowedLight> _lightSources = [];
    // History survives topology rebuilds and fail-open, for exact, ownership-aware restoration.
    private readonly Dictionary<CullingObject, FollowedLight> _lightHistory = [];
    private readonly List<CullingObject> _lightOrder = [];
    private Func<PerfectCullingCrossSceneGroup, int> _lightGroupCounter;
    private LightRefreshCursor _lightRefresh;
    private long _lightGeneration = -1;
    private long _lightRefreshPasses;
    private long _lightEnables;
    private long _lightDisables;
    private long _lightRelinquished;
    private int _lightFollowed;
    private bool _lightStopped;
    private string _lightFailure;
    private double _lightNotReadySince = double.NaN;
    private const int LightStepsPerFrame = 512;
    /// <summary>The status suffix (beginning with <c>"; "</c>): lights followed, passes, enables, disables, relinquished and the fail-open reason or <c>none</c>.</summary>
    internal string LightStatus => $"; lights followed {_lightFollowed}, light passes={_lightRefreshPasses}, enables={_lightEnables}, " +
        $"disables={_lightDisables}, relinquished={_lightRelinquished}, light fail-open={_lightFailure ?? "none"}";

    #region Membership and ownership

    /// <summary>Binds the follower to its gate.</summary>
    /// <param name="gate">The owning gate.</param>
    internal PcLightEligibility(PcGeometryGate gate)
    {
        _gate = gate;
    }

    /// <summary>
    /// Captures every baked light's bake-group memberships in the scene components and records each light's original eligibility in the snapshot
    /// before any setter runs, then (re)starts following. A light remembered from an earlier topology keeps its history and is re-validated. Any
    /// exception fails open.
    /// </summary>
    /// <param name="components">The cross-scene group components.</param>
    /// <param name="layout">The PC reflection layout; supplies the visibility locks and the compiled group counter.</param>
    /// <param name="saved">The snapshot that receives the light baselines.</param>
    internal void PrepareLightEligibility(PerfectCullingCrossSceneGroup[] components, PcLayout layout, PcGeometryGate.Snapshot saved)
    {
        _lightSources.Clear();
        _lightOrder.Clear();
        _lightRefresh = null;
        _lightFollowed = 0;
        _lightStopped = false;
        _lightGeneration = -1;
        _lightNotReadySince = double.NaN;
        try
        {
            // Compiled once per Layout; reflection would box every component counter read.
            _lightGroupCounter = layout.GroupCounterAccessor;
            foreach (var component in components ?? [])
            {
                if (!PcGeometryGate.SceneObject(component))
                    continue;
                object syncRoot = layout.VisibilityLock.GetValue(component);
                foreach (var group in component.bakeGroups ?? [])
                {
                    if (group == null)
                        continue;
                    foreach (var light in group.cullingLightObjects ?? [])
                    {
                        if (!(light is CullingLightObject || light is CullingAdvancedLightObject) || !PcGeometryGate.SceneObject(light))
                            continue;
                        saved.CaptureLight(light);
                        if (!_lightSources.TryGetValue(light, out var state))
                        {
                            if (!_lightHistory.TryGetValue(light, out state))
                            {
                                state = new FollowedLight(light.IsAutocullVisible);
                                _lightHistory.Add(light, state);
                            }
                            else
                            {
                                ValidateLightOwnership(light, state, saved);
                                state.ClearSources();
                            }
                            _lightSources.Add(light, state);
                            _lightOrder.Add(light);
                            if (state.Owned)
                                _lightFollowed++;
                        }
                        state.AddSource(new LightSource(component, group, syncRoot));
                    }
                }
            }
            _lightRefresh = new LightRefreshCursor(this);
        }
        catch (Exception error)
        {
            FailOpenLights("membership capture: " + error.GetType().Name + ": " + error.Message);
        }
    }

    private bool ValidateLightOwnership(CullingObject light, FollowedLight state, PcGeometryGate.Snapshot saved)
    {
        if (!state.Owned)
            return false;
        if (light != null && light.IsAutocullVisible == state.ExpectedVisible)
            return true;
        state.Relinquish();
        _lightRelinquished++;
        if (!_lightStopped && _lightFollowed > 0 && _lightSources.ContainsKey(light))
            _lightFollowed--;
        if (saved != null && saved.RelinquishLight(light))
            state.MarkDrainOwned();
        return false;
    }

    /// <summary>Validates one remembered light, if any, at the handoff light step.</summary>
    /// <param name="light">The light.</param>
    /// <param name="saved">The snapshot whose written set is relinquished on an ownership change.</param>
    internal void ValidateHistoricalOwnership(CullingObject light, PcGeometryGate.Snapshot saved)
    {
        if (_lightHistory.TryGetValue(light, out var state))
            ValidateLightOwnership(light, state, saved);
    }

    /// <summary>Validates every remembered light's ownership at handoff.</summary>
    /// <param name="saved">The snapshot whose written set is relinquished on an ownership change.</param>
    internal void ValidateAllHistoricalOwnership(PcGeometryGate.Snapshot saved)
    {
        foreach (var pair in _lightHistory)
            ValidateLightOwnership(pair.Key, pair.Value, saved);
    }

    /// <summary>
    /// Writes a followed light's native eligibility when it is still owned and the value changes, marking the light written in the snapshot first.
    /// The native continuation stays scheduled: distance/frustum/fade and component budgets remain native policy, and only handoff, fail-open and
    /// exit drain displaced workers.
    /// </summary>
    /// <param name="light">The followed light.</param>
    /// <param name="state">The light's current record in the followed set, which the paced cursor already holds.</param>
    /// <param name="visible">The wanted eligibility.</param>
    private void ApplyLightEligibility(CullingObject light, FollowedLight state, bool visible)
    {
        if (!ValidateLightOwnership(light, state, _gate.CurrentSnapshot))
            return;
        if (light.IsAutocullVisible == visible)
            return;
        _gate.CurrentSnapshot.MarkLightWritten(light);
        state.Expect(visible);
        // Keep the native continuation scheduled: distance/frustum/fade and component budgets
        // remain native policy. Only handoff, fail-open and exit drain displaced workers.
        light.SetAutocullVisibility(visible);
        if (visible)
            _lightEnables++;
        else
            _lightDisables++;
    }

    #endregion

    #region Refresh cursor

    /// <summary>
    /// One paced refresh pass over the followed lights, stepped with <see cref="MoveNext"/>. Each step visits one captured membership (or retires
    /// one dead/relinquished light). Native PC writes last-writer-wins; OR across all groups is deliberately conservative.
    /// </summary>
    private sealed class LightRefreshCursor : IEnumerator
    {
        private readonly PcLightEligibility _owner;
        private int _index;
        private int _sourceIndex;
        private bool _visible;
        private long _readGeneration = -1;
        private bool _running;
        private bool _interrupted;
        // Last component proven live in the current paced slice; reset by BeginSlice, never carried across frames.
        private PerfectCullingCrossSceneGroup _liveComponent;

        /// <summary>Whether a refresh pass is in progress; false once it completes, aborts or is stopped.</summary>
        internal bool Running => _running;

        /// <summary>Whether the last pass ended in <see cref="Abort"/> rather than completing.</summary>
        internal bool Interrupted => _interrupted;

        /// <summary>Ends the pass without marking it interrupted (fail-open).</summary>
        internal void Stop() => _running = false;

        /// <summary>Starts one synchronous run of <see cref="MoveNext"/> steps (one frame's budget): the liveness memo is dropped so every frame re-proves its components.</summary>
        internal void BeginSlice() => _liveComponent = null;

        /// <summary>Binds the cursor to its follower.</summary>
        /// <param name="owner">The follower whose lights it walks.</param>
        internal LightRefreshCursor(PcLightEligibility owner)
        {
            _owner = owner;
        }

        /// <summary>Always null; the cursor yields no values.</summary>
        public object Current => null;

        /// <summary>Starts a new pass from the first light.</summary>
        public void Reset()
        {
            _index = _sourceIndex = 0;
            _visible = false;
            _readGeneration = -1;
            _running = true;
            _interrupted = false;
        }

        /// <summary>Ends the pass as interrupted and clears the follower's generation so the next ready decode starts a new pass.</summary>
        internal void Abort()
        {
            _index = _sourceIndex = 0;
            _visible = false;
            _readGeneration = -1;
            _running = false;
            _interrupted = true;
            _owner._lightGeneration = -1;
        }
        /// <summary>Binds the pass to a decode generation; a different generation restarts the walk from the first light.</summary>
        /// <param name="generation">The current decode generation.</param>
        internal void ObserveGeneration(long generation)
        {
            if (generation == _readGeneration)
                return;
            _readGeneration = generation;
            _index = _sourceIndex = 0;
            _visible = false;
            _owner._lightGeneration = generation;
        }
        /// <summary>
        /// Advances one step: retires a dead or relinquished light, reads one membership's visibility, or applies the combined eligibility once a light's
        /// memberships are read. Aborts when a group has no matching complete decode or a replacement decode landed between membership reads.
        /// </summary>
        /// <returns>False when the pass completed or aborted; see <see cref="Interrupted"/>.</returns>
        public bool MoveNext()
        {
            if (_index >= _owner._lightOrder.Count)
            {
                _running = false;
                return false;
            }
            var light = _owner._lightOrder[_index];
            if (light == null || !_owner._lightSources.TryGetValue(light, out var state) || !state.Owned)
            {
                _index++;
                _sourceIndex = 0;
                _visible = false;
                return true;
            }
            if (_sourceIndex < state.SourceCount)
            {
                var source = state.SourceAt(_sourceIndex);
                if (!PcGeometryGate.TryGroupVisible(source.Component, source.Group, source.SyncRoot, _owner._lightGroupCounter, "light", ref _liveComponent, out bool sourceVisible))
                {
                    Abort();
                    return false;
                }
                _visible |= sourceVisible;
                _sourceIndex++;
            }
            if (_sourceIndex == state.SourceCount)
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
                _owner.ApplyLightEligibility(light, state, _visible);
                _index++;
                _sourceIndex = 0;
                _visible = false;
            }
            return true;
        }
    }

    #endregion

    #region Follower update and fail-open

    /// <summary>Fails open when the gameplay camera that observes the decode is lost or replaced.</summary>
    /// <param name="camera">The current gameplay camera.</param>
    internal void CheckLightCamera(Camera camera)
    {
        if (!_lightStopped && _lightFollowed > 0 && (camera == null || !ReferenceEquals(camera, _gate.DecodeCamera)))
            FailOpenLights("gameplay camera observer lost or replaced");
    }
    /// <summary>
    /// The per-frame follower step. Fails open when the gameplay camera or the topology is lost. While the desired decode is not ready it aborts the
    /// pass and waits up to <see cref="PcGeometryGate.ReadinessTimeout"/>. Otherwise it runs one budget of refresh steps, starting a new pass for
    /// each new decode generation, with no catch-up after a hitch or skipped generations.
    /// </summary>
    /// <param name="now">The current time in seconds.</param>
    internal void UpdateLightEligibility(double now)
    {
        if (_gate.CurrentSnapshot == null || _lightStopped || _lightFollowed == 0)
            return;
        try
        {
            if (_gate.DecodeCamera == null)
            {
                FailOpenLights("gameplay camera lost");
                return;
            }
            if (!_gate.TopologyValid)
            {
                FailOpenLights("PC topology changed");
                return;
            }
            if (!PcDecodeObserver.DesiredReady(out long generation, out _, out string reason))
            {
                _lightRefresh?.Abort();
                LightReadinessLost(now, reason);
                return;
            }
            if (_lightRefresh == null)
                return;
            if (!_lightRefresh.Running)
            {
                if (generation == _lightGeneration)
                    return;
                _lightGeneration = generation;
                _lightRefresh.Reset();
            }
            _lightRefresh.ObserveGeneration(generation);
            _lightRefresh.BeginSlice();
            // One budget only; no catch-up work after a hitch or skipped generations.
            for (int step = 0; step < LightStepsPerFrame; step++)
            {
                if (!_lightRefresh.MoveNext())
                {
                    if (_lightRefresh.Interrupted)
                    {
                        PcDecodeObserver.DesiredReady(out _, out _, out string interruptedReason);
                        LightReadinessLost(now, interruptedReason);
                        return;
                    }
                    _lightRefreshPasses++;
                    break;
                }
            }

            _lightNotReadySince = double.NaN;
        }
        catch (Exception error)
        {
            FailOpenLights(error.GetType().Name + ": " + error.Message);
        }
    }
    private void LightReadinessLost(double now, string reason)
    {
        if (double.IsNaN(_lightNotReadySince))
            _lightNotReadySince = now;
        if ((reason != null && reason.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0) || now - _lightNotReadySince >= PcGeometryGate.ReadinessTimeout)
            FailOpenLights(reason ?? "desired decode readiness timed out");
    }
    /// <summary>
    /// Stops following and releases every still-owned light to eligible, once. Lights whose eligibility another owner changed are left alone. A
    /// failing write keeps its journal entry so Restore can retry the native baseline.
    /// </summary>
    /// <param name="reason">The reason, logged and kept in the status.</param>
    internal void FailOpenLights(string reason)
    {
        if (_lightStopped)
            return;
        _lightStopped = true;
        _lightFailure = reason;
        if (_lightRefresh != null)
            _lightRefresh.Stop();
        foreach (var light in _lightOrder)
        {
            if (light == null || !_lightSources.TryGetValue(light, out var state))
                continue;
            try
            {
                if (!ValidateLightOwnership(light, state, _gate.CurrentSnapshot))
                    continue;
                _gate.CurrentSnapshot.MarkLightWritten(light);
                state.Expect(true);
                PcNativeDrain.SettleLightAutocull(light, true);
            }
            catch (Exception)
            {
                // Preserve the journal so Restore can retry the native baseline.
            }
        }
        _lightFollowed = 0;
        _gate.SafeLog("PC light eligibility failed open: " + reason + "; followed lights released, following stopped");
    }

    #endregion

    #region Restore and reset

    /// <summary>Whether Restore may write the light's original eligibility: false when another owner changed it since. A light never followed is restorable.</summary>
    /// <param name="light">The light.</param>
    /// <param name="saved">The snapshot whose written set is relinquished on an ownership change.</param>
    internal bool CanRestoreLight(CullingObject light, PcGeometryGate.Snapshot saved)
    {
        return !_lightHistory.TryGetValue(light, out var state) || ValidateLightOwnership(light, state, saved);
    }
    /// <summary>Whether Restore must drain the light's native worker: the gate wrote or drained it, or it was relinquished with a displaced worker still pending.</summary>
    /// <param name="light">The light.</param>
    /// <param name="saved">The snapshot holding the written set.</param>
    internal bool NeedsLightDrain(CullingObject light, PcGeometryGate.Snapshot saved)
    {
        return saved.IsLightWritten(light) ||
            _lightHistory.TryGetValue(light, out var state) && state.DrainOwned;
    }
    /// <summary>Clears all following state and the status counters and failure; called when a new handoff starts.</summary>
    internal void ResetLightEligibility()
    {
        ClearLightEligibility();
        _lightRefreshPasses = _lightEnables = _lightDisables = _lightRelinquished = 0;
        _lightFailure = null;
    }
    /// <summary>Clears all following state, including the history, but keeps the status counters; called after Restore.</summary>
    internal void ClearLightEligibility()
    {
        _lightSources.Clear();
        _lightHistory.Clear();
        _lightOrder.Clear();
        _lightRefresh = null;
        _lightGroupCounter = null;
        _lightStopped = false;
        _lightGeneration = -1;
        _lightFollowed = 0;
        _lightNotReadySince = double.NaN;
    }

    #endregion
}
