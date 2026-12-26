// C#-only: sorting and searching lists of types (Go: slices.SortStableFunc and slices.BinarySearchFunc with CompareTypes).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TsSharp.Core;

namespace TsSharp.Checking;

public static partial class CheckerUtil
{
    /// <summary>
    /// The start of the order of <see cref="CompareTypes"/> as a number: if the keys of two types differ, they are in the
    /// order of their keys; if not, only CompareTypes knows. It has what CompareTypes looks at first: the flags (32 bits),
    /// whether the type has a name (1 bit), and the beginning of the name or of the string literal (31 bits).
    /// Comparing the keys needs no call and does not touch the types.
    /// </summary>
    internal static ulong typeSortKey(Type t)
    {
        var key = (ulong)(uint)getSortOrderFlags(t) << 32;
        var symbol = getTypeNameSymbol(t);
        if (symbol != null)
        {
            return key | prefixKey(symbol.Name());
        }
        key |= 1u << 31; // types without a name come last
        // An alias without a symbol would make CompareTypes compare the type arguments of the aliases next.
        if ((t.flags & TypeFlags.StringLiteral) != 0 && (t.flags & TypeFlags.EnumLiteral) == 0 && t.alias == null)
        {
            key |= prefixKey((string)t.AsLiteralType().value);
        }
        return key;
    }

    /// <summary>The first 31 bits of a string, in the order of <see cref="StringUtil.CompareCodePoints"/>.</summary>
    private static uint prefixKey(string s)
    {
        var first = s.Length > 0 ? codePointOrder(s[0]) : 0;
        var second = s.Length > 1 ? codePointOrder(s[1]) : 0;
        return (first << 16 | second) >> 1;

        // Surrogates stand for code points above all others, but their numbers are below those from U+E000.
        static uint codePointOrder(char c) => c < 0xD800 ? c : c < 0xE000 ? c + 0x2000u : c - 0x800u;
    }

    private struct sortItem
    {
        internal ulong key;
        internal int index;
    }

    private readonly ref struct sortItemComparer(ReadOnlySpan<Type> types) : IComparer<sortItem>
    {
        private readonly ReadOnlySpan<Type> types = types;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Compare(sortItem x, sortItem y) =>
            x.key != y.key ? (x.key < y.key ? -1 : 1) : CompareTypes(types[x.index], types[y.index]);
    }

    /// <summary>
    /// Sorts the types with Go's algorithm (slices.SortStableFunc) and its comparisons, but on pairs of a key and an
    /// index. They are plain numbers on the stack.
    /// </summary>
    internal static void sortTypes(Span<Type> types)
    {
#if DEBUG
        var want = types.ToArray();
        GoSort.SortStableFunc<Type>(want, CompareTypes);
        sortTypesByKey(types);
        System.Diagnostics.Debug.Assert(types.SequenceEqual(want, ReferenceEqualityComparer.Instance), "Not the order of CompareTypes");
#else
        sortTypesByKey(types);
#endif
    }

    [SkipLocalsInit]
    private static void sortTypesByKey(Span<Type> types)
    {
        const int stackMax = 128;
        if (types.Length < 2)
        {
            return;
        }
        if (types.Length == 2)
        {
            if (CompareTypes(types[1], types[0]) < 0)
            {
                (types[0], types[1]) = (types[1], types[0]);
            }
            return;
        }
        // Most lists are sorted already (76 % of the unions in type-fest), so the keys are first only compared, and kept only
        // for a list that has to be sorted. Keeping them at once cost a list of more than stackMax types an array each time,
        // 335 MB in type-fest.
        var previous = typeSortKey(types[0]);
        var sorted = 1;
        while (sorted < types.Length)
        {
            var key = typeSortKey(types[sorted]);
            if (key <= previous)
            {
                break;
            }
            previous = key;
            sorted++;
        }
        if (sorted == types.Length)
        {
            return;
        }
        sortItem[] rented = null;
        var items = types.Length <= stackMax ? stackalloc sortItem[stackMax] : (rented = BufferPool<sortItem>.Rent(types.Length));
        items = items[..types.Length];
        for (var i = 0; i < types.Length; i++)
        {
            items[i] = new sortItem { key = typeSortKey(types[i]), index = i };
        }
        GoSort.SortStableFunc(items, new sortItemComparer(types));
        // Move the types to their places, cycle by cycle.
        for (var i = 0; i < items.Length; i++)
        {
            if (items[i].index != i)
            {
                var first = types[i];
                var to = i;
                while (items[to].index != i)
                {
                    var from = items[to].index;
                    types[to] = types[from];
                    items[to].index = to;
                    to = from;
                }
                types[to] = first;
                items[to].index = to;
            }
        }
        if (rented != null)
        {
            BufferPool<sortItem>.Return(rented);
        }
    }

    // Go: slices.BinarySearchFunc(types, t, CompareTypes)
    internal static (int index, bool found) searchType(ReadOnlySpan<Type> types, Type t)
    {
        int low = 0, high = types.Length;
        while (low < high)
        {
            var middle = (int)((uint)(low + high) >> 1);
            var c = CompareTypes(types[middle], t);
            if (c == 0)
            {
                return (middle, true); // no other type compares equal
            }
            if (c < 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        return (low, false);
    }
}
