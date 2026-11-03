using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// View-change detector that drives the delta cache's tiny-hole filtering. It enables the filter, and discards the cache's contradicted-claim history
/// whenever the retained query view moves, rotates, changes projection or becomes non-finite.
/// </summary>
/// <remarks>
/// Owns only the last accepted view and the reset counter. It holds no per-slot state and never references the engine; the delta cache is created by the
/// staged allocation after this component exists, so it is passed to each call instead of being stored.
/// </remarks>
internal sealed class TinyHoleStability
{
    private const float PositionSqrTolerance = .000025f;
    private const float RotationDegreesTolerance = .03f;
    private const float ProjectionTolerance = 1e-5f;

    private readonly QueryBoxes _boxes;
    private readonly PluginSettings _settings;
    private bool _viewValid;
    private Vector3 _position;
    private Quaternion _rotation;
    private Matrix4x4 _projection;

    #region Construction

    /// <summary>Creates the detector.</summary>
    /// <param name="boxes">The query boxes whose captured coverage supplies <c>DetailMode</c>.</param>
    /// <param name="settings">The plugin settings; <c>StabilizeTinyHoles</c> is read live on every call.</param>
    internal TinyHoleStability(QueryBoxes boxes, PluginSettings settings)
    {
        _boxes = boxes;
        _settings = settings;
    }

    #endregion

    #region State

    /// <summary>The number of times a changed view discarded a previously valid view's tiny-hole history.</summary>
    internal long ViewResets { get; private set; }

    /// <summary>Forgets the last accepted view, so the next valid view counts as a change without incrementing <see cref="ViewResets"/>.</summary>
    internal void InvalidateView() => _viewValid = false;

    #endregion

    #region Per-frame preparation

    /// <summary>
    /// Updates tiny-hole filtering for a frame that has no retained view: filtering is switched on or off, and the last view is forgotten.
    /// </summary>
    /// <param name="cache">The engine's delta cache.</param>
    /// <param name="mode">The host's current test mode; filtering only runs in <see cref="TestMode.D"/>.</param>
    /// <param name="visibleDebug">Whether the visible-debug overlay forces every renderer visible, which disables filtering.</param>
    internal void Prepare(VisibilityDeltaCache cache, TestMode mode, bool visibleDebug)
    {
        cache.SetTinyHoleFiltering(Enabled(mode, visibleDebug));
        _viewValid = false;
    }

    /// <summary>
    /// Updates tiny-hole filtering for a frame whose newest retained result was rendered from the given view, and resets the cache's history when that
    /// view differs from the last accepted one.
    /// </summary>
    /// <param name="cache">The engine's delta cache.</param>
    /// <param name="mode">The host's current test mode; filtering only runs in <see cref="TestMode.D"/>.</param>
    /// <param name="visibleDebug">Whether the visible-debug overlay forces every renderer visible, which disables filtering.</param>
    /// <param name="position">The retained result's camera position.</param>
    /// <param name="rotation">The retained result's camera rotation.</param>
    /// <param name="queryProjection">The retained result's query projection matrix.</param>
    internal void Prepare(VisibilityDeltaCache cache, TestMode mode, bool visibleDebug, Vector3 position, Quaternion rotation, in Matrix4x4 queryProjection)
    {
        bool enabled = Enabled(mode, visibleDebug);
        cache.SetTinyHoleFiltering(enabled);
        if (!enabled)
        {
            _viewValid = false;
            return;
        }
        bool valid = true;
        for (int i = 0; i < 16; i++)
            valid &= Finite(queryProjection[i]);
        valid &= Finite(position.x) && Finite(position.y) && Finite(position.z)
            && Finite(rotation.x) && Finite(rotation.y) && Finite(rotation.z) && Finite(rotation.w);
        if (!valid)
        {
            cache.ResetTinyHoleHistory();
            _viewValid = false;
            return;
        }
        bool changed = !_viewValid || (position - _position).sqrMagnitude > PositionSqrTolerance || Quaternion.Angle(rotation, _rotation) > RotationDegreesTolerance;
        if (!changed)
        {
            for (int i = 0; i < 16; i++)
            {
                if (System.Math.Abs(queryProjection[i] - _projection[i]) > ProjectionTolerance)
                {
                    changed = true;
                    break;
                }
            }
        }

        if (changed)
        {
            cache.ResetTinyHoleHistory();
            if (_viewValid)
                ViewResets++;
            _viewValid = true;
            _position = position;
            _rotation = rotation;
            _projection = queryProjection;
        }
    }

    #endregion

    private bool Enabled(TestMode mode, bool visibleDebug) =>
        mode == TestMode.D && _boxes.Coverage.DetailMode >= 2 && !visibleDebug && _settings.StabilizeTinyHoles.Value;

    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
