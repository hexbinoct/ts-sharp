// Ported from Go 1.26.3 (the toolchain tsgo v7.1.2 is built with): src/encoding/json/internal/jsonwire/encode.go
// (AppendFloat, which json.Marshal uses for float64) and the shortest-digit layouts of src/strconv/ftoa.go
// (fmtE/fmtF with precision -1).
// Copyright (c) 2009 The Go Authors. All rights reserved. Use of this source code is governed by a BSD-style
// license (https://go.dev/LICENSE).
using System;
using System.Globalization;
using TsSharp.Core;

namespace TsSharp.JsNum;

internal static class GoFloatFormat
{
    /// <summary>
    /// <c>json.Marshal(float64)</c> for a finite value: the shortest decimal that round-trips, in <c>%f</c> layout when
    /// 1e-6 &lt;= |v| &lt; 1e21 (or v is zero), otherwise <c>%e</c> layout with "e-09" cleaned up to "e-9". This is
    /// exactly ECMAScript Number::toString for finite non-zero values.
    /// </summary>
    internal static string FormatJsonFloat64(double v)
    {
        Debug.Assert(double.IsFinite(v));

        // The shortest round-trip digits. Go uses Ryū (strconv.ryuFtoaShortest); .NET Core 3.0+ "R" is also the
        // shortest round-tripping digit string, choosing the closest one when several exist (verified bit-for-bit
        // against Node's Number::toString on millions of random doubles; see the jsnum tests).
        Span<char> digits = stackalloc char[32];
        (int nd, int dp) = ShortestDigits(v, digits);

        double abs = Math.Abs(v);
        bool fmtE = abs != 0 && (abs < 1e-6 || abs >= 1e21);

        Span<char> dst = stackalloc char[64];
        int n = 0;
        if (double.IsNegative(v))
        {
            dst[n++] = '-';
        }

        if (fmtE)
        {
            // %e: -d.ddddde±dd
            int prec = nd - 1;
            // first digit
            dst[n++] = nd == 0 ? '0' : digits[0];
            // .moredigits
            if (prec > 0)
            {
                dst[n++] = '.';
                int i = 1;
                int m = Math.Min(nd, prec + 1);
                if (i < m)
                {
                    digits[i..m].CopyTo(dst[n..]);
                    n += m - i;
                    i = m;
                }
                for (; i <= prec; i++)
                {
                    dst[n++] = '0';
                }
            }
            // e±
            dst[n++] = 'e';
            int exp = dp - 1;
            if (nd == 0)
            {
                // special case: 0 has exponent 0
                exp = 0;
            }
            char ch = '+';
            if (exp < 0)
            {
                ch = '-';
                exp = -exp;
            }
            dst[n++] = ch;
            // dd or ddd
            if (exp < 10)
            {
                dst[n++] = '0';
                dst[n++] = (char)(exp + '0');
            }
            else if (exp < 100)
            {
                dst[n++] = (char)(exp / 10 + '0');
                dst[n++] = (char)(exp % 10 + '0');
            }
            else
            {
                dst[n++] = (char)(exp / 100 + '0');
                dst[n++] = (char)(exp / 10 % 10 + '0');
                dst[n++] = (char)(exp % 10 + '0');
            }

            // Clean up e-09 to e-9.
            if (n >= 4 && dst[n - 4] == 'e' && dst[n - 3] == '-' && dst[n - 2] == '0')
            {
                dst[n - 2] = dst[n - 1];
                n--;
            }
        }
        else
        {
            // %f: -ddddddd.ddddd
            int prec = Math.Max(nd - dp, 0);
            // integer, padded with zeros as needed.
            if (dp > 0)
            {
                int m = Math.Min(nd, dp);
                digits[..m].CopyTo(dst[n..]);
                n += m;
                for (; m < dp; m++)
                {
                    dst[n++] = '0';
                }
            }
            else
            {
                dst[n++] = '0';
            }
            // fraction
            if (prec > 0)
            {
                dst[n++] = '.';
                for (int i = 1; i <= prec; i++)
                {
                    char ch = '0';
                    int j = dp + i - 1;
                    if (0 <= j && j < nd)
                    {
                        ch = digits[j];
                    }
                    dst[n++] = ch;
                }
            }
        }

        return new string(dst[..n]);
    }

    /// <summary>
    /// Shortest round-trip decimal digits of |v| in Go's <c>decimalSlice</c> convention: value = 0.d1d2...dnd × 10^dp,
    /// no leading or trailing zeros (nd == 0 for zero).
    /// </summary>
    internal static (int nd, int dp) ShortestDigits(double v, Span<char> digits)
    {
        Span<char> buf = stackalloc char[40];
        bool ok = Math.Abs(v).TryFormat(buf, out int written, "R", CultureInfo.InvariantCulture);
        Debug.Assert(ok);
        ReadOnlySpan<char> s = buf[..written];

        // .NET's layout is d[.ddd] or d[.ddd]E±x (it may also produce a plain integer or 0.000ddd form).
        int exp10 = 0;
        int ePos = s.IndexOf('E');
        if (ePos >= 0)
        {
            exp10 = int.Parse(s[(ePos + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            s = s[..ePos];
        }
        int intLen = s.IndexOf('.');
        if (intLen < 0)
        {
            intLen = s.Length;
        }

        int nd = 0;
        int leadingZeros = 0;
        foreach (char c in s)
        {
            if (c == '.')
            {
                continue;
            }
            Debug.Assert(c is >= '0' and <= '9');
            if (nd == 0 && c == '0')
            {
                leadingZeros++;
                continue;
            }
            digits[nd++] = c;
        }
        while (nd > 0 && digits[nd - 1] == '0')
        {
            nd--;
        }
        int dp = nd == 0 ? 0 : intLen + exp10 - leadingZeros;
        return (nd, dp);
    }
}
