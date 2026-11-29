using System;
using FuckThisCulling.Diagnostics;

namespace FuckThisCulling.Engine;

/// <summary>
/// The background audit's slot membership: which dynamic slots are audited at all, and which lane each audited slot is in. The fast lane is revisited every
/// frame within the shared audit budget. The cold-recovery lane holds slots with an unsupported physics/animation driver that no proof depends on; the
/// <see cref="ColdRecoverySchedule"/> revisits them once per slow sweep.
/// </summary>
/// <remarks>
/// A derived projection over the registry, the query boxes, the suppression ledger, the candidate table and the hide queue: <see cref="Sync"/> recomputes one
/// slot's lane from them, and the engine calls it at every statement that changes any of those inputs for the slot. The changed-lane loop of a consume
/// batches that per lane: it changes the inputs through the <c>…Unsynced</c> mutators and calls <see cref="SyncQueried"/> once after the lane's last change.
/// Lane membership before <see cref="Initialize"/> is empty and <see cref="Sync"/> does nothing until then.
/// Slots are registry slot indices; nothing here stores a renderer. A slot is purged from every structure by <see cref="RemoveAudited"/> and
/// <see cref="Wake"/> before its version changes, and <see cref="ResetSlot"/> clears what is left when a different renderer reuses it.
/// Not thread-safe; main thread only.
/// </remarks>
internal sealed class AuditLanes
{
    /// <summary>One record per slot so the lane inputs share a cache line, as the <c>Entry</c> fields they replace did.</summary>
    private struct Lane
    {
        /// <summary>The slot's schedule node, created on first entry into the cold lane and reused in place afterwards.</summary>
        internal ColdRecoverySchedule.Node node;

        /// <summary>An explicit invalidation keeps the slot in the fast lane until a full refresh clears it.</summary>
        internal bool wake;

        /// <summary>Cached at registration, rebind and full refresh; classification never re-reads the hierarchy.</summary>
        internal bool unsupportedDriver;

        /// <summary>Deferred full checks left before the next one: set to 3 by a failed cold visit, only ever counted down by audits.</summary>
        internal byte coldRemaining;
    }

    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    private readonly SuppressionLedger _ledger;
    private readonly CandidateTable _candidates;
    private readonly HideQueue _hideQueue;
    private Lane[] _lanes = [];
    private int _staged;
    // Insertion order with tail-swap removal: the exact order of the audit and fast-lane index lists these replace.
    private readonly DenseSlotSet _audited = new(0);
    private readonly DenseSlotSet _fast = new(0);
    private ColdRecoverySchedule _schedule;
    private ColdRecoveryPolicy _policy = ColdRecoveryPolicy.Uncaptured;
    private bool _ready;

    /// <summary>
    /// Creates empty lanes. Per-slot storage exists after <see cref="Stage"/> or <see cref="Allocate"/>.
    /// </summary>
    /// <param name="registry">Slot identity: dynamic, retired, player attachment and owner mapping.</param>
    /// <param name="boxes">The query boxes; a slot with a valid box has a query and is never cold.</param>
    /// <param name="ledger">The engine's owned hides.</param>
    /// <param name="candidates">The proof state.</param>
    /// <param name="hideQueue">The pending hides and retries.</param>
    internal AuditLanes(RendererRegistry registry, QueryBoxes boxes, SuppressionLedger ledger, CandidateTable candidates, HideQueue hideQueue)
    {
        _registry = registry;
        _boxes = boxes;
        _ledger = ledger;
        _candidates = candidates;
        _hideQueue = hideQueue;
    }

    #region Sizing

    /// <summary>
    /// Appends a staged slot, in the order the registry stages its candidates. Used only before the registry seals, when the slot count is not known yet.
    /// </summary>
    /// <param name="unsupportedDriver">Whether the candidate has an unsupported physics or animation driver.</param>
    internal void Stage(bool unsupportedDriver)
    {
        if (_staged == _lanes.Length)
            Grow(Math.Max(16, _lanes.Length * 2));
        _lanes[_staged++].unsupportedDriver = unsupportedDriver;
    }

