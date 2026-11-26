using System;
using System.Collections;
using UnityEngine;
using static FuckThisCulling.PerfectCulling.PcGeometryGate;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// The snapshot step of the D handoff: records the native baseline of every renderer, bake group, light and LODGroup the gate will write, in budgeted
/// steps and strictly before any gate write. Reads the gate's membership; the baselines land in the gate's <see cref="Snapshot"/>.
/// </summary>
internal sealed class PcSnapshotCapture
{
    private readonly PcGeometryGate _gate;

    /// <summary>Binds the capture to its gate.</summary>
    /// <param name="gate">The owning gate.</param>
    internal PcSnapshotCapture(PcGeometryGate gate) => _gate = gate;

    /// <summary>Captures the LODGroups, bake groups, renderers (details, proxies, shadow LODs) and lights into <paramref name="saved"/>, yielding between bounded steps.</summary>
    /// <param name="saved">The snapshot to fill.</param>
    internal IEnumerator SnapshotGeometrySteps(Snapshot saved)
    {
        var lods = _gate.LodGroups.CaptureLodGroupsSteps();
        while (lods.MoveNext())
            yield return null;
        foreach (var group in _gate.PreparedGroups)
        {
            if (group != null)
                saved.CaptureGroup(group);
            yield return null;
        }
        foreach (var renderer in _gate.Details)
        {
            saved.CaptureBaseline(renderer);
            yield return null;
        }
        foreach (var renderer in _gate.Proxies)
        {
            saved.CaptureBaseline(renderer);
            yield return null;
        }
        foreach (var renderer in _gate.ShadowLods)
        {
            saved.CaptureBaseline(renderer);
            yield return null;
        }
        foreach (var light in _gate.PreparedLights)
        {
            if (SceneObject(light))
                saved.CaptureLight(light);
            yield return null;
            if (SceneObject(light) && light._componentsToTurnOff != null)
            {
                foreach (var component in light._componentsToTurnOff)
                {
                    if (component is Renderer renderer)
                        saved.CaptureBaseline(renderer);
                    yield return null;
                }
            }
        }
    }

    /// <summary>
    /// Prepares light and analytic-source eligibility, then drains each captured light's native worker one budgeted step at a time, never releasing
    /// eligibility.
    /// </summary>
    internal IEnumerator LightSteps()
    {
        var saved = _gate.CurrentSnapshot;
        _gate.Lights.PrepareLightEligibility(_gate.PreparedComponents, _gate.PreparedLayout, saved);
        _gate.Analytics.PrepareAnalyticEligibility(_gate.PreparedComponents, _gate.PreparedLayout, saved);
        foreach (var pair in saved.LightAutocull)
        {
            var light = pair.Key;
            if (light == null)
            {
                yield return null;
                continue;
            }
            saved.MarkLightWritten(light);
            // Drain existing/replacement native continuations, but never release eligibility.
            var work = PcNativeDrain.DrainNativeLightWorkerSteps(light, PcLayout.NativeLightLayout.Worker);
            try
            {
                while (work.MoveNext())
                    yield return null;
            }
            finally
            {
                (work as IDisposable)?.Dispose();
            }
            _gate.Lights.ValidateHistoricalOwnership(light, saved);
            yield return null;
        }
    }
}
