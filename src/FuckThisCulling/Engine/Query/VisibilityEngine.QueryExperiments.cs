using UnityEngine;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private int _compactWords;
    private int _dirtyMaskWords;
    private int _changeKernel;
    private UnityEngine.ComputeBuffer _previousVisibility;
    private int _lastSubmissionFrame = -1;
    private bool _decalPolicyObserved;
    private float _decalVisibleSharePercent;
    private float _decalMinimumDistanceMetres;
    private static readonly int DecalVisibleSharePercentId = Shader.PropertyToID("DecalVisibleSharePercent");
    private static readonly int DecalMinimumDistanceMetresId = Shader.PropertyToID("DecalMinimumDistanceMetres");
    private static readonly int NearZoneDistanceId = Shader.PropertyToID("NearZoneDistance");
    private static readonly int NearZoneVPId = Shader.PropertyToID("NearZoneVP");
    private static readonly int NearZoneBandId = Shader.PropertyToID("NearZoneBand");
    internal bool SubmittedThisFrame => _lastSubmissionFrame == Time.frameCount;
    private void SyncDecalPolicy()
    {
        float percent = _settings.DecalVisibleSharePercent.Value;
        float distance = _settings.DecalMinimumDistanceMetres.Value;
        if (_decalPolicyObserved && percent.Equals(_decalVisibleSharePercent) && distance.Equals(_decalMinimumDistanceMetres))
            return;
        bool changed = _decalPolicyObserved;
        _decalPolicyObserved = true;
        _decalVisibleSharePercent = percent;
        _decalMinimumDistanceMetres = distance;
        if (!changed)
            return;
        // Keep actual ownership until a fresh classification reveals it. Retire old
        // packets/proof once, rather than restoring geometry or rebuilding preparation.
        DiscardPacketGeneration(true);
        Scheduler.ClearPending();
        _deltaCache?.ResetTinyHoleHistory(false);
        TinyHoleStability.InvalidateView();
        Consumer.HoldUntilFreshResult();
        Rejection = "decal visible-share policy changed; awaiting fresh result";
    }
    private void BindDecalPolicy(UnityEngine.Rendering.CommandBuffer cb, bool optic)
    {
        cb.SetComputeFloatParam(_shader, DecalVisibleSharePercentId, !optic && _host.Mode == TestMode.D ? _settings.DecalVisibleSharePercent.Value : 0f);
        cb.SetComputeFloatParam(_shader, DecalMinimumDistanceMetresId, _settings.DecalMinimumDistanceMetres.Value);
    }
    private static float ClampSetting(float value, float min, float max, float fallback) => float.IsNaN(value) ? fallback : Mathf.Clamp(value, min, max);
    // Zone is bound disabled (distance 0, identity matrix) for optic evaluation, outside mode D, or with a non-finite/degenerate matrix.
    private void BindNearZone(UnityEngine.Rendering.CommandBuffer cb, Slot slot, bool optic)
    {
        float distance = 0;
        float below = 0;
        float above = 0;
        var vp = Matrix4x4.identity;
        if (!optic && _host.Mode == TestMode.D)
        {
            distance = ClampSetting(_settings.NearZoneDistance.Value, 0f, 15f, 0f);
            if (distance > 0)
            {
                var p = slot.queryProjection;
                float focal = Mathf.Abs(p.m00);
                if (!(focal > 1e-6f) || float.IsInfinity(focal))
                    distance = 0;
                else
                {
                    float pad = ClampSetting(_settings.NearZoneSidePadding.Value, 5f, 25f, 15f) * Mathf.Deg2Rad;
                    float width = Mathf.Min(Mathf.Atan(1f / focal) + pad, 89f * Mathf.Deg2Rad);
                    float scale = 1f / Mathf.Tan(width) / focal;
                    p.m00 *= scale;
                    p.m02 *= scale;
                    vp = p * slot.sourceView;
                }
                for (int i = 0; i < 16; i++)
                    if (float.IsNaN(vp[i]) || float.IsInfinity(vp[i]))
                    {
                        distance = 0;
                        break;
                    }
                if (distance > 0)
                {
                    below = ClampSetting(_settings.NearZoneBandBelow.Value, 0f, 5f, 2f);
                    above = ClampSetting(_settings.NearZoneBandAbove.Value, 0f, 5f, 1f);
                }
                else
                    vp = Matrix4x4.identity;
            }
        }
        cb.SetComputeFloatParam(_shader, NearZoneDistanceId, distance);
        cb.SetComputeMatrixParam(_shader, NearZoneVPId, vp);
        cb.SetComputeVectorParam(_shader, NearZoneBandId, new Vector4(below, above, 0, 0));
    }
}
