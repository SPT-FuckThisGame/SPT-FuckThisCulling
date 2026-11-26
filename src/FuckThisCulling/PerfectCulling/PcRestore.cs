using System;
using System.Linq;
using FuckThisCulling.Diagnostics;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using UnityEngine.Rendering;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// Returns Perfect Culling to the exact native state the gate's snapshot captured. The order is an invariant and must not change: native light
/// eligibility, then analytic-source eligibility, then the renderer baselines, then the bake groups, then (always, in the finally block) the
/// LODGroups, the global freezes, the static writers and last the camera writers. Every failure is counted and never stops the remaining restore steps.
/// </summary>
internal sealed class PcRestore
{
    private readonly PcGeometryGate _gate;

    /// <summary>Binds the restore to its gate.</summary>
    /// <param name="gate">The owning gate.</param>
    internal PcRestore(PcGeometryGate gate) => _gate = gate;

    /// <summary>
    /// Restores every captured native value and releases the gate's global freezes; a no-op when no snapshot is held. Safe on every exit, failure and
    /// cancellation path, and for objects that were destroyed since the snapshot.
    /// </summary>
    internal void Restore()
    {
        _gate.ClearStartupHidden();
        var saved = _gate.CurrentSnapshot;
        if (saved == null)
            return;
        // The baseline writes below make hidden details drawable: every disabled LODGroup is re-enabled first.
        _gate.HoldObserver?.AllDetailsDrawable();
        int destroyedRenderers = 0;
        int destroyedWriters = 0;
        int destroyedLights = 0;
        int destroyedAnalytics = 0;
        int failures = 0;
        int mismatches = 0;
        bool liveGrid = PcWriterSuppression.IsInstalledBy(_gate);
        try
        {
            // Unlike the old all-writers freeze, dynamic jobs can have run since engagement.
            // Keep interception active until they settle and the final native renderer flags are restored.
            if (liveGrid)
            {
                try
                {
                    _gate.RefreshPreparedWriters();
                    _gate.DrainPreparedWriters(saved);
                }
                catch (Exception)
                {
                    failures++;
                }
            }
            // Restore native eligibility before final renderer flags, and always before PC writers resume.
            foreach (var pair in saved.LightAutocull)
            {
                if (pair.Key == null)
                {
                    destroyedLights++;
                    continue;
                }
                if (!_gate.Lights.NeedsLightDrain(pair.Key, saved))
                    continue;
                try
                {
                    // Even a relinquished light can retain a displaced/replacement worker.
                    // Finish its native component writes without changing external eligibility
                    // before restoring final renderer baselines.
                    PcNativeDrain.DrainNativeLightWorker(pair.Key, PcLayout.NativeLightLayout.Worker);
                    if (!saved.IsLightWritten(pair.Key) || !_gate.Lights.CanRestoreLight(pair.Key, saved))
                        continue;
                    PcNativeDrain.SettleLightAutocull(pair.Key, pair.Value);
                    if (pair.Key.IsAutocullVisible != pair.Value)
                        mismatches++;
                }
                catch (Exception)
                {
                    failures++;
                }
            }
            // Analytic sources are plain fields; restore them with the lights, before PC's Toggle writers resume.
            foreach (var pair in saved.AnalyticAutocull)
            {
                if (pair.Key == null)
                {
                    destroyedAnalytics++;
                    continue;
                }
                try
                {
                    if (!_gate.Analytics.NeedsAnalyticRestore(pair.Key))
                        continue;
                    pair.Key.IsAutocullVisible = pair.Value;
                }
                catch (Exception)
                {
                    failures++;
                }
            }
            foreach (var pair in saved.Renderers)
            {
                if (pair.Key == null)
                {
                    destroyedRenderers++;
                    continue;
                }
                try
                {
                    if (!_gate.Retained.RestoreRetainedBaseline(pair.Key))
                    {
                        if (pair.Key.enabled != pair.Value.Enabled)
                        {
                            bool enabledValue = pair.Value.Enabled;
                            pair.Key.enabled = enabledValue;
                            NativeWriteTrace.Record(pair.Key, NativeWriteTrace.RendererEnabled, enabledValue ? 1 : 0);
                        }
                        if (pair.Key.forceRenderingOff != pair.Value.Forced)
                        {
                            bool forcedValue = pair.Value.Forced;
                            pair.Key.forceRenderingOff = forcedValue;
                            NativeWriteTrace.Record(pair.Key, NativeWriteTrace.ForceRenderingOff, forcedValue ? 1 : 0);
                        }
                        if (pair.Key.enabled != pair.Value.Enabled || pair.Key.forceRenderingOff != pair.Value.Forced)
                            mismatches++;
                        if (pair.Value.ShadowCaptured && pair.Key.shadowCastingMode != pair.Value.Shadow)
                        {
                            ShadowCastingMode shadowValue = pair.Value.Shadow;
                            pair.Key.shadowCastingMode = shadowValue;
                            NativeWriteTrace.Record(pair.Key, NativeWriteTrace.ShadowCastingMode, (int)shadowValue);
                        }
                    }
                }
                catch (Exception)
                {
                    failures++;
                }
            }
            foreach (var pair in saved.Groups)
            {
                try
                {
                    if (pair.Key.isGroupEnabled != pair.Value)
                        pair.Key.isGroupEnabled = pair.Value;
                    if (pair.Key.isGroupEnabled != pair.Value)
                        mismatches++;
                }
                catch (Exception)
                {
                    failures++;
                }
            }
        }
        finally
        {
            failures += _gate.LodGroups.RestoreLodGroups();
            // Scene unload may destroy snapshot objects. Never retain global freezes because of that loss.
            _gate.ReleaseActive();
            if (liveGrid)
            {
                // Data continued advancing, but PC's applied flags/queues may differ from the exact
                // restored baseline. Force a fresh desired-set/queue rebuild at the current observer.
                try
                {
                    PerfectCullingCrossSceneSampler.SetCullingCellLocked(null);
                }
                catch (Exception)
                {
                    failures++;
                }
            }
            try
            {
                PcWriterSuppression.Release(_gate);
            }
            catch (Exception)
            {
                failures++;
            }
            ScreenDistanceSwitcher.AllowRuntimeUpdate = saved.SwitchersAllowed;
            PerfectCullingCrossSceneSampler.disableWorkThread = saved.WorkerDisabled;
            foreach (var pair in saved.Writers.OrderBy(p => p.Key is PerfectCullingCamera ? 1 : 0))
            {
                if (pair.Key == null)
                {
                    destroyedWriters++;
                    continue;
                }
                try
                {
                    if (pair.Key.enabled != pair.Value)
                        pair.Key.enabled = pair.Value;
                    // Previously OnEnable did this when cameras resumed; live cameras never left AllCameras.
                    if (liveGrid && pair.Value && pair.Key is PerfectCullingCamera camera)
                        camera.SetDirty();
                }
                catch (Exception)
                {
                    failures++;
                }
            }
            _gate.ClearSnapshot();
            _gate.Retained.ClearRetainedDetails();
            _gate.Lights.ClearLightEligibility();
            _gate.Analytics.ClearAnalyticEligibility();
            _gate.SetStatus($"PC restored: flags={saved.Renderers.Count}, lights={saved.LightAutocull.Count}, destroyedLights={destroyedLights}, " +
                $"analytics={saved.AnalyticAutocull.Count}, destroyedAnalytics={destroyedAnalytics}, " +
                $"destroyedRenderers={destroyedRenderers}, destroyedWriters={destroyedWriters}, mismatches={mismatches}, failures={failures}; " +
                "global gates released, cameras restored last" + _gate.LodGroups.LodGroupStatus);
        }
    }
}
