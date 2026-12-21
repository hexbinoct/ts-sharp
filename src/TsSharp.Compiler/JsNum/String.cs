// Ported from TypeScript v7.1.2: tsc/internal/jsnum/string.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers;
using System.Globalization;
using System.Numerics;
using TsSharp.Core;

namespace TsSharp.JsNum;

public readonly partial struct Number
{
    // https://tc39.es/ecma262/2024/multipage/ecmascript-data-types-and-values.html#sec-numeric-types-number-tostring
    public string String()
    {
        Number n = this;
        if (n.IsNaN())
        {
            return "NaN";
        }
        if (n.IsInf())
        {
            if (n < 0)
            {
                return "-Infinity";
            }
            return "Infinity";
        }

        // Fast path: for safe integers, directly convert to string.
        if (JsNumUtil.MinSafeInteger <= n && n <= JsNumUtil.MaxSafeInteger)
        {
            long i = (long)n._value;
            if (i == n._value)
            {
                return i.ToString(CultureInfo.InvariantCulture);
            }
        }

        // Otherwise, the Go json package handles this correctly.
        return GoFloatFormat.FormatJsonFloat64(n._value);
    }
}

public static partial class JsNumUtil
{
    // https://tc39.es/ecma262/2024/multipage/abstract-operations.html#sec-stringtonumber
    public static Number FromString(string s) => FromString(s.AsSpan());

    /// <inheritdoc cref="FromString(string)"/>
    public static Number FromString(ReadOnlySpan<char> s)
    {
        // Implementing StringToNumber exactly as written in the spec involves
        // writing a parser, along with the conversion of the parsed AST into the
        // actual value.
        //
        // We've already implemented a number parser in the scanner, but we can't
        // import it here. We also do not have the conversion implemented since we
        // previously just wrote `+literal` and let the runtime handle it.
        //
        // The strategy below is to instead break the number apart and fix it up
        // such that Go's own parsing functionality can handle it. This won't be
        // the fastest method, but it saves us from writing the full parser and
        // conversion logic.

        // UTF16: every StrWhiteSpaceChar is in the BMP, so trimming per UTF-16 unit equals Go's per-rune TrimFunc.
        s = TrimStrWhiteSpace(s);

        if (s.IsEmpty)
        {
            return 0;
        }
        if (s.SequenceEqual("Infinity") || s.SequenceEqual("+Infinity"))
        {
            return Inf(1);
        }
        if (s.SequenceEqual("-Infinity"))
        {
            return Inf(-1);
        }

        // UTF16: number runes are all ASCII, so any non-ASCII rune (or surrogate unit) fails either way.
        foreach (char r in s)
        {
            if (!IsNumberRune(r))
            {
                return NaN();
            }
        }

        (Number n, bool ok) = TryParseInt(s);
        if (ok)
        {
            return n;
        }

        // Cut this off first so we can ensure -0 is returned as -0.
        bool negative = s.StartsWith('-');
        if (negative)
        {
            s = s[1..];
        }

        if (!negative && s.StartsWith('+'))
        {
            s = s[1..];
        }

        // utf8.DecodeRuneInString on "" yields RuneError, which is neither a digit nor '.'.
        if (s.IsEmpty || (!StringUtil.IsDigit(s[0]) && s[0] != '.'))
        {
            return NaN();
        }

        double f = ParseFloatString(s);
        if (double.IsNaN(f))
        {
            return NaN();
        }

        double sign = 1.0;
        if (negative)
        {
            sign = -1.0;
        }
        return Math.CopySign(f, sign);
    }

    /// <summary>IsNumericLiteralName reports whether name is the canonical string form of a number.</summary>
    public static bool IsNumericLiteralName(string name)
    {
        // The intent of numeric names is that
        //     - they are names with text in a numeric form, and that
        //     - setting properties/indexing with them is always equivalent to doing so with the numeric literal 'numLit',
        //         acquired by applying the abstract 'ToNumber' operation on the name's text.
        //
        // The subtlety is in the latter portion, as we cannot reliably say that anything that looks like a numeric literal is a numeric name.
        // In fact, it is the case that the text of the name must be equal to 'ToString(numLit)' for this to hold.
        //
        // Consider the property name '"0xF00D"'. When one indexes with '0xF00D', they are actually indexing with the value of 'ToString(0xF00D)'
        // according to the ECMAScript specification, so it is actually as if the user indexed with the string '"61453"'.
        // Thus, the text of all numeric literals equivalent to '61543' such as '0xF00D', '0xf00D', '0170015', etc. are not valid numeric names
        // because their 'ToString' representation is not equal to their original text.
        // This is motivated by ECMA-262 sections 9.3.1, 9.8.1, 11.1.5, and 11.2.1.
        //
        // Here, we test whether 'ToString(ToNumber(name))' is exactly equal to 'name'.
        // The '+' prefix operator is equivalent here to applying the abstract ToNumber operation.
        // Applying the 'toString()' method on a number gives us the abstract ToString operation on a number.
        //
        // Note that this accepts the values 'Infinity', '-Infinity', and 'NaN', and that this is intentional.
        // This is desired behavior, because when indexing with them as numeric entities, you are indexing
        // with the strings '"Infinity"', '"-Infinity"', and '"NaN"' respectively.
        return FromString(name).String() == name;
    }