    /// <summary>
    /// Exchanges two staged slots during the registry's staging partition. Staged slots hold no membership yet, so only the cached driver flag moves.
    /// </summary>
    /// <param name="a">One staged slot.</param>
    /// <param name="b">The other staged slot.</param>
    internal void SwapStaged(int a, int b) => (_lanes[a], _lanes[b]) = (_lanes[b], _lanes[a]);

    /// <summary>
    /// Fixes the slot capacity. Capacity only grows; staged slots and membership are kept.
    /// </summary>
    /// <param name="capacity">The sealed registry slot capacity.</param>
    internal void Allocate(int capacity)
    {
        if (capacity > _lanes.Length)
            Grow(capacity);
    }

    private void Grow(int capacity)
    {
        Array.Resize(ref _lanes, capacity);
        _audited.EnsureCapacity(capacity);
        _fast.EnsureCapacity(capacity);
    }

    /// <summary>
    /// Returns a reused slot to the state of a new one: not audited, in no lane, no wake, no deferred checks, no driver. The engine purges the slot through
    /// <see cref="RemoveAudited"/> before it retires, so this only drops stale membership.
    /// </summary>
    /// <param name="slot">The reused slot.</param>
    internal void ResetSlot(int slot)
    {
        _audited.Remove(slot);
        _fast.Remove(slot);
        var node = _lanes[slot].node;
        if (node != null)
            _schedule?.Remove(node);
        _lanes[slot] = default;
    }

    #endregion

    #region Policy

    /// <summary>Whether <see cref="Initialize"/> has run and lane membership is being maintained.</summary>
    internal bool IsReady => _ready;

    /// <summary>Whether a cold-recovery policy has been captured, as opposed to the defaults reported before the first capture.</summary>
    internal bool PolicyCaptured => _schedule != null;

    /// <summary>Whether unsupported-driver slots may enter the cold lane.</summary>
    internal bool ColdRecoveryEnabled => _policy.Enabled;

    /// <summary>The cold-recovery sweep length in seconds (the shipped default before the first capture).</summary>
    internal double SweepSeconds => _policy.SweepSeconds;

    /// <summary>The pause between cold-recovery sweeps in seconds (the shipped default before the first capture).</summary>
    internal double PauseSeconds => _policy.PauseSeconds;

    /// <summary>
    /// Adopts the policy, starts an idle schedule, enables membership maintenance and places every audited slot in its lane.
    /// </summary>
    /// <param name="policy">The captured settings.</param>
    internal void Initialize(in ColdRecoveryPolicy policy)
    {
        _policy = policy;
        _schedule = new ColdRecoverySchedule(policy.SweepSeconds, policy.PauseSeconds);
        _fast.Clear();
        _ready = true;
        for (int position = 0; position < _audited.Count; position++)
            Sync(_audited.At(position));
    }

    #endregion

    #region Audit membership

    /// <summary>The number of audited slots.</summary>
    internal int AuditCount => _audited.Count;

    /// <summary>The audited slot at a position of the insertion-ordered audit list.</summary>
    /// <param name="position">A position below <see cref="AuditCount"/>.</param>
    internal int AuditAt(int position) => _audited.At(position);

    /// <summary>Whether the slot is in the audit list. Retired slots leave it, so this is false for them.</summary>
    /// <param name="slot">A registry slot.</param>
    internal bool IsAudited(int slot) => _audited.Contains(slot);

    /// <summary>Adds the slot to the audit list. The caller checks <see cref="IsAudited"/> first and calls <see cref="Sync"/> afterwards.</summary>
    /// <param name="slot">A registry slot.</param>
    internal void AddAudited(int slot) => _audited.Add(slot);

    /// <summary>Removes the slot from the audit list. The caller calls <see cref="Sync"/> afterwards.</summary>
    /// <param name="slot">A registry slot.</param>
    internal void RemoveAudited(int slot) => _audited.Remove(slot);

    #endregion

    #region Per-slot state

    /// <summary>Whether the slot's registration, rebind or last full refresh found an unsupported physics or animation driver.</summary>
    /// <param name="slot">A registry slot.</param>
    internal bool UnsupportedDriver(int slot) => _lanes[slot].unsupportedDriver;

