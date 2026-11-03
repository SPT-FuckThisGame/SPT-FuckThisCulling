using System;
using System.Runtime.CompilerServices;
using FuckThisCulling.Diagnostics;

namespace FuckThisCulling.Engine;

/// <summary>
/// Deferred hides: the FIFO of admitted slots waiting for the per-frame hide budget, and the retry set of slots whose hide did not take because something
/// else (another mod, PC) holds the renderer disabled. Slots are the registry's slot indices; the table is sized to the sealed capacity by
/// <see cref="Allocate"/> and never stores a reference to the renderer behind a slot.
/// </summary>
/// <remarks>
/// A queued entry carries the generation and registry version it was admitted under; the pump compares both before it applies anything (rule 3a stamp), and the
/// engine purges the slot from both structures (<c>CancelHide</c>, <c>RemoveRetry</c> on <see cref="HideScheduler"/>) before the slot's version changes.
/// Storage is private and every read returns a value. The engine mutates it at the statement positions the former Entry fields were written at.
/// Main thread only.
/// </remarks>
internal sealed class HideQueue
{
    /// <summary>One record per slot so the enqueue stamp, queue-age metrics and retry throttle share a cache line, as the Entry fields they replace did.</summary>
    private struct Hide
    {
        /// <summary>The slot is in the retry set (its hide did not take because something else holds the renderer disabled).</summary>
        internal bool retry;

        /// <summary>The slot's generation at enqueue; compared by the pump at dequeue.</summary>
        internal int pendingGeneration;

        /// <summary>The slot's registry version at enqueue; compared by the pump at dequeue.</summary>
        internal int pendingVersion;

        /// <summary>The capture session the enqueue was stamped under; 0 when unstamped (never a capture id).</summary>
        internal int metricSession;

        /// <summary>The capture frame the slot was enqueued at.</summary>
        internal int metricEnqueueFrame;

        /// <summary>The unscaled time before which the retry does not re-check the renderer's external state.</summary>
        internal float nextStatusCheck;
    }

    private Hide[] _hide = [];
    // Oldest first. Membership is the slot's pending flag.
    private readonly SlotFifo _pending = new(0);
    // Insertion order with tail-swap removal: the exact order of the retry list this replaces. The retry flag is kept apart from the position so the
    // classification reset can clear flags while every slot still holds its position (RevokeRetry, then ClearRetry).
    private readonly DenseSlotSet _retrySlots = new(0);
    private readonly int[] _alreadyDisabled = new int[3];

    #region Capacity

    /// <summary>The slot capacity the table is sized to; 0 before <see cref="Allocate"/>.</summary>
    internal int Capacity => _hide.Length;

    /// <summary>Sizes the table to the registry capacity. Capacity only grows; existing state is kept. Called once the registry capacity is known, before any slot is used.</summary>
    /// <param name="capacity">The sealed slot capacity.</param>
    internal void Allocate(int capacity)
    {
        if (capacity <= _hide.Length)
            return;
        Array.Resize(ref _hide, capacity);
        _pending.EnsureCapacity(capacity);
        _retrySlots.EnsureCapacity(capacity);
    }

    /// <summary>
    /// A slot reused by a different renderer starts like a new one: not queued, not retrying and every scalar at its default. The engine purges both
    /// structures through <c>CancelHide</c>/<c>RemoveRetry</c> before a slot retires, so this only drops stale membership; the per-kind counter is
    /// <see cref="RemoveRetry"/>'s.
    /// </summary>
    /// <param name="slot">The reused slot.</param>
    internal void ResetSlot(int slot)
    {
        _pending.Remove(slot);
        if (_hide[slot].retry)
            _retrySlots.Remove(slot);
        _hide[slot] = default;
    }

    #endregion

    #region Pending hides

    /// <summary>Whether the slot is queued.</summary>
    /// <param name="slot">A registry slot.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsPending(int slot) => _pending.Contains(slot);

    /// <summary>The number of queued slots.</summary>
    internal int PendingCount => _pending.Count;

    /// <summary>The oldest queued slot, or -1 when none is queued.</summary>
    internal int PendingHead => _pending.Head;

    /// <summary>The newest queued slot, or -1 when none is queued.</summary>
    internal int PendingTail => _pending.Tail;

    /// <summary>The queue neighbour after a queued slot (towards the tail), or -1 at the end.</summary>
    /// <param name="slot">A queued slot.</param>
    internal int PendingNext(int slot) => _pending.Next(slot);

    /// <summary>The queue neighbour before a queued slot (towards the head), or -1 at the end.</summary>
    /// <param name="slot">A queued slot.</param>
    internal int PendingPrevious(int slot) => _pending.Previous(slot);

    /// <summary>The generation the slot was queued under.</summary>
    /// <param name="slot">A queued slot.</param>
    internal int PendingGeneration(int slot) => _hide[slot].pendingGeneration;

    /// <summary>The registry version the slot was queued under.</summary>
    /// <param name="slot">A queued slot.</param>
    internal int PendingVersion(int slot) => _hide[slot].pendingVersion;

