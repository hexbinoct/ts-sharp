// Ported from TypeScript v7.1.2: tsc/internal/stringutil/compare.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Runtime.CompilerServices;
using System.Text;

namespace TsSharp.Core;

// NOTE (namespace): Go package `stringutil` lives in namespace TsSharp.Core rather than TsSharp.StringUtil.
// A namespace TsSharp.StringUtil would shadow the class name `StringUtil` for every caller inside TsSharp.*
// (C# name lookup finds the sibling namespace before any using-imported type), so `StringUtil.X(...)`, the
// spelling PORTING.md prescribes, would not compile. Files still live in the StringUtil/ folder.

/// <summary>Port of Go package <c>stringutil</c>. Go <c>Comparison</c> is a plain <c>int</c> (-1, 0, 1).</summary>
public static partial class StringUtil
{
    public const int ComparisonLessThan = -1;
    public const int ComparisonEqual = 0;
    public const int ComparisonGreaterThan = 1;

    /// <summary>Go: <c>strings.EqualFold(a, b)</c> (Unicode simple case folding).</summary>
    public static bool EquateStringCaseInsensitive(string a, string b) => EqualFold(a, b);

    public static bool EquateStringCaseSensitive(string a, string b) => a == b;

    private static readonly Func<string, string, bool> s_equateCaseInsensitive = EquateStringCaseInsensitive;
    private static readonly Func<string, string, bool> s_equateCaseSensitive = EquateStringCaseSensitive;

    public static Func<string, string, bool> GetStringEqualityComparer(bool ignoreCase) =>
        ignoreCase ? s_equateCaseInsensitive : s_equateCaseSensitive;

    public static int CompareStringsCaseInsensitive(string a, string b)
    {
        if (a == b)
        {
            return ComparisonEqual;
        }
        int ia = 0, ib = 0;
        while (true)
        {
            int ca = CharUtil.CodePointAt(a, ia, out int sa);
            int cb = CharUtil.CodePointAt(b, ib, out int sb);
            if (sa == 0)
            {
                if (sb == 0)
                {
                    return ComparisonEqual;
                }
                return ComparisonLessThan;
            }
            if (sb == 0)
            {
                return ComparisonGreaterThan;
            }
            int lca = CharUtil.ToLower(ca);
            int lcb = CharUtil.ToLower(cb);
            if (lca != lcb)
            {
                if (lca < lcb)
                {
                    return ComparisonLessThan;
                }
                return ComparisonGreaterThan;
            }
            ia += sa;
            ib += sb;
        }
    }

    /// <summary>Go: <c>strings.Compare(a, b)</c> — byte order of UTF-8, i.e. code point order.</summary>
    public static int CompareStringsCaseSensitive(string a, string b) => CompareCodePoints(a, b);

    private static readonly Comparison<string> s_compareCaseInsensitive = CompareStringsCaseInsensitive;
    private static readonly Comparison<string> s_compareCaseSensitive = CompareStringsCaseSensitive;

    public static Comparison<string> GetStringComparer(bool ignoreCase) =>
        ignoreCase ? s_compareCaseInsensitive : s_compareCaseSensitive;

    public static bool HasPrefix(string s, string prefix, bool caseSensitive)
    {
        if (caseSensitive)
        {
            return s.StartsWith(prefix, StringComparison.Ordinal);
        }
        if (prefix.Length > s.Length)
        {
            return false;
        }
        return EqualFold(s.AsSpan(0, prefix.Length), prefix);
    }

    public static bool HasSuffix(string s, string suffix, bool caseSensitive)
    {
        if (caseSensitive)
        {
            return s.EndsWith(suffix, StringComparison.Ordinal);
        }
        if (suffix.Length > s.Length)
        {
            return false;
        }
        return EqualFold(s.AsSpan(s.Length - suffix.Length), suffix);
    }

    public static bool HasPrefixAndSuffixWithoutOverlap(string s, string prefix, string suffix, bool caseSensitive)
    {
        if (prefix.Length + suffix.Length > s.Length)
        {
            return false;
        }
        return HasPrefix(s, prefix, caseSensitive) && HasSuffix(s, suffix, caseSensitive);
    }

    public static int CompareStringsCaseInsensitiveThenSensitive(string a, string b)
    {
        int cmp = CompareStringsCaseInsensitive(a, b);
        if (cmp != ComparisonEqual)
        {
            return cmp;
        }
        return CompareStringsCaseSensitive(a, b);
    }

    /// <summary>
    /// Case-insensitive comparison using toLowerCase() (ESLint <c>sort-imports</c> compatible).
    /// Go: <c>strings.Compare(strings.ToLower(a), strings.ToLower(b))</c>.
    /// </summary>
    public static int CompareStringsCaseInsensitiveEslintCompatible(string a, string b)
    {
        if (a == b)
        {
            return ComparisonEqual;
        }
        a = GoToLower(a);
        b = GoToLower(b);
        return CompareCodePoints(a, b);
    }

    // ---- C#-only helpers for Go standard-library string semantics -------------------------------------

