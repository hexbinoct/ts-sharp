// Ported from TypeScript v7.1.2: tsc/internal/core/linkstore.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace TsSharp.Core;

// Go links values are structs allocated from an Arena and handed out as *V. Here they are structs in a LinkArena, handed
// out as `ref V`, which plays the role of the Go pointer: `ref var links = ref store.Get(key);`. The elements never move.

/// <summary>
/// Go: <c>core.Arena[V]</c> as the link stores use it: elements in fixed-size chunks, so that one element costs only its own
/// size (an object of its own would add 16 bytes) and the garbage collector sees one object per chunk. An element is named
/// by its index, which is never 0.
/// </summary>
internal struct LinkArena<V> where V : struct
{
    private const int ChunkShift = 7;
    private const int ChunkSize = 1 << ChunkShift;

    private V[]?[]? _chunks;
    private int _count;

    public readonly int Count => _count;

    /// <summary>The element named by an index that <see cref="New"/> returned.</summary>
    public readonly ref V this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _chunks![(index - 1) >> ChunkShift]![(index - 1) & (ChunkSize - 1)];
    }

    /// <summary>Adds a zeroed element and returns its index.</summary>
    public int New()
    {
        int chunk = _count >> ChunkShift;
        if ((_count & (ChunkSize - 1)) == 0)
        {
            if (_chunks is null || chunk == _chunks.Length)
            {
                Array.Resize(ref _chunks, Math.Max(4, chunk * 2));
            }
            _chunks[chunk] = new V[ChunkSize];
        }
        return ++_count;
    }
}

/// <summary>
/// Go: <c>core.LinkStore[K, V]</c> — lazily created side data keyed by an object. A hash map as in Go, but one with the
/// key next to the element and a table of 4-byte slots, which takes a third of the memory of a Dictionary of objects.
/// Prefer <see cref="PagedLinkStore{V}"/> when the key has a dense integer id.
/// </summary>
public sealed class LinkStore<K, V> where K : class where V : struct
{
    private struct Entry
    {
        internal K key;
        internal V value;
    }

    // A slot is an entry index and, below it, some bits of the hash, so that most probes of other keys end here.
    private const int TagBits = 6;
    private const uint TagMask = (1u << TagBits) - 1;

    private LinkArena<Entry> _entries;
    private uint[] _slots = [];

    /// <summary>Returns the links for <paramref name="key"/>, creating them on first use. The reference stays valid.</summary>
    public ref V Get(K key)
    {
        int hash = RuntimeHelpers.GetHashCode(key);
        int index = Find(key, hash);
        if (index == 0)
        {
            index = Add(key, hash);
        }
        return ref _entries[index].value;
    }

    public bool Has(K key) => Find(key, RuntimeHelpers.GetHashCode(key)) != 0;

    /// <summary>Returns the links for <paramref name="key"/> if they were created.</summary>
    public bool TryGet(K key, out V value)
    {
        int index = Find(key, RuntimeHelpers.GetHashCode(key));
        value = index == 0 ? default : _entries[index].value;
        return index != 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Mix(int hash) => (uint)hash * 0x9E3779B1;

    private int Find(K key, int hash)
    {
        uint[] slots = _slots;
        if (slots.Length == 0)
        {
            return 0;
        }
        uint mix = Mix(hash);
        for (uint i = mix >> TagBits; ; i++)
        {
            uint slot = slots[(int)(i & (uint)(slots.Length - 1))];
            if (slot == 0)
            {
                return 0;
            }
            if (((slot ^ mix) & TagMask) == 0 && ReferenceEquals(_entries[(int)(slot >> TagBits)].key, key))
            {
                return (int)(slot >> TagBits);
            }
        }
    }

    private int Add(K key, int hash)
    {
        if ((_entries.Count + 1) * 4L > _slots.Length * 3L)
        {
            uint[] slots = new uint[Math.Max(16, _slots.Length * 2)];
            for (int i = 1; i <= _entries.Count; i++)
            {
                Insert(slots, Mix(RuntimeHelpers.GetHashCode(_entries[i].key)), i);
            }
            _slots = slots;
        }
        int index = _entries.New();
        if (index > uint.MaxValue >> TagBits)
        {
            throw new InvalidOperationException("Too many links");
        }
        _entries[index].key = key;
        Insert(_slots, Mix(hash), index);
        return index;
    }

    private static void Insert(uint[] slots, uint mix, int index)
    {
        uint i = mix >> TagBits;
        while (slots[(int)(i & (uint)(slots.Length - 1))] != 0)
        {
            i++;
        }
        slots[(int)(i & (uint)(slots.Length - 1))] = ((uint)index << TagBits) | (mix & TagMask);
    }
}

/// <summary>
/// <see cref="LinkStore{K, V}"/> for side data that is a class, because others keep a reference to it or because it
/// starts with more than zeros.
/// </summary>
public sealed class ObjectLinkStore<K, V> where K : notnull where V : class, new()
{
    private Dictionary<K, V>? _entries;

