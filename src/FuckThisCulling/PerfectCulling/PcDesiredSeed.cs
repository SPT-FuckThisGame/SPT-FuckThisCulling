using System;
using System.Collections.Generic;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;
using static FuckThisCulling.PerfectCulling.PcGeometryGate;
using RetainedSource = FuckThisCulling.PerfectCulling.PcRetainedDetails.RetainedSource;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// The desired-visibility seed of the D handoff: which gameplay camera the decode observer follows, when the completed desired decode is ready, and
/// the per-renderer visibility Perfect Culling wants (all sources combine with AND). Owned by <see cref="PcGeometryGate"/>; main thread only.
/// </summary>
internal sealed class PcDesiredSeed
{
    private readonly PcGeometryGate _gate;
    private readonly Dictionary<Renderer, bool> _desiredVisibility = [];
    private readonly HashSet<Renderer> _seedSharedMixed = [];
    private Camera _decodeCamera;
    private double _seedWaitStart = double.NaN;
    private double _seedWaited;
    private bool _desiredSeedRequested;
    private bool _useDesiredSeed;
    private string _seedFallback = "decode readiness not observed";
    private long _seedDecodeGeneration;
    private int _seedCell = -1;
    private int _seedGroupsVisible;
    private int _seedGroupsTotal;

    /// <summary>Binds the seed to its gate.</summary>
    /// <param name="gate">The owning gate.</param>
    internal PcDesiredSeed(PcGeometryGate gate) => _gate = gate;

    /// <summary>Whether the handoff seeds hides from Perfect Culling's desired visibility instead of the applied renderer flags.</summary>
    internal bool UseDesiredSeed => _useDesiredSeed;

    /// <summary>The gameplay camera the decode observer follows; null before the gate observed one.</summary>
    internal Camera DecodeCamera => _decodeCamera;

    #region Observation and readiness

    /// <summary>Whether the camera is already the observed gameplay camera.</summary>
    /// <param name="camera">The camera.</param>
    internal bool IsObserving(Camera camera) => ReferenceEquals(camera, _decodeCamera);

    /// <summary>Adopts the camera as the observed gameplay camera and restarts the readiness wait.</summary>
    /// <param name="camera">The gameplay camera.</param>
    internal void BeginObserving(Camera camera)
    {
        _decodeCamera = camera;
        _seedWaitStart = double.NaN;
        _desiredSeedRequested = false;
    }

    /// <summary>Evaluates the desired decode readiness for the observed camera; true once ready or once the wait timed out.</summary>
    /// <param name="now">The current time in seconds.</param>
    /// <param name="camera">The gameplay camera the caller wants to hand off.</param>
    /// <param name="windowStart">The start of the wait window, or NaN to start at <paramref name="now"/>.</param>
    /// <param name="preparedComponents">The gate's prepared cross-scene groups, or null.</param>
    /// <param name="preparedLayout">The gate's prepared PC layout.</param>
    internal bool SeedReady(double now, Camera camera, double windowStart, PerfectCullingCrossSceneGroup[] preparedComponents, PcLayout preparedLayout)
    {
        if (double.IsNaN(_seedWaitStart))
            _seedWaitStart = double.IsNaN(windowStart) ? now : windowStart;
        _seedWaited = Math.Max(0d, now - _seedWaitStart);
        bool decoded = PcDecodeObserver.DesiredReadyAt(camera.transform.position, out _seedDecodeGeneration, out _seedCell, out _seedFallback);
        bool ready = ReferenceEquals(camera, _decodeCamera) && decoded;
        if (!ReferenceEquals(camera, _decodeCamera))
            _seedFallback = "gameplay camera not active";
        if (ready && preparedComponents != null)
        {
            foreach (var component in preparedComponents)
            {
                if (!SceneObject(component) || !component.AllowAdaptiveGridMapping)
                    continue;
                lock (preparedLayout.VisibilityLock.GetValue(component))
                {
                    if (!PcDecodeObserver.GroupDecoded(component, preparedLayout.GroupCounterAccessor(component)))
                    {
                        ready = false;
                        _seedFallback = "cross-scene group has no matching completed decode";
                        break;
                    }
                }
            }
        }

        _desiredSeedRequested = ready;
        return SeedWaitDecision(ready, _seedWaited);
    }

    /// <summary>Drops every captured value and the observed camera, as the topology is forgotten.</summary>
    internal void Forget()
    {
        _desiredVisibility.Clear();
        _seedSharedMixed.Clear();
        _decodeCamera = null;
        _seedWaitStart = double.NaN;
        _desiredSeedRequested = _useDesiredSeed = false;
    }

