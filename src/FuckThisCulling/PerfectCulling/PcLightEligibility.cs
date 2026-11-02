using System;
using System.Collections;
using System.Collections.Generic;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;

namespace FuckThisCulling.PerfectCulling;

internal sealed class PcLightEligibility
{
    internal struct LightSource
    {
        internal PerfectCullingCrossSceneGroup Component;
        internal PerfectCullingBakeGroup Group;
        internal object SyncRoot;
    }
    internal sealed class FollowedLight
    {
        internal bool ExpectedVisible;
        internal bool Owned = true;
        internal bool DrainOwned;
        internal readonly List<LightSource> Sources = new List<LightSource>();
    }
    private readonly PcGeometryGate _gate;
    private readonly Dictionary<CullingObject, FollowedLight> _lightSources = new Dictionary<CullingObject, FollowedLight>();
    // History survives topology rebuilds and fail-open, for exact, ownership-aware restoration.
    private readonly Dictionary<CullingObject, FollowedLight> _lightHistory = new Dictionary<CullingObject, FollowedLight>();
    private readonly List<CullingObject> _lightOrder = new List<CullingObject>();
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
    internal string LightStatus => $"; lights followed {_lightFollowed}, light passes={_lightRefreshPasses}, enables={_lightEnables}, " +
        $"disables={_lightDisables}, relinquished={_lightRelinquished}, light fail-open={_lightFailure ?? "none"}";

