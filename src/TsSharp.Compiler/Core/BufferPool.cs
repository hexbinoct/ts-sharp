// C#-only performance primitive (no Go counterpart).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace TsSharp.Core;

/// <summary>
/// <see cref="ArrayPool{T}.Shared"/> for scratch buffers, except that arrays over <see cref="MaxPooledBytes"/> are
/// allocated fresh and dropped on <see cref="Return"/>. Go allocates a fresh buffer per file read, hash or write and
/// its GC reclaims it. The shared pool instead keeps one array per size bucket in every thread that returned one (plus
/// per-core stacks) for the life of the process, unless memory pressure is high: for file-sized buffers (a 16 MB array
/// for hashing checker.ts, the ladder of 1-8 MB arrays below it) that was 24-32 MB of live heap on TypeScript 6
/// (docs/BENCHMARKS.md, "Lane 24E: peak memory"). Small buffers keep the pool's speed.
/// <para>
/// Arrays over <see cref="SharedMaxBytes"/> are kept here instead, in one stack for each size that all threads use. In the shared
/// pool each thread kept its own, up to 2 MB of them, and nothing can take them away again: in a build of many projects that was
/// half of what survived the first one (docs/LESS-GARBAGE.md). The lock costs nothing next to filling a buffer of that size.
/// </para>
/// </summary>
internal static class BufferPool<T>
{
    /// <summary>The largest array (in bytes) that comes from the shared pool.</summary>
    internal const int SharedMaxBytes = 16 << 10;

    /// <summary>The largest array (in bytes) that goes back to the shared pool.</summary>
    internal const int MaxPooledBytes = 1 << 20;

    /// <summary>The largest length that is rented from and returned to the shared pool (a power of two, so every
    /// array the pool hands out up to it is returned, and none above it).</summary>
    internal static readonly int MaxPooledLength = 1 << BitOperations.Log2((uint)(MaxPooledBytes / Unsafe.SizeOf<T>()));

    private static readonly int s_sharedMaxLength = 1 << BitOperations.Log2((uint)(SharedMaxBytes / Unsafe.SizeOf<T>()));

    /// <summary>As many of each size as threads can fill at the same time; more are dropped.</summary>
    private static readonly int s_maxPerSize = Environment.ProcessorCount;

    private static readonly Lock s_lock = new();

    /// <summary>For each size the free arrays, those of <c>s_sharedMaxLength &lt;&lt; (i + 1)</c> elements at index i. The last one is used first.</summary>
    private static readonly List<T[]>[] s_free = createLists();

    private static List<T[]>[] createLists()
    {
        var lists = new List<T[]>[BitOperations.Log2((uint)(MaxPooledBytes / SharedMaxBytes))];
        for (int i = 0; i < lists.Length; i++)
        {
            lists[i] = [];
        }
        return lists;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static T[] Rent(int minimumLength) => minimumLength <= s_sharedMaxLength ? ArrayPool<T>.Shared.Rent(minimumLength) : rentLarge(minimumLength);

    private static T[] rentLarge(int minimumLength)
    {
        if (minimumLength > MaxPooledLength)
        {
            return GC.AllocateUninitializedArray<T>(minimumLength);
        }
        int size = BitOperations.Log2((uint)(minimumLength - 1) / (uint)s_sharedMaxLength);
        lock (s_lock)
        {
            var free = s_free[size];
            if (free.Count != 0)
            {
                var array = free[^1];
                free.RemoveAt(free.Count - 1);
                return array;
            }
        }
        return GC.AllocateUninitializedArray<T>(s_sharedMaxLength << (size + 1));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Return(T[] array, bool clearArray = false)
    {
        if (array.Length <= s_sharedMaxLength)
        {
            ArrayPool<T>.Shared.Return(array, clearArray);
        }
        else if (array.Length <= MaxPooledLength)
        {
            returnLarge(array, clearArray);
        }
    }

    private static void returnLarge(T[] array, bool clearArray)
    {
        if (clearArray)
        {
            Array.Clear(array);
        }
        int size = BitOperations.Log2((uint)(array.Length - 1) / (uint)s_sharedMaxLength);
        TsSharp.Core.Debug.Assert(array.Length == s_sharedMaxLength << (size + 1), "An array that was not rented here");
        lock (s_lock)
        {
            if (s_free[size].Count < s_maxPerSize)
            {
                s_free[size].Add(array);
            }
        }
    }

    /// <summary>Forgets the arrays that nobody uses now, except for those in the shared pool.</summary>
    internal static void Trim()
    {
        lock (s_lock)
        {
            foreach (var list in s_free)
            {
                list.Clear();
            }
        }
    }
}

internal static class BufferPool
{
    /// <summary>Forgets the large buffers of text that nobody uses now: at the end of a project, or before a long wait.</summary>
    internal static void Trim()
    {
        BufferPool<byte>.Trim();
        BufferPool<char>.Trim();
    }

    /// <summary>
    /// Encodes <paramref name="s"/> as UTF-8 into a buffer from <see cref="BufferPool{T}"/> (return it there). Small
    /// strings use a pooled buffer of the maximum byte count; large ones an exact-size array, which is not pooled.
    /// </summary>
    internal static byte[] RentUtf8(ReadOnlySpan<char> s, out int length)
    {
        int max = Encoding.UTF8.GetMaxByteCount(s.Length);
        byte[] buffer = BufferPool<byte>.Rent(max <= BufferPool<byte>.MaxPooledLength ? max : Encoding.UTF8.GetByteCount(s));
        length = Encoding.UTF8.GetBytes(s, buffer);
        return buffer;
    }
}
