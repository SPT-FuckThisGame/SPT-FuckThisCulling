using System;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The preserved-shadow sweep: keeps the engine's owned hides consistent with the preserved-shadow radius while the gameplay camera moves. An owned entry
/// whose nearest raw-bounds point comes within <c>PreservedShadowRadiusMetres</c> is counted inside by its shadow groups (proxies and PC shadow LODs keep
/// drawing) and, when its own original shadow mode casts, converts from a full hide to <c>ShadowsOnly</c>; one that drifts beyond the radius plus
/// <see cref="ShadowPolicy.HysteresisMetres"/> converts back. The decision is <see cref="ShadowProxyController.InRadius"/>, the conversion
/// <see cref="RendererSuppression.SetShadowKept"/>; this class only paces the walk.
/// </summary>
/// <remarks>
/// <para>
/// A sweep starts when the camera has moved more than <see cref="OriginMoveMetres"/> from the origin of the previous sweep, or when the radius setting changed
/// (a change restarts a running sweep). The camera is polled on a realtime timer (<see cref="CheckIntervalSeconds"/>), so a stationary player costs one float
/// compare per frame and nothing else. A sweep walks the ledger's owned set from the last position down to the first, at most
/// <see cref="MinVisitsPerFrame"/> entries (more for a large owned set, so it finishes within <see cref="FramesPerSweep"/> frames) and
/// <see cref="ConversionsPerFrame"/> kept-state changes per frame, and keeps its cursor across frames; the budget is per frame and never catches up after a
/// hitch. It allocates nothing and never scans the registry. Removal from the owned set swaps the last entry into the freed position, which is always an
/// already visited one when walking downwards, so no unvisited entry is ever moved behind the cursor and none is stranded; entries added during a sweep were
/// decided at hide time.
/// </para>
/// <para>
/// Lag: a hidden caster approaches inside the radius at most about <see cref="OriginMoveMetres"/> plus the distance travelled during the poll interval and
/// one sweep (roughly 5–10 m at sprint speed) before it is converted; leaving the radius is absorbed by the hysteresis. It runs from the end-of-pump
/// sequence before the hold-new-occlusion exit: converting an existing hide never needs new occlusion proof, and holding is exactly what a walking camera
/// produces.
/// </para>
/// </remarks>
internal sealed class PreservedShadowSweep
{
    #region Budgets

    /// <summary>The fewest owned entries one frame's step visits.</summary>
    internal const int MinVisitsPerFrame = 512;

    /// <summary>Frames a sweep over any number of owned entries aims to finish in; larger owned sets raise the per-frame visits above <see cref="MinVisitsPerFrame"/>.</summary>
    internal const int FramesPerSweep = 32;

    /// <summary>Kept-state changes (native conversions and proxy refreshes) one frame's step makes; the step stops at the next unvisited entry when it is reached.</summary>
    internal const int ConversionsPerFrame = 64;

    /// <summary>Metres the camera must move from the previous sweep's origin before another sweep starts. Below <see cref="ShadowPolicy.HysteresisMetres"/>.</summary>
    internal const float OriginMoveMetres = 4f;

    /// <summary>Realtime seconds between camera polls while no sweep runs. The next poll is due one interval after the last one ran, so a hitch costs one poll.</summary>
    internal const float CheckIntervalSeconds = .25f;

    #endregion

    #region State

    private readonly SuppressionLedger _ledger;
    private readonly ShadowProxyController _shadows;
    private readonly RendererSuppression _suppression;
    private bool _running;
    private int _cursor;
    private int _stepFrame = -1;
    private float _nextCheckAt;
    // Negative until the first step records the radius the hide-time decisions already used.
    private float _sweptRadius = -1f;
    private Vector3 _origin;

    /// <summary>Creates the sweep.</summary>
    /// <param name="ledger">The ledger whose owned set is walked (read only).</param>
    /// <param name="shadows">The shadow policy: the live radius, the kept state, the camera and the per-slot decision.</param>
    /// <param name="suppression">The only writer of renderer flags; performs each conversion.</param>
    internal PreservedShadowSweep(SuppressionLedger ledger, ShadowProxyController shadows, RendererSuppression suppression)
    {
        _ledger = ledger;
        _shadows = shadows;
        _suppression = suppression;
    }

    /// <summary>Whether a sweep is in progress.</summary>
    internal bool Running => _running;

    /// <summary>Sweeps started.</summary>
    internal int Sweeps { get; private set; }

    /// <summary>Hides converted between fully hidden and <c>ShadowsOnly</c> by sweeps.</summary>
    internal long Conversions { get; private set; }

    #endregion

    #region Step

    /// <summary>
    /// Runs one frame's step: starts a sweep when the camera moved or the radius changed, then walks the owned set within the budgets. At most one step per frame.
    /// The caller guards the engine states in which nothing may be written (debug visible, frozen, disposed, invalid).
    /// </summary>
    internal void Step()
    {
        int frame = Time.frameCount;
        if (_stepFrame == frame)
            return;
        _stepFrame = frame;
        // A changed radius restarts a running sweep: its cursor decided against the old value.
        if (_running && _shadows.Radius != _sweptRadius)
            _running = false;
        if (!_running && !TryStart())
            return;
        Walk();
    }

    private bool TryStart()
    {
        float radius = _shadows.Radius;
        if (_sweptRadius < 0f)
        {
            // First step: hides made so far already decided against this radius.
            if (!_shadows.TryCameraPosition(out _origin))
                return false;
            _sweptRadius = radius;
            _nextCheckAt = Time.realtimeSinceStartup + CheckIntervalSeconds;
            return false;
        }
        if (radius == _sweptRadius)
        {
            float now = Time.realtimeSinceStartup;
            if (now < _nextCheckAt)
                return false;
            _nextCheckAt = now + CheckIntervalSeconds;
            if (!_shadows.TryCameraPosition(out var position) || (position - _origin).sqrMagnitude <= OriginMoveMetres * OriginMoveMetres)
                return false;
        }
        else
        {
            _sweptRadius = radius;
        }
        // Radius off and nothing kept: every owned hide is already a full hide.
        if (!(radius > 0f) && _shadows.KeptCount == 0)
            return false;
        // An unknown camera still starts the sweep (the decision then keeps shadows, or drops them all when the radius is off); the origin is only a pacing reference.
        _shadows.TryCameraPosition(out _origin);
        _running = true;
        _cursor = _ledger.OwnedCount - 1;
        Sweeps++;
        return true;
    }

    private void Walk()
    {
        int owned = _ledger.OwnedCount;
        // Scale with the owned set so a sweep ends in about FramesPerSweep frames however many entries are hidden.
        int budget = Math.Max(MinVisitsPerFrame, (owned + FramesPerSweep - 1) / FramesPerSweep);
        int visits = 0, converted = 0;
        if (_cursor >= owned)
            _cursor = owned - 1;
        while (_cursor >= 0 && visits < budget && converted < ConversionsPerFrame)
        {
            int slot = _ledger.OwnedAt(_cursor--);
            visits++;
            bool kept = _shadows.IsKept(slot);
            bool want = _shadows.InRadius(slot, kept);
            if (want == kept || !_suppression.SetShadowKept(slot, want))
                continue;
            converted++;
            Conversions++;
        }
        if (_cursor < 0)
            _running = false;
    }

    #endregion
}
