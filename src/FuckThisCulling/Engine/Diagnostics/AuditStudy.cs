using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using FuckThisCulling.Diagnostics;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// One audit population study of a runtime-metrics capture: every dynamic renderer the background audit tracked, its eligibility, driver and query-validity
/// history and its audit visits, written to the capture's <c>.audit-population.csv</c> and <c>.audit-summary.csv</c>.
/// </summary>
/// <remarks>
/// <para>
/// The engine root creates a study when a capture attaches, binds it as the <see cref="IAuditStudyObserver"/> of the slot lifecycle, the coverage audit and
/// the suppression component, and ends it with <see cref="Close"/>. The study only reads engine state through the components handed to its constructor,
/// which it releases when it closes; the exported rows keep their own copy of what they need. The persisted headers and rows are byte-stable.
/// </para>
/// <para>Main thread only.</para>
/// </remarks>
internal sealed class AuditStudy : IAuditStudyObserver
{
    #region Persisted headers

    /// <summary>The population CSV header. Persisted: column names and order are byte-stable and match <see cref="WritePopulation"/>'s row layout.</summary>
    internal const string PopulationHeader = "engineEpoch,entryIndex,incarnation,rendererId,uniqueSubjectId,cohort,rendererPath,scene,bodyDriverPath,animatorDriverPath,animationDriverPath," +
        "initialReason,initialDriverFlags,currentReason,currentDriverFlags,initialCold,initialQueryValid,currentQueryValid,visits,coldVisits,deferredVisits,fullChecks,firstVisitFrame,lastVisitFrame," +
        "firstVisitSeconds,lastVisitSeconds,policyRecoveryEvents,queryRecoveryEvents,everPolicyEligible,everQueryValid,everSuppressedAfterRecovery,boundaryPolicyRecoveryEvents,boundaryQueryRecoveryEvents," +
        "invalidations,parentChanges,ownerChanges,geometryChanges,reasonChanges,removed,retired,auditMemberAtEnd,exitStatus,observationStartSeconds,observationEndSeconds,neverObservedChange,auditTicks," +
        "studyStatus,studyError,initialQueryInvalidReason,currentQueryInvalidReason,initialActive,currentActive,initialEnabled,currentEnabled,initialForceRenderingOff,currentForceRenderingOff," +
        "initialShadowGroups,currentShadowGroups,currentRendererPath,currentScene,currentBodyDriverPath,currentAnimatorDriverPath,currentAnimationDriverPath,driverChanges,queryChanges,hideEvents," +
        "restoreEvents,auditRemovalSeconds,boundaryStateChanges,initialAuditLane,currentAuditLane,fastVisits,coldRecoveryVisits";
    /// <summary>The summary CSV header. Persisted: column names and order are byte-stable and match the rows <see cref="WriteSummary"/> writes.</summary>
    internal const string SummaryHeader = "engineEpoch,initialReason,initialDriverFlags,baselineUnique,addedUnique,visitedUnique,unvisitedUnique,fullCheckedUnique,coldPolicyIneligibleUnique," +
        "coldQueryInvalidUnique,everPolicyEligibleUnique,everQueryValidUnique,everSuppressedAfterRecoveryUnique,neverObservedChangeUnique,retiredUnique,removedUnique,visits,coldVisits," +
        "deferredVisits,fullChecks,policyRecoveryEvents,queryRecoveryEvents,boundaryPolicyRecoveryEvents,boundaryQueryRecoveryEvents,observationStartSeconds,observationEndSeconds,boundaryMs," +
        "auditTicks,studyStatus,studyError,exitStatus";

    #endregion

    #region State