    /// <summary>Returns the links for <paramref name="key"/>, creating them on first use.</summary>
    public V Get(K key)
    {
        _entries ??= new Dictionary<K, V>();
        if (_entries.TryGetValue(key, out V? value))
        {
            return value;
        }
        value = new V();
        _entries[key] = value;
        return value;
    }

    public bool Has(K key) => _entries is not null && _entries.ContainsKey(key);

    /// <summary>Returns the links for <paramref name="key"/>, or null if none were created.</summary>
    public V? TryGet(K key) => _entries is not null && _entries.TryGetValue(key, out V? value) ? value : null;
}

/// <summary>
/// Go: <c>core.PagedLinkStore[V]</c> — a sparse array for elements keyed by dense <c>ulong</c> keys. Elements are allocated
/// in an arena, element references (here 4-byte indexes) are stored in fixed-size pages of
/// <see cref="CoreUtil.LinkPageSize"/> entries, and an index of pages is kept in a growable array.
/// </summary>
public sealed class PagedLinkStore<V> where V : struct
{
    private int[]?[] _pages = [];
    private LinkArena<V> _arena;

    /// <summary>Returns the element for <paramref name="key"/>, creating it on first use. The reference stays valid.</summary>
    public ref V Get(ulong key)
    {
        ulong pageIndex = key >> CoreUtil.LinkPageShift;
        int[]? page = pageIndex < (ulong)_pages.Length ? _pages[pageIndex] : null;
        page ??= NewPage(pageIndex);
        ref int link = ref page[(int)(key & CoreUtil.LinkPageMask)];
        if (link == 0)
        {
            link = _arena.New();
        }
        return ref _arena[link];
    }

    private int[] NewPage(ulong pageIndex)
    {
        if (pageIndex >= (ulong)_pages.Length)
        {
            // Grow the length of the list to pageIndex+1 (Go: slices.Grow + reslice).
            int newLength = checked((int)pageIndex + 1);
            Array.Resize(ref _pages, Math.Max(newLength, _pages.Length * 2));
        }
        return _pages[pageIndex] = new int[CoreUtil.LinkPageSize];
    }

    public bool Has(ulong key) => Find(key) != 0;

    /// <summary>Returns the element for <paramref name="key"/> if it was created.</summary>
    public bool TryGet(ulong key, out V value)
    {
        int link = Find(key);
        value = link == 0 ? default : _arena[link];
        return link != 0;
    }

    private int Find(ulong key)
    {
        ulong pageIndex = key >> CoreUtil.LinkPageShift;
        return pageIndex < (ulong)_pages.Length && _pages[pageIndex] is { } page ? page[(int)(key & CoreUtil.LinkPageMask)] : 0;
    }
}

public static partial class CoreUtil
{
    public const int LinkPageShift = 8;
    public const int LinkPageSize = 1 << LinkPageShift;
    public const int LinkPageMask = LinkPageSize - 1;
}
