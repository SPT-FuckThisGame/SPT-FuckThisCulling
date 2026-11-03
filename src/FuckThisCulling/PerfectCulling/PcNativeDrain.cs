using System;
using System.Collections;
using System.Reflection;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using Unity.Jobs;
using Snapshot = FuckThisCulling.PerfectCulling.PcGeometryGate.Snapshot;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// Settles Perfect Culling's own pending work before the gate reads or writes renderer flags: scheduled jobs of the writers and native light
/// component workers. Stateless; every method runs on the main thread. The light worker drains never release eligibility themselves.
/// </summary>
internal static class PcNativeDrain
{
    #region Job drain

    /// <summary>Completes a pending job stored in a PC field of <paramref name="target"/>.</summary>
    /// <param name="target">The PC object holding the job.</param>
    /// <param name="field">The job field.</param>
    internal static void Complete(object target, FieldInfo field)
    {
        // Nullable<JobHandle> boxes as either null or JobHandle.
        if (field.GetValue(target) is JobHandle handle)
            handle.Complete();
    }

    /// <summary>
    /// Disables the static writers and drains every scheduled PC job, keeping camera membership, observation points and sampler updates alive.
    /// </summary>
    /// <param name="saved">The snapshot whose captured writers are disabled.</param>
    /// <param name="cameras">The prepared cameras.</param>
    /// <param name="samplers">The prepared samplers.</param>
    /// <param name="layout">The PC reflection layout.</param>
    internal static void PauseDrain(Snapshot saved, PerfectCullingCamera[] cameras, PerfectCullingCrossSceneSampler[] samplers, PcLayout layout)
    {
        // Keep camera membership/callbacks, observation points and sampler Update/LateUpdate alive.
        // Main-thread transitions cannot submit new jobs while these existing jobs are drained.
        // In particular, never change disableWorkThread: RecomputeVisibilityJob must advance CullingCellId.
        foreach (var pair in saved.Writers)
        {
            if (pair.Key != null && pair.Key is not PerfectCullingCamera && pair.Key is not PerfectCullingCrossSceneSampler && pair.Key.enabled)
                pair.Key.enabled = false;
        }

        ScreenDistanceSwitcher.AllowRuntimeUpdate = false;
        foreach (var camera in cameras)
        {
            if (PcGeometryGate.SceneObject(camera))
                Complete(camera, layout.CameraJob);
        }

        foreach (var sampler in samplers)
        {
            if (!PcGeometryGate.SceneObject(sampler))
                continue;
            Complete(sampler, layout.WorkerJob);
            Complete(sampler, layout.RecomputeJob);
        }
        var content = layout.Content.GetValue(null);
        if (content != null)
        {
            Complete(content, layout.DynamicJob);
            Complete(content, layout.StaticJob);
        }
    }

    #endregion

    #region Light eligibility

    /// <summary>Marks every captured light as written and finishes its pending component work without replacing PC's applied eligibility.</summary>
    /// <param name="saved">The snapshot.</param>
    internal static void DrainLightAutocull(Snapshot saved)
    {
        // Eligibility already reflects PC's applied state. Finish pending component work
        // without replacing that state; the live follower takes over desired eligibility.
        foreach (var pair in saved.LightAutocull)
        {
            if (pair.Key != null)
            {
                saved.MarkLightWritten(pair.Key);
                DrainNativeLightWorker(pair.Key, PcLayout.NativeLightLayout.Worker);
            }
        }
    }

    /// <summary>Sets a light's native eligibility, draining displaced workers before and after, until the value settles.</summary>
    /// <param name="light">The light.</param>
    /// <param name="visible">The wanted eligibility.</param>
    internal static void SettleLightAutocull(CullingObject light, bool visible)
    {
        var field = PcLayout.NativeLightLayout.Worker;
        for (int attempt = 0; light != null; attempt++)
        {
            if (attempt >= 64)
                throw new NotSupportedException("Native light eligibility replacement did not settle.");
            try
            {
                // Drain before replacing a worker, then verify after callbacks from
                // BOTH drains: a replacement may have changed eligibility again.
                DrainNativeLightWorker(light, field);
                if (light != null && light.IsAutocullVisible != visible)
                    light.SetAutocullVisibility(visible);
            }
            finally
            {
                DrainNativeLightWorker(light, field);
            }
            if (light == null || light.IsAutocullVisible == visible)
                return;
        }
    }

    #endregion

    #region Native light worker