    /// <summary>Per-renderer record of one study, keyed by registry incarnation. A passive record: only the study writes it.</summary>
    private sealed class Subject
    {
        /// <summary>Registry slot index, registration incarnation and renderer id; the driver flags at Add and now (bit 1 body, 2 animator, 4 animation); the first and last audit-visit frame (-1 before any).</summary>
        internal int index, incarnation, rendererId, initialFlags, currentFlags, firstFrame = -1, lastFrame = -1;
        /// <summary>The unique subject number within the capture, then the counters exported per subject: audit visits, cold visits, deferred visits, full policy checks, policy/query recoveries, boundary recoveries, and the invalidation/parent/owner/geometry/reason change events.</summary>
        internal long id, visits, coldVisits, deferred, full, policyRecovery, queryRecovery, boundaryPolicy, boundaryQuery, invalidations, parents, owners, geometry, reasons;
        /// <summary>Counters of driver-flag changes, query-validity changes, hide events, restore events and native boundary-state changes.</summary>
        internal long driverChanges, queryChanges, hides, restores, boundaryChanges;
        /// <summary>Counters of audit visits taken on the fast lane and on the cold-recovery lane.</summary>
        internal long fastVisits, coldRecoveryVisits;
        /// <summary>The audit lane at Add and at the latest observation.</summary>
        internal AuditLane initialLane, currentLane;
        /// <summary>Cohort (<c>baseline</c> or <c>addition</c>), the path, scene and driver paths captured at Add, and the exit status (<c>observing</c> until the study closes or the subject retires).</summary>
        internal string cohort, path, scene, body, animator, animation, exit = "observing";
        /// <summary>The query-invalid reason at Add and now, and the renderer path, scene and driver paths seen at the latest boundary pass.</summary>
        internal string initialQueryReason, currentQueryReason, currentPath, currentScene, currentBody, currentAnimator, currentAnimation;
        /// <summary>Native state at Add and at the latest boundary pass: active, enabled and forceRenderingOff as 1/0 (-1 when the renderer is destroyed), and the shadow group count.</summary>
        internal int initialActive, currentActive, initialEnabled, currentEnabled, initialForced, currentForced, initialGroups, currentGroups;
        /// <summary>The audit eligibility reason at Add and at the latest observation.</summary>
        internal AuditReason initialReason, currentReason;
        /// <summary>The registry record captured at Add: keeps reading the occupant's record after the slot is retired and reused.</summary>
        internal RendererRegistry.View view;
        /// <summary>The query-box validity value at Add and at the latest observation (1 is valid).</summary>
        internal uint initialQuery, currentQuery;
        /// <summary>Flags: cold at Add (not owned, queued, desired or waiting); ever recovered to policy-eligible or query-valid while cold; hidden after such a recovery; removed from the audit; retired; still an audit member.</summary>
        internal bool cold, everPolicy, everQuery, suppressed, removed, retired, member;
        /// <summary>Capture-clock seconds of the observation start and end, the first and last audit visit, and the audit removal (-1 until each happens).</summary>
        internal double start, end, first = -1, last = -1, removal = -1;
        /// <summary>Whether any event, removal or retirement changed the subject after Add.</summary>
        internal bool Changed => removed || retired || invalidations + parents + owners + geometry + reasons + driverChanges + queryChanges + hides + restores + boundaryChanges != 0;
    }

