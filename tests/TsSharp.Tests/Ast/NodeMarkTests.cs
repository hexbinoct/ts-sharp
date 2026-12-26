// C#-only test (no Go counterpart).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Linq;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Core;
using Xunit;

namespace TsSharp.Tests.Ast;

public class NodeMarkTests
{
    private static readonly NodeMark[] s_marks = [NodeMark.HasOriginal, NodeMark.HasEmitData];

    [Fact]
    public void MarkedNodeWithoutIdHasNone()
    {
        var node = new NodeFactory().NewIdentifier("a");
        node.SetMark(NodeMark.HasOriginal);
        node.SetMark(NodeMark.HasEmitData);
        Assert.Equal(0UL, AstUtil.readNodeId(node));
        Assert.Equal(AstUtil.GetNodeId(node), AstUtil.readNodeId(node));
        Assert.NotEqual(0UL, AstUtil.readNodeId(node));
        Assert.True(node.HasMark(NodeMark.HasOriginal) && node.HasMark(NodeMark.HasEmitData));
        Assert.Equal(Kind.Identifier, node.Kind);
    }

    [Fact]
    public void FirstBlockIdIsAnId()
    {
        var node = new NodeFactory().NewIdentifier("a");
        Assert.Equal(AstUtil.BlockIdOffset, AstUtil.setNodeId(node, AstUtil.BlockIdOffset));
        node.SetMark(NodeMark.HasEmitData);
        Assert.Equal(AstUtil.BlockIdOffset, AstUtil.setNodeId(node, 5)); // it has one already
        Assert.Equal(Kind.Identifier, node.Kind);
    }

    [Fact]
    public void ThreadsMarkAndAssignIdsToTheSameNodes()
    {
        const int threads = 4, count = 20_000;
        var factory = new NodeFactory();
        var nodes = new Node[count];
        for (int i = 0; i < count; i++)
        {
            nodes[i] = i % 2 == 0 ? factory.NewIdentifier("a") : factory.NewToken(Kind.PlusToken);
        }
        var ids = new ulong[threads][];
        using var start = new Barrier(threads);
        var workers = Enumerable.Range(0, threads).Select(t => new Thread(() =>
        {
            var seen = new ulong[count];
            start.SignalAndWait();
            for (int i = 0; i < count; i++)
            {
                nodes[i].SetMark(s_marks[t % 2]);
                seen[i] = AstUtil.GetNodeId(nodes[i]);
                nodes[i].SetMark(s_marks[(t + 1) % 2]);
            }
            ids[t] = seen;
        })).ToArray();
        Array.ForEach(workers, static w => w.Start());
        Array.ForEach(workers, static w => w.Join());

        for (int t = 1; t < threads; t++)
        {
            Assert.Equal(ids[0], ids[t]);
        }
        Assert.Equal(count, ids[0].Distinct().Count());
        for (int i = 0; i < count; i++)
        {
            Assert.Equal(i % 2 == 0 ? Kind.Identifier : Kind.PlusToken, nodes[i].Kind);
            Assert.True(nodes[i].HasMark(NodeMark.HasOriginal) && nodes[i].HasMark(NodeMark.HasEmitData));
            Assert.Equal(ids[0][i], AstUtil.readNodeId(nodes[i]));
        }
    }
}
