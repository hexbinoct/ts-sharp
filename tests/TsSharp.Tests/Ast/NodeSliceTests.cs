// C#-only (no Go counterpart).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using Xunit;

namespace TsSharp.Tests.Ast;

public class NodeSliceTests
{
    private static Node[] Nodes(int count)
    {
        var factory = new NodeFactory();
        var nodes = new Node[count];
        for (int i = 0; i < count; i++)
        {
            nodes[i] = factory.NewIdentifier("n" + i);
        }
        return nodes;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void ReadsLikeTheArray(int count)
    {
        var nodes = Nodes(count);
        NodeSlice slice = nodes;
        Assert.False(slice == null);
        Assert.Equal(count, slice.Length);
        var seen = new List<Node>();
        foreach (var node in slice)
        {
            seen.Add(node);
        }
        Assert.Equal(nodes, seen);
        Assert.Equal(nodes, slice.ToArray());
        Assert.Equal(nodes, slice.AsSpan().ToArray());
        Assert.Equal(nodes, (Node[])slice);
        Assert.Equal(nodes, NodeSlice.Create(nodes).ToArray());
        for (int i = 0; i < count; i++)
        {
            Assert.Same(nodes[i], slice[i]);
            Assert.Equal(nodes[i..], slice.Slice(i, count - i).ToArray());
        }
        Assert.Throws<IndexOutOfRangeException>(() => slice[count]);
        Assert.Throws<IndexOutOfRangeException>(() => slice[-1]);
        var copy = new Node[count + 2];
        slice.CopyTo(copy, 1);
        Assert.Equal(nodes, copy[1..^1]);
    }

    [Fact]
    public void NullIsNotEmpty()
    {
        NodeSlice slice = (Node[])null!;
        Assert.True(slice == null);
        Assert.True(default(NodeSlice) == null);
        Assert.Null((Node[])slice);
        Assert.Equal(0, slice.Length);
        Assert.Throws<IndexOutOfRangeException>(() => slice[0]);
        NodeSlice empty = [];
        Assert.True(empty != null);
        Assert.Equal(0, empty.Length);
    }

    [Fact]
    public void ArraysOfASubclassAreCopied()
    {
        var factory = new NodeFactory();
        Node[] identifiers = new Identifier[] { factory.NewIdentifier("a").AsIdentifier(), factory.NewIdentifier("b").AsIdentifier() };
        NodeSlice slice = identifiers;
        Assert.Equal(2, slice.Length);
        Assert.Same(identifiers[1], slice[1]);
    }

    [Fact]
    public void Helpers()
    {
        var nodes = Nodes(3);
        foreach (NodeSlice slice in new NodeSlice[] { nodes[..0], nodes[..1], nodes })
        {
            Assert.Equal(slice.ToArray(), CoreUtil.Filter(slice, static _ => true).ToArray());
            Assert.Equal(0, CoreUtil.Filter(slice, static _ => false).Length);
            Assert.Equal(slice.ToArray(), CoreUtil.AppendIfUnique(slice, nodes[0]).ToArray()[..slice.Length]);
            Assert.Equal([.. slice.ToArray(), .. nodes], CoreUtil.Concatenate(slice, nodes).ToArray());
            Assert.Equal(slice.Length - 1, CoreUtil.FindLastIndex(slice, static _ => true));
        }
        Assert.Equal(1, CoreUtil.AppendIfUnique(nodes[..1], nodes[0]).Length);
    }

    [Fact]
    public void OneNodeNeedsNoArray()
    {
        var node = Nodes(1)[0];
        long before = GC.GetAllocatedBytesForCurrentThread();
        var slice = new NodeSlice(node);
        int count = 0;
        foreach (var n in slice)
        {
            count += n == node ? 1 : 0;
        }
        count += slice.AsSpan().Length;
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(2, count);
    }
}