    #endregion

    #region Desired visibility capture

    /// <summary>
    /// Decides at the ownership boundary whether the desired decode is usable, then captures it.
    /// </summary>
    /// <param name="components">The cross-scene group components.</param>
    /// <param name="switchers">The distance switchers.</param>
    /// <param name="layout">The PC reflection layout.</param>
    internal void Begin(PerfectCullingCrossSceneGroup[] components, ScreenDistanceSwitcher[] switchers, PcLayout layout)
    {
        _useDesiredSeed = _desiredSeedRequested && _decodeCamera != null &&
            PcDecodeObserver.DesiredReadyAt(_decodeCamera.transform.position, out _seedDecodeGeneration, out _seedCell, out _seedFallback);
        CaptureDesiredVisibility(components, switchers, layout);
    }

    /// <summary>Recaptures the desired visibility, or turns the seed off when the decode is no longer ready.</summary>
    /// <param name="components">The gate's prepared cross-scene groups.</param>
    /// <param name="switchers">The gate's prepared switchers.</param>
    /// <param name="layout">The gate's prepared PC layout.</param>
    internal void Refresh(PerfectCullingCrossSceneGroup[] components, ScreenDistanceSwitcher[] switchers, PcLayout layout)
    {
        if (!_useDesiredSeed)
            return;
        if (_decodeCamera != null && !PcDecodeObserver.DesiredReadyAt(_decodeCamera.transform.position, out _seedDecodeGeneration, out _seedCell, out _seedFallback))
        {
            _useDesiredSeed = false;
            return;
        }
        CaptureDesiredVisibility(components, switchers, layout);
    }

    /// <summary>Whether Perfect Culling's desired visibility hides the renderer; false when the seed is off or the renderer has no entry.</summary>
    /// <param name="renderer">The renderer.</param>
    internal bool DesiredHidden(Renderer renderer) => _useDesiredSeed && _desiredVisibility.TryGetValue(renderer, out bool visible) && !visible;

    // Native writers compose: bake-group occlusion writes renderer.enabled, switcher content writes
    // forceRenderingOff and static cells write LODGroup.enabled. Shared bake groups are last-writer-wins
    // (UpdateSwitchQueues deactivates before activating, and a group that stays visible never rewrites),
    // so from a converged state any non-visible group hides a shared renderer. Every source therefore
    // combines with AND; over-hides are corrected by Hi-Z's immediate visible/uncertain reveal.
    private void AddDesiredMembership(Renderer renderer, bool visible, bool bakeGroup = false, RetainedSource source = default)
    {
        if (renderer == null || !_gate.IsPcDetail(renderer))
            return;
        if (_gate.Retained.BuildingSources)
            _gate.Retained.AddMembershipSource(renderer, source);
        // Membership-only capture (retained/follower sources) must never rewrite the seed's desired map or counters.
        if (_gate.Retained.BuildingSources)
            return;
        if (_desiredVisibility.TryGetValue(renderer, out bool previous))
        {
            if (bakeGroup && previous != visible)
                _seedSharedMixed.Add(renderer);
            visible &= previous;
        }
        _desiredVisibility[renderer] = visible;
    }

    private void AddDesiredGroup(PerfectCullingBakeGroup group, bool visible, bool bakeGroup = false, RetainedSource source = default)
    {
        // Toggle consumes the live RuntimeGroupData prefix, not spare array capacity.
        var content = group.RuntimeGroupData;
        if (content != null)
        {
            for (int i = 0; i < group.runtimeGroupDataSize; i++)
                AddDesiredMembership(content[i].Renderer, visible, bakeGroup, source);
        }
        else
        {
            foreach (var renderer in group.renderers ?? [])
                AddDesiredMembership(renderer, visible, bakeGroup, source);
        }
    }

