using System;
using System.Diagnostics;
using FuckThisCulling.Diagnostics;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The conditions that restore the owned set outside a normal classification: a stale result (<see cref="Stale"/>), the age expiry that releases held
/// visibility under a stale pose (<see cref="ExpireHeldVisibility"/>) and the callbacks of other cameras. It owns the expiry frame and the last other
/// camera; the restores themselves go through <see cref="RendererSuppression"/>. Main thread only.
/// </summary>
internal sealed class RestoreTriggers
{
    #region Construction

    private readonly PluginSettings _settings;
    private readonly RendererRegistry _registry;
    private readonly SuppressionLedger _ledger;
    private readonly RendererSuppression _suppression;
    private readonly ConfirmationPolicy _confirmation;
    private readonly BehindFollowLanes _follow;
    private readonly ConsumeStatistics _stats;
    private int _expiryFrame = -1;

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

    /// <summary>Creates the triggers.</summary>
    /// <param name="settings">The plugin settings; the stale thresholds and the hide budget are read live.</param>
    /// <param name="registry">The slot registry.</param>
    /// <param name="ledger">The suppression ledger (read only).</param>
    /// <param name="suppression">The one writer of renderer flags for Hi-Z hides.</param>
    /// <param name="confirmation">The admission policy that records the expired slots for the pump's re-queue.</param>
    /// <param name="follow">The follow-lane handler an expired behind hide returns through.</param>
    /// <param name="stats">The consume timings and counters.</param>
    internal RestoreTriggers(PluginSettings settings, RendererRegistry registry, SuppressionLedger ledger, RendererSuppression suppression, ConfirmationPolicy confirmation,
        BehindFollowLanes follow, ConsumeStatistics stats)
    {
        _settings = settings;
        _registry = registry;
        _ledger = ledger;
        _suppression = suppression;
        _confirmation = confirmation;
        _follow = follow;
        _stats = stats;
    }

    #endregion

    #region Stale result

    /// <summary>
    /// Compares the retained packet's source with the current camera. Records the source deltas for the benchmark and returns the first reason the
    /// result is stale, or an empty string.
    /// </summary>
    /// <param name="sample">The retained packet.</param>
    /// <param name="current">The gameplay camera.</param>
    /// <param name="generation">The engine's current packet generation.</param>
    /// <param name="width">The pixel width the engine was prepared for.</param>
    /// <param name="height">The pixel height the engine was prepared for.</param>
    /// <param name="mask">The culling mask the engine was prepared for.</param>
    internal string Stale(in RetainedSample sample, Camera current, int generation, int width, int height, int mask)
    {
        var t = current.transform;
        float translation = Vector3.Distance(sample.Position, t.position);
        float rotation = Quaternion.Angle(sample.Rotation, t.rotation);
        float projectionDelta = 0;
        var p = current.projectionMatrix;
        var source = sample.Projection;
        for (int i = 0; i < 16; i++)
        {
            if (i is not 8 and not 9)
                projectionDelta = Math.Max(projectionDelta, Math.Abs(p[i] - source[i]));
        }

        _stats.RecordSourceDelta(translation, rotation, projectionDelta);
        if (sample.Generation != generation)
            return "generation";
        if (current.pixelWidth != width || current.pixelHeight != height || current.cullingMask != mask || current.orthographic)
            return "camera layout";
        if (Time.frameCount - sample.Frame > _settings.MaxAge.Value)
            return "age";
        if (translation > _settings.MotionDistance.Value)
            return "translation/cut";
        if (rotation > _settings.MotionAngle.Value)
            return "rotation/cut";
        for (int i = 0; i < 16; i++)
        {
            if (i != 8 && i != 9 && Math.Abs(p[i] - source[i]) > 1e-4)
                return "projection";
        }

        if (Math.Abs(p.m02 - source.m02) > 8f / width || Math.Abs(p.m12 - source.m12) > 8f / height)
            return "projection jitter";
        return "";
    }

