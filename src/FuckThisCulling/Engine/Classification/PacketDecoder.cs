using System;
using FuckThisCulling.Diagnostics;

namespace FuckThisCulling.Engine;

/// <summary>
/// The decode half of a consume: it synchronizes the <see cref="VisibilityDeltaCache"/> with a packet (the GPU change-mask chain or a full scan), configures
/// the cache's lanes once and follows the off-screen behind setting. It owns the packet-chain token and the cache-ready flag; the changed lanes it
/// produces are walked by <see cref="LaneClassifier"/>. Main thread only.
/// </summary>
internal sealed class PacketDecoder
{
    #region Construction

    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    private readonly SuppressionLedger _ledger;
    private readonly PcFollowLanes _pcFollow;
    private readonly BehindHides _behind;
    private readonly RendererSuppression _suppression;
    private readonly SlotLifecycle _lifecycle;
    private readonly BehindFollowLanes _follow;
    private readonly ConsumeStatistics _stats;
    // Created late by the staged engine; null until AttachDeltaCache.
    private VisibilityDeltaCache _deltaCache;
    // The token of the last packet the delta cache decoded; a consecutive token may take the GPU change-mask chain.
    private int _lastDecodedToken = -1;
    private bool _classificationCacheReady;

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

    /// <summary>Creates the decoder with no delta cache.</summary>
    /// <param name="registry">The slot registry.</param>
    /// <param name="boxes">The query boxes whose validity configures a lane.</param>
    /// <param name="ledger">The suppression ledger (read only).</param>
    /// <param name="pcFollow">The uncertain-follow lanes, synced to the cache.</param>
    /// <param name="behind">The off-screen behind hides.</param>
    /// <param name="suppression">The one writer of renderer flags; it reveals the behind hides when the setting turns off.</param>
    /// <param name="lifecycle">The slot lifecycle whose frustum counts mirror the cache.</param>
    /// <param name="follow">The follow-lane handler a revealed behind hide hands back to.</param>
    /// <param name="stats">The consume timings and counters.</param>
    internal PacketDecoder(RendererRegistry registry, QueryBoxes boxes, SuppressionLedger ledger, PcFollowLanes pcFollow, BehindHides behind,
        RendererSuppression suppression, SlotLifecycle lifecycle, BehindFollowLanes follow, ConsumeStatistics stats)
    {
        _registry = registry;
        _boxes = boxes;
        _ledger = ledger;
        _pcFollow = pcFollow;
        _behind = behind;
        _suppression = suppression;
        _lifecycle = lifecycle;
        _follow = follow;
        _stats = stats;
    }

    /// <summary>Binds the delta cache the engine creates when the staged preparation allocates it.</summary>
    /// <param name="cache">The delta cache.</param>
    internal void AttachDeltaCache(VisibilityDeltaCache cache) => _deltaCache = cache;

    /// <summary>Marks the delta cache's lanes as configured: the staged engine configured them while it built the boxes, so the first consume skips the lazy pass.</summary>
    internal void MarkClassificationReady() => _classificationCacheReady = true;

    /// <summary>Forgets the decoded token: the packet it referred to was discarded with its generation.</summary>
    internal void ForgetDecodedToken() => _lastDecodedToken = -1;

    #endregion

    #region Decode

    /// <summary>Synchronizes the delta cache with a packet and mirrors the cache's frustum counts into the lifecycle.</summary>
    /// <param name="data">The packet's words.</param>
    /// <param name="sample">The retained packet; default when there is none.</param>
    internal void Scan(uint[] data, in RetainedSample sample)
    {
        UpdateVisibilityCache(data, in sample);
        _lifecycle.CopyFrustumCounts();
    }

    /// <summary>Publishes the delta cache's counts of the scan just made and clears the classification counters.</summary>
    internal void PublishCounts() => _stats.BeginClassification(_deltaCache.RawChangedCount, _deltaCache.ScannedWords, _deltaCache.ExaminedWords);

    /// <summary>Observes the lanes of a retained packet during an armed trace.</summary>
    /// <param name="traceLane">Observes a lane's raw packet state.</param>
    internal void ObserveLanes(Action<int> traceLane)
    {
        // Detailed reasons are observed only during an explicitly armed trace.
        if (traceLane != null)
        {
            for (int i = 0; i < _registry.Count; i++)
            {
                if (_boxes.Valid(i) == 1)
                    traceLane(i);
            }
        }
    }

