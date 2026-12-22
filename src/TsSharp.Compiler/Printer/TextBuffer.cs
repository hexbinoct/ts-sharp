// C#-only: pooled, span-appending text buffer used by the printer's text writers (Go: strings.Builder).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Runtime.CompilerServices;
using TsSharp.Core;

namespace TsSharp.Printing;

/// <summary>
/// A growable <see cref="char"/> buffer rented from <see cref="BufferPool{T}"/> (Go: <c>strings.Builder</c>).
/// Appends spans and single/repeated chars without intermediate strings; <see cref="ToString"/> materializes (and caches)
/// the text once. <see cref="Clear"/> keeps the rented array so pooled writers reuse it, unless it is file-sized.
/// </summary>
public sealed class TextBuffer : IDisposable
{
    private char[] _chars;
    private int _length;
    private string? _cached;

    public TextBuffer(int capacity = 256)
    {
        _chars = BufferPool<char>.Rent(Math.Max(capacity, 16));
    }

    public int Length => _length;

    public ReadOnlySpan<char> AsSpan() => new(_chars, 0, _length);

    public ReadOnlySpan<char> AsSpan(int start) => new(_chars, start, _length - start);

    /// <summary>The last character, or -1 when empty.</summary>
    public int LastChar => _length == 0 ? -1 : _chars[_length - 1];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append(ReadOnlySpan<char> s)
    {
        if (s.Length == 0)
        {
            return;
        }
        _cached = null;
        if (s.Length > _chars.Length - _length)
        {
            Grow(s.Length);
        }
        s.CopyTo(new Span<char>(_chars, _length, _chars.Length - _length));
        _length += s.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append(char c)
    {
        _cached = null;
        if (_length == _chars.Length)
        {
            Grow(1);
        }
        _chars[_length++] = c;
    }

    /// <summary>Appends <paramref name="c"/> <paramref name="count"/> times (indentation without allocating a string).</summary>
    public void Append(char c, int count)
    {
        if (count <= 0)
        {
            return;
        }
        _cached = null;
        if (count > _chars.Length - _length)
        {
            Grow(count);
        }
        new Span<char>(_chars, _length, count).Fill(c);
        _length += count;
    }

    /// <summary>Go: <c>strings.Builder.Grow</c>.</summary>
    public void EnsureCapacity(int additional)
    {
        if (additional > _chars.Length - _length)
        {
            Grow(additional);
        }
    }

    private void Grow(int additional)
    {
        var newSize = Math.Max(checked(_length + additional), _chars.Length * 2);
        var next = BufferPool<char>.Rent(newSize);
        new ReadOnlySpan<char>(_chars, 0, _length).CopyTo(next);
        BufferPool<char>.Return(_chars);
        _chars = next;
    }

    /// <summary>Go: <c>strings.Builder.Reset</c>. Keeps the rented array for the next file, except a file-sized one
    /// (over <see cref="BufferPool{T}.MaxPooledBytes"/>), which Reset drops as Go does: a pooled emit writer that once
    /// printed checker.js would otherwise hold its 8 MB buffer for the rest of the emit.</summary>
    public void Clear()
    {
        _length = 0;
        _cached = null;
        if (_chars.Length > BufferPool<char>.MaxPooledLength)
        {
            _chars = BufferPool<char>.Rent(256);
        }
    }

    public override string ToString() => _cached ??= new string(_chars, 0, _length);

    public void Dispose()
    {
        var chars = _chars;
        _chars = [];
        _length = 0;
        _cached = null;
        if (chars.Length != 0)
        {
            BufferPool<char>.Return(chars);
        }
    }
}
