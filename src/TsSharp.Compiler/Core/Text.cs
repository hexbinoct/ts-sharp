// Ported from TypeScript v7.1.2: tsc/internal/core/text.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Runtime.CompilerServices;

namespace TsSharp.Core;

// Go `type TextPos int32` is represented as a plain `int` (a UTF-16 code-unit offset; see DESIGN.md).

/// <summary>
/// A half-open text range [Pos, End) in UTF-16 code units (Go: <c>core.TextRange</c>, two int32 fields).
/// Go accessor methods <c>Pos()</c>, <c>End()</c>, <c>Len()</c> are properties here.
/// </summary>
public readonly struct TextRange : IEquatable<TextRange>
{
    private readonly int _pos;
    private readonly int _end;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TextRange(int pos, int end)
    {
        _pos = pos;
        _end = end;
    }

    /// <summary>Go: <c>core.NewTextRange</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TextRange NewTextRange(int pos, int end) => new(pos, end);

    /// <summary>Go: <c>core.UndefinedTextRange()</c> — [-1, -1).</summary>
    public static TextRange UndefinedTextRange() => new(-1, -1);

    public int Pos
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _pos;
    }

    public int End
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _end;
    }

    public int Len
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _end - _pos;
    }

    public bool IsValid() => _pos >= 0 || _end >= 0;

    public bool Contains(int pos) => pos >= _pos && pos < _end;

    public bool ContainsInclusive(int pos) => pos >= _pos && pos <= _end;

    public bool ContainsExclusive(int pos) => _pos < pos && pos < _end;

    public TextRange WithPos(int pos) => new(pos, _end);

    public TextRange WithEnd(int end) => new(_pos, end);

    public bool ContainedBy(TextRange t2) => t2._pos <= _pos && t2._end >= _end;

    public bool Overlaps(TextRange t2)
    {
        int start = Math.Max(_pos, t2._pos);
        int end = Math.Min(_end, t2._end);
        return start < end;
    }

    /// <summary>Similar to <see cref="Overlaps"/>, but treats touching ranges as intersecting: [0, 5) intersects [5, 10).</summary>
    public bool Intersects(TextRange t2)
    {
        int start = Math.Max(_pos, t2._pos);
        int end = Math.Min(_end, t2._end);
        return start <= end;
    }

    public bool Equals(TextRange other) => _pos == other._pos && _end == other._end;

    public override bool Equals(object? obj) => obj is TextRange other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_pos, _end);

    public static bool operator ==(TextRange left, TextRange right) => left.Equals(right);

    public static bool operator !=(TextRange left, TextRange right) => !left.Equals(right);

    public override string ToString() => $"[{_pos}, {_end})";
}

public static partial class CoreUtil
{
    /// <summary>Go: <c>core.NewTextRange</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TextRange NewTextRange(int pos, int end) => new(pos, end);

    /// <summary>Go: <c>core.UndefinedTextRange</c>.</summary>
    public static TextRange UndefinedTextRange() => new(-1, -1);

    public static int CompareTextRanges(TextRange r1, TextRange r2)
    {
        int c = r1.Pos - r2.Pos;
        if (c != 0)
        {
            return c;
        }
        return r1.End - r2.End;
    }
}
