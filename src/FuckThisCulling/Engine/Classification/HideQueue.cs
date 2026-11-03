using System;
using System.Runtime.CompilerServices;
using FuckThisCulling.Diagnostics;

namespace FuckThisCulling.Engine;

// Deferred hides: the FIFO of admitted slots waiting for the per-frame hide budget, and the retry set of slots whose hide did not take because something
// else (another mod, PC) holds the renderer disabled. Slots are the registry's slot indices; the table is sized to the sealed capacity by Allocate and
// never stores a reference to the renderer behind a slot.
// A queued entry carries the generation and registry version it was admitted under; the pump compares both before it applies anything (rule 3a stamp), and the
// engine purges the slot from both structures (CancelHide, RemoveRetry) before the slot's version changes.
// Storage is private and every read returns a value. The engine mutates it at the statement positions the former Entry fields were written at.
internal sealed class HideQueue
{
    // One record per slot so the enqueue stamp, queue-age metrics and retry throttle share a cache line, as the Entry fields they replace did.
    private struct Hide
    {
        internal bool retry;
        internal int pendingGeneration;
        internal int pendingVersion;
        internal int metricSession;
        internal int metricEnqueueFrame;
        internal float nextStatusCheck;
    }

    private Hide[] _hide = Array.Empty<Hide>();
    // Oldest first. Membership is the slot's pending flag.
    private readonly SlotFifo _pending = new SlotFifo(0);
    // Insertion order with tail-swap removal: the exact order of the retry list this replaces. The retry flag is kept apart from the position so the
    // classification reset can clear flags while every slot still holds its position (RevokeRetry, then ClearRetry).
    private readonly DenseSlotSet _retrySlots = new DenseSlotSet(0);
    private readonly int[] _alreadyDisabled = new int[3];

    internal int Capacity => _hide.Length;

    // Capacity only grows; existing state is kept. Called once the registry capacity is known, before any slot is used.
    internal void Allocate(int capacity)
    {
        if (capacity <= _hide.Length)
            return;
        Array.Resize(ref _hide, capacity);
        _pending.EnsureCapacity(capacity);
        _retrySlots.EnsureCapacity(capacity);
    }

    // A slot reused by a different renderer starts like a new one: not queued, not retrying and every scalar at its default. The engine purges both
    // structures through CancelHide/RemoveRetry before a slot retires, so this only drops stale membership; the per-kind counter is RemoveRetry's.
    internal void ResetSlot(int slot)
    {
        _pending.Remove(slot);
        if (_hide[slot].retry)
            _retrySlots.Remove(slot);
        _hide[slot] = default;
    }

    // ---- Pending hides ----------------------------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsPending(int slot) => _pending.Contains(slot);
    internal int PendingCount => _pending.Count;
    // Oldest queued slot, or -1 when none is queued.
    internal int PendingHead => _pending.Head;
    // Newest queued slot, or -1 when none is queued.
    internal int PendingTail => _pending.Tail;
    // Queue neighbours of a queued slot, or -1 at the ends.
    internal int PendingNext(int slot) => _pending.Next(slot);
    internal int PendingPrevious(int slot) => _pending.Previous(slot);
    internal int PendingGeneration(int slot) => _hide[slot].pendingGeneration;
    internal int PendingVersion(int slot) => _hide[slot].pendingVersion;

    // Appends the slot with the stamp the pump checks at dequeue. False (and no change) when it is already queued.
    internal bool EnqueuePending(int slot, int generation, int version)
    {
        if (_pending.Contains(slot))
            return false;
        _hide[slot].pendingGeneration = generation;
        _hide[slot].pendingVersion = version;
        _pending.Enqueue(slot);
        return true;
    }

    // Unlinks the slot from anywhere in the queue. False (and no change) when it is not queued.
    internal bool RemovePending(int slot) => _pending.Remove(slot);

    // ---- Queue-age metrics ------------------------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int MetricSession(int slot) => _hide[slot].metricSession;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int MetricEnqueueFrame(int slot) => _hide[slot].metricEnqueueFrame;

    internal void SetMetricEnqueue(int slot, int session, int frame)
    {
        _hide[slot].metricSession = session;
        _hide[slot].metricEnqueueFrame = frame;
    }

    // Session 0 is never a capture id: the queue age of this slot reads as unknown.
    internal void ClearMetricSession(int slot) => _hide[slot].metricSession = 0;

    // Reports the slot's queue age to the active capture: the admission age when the pump dequeues it, the application age when the hide took effect.
    // A slot without a stamp of the capture's session reports "age unknown".
    internal void RecordQueueAge(int slot, bool applied)
    {
        var m = RuntimeMeasurement.Active;
        if (m == null)
            return;
        if (_hide[slot].metricSession != m.Id)
        {
            m.Add(RuntimeMetrics.Counter.QueueAgeUnknown);
            return;
        }
        m.Add(applied ? RuntimeMetrics.Counter.QueueApplicationAgeFrames : RuntimeMetrics.Counter.QueueAdmissionAgeFrames, m.CurrentFrame - _hide[slot].metricEnqueueFrame);
        m.Add(applied ? RuntimeMetrics.Counter.QueueApplicationAgeSamples : RuntimeMetrics.Counter.QueueAdmissionAgeSamples);
    }

    // ---- External-disable retries -----------------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsRetry(int slot) => _hide[slot].retry;
    internal int RetryCount => _retrySlots.Count;
    internal int RetryAt(int position) => _retrySlots.At(position);
    internal float NextStatusCheck(int slot) => _hide[slot].nextStatusCheck;
    internal void SetNextStatusCheck(int slot, float time) => _hide[slot].nextStatusCheck = time;
    // Slots of the given kind the engine tried to hide while something else held them disabled.
    internal int AlreadyDisabledCount(int kind) => _alreadyDisabled[kind];

    // False (and no change) when the slot already retries. The caller stamps the first status check (SetNextStatusCheck).
    internal bool AddRetry(int slot, int kind)
    {
        if (_hide[slot].retry)
            return false;
        _hide[slot].retry = true;
        _retrySlots.Add(slot);
        _alreadyDisabled[kind]++;
        return true;
    }

    // False (and no change) when the slot is not retrying.
    internal bool RemoveRetry(int slot, int kind)
    {
        if (!_hide[slot].retry)
            return false;
        _retrySlots.Remove(slot);
        _hide[slot].retry = false;
        _alreadyDisabled[kind]--;
        return true;
    }

    // The classification reset clears each flag while the slot still holds its position, because the audit-lane sync that follows reads the flag and the
    // reset visits slots in list order. ClearRetry then drops the positions and the per-kind counters.
    internal void RevokeRetry(int slot) => _hide[slot].retry = false;

    internal void ClearRetry()
    {
        for (int position = 0; position < _retrySlots.Count; position++)
            _hide[_retrySlots.At(position)].retry = false;
        _retrySlots.Clear();
        Array.Clear(_alreadyDisabled, 0, _alreadyDisabled.Length);
    }
}