    /// <summary>The engine components the study reads; reset to default when the study closes so a retained study does not keep the engine's arrays alive.</summary>
    private readonly struct Sources
    {
        /// <summary>Slot identity and the renderer record captured per subject.</summary>
        internal readonly RendererRegistry Registry;
        /// <summary>The query boxes whose validity the study observes.</summary>
        internal readonly QueryBoxes Boxes;
        /// <summary>The proof table that classifies a visit as cold.</summary>
        internal readonly CandidateTable Candidates;
        /// <summary>The pending hides that classify a visit as cold.</summary>
        internal readonly HideQueue HideQueue;
        /// <summary>The engine's owned hides.</summary>
        internal readonly SuppressionLedger Ledger;
        /// <summary>The audit membership and lanes.</summary>
        internal readonly AuditLanes AuditLanes;
        /// <summary>The slot lifecycle that evaluates eligibility.</summary>
        internal readonly SlotLifecycle Lifecycle;
        /// <summary>The shadow policy's group membership per slot.</summary>
        internal readonly ShadowProxyController Shadows;

        /// <summary>Binds the engine components the study reads.</summary>
        /// <param name="registry">Slot identity and the renderer record captured per subject.</param>
        /// <param name="boxes">The query boxes whose validity the study observes.</param>
        /// <param name="candidates">The proof table that classifies a visit as cold.</param>
        /// <param name="hideQueue">The pending hides that classify a visit as cold.</param>
        /// <param name="ledger">The engine's owned hides.</param>
        /// <param name="auditLanes">The audit membership and lanes.</param>
        /// <param name="lifecycle">The slot lifecycle that evaluates eligibility.</param>
        /// <param name="shadows">The shadow policy's group membership per slot.</param>
        internal Sources(RendererRegistry registry, QueryBoxes boxes, CandidateTable candidates, HideQueue hideQueue, SuppressionLedger ledger, AuditLanes auditLanes,
            SlotLifecycle lifecycle, ShadowProxyController shadows)
        {
            Registry = registry;
            Boxes = boxes;
            Candidates = candidates;
            HideQueue = hideQueue;
            Ledger = ledger;
            AuditLanes = auditLanes;
            Lifecycle = lifecycle;
            Shadows = shadows;
        }
    }

    private Sources _src;
    private readonly RuntimeMetrics _metrics;
    private readonly int _epoch;
    // Keyed by the registry's incarnation: unique per registration, so a reused slot starts a new subject.
    private readonly Dictionary<int, Subject> _lookup = [];
    private readonly List<Subject> _subjects = [];
    private int _frame;
    private double _seconds;
    private bool _closed;

    #endregion

    #region Construction

    /// <summary>Starts a study on the capture's clock and takes the first frame/time batch.</summary>
    /// <param name="metrics">The capture the study belongs to; its clock stamps every event and it numbers the unique subjects.</param>
    /// <param name="epoch">The study's engine epoch within the capture.</param>
    /// <param name="registry">Slot identity and the renderer record captured per subject.</param>
    /// <param name="boxes">The query boxes whose validity the study observes.</param>
    /// <param name="candidates">The proof table that classifies a visit as cold.</param>
    /// <param name="hideQueue">The pending hides that classify a visit as cold.</param>
    /// <param name="ledger">The engine's owned hides.</param>
    /// <param name="auditLanes">The audit membership and lanes.</param>
    /// <param name="lifecycle">The slot lifecycle that evaluates eligibility.</param>
    /// <param name="shadows">The shadow policy's group membership per slot.</param>
    internal AuditStudy(RuntimeMetrics metrics, int epoch, RendererRegistry registry, QueryBoxes boxes, CandidateTable candidates, HideQueue hideQueue,
        SuppressionLedger ledger, AuditLanes auditLanes, SlotLifecycle lifecycle, ShadowProxyController shadows)
    {
        _src = new Sources(registry, boxes, candidates, hideQueue, ledger, auditLanes, lifecycle, shadows);
        _metrics = metrics;
        _epoch = epoch;
        Started = metrics.AuditSeconds;
        Batch();
    }

    #endregion

    #region Study state

    /// <summary>The capture clock (seconds) when the study started.</summary>
    internal readonly double Started;

    /// <summary>The capture clock when the study closed.</summary>
    internal double Ended { get; private set; }

    /// <summary>Milliseconds the baseline boundary pass took.</summary>
    internal double BaselineBoundaryMs { get; private set; }

    /// <summary>Milliseconds the final boundary pass took.</summary>
    internal double FinalBoundaryMs { get; private set; }

    /// <summary>Both boundary passes together.</summary>
    internal double BoundaryMs => BaselineBoundaryMs + FinalBoundaryMs;

    /// <summary>The first failure the study observed, or empty.</summary>
    internal string Error { get; private set; } = "";

