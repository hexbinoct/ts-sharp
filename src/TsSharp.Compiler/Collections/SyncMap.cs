// Ported from TypeScript v7.1.2: tsc/internal/collections/syncmap.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace TsSharp.Collections;

/// <summary>
/// Go: <c>collections.SyncMap[K, V]</c> (a typed <c>sync.Map</c>), backed by <see cref="ConcurrentDictionary{K, V}"/>.
/// Range/Keys order is unspecified, as in Go.
/// </summary>
public sealed class SyncMap<K, V> where K : notnull
{
    private readonly ConcurrentDictionary<K, V> _m = new();

    public (V value, bool ok) Load(K key)
    {
        if (_m.TryGetValue(key, out V? v))
        {
            return (v, true);
        }
        return (default!, false);
    }

    /// <summary>C# convenience for <see cref="Load"/>.</summary>
    public bool TryLoad(K key, out V value)
    {
        bool ok = _m.TryGetValue(key, out V? v);
        value = v!;
        return ok;
    }

    public void Store(K key, V value) => _m[key] = value;

    /// <summary>Returns the existing value if present (loaded = true); otherwise stores and returns <paramref name="value"/>.</summary>
    public (V actual, bool loaded) LoadOrStore(K key, V value)
    {
        // Go's sync.Map.LoadOrStore is atomic: TryAdd/TryGetValue loop gives the same guarantee.
        while (true)
        {
            if (_m.TryGetValue(key, out V? existing))
            {
                return (existing, true);
            }
            if (_m.TryAdd(key, value))
            {
                return (value, false);
            }
        }
    }

    public void Delete(K key) => _m.TryRemove(key, out _);

    public void Clear() => _m.Clear();

    public void Range(Func<K, V, bool> f)
    {
        foreach (KeyValuePair<K, V> kv in _m)
        {
            if (!f(kv.Key, kv.Value))
            {
                break;
            }
        }
    }

    /// <summary>Returns the approximate number of items in the map.</summary>
    public int Size() => _m.Count;

    /// <summary>C#-only: true if the map has no entries (cheaper than <c>Size() == 0</c>).</summary>
    public bool IsEmpty() => _m.IsEmpty;

    public Dictionary<K, V> ToMap()
    {
        var m = new Dictionary<K, V>(_m.Count);
        foreach (KeyValuePair<K, V> kv in _m)
        {
            m[kv.Key] = kv.Value;
        }
        return m;
    }

    public IEnumerable<K> Keys()
    {
        foreach (KeyValuePair<K, V> kv in _m)
        {
            yield return kv.Key;
        }
    }

    public SyncMap<K, V> Clone()
    {
        var clone = new SyncMap<K, V>();
        foreach (KeyValuePair<K, V> kv in _m)
        {
            clone._m[kv.Key] = kv.Value;
        }
        return clone;
    }
}
