namespace FuckThisCulling.Engine;

/// <summary>
/// The cold-recovery settings as they were when <see cref="AuditLanes"/> last initialised: whether slow recovery is on and the sweep and pause durations.
/// Immutable; changing a setting later has no effect until the next capture (the audit phase of preparation, or the first lazy background audit).
/// </summary>
internal readonly struct ColdRecoveryPolicy
{
    /// <summary>
    /// What the lanes report before any capture: recovery off and the shipped durations.
    /// </summary>
    internal static readonly ColdRecoveryPolicy Uncaptured = new ColdRecoveryPolicy(false, SettingDefaults.ColdRecoverySweepSeconds, SettingDefaults.ColdRecoveryPauseSeconds);

    /// <summary>Whether unsupported-driver slots may leave the fast lane for the slow cold-recovery schedule.</summary>
    internal readonly bool Enabled;

    /// <summary>The length of one cold-recovery sweep in seconds; always finite and positive.</summary>
    internal readonly double SweepSeconds;

    /// <summary>The pause between sweeps in seconds; always finite and not negative.</summary>
    internal readonly double PauseSeconds;

    private ColdRecoveryPolicy(bool enabled, double sweepSeconds, double pauseSeconds)
    {
        Enabled = enabled;
        SweepSeconds = sweepSeconds;
        PauseSeconds = pauseSeconds;
    }

    /// <summary>
    /// Reads the cold-recovery settings. A non-finite or out-of-range duration falls back to the shipped default.
    /// </summary>
    /// <param name="settings">The plugin settings.</param>
    /// <returns>The snapshot.</returns>
    internal static ColdRecoveryPolicy Capture(PluginSettings settings)
    {
        bool enabled = settings.SlowUnsupportedRecovery.Value;
        double sweep = settings.ColdRecoverySweepSeconds.Value, pause = settings.ColdRecoveryPauseSeconds.Value;
        if (double.IsNaN(sweep) || double.IsInfinity(sweep) || sweep <= 0)
            sweep = SettingDefaults.ColdRecoverySweepSeconds;
        if (double.IsNaN(pause) || double.IsInfinity(pause) || pause < 0)
            pause = SettingDefaults.ColdRecoveryPauseSeconds;
        return new ColdRecoveryPolicy(enabled, sweep, pause);
    }
}
