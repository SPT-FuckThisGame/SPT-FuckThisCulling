using System;
using System.Collections;
using FuckThisCulling.Diagnostics;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;
using static FuckThisCulling.PerfectCulling.PcGeometryGate;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// The handoff step between the snapshot and the first Hi-Z snapshot: reconciles every detail and proxy renderer against its captured baseline and the
/// desired-visibility seed, then settles the startup-hidden details the engine did not claim. Writes only flags the gate owns; every Renderer write is
/// followed by <see cref="NativeWriteTrace.Record"/>.
/// </summary>
internal sealed class PcHandoff
{
    private readonly PcGeometryGate _gate;
    private readonly PcSnapshotCapture _capture;
    private int _restoredDetails;

    /// <summary>Binds the handoff to its gate and snapshot capture.</summary>
    /// <param name="gate">The owning gate.</param>
    /// <param name="capture">The gate's snapshot capture.</param>
    internal PcHandoff(PcGeometryGate gate, PcSnapshotCapture capture)
    {
        _gate = gate;
        _capture = capture;
    }

    #region Synchronous handoff

    /// <summary>
    /// The whole handoff in one call: collect (for caller-provided arrays), snapshot, light eligibility, drains, then reconcile. Runtime handoff runs the
    /// same steps budgeted, from the staged preparation.
    /// </summary>
    /// <param name="saved">The snapshot to fill.</param>
    /// <param name="components">The cross-scene group components.</param>
    /// <param name="switchers">The distance switchers.</param>
    /// <param name="layout">The PC reflection layout.</param>
    /// <param name="keepVisibility">Whether the seed hides stay in place.</param>
    internal void HandoffGeometry(Snapshot saved, PerfectCullingCrossSceneGroup[] components,
        ScreenDistanceSwitcher[] switchers, PcLayout layout, bool keepVisibility)
    {
        // Fixture callers may provide their own arrays; runtime reuses prepared topology.
        if (ReferenceEquals(components, _gate.PreparedComponents))
        {
            if (!_gate.TopologyValid)
                throw new InvalidOperationException("PC topology changed while pausing native writers.");
        }
        else
        {
            _gate.Collect(components, switchers, layout);
        }

        var snapshotWork = _capture.SnapshotGeometrySteps(saved);
        while (snapshotWork.MoveNext())
        { }
        _gate.Lights.PrepareLightEligibility(components, layout, saved);
        _gate.Analytics.PrepareAnalyticEligibility(components, layout, saved);
        DrainAndValidateLights(saved);
        ReconcileGeometry(saved, keepVisibility);
    }

    private void DrainAndValidateLights(Snapshot saved)
    {
        PcNativeDrain.DrainLightAutocull(saved);
        _gate.Lights.ValidateAllHistoricalOwnership(saved);
    }

    private int ReconcileGeometry(Snapshot saved, bool keepVisibility)
    {
        var work = ReconcileGeometrySteps(saved, keepVisibility);
        while (work.MoveNext())
        { }
        return _restoredDetails;
    }

    #endregion

    #region Reconcile

