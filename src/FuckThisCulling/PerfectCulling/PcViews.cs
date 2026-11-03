using System.Collections;
using System.Collections.Generic;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// Read-only windows over collections an owner keeps private. A view is a value that wraps the live collection: reads and <c>foreach</c>
/// (through the collection's own struct enumerator) allocate nothing and there is no way to add or remove through it. Only the owner mutates.
/// </summary>
internal static class PcViews
{
    /// <summary>Read-only window over a <see cref="HashSet{T}"/>.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    internal readonly struct SetView<T> : IEnumerable<T>
    {
        private readonly HashSet<T> _set;

        /// <summary>Wraps the owner's set.</summary>
        /// <param name="set">The live set; never null.</param>
        internal SetView(HashSet<T> set) => _set = set;

        /// <summary>The number of elements.</summary>
        internal int Count => _set.Count;

        /// <summary>Whether the set holds the element.</summary>
        /// <param name="item">The element.</param>
        internal bool Contains(T item) => _set.Contains(item);

        /// <summary>The set's own struct enumerator, so <c>foreach</c> allocates nothing.</summary>
        public HashSet<T>.Enumerator GetEnumerator() => _set.GetEnumerator();

        IEnumerator<T> IEnumerable<T>.GetEnumerator() => _set.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => _set.GetEnumerator();
    }

    /// <summary>Read-only window over a <see cref="List{T}"/>.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    internal readonly struct ListView<T> : IEnumerable<T>
    {
        private readonly List<T> _list;

        /// <summary>Wraps the owner's list.</summary>
        /// <param name="list">The live list; never null.</param>
        internal ListView(List<T> list) => _list = list;

        /// <summary>The number of elements.</summary>
        internal int Count => _list.Count;

        /// <summary>The list's own struct enumerator, so <c>foreach</c> allocates nothing.</summary>
        public List<T>.Enumerator GetEnumerator() => _list.GetEnumerator();

        IEnumerator<T> IEnumerable<T>.GetEnumerator() => _list.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => _list.GetEnumerator();
    }

    /// <summary>Read-only window over a <see cref="Dictionary{TKey, TValue}"/>.</summary>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
    internal readonly struct MapView<TKey, TValue> : IEnumerable<KeyValuePair<TKey, TValue>>
    {
        private readonly Dictionary<TKey, TValue> _map;

        /// <summary>Wraps the owner's dictionary.</summary>
        /// <param name="map">The live dictionary; never null.</param>
        internal MapView(Dictionary<TKey, TValue> map) => _map = map;

        /// <summary>The number of entries.</summary>
        internal int Count => _map.Count;

        /// <summary>Whether the dictionary holds the key.</summary>
        /// <param name="key">The key.</param>
        internal bool ContainsKey(TKey key) => _map.ContainsKey(key);

        /// <summary>Reads the value of a key.</summary>
        /// <param name="key">The key.</param>
        /// <param name="value">The value, or default when absent.</param>
        /// <returns>True when the key is present.</returns>
        internal bool TryGetValue(TKey key, out TValue value) => _map.TryGetValue(key, out value);

        /// <summary>The value of a key; throws <see cref="KeyNotFoundException"/> when absent, like the dictionary.</summary>
        /// <param name="key">The key.</param>
        internal TValue this[TKey key] => _map[key];

        /// <summary>The dictionary's own struct enumerator, so <c>foreach</c> allocates nothing.</summary>
        public Dictionary<TKey, TValue>.Enumerator GetEnumerator() => _map.GetEnumerator();

        IEnumerator<KeyValuePair<TKey, TValue>> IEnumerable<KeyValuePair<TKey, TValue>>.GetEnumerator() => _map.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => _map.GetEnumerator();
    }
}
