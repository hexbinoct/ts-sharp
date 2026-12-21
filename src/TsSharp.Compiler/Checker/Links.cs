// Ported from TypeScript v7.1.2: tsc/internal/checker/links.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Checking;

// When possible, nodeLinkStore and symbolLinkStore store Node and Symbol links in an efficient and densely
// packed paged array store. When a Node or Symbol has not yet been assigned an ID, the store provides one
// from a generator that produces sequences of IDs in a reserved range of the ID space. The generator grabs
// chunks of 256 IDs from a central atomic counter, ensuring that each block of 256 IDs is consecutive and
// causing Node or Symbol links to be densely packed within a single page.

public static partial class CheckerUtil
{
    internal const ulong maxPageLinkCount = 0x100_0000; // 16M
}

internal sealed class nodeLinkStore<V> where V : class, new()
{
    internal NodeIdGenerator gen = new();
    internal LinkStore<ulong, V> links = new();
    internal PagedLinkStore<V> pages = new();

    public V Get(Node node)
    {
        var id = (ulong)gen.GetNodeId(node);
        if (id >= AstUtil.BlockIdOffset && id < AstUtil.BlockIdOffset + CheckerUtil.maxPageLinkCount)
        {
            return pages.Get(id - AstUtil.BlockIdOffset);
        }
        return links.Get(id);
    }

    public bool Has(Node node) => TryGet(node) != null;

    public V TryGet(Node node)
    {
        var id = (ulong)gen.GetNodeId(node);
        if (id >= AstUtil.BlockIdOffset && id < AstUtil.BlockIdOffset + CheckerUtil.maxPageLinkCount)
        {
            return pages.TryGet(id - AstUtil.BlockIdOffset);
        }
        return links.TryGet(id);
    }
}

internal sealed class symbolLinkStore<V> where V : class, new()
{
    internal SymbolIdGenerator gen = new();
    internal LinkStore<ulong, V> links = new();
    internal PagedLinkStore<V> pages = new();

    public V Get(Symbol symbol)
    {
        var id = (ulong)gen.GetSymbolId(symbol);
        if (id >= AstUtil.BlockIdOffset && id < AstUtil.BlockIdOffset + CheckerUtil.maxPageLinkCount)
        {
            return pages.Get(id - AstUtil.BlockIdOffset);
        }
        return links.Get(id);
    }

    public bool Has(Symbol symbol) => TryGet(symbol) != null;

    public V TryGet(Symbol symbol)
    {
        var id = (ulong)gen.GetSymbolId(symbol);
        if (id >= AstUtil.BlockIdOffset && id < AstUtil.BlockIdOffset + CheckerUtil.maxPageLinkCount)
        {
            return pages.TryGet(id - AstUtil.BlockIdOffset);
        }
        return links.TryGet(id);
    }
}
