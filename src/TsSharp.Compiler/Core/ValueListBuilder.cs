// C#-only performance primitives (no Go counterpart).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace TsSharp.Core;

/// <summary>
/// A stack-only growable list for scratch data. Starts in a caller-provided buffer (typically
/// <c>stackalloc</c> or an <c>[InlineArray]</c>) and grows into arrays rented from <see cref="ArrayPool{T}.Shared"/>.
/// Always <see cref="Dispose"/> it (use <c>using</c>) so rented arrays are returned.
/// <code>
/// using var list = new ValueListBuilder&lt;int&gt;(stackalloc int[16]);
/// list.Append(1);
/// ReadOnlySpan&lt;int&gt; items = list.AsSpan();
/// </code>
/// </summary>
public ref struct ValueListBuilder<T>
{
    private Span<T> _span;
    private T[]? _arrayFromPool;
    private int _pos;

    public ValueListBuilder(Span<T> initialSpan)
    {
        _span = initialSpan;
        _arrayFromPool = null;
        _pos = 0;
    }

    /// <summary>Starts with a pooled array of at least <paramref name="capacity"/> elements.</summary>
    public ValueListBuilder(int capacity)
    {
        _arrayFromPool = capacity > 0 ? ArrayPool<T>.Shared.Rent(capacity) : null;
        _span = _arrayFromPool;
        _pos = 0;
    }

    public int Length
    {
        readonly get => _pos;
        set
        {
            Debug.Assert(value >= 0 && value <= _span.Length);
            _pos = value;
        }
    }

    public readonly int Capacity => _span.Length;

    public ref T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_pos)
            {
                ThrowIndexOutOfRange();
            }
            return ref _span[index];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append(T item)
    {
        int pos = _pos;
        Span<T> span = _span;
        if ((uint)pos < (uint)span.Length)
        {
            span[pos] = item;
            _pos = pos + 1;
        }
        else
        {
            AddWithResize(item);
        }
    }

    public void Append(scoped ReadOnlySpan<T> source)
    {
        if ((uint)(_pos + source.Length) > (uint)_span.Length)
        {
            Grow(_span.Length - _pos + source.Length);
        }
        source.CopyTo(_span[_pos..]);
        _pos += source.Length;
    }

    /// <summary>Reserves <paramref name="length"/> elements at the end and returns them for writing.</summary>
    public Span<T> AppendSpan(int length)
    {
        int origPos = _pos;
        if (origPos > _span.Length - length)
        {
            Grow(length);
        }
        _pos = origPos + length;
        return _span.Slice(origPos, length);
    }

    public void Insert(int index, T item)
    {
        if ((uint)index > (uint)_pos)
        {
            ThrowIndexOutOfRange();
        }
        if (_pos >= _span.Length)
        {
            Grow(1);
        }
        _span[index.._pos].CopyTo(_span[(index + 1)..]);
        _span[index] = item;
        _pos++;
    }

    public void RemoveAt(int index)
    {
        if ((uint)index >= (uint)_pos)
        {
            ThrowIndexOutOfRange();
        }
        _span[(index + 1).._pos].CopyTo(_span[index..]);
        _pos--;
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            _span[_pos] = default!;
        }
    }

    /// <summary>Removes and returns the last element.</summary>
    public T Pop()
    {
        if (_pos == 0)
        {
            ThrowIndexOutOfRange();
        }
        _pos--;
        T item = _span[_pos];
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            _span[_pos] = default!;
        }
        return item;
    }

    public void Clear()
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            _span[.._pos].Clear();
        }
        _pos = 0;
    }

    public readonly ReadOnlySpan<T> AsSpan() => _span[.._pos];

    public readonly Span<T> AsWritableSpan() => _span[.._pos];

    /// <summary>Copies the contents into a new array (empty arrays are shared).</summary>
    public readonly T[] ToArray() => _pos == 0 ? [] : _span[.._pos].ToArray();

    /// <summary>Copies the contents into a new <see cref="List{T}"/>.</summary>
    public readonly List<T> ToList()
    {
        var list = new List<T>(_pos);
        list.AddRange(_span[.._pos]);
        return list;
    }

    public void Dispose()
    {
        T[]? toReturn = _arrayFromPool;
        if (toReturn is not null)
        {
            _arrayFromPool = null;
            ArrayPool<T>.Shared.Return(toReturn, RuntimeHelpers.IsReferenceOrContainsReferences<T>());
        }
        _span = default;
        _pos = 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AddWithResize(T item)
    {
        Grow(1);
        _span[_pos] = item;
        _pos++;
    }

    private void Grow(int additionalCapacityRequired)
    {
        const int ArrayMaxLength = 0x7FFFFFC7; // Array.MaxLength
        int nextCapacity = Math.Max(_span.Length != 0 ? _span.Length * 2 : 4, _span.Length + additionalCapacityRequired);
        if ((uint)nextCapacity > ArrayMaxLength)
        {
            nextCapacity = Math.Max(Math.Max(_span.Length + 1, ArrayMaxLength), _span.Length);
        }
        T[] array = ArrayPool<T>.Shared.Rent(nextCapacity);
        _span[.._pos].CopyTo(array);

        T[]? toReturn = _arrayFromPool;
        _span = _arrayFromPool = array;
        if (toReturn is not null)
        {
            ArrayPool<T>.Shared.Return(toReturn, RuntimeHelpers.IsReferenceOrContainsReferences<T>());
        }
    }

    private static void ThrowIndexOutOfRange() => throw new IndexOutOfRangeException();
}

/// <summary>
/// A heap-allocatable growable list backed by <see cref="ArrayPool{T}.Shared"/> for longer-lived temporaries (fields,
/// values crossing <c>await</c>/lambdas) where <see cref="ValueListBuilder{T}"/> cannot be used. Call
/// <see cref="Dispose"/> to return the buffer.
/// </summary>
public sealed class PooledList<T> : IDisposable
{
    private T[] _items;
    private int _count;

    public PooledList(int capacity = 0)
    {
        _items = capacity > 0 ? ArrayPool<T>.Shared.Rent(capacity) : [];
    }

    public int Count => _count;

    public ref T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count)
            {
                throw new IndexOutOfRangeException();
            }
            return ref _items[index];
        }
    }

    public void Add(T item)
    {
        if (_count == _items.Length)
        {
            Grow(_count + 1);
        }
        _items[_count++] = item;
    }

    public void AddRange(ReadOnlySpan<T> items)
    {
        if (_count + items.Length > _items.Length)
        {
            Grow(_count + items.Length);
        }
        items.CopyTo(_items.AsSpan(_count));
        _count += items.Length;
    }

    public void Clear()
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            Array.Clear(_items, 0, _count);
        }
        _count = 0;
    }

    public ReadOnlySpan<T> AsSpan() => new(_items, 0, _count);

    public T[] ToArray() => _count == 0 ? [] : AsSpan().ToArray();

    public void Dispose()
    {
        T[] items = _items;
        _items = [];
        _count = 0;
        if (items.Length > 0)
        {
            ArrayPool<T>.Shared.Return(items, RuntimeHelpers.IsReferenceOrContainsReferences<T>());
        }
    }

    private void Grow(int min)
    {
        T[] array = ArrayPool<T>.Shared.Rent(Math.Max(min, _items.Length == 0 ? 4 : _items.Length * 2));
        Array.Copy(_items, array, _count);
        T[] old = _items;
        _items = array;
        if (old.Length > 0)
        {
            ArrayPool<T>.Shared.Return(old, RuntimeHelpers.IsReferenceOrContainsReferences<T>());
        }
    }
}
