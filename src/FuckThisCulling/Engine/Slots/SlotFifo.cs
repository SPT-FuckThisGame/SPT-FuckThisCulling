using System;

namespace FuckThisCulling.Engine;

/// <summary>
/// An intrusive doubly linked FIFO of slot indices: the head is the oldest, <see cref="Enqueue"/> appends at the tail, <see cref="Remove"/> unlinks from
/// anywhere. Nothing here allocates after construction or growth.
/// </summary>
/// <remarks>
/// Same link maintenance as the pending-hide queue (previous/next = -1 when unlinked, head/tail/count). A slot is a member exactly when it has
/// a predecessor or is the head, so no separate membership flag is stored. Not thread-safe; the engine uses it on the main thread.
/// </remarks>
internal sealed class SlotFifo
{
    private int[] _previous;
    private int[] _next;
    private int _head = -1;
    private int _tail = -1;
    private int _count;

    /// <summary>Creates an empty FIFO for slots below the capacity.</summary>
    /// <param name="capacity">The slot capacity; <see cref="EnsureCapacity"/> grows it.</param>
    internal SlotFifo(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _previous = new int[capacity];
        _next = new int[capacity];
        Array.Fill(_previous, -1);
        Array.Fill(_next, -1);
    }

    /// <summary>The number of members.</summary>
    internal int Count => _count;

    /// <summary>The oldest slot, or -1 when empty.</summary>
    internal int Head => _head;

    /// <summary>The newest slot, or -1 when empty.</summary>
    internal int Tail => _tail;

    /// <summary>Whether the slot is a member. False for a slot outside the capacity.</summary>
    /// <param name="slot">A registry slot.</param>
    internal bool Contains(int slot) => (uint)slot < (uint)_previous.Length && (_previous[slot] >= 0 || _head == slot);

    /// <summary>The slot's neighbour towards the head: -1 for the head. Defined for member slots only.</summary>
    /// <param name="slot">A member slot.</param>
    internal int Previous(int slot) => _previous[slot];

    /// <summary>The slot's neighbour towards the tail: -1 for the tail. Defined for member slots only.</summary>
    /// <param name="slot">A member slot.</param>
    internal int Next(int slot) => _next[slot];

    /// <summary>Appends the slot at the tail. A slot outside the capacity throws <see cref="IndexOutOfRangeException"/>.</summary>
    /// <param name="slot">A registry slot below the capacity.</param>
    /// <returns>False when the slot was already a member.</returns>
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

    /// <summary>Unlinks the slot from anywhere in the FIFO.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <returns>False when the slot was not a member.</returns>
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

    /// <summary>Removes the oldest slot.</summary>
    /// <param name="slot">The removed slot, or -1 when the FIFO is empty.</param>
    /// <returns>Whether a slot was removed.</returns>
    internal bool TryDequeue(out int slot)
    {
        slot = _head;
        if (slot < 0)
            return false;
        Remove(slot);
        return true;
    }

    /// <summary>Removes every member, oldest first.</summary>
    internal void Clear()
    {
        while (_head >= 0)
            Remove(_head);
    }

    /// <summary>Grows the capacity. Capacity only grows; existing membership and order are kept.</summary>
    /// <param name="capacity">The slot capacity; a smaller or equal value does nothing.</param>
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
