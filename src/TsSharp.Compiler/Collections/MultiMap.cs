// Ported from TypeScript v7.1.2: tsc/internal/collections/multimap.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;

namespace TsSharp.Collections;

/// <summary>
/// Go: <c>collections.MultiMap[K, V]</c> (<c>map[K][]V</c>). Key iteration order is unspecified, as in Go.
/// </summary>
public sealed class MultiMap<K, V> where K : notnull
{
    /// <summary>Go: exported field <c>M</c>.</summary>
    public Dictionary<K, List<V>>? M;

    public MultiMap()
    {
    }

    /// <summary>Go: <c>NewMultiMapWithSizeHint</c>.</summary>
    public MultiMap(int hint)
    {
        M = new Dictionary<K, List<V>>(hint);
    }

    public bool Has(K key) => M is not null && M.ContainsKey(key);

    /// <summary>Returns the values for <paramref name="key"/>, or null (Go: nil slice) when absent.</summary>
    public List<V>? Get(K key) => M is not null && M.TryGetValue(key, out List<V>? values) ? values : null;

    public void Add(K key, V value)
    {
        M ??= new Dictionary<K, List<V>>();
        if (!M.TryGetValue(key, out List<V>? values))
        {
            values = [];
            M[key] = values;
        }
        values.Add(value);
    }

    public void Remove(K key, V value)
    {
        if (M is not null && M.TryGetValue(key, out List<V>? values))
        {
            int i = values.IndexOf(value);
            if (i >= 0)
            {
                if (values.Count == 1)
                {
                    M.Remove(key);
                }
                else
                {
                    values.RemoveAt(i);
                }
            }
        }
    }

    public void RemoveAll(K key) => M?.Remove(key);

    public int Len() => M?.Count ?? 0;

    /// <summary>Iteration order is unspecified (Go: <c>maps.Keys</c>).</summary>
    public IEnumerable<K> Keys() => M is null ? [] : M.Keys;

    /// <summary>Iteration order is unspecified (Go: <c>maps.Values</c>).</summary>
    public IEnumerable<List<V>> Values() => M is null ? [] : M.Values;

    public void Clear() => M?.Clear();
}

public static partial class CollectionsUtil
{
    public static MultiMap<K, V> NewMultiMapWithSizeHint<K, V>(int hint) where K : notnull => new(hint);

    public static MultiMap<K, V> GroupBy<K, V>(ReadOnlySpan<V> items, Func<V, K> groupId) where K : notnull
    {
        var m = new MultiMap<K, V>();
        foreach (V item in items)
        {
            m.Add(groupId(item), item);
        }
        return m;
    }
}
