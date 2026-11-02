using System;
using FuckThisCulling.Diagnostics;
using UnityEngine;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private sealed partial class Entry
    {
        internal int confirmationPrevious = -1, confirmationNext = -1;
        internal long confirmationDeadline;
        internal int censusProofStartFrame = -1;
    }
    private int _confirmationHead = -1, _confirmationTail = -1, _confirmationAdmissions;
    private long _confirmationClock;
    private bool _validConfirmationSample;
    internal int ConfirmationVisits;

    private void AddWaiting(int index)
    {
        var e = _entries[index];
        if (e.waiting || e.admitted)
            return;
        if (_waiting.Count == 0)
            _confirmationHead = _confirmationTail = -1;
        e.waiting = true;
        e.waitingIndex = _waiting.Count;
        _waiting.Add(index);
        e.censusProofStartFrame = Time.frameCount;
        var metrics = Metrics;
        if (metrics != null)
        {
            e.metricProofSession = metrics.Id;
            e.metricProofFrame = metrics.CurrentFrame;
        }
        int required = Math.Max(1, EffectiveConfirmationQueries);
        e.confirmationDeadline = _confirmationClock + required;
        e.occludedSamples = _validConfirmationSample ? 1 : 0;
        e.confirmationPrevious = _confirmationTail;
        e.confirmationNext = -1;
        if (_confirmationTail >= 0)
            _entries[_confirmationTail].confirmationNext = index;
        else
            _confirmationHead = index;
        _confirmationTail = index;
        SyncAuditLane(index);
    }
    private void RemoveWaiting(int index)
    {
        var e = _entries[index];
        if (!e.waiting)
            return;
        if (e.confirmationPrevious >= 0)
            _entries[e.confirmationPrevious].confirmationNext = e.confirmationNext;
        else
            _confirmationHead = e.confirmationNext;
        if (e.confirmationNext >= 0)
            _entries[e.confirmationNext].confirmationPrevious = e.confirmationPrevious;
        else
            _confirmationTail = e.confirmationPrevious;
        e.confirmationPrevious = e.confirmationNext = -1;
        int tail = _waiting[_waiting.Count - 1];
        _waiting[e.waitingIndex] = tail;
        _entries[tail].waitingIndex = e.waitingIndex;
        _waiting.RemoveAt(_waiting.Count - 1);
        e.waiting = false;
        SyncAuditLane(index);
    }
    private void BeginSuppressionBudget()
    {
        if (_budgetFrame == Time.frameCount)
            return;
        _budgetFrame = Time.frameCount;
        _hideAttempts = _queueVisits = _statusChecks = _confirmationAdmissions = 0;
        _behindFrameApplied = _behindFrameVisits = 0;
    }
    private void DrainConfirmations()
    {
        if (_holdNewOcclusion)
            return;
        BeginSuppressionBudget();
        int budget = EffectiveHideBudget;
        // Deadlines are FIFO: each accepted sample shares one clock and
        // the confirmation policy is fixed within a proof generation.
        // Only mature candidates are visited; admission shares the hide
        // budget instead of walking every waiting renderer every query.
        while (_waiting.Count > 0 && _confirmationAdmissions < budget)
        {
            int index = _confirmationHead;
            var e = _entries[index];
            if (e.confirmationDeadline > _confirmationClock)
                break;
            _confirmationAdmissions++;
            ConfirmationVisits++;
            Metrics?.Add(RuntimeMetrics.Counter.ConfirmationAdmissions);
            var metrics = Metrics;
            if (metrics != null)
            {
                if (e.metricProofSession == metrics.Id)
                {
                    metrics.Add(RuntimeMetrics.Counter.ProofAdmissionAgeFrames, metrics.CurrentFrame - e.metricProofFrame);
                    metrics.Add(RuntimeMetrics.Counter.ProofAdmissionAgeSamples);
                }
                else
                    metrics.Add(RuntimeMetrics.Counter.ProofAdmissionAgeUnknown);
            }
            e.occludedSamples = Math.Max(1, EffectiveConfirmationQueries);
            e.admitted = true;
            RemoveWaiting(index);
            QueueHide(index);
        }
    }
    private void ResetConfirmationQueue()
    {
        _confirmationHead = _confirmationTail = -1;
        _confirmationClock = 0;
        _confirmationAdmissions = 0;
        _validConfirmationSample = false;
    }
}
