using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using FuckThisCulling.Diagnostics;
using UnityEngine;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    // Ordered exactly like the existing short-circuit policy. Native visibility is a separate axis.
    internal enum AuditReason
    {
        Eligible, Retired, MissingRenderer, Proxy, Sky, Player, UnknownDriver, NativeGlass, Window, Loot, Movable, Inactive, Layer, Policy
    }
    private AuditPopulationStudy _auditStudy;
    internal void AttachAuditPopulation(RuntimeMetrics metrics)
    {
        if (metrics != null && !_disposed)
            metrics.AttachAuditEngine(this);
    }
    internal AuditPopulationStudy BeginAuditPopulation(RuntimeMetrics metrics, int epoch)
    {
        _auditStudy = new AuditPopulationStudy(this, metrics, epoch);
        _auditStudy.Boundary(true);
        return _auditStudy;
    }
    internal void EndAuditPopulation(string status)
    {
        var study = _auditStudy;
        if (study == null)
            return;
        study.Close(status);
        _auditStudy = null;
    }

    internal sealed class AuditPopulationStudy
    {
        internal const string PopulationHeader = "engineEpoch,entryIndex,incarnation,rendererId,uniqueSubjectId,cohort,rendererPath,scene,bodyDriverPath,animatorDriverPath,animationDriverPath," +
            "initialReason,initialDriverFlags,currentReason,currentDriverFlags,initialCold,initialQueryValid,currentQueryValid,visits,coldVisits,deferredVisits,fullChecks,firstVisitFrame,lastVisitFrame," +
            "firstVisitSeconds,lastVisitSeconds,policyRecoveryEvents,queryRecoveryEvents,everPolicyEligible,everQueryValid,everSuppressedAfterRecovery,boundaryPolicyRecoveryEvents,boundaryQueryRecoveryEvents," +
            "invalidations,parentChanges,ownerChanges,geometryChanges,reasonChanges,removed,retired,auditMemberAtEnd,exitStatus,observationStartSeconds,observationEndSeconds,neverObservedChange,auditTicks," +
            "studyStatus,studyError,initialQueryInvalidReason,currentQueryInvalidReason,initialActive,currentActive,initialEnabled,currentEnabled,initialForceRenderingOff,currentForceRenderingOff," +
            "initialShadowGroups,currentShadowGroups,currentRendererPath,currentScene,currentBodyDriverPath,currentAnimatorDriverPath,currentAnimationDriverPath,driverChanges,queryChanges,hideEvents," +
            "restoreEvents,auditRemovalSeconds,boundaryStateChanges,initialAuditLane,currentAuditLane,fastVisits,coldRecoveryVisits";
        internal const string SummaryHeader = "engineEpoch,initialReason,initialDriverFlags,baselineUnique,addedUnique,visitedUnique,unvisitedUnique,fullCheckedUnique,coldPolicyIneligibleUnique," +
            "coldQueryInvalidUnique,everPolicyEligibleUnique,everQueryValidUnique,everSuppressedAfterRecoveryUnique,neverObservedChangeUnique,retiredUnique,removedUnique,visits,coldVisits," +
            "deferredVisits,fullChecks,policyRecoveryEvents,queryRecoveryEvents,boundaryPolicyRecoveryEvents,boundaryQueryRecoveryEvents,observationStartSeconds,observationEndSeconds,boundaryMs," +
            "auditTicks,studyStatus,studyError,exitStatus";
        private sealed class Subject
        {
            internal int index, incarnation, rendererId, initialFlags, currentFlags, firstFrame = -1, lastFrame = -1;
            internal long id, visits, coldVisits, deferred, full, policyRecovery, queryRecovery, boundaryPolicy, boundaryQuery, invalidations, parents, owners, geometry, reasons;
            internal long driverChanges, queryChanges, hides, restores, boundaryChanges;
            internal long fastVisits, coldRecoveryVisits;
            internal AuditLane initialLane, currentLane;
            internal string cohort, path, scene, body, animator, animation, exit = "observing";
            internal string initialQueryReason, currentQueryReason, currentPath, currentScene, currentBody, currentAnimator, currentAnimation;
            internal int initialActive, currentActive, initialEnabled, currentEnabled, initialForced, currentForced, initialGroups, currentGroups;
            internal AuditReason initialReason, currentReason;
            internal uint initialQuery, currentQuery;
            internal bool cold, everPolicy, everQuery, suppressed, removed, retired, member;
            internal double start, end, first = -1, last = -1, removal = -1;
            internal bool Changed => removed || retired || invalidations + parents + owners + geometry + reasons + driverChanges + queryChanges + hides + restores + boundaryChanges != 0;
        }
        private VisibilityEngine _engine;
        private readonly RuntimeMetrics _metrics;
        private readonly int _epoch;
        private readonly Dictionary<Entry, Subject> _lookup = new Dictionary<Entry, Subject>();
        private readonly List<Subject> _subjects = new List<Subject>();
        internal readonly double Started;
        internal double Ended, BaselineBoundaryMs, FinalBoundaryMs;
        internal double BoundaryMs => BaselineBoundaryMs + FinalBoundaryMs;
        internal string Error = "", Exit = "observing";
        private int _frame;
        private double _seconds;
        private bool _closed;
        internal AuditPopulationStudy(VisibilityEngine engine, RuntimeMetrics metrics, int epoch)
        {
            _engine = engine;
            _metrics = metrics;
            _epoch = epoch;
            Started = metrics.AuditSeconds;
            Batch();
        }
        internal string Status => Error.Length == 0 ? "complete" : "incomplete";
        internal void Failed(Exception ex)
        {
            if (Error.Length == 0)
                Error = ex.GetType().Name + ": " + ex.Message;
        }
        internal void Batch()
        {
            _frame = _metrics.CurrentFrame;
            _seconds = _metrics.AuditSeconds;
        }
        private static int Drivers(Entry e) => (e.body != null ? 1 : 0) | (e.animator != null ? 2 : 0) | (e.animation != null ? 4 : 0);
        private static bool Cold(Entry e) => !e.owned && !e.pending && !e.desired && !e.waiting;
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
        private void NativeBoundary(Subject s, Entry e, bool initial)
        {
            var r = e.renderer;
            s.currentActive = r == null ? -1 : (e.gameObject ?? r.gameObject).activeInHierarchy ? 1 : 0;
            s.currentEnabled = r == null ? -1 : r.enabled ? 1 : 0;
            s.currentForced = r == null ? -1 : r.forceRenderingOff ? 1 : 0;
            s.currentGroups = e.shadowGroups?.Count ?? 0;
            s.currentPath = Path(e.transform);
            s.currentScene = e.gameObject == null ? "destroyed/unavailable" : e.gameObject.scene.path + "|" + e.gameObject.scene.name;
            s.currentBody = Driver(e.body);
            s.currentAnimator = Driver(e.animator);
            s.currentAnimation = Driver(e.animation);
            s.currentQueryReason = s.currentQuery == 1 ? "valid" : e.retired ? "retired" : r == null ? "missing-renderer" :
                s.currentEnabled == 0 ? "native-disabled" : s.currentForced == 1 && !e.owned ? "forced-off" :
                e.filter == null || e.filter.sharedMesh == null ? "no-mesh" : "cached-invalid";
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
                s.boundaryChanges++;
        }
        private Subject Add(int index, bool baseline)
        {
            var e = _engine._entries[index];
            if (_lookup.TryGetValue(e, out var existing))
                return existing;
            var s = new Subject
            {
                index = index,
                incarnation = e.incarnation,
                rendererId = e.rendererId,
                id = _metrics.NextAuditSubject(),
                cohort = baseline ? "baseline" : "addition",
                cold = Cold(e),
                initialReason = _engine.EligibilityReason(e, false),
                initialFlags = Drivers(e),
                initialQuery = _engine._boxes[index].valid,
                start = _seconds,
                member = true
            };
            s.currentReason = s.initialReason;
            s.currentFlags = s.initialFlags;
            s.currentQuery = s.initialQuery;
            s.initialLane = s.currentLane = _engine.AuditLaneFor(index);
            NativeBoundary(s, e, true);
            s.path = s.currentPath;
            s.scene = s.currentScene;
            s.body = s.currentBody;
            s.animator = s.currentAnimator;
            s.animation = s.currentAnimation;
            _lookup.Add(e, s);
            _subjects.Add(s);
            return s;
        }
        internal void Boundary(bool baseline)
        {
            if (_closed)
                return;
            long start = Stopwatch.GetTimestamp();
            try
            {
                Batch();
                if (_engine._coverageAuditEntries != null)
                    foreach (int index in _engine._coverageAuditEntries)
                    {
                        var s = Add(index, baseline);
                        s.member = true;
                    }
                if (!baseline)
                    foreach (var pair in _lookup)
                    {
                        var e = pair.Key;
                        var s = pair.Value;
                        // Retired slots may already contain a replacement Entry: never read its box.
                        Observe(s, _engine.EligibilityReason(e, false), Drivers(e), e.retired ? s.currentQuery : _engine._boxes[s.index].valid, true);
                        s.member = e.auditIndex >= 0 && !e.retired;
                        s.retired |= e.retired;
                        NativeBoundary(s, e, false);
                        s.currentLane = s.member ? _engine.AuditLaneFor(s.index) : AuditLane.None;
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
        internal void Added(int index)
        {
            try
            {
                Add(index, false).member = true;
            }
            catch (Exception ex)
            {
                Failed(ex);
            }
        }
        internal void Removed(object entry)
        {
            var e = (Entry)entry;
            if (_lookup.TryGetValue(e, out var s))
            {
                s.removed = true;
                s.member = false;
                s.retired |= e.retired;
                if (s.removal < 0)
                    s.removal = _seconds;
            }
        }
        internal void Visit(object entry)
        {
            var e = (Entry)entry;
            if (!_lookup.TryGetValue(e, out var s))
                return;
            s.visits++;
            if (Cold(e))
                s.coldVisits++;
            if (s.firstFrame < 0)
            {
                s.firstFrame = _frame;
                s.first = _seconds;
            }
            s.lastFrame = _frame;
            s.last = _seconds;
        }
        internal void VisitLane(object entry, AuditLane lane)
        {
            if (!_lookup.TryGetValue((Entry)entry, out var s))
                return;
            if (lane == AuditLane.Fast)
                s.fastVisits++;
            else if (lane == AuditLane.ColdRecovery)
                s.coldRecoveryVisits++;
        }
        internal void Deferred(object entry)
        {
            if (_lookup.TryGetValue((Entry)entry, out var s))
                s.deferred++;
        }
        internal void Policy(object entry, AuditReason reason)
        {
            var e = (Entry)entry;
            if (!_lookup.TryGetValue(e, out var s))
                return;
            s.full++;
            Observe(s, reason, Drivers(e), s.currentQuery, false);
        }
        private void Observe(Subject s, AuditReason reason, int flags, uint query, bool boundary)
        {
            if (reason != s.currentReason)
            {
                s.reasons++;
                if (s.currentReason != AuditReason.Eligible && reason == AuditReason.Eligible)
                {
                    if (boundary)
                        s.boundaryPolicy++;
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
                    s.boundaryQuery++;
                else
                {
                    s.queryRecovery++;
                    if (s.cold && s.initialQuery != 1)
                        s.everQuery = true;
                }
            }
            s.currentQuery = query;
        }
        internal void Query(object entry, uint valid)
        {
            var e = (Entry)entry;
            if (_lookup.TryGetValue(e, out var s))
                Observe(s, s.currentReason, Drivers(e), valid, false);
        }
        internal void Change(object entry, int kind)
        {
            var e = (Entry)entry;
            if (!_lookup.TryGetValue(e, out var s))
                return;
            if (kind == 0)
                s.invalidations++;
            else if (kind == 1)
                s.parents++;
            else if (kind == 2)
                s.owners++;
            else if (kind == 3)
                s.geometry++;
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
                s.restores++;
        }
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
            _metrics.DetachAuditEngine(_engine);
            _engine = null;
        }
        private static string Csv(object value)
        {
            string text = value is bool ? ((bool)value ? "1" : "0") : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            return text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0 ? text : "\"" + text.Replace("\"", "\"\"") + "\"";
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
        internal void WritePopulation(TextWriter writer)
        {
            foreach (var s in _subjects)
                Row(writer, _epoch, s.index, s.incarnation, s.rendererId, s.id, s.cohort, s.path, s.scene, s.body, s.animator, s.animation,
                    s.initialReason, s.initialFlags, s.currentReason, s.currentFlags, s.cold, s.initialQuery, s.currentQuery, s.visits, s.coldVisits, s.deferred, s.full,
                    s.firstFrame, s.lastFrame, s.first, s.last, s.policyRecovery, s.queryRecovery, s.everPolicy, s.everQuery, s.suppressed, s.boundaryPolicy, s.boundaryQuery,
                    s.invalidations, s.parents, s.owners, s.geometry, s.reasons, s.removed, s.retired, s.member, s.exit, s.start, s.end, NeverObservedChange(s), -1, Status, Error,
                    s.initialQueryReason, s.currentQueryReason, s.initialActive, s.currentActive, s.initialEnabled, s.currentEnabled, s.initialForced, s.currentForced,
                    s.initialGroups, s.currentGroups, s.currentPath, s.currentScene, s.currentBody, s.currentAnimator, s.currentAnimation, s.driverChanges, s.queryChanges,
                    s.hides, s.restores, s.removal, s.boundaryChanges, s.initialLane, s.currentLane, s.fastVisits, s.coldRecoveryVisits);
        }
        internal void WriteSummary(TextWriter writer)
        {
            var groups = new SortedDictionary<string, List<Subject>>(StringComparer.Ordinal);
            foreach (var s in _subjects)
            {
                string key = s.initialReason + ":" + s.initialFlags;
                if (!groups.TryGetValue(key, out var list))
                    groups.Add(key, list = new List<Subject>());
                list.Add(s);
            }
            Summary(writer, "__capture__", 0, new List<Subject>());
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
    }
}
