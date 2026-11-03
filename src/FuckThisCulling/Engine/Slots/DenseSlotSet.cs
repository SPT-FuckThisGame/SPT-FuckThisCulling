using System;

namespace FuckThisCulling.Engine;

/// <summary>
/// A swap-remove set of slot indices with insertion-ordered iteration. Storage is fixed to the slot capacity: <see cref="Add"/>, <see cref="Remove"/> and
/// <see cref="Contains"/> never allocate.
/// </summary>
/// <remarks>
/// Order is exactly a <c>List&lt;int&gt;</c> with append on <see cref="Add"/> and "move the tail into the hole, then RemoveAt(last)" on <see cref="Remove"/>,
/// so index loops over <see cref="At"/> and removal during reverse iteration behave like the per-entry owned/desired/retry index lists this replaces.
/// Not thread-safe; the engine uses it on the main thread.
/// </remarks>
internal sealed class DenseSlotSet
{
    private int[] _items;
    private int[] _position;
    private int _count;

    /// <summary>Creates an empty set for slots below the capacity.</summary>
    /// <param name="capacity">The slot capacity; <see cref="EnsureCapacity"/> grows it.</param>
    internal DenseSlotSet(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _items = new int[capacity];
        _position = new int[capacity];
        Array.Fill(_position, -1);
    }

    /// <summary>The number of members.</summary>
    internal int Count => _count;

    /// <summary>Whether the slot is a member. False for a slot outside the capacity.</summary>
    /// <param name="slot">A registry slot.</param>
    internal bool Contains(int slot) => (uint)slot < (uint)_position.Length && _position[slot] >= 0;

    /// <summary>The member at a position of the insertion-ordered list. Removal moves the tail member into the removed member's position.</summary>
    /// <param name="position">A position below <see cref="Count"/>.</param>
    internal int At(int position)
    {
        if ((uint)position >= (uint)_count)
            throw new ArgumentOutOfRangeException(nameof(position));
        return _items[position];
    }

    /// <summary>Appends the slot. A slot outside the capacity throws <see cref="IndexOutOfRangeException"/>.</summary>
    /// <param name="slot">A registry slot below the capacity.</param>
    /// <returns>False when the slot was already a member.</returns>
    internal bool Add(int slot)
    {
        if (_position[slot] >= 0)
            return false;
        _position[slot] = _count;
        _items[_count++] = slot;
        return true;
    }

    /// <summary>Removes the slot by moving the tail member into its position.</summary>
    /// <param name="slot">A registry slot.</param>
    /// <returns>False when the slot was not a member or lies outside the capacity.</returns>
    internal bool Remove(int slot)
    {
        if ((uint)slot >= (uint)_position.Length)
            return false;
        int position = _position[slot];
        if (position < 0)
            return false;
        int last = --_count;
        int tail = _items[last];
        _items[position] = tail;
        _position[tail] = position;
        _position[slot] = -1;
        return true;
    }

    /// <summary>Removes every member. The capacity is kept.</summary>
    internal void Clear()
    {
        for (int i = 0; i < _count; i++)
            _position[_items[i]] = -1;
        _count = 0;
    }

    /// <summary>Grows the capacity. Capacity only grows; existing membership and order are kept.</summary>
    /// <param name="capacity">The slot capacity; a smaller or equal value does nothing.</param>
    internal void EnsureCapacity(int capacity)
    {
        if (capacity <= _position.Length)
            return;
        int previous = _position.Length;
        Array.Resize(ref _items, capacity);
        Array.Resize(ref _position, capacity);
        Array.Fill(_position, -1, previous, capacity - previous);
    }
}