    /// <summary>
    /// Seeds the D boundary: details whose applied or desired visibility is hidden stay hidden (and become startup-hidden), the rest reveal; proxies
    /// are suppressed; disabled LODGroups are re-enabled; the gate status is written. Yields between bounded steps.
    /// </summary>
    /// <param name="saved">The snapshot holding every baseline.</param>
    /// <param name="keepVisibility">Whether the seed hides stay in place; false reveals everything and releases retained details first.</param>
    internal IEnumerator ReconcileGeometrySteps(Snapshot saved, bool keepVisibility)
    {
        _restoredDetails = 0;
        int appliedHidden = 0;
        int seedHidden = 0;
        int desiredHidden = 0;
        int desiredOnlyHidden = 0;
        var retainedDetails = _gate.Retained;
        if (!keepVisibility)
            retainedDetails.ReleaseForTopologyReconciliation();
        foreach (var renderer in _gate.Details)
        {
            if (renderer != null)
            {
                var retained = retainedDetails.History(renderer);
                if (retained != null && (retained.Transferred || !retained.OwnEnabled || !retained.OwnForced || !retainedDetails.ValidateRetainedOwnership(renderer, retained)))
                {
                    yield return null;
                    continue;
                }
                var original = saved.Renderers[renderer];
                bool applied = !original.Enabled || original.Forced;
                if (applied)
                    appliedHidden++;
                bool desired = _gate.Seed.DesiredHidden(renderer);
                if (desired)
                {
                    desiredHidden++;
                    if (!applied)
                        desiredOnlyHidden++;
                }
                // Desired visibility can over-report: native group toggles are last-writer-wins.
                // Never reveal PC hides at handoff; the first complete Hi-Z snapshot reveals
                // visible/uncertain details immediately without a cap (brief pop-in accepted).
                // Hidden occluders only remove depth, so retaining stale hides is conservative.
                // Desired-only seeds of PC details use PC's own enabled=false (renderer leaves Unity's cull scene);
                // details with other enabled writers keep forceRenderingOff. Engine ShadowsOnly preservation applies after the claim.
                bool hidden = applied || desired;
                if (keepVisibility && hidden)
                {
                    // Baseline was captured before any writes. Own newly hidden flags ourselves;
                    // never wait for PC's throttled renderer queue to catch up.
                    if (applied)
                    {
                        if (renderer.enabled != original.Enabled)
                        {
                            renderer.enabled = original.Enabled;
                            NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, original.Enabled ? 1 : 0);
                        }
                        if (renderer.forceRenderingOff != original.Forced)
                        {
                            renderer.forceRenderingOff = original.Forced;
                            NativeWriteTrace.Record(renderer, NativeWriteTrace.ForceRenderingOff, original.Forced ? 1 : 0);
                        }
                    }
                    else if (_gate.CanDisable(renderer))
                    {
                        if (renderer.enabled)
                        {
                            renderer.enabled = false;
                            NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, 0);
                        }
                    }
                    else if (!renderer.forceRenderingOff)
                    {
                        renderer.forceRenderingOff = true;
                        NativeWriteTrace.Record(renderer, NativeWriteTrace.ForceRenderingOff, 1);
                    }
                    seedHidden++;
                    _gate.HoldAtStartup(renderer);
                    _gate.SeedHandoffOutcome(renderer);
                }
                else
                {
                    if (applied)
                        _restoredDetails++;
                    if (!retainedDetails.RevealRetainedHistory(renderer))
                        ClearHideFlags(renderer);
                }
                if (retained != null)
                {
                    retained.ExpectedEnabled = renderer.enabled;
                    retained.ExpectedForced = renderer.forceRenderingOff;
                }
            }
            yield return null;
        }
        foreach (var renderer in _gate.Proxies)
        {
            if (renderer != null && renderer.enabled)
            {
                renderer.enabled = false;
                NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, 0);
            }
            // Proxies stay suppressed for the whole D boundary; tell the engine so their LODGroups can count them (HidesDetail).
            if (renderer != null && !renderer.enabled)
                _gate.HoldObserver?.DetailHidden(renderer);
            yield return null;
        }
        var lods = _gate.LodGroups.EnableLodGroupsSteps();
        while (lods.MoveNext())
            yield return null;
        _gate.SetStatus($"PC geometry off: writers={saved.Writers.Count}, details={_gate.Details.Count}, proxies={_gate.Proxies.Count}, " +
            $"lights={saved.LightAutocull.Count}, restoredSuppressedDetails={_restoredDetails}, startupHidden={_gate.StartupHidden.Count}");
        if (keepVisibility)
            _gate.AppendStatus(_gate.Seed.StatusSuffix(seedHidden, appliedHidden, desiredHidden, desiredOnlyHidden));
        _gate.AppendStatus(_gate.LodGroups.LodGroupStatus);
        _gate.Seed.ReleaseSharedMixed();
    }

    #endregion

    #region Unclaimed startup details

    /// <summary>
    /// Settles the startup-hidden details the engine did not claim: retains them under the desired seed, or reveals them when the handoff fell back
    /// to applied flags. Yields between bounded steps.
    /// </summary>
    internal IEnumerator RestoreUnclaimedSteps()
    {
        foreach (var renderer in _gate.StartupHidden)
        {
            if (renderer != null)
            {
                if (_gate.Seed.UseDesiredSeed)
                {
                    _gate.Retained.RetainDetail(renderer);
                }
                else
                {
                    // Applied-flags fallback has no certified native desired state:
                    // preserve its previous fail-open unclaimed-detail policy.
                    ClearHideFlags(renderer);
                    _gate.RecordHandoffOutcome(renderer, "revealed-unclaimed");
                }
            }
            yield return null;
        }
        _gate.ClearStartupHidden();
        _gate.Retained.PrepareRetainedSources();
    }

    // Applied-flags reveal: a disabled LODGroup is re-enabled first (DetailDrawable), then both hide flags are cleared.
    private void ClearHideFlags(Renderer renderer)
    {
        if (!renderer.enabled || renderer.forceRenderingOff)
            _gate.HoldObserver?.DetailDrawable(renderer);
        if (!renderer.enabled)
        {
            renderer.enabled = true;
            NativeWriteTrace.Record(renderer, NativeWriteTrace.RendererEnabled, 1);
        }
        if (renderer.forceRenderingOff)
        {
            renderer.forceRenderingOff = false;
            NativeWriteTrace.Record(renderer, NativeWriteTrace.ForceRenderingOff, 0);
        }
    }

    #endregion
}