    /// <summary>Appends the slot with the stamp the pump checks at dequeue.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="generation">The slot's generation at admission.</param>
    /// <param name="version">The slot's registry version at admission.</param>
    /// <returns>False (and no change) when the slot is already queued.</returns>
    internal bool EnqueuePending(int slot, int generation, int version)
    {
        if (_pending.Contains(slot))
            return false;
        _hide[slot].pendingGeneration = generation;
        _hide[slot].pendingVersion = version;
        _pending.Enqueue(slot);
        return true;
    }

    /// <summary>Unlinks the slot from anywhere in the queue.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <returns>False (and no change) when the slot is not queued.</returns>
    internal bool RemovePending(int slot) => _pending.Remove(slot);

    #endregion

    #region Queue-age metrics

    /// <summary>The capture session the slot's enqueue was stamped under; 0 when unstamped.</summary>
    /// <param name="slot">A registry slot.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int MetricSession(int slot) => _hide[slot].metricSession;

    /// <summary>The capture frame the slot was enqueued at.</summary>
    /// <param name="slot">A registry slot.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int MetricEnqueueFrame(int slot) => _hide[slot].metricEnqueueFrame;

    /// <summary>Stamps the capture session and frame the slot was enqueued at, for the queue-age metrics.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="session">The capture session id.</param>
    /// <param name="frame">The capture frame.</param>
    internal void SetMetricEnqueue(int slot, int session, int frame)
    {
        _hide[slot].metricSession = session;
        _hide[slot].metricEnqueueFrame = frame;
    }

    /// <summary>Session 0 is never a capture id: the queue age of this slot reads as unknown.</summary>
    /// <param name="slot">A registry slot.</param>
    internal void ClearMetricSession(int slot) => _hide[slot].metricSession = 0;

    /// <summary>
    /// Reports the slot's queue age to the active capture: the admission age when the pump dequeues it, the application age when the hide took effect.
    /// A slot without a stamp of the capture's session reports "age unknown". Does nothing when no capture is active.
    /// </summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="applied">True for the application age, false for the admission age.</param>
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

    #endregion

    #region External-disable retries

    /// <summary>Whether the slot is in the retry set.</summary>
    /// <param name="slot">A registry slot.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsRetry(int slot) => _hide[slot].retry;

    /// <summary>The number of retrying slots.</summary>
    internal int RetryCount => _retrySlots.Count;

    /// <summary>The retrying slot at a list position, in insertion order with tail-swap removal.</summary>
    /// <param name="position">A position below <see cref="RetryCount"/>.</param>
    internal int RetryAt(int position) => _retrySlots.At(position);

    /// <summary>The unscaled time before which the slot's retry does not re-check the renderer's external state.</summary>
    /// <param name="slot">A registry slot.</param>
    internal float NextStatusCheck(int slot) => _hide[slot].nextStatusCheck;

    /// <summary>Sets the unscaled time of the slot's next retry status check.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="time">The unscaled time.</param>
    internal void SetNextStatusCheck(int slot, float time) => _hide[slot].nextStatusCheck = time;

    /// <summary>The number of retrying slots of the given kind: slots the engine tried to hide while something else held them disabled.</summary>
    /// <param name="kind">A renderer kind, 0 to 2.</param>
    internal int AlreadyDisabledCount(int kind) => _alreadyDisabled[kind];

    /// <summary>Adds the slot to the retry set and counts it under its kind. The caller stamps the first status check (<see cref="SetNextStatusCheck"/>).</summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="kind">The slot's renderer kind, 0 to 2.</param>
    /// <returns>False (and no change) when the slot already retries.</returns>
    internal bool AddRetry(int slot, int kind)
    {
        if (_hide[slot].retry)
            return false;
        _hide[slot].retry = true;
        _retrySlots.Add(slot);
        _alreadyDisabled[kind]++;
        return true;
    }

    /// <summary>Removes the slot from the retry set and uncounts it from its kind.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="kind">The slot's renderer kind, the one passed to <see cref="AddRetry"/>.</param>
    /// <returns>False (and no change) when the slot is not retrying.</returns>
    internal bool RemoveRetry(int slot, int kind)
    {
        if (!_hide[slot].retry)
            return false;
        _retrySlots.Remove(slot);
        _hide[slot].retry = false;
        _alreadyDisabled[kind]--;
        return true;
    }

    /// <summary>
    /// Clears the retry flag but keeps the list position. The classification reset clears each flag while the slot still holds its position, because the
    /// audit-lane sync that follows reads the flag and the reset visits slots in list order. <see cref="ClearRetry"/> then drops the positions and the
    /// per-kind counters.
    /// </summary>
    /// <param name="slot">A retrying slot.</param>
    internal void RevokeRetry(int slot) => _hide[slot].retry = false;

    /// <summary>Clears every retry flag, empties the retry set and zeroes the per-kind counters.</summary>
    internal void ClearRetry()
    {
        for (int position = 0; position < _retrySlots.Count; position++)
            _hide[_retrySlots.At(position)].retry = false;
        _retrySlots.Clear();
        Array.Clear(_alreadyDisabled, 0, _alreadyDisabled.Length);
    }

    #endregion
}
