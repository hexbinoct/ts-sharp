// Ported from TypeScript v7.1.2: tsc/internal/api/encoder/encoder.go (NodeIndexTable)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using TsSharp.Ast;

namespace TsSharp.Api.Encoder;

/// <summary>
/// The nodes of a tree by their index in its binary form, where a list of nodes has an index, too (its entry is null),
/// and 0 is no node.
/// </summary>
public sealed class NodeIndexTable
{
    internal static readonly SourceFileDataKey<NodeIndexTable> Key = SourceFileDataKey<NodeIndexTable>.NewSourceFileDataKey();

    private readonly Node[] _nodes;
    private readonly int _count;
    // Open addressing by the identity of the node; an entry is an index, 0 is free. PERF: Go sorts the indices by node ID
    // and searches; this takes no ID of the nodes nobody asks for, and one probe.
    private int[] _buckets;

    internal NodeIndexTable(Node[] nodes, int count)
    {
        _nodes = nodes;
        _count = count;
    }

    public ReadOnlySpan<Node> Nodes => _nodes.AsSpan(0, _count);

    /// <summary>
    /// The index of a node, or 0 if it isn't in the tree. A JSDoc comment that belongs to two nodes (a typedef's) is there
    /// twice; this finds the first (DIVERGENCE: Go finds either, by the way its sort went).
    /// </summary>
    public uint GetIndex(Node node)
    {
        // Several threads may build the same table; the last one stays.
        int[] buckets = Volatile.Read(ref _buckets) ?? BuildBuckets();
        for (int i = Bucket(node, buckets.Length); ; i = (i + 1) & (buckets.Length - 1))
        {
            int index = buckets[i];
            if (index == 0 || ReferenceEquals(_nodes[index], node))
            {
                return (uint)index;
            }
        }
    }

    private static int Bucket(Node node, int length) => (int)((uint)RuntimeHelpers.GetHashCode(node) * 0x9E3779B9u >> 1) & (length - 1);

    private int[] BuildBuckets()
    {
        int[] buckets = new int[(int)BitOperations.RoundUpToPowerOf2((uint)(_count + (_count / 2) + 1))];
        for (int index = 1; index < _count; index++)
        {
            Node node = _nodes[index];
            if (node == null)
            {
                continue;
            }
            int i = Bucket(node, buckets.Length);
            while (buckets[i] != 0 && !ReferenceEquals(_nodes[buckets[i]], node))
            {
                i = (i + 1) & (buckets.Length - 1);
            }
            if (buckets[i] == 0)
            {
                buckets[i] = index;
            }
        }
        Volatile.Write(ref _buckets, buckets);
        return buckets;
    }
}
