using FuckThisCulling.Diagnostics;
using UnityEngine;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private int _compactWords;
    private int _dirtyMaskWords;
    private int _changeKernel;
    private int _lastDecodedToken = -1;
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
    internal long GpuMaskQueries;
    internal bool SubmittedThisFrame => _lastSubmissionFrame == Time.frameCount;
    internal int ScanPath;
    internal int ScanForcedWords;
    internal int ScanRepairWords;
    private void SyncDecalPolicy()
    {
        float percent = _host.DecalVisibleSharePercent?.Value ?? 0f;
        float distance = _host.DecalMinimumDistanceMetres?.Value ?? SettingDefaults.DecalMinimumDistanceMetres;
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
        ClearPendingHides();
        _deltaCache?.ResetTinyHoleHistory(false);
        _tinyViewValid = false;
        _holdNewOcclusion = true;
        Rejection = "decal visible-share policy changed; awaiting fresh result";
    }
    private void BindDecalPolicy(UnityEngine.Rendering.CommandBuffer cb, bool optic)
    {
        cb.SetComputeFloatParam(_shader, DecalVisibleSharePercentId, !optic && _host.Mode == TestMode.D ? _host.DecalVisibleSharePercent?.Value ?? 0f : 0f);
        cb.SetComputeFloatParam(_shader, DecalMinimumDistanceMetresId, _host.DecalMinimumDistanceMetres?.Value ?? SettingDefaults.DecalMinimumDistanceMetres);
    }
    private static float ClampSetting(float value, float min, float max, float fallback) => float.IsNaN(value) ? fallback : Mathf.Clamp(value, min, max);
    // Zone is bound disabled (distance 0, identity matrix) for optic evaluation, outside mode D, without settings or with a non-finite/degenerate matrix.
    private void BindNearZone(UnityEngine.Rendering.CommandBuffer cb, Slot slot, bool optic)
    {
        float distance = 0;
        float below = 0;
        float above = 0;
        var vp = Matrix4x4.identity;
        if (!optic && _host.Mode == TestMode.D && _host.NearZoneDistance != null)
        {
            distance = ClampSetting(_host.NearZoneDistance.Value, 0f, 15f, 0f);
            if (distance > 0)
            {
                var p = slot.queryProjection;
                float focal = Mathf.Abs(p.m00);
                if (!(focal > 1e-6f) || float.IsInfinity(focal))
                    distance = 0;
                else
                {
                    float pad = ClampSetting(_host.NearZoneSidePadding?.Value ?? 15f, 5f, 25f, 15f) * Mathf.Deg2Rad;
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
                    below = ClampSetting(_host.NearZoneBandBelow?.Value ?? 2f, 0f, 5f, 2f);
                    above = ClampSetting(_host.NearZoneBandAbove?.Value ?? 1f, 0f, 5f, 1f);
                }
                else
                    vp = Matrix4x4.identity;
            }
        }
        cb.SetComputeFloatParam(_shader, NearZoneDistanceId, distance);
        cb.SetComputeMatrixParam(_shader, NearZoneVPId, vp);
        cb.SetComputeVectorParam(_shader, NearZoneBandId, new Vector4(below, above, 0, 0));
    }
    // The GPU word mask is the only change detection. Update(data) is its internal resync step, taken for the first packet, a token gap
    // (the mask was built against a packet the CPU never consumed) and a dense mask (UpdateGpuMask falls back itself).
    private void UpdateVisibilityCache(uint[] data)
    {
        if (_retained != null)
            foreach (int index in _retained.invalidatedEntries)
                _deltaCache.MarkGpuRepair(index);
        // A packet that does not carry this engine's mask layout (Read validates the length) is scanned in full.
        bool chain = _retained != null && _lastDecodedToken >= 0 && data.Length == _words && data[_compactWords] == (uint)_lastDecodedToken;
        bool used = false;
        if (chain)
            used = _deltaCache.UpdateGpuMask(data, _compactWords + 1);
        else
            _deltaCache.Update(data);
        if (used)
            GpuMaskQueries++;
        var metrics = Metrics;
        if (metrics != null && _retained != null && _lastDecodedToken >= 0 && _retained.token - _lastDecodedToken > 1)
        {
            metrics.Add(RuntimeMetrics.Counter.DecoderTokenGapEvents);
            metrics.Add(RuntimeMetrics.Counter.DecoderSkippedTokens, _retained.token - _lastDecodedToken - 1);
        }
        if (metrics != null)
            metrics.Add(!chain
                ? (_lastDecodedToken < 0 ? RuntimeMetrics.Counter.ScanInitialFallback : RuntimeMetrics.Counter.ScanTokenGapFallback)
                : used ? RuntimeMetrics.Counter.ScanGpuSparse
                : _deltaCache.LastScanMode == 3 ? RuntimeMetrics.Counter.ScanDenseFallback
                : RuntimeMetrics.Counter.ScanInitialFallback);
        ScanPath = _deltaCache.LastScanMode;
        ScanForcedWords = _deltaCache.LastForcedWords;
        ScanRepairWords = _deltaCache.LastRepairWords;
        _deltaCache.AdvanceGpuRepairs();
        if (_retained != null)
            _lastDecodedToken = _retained.token;
    }
    private bool ObserveFullQueryConsume(bool valid)
    {
        Metrics?.Add(RuntimeMetrics.Counter.FullQueryConsumes);
        return valid;
    }
}
