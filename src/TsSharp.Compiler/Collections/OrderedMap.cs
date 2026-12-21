// Ported from TypeScript v7.1.2: tsc/internal/collections/ordered_map.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TsSharp.Collections;

/// <summary>Go: <c>collections.MapEntry[K, V]</c>.</summary>
public record struct MapEntry<K, V>(K Key, V Value);

/// <summary>
/// An insertion-ordered map (Go: <c>collections.OrderedMap[K, V]</c>). Same representation as Go — a key list plus
/// a hash map — so iteration order is identical to tsgo's, including after deletions (deleting preserves the order
/// of the remaining keys; re-adding a deleted key appends it) and when entries are added during iteration (the
/// enumerators index the key list by position and re-read its length every step, like Go's <c>for i := 0; i &lt;
/// len(m.keys); i++</c> loops).
/// <para>
/// Go methods that accept a nil receiver (<c>Keys</c>, <c>Values</c>, <c>Entries</c>, <c>Size</c>, <c>Clone</c>,
/// <c>EqualFunc</c>) are extension methods in <see cref="OrderedMapExtensions"/> so they can be called on a
/// <c>null</c> reference exactly like Go code calls them on a nil pointer.
/// </para>
/// JSON marshalling (<c>MarshalJSONTo</c>/<c>UnmarshalJSONFrom</c>) is not ported here; it belongs with the json
/// port.
/// </summary>
public sealed class OrderedMap<K, V> where K : notnull
{
    internal List<K> _keys;
    internal Dictionary<K, V>? _mp;

    /// <summary>Equivalent to Go's zero value <c>OrderedMap[K, V]{}</c>: empty, allocates on first <see cref="Set"/>.</summary>
    public OrderedMap()
    {
        _keys = [];
    }

    /// <summary>Go: <c>NewOrderedMapWithSizeHint</c>.</summary>
    public OrderedMap(int hint)
    {
        _keys = new List<K>(hint);
        _mp = new Dictionary<K, V>(hint);
    }

    internal OrderedMap(List<K> keys, Dictionary<K, V>? mp)
    {
        _keys = keys;
        _mp = mp;
    }

    /// <summary>Sets a key-value pair in the map. A new key is appended to the iteration order.</summary>
    public void Set(K key, V value)
    {
        _mp ??= new Dictionary<K, V>();
        ref V? slot = ref CollectionsMarshal.GetValueRefOrAddDefault(_mp, key, out bool exists);
        if (!exists)
        {
            _keys.Add(key);
        }
        slot = value;
    }

    /// <summary>Retrieves a value from the map.</summary>
    public (V value, bool ok) Get(K key)
    {
        if (_mp is not null && _mp.TryGetValue(key, out V? v))
        {
            return (v, true);
        }
        return (default!, false);
    }

    /// <summary>C# convenience for <see cref="Get"/>.</summary>
    public bool TryGetValue(K key, out V value)
    {
        if (_mp is not null && _mp.TryGetValue(key, out V? v))
        {
            value = v;
            return true;
        }
        value = default!;
        return false;
    }

    /// <summary>Retrieves a value from the map, or the zero value of <typeparamref name="V"/> if absent.</summary>
    public V GetOrZero(K key)
    {
        if (_mp is not null && _mp.TryGetValue(key, out V? v))
        {
            return v;
        }
        return default!;
    }

    /// <summary>Retrieves the key-value pair at the specified index (in iteration order).</summary>
    public (K key, V value, bool ok) EntryAt(int index)
    {
        if (index < 0 || index >= _keys.Count)
        {
            return (default!, default!, false);
        }
        K key = _keys[index];
        V value = _mp![key];
        return (key, value, true);
    }

    /// <summary>Returns true if the map contains the key.</summary>
    public bool Has(K key) => _mp is not null && _mp.ContainsKey(key);

    /// <summary>Removes a key-value pair from the map, preserving the order of the remaining keys.</summary>
    public (V value, bool ok) Delete(K key)
    {
        if (_mp is null || !_mp.Remove(key, out V? v))
        {
            return (default!, false);
        }

        // Avoid scanning the keys when removing entries from the end.
        int last = _keys.Count - 1;
        if (EqualityComparer<K>.Default.Equals(_keys[last], key))
        {
            _keys.RemoveAt(last);
            return (v, true);
        }

        // Go: slices.Index + (re-slice for i == 0 | slices.Delete). Both preserve the order of the others.
        int i = _keys.IndexOf(key);
        _keys.RemoveAt(i);
        return (v, true);
    }

    /// <summary>Removes all key-value pairs; the allocated space is reused.</summary>
    public void Clear()
    {
        _keys.Clear();
        _mp?.Clear();
    }

    /// <summary>The number of entries (for a possibly-null map use the <c>Size()</c> extension).</summary>
    public int Count => _keys.Count;

    /// <summary>The keys in iteration order, as a span (do not mutate the map while holding it).</summary>
    public ReadOnlySpan<K> KeysSpan => CollectionsMarshal.AsSpan(_keys);

    internal OrderedMap<K, V> CloneInternal() =>
        new(new List<K>(_keys), _mp is null ? null : new Dictionary<K, V>(_mp, _mp.Comparer));

    // ---- enumerables (struct-based, allocation-free) ---------------------------------------------------------

    /// <summary>Go: <c>iter.Seq[K]</c> returned by <c>Keys()</c>.</summary>
    public readonly struct KeyEnumerable(OrderedMap<K, V>? map)
    {
        public KeyEnumerator GetEnumerator() => new(map);
    }

    public struct KeyEnumerator(OrderedMap<K, V>? map)
    {
        private int _index = -1;

