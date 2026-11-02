namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine
    {
        // Reuse the existing measured spans; no new stopwatch/readback or state
        // inspection in renderer loops. The overlay reads cumulative deltas.
        internal double OverlayPrepareMs,OverlayConsumeMs,OverlayCallbackMs,OverlayOtherMs;
        internal OverlayHistory.Input OverlayMetrics()
        {
            int engineHidden=Suppressed[0]+Suppressed[1]+Suppressed[2],eligible=Eligible[0]+Eligible[1]+Eligible[2];
            // Details the PC gate holds hidden are not drawn either. Clamped: a held detail can be an ineligible entry that is not in Eligible.
            int gateHidden=System.Math.Max(0,System.Math.Min(PcGateHidden,eligible-engineHidden));
            return new OverlayHistory.Input{
                Active=true,Prepare=OverlayPrepareMs,Consume=OverlayConsumeMs+OverlayOtherMs,Callback=OverlayCallbackMs,
                Gpu=timing?.TotalMs??double.NaN,GpuSamples=timing?.Samples??0,GpuEnabled=timing!=null,
                Hides=HideTransitions,Reveals=RestoreTransitions,Writes=StateWrites,
                Accepted=Accepted,Held=Rejected,Submitted=Submitted,Busy=BusyDrops,Errors=ReadbackErrors,
                Hidden=engineHidden+gateHidden,PcHidden=gateHidden,Eligible=eligible,
                Age=ResultAge,HasResult=retained!=null
            };
        }
    }
}
