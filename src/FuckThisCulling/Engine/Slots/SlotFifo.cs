using System;

namespace FuckThisCulling.Engine;

// Intrusive doubly linked FIFO of slot indices: head is the oldest, Enqueue appends at the tail, Remove unlinks from anywhere.
// Same link maintenance as the pending-hide queue (previous/next = -1 when unlinked, head/tail/count). A slot is a member exactly when it has
// a predecessor or is the head, so no separate membership flag is stored. Nothing here allocates after construction or growth.
internal sealed class SlotFifo
{
    private int[] _previous;
    private int[] _next;
    private int _head = -1;
    private int _tail = -1;
    private int _count;

    internal SlotFifo(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _previous = new int[capacity];
        _next = new int[capacity];
        Array.Fill(_previous, -1);
        Array.Fill(_next, -1);
    }

    internal int Count => _count;

    // Oldest slot, or -1 when empty.
    internal int Head => _head;

    // Newest slot, or -1 when empty.
    internal int Tail => _tail;

    internal bool Contains(int slot) => (uint)slot < (uint)_previous.Length && (_previous[slot] >= 0 || _head == slot);

    // Neighbours of a member slot: Previous is -1 for the head, Next is -1 for the tail.
    internal int Previous(int slot) => _previous[slot];

    internal int Next(int slot) => _next[slot];

    internal bool Enqueue(int slot)
    {
        if (Contains(slot))
            return false;
        _previous[slot] = _tail;
        _next[slot] = -1;
        if (_tail >= 0)
            _next[_tail] = slot;
        else
            _head = slot;
        _tail = slot;
        _count++;
        return true;
    }

    internal bool Remove(int slot)
    {
        if (!Contains(slot))
            return false;
        int previous = _previous[slot];
        int next = _next[slot];
        if (previous >= 0)
            _next[previous] = next;
        else
            _head = next;
        if (next >= 0)
            _previous[next] = previous;
        else
            _tail = previous;
        _previous[slot] = _next[slot] = -1;
        _count--;
        return true;
    }

    internal bool TryDequeue(out int slot)
    {
        slot = _head;
        if (slot < 0)
            return false;
        Remove(slot);
        return true;
    }

    internal void Clear()
    {
        while (_head >= 0)
            Remove(_head);
    }

    // Capacity only grows; existing membership and order are kept.
    internal void EnsureCapacity(int capacity)
    {
        if (capacity <= _previous.Length)
            return;
        int previous = _previous.Length;
        Array.Resize(ref _previous, capacity);
        Array.Resize(ref _next, capacity);
        Array.Fill(_previous, -1, previous, capacity - previous);
        Array.Fill(_next, -1, previous, capacity - previous);
    }
}