        public bool MoveNext() => map is not null && ++_index < map._keys.Count;

        public readonly K Current => map!._keys[_index];
    }

    /// <summary>Go: <c>iter.Seq[V]</c> returned by <c>Values()</c>.</summary>
    public readonly struct ValueEnumerable(OrderedMap<K, V>? map)
    {
        public ValueEnumerator GetEnumerator() => new(map);
    }

    public struct ValueEnumerator(OrderedMap<K, V>? map)
    {
        private int _index = -1;

        public bool MoveNext() => map is not null && ++_index < map._keys.Count;

        public readonly V Current => map!._mp![map._keys[_index]];
    }

    /// <summary>Go: <c>iter.Seq2[K, V]</c> returned by <c>Entries()</c>; elements deconstruct to <c>(key, value)</c>.</summary>
    public readonly struct EntryEnumerable(OrderedMap<K, V>? map)
    {
        public EntryEnumerator GetEnumerator() => new(map);
    }

    public struct EntryEnumerator(OrderedMap<K, V>? map)
    {
        private int _index = -1;

        public bool MoveNext() => map is not null && ++_index < map._keys.Count;

        public readonly KeyValuePair<K, V> Current
        {
            get
            {
                K key = map!._keys[_index];
                return new KeyValuePair<K, V>(key, map._mp![key]);
            }
        }
    }
}

/// <summary>Nil-receiver-safe <see cref="OrderedMap{K, V}"/> methods (Go methods that check <c>m == nil</c>).</summary>
public static class OrderedMapExtensions
{
    /// <summary>Returns the keys in insertion order. Entries added during iteration are enumerated too.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static OrderedMap<K, V>.KeyEnumerable Keys<K, V>(this OrderedMap<K, V>? m) where K : notnull => new(m);

    /// <summary>Returns the values in insertion order.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static OrderedMap<K, V>.ValueEnumerable Values<K, V>(this OrderedMap<K, V>? m) where K : notnull => new(m);

    /// <summary>Returns the key-value pairs in insertion order.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static OrderedMap<K, V>.EntryEnumerable Entries<K, V>(this OrderedMap<K, V>? m) where K : notnull => new(m);

    /// <summary>The number of key-value pairs (0 for null).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Size<K, V>(this OrderedMap<K, V>? m) where K : notnull => m is null ? 0 : m._keys.Count;

    /// <summary>Returns a shallow copy (null for null).</summary>
    public static OrderedMap<K, V>? Clone<K, V>(this OrderedMap<K, V>? m) where K : notnull => m?.CloneInternal();

    /// <summary>
    /// Compares keys in insertion order and values using <paramref name="equal"/>. A null map differs from a non-null
    /// empty map; backing-storage allocation is ignored.
    /// </summary>
    public static bool EqualFunc<K, V>(this OrderedMap<K, V>? m, OrderedMap<K, V>? other, Func<V, V, bool> equal) where K : notnull
    {
        if (ReferenceEquals(m, other))
        {
            return true;
        }
        if (m is null || other is null)
        {
            return false;
        }
        if (!CollectionsMarshal.AsSpan(m._keys).SequenceEqual(CollectionsMarshal.AsSpan(other._keys)))
        {
            return false;
        }
        // Go: maps.EqualFunc(m.mp, other.mp, equal) — same length and every key present with equal values.
        int n1 = m._mp?.Count ?? 0;
        int n2 = other._mp?.Count ?? 0;
        if (n1 != n2)
        {
            return false;
        }
        if (n1 == 0)
        {
            return true;
        }
        foreach (KeyValuePair<K, V> kv in m._mp!)
        {
            if (!other._mp!.TryGetValue(kv.Key, out V? v2) || !equal(kv.Value, v2))
            {
                return false;
            }
        }
        return true;
    }
}

public static partial class CollectionsUtil
{
    /// <summary>Creates a new OrderedMap with a hint for the number of elements it will contain.</summary>
    public static OrderedMap<K, V> NewOrderedMapWithSizeHint<K, V>(int hint) where K : notnull => new(hint);

    public static OrderedMap<K, V> NewOrderedMapFromList<K, V>(ReadOnlySpan<MapEntry<K, V>> items) where K : notnull
    {
        var mp = new OrderedMap<K, V>(items.Length);
        foreach (MapEntry<K, V> item in items)
        {
            mp.Set(item.Key, item.Value);
        }
        return mp;
    }

    public static void DiffOrderedMaps<K, V>(OrderedMap<K, V>? m1, OrderedMap<K, V>? m2, Action<K, V> onAdded,
        Action<K, V> onRemoved, Action<K, V, V> onModified) where K : notnull
    {
        DiffOrderedMapsFunc(m1, m2, static (a, b) => EqualityComparer<V>.Default.Equals(a, b), onAdded, onRemoved, onModified);
    }

    public static void DiffOrderedMapsFunc<K, V>(OrderedMap<K, V>? m1, OrderedMap<K, V>? m2, Func<V, V, bool> equalValues,
        Action<K, V> onAdded, Action<K, V> onRemoved, Action<K, V, V> onModified) where K : notnull
    {
        foreach (var (k, v2) in m2.Entries())
        {
            if (m1 is null || !m1.Has(k))
            {
                onAdded(k, v2);
            }
        }
        foreach (var (k, v1) in m1.Entries())
        {
            if (m2 is not null && m2.TryGetValue(k, out V v2))
            {
                if (!equalValues(v1, v2))
                {
                    onModified(k, v1, v2);
                }
            }
            else
            {
                onRemoved(k, v1);
            }
        }
    }
}
