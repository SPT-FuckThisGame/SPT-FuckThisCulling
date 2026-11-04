namespace FuckThisCulling;

/// <summary>
/// Defaults that readers also use when a host exists without binds (CPU fixtures build hosts by reflection and set only the entries they need). Each
/// constant is the single source for its bind in <see cref="PluginSettings"/> and its reader fallback.
/// </summary>
/// <remarks>
/// Reader fallbacks that deliberately differ from the shipped default ("setting absent" = feature off or neutral) stay as literals at the reader.
/// The shipped defaults are persisted-contract values: they are the config defaults users' unchanged entries resolve to.
/// </remarks>
internal static class SettingDefaults
{
    /// <summary>Default of <see cref="PluginSettings.HideBudget"/>: hides applied per frame.</summary>
    internal const int MaxNewHidesPerFrame = 256;

    /// <summary>Default of <see cref="PluginSettings.HideQueueVisitBudget"/>: pending-hide queue entries examined per frame.</summary>
    internal const int MaxHideQueueVisitsPerFrame = 1024;

    /// <summary>Default of <see cref="PluginSettings.StartupMaxNewHidesPerFrame"/>: hides applied per frame during the startup warm-up window.</summary>
    internal const int StartupMaxNewHidesPerFrame = 2048;

    /// <summary>Default of <see cref="PluginSettings.MaxExternalStatusChecksPerFrame"/>: checks per frame for objects re-enabled by the game's own visibility systems.</summary>
    internal const int MaxExternalStatusChecksPerFrame = 32;

    /// <summary>Default of <see cref="PluginSettings.MaxUnownedDynamicRefreshesPerFrame"/>: fallback checks per frame for objects without recognized lifecycle tracking.</summary>
    internal const int MaxUnownedDynamicRefreshesPerFrame = 128;

    /// <summary>Default of <see cref="PluginSettings.MaxDynamicAuditMilliseconds"/>: shared background audit time per frame, in milliseconds.</summary>
    internal const float MaxDynamicAuditMilliseconds = .15f;

    /// <summary>Default of <see cref="PluginSettings.SlowUnsupportedRecovery"/>: whether unsupported-driver slots use the slow cold-recovery schedule.</summary>
    internal const bool SlowUnsupportedRecovery = true;

    /// <summary>Default of <see cref="PluginSettings.ColdRecoverySweepSeconds"/>: minimum duration of a cold-recovery sweep, in seconds.</summary>
    internal const float ColdRecoverySweepSeconds = 10f;

    /// <summary>Default of <see cref="PluginSettings.ColdRecoveryPauseSeconds"/>: pause after a cold-recovery sweep finishes, in seconds.</summary>
    internal const float ColdRecoveryPauseSeconds = 10f;

    /// <summary>Default of <see cref="PluginSettings.OffscreenBehindHidesPerFrame"/>: behind hides applied per frame.</summary>
    internal const int OffscreenBehindHidesPerFrame = 32;

    /// <summary>Default of <see cref="PluginSettings.OffscreenBehindMinDistanceMetres"/>: keep-clear radius of the behind hides, in metres.</summary>
    internal const float OffscreenBehindMinDistanceMetres = 50f;

    /// <summary>Default of <see cref="PluginSettings.DecalMinimumDistanceMetres"/>: nearest-bound distance for the decal visible-share policy, in metres.</summary>
    internal const float DecalMinimumDistanceMetres = 100f;

    /// <summary>Default of <see cref="PluginSettings.NearIgnoreRange"/>: the view depth a near-ignored sample is treated as, in metres.</summary>
    internal const float NearIgnoreRangeMetres = 50f;
}
