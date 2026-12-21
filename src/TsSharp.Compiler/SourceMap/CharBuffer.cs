// Ported from TypeScript v7.1.2: tsc/internal/sourcemap (support type; no Go counterpart)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Runtime.CompilerServices;

namespace TsSharp.SourceMap;

/// <summary>
/// A growable char buffer (Go: <c>strings.Builder</c> / <c>[]byte</c> append buffers). It is a mutable struct meant to
/// live in a field or local and be passed by <c>ref</c>; it writes chars directly (no per-segment strings). It grows
/// with plain GC arrays: a generator's buffer lives as long as the generator and has no disposal point.
/// </summary>
internal struct CharBuffer
{
    private char[]? _chars;
    private int _length;

    public CharBuffer(int capacity) => _chars = capacity > 0 ? new char[capacity] : null;

    public readonly int Length => _length;

    public readonly ReadOnlySpan<char> AsSpan() => _chars is null ? default : _chars.AsSpan(0, _length);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append(char c)
    {
        char[]? chars = _chars;
        int length = _length;
        if (chars is not null && (uint)length < (uint)chars.Length)
        {
            chars[length] = c;
            _length = length + 1;
            return;
        }
        GrowAndAppend(c);
    }

    public void Append(scoped ReadOnlySpan<char> value)
    {
        if (value.Length == 0)
        {
            return;
        }
        value.CopyTo(GetSpan(value.Length));
        _length += value.Length;
    }

    public void Append(string value) => Append(value.AsSpan());

    /// <summary>Returns a writable span of at least <paramref name="sizeHint"/> chars at the end; call <see cref="Advance"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<char> GetSpan(int sizeHint)
    {
        if (_chars is null || _chars.Length - _length < sizeHint)
        {
            Grow(sizeHint);
        }
        return _chars.AsSpan(_length);
    }

    public void Advance(int count) => _length += count;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowAndAppend(char c)
    {
        Grow(1);
        _chars![_length++] = c;
    }

    private void Grow(int additional)
    {
        int required = _length + additional;
        int newCapacity = Math.Max(required, Math.Max(16, (_chars?.Length ?? 0) * 2));
        char[] newChars = new char[newCapacity];
        AsSpan().CopyTo(newChars);
        _chars = newChars;
    }

    public override readonly string ToString() => _length == 0 ? "" : new string(_chars!, 0, _length);
}