    /// <summary>How the study ended: <c>observing</c> until <see cref="Close"/> sets the closing status.</summary>
    internal string Exit { get; private set; } = "observing";

    /// <summary>The capture the study belongs to.</summary>
    internal RuntimeMetrics Metrics => _metrics;

    /// <summary><c>complete</c> unless a failure was recorded.</summary>
    internal string Status => Error.Length == 0 ? "complete" : "incomplete";

    /// <summary>Records the first failure; later ones keep the first.</summary>
    /// <param name="ex">The failure.</param>
    internal void Failed(Exception ex)
    {
        if (Error.Length == 0)
            Error = ex.GetType().Name + ": " + ex.Message;
    }

    /// <summary>Takes the capture's current frame and time for the events that follow.</summary>
    internal void Batch()
    {
        _frame = _metrics.CurrentFrame;
        _seconds = _metrics.AuditSeconds;
    }

    #endregion

    #region Subjects

    private static int Drivers(in RendererRegistry.View v) => (v.Body != null ? 1 : 0) | (v.Animator != null ? 2 : 0) | (v.Animation != null ? 4 : 0);
    private bool Cold(int index) => !_src.Ledger.IsOwned(index) && !_src.HideQueue.IsPending(index) && !_src.Candidates.IsDesired(index) && !_src.Candidates.IsWaiting(index);
    private static string Path(Transform t)
    {
        if (ReferenceEquals(t, null))
            return "unavailable";
        if (t == null)
            return "destroyed";
        var b = new StringBuilder(t.name);
        while (t.parent != null)
        {
            t = t.parent;
            b.Insert(0, t.name + "/");
        }
        return b.ToString();
    }
    private static string Driver(Component c) => ReferenceEquals(c, null) ? "unavailable" : c == null ? "destroyed" : Path(c.transform);
    private bool Find(int slot, out Subject s) => _lookup.TryGetValue(_src.Registry.Incarnation(slot), out s);
    private void NativeBoundary(Subject s, bool initial)
    {
        var view = s.view;
        var r = view.Renderer;
        s.currentActive = r == null ? -1 : (view.GameObject ?? r.gameObject).activeInHierarchy ? 1 : 0;
        s.currentEnabled = r == null ? -1 : r.enabled ? 1 : 0;
        s.currentForced = r == null ? -1 : r.forceRenderingOff ? 1 : 0;
        s.currentGroups = _src.Shadows.GroupCount(s.index);
        s.currentPath = Path(view.Transform);
        s.currentScene = view.GameObject == null ? "destroyed/unavailable" : view.GameObject.scene.path + "|" + view.GameObject.scene.name;
        s.currentBody = Driver(view.Body);
        s.currentAnimator = Driver(view.Animator);
        s.currentAnimation = Driver(view.Animation);
        s.currentQueryReason = s.currentQuery == 1 ? "valid" : view.Retired ? "retired" : r == null ? "missing-renderer" :
            s.currentEnabled == 0 ? "native-disabled" : s.currentForced == 1 && !_src.Ledger.IsOwned(s.index) ? "forced-off" :
            view.Filter == null || view.Filter.sharedMesh == null ? "no-mesh" : "cached-invalid";
        if (initial)
        {
            s.initialActive = s.currentActive;
            s.initialEnabled = s.currentEnabled;
            s.initialForced = s.currentForced;
            s.initialGroups = s.currentGroups;
            s.initialQueryReason = s.currentQueryReason;
        }
        else if (s.initialActive != s.currentActive || s.initialEnabled != s.currentEnabled || s.initialForced != s.currentForced || s.initialGroups != s.currentGroups ||
            s.path != s.currentPath || s.scene != s.currentScene || s.body != s.currentBody || s.animator != s.currentAnimator || s.animation != s.currentAnimation)
        {
            s.boundaryChanges++;
        }
    }
    private Subject Add(int index, bool baseline)
    {
        int incarnation = _src.Registry.Incarnation(index);
        if (_lookup.TryGetValue(incarnation, out var existing))
            return existing;
        var view = _src.Registry.At(index);
        var s = new Subject
        {
            index = index,
            view = view,
            incarnation = view.Incarnation,
            rendererId = view.RendererId,
            id = _metrics.NextAuditSubject(),
            cohort = baseline ? "baseline" : "addition",
            cold = Cold(index),
            initialReason = _src.Lifecycle.EligibilityReason(index, false),
            initialFlags = Drivers(view),
            initialQuery = _src.Boxes.Valid(index),
            start = _seconds,
            member = true
        };
        s.currentReason = s.initialReason;
        s.currentFlags = s.initialFlags;
        s.currentQuery = s.initialQuery;
        s.initialLane = s.currentLane = _src.AuditLanes.LaneOf(index);
        NativeBoundary(s, true);
        s.path = s.currentPath;
        s.scene = s.currentScene;
        s.body = s.currentBody;
        s.animator = s.currentAnimator;
        s.animation = s.currentAnimation;
        _lookup.Add(incarnation, s);
        _subjects.Add(s);
        return s;
    }