    // strings.TrimFunc(s, isStrWhiteSpace)
    private static ReadOnlySpan<char> TrimStrWhiteSpace(ReadOnlySpan<char> s)
    {
        int start = 0;
        while (start < s.Length && IsStrWhiteSpace(s[start]))
        {
            start++;
        }
        int end = s.Length;
        while (end > start && IsStrWhiteSpace(s[end - 1]))
        {
            end--;
        }
        return s[start..end];
    }

    internal static bool IsStrWhiteSpace(int r)
    {
        // This is different than stringutil.IsWhiteSpaceLike.

        // https://tc39.es/ecma262/2024/multipage/ecmascript-language-lexical-grammar.html#prod-LineTerminator
        // https://tc39.es/ecma262/2024/multipage/ecmascript-language-lexical-grammar.html#prod-WhiteSpace

        switch (r)
        {
            // LineTerminator
            case '\n':
            case '\r':
            case 0x2028:
            case 0x2029:
                return true;
            // WhiteSpace
            case '\t':
            case '\v':
            case '\f':
            case 0xFEFF:
                return true;
        }

        // WhiteSpace
        return IsZs(r);
    }

    // unicode.Is(unicode.Zs, r). Go's Zs table (unchanged since Unicode 6.x): U+0020, U+00A0, U+1680,
    // U+2000..U+200A, U+202F, U+205F, U+3000.
    private static bool IsZs(int r) =>
        r is 0x0020 or 0x00A0 or 0x1680 or (>= 0x2000 and <= 0x200A) or 0x202F or 0x205F or 0x3000;

    internal static (Number value, bool ok) TryParseInt(ReadOnlySpan<char> s)
    {
        long i = 0;
        bool err = false;
        bool hasIntResult = false;

        if (s.Length > 2)
        {
            ReadOnlySpan<char> prefix = s[..2];
            ReadOnlySpan<char> rest = s[2..];
            if (prefix.SequenceEqual("0b") || prefix.SequenceEqual("0B"))
            {
                if (!IsAllBinaryDigits(rest))
                {
                    return (NaN(), true);
                }
                (i, err) = ParseInt64(rest, 2);
                hasIntResult = true;
            }
            else if (prefix.SequenceEqual("0o") || prefix.SequenceEqual("0O"))
            {
                if (!IsAllOctalDigits(rest))
                {
                    return (NaN(), true);
                }
                (i, err) = ParseInt64(rest, 8);
                hasIntResult = true;
            }
            else if (prefix.SequenceEqual("0x") || prefix.SequenceEqual("0X"))
            {
                if (!IsAllHexDigits(rest))
                {
                    return (NaN(), true);
                }
                (i, err) = ParseInt64(rest, 16);
                hasIntResult = true;
            }
        }

        if (!hasIntResult)
        {
            // StringToNumber does not parse leading zeros as octal.
            s = TrimLeadingZeros(s);
            if (!IsAllDigits(s))
            {
                return (0, false);
            }
            (i, err) = ParseInt64(s, 10);
            hasIntResult = true;
        }

        if (hasIntResult && !err)
        {
            return (i, true);
        }

        // Using this to parse large integers.
        (BigInteger bi, bool ok) = GoBig.SetStringBase0(s);
        if (!ok)
        {
            return (NaN(), true);
        }

        double f = GoBig.ToFloat64(bi);
        return (f, true);
    }

