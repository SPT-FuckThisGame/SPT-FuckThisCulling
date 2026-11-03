using FuckThisCulling.Diagnostics;

namespace FuckThisCulling.Engine;

/// <summary>
/// The rules that decide whether a renderer's facts make it a query candidate, and the native-glass flag the coverage rules read. A leaf of
/// <see cref="SlotLifecycle"/>: it reads the registry, the settings and the engine seams and writes nothing but runtime metrics and its own flag.
/// </summary>
/// <remarks>The audit study's policy event stays with <see cref="SlotLifecycle.EligibleNow"/>, which calls this evaluation. Main thread only.</remarks>
internal sealed class SlotEligibility
{
    private readonly PluginSettings _settings;
    private readonly RendererRegistry _registry;
    private readonly SlotLifecycle.EngineSeams _seams;
    private bool _nativeGlassActive;

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

    /// <summary>Creates the eligibility rules.</summary>
    /// <param name="settings">The plugin settings; the pane policy is read live.</param>
    /// <param name="registry">The slot registry.</param>
    /// <param name="seams">The engine-root state and operations (the coverage-active predicate and the camera's culling mask).</param>
    internal SlotEligibility(PluginSettings settings, RendererRegistry registry, SlotLifecycle.EngineSeams seams)
    {
        _settings = settings;
        _registry = registry;
        _seams = seams;
    }

    #region Native glass

    /// <summary>Whether the native window manager owns glass panes; panes are not covered while it does.</summary>
    internal bool NativeGlassActive => _nativeGlassActive;

    private static bool WindowManagerActive() => WindowsManager.Instance != null && WindowsManager.Instance.isActiveAndEnabled;

    /// <summary>Reads the native window manager's state: panes are covered only while it is inactive.</summary>
    internal void CaptureNativeGlass()
    {
        _nativeGlassActive = WindowManagerActive();
    }

    /// <summary>Follows the native window manager's activation.</summary>
    /// <returns>True when the flag flipped (and now holds the new state).</returns>
    internal bool SyncNativeGlass()
    {
        bool manager = WindowManagerActive();
        if (manager == _nativeGlassActive)
            return false;
        _nativeGlassActive = manager;
        return true;
    }

    #endregion

    #region Eligibility rules

    /// <summary>The eligibility reason of a renderer's facts (the census evaluates unregistered renderers).</summary>
    /// <param name="f">The renderer's facts.</param>
    /// <param name="count">Whether the evaluation is counted in the runtime metrics.</param>
    /// <returns>The reason; <see cref="AuditReason.Eligible"/> when the renderer qualifies.</returns>
    internal AuditReason EligibilityReason(in CoverageClassifier.Facts f, bool count)
    {
        var metrics = count ? Metrics : null;
        if (f.Retired)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityRetired);
            return AuditReason.Retired;
        }
        if (f.Renderer == null)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityMissingRenderer);
            return AuditReason.MissingRenderer;
        }
        if (f.Proxy)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityProxy);
            return AuditReason.Proxy;
        }
        if (f.Sky)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilitySky);
            return AuditReason.Sky;
        }
        var coverage = CoverageReason(f, count);
        if (coverage != AuditReason.Eligible)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityCoverage);
            return coverage;
        }
        var gameObject = f.GameObject ?? f.Renderer.gameObject;
        if (!gameObject.activeInHierarchy)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityInactive);
            return AuditReason.Inactive;
        }
        int layer = 1 << gameObject.layer;
        if ((_seams.CameraMask() & layer) == 0 || (_registry.ReservedLayerMask & layer) != 0)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityLayer);
            return AuditReason.Layer;
        }
        bool eligible = _seams.CoverageActive() && (f.Kind != 2 || _settings.IncludePanes.Value);
        metrics?.Add(eligible ? RuntimeMetrics.Counter.EligibilityAccepted : RuntimeMetrics.Counter.EligibilityPolicy);
        return eligible ? AuditReason.Eligible : AuditReason.Policy;
    }

    /// <summary>Whether a renderer's facts pass the coverage rules (the census explains an unregistered renderer with it).</summary>
    /// <param name="f">The renderer's facts.</param>
    /// <returns>True when only the coverage rules are checked and they pass.</returns>
    internal bool CoverageEligible(in CoverageClassifier.Facts f) => CoverageReason(f, true) == AuditReason.Eligible;

    private AuditReason CoverageReason(in CoverageClassifier.Facts f, bool count)
    {
        var reason = CoverageClassifier.Coverage(f, _nativeGlassActive, _settings);
        if (count)
            RecordCoverageReason(reason);
        return reason;
    }

    private static void RecordCoverageReason(AuditReason reason)
    {
        var metrics = Metrics;
        switch (reason)
        {
            case AuditReason.Player:
                metrics?.Add(RuntimeMetrics.Counter.CoveragePlayer);
                break;
            case AuditReason.UnknownDriver:
                metrics?.Add(RuntimeMetrics.Counter.CoverageUnknownDriver);
                break;
            case AuditReason.NativeGlass:
                metrics?.Add(RuntimeMetrics.Counter.CoverageNativeGlass);
                break;
            case AuditReason.Window:
                metrics?.Add(RuntimeMetrics.Counter.CoverageWindow);
                break;
            case AuditReason.Loot:
                metrics?.Add(RuntimeMetrics.Counter.CoverageLoot);
                break;
            case AuditReason.Movable:
                metrics?.Add(RuntimeMetrics.Counter.CoverageMovable);
                break;
        }
    }

    #endregion
}
