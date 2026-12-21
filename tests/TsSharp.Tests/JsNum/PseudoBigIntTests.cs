// Ported from TypeScript v7.1.2: tsc/internal/jsnum/pseudobigint_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.JsNum;
using Xunit;
using static TsSharp.JsNum.JsNumUtil;

namespace TsSharp.Tests.JsNum;

public class PseudoBigIntTests
{
    private static List<Number> TestNumbers()
    {
        var testNumbers = new List<Number>();
        for (long i = 0; i < 1000; i++)
        {
            testNumbers.Add(i);
        }
        for (int bits = 0; bits < 53; bits++)
        {
            testNumbers.Add(1L << bits);
            testNumbers.Add((1L << bits) - 1);
        }
        return testNumbers;
    }

    [Fact]
    public void ParsePseudoBigInt_StripBase10Strings()
    {
        foreach (Number testNumber in TestNumbers())
        {
            for (int leadingZeros = 0; leadingZeros < 10; leadingZeros++)
            {
                Assert.Equal(
                    testNumber.String(),
                    ParsePseudoBigInt(new string('0', leadingZeros) + testNumber.String() + "n"));
            }
        }
    }

    [Theory]
    // binary
    [InlineData("0b0n", "0")]
    [InlineData("0b1n", "1")]
    [InlineData("0b1010n", "10")]
    [InlineData("0b1010_0101n", "165")]
    [InlineData("0B1101n", "13")] // uppercase prefix
    // octal
    [InlineData("0o0n", "0")]
    [InlineData("0o7n", "7")]
    [InlineData("0o755n", "493")]
    [InlineData("0o7_5_5n", "493")]
    [InlineData("0O12n", "10")] // uppercase prefix
    // hex
    [InlineData("0x0n", "0")]
    [InlineData("0xFn", "15")]
    [InlineData("0xFFn", "255")]
    [InlineData("0xF_Fn", "255")]
    [InlineData("0X1Fn", "31")] // uppercase prefix
    // Not in the Go tests (expected values from Go's big.Int.SetString(s, 0)):
    [InlineData("0x_Fn", "15")] // an underscore may follow the base prefix
    [InlineData("0x00000000000000000000000000000000001n", "1")]
    [InlineData("0xffffffffffffffffffffffffffffffffn", "340282366920938463463374607431768211455")]
    [InlineData("000n", "0")]
    [InlineData("n", "0")]
    [InlineData("0n", "0")]
    public void ParsePseudoBigInt_NonDecimalBasesSmall(string lit, string @out)
    {
        Assert.Equal(@out, ParsePseudoBigInt(lit));
    }

    [Theory]
    [InlineData("0x_n")]
    [InlineData("0xn")]
    [InlineData("0xF__Fn")]
    [InlineData("0xF_n")]
    [InlineData("0b2n")]
    [InlineData("0o8n")]
    [InlineData("0xGn")]
    public void ParsePseudoBigInt_InvalidPanics(string lit)
    {
        Assert.Throws<InvalidOperationException>(() => ParsePseudoBigInt(lit));
    }

    [Fact]
    public void ParsePseudoBigInt_CanParseLargeLiterals()
    {
        Assert.Equal("123456789012345678901234567890", ParsePseudoBigInt("123456789012345678901234567890n"));
        Assert.Equal("123456789012345678901234567890", ParsePseudoBigInt("0b1100011101110100100001111111101101100001101110011111000001110111001001110001111110000101011010010n"));
        Assert.Equal("123456789012345678901234567890", ParsePseudoBigInt("0o143564417755415637016711617605322n"));
        Assert.Equal("123456789012345678901234567890", ParsePseudoBigInt("0x18ee90ff6c373e0ee4e3f0ad2n"));
    }

    // Not in the Go tests: the PseudoBigInt type itself.
    [Fact]
    public void PseudoBigInt_Methods()
    {
        PseudoBigInt zero = default;
        Assert.Equal("0", zero.String());
        Assert.Equal(0, zero.Sign());
        Assert.Equal("", zero.Base10Value);
        Assert.Equal(zero, NewPseudoBigInt("000", true));
        Assert.False(NewPseudoBigInt("000", true).Negative);

        PseudoBigInt a = ParseValidBigInt("-0x10n");
        Assert.True(a.Negative);
        Assert.Equal("16", a.Base10Value);
        Assert.Equal("-16", a.String());
        Assert.Equal(-1, a.Sign());

        PseudoBigInt b = ParseValidBigInt("123n");
        Assert.Equal(new PseudoBigInt { Negative = false, Base10Value = "123" }, b);
        Assert.Equal(1, b.Sign());

        Assert.Equal(-1, a.Compare(b));
        Assert.Equal(1, b.Compare(a));
        Assert.Equal(0, b.Compare(ParseValidBigInt("0123n")));
        Assert.Equal(1, ParseValidBigInt("1000n").Compare(ParseValidBigInt("999n")));
        Assert.Equal(-1, ParseValidBigInt("-1000n").Compare(ParseValidBigInt("-999n")));
        Assert.Equal(1, ParseValidBigInt("-1n").Compare(ParseValidBigInt("-2n")));
        Assert.Equal(-1, zero.Compare(ParseValidBigInt("1n")));
        Assert.Equal(1, zero.Compare(ParseValidBigInt("-1n")));
    }
}
