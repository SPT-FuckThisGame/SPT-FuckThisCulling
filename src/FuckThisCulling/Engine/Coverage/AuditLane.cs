namespace FuckThisCulling.Engine;

/// <summary>
/// The background-audit lane a dynamic slot is in, as <see cref="AuditLanes.LaneOf"/> reports it. A lane is derived from the slot's inputs and never stored.
/// </summary>
internal enum AuditLane
{
    /// <summary>The slot is not audited or is retired.</summary>
    None,

    /// <summary>The slot is revisited every frame within the shared audit budget.</summary>
    Fast,

    /// <summary>The slot has an unsupported driver that no proof depends on and is revisited once per <see cref="ColdRecoverySchedule"/> sweep.</summary>
    ColdRecovery
}
