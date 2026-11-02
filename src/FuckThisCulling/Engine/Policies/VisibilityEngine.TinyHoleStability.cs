using UnityEngine;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private bool _tinyViewValid;
    private Vector3 _tinyPosition;
    private Quaternion _tinyRotation;
    private Matrix4x4 _tinyProjection;
    internal long TinyHoleViewResets;
    internal int TinyHoleHeldVisible => _deltaCache?.tinyHeld ?? 0;
    private void PrepareTinyHoleStability(bool visibleDebug)
    {
        bool enabled = _host.Mode == TestMode.D && _detailMode >= 2 && !visibleDebug && (_host.StabilizeTinyHoles?.Value ?? true);
        _deltaCache.SetTinyHoleFiltering(enabled);
        if (!enabled || _retained == null)
        {
            _tinyViewValid = false;
            return;
        }
        bool valid = true;
        for (int i = 0; i < 16; i++)
            valid &= Finite(_retained.queryProjection[i]);
        valid &= Finite(_retained.position.x) && Finite(_retained.position.y) && Finite(_retained.position.z)
            && Finite(_retained.rotation.x) && Finite(_retained.rotation.y) && Finite(_retained.rotation.z) && Finite(_retained.rotation.w);
        if (!valid)
        {
            _deltaCache.ResetTinyHoleHistory();
            _tinyViewValid = false;
            return;
        }
        bool changed = !_tinyViewValid || (_retained.position - _tinyPosition).sqrMagnitude > .000025f || Quaternion.Angle(_retained.rotation, _tinyRotation) > .03f;
        if (!changed)
            for (int i = 0; i < 16; i++)
                if (System.Math.Abs(_retained.queryProjection[i] - _tinyProjection[i]) > 1e-5f)
                {
                    changed = true;
                    break;
                }
        if (changed)
        {
            _deltaCache.ResetTinyHoleHistory();
            if (_tinyViewValid)
                TinyHoleViewResets++;
            _tinyViewValid = true;
            _tinyPosition = _retained.position;
            _tinyRotation = _retained.rotation;
            _tinyProjection = _retained.queryProjection;
        }
    }
}
