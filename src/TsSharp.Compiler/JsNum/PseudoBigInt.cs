// Ported from TypeScript v7.1.2: tsc/internal/jsnum/pseudobigint.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Globalization;
using System.Numerics;
using TsSharp.Core;

namespace TsSharp.JsNum;

/// <summary>
/// PseudoBigInt represents a JS-like bigint. The zero state of the struct (<c>default</c>) represents the value 0.
/// </summary>
/// <remarks>Equality is Go struct equality (<see cref="Negative"/> and <see cref="Base10Value"/>).</remarks>
public readonly struct PseudoBigInt : IEquatable<PseudoBigInt>
{
    /// <summary>true if the value is a non-zero negative number.</summary>
    public bool Negative { get; init; }

    /// <summary>
    /// The absolute value in base 10 with no leading zeros. The value zero is represented as an empty string.
    /// </summary>
    public string Base10Value
    {
        get => field ?? "";
        init;
    }

    public PseudoBigInt(bool negative, string base10Value)
    {
        Negative = negative;
        Base10Value = base10Value;
    }

    public string String()
    {
        PseudoBigInt value = this;
        if (value.Base10Value.Length == 0)
        {
            return "0";
        }
        if (value.Negative)
        {
            return "-" + value.Base10Value;
        }
        return value.Base10Value;
    }

    public override string ToString() => String();

    public int Sign()
    {
        PseudoBigInt value = this;
        if (value.Base10Value.Length == 0)
        {
            return 0;
        }
        if (value.Negative)
        {
            return -1;
        }
        return 1;
    }

    public int Compare(PseudoBigInt other)
    {
        PseudoBigInt value = this;
        int c = CmpCompare(value.Sign(), other.Sign());
        if (c != 0)
        {
            return c;
        }
        c = CmpCompare(value.Base10Value.Length, other.Base10Value.Length);
        if (c == 0)
        {
            c = StringUtil.CompareCodePoints(value.Base10Value, other.Base10Value);
        }
        if (value.Negative)
        {
            c = -c;
        }
        return c;
    }

    // cmp.Compare for ints: -1, 0 or +1.
    private static int CmpCompare(int x, int y) => x < y ? -1 : x > y ? 1 : 0;

    public bool Equals(PseudoBigInt other) => Negative == other.Negative && Base10Value == other.Base10Value;

    public override bool Equals(object? obj) => obj is PseudoBigInt other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Negative, Base10Value);

    public static bool operator ==(PseudoBigInt left, PseudoBigInt right) => left.Equals(right);

    public static bool operator !=(PseudoBigInt left, PseudoBigInt right) => !left.Equals(right);
}

public static partial class JsNumUtil
{
    public static PseudoBigInt NewPseudoBigInt(string value, bool negative)
    {
        value = value.TrimStart('0');
        return new PseudoBigInt(negative && value.Length != 0, value);
    }

    public static PseudoBigInt ParseValidBigInt(string text)
    {
        bool negative = text.StartsWith('-');
        if (negative)
        {
            text = text[1..];
        }
        return NewPseudoBigInt(ParsePseudoBigInt(text), negative);
    }

    public static string ParsePseudoBigInt(string stringValue)
    {
        if (stringValue.EndsWith('n'))
        {
            stringValue = stringValue[..^1];
        }
        char b1 = '\0';
        if (stringValue.Length > 1)
        {
            b1 = stringValue[1];
        }
        switch (b1)
        {
            case 'b':
            case 'B':
            case 'o':
            case 'O':
            case 'x':
            case 'X':
                // Not decimal.
                break;
            default:
                stringValue = stringValue.TrimStart('0');
                if (stringValue.Length == 0)
                {
                    return "0";
                }
                return stringValue;
        }
        (BigInteger bi, bool ok) = GoBig.SetStringBase0(stringValue);
        if (!ok)
        {
            throw new InvalidOperationException("Failed to parse big int: \"" + stringValue + "\"");
        }
        return bi.ToString(CultureInfo.InvariantCulture); // !!!
    }
}