    /// <summary>Snapshots the audit membership: the baseline pass adds every audited slot, the final pass re-observes every subject and its native state.</summary>
    /// <param name="baseline">True for the baseline pass at the study's start, false for the final pass at its close.</param>
    internal void Boundary(bool baseline)
    {
        if (_closed)
            return;
        long start = Stopwatch.GetTimestamp();
        try
        {
            Batch();
            var lanes = _src.AuditLanes;
            for (int position = 0; position < lanes.AuditCount; position++)
            {
                var s = Add(lanes.AuditAt(position), baseline);
                s.member = true;
            }
            if (!baseline)
            {
                foreach (var pair in _lookup)
                {
                    var s = pair.Value;
                    // A retired slot may already hold a replacement registration: never read its box or registry record.
                    bool retired = s.view.Retired;
                    var reason = retired ? AuditReason.Retired : _src.Lifecycle.EligibilityReason(s.index, false);
                    Observe(s, reason, Drivers(s.view), retired ? s.currentQuery : _src.Boxes.Valid(s.index), true);
                    s.member = _src.AuditLanes.IsAudited(s.index) && !retired;
                    s.retired |= retired;
                    NativeBoundary(s, false);
                    s.currentLane = s.member ? _src.AuditLanes.LaneOf(s.index) : AuditLane.None;
                }
            }
        }
        catch (Exception ex)
        {
            Failed(ex);
        }
        finally
        {
            double elapsed = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            if (baseline)
                BaselineBoundaryMs += elapsed;
            else
                FinalBoundaryMs += elapsed;
        }
    }

    #endregion

    #region Observer events

    /// <inheritdoc />
    public void Added(int slot)
    {
        try
        {
            Add(slot, false).member = true;
        }
        catch (Exception ex)
        {
            Failed(ex);
        }
    }

    /// <inheritdoc />
    public void Removed(int slot)
    {
        if (Find(slot, out var s))
        {
            s.removed = true;
            s.member = false;
            s.retired |= s.view.Retired;
            if (s.removal < 0)
                s.removal = _seconds;
        }
    }

    /// <inheritdoc />
    public void Visit(int slot)
    {
        if (!Find(slot, out var s))
            return;
        s.visits++;
        if (Cold(s.index))
            s.coldVisits++;
        if (s.firstFrame < 0)
        {
            s.firstFrame = _frame;
            s.first = _seconds;
        }
        s.lastFrame = _frame;
        s.last = _seconds;
    }

    /// <inheritdoc />
    public void VisitLane(int slot, AuditLane lane)
    {
        if (!Find(slot, out var s))
            return;
        if (lane == AuditLane.Fast)
            s.fastVisits++;
        else if (lane == AuditLane.ColdRecovery)
            s.coldRecoveryVisits++;
    }

