using System;
using System.Collections.Generic;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// Readiness state of the startup-retained details of <see cref="PcRetainedDetails"/>: the permanent stop, the resumable suspension (readiness
/// fail-open) and its rearm once a completed matching desired decode is ready again. Owns the stop/suspend flags and the failure text; every
/// ledger and refresh effect goes through the owning <see cref="PcRetainedDetails"/>.
/// </summary>
internal sealed class RetainedReadiness
{
    private readonly PcRetainedDetails _owner;
    private readonly PcGeometryGate _gate;
    private readonly List<Renderer> _retainedRearmBuffer = [];
    // retainedStopped is permanent for this D boundary; retainedSuspended is a readiness fail-open that resumes.
    private bool _retainedStopped;
    private bool _retainedSuspended;
    private bool _retainedHasStartup;
    private long _retainedRearmGeneration = -1;
    private long _retainedResumptions;
    private double _retainedNotReadySince = double.NaN;
    private string _retainedFailure;

    /// <summary>Creates the readiness state of <paramref name="owner"/>.</summary>
    /// <param name="owner">The ledger whose startup retention this state governs.</param>
    /// <param name="gate">The gate that supplies decode readiness and logging.</param>
    internal RetainedReadiness(PcRetainedDetails owner, PcGeometryGate gate)
    {
        _owner = owner;
        _gate = gate;
    }

    /// <summary>True once retention stopped permanently for this D boundary.</summary>
    internal bool Stopped => _retainedStopped;

    /// <summary>True while startup retention is suspended by lost readiness and may resume.</summary>
    internal bool Suspended => _retainedSuspended;

    /// <summary>The last stop or suspension reason; null when retention is healthy.</summary>
    internal string Failure => _retainedFailure;

    /// <summary>How many suspensions have resumed this boundary.</summary>
    internal long Resumptions => _retainedResumptions;

    /// <summary>Records that a startup detail entered the ledger, so <see cref="AnyStartupActive"/> has something to look for.</summary>
    internal void NoteStartupRetained() => _retainedHasStartup = true;

    /// <summary>Marks retention permanently stopped.</summary>
    /// <param name="reason">The failure text kept for status and logs.</param>
    /// <returns>False when retention had already stopped, true when this call stopped it.</returns>
    internal bool Stop(string reason)
    {
        if (_retainedStopped)
            return false;
        _retainedStopped = true;
        _retainedFailure = reason;
        _retainedSuspended = false;
        return true;
    }

    /// <summary>A completed pass or readiness check proved the decode ready: the not-ready timer restarts.</summary>
    internal void ConfirmReady() => _retainedNotReadySince = double.NaN;

    /// <summary>True while any live ledger detail is a startup-retained one (not a follower).</summary>
    internal bool AnyStartupActive()
    {
        if (!_retainedHasStartup)
            return false;
        if (_owner.HasLiveStartupDetail())
            return true;
        _retainedHasStartup = false;
        return false;
    }

    /// <summary>Handles a not-ready decode for startup retention: failed readiness suspends at once, a timeout suspends after the grace period.</summary>
    /// <param name="now">Realtime seconds.</param>
    /// <param name="reason">The readiness observer's reason; null when none.</param>
    internal void RetainedReadinessLost(double now, string reason)
    {
        if (_retainedSuspended || !AnyStartupActive())
            return;
        if (double.IsNaN(_retainedNotReadySince))
            _retainedNotReadySince = now;
        if ((reason != null && reason.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0) || now - _retainedNotReadySince >= PcGeometryGate.ReadinessTimeout)
            SuspendRetained(reason ?? "desired decode readiness timed out");
    }

    // Readiness fail-open: release every startup retained hide (exact baselines stay in history) but remain
    // resumable. Camera loss, topology change and real refresh errors still stop retention (FailOpenRetained).
    private void SuspendRetained(string reason)
    {
        if (_retainedStopped || _retainedSuspended)
            return;
        _retainedSuspended = true;
        _retainedFailure = reason;
        _retainedRearmGeneration = -1;
        _retainedNotReadySince = double.NaN;
        _owner.StopStartupRefresh();
        _owner.ReleaseStartupRetained();
        _retainedHasStartup = false;
        _gate.SafeLog("PC retained details failed open: " + reason + "; all retained hides released, retention suspended until completed desired decode is ready again");
    }

    /// <summary>
    /// Re-derives the still-unclaimed bake-backed set once per completed decode: same eligibility as the original
    /// retention, minus Hi-Z claims, lifecycle releases and renderers another owner wrote while suspended.
    /// </summary>
    /// <param name="generation">The completed decode generation.</param>
    internal void TryRearmRetained(long generation)
    {
        if (generation == _retainedRearmGeneration)
            return;
        _retainedRearmGeneration = generation;
        var candidates = _retainedRearmBuffer;
        candidates.Clear();
        // Liveness memo of this synchronous sweep only.
        PerfectCullingCrossSceneGroup liveComponent = null;
        for (int i = 0, count = _owner.StartupOrderCount; i < count; i++)
        {
            var renderer = _owner.StartupOrderAt(i);
            if (renderer == null || !_owner.TryGetHistory(renderer, out var state) || state.Follower || state.Transferred || !state.OwnEnabled || !state.OwnForced ||
                state.Sources.Count == 0 || _owner.IsLive(renderer))
            {
                continue;
            }
            // A mismatch means the engine or another owner wrote the renderer after fail-open: not ours to re-hide.
            if (renderer.enabled != state.ExpectedEnabled || renderer.forceRenderingOff != state.ExpectedForced)
                continue;
            foreach (var source in state.Sources)
            {
                if (!PcGeometryGate.TryGroupVisible(source.Component, source.Group, source.SyncRoot, _owner.GroupCounter, "retained", ref liveComponent, out _))
                {
                    candidates.Clear();
                    return;
                }
            }

            candidates.Add(renderer);
        }
        // The whole membership read must belong to one completed decode.
        if (!PcDecodeObserver.DesiredReady(out long confirmed, out _, out _) || confirmed != generation)
        {
            candidates.Clear();
            _retainedRearmGeneration = -1;
            return;
        }
        int rearmed = candidates.Count;
        foreach (var renderer in candidates)
        {
            _owner.AddLiveFromHistory(renderer);
            _gate.RecordHandoffOutcome(renderer, "retained");
            _owner.NotifyDetailHidden(renderer);
        }
        candidates.Clear();
        _retainedSuspended = false;
        _retainedNotReadySince = double.NaN;
        if (rearmed == 0)
            return;
        string previous = _retainedFailure;
        _retainedHasStartup = true;
        _retainedFailure = null;
        _retainedResumptions++;
        // Paced live bake-group refresh re-hides at the normal 64-step frame budget; nothing is hidden here.
        _owner.RequestStartupRepass();
        _gate.SafeLog("PC retained details resumed: " + rearmed + " unclaimed bake-backed details re-armed at decode generation " + generation +
            " after readiness loss (" + previous + ")");
    }

    /// <summary>Resets the per-boundary flags and timers (the ledger clear); counters and the failure text survive until <see cref="ResetBoundary"/>.</summary>
    internal void ClearBoundary()
    {
        _retainedRearmBuffer.Clear();
        _retainedStopped = false;
        _retainedSuspended = false;
        _retainedHasStartup = false;
        _retainedRearmGeneration = -1;
        _retainedNotReadySince = double.NaN;
    }

    /// <summary>Resets the resume counter and the failure text for a new boundary.</summary>
    internal void ResetBoundary()
    {
        _retainedResumptions = 0;
        _retainedFailure = null;
    }
}