    internal PcLightEligibility(PcGeometryGate gate)
    {
        _gate = gate;
    }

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
            foreach (var component in components ?? Array.Empty<PerfectCullingCrossSceneGroup>())
            {
                if (!PcGeometryGate.SceneObject(component))
                    continue;
                object syncRoot = layout.VisibilityLock.GetValue(component);
                foreach (var group in component.bakeGroups ?? Array.Empty<PerfectCullingBakeGroup>())
                {
                    if (group == null)
                        continue;
                    foreach (var light in group.cullingLightObjects ?? Array.Empty<CullingObject>())
                    {
                        if (!(light is CullingLightObject || light is CullingAdvancedLightObject) || !PcGeometryGate.SceneObject(light))
                            continue;
                        if (!saved.LightAutocull.ContainsKey(light))
                            saved.LightAutocull.Add(light, light.IsAutocullVisible);
                        if (!_lightSources.TryGetValue(light, out var state))
                        {
                            if (!_lightHistory.TryGetValue(light, out state))
                            {
                                state = new FollowedLight { ExpectedVisible = light.IsAutocullVisible };
                                _lightHistory.Add(light, state);
                            }
                            else
                            {
                                ValidateLightOwnership(light, state, saved);
                                state.Sources.Clear();
                            }
                            _lightSources.Add(light, state);
                            _lightOrder.Add(light);
                            if (state.Owned)
                                _lightFollowed++;
                        }
                        state.Sources.Add(new LightSource { Component = component, Group = group, SyncRoot = syncRoot });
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

    internal bool ValidateLightOwnership(CullingObject light, FollowedLight state, PcGeometryGate.Snapshot saved)
    {
        if (!state.Owned)
            return false;
        if (light != null && light.IsAutocullVisible == state.ExpectedVisible)
            return true;
        state.Owned = false;
        _lightRelinquished++;
        if (!_lightStopped && _lightFollowed > 0 && _lightSources.ContainsKey(light))
            _lightFollowed--;
        if (saved != null && saved.WrittenLights.Remove(light))
            state.DrainOwned = true;
        return false;
    }

    // Validates one remembered light, if any, at the handoff light step.
    internal void ValidateHistoricalOwnership(CullingObject light, PcGeometryGate.Snapshot saved)
    {
        if (_lightHistory.TryGetValue(light, out var state))
            ValidateLightOwnership(light, state, saved);
    }

    internal void ValidateAllHistoricalOwnership(PcGeometryGate.Snapshot saved)
    {
        foreach (var pair in _lightHistory)
            ValidateLightOwnership(pair.Key, pair.Value, saved);
    }

    internal void ApplyLightEligibility(CullingObject light, bool visible)
    {
        if (!_lightSources.TryGetValue(light, out var state) || !ValidateLightOwnership(light, state, _gate.CurrentSnapshot))
            return;
        if (light.IsAutocullVisible == visible)
            return;
        _gate.CurrentSnapshot.WrittenLights.Add(light);
        state.ExpectedVisible = visible;
        // Keep the native continuation scheduled: distance/frustum/fade and component budgets
        // remain native policy. Only handoff, fail-open and exit drain displaced workers.
        light.SetAutocullVisibility(visible);
        if (visible)
            _lightEnables++;
        else
            _lightDisables++;
    }

    // Each step visits one captured membership (or retires one dead/relinquished light).
    // Native PC writes last-writer-wins; OR across all groups is deliberately conservative.
    private sealed class LightRefreshCursor : IEnumerator
    {
        private readonly PcLightEligibility _owner;
        private int _index;
        private int _sourceIndex;
        private bool _visible;
        private long _readGeneration = -1;
        internal bool Running;
        internal bool Interrupted;

        internal LightRefreshCursor(PcLightEligibility owner)
        {
            _owner = owner;
        }

        public object Current => null;

        public void Reset()
        {
            _index = _sourceIndex = 0;
            _visible = false;
            _readGeneration = -1;
            Running = true;
            Interrupted = false;
        }

        internal void Abort()
        {
            _index = _sourceIndex = 0;
            _visible = false;
            _readGeneration = -1;
            Running = false;
            Interrupted = true;
            _owner._lightGeneration = -1;
        }
        internal void ObserveGeneration(long generation)
        {
            if (generation == _readGeneration)
                return;
            _readGeneration = generation;
            _index = _sourceIndex = 0;
            _visible = false;
            _owner._lightGeneration = generation;
        }
        public bool MoveNext()
        {
            if (_index >= _owner._lightOrder.Count)
            {
                Running = false;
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
            if (_sourceIndex < state.Sources.Count)
            {
                var source = state.Sources[_sourceIndex];
                if (!PcGeometryGate.TryGroupVisible(source.Component, source.Group, source.SyncRoot, _owner._lightGroupCounter, "light", out bool sourceVisible))
                {
                    Abort();
                    return false;
                }
                _visible |= sourceVisible;
                _sourceIndex++;
            }
            if (_sourceIndex == state.Sources.Count)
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
                _owner.ApplyLightEligibility(light, _visible);
                _index++;
                _sourceIndex = 0;
                _visible = false;
            }
            return true;
        }
    }

    internal void CheckLightCamera(Camera camera)
    {
        if (!_lightStopped && _lightFollowed > 0 && (camera == null || !ReferenceEquals(camera, _gate.DecodeCamera)))
            FailOpenLights("gameplay camera observer lost or replaced");
    }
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
            // One budget only; no catch-up work after a hitch or skipped generations.
            for (int step = 0; step < LightStepsPerFrame; step++)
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
    internal void FailOpenLights(string reason)
    {
        if (_lightStopped)
            return;
        _lightStopped = true;
        _lightFailure = reason;
        if (_lightRefresh != null)
            _lightRefresh.Running = false;
        foreach (var light in _lightOrder)
        {
            if (light == null || !_lightSources.TryGetValue(light, out var state))
                continue;
            try
            {
                if (!ValidateLightOwnership(light, state, _gate.CurrentSnapshot))
                    continue;
                _gate.CurrentSnapshot.WrittenLights.Add(light);
                state.ExpectedVisible = true;
                PcGeometryGate.SettleLightAutocull(light, true);
            }
            catch (Exception)
            {
                // Preserve the journal so Restore can retry the native baseline.
            }
        }
        _lightFollowed = 0;
        _gate.SafeLog("PC light eligibility failed open: " + reason + "; followed lights released, following stopped");
    }
    internal bool CanRestoreLight(CullingObject light, PcGeometryGate.Snapshot saved)
    {
        return !_lightHistory.TryGetValue(light, out var state) || ValidateLightOwnership(light, state, saved);
    }
    internal bool NeedsLightDrain(CullingObject light, PcGeometryGate.Snapshot saved)
    {
        return saved.WrittenLights.Contains(light) ||
            _lightHistory.TryGetValue(light, out var state) && state.DrainOwned;
    }
    internal void ResetLightEligibility()
    {
        ClearLightEligibility();
        _lightRefreshPasses = _lightEnables = _lightDisables = _lightRelinquished = 0;
        _lightFailure = null;
    }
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
}
