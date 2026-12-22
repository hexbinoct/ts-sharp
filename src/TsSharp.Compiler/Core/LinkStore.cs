// Ported from TypeScript v7.1.2: tsc/internal/core/linkstore.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace TsSharp.Core;

// Go links values are structs allocated from an Arena and handed out as *V; here links types are classes
// (`where V : class, new()`), so the returned reference plays the role of the Go pointer. core.Arena itself is not
// ported: the .NET GC's bump allocator already gives the locality Go's arena buys (see report / DESIGN.md).

/// <summary>
/// Go: <c>core.LinkStore[K, V]</c> — lazily created side data keyed by <typeparamref name="K"/> (a hash map, as in Go).
/// Prefer <see cref="PagedLinkStore{V}"/> (or <see cref="IdLinkStore{K, V}"/>) when the key has a dense integer id.
/// </summary>
public sealed class LinkStore<K, V> where K : notnull where V : class, new()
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
/// Go: <c>core.PagedLinkStore[V]</c> — a sparse array for elements keyed by dense <c>ulong</c> keys. Element
/// references are stored in fixed-size pages of <see cref="CoreUtil.LinkPageSize"/> entries; an index of pages is
/// kept in a growable array.
/// </summary>
public sealed class PagedLinkStore<V> where V : class, new()
{
    private V?[]?[] _pages = [];

    /// <summary>Returns the element for <paramref name="key"/>, creating it on first use.</summary>
    public V Get(ulong key)
    {
        ulong pageIndex = key >> CoreUtil.LinkPageShift;
        if (pageIndex >= (ulong)_pages.Length)
        {
            // Grow the length of the list to pageIndex+1 (Go: slices.Grow + reslice).
            int newLength = checked((int)pageIndex + 1);
            int capacity = Math.Max(newLength, _pages.Length * 2);
            Array.Resize(ref _pages, capacity);
        }
        V?[]? page = _pages[pageIndex];
        if (page is null)
        {
            page = new V?[CoreUtil.LinkPageSize];
            _pages[pageIndex] = page;
        }
        // A read, and a store only on first use: `ref page[i]` would cost a covariant ldelema check on every call, as
        // V is a reference type.
        int index = (int)(key & CoreUtil.LinkPageMask);
        V? link = page[index];
        if (link is null)
        {
            link = new V();
            page[index] = link;
        }
        return link;
    }

    public bool Has(ulong key) => TryGet(key) is not null;

    /// <summary>Returns the element for <paramref name="key"/>, or null if none was created.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public V? TryGet(ulong key)
    {
        ulong pageIndex = key >> CoreUtil.LinkPageShift;
        if (pageIndex < (ulong)_pages.Length)
        {
            V?[]? page = _pages[pageIndex];
            if (page is not null)
            {
                return page[(int)(key & CoreUtil.LinkPageMask)];
            }
        }
        return null;
    }
}

/// <summary>Implemented by objects that expose a dense, non-negative integer id usable as a link-store index.</summary>
public interface ILinkId
{
    /// <summary>The object's id (may be assigned lazily on first access; must be stable afterwards).</summary>
    ulong LinkId { get; }
}

/// <summary>
/// C#-only: a <see cref="PagedLinkStore{V}"/> keyed by objects exposing <see cref="ILinkId"/> — the dense-array
/// replacement for Go's <c>LinkStore[*ast.Node, V]</c> / <c>LinkStore[*ast.Symbol, V]</c> when ids are dense
/// (checker/links.go does the same with node/symbol id generators). Ids outside <paramref name="maxPagedId"/> fall back
/// to a hash map so sparse ids cannot blow up memory.
/// </summary>
public sealed class IdLinkStore<K, V>(ulong maxPagedId = 0x100_0000) where K : ILinkId where V : class, new()
{
    private readonly PagedLinkStore<V> _pages = new();
    private readonly LinkStore<ulong, V> _links = new();

    public V Get(K key)
    {
        ulong id = key.LinkId;
        return id < maxPagedId ? _pages.Get(id) : _links.Get(id);
    }

    public bool Has(K key) => TryGet(key) is not null;

    public V? TryGet(K key)
    {
        ulong id = key.LinkId;
        return id < maxPagedId ? _pages.TryGet(id) : _links.TryGet(id);
    }
}

public static partial class CoreUtil
{
    public const int LinkPageShift = 8;
    public const int LinkPageSize = 1 << LinkPageShift;
    public const int LinkPageMask = LinkPageSize - 1;
}
