// Ported from TypeScript v7.1.2: tsc/internal/checker/clearablemap.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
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
/// use. It probes like <see cref="clearableMap{V}"/>: a lookup reads one entry array, where Dictionary reads its bucket
/// array and then its entry array. A null value marks a free entry, so an entry is 24 bytes instead of the 32 with a
/// generation.
///
/// Go could store nil here, and its callers would read that as "not there". Here storing null throws, and no caller does it:
/// each one stores the type or layout it has just made, or the type that the map belongs to. The one array, in
/// subtypeReductionCache, would be nil if it were empty (Arena.Clone, as in Go), but removeSubtypes starts with two types or
/// more, and removes one only as a subtype of others that are still in the list.
/// </summary>
internal sealed class CacheHashMap<V> where V : class
{
    private struct Entry
    {
        internal CacheHashKey key;
        internal V value;
    }

    private Entry[] entries = [];
    private int count;

    public int Count => count;

    public V GetValueOrDefault(CacheHashKey key) => entries.Length == 0 ? null : find(entries, key).value;

    public bool TryGetValue(CacheHashKey key, out V value) => (value = GetValueOrDefault(key)) != null;

    /// <summary>The values in no particular order (as in Go).</summary>
    public IEnumerable<V> Values
    {
        get
        {
            foreach (var e in entries)
            {
                if (e.value != null)
                {
                    yield return e.value;
                }
            }
        }
    }

    public V this[CacheHashKey key]
    {
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if ((count + 1) * 4 > entries.Length * 3)
            {
                grow();
            }
            ref var e = ref find(entries, key);
            if (e.value == null)
            {
                e.key = key;
                count++;
            }
            e.value = value;
        }
    }

    /// <summary>The entry with this key, or the free one where it belongs.</summary>
    private static ref Entry find(Entry[] entries, CacheHashKey key)
    {
        var mask = entries.Length - 1;
        for (var i = (int)(((key.Lo ^ key.Hi) * 0x9e3779b97f4a7c15UL) >> 32); ; i++)
        {
            ref var e = ref entries[i & mask];
            if (e.value == null || e.key == key)
            {
                return ref e;
            }
        }
    }

    private void grow()
    {
        var old = entries;
        entries = new Entry[Math.Max(old.Length * 2, 4)];
        foreach (ref var e in old.AsSpan())
        {
            if (e.value != null)
            {
                find(entries, e.key) = e;
            }
        }
    }
}

/// <summary>
/// C#-only: Checker.cachedTypes (Go: <c>map[CachedTypeKey]*Type</c>). Like <see cref="CacheHashMap{V}"/>, but a key is a
/// single number (the kind of cache and a type id, which is never 0, so that 0 marks a free entry), and 16 bytes are an entry.
/// </summary>
internal sealed class cachedTypeTable
{
    private struct Entry
    {
        internal ulong key;
        internal Type value;
    }

    private Entry[] entries = new Entry[64];
    private int count;

    private static ulong keyOf(CachedTypeKey key) => (ulong)key.kind << 32 | key.typeId;

    internal Type GetValueOrDefault(CachedTypeKey key) => find(keyOf(key)).value;

    // A cached value can be null.
    internal bool TryGetValue(CachedTypeKey key, out Type value)
    {
        ref var e = ref find(keyOf(key));
        value = e.value;
        return e.key != 0;
    }

    internal Type this[CachedTypeKey key]
    {
        set
        {
            if ((count + 1) * 4 > entries.Length * 3)
            {
                grow();
            }
            ref var e = ref find(keyOf(key));
            if (e.key == 0)
            {
                e.key = keyOf(key);
                count++;
            }
            e.value = value;
        }
    }

    /// <summary>The entry with this key, or the free one where it belongs.</summary>
    private ref Entry find(ulong key)
    {
        var entries = this.entries;
        for (var i = (int)(key * 0x9e3779b97f4a7c15UL >> 32); ; i++)
        {
            ref var e = ref entries[i & (entries.Length - 1)];
            if (e.key == key || e.key == 0)
            {
                return ref e;
            }
        }
    }

    private void grow()
    {
        var old = entries;
        entries = new Entry[old.Length * 2];
        foreach (ref var e in old.AsSpan())
        {
            if (e.key != 0)
            {
                find(e.key) = e;
            }
        }
    }
}
