using System;
using System.Diagnostics;
using FuckThisCulling.Diagnostics;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The audits that revalidate slots nothing else watches: the static-renderer sweep run once per query, and the budgeted background audit of the dynamic
/// slots in the <see cref="AuditLanes"/> fast and cold-recovery lanes, run once per coverage refresh.
/// </summary>
/// <remarks>
/// <para>
/// Owns the sweep cursors, the per-frame audit budget accounting (the shared count and time caps and the cold-recovery per-frame visits), the cold-recovery
/// schedule ticks and the audit-visit counters. Lane membership itself belongs to <see cref="AuditLanes"/>; every renderer and box mutation a visit causes goes
/// through <see cref="SlotLifecycle"/>. Reads the registry, the boxes and the proof tables only for the static sweep and for the cold/active visit
/// classification, and never writes them.
/// </para>
/// <para>Not thread-safe; main thread only.</para>
/// </remarks>
internal sealed class CoverageAudit
{
    private readonly PluginSettings _settings;
    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    private readonly CandidateTable _candidates;
    private readonly HideQueue _hideQueue;
    private readonly SuppressionLedger _ledger;
    private readonly AuditLanes _lanes;
    private readonly SlotLifecycle _lifecycle;

    // The static sweep: a 64-slot window of the registry every quarter second of unscaled time.
    private int _auditCursor;
    private float _nextAudit;

    // The background audit: the fast-lane round-robin position and the shared per-frame budgets (reset by BeginFrame).
    private int _refreshCursor;
    private int _unownedRefreshes;
    private double _coverageAuditMs;
    private int _coldRecoveryFrameVisits;
    // At most one pause-frame count and one overrun count per Unity frame, however many callbacks reach the audit.
    private int _coldRecoveryMetricsFrame = -1;
    private int _coldRecoveryOverrunFrame = -1;

    // The audit population study's visit events; the study is engine-private, so they arrive as delegates (null when no study runs).
    private Action<int> _studyVisit;
    private Action<int, AuditLane> _studyVisitLane;

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

    /// <summary>Creates the audit with no state of its own beyond the cursors and budgets.</summary>
    /// <param name="settings">The plugin settings; the fallback-audit count and time caps are read live, the cold-recovery policy only through <see cref="InitializeLanes"/>.</param>
    /// <param name="registry">Slot identity: dynamic, retired, renderer, cached matrix and the eligible-layer bookkeeping.</param>
    /// <param name="boxes">The query boxes the static sweep revalidates.</param>
    /// <param name="candidates">The proof state read to classify a visit as cold or active-proof.</param>
    /// <param name="hideQueue">The pending hides, read to classify a visit.</param>
    /// <param name="ledger">The engine's owned hides, read to classify a visit.</param>
    /// <param name="lanes">The fast and cold lanes the background audit visits.</param>
    /// <param name="lifecycle">The slot lifecycle that eligibility, promotion, invalidation, bounds and the full refresh go through.</param>
    internal CoverageAudit(PluginSettings settings, RendererRegistry registry, QueryBoxes boxes, CandidateTable candidates, HideQueue hideQueue, SuppressionLedger ledger,
        AuditLanes lanes, SlotLifecycle lifecycle)
    {
        _settings = settings;
        _registry = registry;
        _boxes = boxes;
        _candidates = candidates;
        _hideQueue = hideQueue;
        _ledger = ledger;
        _lanes = lanes;
        _lifecycle = lifecycle;
    }

    #region Counters

    /// <summary>The full dynamic-geometry checks the background audit ran this frame (reset by <see cref="BeginFrame"/>).</summary>
    internal int CoverageAuditChecks { get; private set; }

    /// <summary>How many of this frame's checks found nothing to read (no bounds read).</summary>
    internal int CoverageAuditCheapChecks { get; private set; }

    /// <summary>How many of this frame's checks read the renderer's bounds.</summary>
    internal int CoverageAuditBoundsReads { get; private set; }

    #endregion

    #region Study

    /// <summary>
    /// Binds (or, with nulls, unbinds) the audit population study's visit events. Called by the engine when a study begins and ends.
    /// </summary>
    /// <param name="visit">The slot was visited by the background audit.</param>
    /// <param name="visitLane">The lane the visited slot was taken from.</param>
    internal void BindStudy(Action<int> visit, Action<int, AuditLane> visitLane)
    {
        _studyVisit = visit;
        _studyVisitLane = visitLane;
    }

