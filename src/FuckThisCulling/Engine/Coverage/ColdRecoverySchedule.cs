using System;

namespace FuckThisCulling.Engine;

/// <summary>
/// The slow revisit schedule of the cold-recovery lane: a FIFO of slots that is swept once per sweep length, followed by a pause.
/// Scheduler only: indices have no spatial meaning. Nodes are reused in place; a monotonically stamped FIFO cutoff freezes a cohort without copying it.
/// </summary>
/// <remarks>
/// A sweep visits the slots that were members when it started (stamp at or below the cutoff), paced linearly across the sweep length by <see cref="Due"/>.
/// A visited slot rotates to the tail with a fresh stamp, so it cannot run twice in one sweep; a slot added during a sweep is not part of its cohort.
/// Time is supplied by the caller in seconds. Not thread-safe; <see cref="AuditLanes"/> owns the one instance and the nodes, on the main thread.
/// </remarks>
internal sealed class ColdRecoverySchedule
{
    /// <summary>
    /// A schedule member for one slot. <see cref="AuditLanes"/> creates it on the slot's first entry into the cold lane and reuses it in place; only the
    /// schedule changes its links, stamp and membership.
    /// </summary>
    internal sealed class Node
    {
        /// <summary>The registry slot this node stands for.</summary>
        internal readonly int index;

        /// <summary>The neighbours in the FIFO, the head being the oldest; both are null while the node is not a member.</summary>
        internal Node previous, next;

        /// <summary>The serial assigned on each append; a node belongs to a sweep's cohort when its stamp is at or below the cutoff taken at the sweep start.</summary>
        internal long stamp;

        /// <summary>Whether the node is in the schedule.</summary>
        internal bool member;

        /// <summary>Creates a node that is not yet a member.</summary>
        /// <param name="index">The registry slot.</param>
        internal Node(int index)
        {
            this.index = index;
        }
    }
    private Node _head, _tail;
    private int _count, _startCount, _remaining;
    private long _serial, _cutoff;
    private double _started, _pauseUntil;

    #region State

    /// <summary>The sweep length and the pause between sweeps in seconds, fixed at construction.</summary>
    internal readonly double SweepSeconds, PauseSeconds;

    /// <summary>The cold-recovery visits allowed per frame, shared with the runtime-metrics provenance line.</summary>
    internal const int PerFrameCap = 32;

    /// <summary>The current phase; <see cref="Tick"/> is its only writer.</summary>
    internal ColdRecoveryPhase Phase { get; private set; }

    /// <summary>The number of slots in the schedule.</summary>
    internal int Count => _count;

    /// <summary>The cohort slots of the running sweep that are still unvisited; removals of unvisited cohort slots count as visited.</summary>
    internal int Remaining => _remaining;

    /// <summary>The cohort size when the current or last sweep started.</summary>
    internal int StartCount => _startCount;

    /// <summary>Creates an empty schedule in the <see cref="ColdRecoveryPhase.Idle"/> phase.</summary>
    /// <param name="sweepSeconds">The sweep length in seconds; must be positive, as <see cref="Due"/> divides by it.</param>
    /// <param name="pauseSeconds">The pause after a completed sweep in seconds.</param>
    internal ColdRecoverySchedule(double sweepSeconds, double pauseSeconds)
    {
        SweepSeconds = sweepSeconds;
        PauseSeconds = pauseSeconds;
    }

    #endregion

    #region Membership

    /// <summary>Whether the node is currently in the schedule; false for null.</summary>
    /// <param name="node">The node to test.</param>
    internal bool Contains(Node node) => node != null && node.member;

    private void Append(Node node)
    {
        node.previous = _tail;
        node.next = null;
        node.stamp = ++_serial;
        if (_tail != null)
            _tail.next = node;
        else
            _head = node;
        _tail = node;
    }
    private void Unlink(Node node)
    {
        if (node.previous != null)
            node.previous.next = node.next;
        else
            _head = node.next;
        if (node.next != null)
            node.next.previous = node.previous;
        else
            _tail = node.previous;
        node.previous = node.next = null;
    }

    /// <summary>Appends the node at the tail with a fresh stamp. Does nothing when it is already a member.</summary>
    /// <param name="node">The node to add.</param>
    internal void Add(Node node)
    {
        if (node.member)
            return;
        node.member = true;
        _count++;
        Append(node);
    }

    /// <summary>
    /// Unlinks the node. Does nothing when it is not a member. Removing an unvisited cohort node of a running sweep counts it as visited.
    /// </summary>
    /// <param name="node">The node to remove.</param>
    internal void Remove(Node node)
    {
        if (!Contains(node))
            return;
        if (Phase == ColdRecoveryPhase.Sweep && node.stamp <= _cutoff)
            _remaining--;
        Unlink(node);
        node.member = false;
        _count--;
    }

    #endregion

    #region Sweep pacing

    /// <summary>
    /// Advances the phase by at most one edge: a hitch never catches up missed cycles. A sweep completes once its cohort is visited and its length has elapsed;
    /// the pause then starts from the actual completion, not the nominal deadline. After the pause (or from idle) a sweep starts when the schedule has slots,
    /// otherwise the phase is idle.
    /// </summary>
    /// <param name="now">The current time in seconds.</param>
    /// <returns>1 when a sweep started, 2 when one completed, otherwise 0.</returns>
    internal int Tick(double now)
    {
        if (Phase == ColdRecoveryPhase.Sweep)
        {
            if (_remaining == 0 && now - _started >= SweepSeconds)
            {
                Phase = ColdRecoveryPhase.Pause;
                _pauseUntil = now + PauseSeconds;
                return 2;
            }
            return 0;
        }
        if (Phase == ColdRecoveryPhase.Pause && now < _pauseUntil)
            return 0;
        if (_count == 0)
        {
            Phase = ColdRecoveryPhase.Idle;
            return 0;
        }
        Phase = ColdRecoveryPhase.Sweep;
        _started = now;
        _startCount = _remaining = _count;
        _cutoff = _serial;
        return 1;
    }

    /// <summary>Whether the running sweep has outlasted its length with cohort slots still unvisited.</summary>
    /// <param name="now">The current time in seconds.</param>
    internal bool IsOverrun(double now) => Phase == ColdRecoveryPhase.Sweep && _remaining > 0 && now - _started >= SweepSeconds;

    /// <summary>The number of visits the running sweep owes under linear pacing: the elapsed fraction of the cohort minus the slots already visited. Zero outside a sweep.</summary>
    /// <param name="now">The current time in seconds.</param>
    internal int Due(double now)
    {
        if (Phase != ColdRecoveryPhase.Sweep || _remaining == 0)
            return 0;
        double fraction = Math.Max(0, Math.Min(1, (now - _started) / SweepSeconds));
        int target = (int)Math.Floor(_startCount * fraction);
        return Math.Max(0, target - (_startCount - _remaining));
    }

    /// <summary>Takes the head of the FIFO if it belongs to the running sweep's cohort and a visit is due, and rotates it to the tail.</summary>
    /// <param name="now">The current time in seconds.</param>
    /// <param name="index">The slot to visit, or -1 when none is taken.</param>
    /// <returns>Whether a slot was taken.</returns>
    internal bool TryTake(double now, out int index)
    {
        index = -1;
        if (Due(now) == 0)
            return false;
        // Removal accounts for unvisited cohort nodes immediately. Rotated or
        // newly added nodes have stamps beyond cutoff and cannot run twice.
        if (_head == null || _head.stamp > _cutoff)
            return false;
        var node = _head;
        index = node.index;
        Unlink(node);
        _remaining--;
        Append(node);
        return true;
    }

    #endregion
}