    // The GPU word mask is the only change detection. Update(data) is its internal resync step, taken for the first packet, a token gap
    // (the mask was built against a packet the CPU never consumed) and a dense mask (UpdateGpuMask falls back itself).
    private void UpdateVisibilityCache(uint[] data, in RetainedSample sample)
    {
        if (sample.Present)
            sample.MarkGpuRepairs(_deltaCache);
        // Settle the tiny-hole reset's deferred revisits against the packet this scan reads, so a held lane whose state does not change is not forced.
        _deltaCache.ApplyTinyHoleRevisits(data);
        // A packet that does not carry this engine's mask layout (Read validates the length) is scanned in full.
        bool chain = sample.Present && _lastDecodedToken >= 0 && data.Length == sample.Words && data[sample.CompactWords] == (uint)_lastDecodedToken;
        bool used = false;
        if (chain)
            used = _deltaCache.UpdateGpuMask(data, sample.CompactWords + 1);
        else
            _deltaCache.Update(data);
        if (used)
            _stats.CountGpuMaskQuery();
        var metrics = Metrics;
        if (metrics != null && sample.Present && _lastDecodedToken >= 0 && sample.Token - _lastDecodedToken > 1)
        {
            metrics.Add(RuntimeMetrics.Counter.DecoderTokenGapEvents);
            metrics.Add(RuntimeMetrics.Counter.DecoderSkippedTokens, sample.Token - _lastDecodedToken - 1);
        }
        if (metrics != null)
        {
            metrics.Add(!chain
                ? (_lastDecodedToken < 0 ? RuntimeMetrics.Counter.ScanInitialFallback : RuntimeMetrics.Counter.ScanTokenGapFallback)
                : used ? RuntimeMetrics.Counter.ScanGpuSparse
                : _deltaCache.LastScanMode == 3 ? RuntimeMetrics.Counter.ScanDenseFallback
                : RuntimeMetrics.Counter.ScanInitialFallback);
        }

        _stats.RecordScan(_deltaCache.LastScanMode, _deltaCache.LastForcedWords, _deltaCache.LastRepairWords);
        _deltaCache.AdvanceGpuRepairs();
        if (sample.Present)
            _lastDecodedToken = sample.Token;
    }

    #endregion

    #region Lane configuration

    /// <summary>Configures every lane of the delta cache once, for a cache the staged engine did not configure itself.</summary>
    internal void EnsureClassificationCache()
    {
        if (_classificationCacheReady)
            return;
        // Constructor configures this during its existing bounds walk.
        // A cache the staged build did not configure is configured here once, on the first consume.
        for (int i = 0; i < _registry.Count; i++)
        {
            _deltaCache.Configure(i, _registry.Kind(i), _boxes.Valid(i) == 1);
            _pcFollow.Sync(i, _deltaCache);
            _behind.SyncLane(i, _deltaCache);
            _deltaCache.SetOwned(i, _ledger.IsOwned(i));
            _deltaCache.SetBehindHidden(i, _ledger.IsOwned(i) && _ledger.IsBehindHide(i));
        }
        _deltaCache.EnableActionFiltering();
        _classificationCacheReady = true;
        _lifecycle.CopyFrustumCounts();
    }

    /// <summary>
    /// Called every consume. Turning the setting off reveals every behind hide immediately; turning it on flags and revisits every eligible lane.
    /// </summary>
    /// <param name="debugVisible">Whether the visible-debug overlay is on (no follower hand-back then).</param>
    internal void SyncBehindSetting(bool debugVisible)
    {
        if (!_behind.SyncSetting())
            return;
        bool want = _behind.Active;
        _deltaCache?.SetBehindTracking(want);
        if (!want)
        {
            bool follow = !debugVisible;
            while (_suppression.RevealNextBehind(out int index))
            {
                if (follow)
                    _follow.AfterRestore(index);
            }

            _behind.Clear();
        }
        if (_deltaCache != null && _classificationCacheReady)
        {
            for (int i = 0; i < _registry.Count; i++)
                _behind.SyncLane(i, _deltaCache);
        }
    }

    #endregion
}
