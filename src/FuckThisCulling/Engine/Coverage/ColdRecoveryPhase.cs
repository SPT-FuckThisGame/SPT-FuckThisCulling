namespace FuckThisCulling.Engine;

/// <summary>
/// The phase of the <see cref="ColdRecoverySchedule"/>. The provenance line of the audit policy snapshot reports the member name.
/// </summary>
internal enum ColdRecoveryPhase
{
    /// <summary>No sweep is running and none is waiting out a pause; the next tick starts one when the schedule has slots.</summary>
    Idle,

    /// <summary>A sweep is paced across the sweep length, visiting each slot that was scheduled when it started.</summary>
    Sweep,

    /// <summary>The wait after a completed sweep, measured from its actual completion.</summary>
    Pause
}
