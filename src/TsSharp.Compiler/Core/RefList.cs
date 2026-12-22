// C#-only performance primitives (no Go counterpart).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TsSharp.Core;

/// <summary>
/// A growable list of references for hot appended slices (Go: <c>s = append(s, x)</c>, <c>s = s[:len(s)-1]</c>).
/// A store into a <c>T[]</c> whose element type is not sealed (the checker's <c>Type</c>, <c>TypeMapper</c>, ...)
/// normally calls the runtime's covariant array-store check (<c>StelemRef</c>, a cast-cache lookup, because the array
/// might really be a <c>U[]</c> for a subtype U); <see cref="System.Collections.Generic.List{T}.Add"/> pays it on every
/// call. This list allocates its backing array itself, as exactly <c>T[]</c>, so its stores skip the check.
/// </summary>
public sealed class RefList<T> where T : class?
{
    private T[] _items;
    private int _count;

    public RefList() => _items = [];

    public RefList(int capacity) => _items = capacity == 0 ? [] : new T[capacity];

    public int Count => _count;

    public T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count)
            {
                ThrowIndexOutOfRange();
            }
            return _items[index];
        }
        set
        {
            if ((uint)index >= (uint)_count)
            {
                ThrowIndexOutOfRange();
            }
            Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_items), index) = value;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(T item)
    {
        var items = _items;
        var count = _count;
        if ((uint)count < (uint)items.Length)
        {
            Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(items), count) = item;
            _count = count + 1;
        }
        else
        {
            AddWithResize(item);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AddWithResize(T item)
    {
        var grown = new T[Math.Max(4, _items.Length * 2)];
        Array.Copy(_items, grown, _count);
        _items = grown;
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(grown), _count) = item;
        _count++;
    }

    /// <summary>Removes the last element (Go: <c>s[len(s)-1] = nil; s = s[:len(s)-1]</c>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RemoveLast()
    {
        var count = _count - 1;
        if (count < 0)
        {
            ThrowIndexOutOfRange();
        }
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_items), count) = null!;
        _count = count;
    }

    public void RemoveRange(int index, int count)
    {
        if ((uint)index > (uint)_count || (uint)count > (uint)(_count - index))
        {
            ThrowIndexOutOfRange();
        }
        Array.Copy(_items, index + count, _items, index, _count - index - count);
        Array.Clear(_items, _count - count, count);
        _count -= count;
    }

    public void Clear()
    {
        Array.Clear(_items, 0, _count);
        _count = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<T> AsSpan() => new(_items, 0, _count);

    public T[] ToArray() => _count == 0 ? [] : AsSpan().ToArray();

    public ReadOnlySpan<T>.Enumerator GetEnumerator() => AsSpan().GetEnumerator();

    [DoesNotReturn]
    private static void ThrowIndexOutOfRange() => throw new IndexOutOfRangeException();
}

public static partial class CoreUtil
{
    /// <summary>The elements of a possibly-null list (Go: a nil slice is empty).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ReadOnlySpan<T> AsSpan<T>(RefList<T>? list) where T : class? => list is null ? default : list.AsSpan();
}