    // strconv.ParseInt(s, base, 64). Callers have already checked that s consists of valid digits only, so besides
    // the empty string (ErrSyntax) the only error is ErrRange (|value| > MaxInt64).
    private static (long value, bool err) ParseInt64(ReadOnlySpan<char> s, int @base)
    {
        if (s.IsEmpty)
        {
            return (0, true);
        }
        ulong n = 0;
        foreach (char c in s)
        {
            int d = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'z' => c - 'a' + 10,
                >= 'A' and <= 'Z' => c - 'A' + 10,
                _ => int.MaxValue,
            };
            if (d >= @base)
            {
                return (0, true);
            }
            ulong next = unchecked(n * (ulong)@base + (ulong)d);
            if (n > (ulong)long.MaxValue / (ulong)@base || next > long.MaxValue)
            {
                return (long.MaxValue, true);
            }
            n = next;
        }
        return ((long)n, false);
    }

    private static double ParseFloatString(ReadOnlySpan<char> s)
    {
        bool hasDot, hasExp = false;

        // <a>
        // <a>.<b>
        // <a>.<b>e<c>
        // <a>e<c>
        ReadOnlySpan<char> a, b = default, c = default;

        int dot = s.IndexOf('.');
        hasDot = dot >= 0;
        if (hasDot)
        {
            a = s[..dot];
            ReadOnlySpan<char> rest = s[(dot + 1)..];
            // <a>.<b>
            // <a>.<b>e<c>
            hasExp = CutAny(rest, out b, out c);
        }
        else
        {
            // <a>
            // <a>e<c>
            hasExp = CutAny(s, out a, out c);
        }

        int capacity = a.Length + b.Length + c.Length + 3;
        char[]? rented = null;
        Span<char> sb = capacity <= 256 ? stackalloc char[256] : (rented = ArrayPool<char>.Shared.Rent(capacity));
        try
        {
            int len = 0;

            if (a.IsEmpty)
            {
                if (hasDot && b.IsEmpty)
                {
                    return double.NaN;
                }
                if (hasExp && c.IsEmpty)
                {
                    return double.NaN;
                }
                sb[len++] = '0';
            }
            else
            {
                a = TrimLeadingZeros(a);
                if (!IsAllDigits(a))
                {
                    return double.NaN;
                }
                a.CopyTo(sb[len..]);
                len += a.Length;
            }

            if (hasDot)
            {
                sb[len++] = '.';
                if (b.IsEmpty)
                {
                    sb[len++] = '0';
                }
                else
                {
                    b = TrimTrailingZeros(b);
                    if (!IsAllDigits(b))
                    {
                        return double.NaN;
                    }
                    b.CopyTo(sb[len..]);
                    len += b.Length;
                }
            }

            bool emptyExponent = false;
            if (hasExp)
            {
                sb[len++] = 'e';

                bool negative = c.StartsWith('-');
                if (negative)
                {
                    c = c[1..];
                    sb[len++] = '-';
                }
                else if (c.StartsWith('+'))
                {
                    c = c[1..];
                }
                c = TrimLeadingZeros(c);
                if (!IsAllDigits(c))
                {
                    return double.NaN;
                }
                c.CopyTo(sb[len..]);
                len += c.Length;
                emptyExponent = c.IsEmpty;
            }

            return StringToFloat64(sb[..len], emptyExponent);
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    // cutAny(s, "eE") (before, after, found); spans cannot be tuple elements, so before/after are out parameters.
    private static bool CutAny(ReadOnlySpan<char> s, out ReadOnlySpan<char> before, out ReadOnlySpan<char> after)
    {
        int i = s.IndexOfAny('e', 'E');
        if (i >= 0)
        {
            // The cut set is ASCII, so the matched rune is one UTF-16 unit (Go: utf8.DecodeRuneInString size 1).
            before = s[..i];
            after = s[(i + 1)..];
            return true;
        }
        before = s;
        after = default;
        return false;
    }

    private static ReadOnlySpan<char> TrimLeadingZeros(ReadOnlySpan<char> s)
    {
        if (s.StartsWith('0'))
        {
            s = s.TrimStart('0');
            if (s.IsEmpty)
            {
                return "0";
            }
        }
        return s;
    }

    private static ReadOnlySpan<char> TrimTrailingZeros(ReadOnlySpan<char> s)
    {
        if (s.EndsWith('0'))
        {
            s = s.TrimEnd('0');
            if (s.IsEmpty)
            {
                return "0";
            }
        }
        return s;
    }

    // strconv.ParseFloat(s, 64), where s is always of the canonical form `D+(.D+)?(e-?D*)?` built by
    // ParseFloatString: the only syntax error possible is an empty exponent ("1e"), which yields NaN; out-of-range
    // values give ±Inf (ErrRange, value returned) or round to zero/subnormal. .NET Core 3.0+ parsing is correctly
    // rounded (IEEE 754) for any number of digits and any exponent, like Go's.
    private static double StringToFloat64(ReadOnlySpan<char> s, bool emptyExponent)
    {
        if (emptyExponent)
        {
            return double.NaN;
        }
        if (double.TryParse(s, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out double f))
        {
            return f;
        }
        return double.NaN;
    }

    private static bool IsAllDigits(ReadOnlySpan<char> s)
    {
        foreach (char r in s)
        {
            if (!StringUtil.IsDigit(r))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsAllBinaryDigits(ReadOnlySpan<char> s)
    {
        foreach (char r in s)
        {
            if (r != '0' && r != '1')
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsAllOctalDigits(ReadOnlySpan<char> s)
    {
        foreach (char r in s)
        {
            if (!StringUtil.IsOctalDigit(r))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsAllHexDigits(ReadOnlySpan<char> s)
    {
        foreach (char r in s)
        {
            if (!StringUtil.IsHexDigit(r))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsNumberRune(int r)
    {
        if (StringUtil.IsDigit(r))
        {
            return true;
        }

        if ('a' <= r && r <= 'f')
        {
            return true;
        }

        if ('A' <= r && r <= 'F')
        {
            return true;
        }

        switch (r)
        {
            case '.':
            case '-':
            case '+':
            case 'x':
            case 'X':
            case 'o':
            case 'O':
                return true;
        }

        return false;
    }
}