    #endregion

    #region Lanes

    /// <summary>
    /// Captures the cold-recovery policy from the settings and starts the lanes. The capture sites are the Audit phase of preparation and the lazy paths that
    /// find the lanes not ready (<see cref="Refresh"/>, <see cref="RunBackgroundAudit"/>).
    /// </summary>
    internal void InitializeLanes() => _lanes.Initialize(ColdRecoveryPolicy.Capture(_settings));

    #endregion

    #region Static sweep

    /// <summary>
    /// Revalidates up to 64 static slots every quarter second of unscaled time, advancing a round-robin cursor over the registry. A moved renderer is promoted to
    /// dynamic; a changed eligibility invalidates the slot and rewrites its query validity. Called once per query, between the submit guards and the bounds flush.
    /// </summary>
    internal void Audit()
    {
        if (Time.unscaledTime < _nextAudit)
            return;
        _nextAudit = Time.unscaledTime + .25f;
        int begin = _auditCursor;
        int count = Math.Min(64, _registry.Count - begin);
        for (int i = begin; i < begin + count; i++)
        {
            if (_registry.IsDynamic(i) || _registry.IsRetired(i))
                continue;
            var renderer = _registry.Renderer(i);
            uint value = renderer == null ? 20u : renderer.localToWorldMatrix != _registry.Matrix(i) ? 22u : _lifecycle.EligibleNow(i) ? 1u : 0u;
            if (value == 1)
                _registry.NoteEligibleLayer(renderer.gameObject.layer);
            if (value == 22)
            {
                _lifecycle.Promote(i);
                continue;
            }
            if (_boxes.Valid(i) != value)
            {
                _lifecycle.Invalidate(i);
                if (_boxes.Valid(i) == 1)
                    _registry.RemoveEligible(_registry.Kind(i));
                if (value == 1)
                    _registry.AddEligible(_registry.Kind(i));
                _boxes.SetValid(i, value);
                _lifecycle.MarkBoundsDirty(i);
            }
        }
        _auditCursor = (begin + count) % _registry.Count;
    }

    #endregion

    #region Background audit

    /// <summary>
    /// Starts a coverage-refresh frame: clears the shared audit time budget, the visit counters and the unowned-refresh and cold-visit counts. The engine calls
    /// it on the first coverage refresh of each Unity frame.
    /// </summary>
    internal void BeginFrame()
    {
        _coverageAuditMs = 0;
        CoverageAuditChecks = CoverageAuditCheapChecks = CoverageAuditBoundsReads = 0;
        _unownedRefreshes = _coldRecoveryFrameVisits = 0;
    }

    /// <summary>
    /// The audit step of a coverage refresh: starts the lanes when they are not ready, then runs the background audit at the current unscaled time. The time
    /// is read only while cold recovery has slots or a running phase; otherwise the schedule is never consulted and 0 is passed.
    /// </summary>
    internal void Refresh()
    {
        if (!_lanes.IsReady)
            InitializeLanes();
        RunBackgroundAudit(_lanes.ColdCount > 0 || _lanes.Phase != ColdRecoveryPhase.Idle ? Time.unscaledTimeAsDouble : 0);
    }

