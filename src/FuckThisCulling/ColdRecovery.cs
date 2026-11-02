using System;
using System.Diagnostics;
using System.Collections.Generic;
using UnityEngine;

namespace FuckThisCulling
{
    internal enum AuditLane { None, Fast, ColdRecovery }
    internal enum ColdRecoveryPhase { Idle, Sweep, Pause }

    // Scheduler only: indices have no spatial meaning. Nodes are reused in place;
    // a monotonically stamped FIFO cutoff freezes a cohort without copying it.
    internal sealed class ColdRecoverySchedule
    {
        internal sealed class Node
        {
            internal readonly int index;
            internal Node previous,next;
            internal long stamp;
            internal bool member;
            internal Node(int index){this.index=index;}
        }
        Node head,tail;
        int count,startCount,remaining;
        long serial,cutoff;
        double started,pauseUntil;
        internal readonly double SweepSeconds,PauseSeconds;
        // Cold-recovery visits allowed per frame, shared with the runtime-metrics provenance line.
        internal const int PerFrameCap=32;
        internal ColdRecoveryPhase Phase { get; private set; }
        internal int Count=>count;
        internal int Remaining=>remaining;
        internal int StartCount=>startCount;
        internal ColdRecoverySchedule(double sweepSeconds,double pauseSeconds)
        {SweepSeconds=sweepSeconds;PauseSeconds=pauseSeconds;}
        internal bool Contains(Node node)=>node!=null&&node.member;
        void Append(Node node)
        {
            node.previous=tail;node.next=null;node.stamp=++serial;
            if(tail!=null)tail.next=node;else head=node;
            tail=node;
        }
        void Unlink(Node node)
        {
            if(node.previous!=null)node.previous.next=node.next;else head=node.next;
            if(node.next!=null)node.next.previous=node.previous;else tail=node.previous;
            node.previous=node.next=null;
        }
        internal void Add(Node node)
        {if(node.member)return;node.member=true;count++;Append(node);}
        internal void Remove(Node node)
        {
            if(!Contains(node))return;
            if(Phase==ColdRecoveryPhase.Sweep&&node.stamp<=cutoff)remaining--;
            Unlink(node);node.member=false;count--;
        }
        // Exactly one phase edge per call: a hitch never catches up missed cycles.
        // Completion starts the pause from actual completion, not nominal deadline.
        internal int Tick(double now)
        {
            if(Phase==ColdRecoveryPhase.Sweep)
            {
                if(remaining==0&&now-started>=SweepSeconds)
                {Phase=ColdRecoveryPhase.Pause;pauseUntil=now+PauseSeconds;return 2;}
                return 0;
            }
            if(Phase==ColdRecoveryPhase.Pause&&now<pauseUntil)return 0;
            if(count==0){Phase=ColdRecoveryPhase.Idle;return 0;}
            Phase=ColdRecoveryPhase.Sweep;started=now;startCount=remaining=count;cutoff=serial;return 1;
        }
        internal bool IsOverrun(double now)=>Phase==ColdRecoveryPhase.Sweep&&remaining>0&&now-started>=SweepSeconds;
        internal int Due(double now)
        {
            if(Phase!=ColdRecoveryPhase.Sweep||remaining==0)return 0;
            double fraction=Math.Max(0,Math.Min(1,(now-started)/SweepSeconds));
            int target=(int)Math.Floor(startCount*fraction);
            return Math.Max(0,target-(startCount-remaining));
        }
        internal bool TryTake(double now,out int index)
        {
            index=-1;if(Due(now)==0)return false;
            // Removal accounts for unvisited cohort nodes immediately. Rotated or
            // newly added nodes have stamps beyond cutoff and cannot run twice.
            if(head==null||head.stamp>cutoff)return false;
            var node=head;index=node.index;Unlink(node);remaining--;Append(node);return true;
        }
    }

