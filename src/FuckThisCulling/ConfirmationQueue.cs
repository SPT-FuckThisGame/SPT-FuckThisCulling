using System;
using UnityEngine;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine
    {
        sealed partial class Entry
        {
            internal int confirmationPrevious=-1,confirmationNext=-1;
            internal long confirmationDeadline;
            internal int censusProofStartFrame=-1;
        }
        int confirmationHead=-1,confirmationTail=-1,confirmationAdmissions;
        long confirmationClock;
        bool validConfirmationSample;
        internal int ConfirmationVisits;

        void AddWaiting(int index)
        {
            var e=entries[index];if(e.waiting||e.admitted)return;
            if(waiting.Count==0)confirmationHead=confirmationTail=-1;
            e.waiting=true;e.waitingIndex=waiting.Count;waiting.Add(index);
            e.censusProofStartFrame=Time.frameCount;
            var metrics=Metrics;if(metrics!=null){e.metricProofSession=metrics.Id;e.metricProofFrame=metrics.CurrentFrame;}
            int required=Math.Max(1,EffectiveConfirmationQueries);
            e.confirmationDeadline=confirmationClock+required;
            e.occludedSamples=validConfirmationSample?1:0;
            e.confirmationPrevious=confirmationTail;e.confirmationNext=-1;
            if(confirmationTail>=0)entries[confirmationTail].confirmationNext=index;else confirmationHead=index;
            confirmationTail=index;
            SyncAuditLane(index);
        }
        void RemoveWaiting(int index)
        {
            var e=entries[index];if(!e.waiting)return;
            if(e.confirmationPrevious>=0)entries[e.confirmationPrevious].confirmationNext=e.confirmationNext;else confirmationHead=e.confirmationNext;
            if(e.confirmationNext>=0)entries[e.confirmationNext].confirmationPrevious=e.confirmationPrevious;else confirmationTail=e.confirmationPrevious;
            e.confirmationPrevious=e.confirmationNext=-1;
            int tail=waiting[waiting.Count-1];waiting[e.waitingIndex]=tail;entries[tail].waitingIndex=e.waitingIndex;
            waiting.RemoveAt(waiting.Count-1);e.waiting=false;SyncAuditLane(index);
        }
        void BeginSuppressionBudget()
        {
            if(budgetFrame==Time.frameCount)return;
            budgetFrame=Time.frameCount;hideAttempts=queueVisits=statusChecks=confirmationAdmissions=0;behindFrameApplied=behindFrameVisits=0;
        }
        void DrainConfirmations()
        {
            if(holdNewOcclusion)return;
            BeginSuppressionBudget();int budget=StagedHideBudget;
            // Deadlines are FIFO: each accepted sample shares one clock and
            // the confirmation policy is fixed within a proof generation.
            // Only mature candidates are visited; admission shares the hide
            // budget instead of walking every waiting renderer every query.
            while(waiting.Count>0&&confirmationAdmissions<budget)
            {
                int index=confirmationHead;var e=entries[index];
                if(e.confirmationDeadline>confirmationClock)break;
                if(!CandidatePhaseCovered(e)){PhaseCoverageHolds++;break;}
                confirmationAdmissions++;ConfirmationVisits++;
                Metrics?.Add(RuntimeMetrics.Counter.ConfirmationAdmissions);
                var metrics=Metrics;
                if(metrics!=null){if(e.metricProofSession==metrics.Id){metrics.Add(RuntimeMetrics.Counter.ProofAdmissionAgeFrames,metrics.CurrentFrame-e.metricProofFrame);metrics.Add(RuntimeMetrics.Counter.ProofAdmissionAgeSamples);}else metrics.Add(RuntimeMetrics.Counter.ProofAdmissionAgeUnknown);}
                e.occludedSamples=Math.Max(1,EffectiveConfirmationQueries);e.admitted=true;
                RemoveWaiting(index);QueueHide(index);
            }
        }
        void ResetConfirmationQueue()
        {
            confirmationHead=confirmationTail=-1;confirmationClock=0;
            confirmationAdmissions=0;validConfirmationSample=false;
            ResetPhaseCoverage();
        }
    }
}
