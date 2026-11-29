using System;
using System.Runtime.CompilerServices;

namespace FuckThisCulling.Engine;

/// <summary>
/// Occlusion-proof state of every registered slot: which lanes are desired (proven occluded at least once), waiting for confirmation, or admitted to the
/// hide queue, plus the confirmation FIFO and its clock and the per-kind in-frustum counters. Slots are the registry's slot indices; the table is sized to
/// the sealed capacity by <see cref="Allocate"/> and never stores a reference to the renderer behind a slot.
/// </summary>
/// <remarks>
/// Storage is private and every read returns a value. The engine mutates it at the statement positions the former Entry fields were written at. The
/// admission policy that writes the proof state is <see cref="ConfirmationPolicy"/>. Main thread only.
/// </remarks>
internal sealed class CandidateTable
{
    /// <summary>The <see cref="LastState"/> of a slot that has no recorded lane state: never classified, or invalidated since.</summary>
    internal const byte NoState = 255;

    /// <summary>One record per slot so a lane's proof state shares a cache line, as the Entry fields it replaces did.</summary>
    private struct Proof
    {
        /// <summary>The slot is proven occluded at least once and is a member of the desired list.</summary>
        internal bool desired;

        /// <summary>The slot waits in the confirmation FIFO and is a member of the waiting list.</summary>
        internal bool waiting;

        /// <summary>The slot passed confirmation and was admitted to the hide queue.</summary>
        internal bool admitted;

        /// <summary>The last raw lane state the classifier saw for the slot, or <see cref="NoState"/>.</summary>
        internal byte lastState;

        /// <summary>Accepted occluded samples counted toward the confirmation requirement.</summary>
        internal int occludedSamples;

        /// <summary>The frame the current proof started, or -1 when none; the census reports the proof age from it.</summary>
        internal int censusProofStartFrame;

        /// <summary>The capture session the proof start was stamped under; 0 when unstamped (never a capture id).</summary>
        internal int metricProofSession;

        /// <summary>The capture frame the proof start was stamped at.</summary>
        internal int metricProofFrame;

        /// <summary>The <see cref="ConfirmationClock"/> value at which the waiting slot matures.</summary>
        internal long confirmationDeadline;
    }

    private static Proof Fresh => new() { lastState = NoState, censusProofStartFrame = -1 };

    private Proof[] _proof = [];
    // Insertion order with tail-swap removal: the exact order of the desired/waiting index lists these replace.
    private readonly DenseSlotSet _desiredSlots = new(0);
    private readonly DenseSlotSet _waitingSlots = new(0);
    // Oldest confirmation first. Deadlines are fixed at enqueue as clock + required, so only the head is ever tested for maturity.
    private readonly SlotFifo _confirmation = new(0);
    private readonly int[] _inFrustum = new int[3];
    private long _confirmationClock;

    #region Capacity

    /// <summary>The slot capacity the table is sized to; 0 before <see cref="Allocate"/>.</summary>
    internal int Capacity => _proof.Length;

    /// <summary>Sizes the table to the registry capacity. Capacity only grows; existing state is kept. Called once the registry capacity is known, before any slot is used.</summary>
    /// <param name="capacity">The sealed slot capacity.</param>
    internal void Allocate(int capacity)
    {
        if (capacity <= _proof.Length)
            return;
        int previous = _proof.Length;
        Array.Resize(ref _proof, capacity);
        for (int slot = previous; slot < capacity; slot++)
            _proof[slot] = Fresh;
        _desiredSlots.EnsureCapacity(capacity);
        _waitingSlots.EnsureCapacity(capacity);
        _confirmation.EnsureCapacity(capacity);
    }

    /// <summary>A slot reused by a different renderer starts like a new one: no membership and every scalar at its default.</summary>
    /// <param name="slot">The reused slot.</param>
    internal void ResetSlot(int slot)
    {
        RemoveDesired(slot);
        DequeueWaiting(slot);
        _proof[slot] = Fresh;
    }

    #endregion

    #region Desired

    /// <summary>Whether the slot has been proven occluded at least once and still holds its desired position.</summary>
    /// <param name="slot">A registry slot.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsDesired(int slot) => _proof[slot].desired;

    /// <summary>The number of desired slots.</summary>
    internal int DesiredCount => _desiredSlots.Count;

