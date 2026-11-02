namespace FuckThisCulling;

// Defaults that readers also use when a host exists without binds (CPU fixtures build hosts by reflection and set only
// the entries they need). Each constant is the single source for its bind and its reader fallback. Reader fallbacks that
// deliberately differ from the shipped default ("setting absent" = feature off or neutral) stay as literals at the reader.
internal static class SettingDefaults
{
    internal const int MaxNewHidesPerFrame = 256;
    internal const int MaxHideQueueVisitsPerFrame = 1024;
    internal const int StartupMaxNewHidesPerFrame = 2048;
    internal const int MaxExternalStatusChecksPerFrame = 32;
    internal const int MaxUnownedDynamicRefreshesPerFrame = 128;
    internal const float MaxDynamicAuditMilliseconds = .15f;
    internal const bool SlowUnsupportedRecovery = true;
    internal const float ColdRecoverySweepSeconds = 10f;
    internal const float ColdRecoveryPauseSeconds = 10f;
    internal const int OffscreenBehindHidesPerFrame = 32;
    internal const float OffscreenBehindMinDistanceMetres = 50f;
    internal const float DecalMinimumDistanceMetres = 100f;
}
