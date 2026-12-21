// C#-only helpers replacing Go's unicode/utf8 and unicode (casing) packages for UTF-16 text.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Runtime.CompilerServices;
using System.Text;

namespace TsSharp.Core;

/// <summary>
/// UTF-16 replacements for Go's <c>unicode/utf8</c> decoding helpers. Code points are <c>int</c> (Go <c>rune</c>).
/// Lone surrogates decode to themselves (as in JavaScript), never to U+FFFD.
/// </summary>
public static partial class CharUtil
{
    /// <summary>Go: <c>utf8.RuneError</c>.</summary>
    public const int RuneError = 0xFFFD;

    /// <summary>Go: <c>utf8.RuneSelf</c>; code units below this are single-unit ASCII.</summary>
    public const int RuneSelf = 0x80;

    /// <summary>Go: <c>unicode.MaxRune</c>.</summary>
    public const int MaxRune = 0x10FFFF;

    /// <summary>
    /// Go: <c>utf8.DecodeRuneInString(text[pos:])</c>. Returns the code point at <paramref name="pos"/> and its
    /// length in UTF-16 units (1 or 2). At or past the end returns <see cref="RuneError"/> with size 0.
    /// A lone surrogate is returned as-is with size 1.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CodePointAt(string text, int pos, out int size) => CodePointAt(text.AsSpan(), pos, out size);

    /// <inheritdoc cref="CodePointAt(string, int, out int)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CodePointAt(ReadOnlySpan<char> text, int pos, out int size)
    {
        if ((uint)pos >= (uint)text.Length)
        {
            size = 0;
            return RuneError;
        }
        char c = text[pos];
        if (char.IsHighSurrogate(c) && pos + 1 < text.Length)
        {
            char d = text[pos + 1];
            if (char.IsLowSurrogate(d))
            {
                size = 2;
                return char.ConvertToUtf32(c, d);
            }
        }
        size = 1;
        return c;
    }

    /// <summary>
    /// Go: <c>utf8.DecodeLastRuneInString(text[:end])</c>. Returns the code point ending at <paramref name="end"/>
    /// and its length in UTF-16 units. For an empty prefix returns <see cref="RuneError"/> with size 0.
    /// </summary>
    public static int CodePointBefore(ReadOnlySpan<char> text, int end, out int size)
    {
        if (end <= 0 || end > text.Length)
        {
            size = 0;
            return RuneError;
        }
        char d = text[end - 1];
        if (char.IsLowSurrogate(d) && end >= 2)
        {
            char c = text[end - 2];
            if (char.IsHighSurrogate(c))
            {
                size = 2;
                return char.ConvertToUtf32(c, d);
            }
        }
        size = 1;
        return d;
    }

    /// <inheritdoc cref="CodePointBefore(ReadOnlySpan{char}, int, out int)"/>
    public static int CodePointBefore(string text, int end, out int size) => CodePointBefore(text.AsSpan(), end, out size);

    /// <summary>Number of UTF-16 units needed for <paramref name="codePoint"/> (Go: <c>utf8.RuneLen</c> analogue).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CharSize(int codePoint) => codePoint >= 0x10000 ? 2 : 1;

    /// <summary>Go: <c>utf8.RuneCountInString</c> — number of code points (lone surrogates count as one).</summary>
    public static int CodePointCount(ReadOnlySpan<char> text)
    {
        int count = 0;
        for (int i = 0; i < text.Length; count++)
        {
            CodePointAt(text, i, out int size);
            i += size;
        }
        return count;
    }

    /// <summary>Go: <c>utf8.RuneLen(r)</c> — the length of the code point in UTF-8 bytes (-1 if invalid).</summary>
    public static int Utf8Len(int r)
    {
        if (r < 0) return -1;
        if (r < 0x80) return 1;
        if (r < 0x800) return 2;
        if (r is >= 0xD800 and <= 0xDFFF) return -1;
        if (r < 0x10000) return 3;
        if (r <= MaxRune) return 4;
        return -1;
    }