    /// <inheritdoc />
    public void Deferred(int slot)
    {
        if (Find(slot, out var s))
            s.deferred++;
    }

    /// <inheritdoc />
    public void Policy(int slot, AuditReason reason)
    {
        if (!Find(slot, out var s))
            return;
        s.full++;
        Observe(s, reason, Drivers(s.view), s.currentQuery, false);
    }

    private void Observe(Subject s, AuditReason reason, int flags, uint query, bool boundary)
    {
        if (reason != s.currentReason)
        {
            s.reasons++;
            if (s.currentReason != AuditReason.Eligible && reason == AuditReason.Eligible)
            {
                if (boundary)
                {
                    s.boundaryPolicy++;
                }
                else
                {
                    s.policyRecovery++;
                    if (s.cold && s.initialReason != AuditReason.Eligible)
                        s.everPolicy = true;
                }
            }
            s.currentReason = reason;
        }
        if (s.currentFlags != flags)
            s.driverChanges++;
        if (s.currentQuery != query)
            s.queryChanges++;
        s.currentFlags = flags;
        if (s.currentQuery != 1 && query == 1)
        {
            if (boundary)
            {
                s.boundaryQuery++;
            }
            else
            {
                s.queryRecovery++;
                if (s.cold && s.initialQuery != 1)
                    s.everQuery = true;
            }
        }
        s.currentQuery = query;
    }

    /// <inheritdoc />
    public void Query(int slot, uint valid)
    {
        if (Find(slot, out var s))
            Observe(s, s.currentReason, Drivers(s.view), valid, false);
    }

    /// <inheritdoc />
    public void Change(int slot, int kind)
    {
        if (!Find(slot, out var s))
            return;
        if (kind == 0)
        {
            s.invalidations++;
        }
        else if (kind == 1)
        {
            s.parents++;
        }
        else if (kind == 2)
        {
            s.owners++;
        }
        else if (kind == 3)
        {
            s.geometry++;
        }
        else if (kind == 4)
        {
            s.retired = true;
            s.exit = "retired";
            s.end = _seconds;
        }
        else if (kind == 5)
        {
            s.hides++;
            if (s.everPolicy || s.everQuery)
                s.suppressed = true;
        }
        else if (kind == 6)
        {
            s.restores++;
        }
    }

    #endregion

    #region Close and export

    /// <summary>
    /// Runs the final boundary pass, stamps every still-observing subject with the exit status and releases the engine components. The caller detaches the
    /// study from the capture afterwards.
    /// </summary>
    /// <param name="status">The exit status, for example <c>capture-stop</c> or <c>engine-disposed</c>.</param>
    internal void Close(string status)
    {
        if (_closed)
            return;
        Boundary(false);
        _closed = true;
        Ended = _metrics.AuditSeconds;
        Exit = status;
        foreach (var s in _subjects)
        {
            if (s.exit == "observing")
            {
                s.exit = s.removed ? "removed-" + status : status;
                s.end = Ended;
            }
        }
        _lookup.Clear();
        _src = default;
    }

