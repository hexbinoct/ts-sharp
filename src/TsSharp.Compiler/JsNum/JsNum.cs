// Ported from TypeScript v7.1.2: tsc/internal/jsnum/jsnum.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Numerics;

namespace TsSharp.JsNum;

/// <summary>
/// A JS-like number (Go <c>type Number float64</c>).
/// </summary>
/// <remarks>
/// All operations that can be performed directly on this type (arithmetic, comparison, conversion from
/// <see cref="double"/>) behave as they would in JavaScript; anything else must go through this type's methods,
/// not <see cref="Math"/> or <see cref="double"/> formatting/parsing.
/// <list type="bullet">
/// <item><c>==</c>, <c>!=</c>, <c>&lt;</c>, ... are IEEE comparisons, exactly like Go's on <c>float64</c>
/// (<c>NaN != NaN</c>, <c>0 == -0</c>).</item>
/// <item><see cref="Equals(Number)"/>/<see cref="GetHashCode"/> follow <see cref="double.Equals(double)"/>
/// (NaN equals NaN, <c>0</c> equals <c>-0</c>) so the type is usable as a dictionary key; <see cref="CompareTo"/>
/// matches Go's <c>cmp.Compare</c> on <c>float64</c> (NaN sorts first, <c>-0 == 0</c>).</item>
/// <item>Go <c>Number(x)</c> conversions from numeric values are the implicit conversion from <see cref="double"/>
/// (integers convert through the standard numeric conversions, rounding to nearest like Go);
/// Go <c>float64(n)</c> is the explicit conversion to <see cref="double"/>.</item>
/// <item>Go has no <c>%</c> on floats, so neither does this type: use <see cref="Remainder"/>.</item>
/// </list>
/// </remarks>
public readonly partial struct Number : IEquatable<Number>, IComparable<Number>
{
    private readonly double _value;

    public Number(double value) => _value = value;

    public static implicit operator Number(double value) => new(value);

    public static explicit operator double(Number n) => n._value;

    public static Number operator +(Number x) => x;
    public static Number operator -(Number x) => new(-x._value);
    public static Number operator +(Number x, Number y) => new(x._value + y._value);
    public static Number operator -(Number x, Number y) => new(x._value - y._value);
    public static Number operator *(Number x, Number y) => new(x._value * y._value);
    public static Number operator /(Number x, Number y) => new(x._value / y._value);

    public static bool operator ==(Number x, Number y) => x._value == y._value;
    public static bool operator !=(Number x, Number y) => x._value != y._value;
    public static bool operator <(Number x, Number y) => x._value < y._value;
    public static bool operator >(Number x, Number y) => x._value > y._value;
    public static bool operator <=(Number x, Number y) => x._value <= y._value;
    public static bool operator >=(Number x, Number y) => x._value >= y._value;

    public bool Equals(Number other) => _value.Equals(other._value);

    public override bool Equals(object? obj) => obj is Number other && Equals(other);

    public override int GetHashCode() => _value.GetHashCode();

    public int CompareTo(Number other) => _value.CompareTo(other._value);

    public override string ToString() => String();

    public bool IsNaN() => double.IsNaN(_value);

    public bool IsInf() => double.IsInfinity(_value);

    // https://tc39.es/ecma262/2024/multipage/abstract-operations.html#sec-touint32
    internal uint ToUint32()
    {
        // The only difference between ToUint32 and ToInt32 is the interpretation of the bits.
        return unchecked((uint)ToInt32());
    }

    // https://tc39.es/ecma262/2024/multipage/abstract-operations.html#sec-toint32
    internal int ToInt32()
    {
        double x = _value;

        // Fast path: if the number is in the range (-2^31, 2^32), i.e. an SMI,
        // then we don't need to do any special mapping.
        // (An out-of-range conversion yields some int32 value in both Go and C#; it can never compare equal to x.)
        int smi = unchecked((int)x);
        if (smi == x)
        {
            return smi;
        }

        // 2. If number is not finite or number is either +0𝔽 or -0𝔽, return +0𝔽.
        // Zero was covered by the test above.
        if (JsNumUtil.IsNonFinite(x))
        {
            return 0;
        }

        // Let int be truncate(ℝ(number)).
        x = Math.Truncate(x);
        // Let int32bit be int modulo 2**32.
        x = GoMath.Mod(x, 4294967296.0);
        // If int32bit ≥ 2**31, return 𝔽(int32bit - 2**32); otherwise return 𝔽(int32bit).
        return unchecked((int)(long)x);
    }

    internal uint ToShiftCount() => ToUint32() & 31;

    // https://tc39.es/ecma262/2024/multipage/ecmascript-data-types-and-values.html#sec-numeric-types-number-signedRightShift
    public Number SignedRightShift(Number y) => ToInt32() >> (int)y.ToShiftCount();

    // https://tc39.es/ecma262/2024/multipage/ecmascript-data-types-and-values.html#sec-numeric-types-number-unsignedRightShift
    public Number UnsignedRightShift(Number y) => ToUint32() >> (int)y.ToShiftCount();

    // https://tc39.es/ecma262/2024/multipage/ecmascript-data-types-and-values.html#sec-numeric-types-number-leftShift
    public Number LeftShift(Number y) => ToInt32() << (int)y.ToShiftCount();

    // https://tc39.es/ecma262/2024/multipage/ecmascript-data-types-and-values.html#sec-numeric-types-number-bitwiseNOT
    public Number BitwiseNOT() => ~ToInt32();

    // The below are implemented by https://tc39.es/ecma262/2024/multipage/ecmascript-data-types-and-values.html#sec-numberbitwiseop.

    // https://tc39.es/ecma262/2024/multipage/ecmascript-data-types-and-values.html#sec-numeric-types-number-bitwiseOR
    public Number BitwiseOR(Number y) => ToInt32() | y.ToInt32();

    // https://tc39.es/ecma262/2024/multipage/ecmascript-data-types-and-values.html#sec-numeric-types-number-bitwiseAND
    public Number BitwiseAND(Number y) => ToInt32() & y.ToInt32();

    // https://tc39.es/ecma262/2024/multipage/ecmascript-data-types-and-values.html#sec-numeric-types-number-bitwiseXOR
    public Number BitwiseXOR(Number y) => ToInt32() ^ y.ToInt32();

    internal Number Trunc() => Math.Truncate(_value);

    public Number Floor() => Math.Floor(_value);

    public Number Abs() => Math.Abs(_value);

    // https://tc39.es/ecma262/2024/multipage/ecmascript-data-types-and-values.html#sec-numeric-types-number-remainder
    public Number Remainder(Number d)
    {
        Number n = this;
        if (n.IsNaN() || d.IsNaN())
        {
            return JsNumUtil.NaN();
        }
        if (n.IsInf())
        {
            return JsNumUtil.NaN();
        }
        if (d.IsInf())
        {
            return n;
        }
        if (d == 0)
        {
            return JsNumUtil.NaN();
        }
        if (n == 0)
        {
            return n;
        }
        return GoMath.Mod(n._value, d._value);
    }

    // https://tc39.es/ecma262/2024/multipage/ecmascript-data-types-and-values.html#sec-numeric-types-number-exponentiate
    public Number Exponentiate(Number exponent)
    {
        Number @base = this;
        if ((@base == 1 || @base == -1) && exponent.IsInf())
        {
            return JsNumUtil.NaN();
        }
        if (@base == 1 && exponent.IsNaN())
        {
            return JsNumUtil.NaN();
        }

        double b = @base._value;
        double e = exponent._value;

        // For integer base ** integer exponent where the result exceeds 53 bits,
        // math.Pow can be off by multiple ULPs vs JS engines. Use exact big.Int
        // arithmetic and IEEE 754 round-to-nearest-even conversion instead.
        // The ES spec (§6.1.6.1.3) says exponentiate returns an
        // "implementation-approximated" value, so engines are allowed to differ.
        // This won't exactly match every engine (V8's fdlibm-compiled pow can
        // round halfway ties differently), but will always be within 1 ULP
        // (unit in the last place, i.e. the least significant bit of the result).
        // The upper bound is exclusive because MaxInt64 rounds to 2^63 as a float64.
        if (b >= -9223372036854775808.0 && b < 9223372036854775808.0 /* 0x1p63 */ && b == Math.Truncate(b) &&
            e >= 0 && e < 9223372036854775808.0 /* 0x1p63 */ && e == Math.Truncate(e) && !double.IsInfinity(e))
        {
            double magnitude = e * GoMath.Log2(Math.Abs(b));
            if (magnitude > 53 && magnitude <= GoMath.Log2(double.MaxValue))
            {
                // new(big.Int).Exp(big.NewInt(int64(b)), big.NewInt(int64(e)), nil); here 2 <= |b| so e <= 1024.
                BigInteger ri = BigInteger.Pow(new BigInteger((long)b), (int)(long)e);
                // new(big.Float).SetPrec(256).SetInt(ri).Float64()
                return GoBig.ToFloat64ViaPrecision(ri, 256);
            }
        }

        return GoMath.Pow(b, e);
    }
}

public static partial class JsNumUtil
{
    public static readonly Number MaxSafeInteger = 9007199254740991.0; // 1<<53 - 1
    public static readonly Number MinSafeInteger = -MaxSafeInteger;

    // Go's math.NaN() bit pattern (a positive quiet NaN), rather than .NET's double.NaN (0xFFF8000000000000).
    private static readonly double s_goNaN = BitConverter.UInt64BitsToDouble(0x7FF8000000000001UL);

    internal static readonly Number NegativeZero = -0.0;

    public static Number NaN() => s_goNaN;

    public static Number Inf(int sign) => sign >= 0 ? double.PositiveInfinity : double.NegativeInfinity;

    internal static bool IsNonFinite(double x)
    {
        // This is equivalent to checking `math.IsNaN(x) || math.IsInf(x, 0)` in one operation.
        const ulong mask = 0x7FF0000000000000UL;
        return (BitConverter.DoubleToUInt64Bits(x) & mask) == mask;
    }
}
