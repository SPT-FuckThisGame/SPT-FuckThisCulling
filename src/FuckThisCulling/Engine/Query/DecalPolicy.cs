using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

/// <summary>
/// The decal visible-share policy: observes the two decal settings once per frame and binds them to every dispatch set.
/// A change retires old packets and proof exactly once through the supplied invalidation; actual renderer ownership is untouched.
/// </summary>
internal sealed class DecalPolicy
{
    private readonly PluginSettings _settings;
    private readonly IEngineHost _host;
    private readonly Action _invalidate;
    private bool _decalPolicyObserved;
    private float _decalVisibleSharePercent;
    private float _decalMinimumDistanceMetres;

    /// <summary>Creates the policy over the live settings.</summary>
    /// <param name="settings">Source of the decal settings.</param>
    /// <param name="host">Supplies the A/D mode.</param>
    /// <param name="invalidate">Retires packets, proof and pending work after an observed change (the root's invalidation); called after the new values are stored.</param>
    internal DecalPolicy(PluginSettings settings, IEngineHost host, Action invalidate)
    {
        _settings = settings;
        _host = host;
        _invalidate = invalidate;
    }

    #region Observation

    /// <summary>Stores the current settings; from the second distinct observation on, runs the invalidation once per change.</summary>
    internal void SyncDecalPolicy()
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
        _invalidate();
    }

    #endregion

    #region Binding

    /// <summary>Binds the decal scalars for one dispatch set; the share is 0 for optic evaluation and outside mode D.</summary>
    internal void BindDecalPolicy(CommandBuffer cb, ComputeShader shader, bool optic)
    {
        cb.SetComputeFloatParam(shader, ShaderIds.DecalVisibleSharePercentId, !optic && _host.Mode == TestMode.D ? _settings.DecalVisibleSharePercent.Value : 0f);
        cb.SetComputeFloatParam(shader, ShaderIds.DecalMinimumDistanceMetresId, _settings.DecalMinimumDistanceMetres.Value);
    }

    /// <summary>Clamps a setting to a range; NaN yields the fallback. Shared by the near-zone and near-ignore bindings.</summary>
    internal static float ClampSetting(float value, float min, float max, float fallback) => float.IsNaN(value) ? fallback : Mathf.Clamp(value, min, max);

    #endregion
}