    /// <summary>
    /// Compares two strings the way Go compares strings (<c>&lt;</c>, <c>strings.Compare</c>, <c>cmp.Compare</c>):
    /// by UTF-8 bytes, which equals Unicode code point order. Returns -1, 0 or 1.
    /// Differs from <see cref="string.CompareOrdinal(string, string)"/> only when a surrogate (pair) is compared
    /// with a BMP character in U+E000..U+FFFF.
    /// </summary>
    public static int CompareCodePoints(string? a, string? b)
    {
        if (ReferenceEquals(a, b))
        {
            return 0;
        }
        return CompareCodePoints(a.AsSpan(), b.AsSpan());
    }

    /// <inheritdoc cref="CompareCodePoints(string, string)"/>
    public static int CompareCodePoints(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        int i = a.CommonPrefixLength(b);
        if (i == a.Length)
        {
            return i == b.Length ? 0 : -1;
        }
        if (i == b.Length)
        {
            return 1;
        }
        int ca = a[i];
        int cb = b[i];
        if (ca >= 0xD800 && cb >= 0xD800)
        {
            // Rotate so that surrogates (which encode code points >= U+10000) sort after U+E000..U+FFFF.
            ca = FixupForCodePointOrder(ca);
            cb = FixupForCodePointOrder(cb);
        }
        return ca < cb ? -1 : 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FixupForCodePointOrder(int c) => c >= 0xE000 ? c - 0x800 : c + 0x2000;

    /// <summary>Go: <c>strings.EqualFold</c>. Two code points are equal under simple case folding.</summary>
    public static bool EqualFold(string a, string b) => EqualFold(a.AsSpan(), b.AsSpan());

    /// <inheritdoc cref="EqualFold(string, string)"/>
    public static bool EqualFold(ReadOnlySpan<char> s, ReadOnlySpan<char> t)
    {
        // Port of Go's strings.EqualFold over code points (lone surrogates compare as themselves; Go would see
        // U+FFFD for each invalid UTF-8 byte of its WTF-8 encoding).
        int i = 0, j = 0;
        while (i < s.Length && j < t.Length)
        {
            int sr, tr;
            if ((s[i] | t[j]) < CharUtil.RuneSelf)
            {
                sr = s[i++];
                tr = t[j++];
                if (sr == tr)
                {
                    continue;
                }
                if (tr < sr)
                {
                    (tr, sr) = (sr, tr);
                }
                // ASCII only, sr/tr must be upper/lower case
                if ('A' <= sr && sr <= 'Z' && tr == sr + 'a' - 'A')
                {
                    continue;
                }
                return false;
            }
            sr = CharUtil.CodePointAt(s, i, out int ss);
            tr = CharUtil.CodePointAt(t, j, out int ts);
            i += ss;
            j += ts;

            // If they match, keep going; if not, return false.

            // Easy case.
            if (tr == sr)
            {
                continue;
            }

            // Make sr < tr to simplify what follows.
            if (tr < sr)
            {
                (tr, sr) = (sr, tr);
            }
            // Fast check for ASCII.
            if (tr < CharUtil.RuneSelf)
            {
                // ASCII only, sr/tr must be upper/lower case
                if ('A' <= sr && sr <= 'Z' && tr == sr + 'a' - 'A')
                {
                    continue;
                }
                return false;
            }

            // General case. SimpleFold(x) returns the next equivalent rune > x or wraps around to smaller values.
            int r = CharUtil.SimpleFold(sr);
            while (r != sr && r < tr)
            {
                r = CharUtil.SimpleFold(r);
            }
            if (r == tr)
            {
                continue;
            }
            return false;
        }

        // One string is empty. Are both?
        return i == s.Length && j == t.Length;
    }

    /// <summary>Go: <c>strings.ToLower</c> (per-code-point simple lowercase mapping; ASCII fast path).</summary>
    public static string GoToLower(string s)
    {
        bool hasUpper = false;
        bool isAscii = true;
        foreach (char c in s)
        {
            if (c >= 0x80)
            {
                isAscii = false;
                break;
            }
            hasUpper |= c is >= 'A' and <= 'Z';
        }
        if (isAscii)
        {
            return hasUpper ? string.Create(s.Length, s, static (dst, src) =>
            {
                for (int i = 0; i < src.Length; i++)
                {
                    char c = src[i];
                    dst[i] = c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
                }
            }) : s;
        }
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length;)
        {
            int r = CharUtil.CodePointAt(s, i, out int size);
            CharUtil.AppendCodePoint(sb, CharUtil.ToLower(r));
            i += size;
        }
        return sb.ToString();
    }

    /// <summary>Go: <c>strings.ToUpper</c> (per-code-point simple uppercase mapping; ASCII fast path).</summary>
    public static string GoToUpper(string s)
    {
        bool hasLower = false;
        bool isAscii = true;
        foreach (char c in s)
        {
            if (c >= 0x80)
            {
                isAscii = false;
                break;
            }
            hasLower |= c is >= 'a' and <= 'z';
        }
        if (isAscii)
        {
            return hasLower ? string.Create(s.Length, s, static (dst, src) =>
            {
                for (int i = 0; i < src.Length; i++)
                {
                    char c = src[i];
                    dst[i] = c is >= 'a' and <= 'z' ? (char)(c - 32) : c;
                }
            }) : s;
        }
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length;)
        {
            int r = CharUtil.CodePointAt(s, i, out int size);
            CharUtil.AppendCodePoint(sb, CharUtil.ToUpper(r));
            i += size;
        }
        return sb.ToString();
    }
}
