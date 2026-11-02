using System;

namespace FuckThisCulling.Engine;

// Scheduler only: indices have no spatial meaning. Nodes are reused in place;
// a monotonically stamped FIFO cutoff freezes a cohort without copying it.
internal sealed class ColdRecoverySchedule
{
    internal sealed class Node
    {
        internal readonly int index;
        internal Node previous, next;
        internal long stamp;
        internal bool member;
        internal Node(int index)
        {
            this.index = index;
        }
    }
    private Node _head, _tail;
    private int _count, _startCount, _remaining;
    private long _serial, _cutoff;
    private double _started, _pauseUntil;
    internal readonly double SweepSeconds, PauseSeconds;
    // Cold-recovery visits allowed per frame, shared with the runtime-metrics provenance line.
    internal const int PerFrameCap = 32;
    internal ColdRecoveryPhase Phase { get; private set; }
    internal int Count => _count;
    internal int Remaining => _remaining;
    internal int StartCount => _startCount;
    internal ColdRecoverySchedule(double sweepSeconds, double pauseSeconds)
    {
        SweepSeconds = sweepSeconds;
        PauseSeconds = pauseSeconds;
    }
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
    internal void Add(Node node)
    {
        if (node.member)
            return;
        node.member = true;
        _count++;
        Append(node);
    }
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
    // Exactly one phase edge per call: a hitch never catches up missed cycles.
    // Completion starts the pause from actual completion, not nominal deadline.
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
    internal bool IsOverrun(double now) => Phase == ColdRecoveryPhase.Sweep && _remaining > 0 && now - _started >= SweepSeconds;
    internal int Due(double now)
    {
        if (Phase != ColdRecoveryPhase.Sweep || _remaining == 0)
            return 0;
        double fraction = Math.Max(0, Math.Min(1, (now - _started) / SweepSeconds));
        int target = (int)Math.Floor(_startCount * fraction);
        return Math.Max(0, target - (_startCount - _remaining));
    }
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
}