    /// <summary>Runs a light's native component worker, and any replacement it installs, to completion in one call.</summary>
    /// <param name="light">The light.</param>
    /// <param name="field">The native worker field.</param>
    internal static void DrainNativeLightWorker(CullingObject light, FieldInfo field)
    {
        // Only this native iterator is supported: each yield is a per-frame component-switch budget boundary.
        // Bound callback-driven replacement/churn; never leave a scheduled writer behind final renderer flags.
        const int maxWorkers = 64;
        const int maxYields = 65536;
        int yields = 0;
        for (int replacement = 0; light != null; replacement++)
        {
            var worker = (IEnumerator)field.GetValue(light);
            if (worker == null)
                return;
            try
            {
                if (replacement >= maxWorkers)
                    throw new NotSupportedException("Native light component worker replacement did not settle.");
                // Inactive owners never scheduled this worker, or Unity already stopped it on deactivation.
                // Advancing an inert worker could activate children that native code deliberately left inactive.
                if (!light.gameObject.activeInHierarchy)
                    return;
                while (light != null && light.gameObject.activeInHierarchy)
                {
                    if (!worker.MoveNext())
                        break;
                    if (worker.Current != null || ++yields > maxYields)
                        throw new NotSupportedException("Unsupported native light component worker continuation.");
                }
            }
            finally
            {
                if (light != null)
                {
                    // Drain BEFORE stopping: stopping/disposal first can invalidate the continuation.
                    if (light.gameObject.activeInHierarchy)
                        light.StopCoroutine(worker);
                    if (ReferenceEquals(field.GetValue(light), worker))
                        field.SetValue(light, null);
                }
            }
            // Native component callbacks can install a replacement. Settle it too, without clearing it as the old worker.
        }
    }

    /// <summary>The budgeted form of <see cref="DrainNativeLightWorker"/>: one native continuation per step, exhausted on disposal.</summary>
    /// <param name="light">The light.</param>
    /// <param name="field">The native worker field.</param>
    internal static IEnumerator DrainNativeLightWorkerSteps(CullingObject light, FieldInfo field)
    {
        const int maxWorkers = 64;
        const int maxYields = 65536;
        int yields = 0;
        for (int replacement = 0; light != null; replacement++)
        {
            var worker = (IEnumerator)field.GetValue(light);
            if (worker == null)
                yield break;
            if (replacement >= maxWorkers)
                throw new NotSupportedException("Native light component worker replacement did not settle.");
            // Take scheduling ownership while retaining the native iterator identity.
            // Unity must not also advance it between our budgeted continuations.
            if (light.gameObject.activeInHierarchy)
                light.StopCoroutine(worker);
            bool settled = false;
            try
            {
                // Retain ownership even after the field changes: the displaced
                // iterator still contains writes and must finish before its replacement.
                while (light != null && light.gameObject.activeInHierarchy)
                {
                    if (!worker.MoveNext())
                        break;
                    if (worker.Current != null || ++yields > maxYields)
                        throw new NotSupportedException("Unsupported native light component worker continuation.");
                    var next = (IEnumerator)field.GetValue(light);
                    if (next != null && !ReferenceEquals(next, worker))
                        light.StopCoroutine(next);
                    yield return null;
                }
                settled = true;
            }
            finally
            {
                if (light != null)
                {
                    // Disposal is the emergency cancellation path. Exhaust this
                    // exact iterator BEFORE losing the only reference to it, even
                    // when native callbacks replaced the worker field mid-slice.
                    try
                    {
                        if (!settled && light.gameObject.activeInHierarchy)
                        {
                            while (light != null && light.gameObject.activeInHierarchy && worker.MoveNext())
                            {
                                if (worker.Current != null || ++yields > maxYields)
                                    throw new NotSupportedException("Unsupported native light component worker continuation.");
                            }
                        }
                    }
                    finally
                    {
                        if (light != null)
                        {
                            if (light.gameObject.activeInHierarchy)
                                light.StopCoroutine(worker);
                            if (ReferenceEquals(field.GetValue(light), worker))
                                field.SetValue(light, null);
                            var replacementWorker = (IEnumerator)field.GetValue(light);
                            if (replacementWorker != null && !ReferenceEquals(replacementWorker, worker) && light.gameObject.activeInHierarchy)
                                light.StopCoroutine(replacementWorker);
                        }
                    }
                }
            }
            yield return null;
        }
    }

    #endregion
}
