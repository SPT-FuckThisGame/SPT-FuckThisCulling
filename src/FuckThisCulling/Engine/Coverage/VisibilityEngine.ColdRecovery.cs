using System;
using System.Collections.Generic;
using System.Diagnostics;
using FuckThisCulling.Diagnostics;
using UnityEngine;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private sealed partial class Entry
    {
        internal int fastAuditIndex = -1;
        internal bool coldRecoveryWake, unsupportedRecoveryDriver;
        internal ColdRecoverySchedule.Node coldRecoveryNode;
    }
    private List<int> _fastAuditEntries = new List<int>();
    private ColdRecoverySchedule _coldRecovery;
    private bool _auditLanesReady;
    private int _coldRecoveryFrameVisits, _coldRecoveryMetricsFrame = -1, _coldRecoveryOverrunFrame = -1;
    private bool _scheduledColdRecovery;
    internal int FastAuditCount => _fastAuditEntries?.Count ?? 0;
    internal int ColdRecoveryCount => _coldRecovery?.Count ?? 0;
    internal bool ColdRecoveryEnabled { get; private set; }
    internal bool ColdRecoveryPolicyInitialized => _coldRecovery != null;
    internal double DynamicAuditBudgetMilliseconds => _host == null ? double.NaN : _host.MaxDynamicAuditMilliseconds?.Value ?? SettingDefaults.MaxDynamicAuditMilliseconds;
    internal double ColdRecoverySweepSeconds => _coldRecovery?.SweepSeconds ?? SettingDefaults.ColdRecoverySweepSeconds;
    internal double ColdRecoveryPauseSeconds => _coldRecovery?.PauseSeconds ?? SettingDefaults.ColdRecoveryPauseSeconds;
    internal ColdRecoveryPhase ColdRecoveryPhase => _coldRecovery?.Phase ?? FuckThisCulling.Engine.ColdRecoveryPhase.Idle;
    internal AuditLane AuditLaneFor(int index)
    {
        var e = _entries[index];
        if (e.auditIndex < 0 || e.retired)
            return AuditLane.None;
        return _coldRecovery != null && _coldRecovery.Contains(e.coldRecoveryNode) ? AuditLane.ColdRecovery : AuditLane.Fast;
    }
    private void InitializeAuditLanes()
    {
        ColdRecoveryEnabled = _host.SlowUnsupportedRecovery?.Value ?? SettingDefaults.SlowUnsupportedRecovery;
        double sweep = _host.ColdRecoverySweepSeconds?.Value ?? SettingDefaults.ColdRecoverySweepSeconds, pause = _host.ColdRecoveryPauseSeconds?.Value ?? SettingDefaults.ColdRecoveryPauseSeconds;
        if (double.IsNaN(sweep) || double.IsInfinity(sweep) || sweep <= 0)
            sweep = SettingDefaults.ColdRecoverySweepSeconds;
        if (double.IsNaN(pause) || double.IsInfinity(pause) || pause < 0)
            pause = SettingDefaults.ColdRecoveryPauseSeconds;
        _coldRecovery = new ColdRecoverySchedule(sweep, pause);
        _fastAuditEntries = new List<int>(_coverageAuditEntries.Count);
        _auditLanesReady = true;
        foreach (int index in _coverageAuditEntries)
            SyncAuditLane(index);
    }
    private bool QualifiesForColdRecovery(int index, Entry e)
    {
        // Driver liveness is cached during registration/rebind/full refresh.
        // Classification never queries hierarchy, native properties or bounds.
        // Shadow-group membership does not disqualify: a cold entry is never
        // owned, so it always counts as visible and pins every linked group
        // drawing. Stale membership only delays savings; joining a new sibling
        // group waits for the scheduled full check like any cold entry.
        return ColdRecoveryEnabled && e.auditIndex >= 0 && e.dynamic && !e.retired && !e.attachedToPlayer && !e.coldRecoveryWake && e.unsupportedRecoveryDriver &&
            ReferenceEquals(e.loot, null) && ReferenceEquals(e.interactive, null) && ReferenceEquals(e.window, null) &&
            _boxes[index].valid == 0 && !e.owned && !e.pending && !e.desired && !e.waiting && !e.retry && !e.admitted && e.occludedSamples == 0;
    }
    private void RemoveFastAudit(int index)
    {
        var e = _entries[index];
        if (e.fastAuditIndex < 0)
            return;
        int tail = _fastAuditEntries[_fastAuditEntries.Count - 1];
        _fastAuditEntries[e.fastAuditIndex] = tail;
        _entries[tail].fastAuditIndex = e.fastAuditIndex;
        _fastAuditEntries.RemoveAt(_fastAuditEntries.Count - 1);
        e.fastAuditIndex = -1;
    }
    private void SyncAuditLane(int index)
    {
        if (!_auditLanesReady)
            return;
        var e = _entries[index];
        bool cold = QualifiesForColdRecovery(index, e);
        if (cold)
        {
            RemoveFastAudit(index);
            if (e.coldRecoveryNode == null)
                e.coldRecoveryNode = new ColdRecoverySchedule.Node(index);
            _coldRecovery.Add(e.coldRecoveryNode);
            return;
        }
        if (_coldRecovery.Contains(e.coldRecoveryNode))
        {
            _coldRecovery.Remove(e.coldRecoveryNode);
            if (e.auditIndex >= 0 && !e.retired)
                Metrics?.Add(RuntimeMetrics.Counter.ColdRecoveryPromotions);
        }
        if (e.auditIndex < 0 || e.retired)
        {
            RemoveFastAudit(index);
            return;
        }
        if (e.fastAuditIndex < 0)
        {
            e.fastAuditIndex = _fastAuditEntries.Count;
            _fastAuditEntries.Add(index);
        }
    }
    private void SyncAuditLane(Entry e)
    {
        if (_auditLanesReady && e.auditIndex >= 0)
            SyncAuditLane(_coverageAuditEntries[e.auditIndex]);
    }
    private void WakeColdRecovery(int index)
    {
        var e = _entries[index];
        e.coldRecoveryWake = true;
        e.coldAuditRemaining = 0;
        SyncAuditLane(index);
    }
    private void TickColdRecovery(double now)
    {
        if (_coldRecovery == null)
            return;
        int edge = _coldRecovery.Tick(now);
        if (edge == 1)
            Metrics?.Add(RuntimeMetrics.Counter.ColdRecoverySweepsStarted);
        else if (edge == 2)
            Metrics?.Add(RuntimeMetrics.Counter.ColdRecoverySweepsCompleted);
    }
    private void RecordColdRecoveryOverrun(double now)
    {
        if (_coldRecoveryOverrunFrame != Time.frameCount && _coldRecovery.IsOverrun(now))
        {
            _coldRecoveryOverrunFrame = Time.frameCount;
            Metrics?.Add(RuntimeMetrics.Counter.ColdRecoveryOverrunFrames);
        }
    }
    private void RunBackgroundAudit(double now)
    {
        // Normal initialization is after boxes and shadow memberships. Isolated
        // native fixtures can also enter here after constructing cached state.
        if (!_auditLanesReady)
            InitializeAuditLanes();
        TickColdRecovery(now);
        if (_coldRecoveryMetricsFrame != Time.frameCount)
        {
            _coldRecoveryMetricsFrame = Time.frameCount;
            if (_coldRecovery.Phase == FuckThisCulling.Engine.ColdRecoveryPhase.Pause)
                Metrics?.Add(RuntimeMetrics.Counter.ColdRecoveryPauseFrames);
        }
        int available = Math.Max(0, (_host.MaxUnownedDynamicRefreshesPerFrame?.Value ?? SettingDefaults.MaxUnownedDynamicRefreshesPerFrame) - _unownedRefreshes);
        int inspect = Math.Min(FastAuditCount, available);
        int coldLimit = Math.Min(ColdRecoverySchedule.PerFrameCap - _coldRecoveryFrameVisits, available - inspect);
        double auditLimit = _host.MaxDynamicAuditMilliseconds?.Value ?? SettingDefaults.MaxDynamicAuditMilliseconds;
        if (_coverageAuditMs >= auditLimit || available == 0 || inspect == 0 && (coldLimit <= 0 || _coldRecovery.Due(now) == 0))
        {
            RecordColdRecoveryOverrun(now);
            return;
        }
        var auditMetrics = Metrics;
        long auditStart = Stopwatch.GetTimestamp();
        int visits = 0;
        try
        {
            _coverageAuditScope = true;
            auditMetrics?.BeginBackgroundAudit();
            for (int n = 0; n < inspect && FastAuditCount > 0; n++)
            {
                if (_coverageAuditMs + MillisecondsSince(auditStart) >= auditLimit)
                {
                    Metrics?.Add(RuntimeMetrics.Counter.AuditBudgetExhausted);
                    break;
                }
                if (_refreshCursor >= FastAuditCount)
                    _refreshCursor = 0;
                int index = _fastAuditEntries[_refreshCursor++];
                _unownedRefreshes++;
                visits++;
                VisitBackgroundEntry(index, false);
            }
            // Fast work always owns the original safety budget. Cold work
            // may consume only what remains of both its count and time caps.
            coldLimit = Math.Min(ColdRecoverySchedule.PerFrameCap - _coldRecoveryFrameVisits, Math.Max(0, (_host.MaxUnownedDynamicRefreshesPerFrame?.Value ?? SettingDefaults.MaxUnownedDynamicRefreshesPerFrame) - _unownedRefreshes));
            for (int n = 0; n < coldLimit && _coldRecovery.Due(now) > 0; n++)
            {
                if (_coverageAuditMs + MillisecondsSince(auditStart) >= auditLimit)
                {
                    Metrics?.Add(RuntimeMetrics.Counter.AuditBudgetExhausted);
                    break;
                }
                if (!_coldRecovery.TryTake(now, out int index))
                    break;
                _unownedRefreshes++;
                _coldRecoveryFrameVisits++;
                visits++;
                VisitBackgroundEntry(index, true);
            }
        }
        finally
        {
            if (visits > 0)
            {
                double elapsed = MillisecondsSince(auditStart);
                _coverageAuditMs += elapsed;
                Metrics?.Duration(RuntimeMetrics.Counter.AuditMs, elapsed);
                Metrics?.Add(RuntimeMetrics.Counter.AuditCalls);
            }
            _coverageAuditScope = _scheduledColdRecovery = false;
            auditMetrics?.EndBackgroundAudit();
        }
        TickColdRecovery(now);
        RecordColdRecoveryOverrun(now);
    }
    private void VisitBackgroundEntry(int index, bool cold)
    {
        var e = _entries[index];
        _scheduledColdRecovery = cold;
        if (cold)
        {
            e.coldAuditRemaining = 0;
            e.checkedPass = -1;
        }
        Metrics?.Add(RuntimeMetrics.Counter.AuditVisits);
        Metrics?.Add(cold ? RuntimeMetrics.Counter.ColdRecoveryVisits : RuntimeMetrics.Counter.FastAuditVisits);
        Metrics?.Add(!e.owned && !e.pending && !e.desired && !e.waiting ? RuntimeMetrics.Counter.AuditColdVisits : RuntimeMetrics.Counter.AuditActiveProofVisits);
        _auditStudy?.Visit(e);
        _auditStudy?.VisitLane(e, cold ? AuditLane.ColdRecovery : AuditLane.Fast);
        CoverageAuditChecks++;
        if (RefreshDynamicEntryCore(index))
            CoverageAuditBoundsReads++;
        else
            CoverageAuditCheapChecks++;
        _scheduledColdRecovery = false;
    }
}
