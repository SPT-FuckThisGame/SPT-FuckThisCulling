using System;

namespace FuckThisCulling.Engine;

// Swap-remove set of slot indices. Order is exactly a List<int> with append on Add and "move the tail into the hole, then RemoveAt(last)" on Remove,
// so index loops over At and removal during reverse iteration behave like the per-entry owned/desired/retry index lists this replaces.
// Storage is fixed to the slot capacity: Add, Remove and Contains never allocate.
internal sealed class DenseSlotSet
{
    private int[] _items;
    private int[] _position;
    private int _count;

    internal DenseSlotSet(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _items = new int[capacity];
        _position = new int[capacity];
        Array.Fill(_position, -1);
    }

    internal int Count => _count;

    internal bool Contains(int slot) => (uint)slot < (uint)_position.Length && _position[slot] >= 0;

    internal int At(int position)
    {
        if ((uint)position >= (uint)_count)
            throw new ArgumentOutOfRangeException(nameof(position));
        return _items[position];
    }

    internal bool Add(int slot)
    {
        if (_position[slot] >= 0)
            return false;
        _position[slot] = _count;
        _items[_count++] = slot;
        return true;
    }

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

    internal void Clear()
    {
        for (int i = 0; i < _count; i++)
            _position[_items[i]] = -1;
        _count = 0;
    }

    // Capacity only grows; existing membership and order are kept.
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
