namespace FuckThisCulling.Engine;

/// <summary>
/// The slot-keyed events the audit population study observes. <see cref="SlotLifecycle"/>, <see cref="CoverageAudit"/> and <see cref="RendererSuppression"/> each
/// hold a nullable reference that the engine root binds while a study records and clears when it ends; with none bound a component reports nothing.
/// </summary>
/// <remarks>Every event is raised on the main thread at the step the component's transition contract places it. An observer never mutates engine state.</remarks>
internal interface IAuditStudyObserver
{
    /// <summary>A dynamic slot joined the audit.</summary>
    /// <param name="slot">The registry slot.</param>
    void Added(int slot);

    /// <summary>A slot left the audit.</summary>
    /// <param name="slot">The registry slot.</param>
    void Removed(int slot);

    /// <summary>The slot's query validity was observed.</summary>
    /// <param name="slot">The registry slot.</param>
    /// <param name="valid">The slot's query-box validity.</param>
    void Query(int slot, uint valid);

    /// <summary>A cold-recovery refresh of the slot was deferred.</summary>
    /// <param name="slot">The registry slot.</param>
    void Deferred(int slot);

    /// <summary>The slot's eligibility was evaluated by a full check.</summary>
    /// <param name="slot">The registry slot.</param>
    /// <param name="reason">The evaluated eligibility reason.</param>
    void Policy(int slot, AuditReason reason);

    /// <summary>The slot changed.</summary>
    /// <param name="slot">The registry slot.</param>
    /// <param name="kind">0 invalidation, 1 parent, 2 owners, 3 geometry, 4 retirement (from the lifecycle); 5 hide, 6 restore (from the suppression).</param>
    void Change(int slot, int kind);

    /// <summary>The slot was visited by the background audit.</summary>
    /// <param name="slot">The registry slot.</param>
    void Visit(int slot);

    /// <summary>The lane the visited slot was taken from; raised right after <see cref="Visit"/>.</summary>
    /// <param name="slot">The registry slot.</param>
    /// <param name="lane">The lane.</param>
    void VisitLane(int slot, AuditLane lane);
}
