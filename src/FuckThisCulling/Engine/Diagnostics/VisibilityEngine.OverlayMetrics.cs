using FuckThisCulling.Overlay;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    // Reuse the existing measured spans; no new stopwatch/readback or state
    // inspection in renderer loops. The overlay reads cumulative deltas.
    internal double OverlayPrepareMs;
    internal double OverlayConsumeMs;
    internal double OverlayCallbackMs;
    internal double OverlayOtherMs;

    internal OverlayHistory.Input OverlayMetrics()
    {
        int engineHidden = SuppressedCount(0) + SuppressedCount(1) + SuppressedCount(2);
        var registry = Registry;
        int eligible = registry.EligibleCount(0) + registry.EligibleCount(1) + registry.EligibleCount(2);
        // Details the PC gate holds hidden are not drawn either. Clamped: a held detail can be an ineligible entry that is not in Eligible.
        int gateHidden = System.Math.Max(0, System.Math.Min(PcGateHidden, eligible - engineHidden));
        return new OverlayHistory.Input
        {
            Active = true,
            Prepare = OverlayPrepareMs,
            Consume = OverlayConsumeMs + OverlayOtherMs,
            Callback = OverlayCallbackMs,
            Gpu = _timing?.TotalMs ?? double.NaN,
            GpuSamples = _timing?.Samples ?? 0,
            GpuEnabled = _timing != null,
            Hides = HideTransitions,
            Reveals = RestoreTransitions,
            Writes = StateWrites,
            Accepted = Accepted,
            Held = Rejected,
            Submitted = Submitted,
            Busy = BusyDrops,
            Errors = ReadbackErrors,
            Hidden = engineHidden + gateHidden,
            PcHidden = gateHidden,
            Eligible = eligible,
            Age = ResultAge,
            HasResult = _retained != null
        };
    }
}
