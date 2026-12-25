// C#-only (no Go counterpart).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TsSharp.Ast;

namespace TsSharp.Ast
{
    /// <summary>
    /// Go: <c>[]*ast.Node</c>, where many are kept: the nodes of a list and the declarations of a symbol. Three of four of
    /// these hold one node, and then this refers to the node itself instead of to an array of 32 bytes.
    ///
    /// It reads like an array, and like a Go slice it can be null: <c>slice == null</c>, and a null one has no elements.
    /// An array converts to it for free, but the way back may copy.
    ///
    /// DIVERGENCE: unlike a Go slice it cannot be written to, and it need not show what is written to the array it was made
    /// from. So change an array first, and then make the slice.
    /// </summary>
    [CollectionBuilder(typeof(NodeSlice), nameof(Create))]
    public readonly struct NodeSlice
    {
        private readonly object nodeOrNodes; // null, a Node, or a Node[] (exactly this type, since that is what is tested)

        private NodeSlice(object nodeOrNodes) => this.nodeOrNodes = nodeOrNodes;

        public NodeSlice(Node node) => nodeOrNodes = node ?? (object)new Node[1];

        public static NodeSlice Create(ReadOnlySpan<Node> nodes) =>
            nodes.Length == 1 ? new(nodes[0]) : new((object)(nodes.Length == 0 ? [] : nodes.ToArray()));

        public static implicit operator NodeSlice(Node[] nodes)
        {
            if (nodes == null)
            {
                return default;
            }
            if (nodes.Length == 1)
            {
                return new(nodes[0]);
            }
            return new(nodes.GetType() == typeof(Node[]) ? nodes : (object)new ReadOnlySpan<Node>(nodes).ToArray());
        }

        public static implicit operator Node[](NodeSlice slice) => slice.IsArray ? slice.Array : slice.nodeOrNodes == null ? null : [slice.Node];

        public static implicit operator ReadOnlySpan<Node>(in NodeSlice slice) => slice.AsSpan();

        private bool IsArray => nodeOrNodes != null && nodeOrNodes.GetType() == typeof(Node[]);

        private Node[] Array => Unsafe.As<Node[]>(nodeOrNodes);

        private Node Node => Unsafe.As<Node>(nodeOrNodes);

        public int Length => nodeOrNodes == null ? 0 : IsArray ? Array.Length : 1;

        public Node this[int index]
        {
            get
            {
                if (IsArray)
                {
                    return Array[index];
                }
                if (index != 0 || nodeOrNodes == null)
                {
                    throwIndexOutOfRange();
                }
                return Node;
            }
        }

        [DoesNotReturn]
        private static void throwIndexOutOfRange() => throw new IndexOutOfRangeException();

        /// <summary>The nodes, as long as this variable or field lives.</summary>
        [UnscopedRef]
        public ReadOnlySpan<Node> AsSpan() =>
            nodeOrNodes == null ? default
            : IsArray ? Array
            : MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<object, Node>(ref Unsafe.AsRef(in nodeOrNodes)), 1);

        public void CopyTo(Node[] destination, int index) => AsSpan().CopyTo(destination.AsSpan(index));

        /// <summary>A new array with the nodes; empty if this is null.</summary>
        public Node[] ToArray() => AsSpan().ToArray();

        public NodeSlice Slice(int start, int length) =>
            start == 0 && length == Length ? this : Create(AsSpan().Slice(start, length));

        /// <summary>
        /// <c>slice == null</c> and nothing else: there is no value of the other type, so comparing two slices does not
        /// compile. Go compares slices by identity (core.Same) in two places with nodes, SyntaxList.Children and
        /// JSDocTypeLiteral.JSDocPropertyTags. Both are Node[] here, since a slice of one node has no identity of its own.
        /// </summary>
        public static bool operator ==(NodeSlice slice, Nil nil) => slice.nodeOrNodes == null;

        public static bool operator !=(NodeSlice slice, Nil nil) => slice.nodeOrNodes != null;

        /// <summary>The type of <c>null</c> in a comparison with a slice.</summary>
        public sealed class Nil
        {
            private Nil()
            {
            }
        }

        public override bool Equals(object obj) => throw new NotSupportedException("slices are not comparable, as in Go");

        public override int GetHashCode() => throw new NotSupportedException("slices are not comparable, as in Go");

