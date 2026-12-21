// Ported from Go 1.26.3 (the toolchain tsgo v7.1.2 is built with): the parts of src/math/big that jsnum uses —
// Int.SetString(s, 0) (intconv.go scanSign/Int.scan, natconv.go nat.scan), Int.Float64 (int.go) and
// Float.SetPrec(p).SetInt(x).Float64() (float.go), on top of System.Numerics.BigInteger.
// Copyright (c) 2009 The Go Authors. All rights reserved. Use of this source code is governed by a BSD-style
// license (https://go.dev/LICENSE).
using System;
using System.Numerics;

namespace TsSharp.JsNum;

internal static class GoBig
{
    /// <summary>
    /// <c>new(big.Int).SetString(s, 0)</c>: optional sign, then a <c>0b</c>/<c>0B</c>/<c>0o</c>/<c>0O</c>/<c>0x</c>/<c>0X</c>
    /// prefix, a bare <c>0</c> prefix (octal), or decimal; <c>_</c> may separate digits (and follow a base prefix).
    /// The entire string must be consumed.
    /// </summary>
    internal static (BigInteger value, bool ok) SetStringBase0(ReadOnlySpan<char> s)
    {
        int pos = 0;

        // scanSign
        if (pos >= s.Length)
        {
            return (BigInteger.Zero, false); // io.EOF
        }
        bool neg = false;
        if (s[pos] == '-')
        {
            neg = true;
            pos++;
        }
        else if (s[pos] == '+')
        {
            pos++;
        }

        // nat.scan(r, 0, false)

        // prev encodes the previously seen char: it is one
        // of '_', '0' (a digit), or '.' (anything else). A
        // valid separator '_' may only occur after a digit
        // and if base == 0.
        char prev = '.';
        bool invalSep = false;
        int count = 0;

        // one char look-ahead
        bool eof = pos >= s.Length;
        char ch = eof ? '\0' : s[pos++];

        // Determine actual base.
        int b = 10;
        char prefix = '\0';
        if (!eof && ch == '0')
        {
            prev = '0';
            count = 1;
            eof = pos >= s.Length;
            ch = eof ? '\0' : s[pos++];
            if (!eof)
            {
                // possibly one of 0b, 0B, 0o, 0O, 0x, 0X
                switch (ch)
                {
                    case 'b':
                    case 'B':
                        (b, prefix) = (2, 'b');
                        break;
                    case 'o':
                    case 'O':
                        (b, prefix) = (8, 'o');
                        break;
                    case 'x':
                    case 'X':
                        (b, prefix) = (16, 'x');
                        break;
                    default:
                        (b, prefix) = (8, '0');
                        break;
                }
                count = 0; // prefix is not counted
                if (prefix != '0')
                {
                    eof = pos >= s.Length;
                    ch = eof ? '\0' : s[pos++];
                }
            }
        }

        // Convert string. (Digits are accumulated in chunks of up to 15 into a ulong, then folded into z.)
        BigInteger z = BigInteger.Zero;
        ulong di = 0;
        ulong bn = 1;
        int i = 0;
        bool unconsumed = false;
        while (!eof)
        {
            if (ch == '_')
            {
                if (prev != '0')
                {
                    invalSep = true;
                }
                prev = '_';
            }
            else
            {
                // convert rune into digit value d1
                int d1;
                if (ch is >= '0' and <= '9')
                {
                    d1 = ch - '0';
                }
                else if (ch is >= 'a' and <= 'z')
                {
                    d1 = ch - 'a' + 10;
                }
                else if (ch is >= 'A' and <= 'Z')
                {
                    d1 = ch - 'A' + 10;
                }
                else
                {
                    d1 = int.MaxValue;
                }
                if (d1 >= b)
                {
                    unconsumed = true; // ch does not belong to number anymore
                    break;
                }
                prev = '0';
                count++;

                di = di * (ulong)b + (ulong)d1;
                bn *= (ulong)b;
                i++;
                if (i == 15)
                {
                    z = z * bn + di;
                    di = 0;
                    bn = 1;
                    i = 0;
                }
            }

            eof = pos >= s.Length;
            ch = eof ? '\0' : s[pos++];
        }

        if (i > 0)
        {
            z = z * bn + di;
        }

        bool err = false;
        // other errors take precedence over invalid separators
        if (invalSep || prev == '_')
        {
            err = true; // errInvalSep
        }

        if (count == 0)
        {
            // no digits found
            if (prefix == '0')
            {
                // there was only the octal prefix 0 (possibly followed by separators and digits > 7);
                // interpret as decimal 0
                z = BigInteger.Zero;
            }
            else
            {
                err = true; // errNoDigits
            }
        }

        if (err)
        {
            return (BigInteger.Zero, false);
        }

        // setFromScanner: entire content must have been consumed
        if (unconsumed)
        {
            return (BigInteger.Zero, false);
        }

        return (neg ? -z : z, true); // 0 has no sign
    }

    /// <summary><c>x.Float64()</c> for a <c>*big.Int</c>: the nearest float64 (ties to even), ±Inf on overflow.</summary>
    internal static double ToFloat64(BigInteger x) => RoundToFloat64(x.Sign < 0, BigInteger.Abs(x));

    /// <summary>
    /// <c>new(big.Float).SetPrec(prec).SetInt(x).Float64()</c>: x is first rounded to <paramref name="prec"/> bits
    /// (ToNearestEven), then to float64 (ToNearestEven) — i.e. with double rounding when x has more than
    /// <paramref name="prec"/> significant bits.
    /// </summary>
    internal static double ToFloat64ViaPrecision(BigInteger x, int prec)
    {
        BigInteger mag = BigInteger.Abs(x);
        (BigInteger mant, int shift) = RoundToBits(mag, prec);
        return RoundToFloat64(x.Sign < 0, mant << shift);
    }

    private static double RoundToFloat64(bool negative, BigInteger mag)
    {
        if (mag.IsZero)
        {
            return 0;
        }
        (BigInteger mant, int shift) = RoundToBits(mag, 53);
        // mant < 2**53; the value is mant × 2**shift, whose exponent (as 1.f × 2**e) is bitlen(mant) - 1 + shift.
        long bitLen = (long)mant.GetBitLength();
        double result;
        if (bitLen - 1 + shift > 1023)
        {
            result = double.PositiveInfinity;
        }
        else
        {
            result = Math.ScaleB((double)(ulong)mant, shift); // exact: mant fits in 53 bits and the result is normal
        }
        return negative ? -result : result;
    }

    // Rounds a non-negative integer to at most `bits` significant bits (round half to even), returning m and s such
    // that the rounded value is m × 2**s.
    private static (BigInteger mant, int shift) RoundToBits(BigInteger mag, int bits)
    {
        long len = (long)mag.GetBitLength();
        if (len <= bits)
        {
            return (mag, 0);
        }
        int shift = (int)(len - bits);
        BigInteger mant = mag >> shift;
        BigInteger rem = mag - (mant << shift);
        BigInteger half = BigInteger.One << (shift - 1);
        int c = rem.CompareTo(half);
        if (c > 0 || (c == 0 && !mant.IsEven))
        {
            mant += 1;
            if (mant.GetBitLength() > bits)
            {
                mant >>= 1;
                shift++;
            }
        }
        return (mant, shift);
    }
}
