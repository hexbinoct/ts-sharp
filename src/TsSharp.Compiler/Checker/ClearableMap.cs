// Ported from TypeScript v7.1.2: tsc/internal/checker/clearablemap.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Numerics;

namespace TsSharp.Checking;

/// <summary>
/// clearableMap is a hash table keyed by 128-bit keys that can be cleared in constant time. It
/// is used for short-lived caches that are cleared and reused many times: a Go map takes time
/// proportional to its capacity to clear, which stays large once it has grown. Here each entry
/// records the generation it was written in, and clearing starts a new one.
/// </summary>
/// <remarks>A Go value type (struct); C# callers keep it in a field or array slot and use it by reference.</remarks>
internal struct clearableMap<V>
{
    internal clearableMapEntry<V>[] entries;
    internal uint generation;
    internal int count;
    internal byte shift;

    internal readonly int slot(CacheHashKey key) => (int)(((key.Lo ^ key.Hi) * 0x9e3779b97f4a7c15UL) >> shift);

    internal readonly (V, bool) get(CacheHashKey key)
    {
        if (count == 0)
        {
            return (default, false);
        }
        var mask = entries.Length - 1;
        for (var i = slot(key); ; i = (i + 1) & mask)
        {
            ref var e = ref entries[i];
            if (e.generation != generation)
            {
                return (default, false);
            }
            if (e.key == key)
            {
                return (e.value, true);
            }
        }
    }

    internal void set(CacheHashKey key, V value)
    {
        if ((count + 1) * 4 > (entries == null ? 0 : entries.Length) * 3)
        {
            grow();
        }
        var mask = entries.Length - 1;
        for (var i = slot(key); ; i = (i + 1) & mask)
        {
            ref var e = ref entries[i];
            if (e.generation != generation)
            {
                e = new clearableMapEntry<V> { key = key, value = value, generation = generation };
                count++;
                return;
            }
            if (e.key == key)
            {
                e.value = value;
                return;
            }
        }
    }

    internal void grow()
    {
        var old = entries;
        var oldGeneration = generation;
        var size = Math.Max((old == null ? 0 : old.Length) * 2, 8);
        entries = new clearableMapEntry<V>[size];
        shift = (byte)(64 - BitOperations.TrailingZeroCount((ulong)size));
        generation = 1;
        count = 0;
        if (old == null)
        {
            return;
        }
        for (var i = 0; i < old.Length; i++)
        {
            ref var e = ref old[i];
            if (e.generation == oldGeneration)
            {
                set(e.key, e.value);
            }
        }
    }

    internal void clear()
    {
        if (count == 0)
        {
            return;
        }
        count = 0;
        generation++;
        if (generation == 0)
        {
            Array.Clear(entries);
            generation = 1;
        }
    }
}

internal struct clearableMapEntry<V>
{
    internal CacheHashKey key;
    internal V value;
    internal uint generation;
}

/// <summary>
/// C#-only: the checker's caches keyed by <see cref="CacheHashKey"/> (Go: <c>map[CacheHashKey]V</c>) that are never
/// iterated or deleted from, with the <see cref="System.Collections.Generic.Dictionary{TKey, TValue}"/> members they
/// use. An open-addressing <see cref="clearableMap{V}"/> (never cleared) underneath: a lookup reads one entry array,
/// where Dictionary reads its bucket array and then its entry array.
/// </summary>
internal sealed class CacheHashMap<V>
{
    private clearableMap<V> map;

    public int Count => map.count;

    public V GetValueOrDefault(CacheHashKey key) => map.get(key).Item1;

    public bool TryGetValue(CacheHashKey key, out V value)
    {
        (value, var ok) = map.get(key);
        return ok;
    }

    public V this[CacheHashKey key]
    {
        set => map.set(key, value);
    }
}
