// C#-only performance primitive (no Go counterpart).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace TsSharp.Core;

/// <summary>
/// <see cref="ArrayPool{T}.Shared"/> for scratch buffers, except that arrays over <see cref="MaxPooledBytes"/> are
/// allocated fresh and dropped on <see cref="Return"/>. Go allocates a fresh buffer per file read, hash or write and
/// its GC reclaims it. The shared pool instead keeps one array per size bucket in every thread that returned one (plus
/// per-core stacks) for the life of the process, unless memory pressure is high: for file-sized buffers (a 16 MB array
/// for hashing checker.ts, the ladder of 1-8 MB arrays below it) that was 24-32 MB of live heap on TypeScript 6
/// (docs/BENCHMARKS.md, "Lane 24E: peak memory"). Small buffers keep the pool's speed.
/// </summary>
internal static class BufferPool<T>
{
    /// <summary>The largest array (in bytes) that goes back to the shared pool.</summary>
    internal const int MaxPooledBytes = 1 << 20;

    /// <summary>The largest length that is rented from and returned to the shared pool (a power of two, so every
    /// array the pool hands out up to it is returned, and none above it).</summary>
    internal static readonly int MaxPooledLength = MaxPooledBytes / Unsafe.SizeOf<T>();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static T[] Rent(int minimumLength) =>
        minimumLength <= MaxPooledLength ? ArrayPool<T>.Shared.Rent(minimumLength) : GC.AllocateUninitializedArray<T>(minimumLength);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Return(T[] array, bool clearArray = false)
    {
        if (array.Length <= MaxPooledLength)
        {
            ArrayPool<T>.Shared.Return(array, clearArray);
        }
    }
}

internal static class BufferPool
{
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
