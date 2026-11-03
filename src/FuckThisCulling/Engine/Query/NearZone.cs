using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

/// <summary>The near-zone binding: a view-projection volume in front of the camera with a metric depth band, read by the query kernel.</summary>
internal sealed class NearZone
{
    private readonly PluginSettings _settings;
    private readonly IEngineHost _host;

    /// <summary>Creates the binding over the live settings.</summary>
    /// <param name="settings">Source of the near-zone settings.</param>
    /// <param name="host">Supplies the A/D mode.</param>
    internal NearZone(PluginSettings settings, IEngineHost host)
    {
        _settings = settings;
        _host = host;
    }

    /// <summary>
    /// Binds the zone distance, view-projection and band for one dispatch set, always (disabled values when the zone is off). The zone is bound disabled
    /// (distance 0, identity matrix) for optic evaluation, outside mode D, or with a non-finite/degenerate matrix.
    /// </summary>
    /// <param name="cb">Command buffer being recorded.</param>
    /// <param name="shader">The Hi-Z compute shader.</param>
    /// <param name="slot">The slot whose source projection and view define the zone; unread when <paramref name="optic"/>.</param>
    /// <param name="optic">True for the optic evaluation, which never uses the zone.</param>
    internal void BindNearZone(CommandBuffer cb, ComputeShader shader, QuerySlot slot, bool optic)
    {
        float distance = 0;
        float below = 0;
        float above = 0;
        var vp = Matrix4x4.identity;
        if (!optic && _host.Mode == TestMode.D)
        {
            distance = DecalPolicy.ClampSetting(_settings.NearZoneDistance.Value, 0f, 15f, 0f);
            if (distance > 0)
            {
                var p = slot.queryProjection;
                float focal = Mathf.Abs(p.m00);
                if (!(focal > 1e-6f) || float.IsInfinity(focal))
                {
                    distance = 0;
                }
                else
                {
                    float pad = DecalPolicy.ClampSetting(_settings.NearZoneSidePadding.Value, 5f, 25f, 15f) * Mathf.Deg2Rad;
                    float width = Mathf.Min(Mathf.Atan(1f / focal) + pad, 89f * Mathf.Deg2Rad);
                    float scale = 1f / Mathf.Tan(width) / focal;
                    p.m00 *= scale;
                    p.m02 *= scale;
                    vp = p * slot.sourceView;
                }
                for (int i = 0; i < 16; i++)
                {
                    if (float.IsNaN(vp[i]) || float.IsInfinity(vp[i]))
                    {
                        distance = 0;
                        break;
                    }
                }

                if (distance > 0)
                {
                    below = DecalPolicy.ClampSetting(_settings.NearZoneBandBelow.Value, 0f, 5f, 2f);
                    above = DecalPolicy.ClampSetting(_settings.NearZoneBandAbove.Value, 0f, 5f, 1f);
                }
                else
                {
                    vp = Matrix4x4.identity;
                }
            }
        }
        cb.SetComputeFloatParam(shader, ShaderIds.NearZoneDistanceId, distance);
        cb.SetComputeMatrixParam(shader, ShaderIds.NearZoneVPId, vp);
        cb.SetComputeVectorParam(shader, ShaderIds.NearZoneBandId, new Vector4(below, above, 0, 0));
    }
}
