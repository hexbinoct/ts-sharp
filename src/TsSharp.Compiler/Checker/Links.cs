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

internal sealed class nodeLinkStore<V> where V : struct
{
    internal NodeIdGenerator gen = new();
    internal LinkStore<Node, V> links = new();
    internal PagedLinkStore<V> pages = new();

    public ref V Get(Node node)
    {
        var id = (ulong)gen.GetNodeId(node);
        if (id >= AstUtil.BlockIdOffset && id < AstUtil.BlockIdOffset + CheckerUtil.maxPageLinkCount)
        {
            return ref pages.Get(id - AstUtil.BlockIdOffset);
        }
        return ref links.Get(node);
    }

    public bool Has(Node node) => TryGet(node, out _);

    public bool TryGet(Node node, out V value)
    {
        var id = (ulong)gen.GetNodeId(node);
        if (id >= AstUtil.BlockIdOffset && id < AstUtil.BlockIdOffset + CheckerUtil.maxPageLinkCount)
        {
            return pages.TryGet(id - AstUtil.BlockIdOffset, out value);
        }
        return links.TryGet(node, out value);
    }
}

internal sealed class symbolLinkStore<V> where V : struct
{
    internal SymbolIdGenerator gen = new();
    internal LinkStore<Symbol, V> links = new();
    internal PagedLinkStore<V> pages = new();

    public ref V Get(Symbol symbol)
    {
        var id = (ulong)gen.GetSymbolId(symbol);
        if (id >= AstUtil.BlockIdOffset && id < AstUtil.BlockIdOffset + CheckerUtil.maxPageLinkCount)
        {
            return ref pages.Get(id - AstUtil.BlockIdOffset);
        }
        return ref links.Get(symbol);
    }

    public bool Has(Symbol symbol) => TryGet(symbol, out _);

    public bool TryGet(Symbol symbol, out V value)
    {
        var id = (ulong)gen.GetSymbolId(symbol);
        if (id >= AstUtil.BlockIdOffset && id < AstUtil.BlockIdOffset + CheckerUtil.maxPageLinkCount)
        {
            return pages.TryGet(id - AstUtil.BlockIdOffset, out value);
        }
        return links.TryGet(symbol, out value);
    }
}
