namespace FuckThisCulling.Engine;

// The engine side of the off-screen behind hides (BehindHides owns the queue, the lane flags, the cone and the counters; ResultConsumer runs the pump
// loop and the setting sync; QueryPipeline binds the cone into the dispatch). What stays here needs engine state: the disposal flag for the restore hand-back.
internal sealed partial class VisibilityEngine
{
    internal long BehindQueuedTotal => Behind.QueuedTotal;
    internal long BehindAppliedTotal => Behind.AppliedTotal;
    internal long BehindRevealedTotal => Suppression.BehindRevealedTotal;
    internal long BehindFollowerTakeovers => Behind.FollowerTakeovers;
    internal int BehindHiddenCount => Ledger.BehindHiddenCount;
    internal int BehindQueuedCount => Behind.QueuedCount;
    internal bool BehindActive => Behind.Active;

    // After a restore (not a reveal through the consume loop) the renderer is drawn and unowned: PC follow lanes go back to the follower.
    private void BehindHandBack(int index) => Consumer.BehindHandBack(index, _disposed, EffectiveDebugVisible);
}
