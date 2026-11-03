using System.Globalization;
using System.Text;
using FuckThisCulling.Engine;
using static FuckThisCulling.Diagnostics.DiagnosticFormat;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// The cold-recovery and shared-audit-budget policy of the last <see cref="VisibilityEngine"/> attached to a capture, snapshotted at the
/// attach/detach boundary because the engine's own state is gone by the time provenance is written.
/// </summary>
internal sealed class AuditPolicySnapshot
{
    private bool _known;
    private bool _enabled;
    private double _sweepSeconds;
    private double _pauseSeconds;
    private int _fastCount;
    private int _coldCount;
    private string _phase = "unavailable";
    private double _budgetMilliseconds = double.NaN;

    /// <summary>Cold-recovery phase name, or "unavailable" before recovery-policy initialization.</summary>
    internal string Phase => _phase;

    /// <summary>Shared audit budget of the last attached engine in milliseconds; NaN before any engine was attached.</summary>
    internal double BudgetMilliseconds => _budgetMilliseconds;

    /// <summary>Snapshots the policy of <paramref name="engine"/>.</summary>
    internal void Capture(VisibilityEngine engine)
    {
        _known = engine.ColdRecoveryPolicyInitialized;
        _budgetMilliseconds = engine.DynamicAuditBudgetMilliseconds;
        if (_known)
        {
            _enabled = engine.ColdRecoveryEnabled;
            _sweepSeconds = engine.ColdRecoverySweepSeconds;
            _pauseSeconds = engine.ColdRecoveryPauseSeconds;
        }
        _fastCount = engine.FastAuditCount;
        _coldCount = engine.ColdRecoveryCount;
        _phase = _known ? engine.ColdRecoveryPhase.ToString() : "unavailable";
    }

    /// <summary>Appends the enabled/sweep/pause/fastAuditCount/coldRecoveryCount provenance lines; unknown policy reads unavailable.</summary>
    internal void AppendProvenance(StringBuilder b)
    {
        b.AppendLine("coldRecovery.enabled=" + (_known ? _enabled.ToString() : "unavailable"));
        b.AppendLine("coldRecovery.sweepSeconds=" + (_known ? R(_sweepSeconds) : "unavailable"));
        b.AppendLine("coldRecovery.pauseSeconds=" + (_known ? R(_pauseSeconds) : "unavailable"));
        b.AppendLine("coldRecovery.fastAuditCount=" + (_known ? _fastCount.ToString(CultureInfo.InvariantCulture) : "unavailable"));
        b.AppendLine("coldRecovery.coldRecoveryCount=" + (_known ? _coldCount.ToString(CultureInfo.InvariantCulture) : "unavailable"));
    }
}
