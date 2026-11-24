using System.Collections;
using System.Collections.Generic;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;
using RetainedDetail = FuckThisCulling.PerfectCulling.PcRetainedDetails.RetainedDetail;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// Paced live bake-group refresh over one order list of <see cref="PcRetainedDetails"/>: the startup-retained cursor (no followers) and the
/// uncertain-follower cursor (bound to <see cref="UncertainFollowers"/>). One reusable instance per order list; its pass generation, partial AND
/// accumulator and read position are private, and callers drive it only through <see cref="Reset"/>, <see cref="BeginPass"/>, <see cref="MoveNext"/>,
/// <see cref="Abort"/>, <see cref="Stop"/> and <see cref="Invalidate"/>.
/// </summary>
/// <remarks>
/// One reusable cursor per order list (startup-retained, uncertain-followed); claims remove dictionary entries without invalidating this stable list.
/// Each step reads one source (or retires one empty/dead detail). The last AND source applies its decision in the SAME step, never through a budgeted
/// reveal queue. Main thread only, like the ledger it walks.
/// </remarks>
internal sealed class RetainedRefreshCursor : IEnumerator
{
    private readonly PcRetainedDetails _owner;
    private readonly PcGeometryGate _gate;
    private readonly UncertainFollowers _followers;
    private readonly List<Renderer> _order;
    private int _index;
    private int _sourceIndex;
    private long _readGeneration = -1;
    private long _passGeneration = -1;
    private bool _visible = true;
    // Last component proven live in the current paced slice; reset by BeginSlice, never carried across frames.
    private PerfectCullingCrossSceneGroup _liveComponent;

    /// <summary>True while a pass is in progress.</summary>
    internal bool Running { get; private set; }

    /// <summary>True when the last pass ended through <see cref="Abort"/> (readiness lost or a decode generation changed mid-pass).</summary>
    internal bool Interrupted { get; private set; }

    /// <summary>The decode generation of the last started pass; -1 after <see cref="Abort"/> or <see cref="Invalidate"/>, which permits a same-generation retry.</summary>
    internal long PassGeneration => _passGeneration;

    /// <summary>Creates a cursor over <paramref name="order"/>.</summary>
    /// <param name="owner">The ledger whose live details the cursor walks.</param>
    /// <param name="gate">The gate whose decode camera guards every completed decision.</param>
    /// <param name="followers">The follower owner for the follower cursor; null for the startup-retained cursor.</param>
    /// <param name="order">The stable order list the cursor walks; owned by the caller.</param>
    internal RetainedRefreshCursor(PcRetainedDetails owner, PcGeometryGate gate, UncertainFollowers followers, List<Renderer> order)
    {
        _owner = owner;
        _gate = gate;
        _followers = followers;
        _order = order;
    }

    /// <summary>Always null: the cursor is driven only through <see cref="MoveNext"/>.</summary>
    public object Current => null;

    /// <summary>Rewinds to the first renderer, clears the partial AND accumulator and marks the pass running.</summary>
    public void Reset()
    {
        _index = _sourceIndex = 0;
        _visible = true;
        Running = true;
        Interrupted = false;
        _readGeneration = -1;
    }

    /// <summary>Starts a new pass for <paramref name="generation"/>.</summary>
    /// <param name="generation">The completed decode generation the pass belongs to.</param>
    internal void BeginPass(long generation)
    {
        _passGeneration = generation;
        Reset();
    }

    /// <summary>Starts one synchronous run of <see cref="MoveNext"/> steps (one frame's budget): the liveness memo is dropped so every frame re-proves its components.</summary>
    internal void BeginSlice() => _liveComponent = null;

    /// <summary>Ends the pass without touching its position or generation (suspension, fail-open, follower clearing).</summary>
    internal void Stop() => Running = false;

    /// <summary>Forgets the pass generation so the next paced step restarts even for the same decode generation.</summary>
    internal void Invalidate() => _passGeneration = -1;

    /// <summary>Ends the pass as interrupted (readiness lost or a decode generation changed mid-pass) and forgets the pass generation, so a same-generation retry is allowed.</summary>
    internal void Abort()
    {
        _index = _sourceIndex = 0;
        _visible = true;
        _readGeneration = -1;
        Running = false;
        Interrupted = true;
        _passGeneration = -1;
    }

    /// <summary>Restarts the read from the first renderer when a different completed decode generation is observed, so one AND never mixes generations.</summary>
    /// <param name="generation">The completed decode generation currently observed.</param>
    internal void ObserveGeneration(long generation)
    {
        if (generation == _readGeneration)
            return;
        _readGeneration = generation;
        _index = _sourceIndex = 0;
        _visible = true;
    }

    /// <summary>
    /// Performs one paced step: retires a dead or missing live record, skips the other kind, or reads one bake-group source. The last source applies its
    /// decision to the renderer in the same step after confirming the decode generation did not change.
    /// </summary>
    /// <returns>True while the pass continues; false when it finished or was interrupted (see <see cref="Interrupted"/>).</returns>
    public bool MoveNext()
    {
        if (_index >= _order.Count)
        {
            Running = false;
            return false;
        }
        var renderer = _order[_index];
        if (renderer == null || !_owner.TryGetLive(renderer, out RetainedDetail state))
        {
            _owner.RemoveLive(renderer);
            _index++;
            _sourceIndex = 0;
            _visible = true;
            return true;
        }
        // The other cursor owns the other kind; one renderer can sit in both orders over time.
        if (state.Follower != (_followers != null))
        {
            _index++;
            _sourceIndex = 0;
            _visible = true;
            return true;
        }
        if (_sourceIndex < state.Sources.Count)
        {
            var source = state.Sources[_sourceIndex];
            if (!PcGeometryGate.TryGroupVisible(source.Component, source.Group, source.SyncRoot, _owner.GroupCounter, "retained", ref _liveComponent, out bool sourceVisible))
            {
                // An undecoded group leaves one followed detail undecidable: fail it open, keep the pass going.
                if (_followers != null)
                {
                    _followers.RevealUnresolvedFollower(renderer, state);
                    _index++;
                    _sourceIndex = 0;
                    _visible = true;
                    return true;
                }
                Abort();
                return false;
            }
            _visible &= sourceVisible;
            _sourceIndex++;
        }
        if (_sourceIndex == state.Sources.Count)
        {
            // A decoder can finish between source reads (including on a worker).
            // Never combine different generations into a supposedly visible AND.
            if (_gate.DecodeCamera != null)
            {
                bool ready = PcDecodeObserver.DesiredReady(out long current, out _, out _);
                if (!ready || current != _readGeneration)
                {
                    Abort();
                    return false;
                }
            }
            _owner.ApplyDecision(renderer, state, _visible);
            _index++;
            _sourceIndex = 0;
            _visible = true;
        }
        return true;
    }
}