    /// <summary>Captures every source's desired visibility, or only the retained membership while the retained sources are being built.</summary>
    /// <param name="components">The cross-scene group components.</param>
    /// <param name="switchers">The distance switchers.</param>
    /// <param name="layout">The PC reflection layout.</param>
    internal void CaptureDesiredVisibility(PerfectCullingCrossSceneGroup[] components, ScreenDistanceSwitcher[] switchers, PcLayout layout)
    {
        var retained = _gate.Retained;
        if (!retained.BuildingSources)
        {
            _desiredVisibility.Clear();
            _seedSharedMixed.Clear();
            _seedGroupsVisible = _seedGroupsTotal = 0;
        }
        foreach (var component in components ?? [])
        {
            if (!SceneObject(component))
                continue;
            lock (layout.VisibilityLock.GetValue(component))
            {
                int counter = layout.GroupCounterAccessor(component);
                if (component.AllowAdaptiveGridMapping && (retained.BuildingSources || _useDesiredSeed) && !PcDecodeObserver.GroupDecoded(component, counter))
                {
                    if (retained.BuildingSources)
                    {
                        retained.MarkMembershipUndecoded();
                    }
                    else
                    {
                        _useDesiredSeed = false;
                        _seedFallback = "cross-scene group has no matching completed decode";
                    }
                }
                foreach (var group in component.bakeGroups ?? [])
                {
                    if (group == null)
                        continue;
                    bool visible = group.updateCounter == counter;
                    if (!retained.BuildingSources)
                    {
                        _seedGroupsTotal++;
                        if (visible)
                            _seedGroupsVisible++;
                    }
                    AddDesiredGroup(group, visible, true, new RetainedSource { Component = component, Group = group });
                }
            }
        }
        // Switcher and static-cell sources can hide but never reveal what bake groups hide.
        foreach (var switcher in switchers ?? [])
        {
            if (!SceneObject(switcher))
                continue;
            if (ScreenDistanceSwitcher.IsRuntimeModeUpdate)
            {
                // Runtime delegates address content groups which can live outside the switcher's
                // hierarchy. BakedLodContent overrides this callback with a no-op.
                foreach (var item in (IBakedLODDelegate[])layout.SwitcherDelegates.GetValue(switcher) ?? [])
                {
                    if (item is PerfectCullingCrossSceneContent content && content is not BakedLodContent && content.RuntimeCullingGroup != null)
                    {
                        foreach (var group in content._bakeGroups ?? [])
                        {
                            if (group != null)
                                AddDesiredGroup(group, !switcher.IsAutocullVisible, false, new RetainedSource { Switcher = switcher });
                        }
                    }
                }
            }
            else
            {
                // Native Show(proxyVisible) forces detail children OFF when the proxy is visible.
                foreach (var renderer in switcher.GetComponentsInChildren<MeshRenderer>(true))
                    AddDesiredMembership(renderer, !switcher.IsAutocullVisible, false, new RetainedSource { Switcher = switcher });
            }
        }
        // Content-switcher static entries carry eligibility independently of the bake-group queues.
        // A null native list_0 (before PrepareStaticContent and after Dispose) walks as empty; UpdateStaticObjects skips it too.
        foreach (var cell in PcLodGroupOwnership.StaticCellWalk.Open())
        {
            foreach (var lodGroup in cell._lodGroups)
            {
                if (SceneObject(lodGroup))
                {
                    foreach (var lod in lodGroup.GetLODs())
                    {
                        foreach (var renderer in lod.renderers)
                            AddDesiredMembership(renderer, cell.IsAutocullVisible, false, new RetainedSource { Cell = cell });
                    }
                }
            }
        }
    }

    #endregion

    #region Status

    /// <summary>The seed part of the gate's status line after a reconcile that kept visibility.</summary>
    /// <param name="seedHidden">Details the handoff hid.</param>
    /// <param name="appliedHidden">Details whose applied flags were hidden.</param>
    /// <param name="desiredHidden">Details Perfect Culling's desired visibility hides.</param>
    /// <param name="desiredOnlyHidden">Details hidden by the desired visibility alone.</param>
    internal string StatusSuffix(int seedHidden, int appliedHidden, int desiredHidden, int desiredOnlyHidden) =>
        $"; seed source={(_useDesiredSeed ? "pc-desired" : "applied-flags(fallback: " + _seedFallback + ")")}, " +
        $"groups desired-visible {_seedGroupsVisible}/{_seedGroupsTotal}, details hidden {seedHidden}, applied-hidden {appliedHidden}, " +
        $"desired-hidden {desiredHidden}, desired-only-hidden {desiredOnlyHidden}, shared-group-mixed {_seedSharedMixed.Count}, " +
        $"decode generation {_seedDecodeGeneration} cell {_seedCell}, waited {_seedWaited:F3} s";

    /// <summary>Forgets the shared-group diagnostics once the reconcile reported them.</summary>
    internal void ReleaseSharedMixed()
    {
        _seedSharedMixed.Clear();
        _seedSharedMixed.TrimExcess();
    }

    #endregion
}