    /// <summary>Stores the driver flag. Does not synchronise the lane; the audit paths do that when it matters.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="unsupported">Whether an unsupported driver is present.</param>
    internal void SetUnsupportedDriver(int slot, bool unsupported) => _lanes[slot].unsupportedDriver = unsupported;

    /// <summary>The number of deferred full checks the slot still owes before its next one.</summary>
    /// <param name="slot">A registry slot.</param>
    internal byte ColdRemaining(int slot) => _lanes[slot].coldRemaining;

    /// <summary>Sets the number of deferred full checks.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="remaining">The new count.</param>
    internal void SetColdRemaining(int slot, byte remaining) => _lanes[slot].coldRemaining = remaining;

    /// <summary>Whether the slot has ever entered the cold lane (its schedule node exists).</summary>
    /// <param name="slot">A registry slot.</param>
    internal bool HasColdNode(int slot) => _lanes[slot].node != null;

    /// <summary>
    /// Marks the slot for an immediate full check: it joins the fast lane, with no deferred checks left, until a full refresh clears the wake.
    /// </summary>
    /// <param name="slot">A registry slot.</param>
    internal void Wake(int slot)
    {
        _lanes[slot].wake = true;
        _lanes[slot].coldRemaining = 0;
        Sync(slot);
    }

    /// <summary>Clears the wake after a full refresh. Does not synchronise the lane.</summary>
    /// <param name="slot">A registry slot.</param>
    internal void ClearWake(int slot) => _lanes[slot].wake = false;

    #endregion

    #region Lanes

    /// <summary>The number of slots in the fast lane.</summary>
    internal int FastCount => _fast.Count;

    /// <summary>The fast-lane slot at a position of the insertion-ordered fast list.</summary>
    /// <param name="position">A position below <see cref="FastCount"/>.</param>
    internal int FastAt(int position) => _fast.At(position);

    /// <summary>The number of slots in the cold-recovery schedule.</summary>
    internal int ColdCount => _schedule?.Count ?? 0;

    /// <summary>The slot's current lane: none when it is not audited or is retired, otherwise cold when it is in the schedule, otherwise fast.</summary>
    /// <param name="slot">A registry slot.</param>
    internal AuditLane LaneOf(int slot)
    {
        if (!_audited.Contains(slot) || _registry.IsRetired(slot))
            return AuditLane.None;
        return _schedule != null && _schedule.Contains(_lanes[slot].node) ? AuditLane.ColdRecovery : AuditLane.Fast;
    }

    /// <summary>
    /// Places the slot in the lane its inputs select: cold, or fast, or neither when it is not audited or is retired. A slot leaving the cold lane for the
    /// fast lane counts as a promotion. Does nothing before <see cref="Initialize"/>.
    /// </summary>
    /// <param name="slot">A registry slot.</param>
    internal void Sync(int slot)
    {
        if (!_ready)
            return;
        bool audited = _audited.Contains(slot);
        if (audited && QualifiesForCold(slot))
        {
            _fast.Remove(slot);
            ref var lane = ref _lanes[slot];
            lane.node ??= new ColdRecoverySchedule.Node(slot);
            _schedule.Add(lane.node);
            return;
        }
        PlaceOutsideCold(slot, audited);
    }

    /// <summary>
    /// <see cref="Sync"/> for a slot whose query box is valid (<c>QueryBoxes.Valid(slot) == 1</c>). A valid box has a query, so
    /// <see cref="QualifiesForCold"/> is false whatever the other inputs are, and the slot is placed exactly as <see cref="Sync"/> places it. The caller
    /// guarantees the box is valid and stays valid until the call; the changed-lane loop of a consume checks that before it classifies a lane.
    /// </summary>
    /// <param name="slot">A registry slot with a valid query box.</param>
    internal void SyncQueried(int slot)
    {
        if (!_ready)
            return;
        PlaceOutsideCold(slot, _audited.Contains(slot));
    }