    internal sealed partial class VisibilityEngine
    {
        sealed partial class Entry
        {
            internal int fastAuditIndex=-1;
            internal bool coldRecoveryWake,unsupportedRecoveryDriver;
            internal ColdRecoverySchedule.Node coldRecoveryNode;
        }
        List<int> fastAuditEntries=new List<int>();
        ColdRecoverySchedule coldRecovery;
        bool auditLanesReady;
        int coldRecoveryFrameVisits,coldRecoveryMetricsFrame=-1,coldRecoveryOverrunFrame=-1;
        bool scheduledColdRecovery;
        internal int FastAuditCount=>fastAuditEntries?.Count??0;
        internal int ColdRecoveryCount=>coldRecovery?.Count??0;
        internal bool ColdRecoveryEnabled { get; private set; }
        internal bool ColdRecoveryPolicyInitialized=>coldRecovery!=null;
        internal double DynamicAuditBudgetMilliseconds=>host==null?double.NaN:host.MaxDynamicAuditMilliseconds?.Value??SettingDefaults.MaxDynamicAuditMilliseconds;
        internal double ColdRecoverySweepSeconds=>coldRecovery?.SweepSeconds??SettingDefaults.ColdRecoverySweepSeconds;
        internal double ColdRecoveryPauseSeconds=>coldRecovery?.PauseSeconds??SettingDefaults.ColdRecoveryPauseSeconds;
        internal ColdRecoveryPhase ColdRecoveryPhase=>coldRecovery?.Phase??FuckThisCulling.ColdRecoveryPhase.Idle;
        internal AuditLane AuditLaneFor(int index)
        {
            var e=entries[index];
            if(e.auditIndex<0||e.retired)return AuditLane.None;
            return coldRecovery!=null&&coldRecovery.Contains(e.coldRecoveryNode)?AuditLane.ColdRecovery:AuditLane.Fast;
        }
        void InitializeAuditLanes()
        {
            ColdRecoveryEnabled=host.SlowUnsupportedRecovery?.Value??SettingDefaults.SlowUnsupportedRecovery;
            double sweep=host.ColdRecoverySweepSeconds?.Value??SettingDefaults.ColdRecoverySweepSeconds,pause=host.ColdRecoveryPauseSeconds?.Value??SettingDefaults.ColdRecoveryPauseSeconds;
            if(double.IsNaN(sweep)||double.IsInfinity(sweep)||sweep<=0)sweep=SettingDefaults.ColdRecoverySweepSeconds;
            if(double.IsNaN(pause)||double.IsInfinity(pause)||pause<0)pause=SettingDefaults.ColdRecoveryPauseSeconds;
            coldRecovery=new ColdRecoverySchedule(sweep,pause);
            fastAuditEntries=new List<int>(coverageAuditEntries.Count);
            auditLanesReady=true;
            foreach(int index in coverageAuditEntries)SyncAuditLane(index);
        }
        bool QualifiesForColdRecovery(int index,Entry e)
        {
            // Driver liveness is cached during registration/rebind/full refresh.
            // Classification never queries hierarchy, native properties or bounds.
            // Shadow-group membership does not disqualify: a cold entry is never
            // owned, so it always counts as visible and pins every linked group
            // drawing. Stale membership only delays savings; joining a new sibling
            // group waits for the scheduled full check like any cold entry.
            return ColdRecoveryEnabled&&e.auditIndex>=0&&e.dynamic&&!e.retired&&!e.attachedToPlayer&&!e.coldRecoveryWake&&e.unsupportedRecoveryDriver&&
                ReferenceEquals(e.loot,null)&&ReferenceEquals(e.interactive,null)&&ReferenceEquals(e.window,null)&&
                boxes[index].valid==0&&!e.owned&&!e.pending&&!e.desired&&!e.waiting&&!e.retry&&!e.admitted&&e.occludedSamples==0;
        }
        void RemoveFastAudit(int index)
        {
            var e=entries[index];if(e.fastAuditIndex<0)return;
            int tail=fastAuditEntries[fastAuditEntries.Count-1];fastAuditEntries[e.fastAuditIndex]=tail;entries[tail].fastAuditIndex=e.fastAuditIndex;
            fastAuditEntries.RemoveAt(fastAuditEntries.Count-1);e.fastAuditIndex=-1;
        }
        void SyncAuditLane(int index)
        {
            if(!auditLanesReady)return;
            var e=entries[index];bool cold=QualifiesForColdRecovery(index,e);
            if(cold)
            {
                RemoveFastAudit(index);
                if(e.coldRecoveryNode==null)e.coldRecoveryNode=new ColdRecoverySchedule.Node(index);
                coldRecovery.Add(e.coldRecoveryNode);return;
            }
            if(coldRecovery.Contains(e.coldRecoveryNode))
            {coldRecovery.Remove(e.coldRecoveryNode);if(e.auditIndex>=0&&!e.retired)Metrics?.Add(RuntimeMetrics.Counter.ColdRecoveryPromotions);}
            if(e.auditIndex<0||e.retired){RemoveFastAudit(index);return;}
            if(e.fastAuditIndex<0){e.fastAuditIndex=fastAuditEntries.Count;fastAuditEntries.Add(index);}
        }
        void SyncAuditLane(Entry e)
        {
            if(auditLanesReady&&e.auditIndex>=0)SyncAuditLane(coverageAuditEntries[e.auditIndex]);
        }
        void WakeColdRecovery(int index)
        {
            var e=entries[index];e.coldRecoveryWake=true;e.coldAuditRemaining=0;
            SyncAuditLane(index);
        }
        void TickColdRecovery(double now)
        {
            if(coldRecovery==null)return;
            int edge=coldRecovery.Tick(now);
            if(edge==1)Metrics?.Add(RuntimeMetrics.Counter.ColdRecoverySweepsStarted);
            else if(edge==2)Metrics?.Add(RuntimeMetrics.Counter.ColdRecoverySweepsCompleted);
        }
        void RecordColdRecoveryOverrun(double now)
        {
            if(coldRecoveryOverrunFrame!=Time.frameCount&&coldRecovery.IsOverrun(now))
            {coldRecoveryOverrunFrame=Time.frameCount;Metrics?.Add(RuntimeMetrics.Counter.ColdRecoveryOverrunFrames);}
        }
        void RunBackgroundAudit(double now)
        {
            // Normal initialization is after boxes and shadow memberships. Isolated
            // native fixtures can also enter here after constructing cached state.
            if(!auditLanesReady)InitializeAuditLanes();
            TickColdRecovery(now);
            if(coldRecoveryMetricsFrame!=Time.frameCount)
            {
                coldRecoveryMetricsFrame=Time.frameCount;
                if(coldRecovery.Phase==FuckThisCulling.ColdRecoveryPhase.Pause)Metrics?.Add(RuntimeMetrics.Counter.ColdRecoveryPauseFrames);
            }
            int available=Math.Max(0,(host.MaxUnownedDynamicRefreshesPerFrame?.Value??SettingDefaults.MaxUnownedDynamicRefreshesPerFrame)-unownedRefreshes);
            int inspect=Math.Min(FastAuditCount,available);
            int coldLimit=Math.Min(ColdRecoverySchedule.PerFrameCap-coldRecoveryFrameVisits,available-inspect);
            double auditLimit=host.MaxDynamicAuditMilliseconds?.Value??SettingDefaults.MaxDynamicAuditMilliseconds;
            if(coverageAuditMs>=auditLimit||available==0||inspect==0&&(coldLimit<=0||coldRecovery.Due(now)==0))
            {RecordColdRecoveryOverrun(now);return;}
            var auditMetrics=Metrics;long auditStart=Stopwatch.GetTimestamp();int visits=0;
            try
            {
                coverageAuditScope=true;auditMetrics?.BeginBackgroundAudit();
                for(int n=0;n<inspect&&FastAuditCount>0;n++)
                {
                    if(coverageAuditMs+MillisecondsSince(auditStart)>=auditLimit){Metrics?.Add(RuntimeMetrics.Counter.AuditBudgetExhausted);break;}
                    if(refreshCursor>=FastAuditCount)refreshCursor=0;
                    int index=fastAuditEntries[refreshCursor++];
                    unownedRefreshes++;visits++;VisitBackgroundEntry(index,false);
                }
                // Fast work always owns the original safety budget. Cold work
                // may consume only what remains of both its count and time caps.
                coldLimit=Math.Min(ColdRecoverySchedule.PerFrameCap-coldRecoveryFrameVisits,Math.Max(0,(host.MaxUnownedDynamicRefreshesPerFrame?.Value??SettingDefaults.MaxUnownedDynamicRefreshesPerFrame)-unownedRefreshes));
                for(int n=0;n<coldLimit&&coldRecovery.Due(now)>0;n++)
                {
                    if(coverageAuditMs+MillisecondsSince(auditStart)>=auditLimit){Metrics?.Add(RuntimeMetrics.Counter.AuditBudgetExhausted);break;}
                    if(!coldRecovery.TryTake(now,out int index))break;
                    unownedRefreshes++;coldRecoveryFrameVisits++;visits++;VisitBackgroundEntry(index,true);
                }
            }
            finally
            {
                if(visits>0)
                {
                    double elapsed=MillisecondsSince(auditStart);coverageAuditMs+=elapsed;
                    Metrics?.Duration(RuntimeMetrics.Counter.AuditMs,elapsed);Metrics?.Add(RuntimeMetrics.Counter.AuditCalls);
                }
                coverageAuditScope=scheduledColdRecovery=false;auditMetrics?.EndBackgroundAudit();
            }
            TickColdRecovery(now);
            RecordColdRecoveryOverrun(now);
        }
        void VisitBackgroundEntry(int index,bool cold)
        {
            var e=entries[index];scheduledColdRecovery=cold;
            if(cold){e.coldAuditRemaining=0;e.checkedPass=-1;}
            Metrics?.Add(RuntimeMetrics.Counter.AuditVisits);
            Metrics?.Add(cold?RuntimeMetrics.Counter.ColdRecoveryVisits:RuntimeMetrics.Counter.FastAuditVisits);
            Metrics?.Add(!e.owned&&!e.pending&&!e.desired&&!e.waiting?RuntimeMetrics.Counter.AuditColdVisits:RuntimeMetrics.Counter.AuditActiveProofVisits);
            auditStudy?.Visit(e);auditStudy?.VisitLane(e,cold?AuditLane.ColdRecovery:AuditLane.Fast);
            CoverageAuditChecks++;if(RefreshDynamicEntryCore(index))CoverageAuditBoundsReads++;else CoverageAuditCheapChecks++;
            scheduledColdRecovery=false;
        }
    }
}