    /// <summary>Go: <c>string(r)</c>. Lone surrogates are kept (JS semantics); invalid values give U+FFFD.</summary>
    public static string FromCodePoint(int r)
    {
        if ((uint)r < 0x10000)
        {
            return ((char)r).ToString();
        }
        if (r <= MaxRune)
        {
            return char.ConvertFromUtf32(r);
        }
        return "\uFFFD";
    }

    /// <summary>Go: <c>strings.Builder.WriteRune(r)</c> (lone surrogates are kept, invalid values give U+FFFD).</summary>
    public static void AppendCodePoint(StringBuilder sb, int r)
    {
        if ((uint)r < 0x10000)
        {
            sb.Append((char)r);
        }
        else if (r <= MaxRune)
        {
            r -= 0x10000;
            sb.Append((char)(0xD800 + (r >> 10)));
            sb.Append((char)(0xDC00 + (r & 0x3FF)));
        }
        else
        {
            sb.Append('\uFFFD');
        }
    }

    private const int UpperCase = 0;
    private const int LowerCase = 1;
    private const int TitleCase = 2;
    private const int UpperLower = MaxRune + 1; // (Cannot be a valid delta.)

    /// <summary>Go: <c>unicode.ToLower(r)</c> — exact port using Go's own case tables (see GoUnicodeCase.Generated.cs).</summary>
    public static int ToLower(int r)
    {
        if (r < 0x80)
        {
            return r is >= 'A' and <= 'Z' ? r + ('a' - 'A') : r;
        }
        return GoTo(LowerCase, r).mapped;
    }

    /// <summary>Go: <c>unicode.ToUpper(r)</c> — exact port using Go's own case tables.</summary>
    public static int ToUpper(int r)
    {
        if (r < 0x80)
        {
            return r is >= 'a' and <= 'z' ? r - ('a' - 'A') : r;
        }
        return GoTo(UpperCase, r).mapped;
    }

    /// <summary>Go: <c>unicode.ToTitle(r)</c>.</summary>
    public static int ToTitle(int r)
    {
        if (r < 0x80)
        {
            return r is >= 'a' and <= 'z' ? r - ('a' - 'A') : r;
        }
        return GoTo(TitleCase, r).mapped;
    }

    /// <summary>Go: <c>unicode.to(_case, r, CaseRanges)</c>.</summary>
    private static (int mapped, bool found) GoTo(int @case, int r)
    {
        ReadOnlySpan<int> caseRange = GoCaseRanges;
        int lo = 0;
        int hi = caseRange.Length / 5;
        while (lo < hi)
        {
            int m = (int)((uint)(lo + hi) >> 1);
            int crLo = caseRange[m * 5], crHi = caseRange[m * 5 + 1];
            if (crLo <= r && r <= crHi)
            {
                int delta = caseRange[m * 5 + 2 + @case];
                if (delta > MaxRune)
                {
                    // In an Upper-Lower sequence, which always starts with an UpperCase letter, even offsets from the
                    // start are upper case and odd ones lower; set or clear the low bit of the offset.
                    return (crLo + (((r - crLo) & ~1) | (@case & 1)), true);
                }
                return (r + delta, true);
            }
            if (r < crLo)
            {
                hi = m;
            }
            else
            {
                lo = m + 1;
            }
        }
        return (r, false);
    }

    /// <summary>
    /// Go: <c>unicode.SimpleFold(r)</c> — the next rune (wrapping) in r's simple case-folding orbit.
    /// </summary>
    public static int SimpleFold(int r)
    {
        if (r < 0 || r > MaxRune)
        {
            return r;
        }
        if (r < GoAsciiFold.Length)
        {
            return GoAsciiFold[r];
        }
        // Consult caseOrbit table for special cases.
        ReadOnlySpan<int> orbit = GoCaseOrbit;
        int lo = 0;
        int hi = orbit.Length / 2;
        while (lo < hi)
        {
            int m = (int)((uint)(lo + hi) >> 1);
            int from = orbit[m * 2];
            if (from < r)
            {
                lo = m + 1;
            }
            else
            {
                hi = m;
            }
        }
        if (lo < orbit.Length / 2 && orbit[lo * 2] == r)
        {
            return orbit[lo * 2 + 1];
        }
        // No folding specified: a one- or two-element class of r, ToLower(r) and ToUpper(r).
        if (GoTo(LowerCase, r) is (int l, true))
        {
            if (l != r)
            {
                return l;
            }
            return ToUpper(r);
        }
        return r;
    }

