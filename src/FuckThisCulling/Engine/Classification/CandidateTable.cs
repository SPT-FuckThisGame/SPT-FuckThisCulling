using System;
using System.Runtime.CompilerServices;

namespace FuckThisCulling.Engine;

// Occlusion-proof state of every registered slot: which lanes are desired (proven occluded at least once), waiting for confirmation, or admitted to the
// hide queue, plus the confirmation FIFO and its clock and the per-kind in-frustum counters. Slots are the registry's slot indices; the table is sized to
// the sealed capacity by Allocate and never stores a reference to the renderer behind a slot.
// Storage is private and every read returns a value. The engine mutates it at the statement positions the former Entry fields were written at.
internal sealed class CandidateTable
{
    internal const byte NoState = 255;

    // One record per slot so a lane's proof state shares a cache line, as the Entry fields it replaces did.
    private struct Proof
    {
        internal bool desired;
        internal bool waiting;
        internal bool admitted;
        internal byte lastState;
        internal int occludedSamples;
        internal int censusProofStartFrame;
        internal int metricProofSession;
        internal int metricProofFrame;
        internal long confirmationDeadline;
    }

    private static Proof Fresh => new Proof { lastState = NoState, censusProofStartFrame = -1 };

    private Proof[] _proof = Array.Empty<Proof>();
    // Insertion order with tail-swap removal: the exact order of the desired/waiting index lists these replace.
    private readonly DenseSlotSet _desiredSlots = new DenseSlotSet(0);
    private readonly DenseSlotSet _waitingSlots = new DenseSlotSet(0);
    // Oldest confirmation first. Deadlines are fixed at enqueue as clock + required, so only the head is ever tested for maturity.
    private readonly SlotFifo _confirmation = new SlotFifo(0);
    private readonly int[] _inFrustum = new int[3];
    private long _confirmationClock;

    internal int Capacity => _proof.Length;

    // Capacity only grows; existing state is kept. Called once the registry capacity is known, before any slot is used.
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

    // A slot reused by a different renderer starts like a new one: no membership and every scalar at its default.
    internal void ResetSlot(int slot)
    {
        RemoveDesired(slot);
        DequeueWaiting(slot);
        _proof[slot] = Fresh;
    }

    // ---- Desired ----------------------------------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsDesired(int slot) => _proof[slot].desired;
    internal int DesiredCount => _desiredSlots.Count;
    internal int DesiredAt(int position) => _desiredSlots.At(position);

    internal bool AddDesired(int slot)
    {
        if (_proof[slot].desired)
            return false;
        _proof[slot].desired = true;
        _desiredSlots.Add(slot);
        return true;
    }

    internal bool RemoveDesired(int slot)
    {
        if (!_proof[slot].desired)
            return false;
        _desiredSlots.Remove(slot);
        _proof[slot].desired = false;
        return true;
    }

    // The classification reset clears each flag while the slot still holds its position, because the held-bit and audit-lane syncs that follow read the flag and
    // the reset visits slots in list order. ClearDesired then drops the positions.
    internal void RevokeDesired(int slot) => _proof[slot].desired = false;

    internal void ClearDesired()
    {
        for (int position = 0; position < _desiredSlots.Count; position++)
            _proof[_desiredSlots.At(position)].desired = false;
        _desiredSlots.Clear();
    }

    // ---- Admission --------------------------------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsAdmitted(int slot) => _proof[slot].admitted;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetAdmitted(int slot, bool admitted) => _proof[slot].admitted = admitted;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int OccludedSamples(int slot) => _proof[slot].occludedSamples;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetOccludedSamples(int slot, int samples) => _proof[slot].occludedSamples = samples;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal byte LastState(int slot) => _proof[slot].lastState;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetLastState(int slot, byte state) => _proof[slot].lastState = state;

    internal void ResetLastStates()
    {
        for (int slot = 0; slot < _proof.Length; slot++)
            _proof[slot].lastState = NoState;
    }

    internal int CensusProofStartFrame(int slot) => _proof[slot].censusProofStartFrame;
    internal void SetCensusProofStartFrame(int slot, int frame) => _proof[slot].censusProofStartFrame = frame;
    internal int MetricProofSession(int slot) => _proof[slot].metricProofSession;
    internal int MetricProofFrame(int slot) => _proof[slot].metricProofFrame;

    internal void SetMetricProof(int slot, int session, int frame)
    {
        _proof[slot].metricProofSession = session;
        _proof[slot].metricProofFrame = frame;
    }

    // ---- Waiting and the confirmation FIFO --------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsWaiting(int slot) => _proof[slot].waiting;
    internal int WaitingCount => _waitingSlots.Count;
    internal int WaitingAt(int position) => _waitingSlots.At(position);
    internal long ConfirmationClock => _confirmationClock;
    // Oldest waiting slot, or -1 when none waits.
    internal int ConfirmationHead => _confirmation.Head;
    internal int ConfirmationTail => _confirmation.Tail;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal long ConfirmationDeadline(int slot) => _proof[slot].confirmationDeadline;

    internal void AdvanceConfirmationClock() => _confirmationClock++;

    // The slot waits until `required` more clock ticks have passed.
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

    internal bool DequeueWaiting(int slot)
    {
        if (!_proof[slot].waiting)
            return false;
        _confirmation.Remove(slot);
        _waitingSlots.Remove(slot);
        _proof[slot].waiting = false;
        return true;
    }

    // Same two-step shape as the desired reset: flags first while the positions stay, then the positions.
    internal void RevokeWaiting(int slot) => _proof[slot].waiting = false;

    internal void ClearWaiting()
    {
        for (int position = 0; position < _waitingSlots.Count; position++)
            _proof[_waitingSlots.At(position)].waiting = false;
        _waitingSlots.Clear();
    }

    // Empties the FIFO and restarts the clock. Waiting membership is cleared separately (ClearWaiting).
    internal void ResetConfirmation()
    {
        _confirmation.Clear();
        _confirmationClock = 0;
    }

    // ---- Frustum counters -------------------------------------------------------------------------------------------------------

    internal int InFrustumCount(int kind) => _inFrustum[kind];
    // The only caller is SlotLifecycle.CopyFrustumCounts, which mirrors the delta cache.
    internal void SetInFrustum(int kind, int count) => _inFrustum[kind] = count;
    internal void ClearInFrustum() => Array.Clear(_inFrustum, 0, _inFrustum.Length);
}
