using System;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine
    {
        bool classificationCacheReady;
        internal int ActionableRenderers,ScannedWords;
        internal double DecodeSetupMs,PackedScanMs,ClassificationMs,ConfirmationMs,DiagnosticDecodeMs,RestoreMs,HideApplyMs;

        void CopyFrustumCounts()
        {
            if(deltaCache==null)return;
            var counts=deltaCache.FrustumCounts;
            for(int i=0;i<3;i++)InFrustum[i]=counts[i];
        }
        void ConfigureClassification(int index)
        {
            if(deltaCache==null||boxes==null)return;
            deltaCache.Configure(index,entries[index].kind,boxes[index].valid==1);SyncPcFollow(index);SyncBehind(index);
            CopyFrustumCounts();
        }
        void EnsureClassificationCache()
        {
            if(classificationCacheReady)return;
            // Constructor configures this during its existing bounds walk.
            // Uninitialized isolated fixtures initialize once on first consume.
            for(int i=0;i<entries.Count;i++)
            {
                deltaCache.Configure(i,entries[i].kind,boxes[i].valid==1);SyncPcFollow(i);SyncBehind(i);
                deltaCache.SetOwned(i,entries[i].owned);
            }
            deltaCache.EnableActionFiltering();classificationCacheReady=true;
            CopyFrustumCounts();
        }
        void ClearConsumerPhases()
        {
            DecodeSetupMs=PackedScanMs=ClassificationMs=ConfirmationMs=DiagnosticDecodeMs=RestoreMs=HideApplyMs=0;
            ActionableRenderers=ScannedWords=0;
            ScanPath=-1;ScanForcedWords=ScanRepairWords=0;
        }
        void DrainTimedConfirmations()
        {
            long start=System.Diagnostics.Stopwatch.GetTimestamp();
            DrainConfirmations();double elapsed=MillisecondsSince(start);ConfirmationMs+=elapsed;Metrics?.Duration(RuntimeMetrics.Counter.ConfirmationMs,elapsed);Metrics?.Add(RuntimeMetrics.Counter.ConfirmationCalls);
        }
        void RestoreAllMeasured()
        {
            long start=System.Diagnostics.Stopwatch.GetTimestamp();
            RestoreAll();double elapsed=MillisecondsSince(start);RestoreMs+=elapsed;Metrics?.Duration(RuntimeMetrics.Counter.RestoreMs,elapsed);
            Metrics?.Add(RuntimeMetrics.Counter.RestoreCalls);
        }
        void ApplyTimedSuppression(bool debugVisible)
        {
            double before=RestoreMs;long start=System.Diagnostics.Stopwatch.GetTimestamp();
            PumpSuppressionOnly(debugVisible);
            double elapsed=Math.Max(0,MillisecondsSince(start)-(RestoreMs-before));HideApplyMs+=elapsed;Metrics?.Duration(RuntimeMetrics.Counter.HideApplyMs,elapsed);
            Metrics?.Add(RuntimeMetrics.Counter.HideApplyCalls);
        }
    }
}
