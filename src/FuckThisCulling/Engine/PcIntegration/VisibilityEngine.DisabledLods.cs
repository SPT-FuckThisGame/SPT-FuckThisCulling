namespace FuckThisCulling.Engine;

// Engine-side glue of hidden-LOD disabling; the state machine lives in DisabledLodController and the gate hooks, the gate hold writes and the
// catch-up replay live in GateHoldTracker. What stays here reads engine state the components must not reference.
internal sealed partial class VisibilityEngine
{
    // Registered entries currently held hidden by the PC gate's own writes (retained/follower state); independent of the setting.
    internal int PcGateHidden => GateHoldTracker.HeldCount;
    internal string DisabledLodStatus => DisabledLods.Status;
    // Apply never disables in these states; the census reports them as "apply-guard".
    private bool DisabledLodApplyBlocked => Consumer.DisabledLodApplyBlocked(Context());
}