    /// <summary>Go: <c>unicode.IsUpper</c> (approximated with .NET's Unicode category data).</summary>
    public static bool IsUpper(int r)
    {
        if (r < 0x80) return r is >= 'A' and <= 'Z';
        if (!Rune.IsValid(r)) return false;
        return Rune.IsUpper(new Rune(r));
    }

    /// <summary>Go: <c>unicode.IsLower</c> (approximated with .NET's Unicode category data).</summary>
    public static bool IsLower(int r)
    {
        if (r < 0x80) return r is >= 'a' and <= 'z';
        if (!Rune.IsValid(r)) return false;
        return Rune.IsLower(new Rune(r));
    }

    /// <summary>Go: <c>unicode.IsLetter</c> (approximated with .NET's Unicode category data).</summary>
    public static bool IsLetter(int r)
    {
        if (r < 0x80) return r is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
        if (!Rune.IsValid(r)) return false;
        return Rune.IsLetter(new Rune(r));
    }

    /// <summary>Go: <c>unicode.IsDigit</c> (decimal digit, category Nd).</summary>
    public static bool IsUnicodeDigit(int r)
    {
        if (r < 0x80) return r is >= '0' and <= '9';
        if (!Rune.IsValid(r)) return false;
        return Rune.IsDigit(new Rune(r));
    }

    /// <summary>Go: <c>unicode.IsSpace</c>.</summary>
    public static bool IsSpace(int r)
    {
        if (r <= 0xFF)
        {
            return r is '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or 0x85 or 0xA0;
        }
        if (!Rune.IsValid(r)) return false;
        return Rune.IsWhiteSpace(new Rune(r));
    }

    /// <summary>
    /// Go: <c>unicode.Is(table, r)</c> for a table converted to flat (Lo, Hi, Stride) triples by
    /// scripts/convert_go_tables.py.
    /// </summary>
    public static bool IsInRangeTable(ReadOnlySpan<ushort> r16, ReadOnlySpan<uint> r32, int r)
    {
        if (r16.Length > 0 && (uint)r <= r16[^2])
        {
            return Is16(r16, (ushort)r);
        }
        if (r32.Length > 0 && r >= (int)r32[0])
        {
            return Is32(r32, (uint)r);
        }
        return false;
    }

    private static bool Is16(ReadOnlySpan<ushort> ranges, ushort r)
    {
        // Same membership result as Go's linear/binary search split (the result is search-order independent).
        int lo = 0;
        int hi = ranges.Length / 3;
        while (lo < hi)
        {
            int m = (int)((uint)(lo + hi) >> 1);
            ushort rlo = ranges[m * 3], rhi = ranges[m * 3 + 1], stride = ranges[m * 3 + 2];
            if (rlo <= r && r <= rhi)
            {
                return stride == 1 || (r - rlo) % stride == 0;
            }
            if (r < rlo)
            {
                hi = m;
            }
            else
            {
                lo = m + 1;
            }
        }
        return false;
    }

    private static bool Is32(ReadOnlySpan<uint> ranges, uint r)
    {
        int lo = 0;
        int hi = ranges.Length / 3;
        while (lo < hi)
        {
            int m = (int)((uint)(lo + hi) >> 1);
            uint rlo = ranges[m * 3], rhi = ranges[m * 3 + 1], stride = ranges[m * 3 + 2];
            if (rlo <= r && r <= rhi)
            {
                return stride == 1 || (r - rlo) % stride == 0;
            }
            if (r < rlo)
            {
                hi = m;
            }
            else
            {
                lo = m + 1;
            }
        }
        return false;
    }
}