    /// <summary>Restores the owned slots an age-stale result may release this frame, at most the hide budget, newest first; once per frame.</summary>
    /// <param name="ctx">The engine-root values.</param>
    internal void ExpireHeldVisibility(in ConsumeContext ctx)
    {
        if (_expiryFrame == Time.frameCount)
            return;
        _expiryFrame = Time.frameCount;
        long start = Stopwatch.GetTimestamp();
        int count = Math.Min(_ledger.OwnedCount, _settings.HideBudget.Value);
        _confirmation.BeginExpiry(count);
        for (int i = 0; i < count; i++)
        {
            int index = _ledger.OwnedAt(_ledger.OwnedCount - 1);
            bool behind = _ledger.IsBehindHide(index);
            _suppression.Restore(index);
            _confirmation.RecordExpired(index);
            _stats.CountStaleExpiryRestore();
            if (behind)
                _follow.RequeueOrHandBack(index, in ctx);
        }
        double elapsed = ConsumeStatistics.MillisecondsSince(start);
        _stats.AddRestore(elapsed);
        Metrics?.Duration(RuntimeMetrics.Counter.RestoreMs, elapsed);
        Metrics?.Add(RuntimeMetrics.Counter.RestoreCalls);
    }

    #endregion

    #region Other cameras

    /// <summary>
    /// Starts an other-camera callback: counts it and decides whether the owned set must be restored for it. The engine continues with its own restore
    /// and <see cref="RecordOtherRestoration"/>/<see cref="EndOtherCamera"/> when this returns a count.
    /// </summary>
    /// <param name="c">The camera about to render.</param>
    /// <param name="inclusiveStart">The metrics timestamp of the callback's start.</param>
    /// <returns>
    /// The number of owned slots to restore, or -1 when the camera needs no restoration (not a game camera, nothing owned, its mask excludes the eligible
    /// layers, or it is an orthographic capture into a render texture).
    /// </returns>
    internal int BeginOtherCamera(Camera c, long inclusiveStart)
    {
        var metrics = Metrics;
        _stats.CountOtherCallback();
        _stats.SetOtherCamera(c);
        // Record other-camera restoration separately. An unrelated callback
        // must never overwrite the gameplay consumer's measured duration.
        if (c.cameraType != CameraType.Game)
        {
            metrics?.Add(RuntimeMetrics.Counter.OtherNonGame);
            if (metrics != null)
                metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs, inclusiveStart);
            return -1;
        }
        if (_ledger.OwnedCount == 0)
        {
            metrics?.Add(RuntimeMetrics.Counter.OtherNoOwned);
            if (metrics != null)
                metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs, inclusiveStart);
            return -1;
        }
        if ((c.cullingMask & _registry.EligibleLayerMask) == 0)
        {
            metrics?.Add(RuntimeMetrics.Counter.OtherMaskExcluded);
            if (metrics != null)
                metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs, inclusiveStart);
            return -1;
        }
        // Orthographic render-texture cameras are data captures (heightmaps, minimaps), not views a player looks through. They see the same hidden set
        // as Perfect Culling's global hides would give them, and restoring for them caused a full restore and paced re-hide every few seconds
        // (WinterOutbreak's far-snow height capture).
        if (c.orthographic && c.targetTexture != null)
        {
            metrics?.Add(RuntimeMetrics.Counter.OtherCaptureCamera);
            if (metrics != null)
                metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs, inclusiveStart);
            return -1;
        }
        return _ledger.OwnedCount;
    }

    /// <summary>Counts an other-camera restoration the engine performed.</summary>
    /// <param name="count">The owned slots that were restored.</param>
    internal void RecordOtherRestoration(int count) => _stats.CountOtherRestoration(count);

    /// <summary>Ends an other-camera restoration, whether it succeeded or failed: records its duration and closes the callback's metrics.</summary>
    /// <param name="start">The stopwatch timestamp taken before the restoration.</param>
    /// <param name="inclusiveStart">The metrics timestamp of the callback's start.</param>
    /// <returns>The restoration's duration in milliseconds.</returns>
    internal double EndOtherCamera(long start, long inclusiveStart)
    {
        double restoreMs = ConsumeStatistics.MillisecondsSince(start);
        _stats.SetOtherRestore(restoreMs);
        var metrics = Metrics;
        if (metrics != null)
        {
            metrics.Duration(RuntimeMetrics.Counter.OtherRestoreMs, restoreMs);
            metrics.Add(RuntimeMetrics.Counter.OtherRestoreCalls);
            metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs, inclusiveStart);
        }
        return restoreMs;
    }

    #endregion
}