    // The audit CSV rule: a value is quoted only when it holds a comma, a quote or a line break; booleans print as 1/0. The census and trace use the always-quoted
    // DiagnosticFormat.Csv instead.
    private static string Csv(object value)
    {
        string text = value is bool ? ((bool)value ? "1" : "0") : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        return text.IndexOfAny([',', '"', '\r', '\n']) < 0 ? text : "\"" + text.Replace("\"", "\"\"") + "\"";
    }
    private static void Row(TextWriter writer, params object[] values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (i != 0)
                writer.Write(',');
            writer.Write(Csv(values[i]));
        }
        writer.WriteLine();
    }
    private bool NeverObservedChange(Subject s) => Exit == "capture-stop" && !s.Changed && s.visits > 0 && s.full > 0;

    /// <summary>Writes one population row per subject.</summary>
    /// <param name="writer">The population CSV, whose header the caller wrote.</param>
    internal void WritePopulation(TextWriter writer)
    {
        foreach (var s in _subjects)
        {
            Row(writer, _epoch, s.index, s.incarnation, s.rendererId, s.id, s.cohort, s.path, s.scene, s.body, s.animator, s.animation,
                s.initialReason, s.initialFlags, s.currentReason, s.currentFlags, s.cold, s.initialQuery, s.currentQuery, s.visits, s.coldVisits, s.deferred, s.full,
                s.firstFrame, s.lastFrame, s.first, s.last, s.policyRecovery, s.queryRecovery, s.everPolicy, s.everQuery, s.suppressed, s.boundaryPolicy, s.boundaryQuery,
                s.invalidations, s.parents, s.owners, s.geometry, s.reasons, s.removed, s.retired, s.member, s.exit, s.start, s.end, NeverObservedChange(s), -1, Status, Error,
                s.initialQueryReason, s.currentQueryReason, s.initialActive, s.currentActive, s.initialEnabled, s.currentEnabled, s.initialForced, s.currentForced,
                s.initialGroups, s.currentGroups, s.currentPath, s.currentScene, s.currentBody, s.currentAnimator, s.currentAnimation, s.driverChanges, s.queryChanges,
                s.hides, s.restores, s.removal, s.boundaryChanges, s.initialLane, s.currentLane, s.fastVisits, s.coldRecoveryVisits);
        }
    }

    /// <summary>Writes the capture row and one summary row per initial reason/driver cohort.</summary>
    /// <param name="writer">The summary CSV, whose header the caller wrote.</param>
    internal void WriteSummary(TextWriter writer)
    {
        var groups = new SortedDictionary<string, List<Subject>>(StringComparer.Ordinal);
        foreach (var s in _subjects)
        {
            string key = s.initialReason + ":" + s.initialFlags;
            if (!groups.TryGetValue(key, out var list))
                groups.Add(key, list = []);
            list.Add(s);
        }
        Summary(writer, "__capture__", 0, []);
        foreach (var group in groups)
        {
            var s = group.Value[0];
            Summary(writer, s.initialReason.ToString(), s.initialFlags, group.Value);
        }
    }
    private void Summary(TextWriter writer, string reason, int flags, List<Subject> list)
    {
        long baseline = 0, added = 0, visited = 0, full = 0, coldPolicy = 0, coldQuery = 0, policy = 0, query = 0, suppressed = 0, unchanged = 0, retired = 0, removed = 0,
            visits = 0, cold = 0, deferred = 0, checks = 0, pr = 0, qr = 0, bp = 0, bq = 0;
        foreach (var s in list)
        {
            if (s.cohort == "baseline")
                baseline++;
            else
                added++;
            if (s.visits > 0)
                visited++;
            if (s.full > 0)
                full++;
            if (s.cold && s.initialReason != AuditReason.Eligible)
                coldPolicy++;
            if (s.cold && s.initialQuery != 1)
                coldQuery++;
            if (s.everPolicy)
                policy++;
            if (s.everQuery)
                query++;
            if (s.suppressed)
                suppressed++;
            if (NeverObservedChange(s))
                unchanged++;
            if (s.retired)
                retired++;
            if (s.removed)
                removed++;
            visits += s.visits;
            cold += s.coldVisits;
            deferred += s.deferred;
            checks += s.full;
            pr += s.policyRecovery;
            qr += s.queryRecovery;
            bp += s.boundaryPolicy;
            bq += s.boundaryQuery;
        }
        Row(writer, _epoch, reason, flags, baseline, added, visited, list.Count - visited, full, coldPolicy, coldQuery, policy, query, suppressed, unchanged, retired, removed,
            visits, cold, deferred, checks, pr, qr, bp, bq, Started, Ended, BoundaryMs, -1, Status, Error, Exit);
    }

    #endregion
}