        /// <summary>Whether this is this array, and not one with the same elements. For arrays that are not of length 1.</summary>
        internal bool IsArrayInstance(Node[] array) => ReferenceEquals(nodeOrNodes, array);

        public Enumerator GetEnumerator() => new(this);

        public struct Enumerator
        {
            private readonly Node[] nodes; // null: there is only current
            private readonly int length;
            private int index;
            private Node current;

            internal Enumerator(NodeSlice slice)
            {
                index = -1;
                if (slice.IsArray)
                {
                    nodes = slice.Array;
                    length = nodes.Length;
                }
                else if (slice.nodeOrNodes != null)
                {
                    current = slice.Node;
                    length = 1;
                }
            }

            public readonly Node Current => current;

            public bool MoveNext()
            {
                int i = index + 1;
                if (i >= length)
                {
                    return false;
                }
                index = i;
                if (nodes != null)
                {
                    current = nodes[i];
                }
                return true;
            }
        }
    }
}

namespace TsSharp.Core
{
    // The helpers for slices, for NodeSlice: type inference does not see that it converts to a span.
    public static partial class CoreUtil
    {
        public static bool Some(NodeSlice slice, Func<Node, bool> f) => Some<Node>(slice.AsSpan(), f);

        public static bool Some<TState>(NodeSlice slice, TState state, Func<TState, Node, bool> f) => Some<Node, TState>(slice.AsSpan(), state, f);

        public static bool Every(NodeSlice slice, Func<Node, bool> f) => Every<Node>(slice.AsSpan(), f);

        public static bool Every<TState>(NodeSlice slice, TState state, Func<TState, Node, bool> f) => Every<Node, TState>(slice.AsSpan(), state, f);

        public static Node Find(NodeSlice slice, Func<Node, bool> f) => Find<Node>(slice.AsSpan(), f);

        public static Node Find<TState>(NodeSlice slice, TState state, Func<TState, Node, bool> f) => Find<Node, TState>(slice.AsSpan(), state, f);

        public static Node FindLast(NodeSlice slice, Func<Node, bool> f) => FindLast<Node>(slice.AsSpan(), f);

        public static int FindIndex(NodeSlice slice, Func<Node, bool> f) => FindIndex<Node>(slice.AsSpan(), f);

        public static int CountWhere(NodeSlice slice, Func<Node, bool> f) => CountWhere<Node>(slice.AsSpan(), f);

        public static int FindLastIndex(NodeSlice slice, Func<Node, bool> f) => FindLastIndex<Node, Func<Node, bool>>(slice.AsSpan(), f, static (f, node) => f(node));

        public static Node ElementOrNil(NodeSlice slice, int index) => index < slice.Length ? slice[index] : null;

        public static Node FirstOrNil(NodeSlice slice) => slice.Length != 0 ? slice[0] : null;

        public static Node LastOrNil(NodeSlice slice) => slice.Length != 0 ? slice[^1] : null;

        public static U FirstNonNil<U>(NodeSlice slice, Func<Node, U> f) => FirstNonNil<Node, U>(slice.AsSpan(), f);

        public static NodeSlice Filter(NodeSlice slice, Func<Node, bool> f) =>
            slice.Length != 1 ? Filter<Node>((Node[])slice, f) : f(slice[0]) ? slice : (Node[])[];

        public static NodeSlice Filter<TState>(NodeSlice slice, TState state, Func<TState, Node, bool> f) =>
            slice.Length != 1 ? Filter<Node, TState>((Node[])slice, state, f) : f(state, slice[0]) ? slice : (Node[])[];

        public static U[] Map<U>(NodeSlice slice, Func<Node, U> f) => slice == null ? null : Map<Node, U>(slice.AsSpan(), f);

        public static System.Collections.Generic.List<U> MapNonNil<U>(NodeSlice slice, Func<Node, U> f) => MapNonNil<Node, U>(slice.AsSpan(), f);

        public static NodeSlice Concatenate(NodeSlice s1, NodeSlice s2)
        {
            if (s2.Length == 0)
            {
                return s1;
            }
            if (s1.Length == 0)
            {
                return s2;
            }
            return (Node[])[.. s1, .. s2];
        }

        public static NodeSlice AppendIfUnique(NodeSlice slice, Node element)
        {
            foreach (var node in slice)
            {
                if (node == element)
                {
                    return slice;
                }
            }
            return Concatenate(slice, new NodeSlice(element));
        }
    }
}