    // The non-cold half of Sync: leaves the schedule when the slot is in it (a promotion when it stays audited), then joins or leaves the fast lane. The
    // schedule's count bounds the node read, so a consume with an empty cold lane never touches the per-slot lane record.
    private void PlaceOutsideCold(int slot, bool audited)
    {
        if (_schedule.Count != 0)
        {
            var node = _lanes[slot].node;
            if (_schedule.Contains(node))
            {
                _schedule.Remove(node);
                if (audited && !_registry.IsRetired(slot))
                    RuntimeMeasurement.Active?.Add(RuntimeMetrics.Counter.ColdRecoveryPromotions);
            }
        }
        if (!audited || _registry.IsRetired(slot))
        {
            _fast.Remove(slot);
            return;
        }
        _fast.Add(slot);
    }

    /// <summary>
    /// <see cref="Sync"/> for a slot that is only synchronised when it is audited (shadow-group membership changes, which never move a slot that is not audited).
    /// </summary>
    /// <param name="slot">A registry slot.</param>
    internal void SyncIfAudited(int slot)
    {
        if (_ready && _audited.Contains(slot))
            Sync(slot);
    }

    /// <summary>
    /// <see cref="Sync"/> after a refresh, only for a slot whose lane can change: recovery is on and the slot has an unsupported driver or has been cold before.
    /// Supported never-cold slots cannot change lanes here; membership events synchronise them separately.
    /// </summary>
    /// <param name="slot">A registry slot.</param>
    internal void SyncIfColdCapable(int slot)
    {
        if (_policy.Enabled && (_lanes[slot].unsupportedDriver || _lanes[slot].node != null))
            Sync(slot);
    }

    // Evaluated for an audited slot only: Sync reads the audit membership once and passes the verdict on.
    private bool QualifiesForCold(int slot)
    {
        // Driver liveness is cached during registration/rebind/full refresh.
        // Classification never queries hierarchy, native properties or bounds.
        // Shadow-group membership does not disqualify: a cold entry is never
        // owned, so it always counts as visible and pins every linked group
        // drawing. Stale membership only delays savings; joining a new sibling
        // group waits for the scheduled full check like any cold entry.
        var registry = _registry;
        return _policy.Enabled && registry.IsDynamic(slot) && !registry.IsRetired(slot) && !registry.AttachedToPlayer(slot) && !_lanes[slot].wake &&
            _lanes[slot].unsupportedDriver && registry.LacksMappedOwners(slot) &&
            _boxes.Valid(slot) == 0 && !_ledger.IsOwned(slot) && !_hideQueue.IsPending(slot) && !_candidates.IsDesired(slot) && !_candidates.IsWaiting(slot) && !_hideQueue.IsRetry(slot) && !_candidates.IsAdmitted(slot) && _candidates.OccludedSamples(slot) == 0;
    }

    #endregion

    #region Cold-recovery schedule

    /// <summary>The cold-recovery phase (idle before the first capture).</summary>
    internal ColdRecoveryPhase Phase => _schedule == null ? ColdRecoveryPhase.Idle : _schedule.Phase;

    /// <summary>
    /// Advances the schedule by at most one phase edge; a hitch never catches up missed cycles. Does nothing before <see cref="Initialize"/>.
    /// </summary>
    /// <param name="now">The current time in seconds.</param>
    /// <returns>1 when a sweep started, 2 when one completed, otherwise 0.</returns>
    internal int Tick(double now) => _schedule == null ? 0 : _schedule.Tick(now);

    /// <summary>Whether the running sweep has outlasted its length with slots still unvisited.</summary>
    /// <param name="now">The current time in seconds.</param>
    internal bool IsOverrun(double now) => _schedule.IsOverrun(now);

    /// <summary>The number of cold slots due for a visit under the sweep's linear pacing.</summary>
    /// <param name="now">The current time in seconds.</param>
    internal int ColdDue(double now) => _schedule.Due(now);

    /// <summary>Takes the next due cold slot, rotating it to the back of the schedule.</summary>
    /// <param name="now">The current time in seconds.</param>
    /// <param name="slot">The slot to visit, or -1.</param>
    /// <returns>Whether a slot was due.</returns>
    internal bool TryTakeCold(double now, out int slot) => _schedule.TryTake(now, out slot);

    #endregion
}