    /// <summary>The desired slot at a list position, in insertion order with tail-swap removal.</summary>
    /// <param name="position">A position below <see cref="DesiredCount"/>.</param>
    internal int DesiredAt(int position) => _desiredSlots.At(position);

    /// <summary>Marks the slot desired and appends it to the desired list.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <returns>False (and no change) when the slot is already desired.</returns>
    internal bool AddDesired(int slot)
    {
        if (_proof[slot].desired)
            return false;
        _proof[slot].desired = true;
        _desiredSlots.Add(slot);
        return true;
    }

    /// <summary>Clears the desired flag and drops the slot from the desired list.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <returns>False (and no change) when the slot is not desired.</returns>
    internal bool RemoveDesired(int slot)
    {
        if (!_proof[slot].desired)
            return false;
        _desiredSlots.Remove(slot);
        _proof[slot].desired = false;
        return true;
    }

    /// <summary>
    /// Clears the desired flag but keeps the list position. The classification reset clears each flag while the slot still holds its position, because the
    /// held-bit and audit-lane syncs that follow read the flag and the reset visits slots in list order. <see cref="ClearDesired"/> then drops the positions.
    /// </summary>
    /// <param name="slot">A desired slot.</param>
    internal void RevokeDesired(int slot) => _proof[slot].desired = false;

    /// <summary>Clears every desired flag and empties the desired list.</summary>
    internal void ClearDesired()
    {
        for (int position = 0; position < _desiredSlots.Count; position++)
            _proof[_desiredSlots.At(position)].desired = false;
        _desiredSlots.Clear();
    }

    #endregion

    #region Admission

    /// <summary>Whether the slot was admitted to the hide queue.</summary>
    /// <param name="slot">A registry slot.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsAdmitted(int slot) => _proof[slot].admitted;

    /// <summary>Sets the admitted flag.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="admitted">Whether the slot is admitted.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetAdmitted(int slot, bool admitted) => _proof[slot].admitted = admitted;

    /// <summary>The accepted occluded samples counted toward the slot's confirmation requirement.</summary>
    /// <param name="slot">A registry slot.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int OccludedSamples(int slot) => _proof[slot].occludedSamples;

    /// <summary>Sets the slot's occluded-sample count.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="samples">The new count.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetOccludedSamples(int slot, int samples) => _proof[slot].occludedSamples = samples;

    /// <summary>Withdraws the slot's admission and zeroes its occluded-sample count: <see cref="SetAdmitted"/> false and <see cref="SetOccludedSamples"/> 0 in one record access.</summary>
    /// <param name="slot">A registry slot.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ClearAdmission(int slot)
    {
        ref var proof = ref _proof[slot];
        proof.occludedSamples = 0;
        proof.admitted = false;
    }

    /// <summary>The last raw lane state the classifier saw for the slot, or <see cref="NoState"/> when none is recorded.</summary>
    /// <param name="slot">A registry slot.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal byte LastState(int slot) => _proof[slot].lastState;

    /// <summary>Records the last raw lane state seen for the slot.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="state">The raw lane state, or <see cref="NoState"/>.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetLastState(int slot, byte state) => _proof[slot].lastState = state;

    /// <summary>Resets every slot's last state to <see cref="NoState"/>.</summary>
    internal void ResetLastStates()
    {
        for (int slot = 0; slot < _proof.Length; slot++)
            _proof[slot].lastState = NoState;
    }

    /// <summary>The frame the slot's current proof started, or -1 when none; the census reports the proof age from it.</summary>
    /// <param name="slot">A registry slot.</param>
    internal int CensusProofStartFrame(int slot) => _proof[slot].censusProofStartFrame;

    /// <summary>Records the frame the slot's proof started.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="frame">The frame, or -1 for no proof.</param>
    internal void SetCensusProofStartFrame(int slot, int frame) => _proof[slot].censusProofStartFrame = frame;

    /// <summary>The capture session the slot's proof start was stamped under; 0 when unstamped.</summary>
    /// <param name="slot">A registry slot.</param>
    internal int MetricProofSession(int slot) => _proof[slot].metricProofSession;

    /// <summary>The capture frame the slot's proof start was stamped at.</summary>
    /// <param name="slot">A registry slot.</param>
    internal int MetricProofFrame(int slot) => _proof[slot].metricProofFrame;

    /// <summary>Stamps the capture session and frame the slot's proof started at, for the proof-admission age metric.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="session">The capture session id.</param>
    /// <param name="frame">The capture frame.</param>
    internal void SetMetricProof(int slot, int session, int frame)
    {
        _proof[slot].metricProofSession = session;
        _proof[slot].metricProofFrame = frame;
    }

