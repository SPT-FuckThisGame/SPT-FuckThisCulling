using System;
using FuckThisCulling.Diagnostics;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private bool _classificationCacheReady;
    internal int ActionableRenderers, ScannedWords;
    internal double DecodeSetupMs, PackedScanMs, ClassificationMs, ConfirmationMs, DiagnosticDecodeMs, RestoreMs, HideApplyMs;

    private void CopyFrustumCounts()
    {
        if (_deltaCache == null)
            return;
        var counts = _deltaCache.FrustumCounts;
        for (int i = 0; i < 3; i++)
            InFrustum[i] = counts[i];
    }
    private void ConfigureClassification(int index)
    {
        if (_deltaCache == null || _boxes == null)
            return;
        _deltaCache.Configure(index, _entries[index].kind, _boxes[index].valid == 1);
        SyncPcFollow(index);
        SyncBehind(index);
        CopyFrustumCounts();
    }
    private void EnsureClassificationCache()
    {
        if (_classificationCacheReady)
            return;
        // Constructor configures this during its existing bounds walk.
        // Uninitialized isolated fixtures initialize once on first consume.
        for (int i = 0; i < _entries.Count; i++)
        {
            _deltaCache.Configure(i, _entries[i].kind, _boxes[i].valid == 1);
            SyncPcFollow(i);
            SyncBehind(i);
            _deltaCache.SetOwned(i, _entries[i].owned);
        }
        _deltaCache.EnableActionFiltering();
        _classificationCacheReady = true;
        CopyFrustumCounts();
    }
    private void ClearConsumerPhases()
    {
        DecodeSetupMs = PackedScanMs = ClassificationMs = ConfirmationMs = DiagnosticDecodeMs = RestoreMs = HideApplyMs = 0;
        ActionableRenderers = ScannedWords = 0;
        ScanPath = -1;
        ScanForcedWords = ScanRepairWords = 0;
    }
    private void DrainTimedConfirmations()
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        DrainConfirmations();
        double elapsed = MillisecondsSince(start);
        ConfirmationMs += elapsed;
        Metrics?.Duration(RuntimeMetrics.Counter.ConfirmationMs, elapsed);
        Metrics?.Add(RuntimeMetrics.Counter.ConfirmationCalls);
    }
    private void RestoreAllMeasured()
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        RestoreAll();
        double elapsed = MillisecondsSince(start);
        RestoreMs += elapsed;
        Metrics?.Duration(RuntimeMetrics.Counter.RestoreMs, elapsed);
        Metrics?.Add(RuntimeMetrics.Counter.RestoreCalls);
    }
    private void ApplyTimedSuppression(bool debugVisible)
    {
        double before = RestoreMs;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        PumpSuppressionOnly(debugVisible);
        double elapsed = Math.Max(0, MillisecondsSince(start) - (RestoreMs - before));
        HideApplyMs += elapsed;
        Metrics?.Duration(RuntimeMetrics.Counter.HideApplyMs, elapsed);
        Metrics?.Add(RuntimeMetrics.Counter.HideApplyCalls);
    }
}