    /// <summary>
    /// Visits fast-lane slots round-robin, then due cold-recovery slots, each visit a full dynamic refresh. The fast lane owns the shared count and time caps;
    /// the cold lane may only spend what remains of both and of its own per-frame cap. The schedule is ticked before and after, and a sweep that outlasts its
    /// length is counted once per frame.
    /// </summary>
    /// <param name="now">The unscaled time in seconds the cold-recovery schedule is paced by.</param>
    internal void RunBackgroundAudit(double now)
    {
        // Normal initialization is after boxes and shadow memberships. Isolated
        // native fixtures can also enter here after constructing cached state.
        if (!_lanes.IsReady)
            InitializeLanes();
        TickColdRecovery(now);
        if (_coldRecoveryMetricsFrame != Time.frameCount)
        {
            _coldRecoveryMetricsFrame = Time.frameCount;
            if (_lanes.Phase == ColdRecoveryPhase.Pause)
                Metrics?.Add(RuntimeMetrics.Counter.ColdRecoveryPauseFrames);
        }
        int available = Math.Max(0, _settings.MaxUnownedDynamicRefreshesPerFrame.Value - _unownedRefreshes);
        int inspect = Math.Min(_lanes.FastCount, available);
        int coldLimit = Math.Min(ColdRecoverySchedule.PerFrameCap - _coldRecoveryFrameVisits, available - inspect);
        double auditLimit = _settings.MaxDynamicAuditMilliseconds.Value;
        if (_coverageAuditMs >= auditLimit || available == 0 || inspect == 0 && (coldLimit <= 0 || _lanes.ColdDue(now) == 0))
        {
            RecordColdRecoveryOverrun(now);
            return;
        }
        var auditMetrics = Metrics;
        long auditStart = Stopwatch.GetTimestamp();
        int visits = 0;
        try
        {
            auditMetrics?.BeginBackgroundAudit();
            for (int n = 0; n < inspect && _lanes.FastCount > 0; n++)
            {
                if (_coverageAuditMs + MillisecondsSince(auditStart) >= auditLimit)
                {
                    Metrics?.Add(RuntimeMetrics.Counter.AuditBudgetExhausted);
                    break;
                }
                if (_refreshCursor >= _lanes.FastCount)
                    _refreshCursor = 0;
                int index = _lanes.FastAt(_refreshCursor++);
                _unownedRefreshes++;
                visits++;
                VisitBackgroundEntry(index, false);
            }
            // Fast work always owns the original safety budget. Cold work
            // may consume only what remains of both its count and time caps.
            coldLimit = Math.Min(ColdRecoverySchedule.PerFrameCap - _coldRecoveryFrameVisits, Math.Max(0, _settings.MaxUnownedDynamicRefreshesPerFrame.Value - _unownedRefreshes));
            for (int n = 0; n < coldLimit && _lanes.ColdDue(now) > 0; n++)
            {
                if (_coverageAuditMs + MillisecondsSince(auditStart) >= auditLimit)
                {
                    Metrics?.Add(RuntimeMetrics.Counter.AuditBudgetExhausted);
                    break;
                }
                if (!_lanes.TryTakeCold(now, out int index))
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
            auditMetrics?.EndBackgroundAudit();
        }
        TickColdRecovery(now);
        RecordColdRecoveryOverrun(now);
    }

    private void VisitBackgroundEntry(int index, bool cold)
    {
        if (cold)
        {
            _lanes.SetColdRemaining(index, 0);
            _registry.ClearChecked(index);
        }
        Metrics?.Add(RuntimeMetrics.Counter.AuditVisits);
        Metrics?.Add(cold ? RuntimeMetrics.Counter.ColdRecoveryVisits : RuntimeMetrics.Counter.FastAuditVisits);
        Metrics?.Add(!_ledger.IsOwned(index) && !_hideQueue.IsPending(index) && !_candidates.IsDesired(index) && !_candidates.IsWaiting(index) ? RuntimeMetrics.Counter.AuditColdVisits : RuntimeMetrics.Counter.AuditActiveProofVisits);
        _studyVisit?.Invoke(index);
        _studyVisitLane?.Invoke(index, cold ? AuditLane.ColdRecovery : AuditLane.Fast);
        CoverageAuditChecks++;
        if (_lifecycle.RefreshDynamicEntryCore(index, true, cold))
            CoverageAuditBoundsReads++;
        else
            CoverageAuditCheapChecks++;
    }

    private void TickColdRecovery(double now)
    {
        int edge = _lanes.Tick(now);
        if (edge == 1)
            Metrics?.Add(RuntimeMetrics.Counter.ColdRecoverySweepsStarted);
        else if (edge == 2)
            Metrics?.Add(RuntimeMetrics.Counter.ColdRecoverySweepsCompleted);
    }

    private void RecordColdRecoveryOverrun(double now)
    {
        if (_coldRecoveryOverrunFrame != Time.frameCount && _lanes.IsOverrun(now))
        {
            _coldRecoveryOverrunFrame = Time.frameCount;
            Metrics?.Add(RuntimeMetrics.Counter.ColdRecoveryOverrunFrames);
        }
    }

    private static double MillisecondsSince(long start) => (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;

    #endregion
}