    #endregion

    #region Waiting and the confirmation FIFO

    /// <summary>Whether the slot waits in the confirmation FIFO.</summary>
    /// <param name="slot">A registry slot.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsWaiting(int slot) => _proof[slot].waiting;

    /// <summary>The number of waiting slots.</summary>
    internal int WaitingCount => _waitingSlots.Count;

    /// <summary>The waiting slot at a list position, in insertion order with tail-swap removal.</summary>
    /// <param name="position">A position below <see cref="WaitingCount"/>.</param>
    internal int WaitingAt(int position) => _waitingSlots.At(position);

    /// <summary>The confirmation clock: the count of completed observations since the last <see cref="ResetConfirmation"/>. Waiting deadlines are values of it.</summary>
    internal long ConfirmationClock => _confirmationClock;

    /// <summary>The oldest waiting slot, or -1 when none waits.</summary>
    internal int ConfirmationHead => _confirmation.Head;

    /// <summary>The newest waiting slot, or -1 when none waits.</summary>
    internal int ConfirmationTail => _confirmation.Tail;

    /// <summary>The <see cref="ConfirmationClock"/> value at which the waiting slot matures; fixed at enqueue.</summary>
    /// <param name="slot">A registry slot.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal long ConfirmationDeadline(int slot) => _proof[slot].confirmationDeadline;

    /// <summary>Advances the confirmation clock by one tick.</summary>
    internal void AdvanceConfirmationClock() => _confirmationClock++;

    /// <summary>Appends the slot to the confirmation FIFO; it waits until <paramref name="required"/> more clock ticks have passed.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <param name="required">The clock ticks to wait; the deadline is the clock plus this value.</param>
    /// <returns>False (and no change) when the slot already waits.</returns>
    internal bool EnqueueWaiting(int slot, int required)
    {
        if (_proof[slot].waiting)
            return false;
        _proof[slot].waiting = true;
        _waitingSlots.Add(slot);
        _proof[slot].confirmationDeadline = _confirmationClock + required;
        _confirmation.Enqueue(slot);
        return true;
    }

    /// <summary>Unlinks the slot from the FIFO and the waiting list and clears its waiting flag.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <returns>False (and no change) when the slot is not waiting.</returns>
    internal bool DequeueWaiting(int slot)
    {
        if (!_proof[slot].waiting)
            return false;
        _confirmation.Remove(slot);
        _waitingSlots.Remove(slot);
        _proof[slot].waiting = false;
        return true;
    }

    /// <summary>Clears the waiting flag but keeps the list position; the same two-step shape as <see cref="RevokeDesired"/>, followed by <see cref="ClearWaiting"/>.</summary>
    /// <param name="slot">A waiting slot.</param>
    internal void RevokeWaiting(int slot) => _proof[slot].waiting = false;

    /// <summary>Clears every waiting flag and empties the waiting list. The FIFO is emptied separately (<see cref="ResetConfirmation"/>).</summary>
    internal void ClearWaiting()
    {
        for (int position = 0; position < _waitingSlots.Count; position++)
            _proof[_waitingSlots.At(position)].waiting = false;
        _waitingSlots.Clear();
    }

    /// <summary>Empties the FIFO and restarts the clock. Waiting membership is cleared separately (<see cref="ClearWaiting"/>).</summary>
    internal void ResetConfirmation()
    {
        _confirmation.Clear();
        _confirmationClock = 0;
    }

    #endregion

    #region Frustum counters

    /// <summary>The number of in-frustum slots of the given kind, as last mirrored from the delta cache.</summary>
    /// <param name="kind">A renderer kind, 0 to 2.</param>
    internal int InFrustumCount(int kind) => _inFrustum[kind];

    /// <summary>Stores the in-frustum count of a kind. The only caller is <see cref="SlotLifecycle.CopyFrustumCounts"/>, which mirrors the delta cache.</summary>
    /// <param name="kind">A renderer kind, 0 to 2.</param>
    /// <param name="count">The count.</param>
    internal void SetInFrustum(int kind, int count) => _inFrustum[kind] = count;

    /// <summary>Zeroes every kind's in-frustum count.</summary>
    internal void ClearInFrustum() => Array.Clear(_inFrustum, 0, _inFrustum.Length);

    #endregion
}
