// C#-only performance primitive (no Go counterpart).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Runtime.CompilerServices;

namespace TsSharp.Core;

/// <summary>
/// A hash table from objects, compared by reference, to other objects. Where Go has a <c>map[*T]*U</c>. A lookup is a probe of
/// one array, without the calls to <c>Equals</c> and <c>GetHashCode</c> that a <c>Dictionary</c> makes. Not thread-safe.
/// </summary>
public sealed class IdentityMap<K, V> where K : class where V : class
{
    private struct Entry
    {
        internal K? key;
        internal V? value; // null: removed
        internal int hash; // kept, so that growing does not have to read the keys, which are all over the heap
    }

    private Entry[] _entries = [];
    private int _used;

    /// <summary>The value for <paramref name="key"/>, or null.</summary>
    public V? this[K key]
    {
        get
        {
            Entry[] entries = _entries;
            if (entries.Length == 0)
            {
                return null;
            }
            for (int i = RuntimeHelpers.GetHashCode(key); ; i++)
            {
                ref Entry entry = ref entries[i & (entries.Length - 1)];
                if (ReferenceEquals(entry.key, key))
                {
                    return entry.value;
                }
                if (entry.key is null)
                {
                    return null;
                }
            }
        }
        set => Set(key, RuntimeHelpers.GetHashCode(key), value); // null removes the key
    }

    private void Set(K key, int hash, V? value)
    {
        if (_used * 4 >= _entries.Length * 3)
        {
            Grow();
        }
        Entry[] entries = _entries;
        for (int i = hash; ; i++)
        {
            ref Entry entry = ref entries[i & (entries.Length - 1)];
            if (entry.key is null)
            {
                entry.key = key;
                entry.hash = hash;
                _used++;
            }
            else if (!ReferenceEquals(entry.key, key))
            {
                continue;
            }
            entry.value = value;
            return;
        }
    }

    private void Grow()
    {
        Entry[] old = _entries;
        _entries = BufferPool<Entry>.Rent(Math.Max(16, old.Length * (old.Length < 1 << 16 ? 4 : 2))); // a power of two, so exactly that long
        _used = 0;
        foreach (ref Entry entry in old.AsSpan())
        {
            if (entry.value is not null)
            {
                Set(entry.key!, entry.hash, entry.value);
            }
        }
        GiveBack(old);
    }

    private static void GiveBack(Entry[] entries)
    {
        if (entries.Length != 0)
        {
            BufferPool<Entry>.Return(entries, clearArray: true); // nobody else has arrays of this type, so all in the pool are empty
        }
    }

    /// <summary>Forgets everything and gives the array back to the pool, for the next table.</summary>
    public void Release()
    {
        Entry[] entries = _entries;
        _entries = [];
        _used = 0;
        GiveBack(entries);
    }
}
