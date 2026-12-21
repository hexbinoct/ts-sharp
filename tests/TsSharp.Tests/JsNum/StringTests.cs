// Ported from TypeScript v7.1.2: tsc/internal/jsnum/string_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.JsNum;
using Xunit;
using static TsSharp.JsNum.JsNumUtil;
using static TsSharp.Tests.JsNum.JsNumTests;

namespace TsSharp.Tests.JsNum;

public class StringTests
{
    private static readonly (Number number, string str)[] s_baseStringTests =
    [
        (NaN(), "NaN"),
        (Inf(1), "Infinity"),
        (Inf(-1), "-Infinity"),
        (0, "0"),
        (NegativeZero, "0"),
        (1, "1"),
        (-1, "-1"),
        (0.3, "0.3"),
        (-0.3, "-0.3"),
        (1.5, "1.5"),
        (-1.5, "-1.5"),
        (1e308, "1e+308"),
        (-1e308, "-1e+308"),
        (Math.PI, "3.141592653589793"),
        (-Math.PI, "-3.141592653589793"),
        (MaxSafeInteger, "9007199254740991"),
        (MinSafeInteger, "-9007199254740991"),
        (NumberFromBits(0x000FFFFFFFFFFFFF), "2.225073858507201e-308"),
        (NumberFromBits(0x0010000000000000), "2.2250738585072014e-308"),
        (1234567.8, "1234567.8"),
        (19686109595169230000.0, "19686109595169230000"),
        (123.456, "123.456"),
        (-123.456, "-123.456"),
        (444123, "444123"),
        (-444123, "-444123"),
        (444123.789123456789875436, "444123.7891234568"),
        (-444123.78963636363636363636, "-444123.7896363636"),
        (1e21, "1e+21"),
        (1e20, "100000000000000000000"),
    ];

    // Not in the Go tests: additional ECMAScript Number::toString edge cases (expected values from Node.js).
    private static readonly (Number number, string str)[] s_extraStringTests =
    [
        (1e-7, "1e-7"),
        (1e-6, "0.000001"),
        (1.5e-6, "0.0000015"),
        (Math.BitDecrement(1e-6), "9.999999999999997e-7"),
        (Math.BitDecrement(1e21), "999999999999999900000"),
        (123e-20, "1.23e-18"),
        (5e-324, "5e-324"),
        (-5e-324, "-5e-324"),
        (double.MaxValue, "1.7976931348623157e+308"),
        (9007199254740992.0, "9007199254740992"),
        (0.1 + 0.2, "0.30000000000000004"),
        (123456789012345680000.0, "123456789012345680000"),
        (999999999999999900000.0, "999999999999999900000"),
        (1.7976931348623157e308, "1.7976931348623157e+308"),
        (2e21, "2e+21"),
        (1.2345e25, "1.2345e+25"),
        (-1.2345e-25, "-1.2345e-25"),
        (0.000123, "0.000123"),
        (100, "100"),
        (1e15, "1000000000000000"),
        (1e16, "10000000000000000"),
        (123456789.125, "123456789.125"),
        (4.35, "4.35"),
        (0.5, "0.5"),
        (-0.0000015, "-0.0000015"),
    ];

    internal static readonly (Number number, string str)[] StringTestCases = Concat(s_baseStringTests, RyuTests.Tests);

    private static (Number number, string str)[] Concat(params ReadOnlySpan<(Number number, string str)[]> parts)
    {
        var list = new List<(Number number, string str)>();
        foreach (var part in parts)
        {
            list.AddRange(part);
        }
        return list.ToArray();
    }

    public static TheoryData<ulong, string> StringData() => ToTheoryData(StringTestCases, s_extraStringTests);

    // The Go tables contain a few exact duplicates; xUnit test cases must be unique.
    private static TheoryData<ulong, string> ToTheoryData(params ReadOnlySpan<(Number number, string str)[]> parts)
    {
        var data = new TheoryData<ulong, string>();
        var seen = new HashSet<(ulong, string)>();
        foreach (var part in parts)
        {
            foreach (var (number, str) in part)
            {
                if (seen.Add((NumberToBits(number), str)))
                {
                    data.Add(NumberToBits(number), str);
                }
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(StringData))]
    public void String(ulong bits, string str)
    {
        Assert.Equal(str, NumberFromBits(bits).String());
        Assert.Equal(str, NumberFromBits(bits).ToString());
    }

    private static readonly (Number number, string str)[] s_fromStringTests =
    [
        (NaN(), "    NaN"),
        (Inf(1), "Infinity    "),
        (Inf(-1), "    -Infinity"),
        (1, "1."),
        (1, "1.0   "),
        (1, "+1"),
        (1, "+1."),
        (1, "+1.0"),
        (NaN(), "whoops"),
        (0, ""),
        (0, "0"),
        (0, "0."),
        (0, "0.0"),
        (0, "0.0000"),
        (0, ".0000"),
        (NegativeZero, "-0"),
        (NegativeZero, "-0."),
        (NegativeZero, "-0.0"),
        (NegativeZero, "-.0"),
        (NaN(), "."),
        (NaN(), "e"),
        (NaN(), ".e"),
        (NaN(), "+"),
        (0, "0X0"),
        (NaN(), "e0"),
        (NaN(), "E0"),
        (NaN(), "1e"),
        (NaN(), "1e+"),
        (NaN(), "1e-"),
        (1, "1e+0"),
        (NaN(), "++0"),
        (NaN(), "0_0"),
        (Inf(1), "1e1000"),
        (Inf(-1), "-1e1000"),
        (0, ".0e0"),
        (NaN(), "0e++0"),
        (10, "0XA"),
        (0b1010, "0b1010"),
        (0b1010, "0B1010"),
        (10 /* 0o12 */, "0o12"),
        (10 /* 0o12 */, "0O12"),
        (0x123456789abcdef0, "0x123456789abcdef0"),
        (0x123456789abcdef0, "0X123456789ABCDEF0"),
        (18446744073709552000.0, "0X10000000000000000"),
        (18446744073709597000.0, "0X1000000000000A801"),
        (NaN(), "0B0.0"),
        (1.231235345083403e+91, "12312353450834030486384068034683603046834603806830644850340602384608368034634603680348603864"),
        (NaN(), "XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX8OOOOOOOOOOOOOOOOOOO"),
        (Inf(1), "+Infinity"),
        (1234.56, "  \t1234.56  "),
        (NaN(), "\u200b"),
        (0, " "),
        (0, "\n"),
        (0, "\r"),
        (0, "\r\n"),
        (0, "\u2028"),
        (0, "\u2029"),
        (0, "\t"),
        (0, "\v"),
        (0, "\f"),
        (0, "\uFEFF"),
        (0, "\u00A0"),
        (10000000000000000000.0, "010000000000000000000"),
        (NaN(), "0x1.fffffffffffffp1023"), // Make sure Go's extended float syntax doesn't work.
        (NaN(), "0X_1FFFP-16"),
        (NaN(), "1_000"), // NumberToString doesn't handle underscores.
        (0, "0x0"),
        (0, "0X0"),
        (NaN(), "0xOOPS"),
        (0xABCDEF, "0xABCDEF"),
        (0xABCDEF, "0xABCDEF"),
        (0, "0o0"),
        (0, "0O0"),
        (NaN(), "0o8"),
        (NaN(), "0O8"),
        (5349 /* 0o12345 */, "0o12345"),
        (5349 /* 0o12345 */, "0O12345"),
        (0, "0b0"),
        (0, "0B0"),
        (NaN(), "0b2"),
        (NaN(), "0b2"),
        (0b10101, "0b10101"),
        (0b10101, "0B10101"),
        (NaN(), "1.f"),
        (NaN(), "1.e"),
        (NaN(), "1.0ef"),
        (NaN(), "1.0e"),
        (NaN(), ".f"),
        (NaN(), ".e"),
        (NaN(), ".0ef"),
        (NaN(), ".0e"),
        (NaN(), "a.f"),
        (NaN(), "a.e"),
        (NaN(), "a.0ef"),
        (NaN(), "a.0e"),
    ];

    // Not in the Go tests: additional StringToNumber edge cases (expected values from Node.js `Number(s)`).
    private static readonly (Number number, string str)[] s_extraFromStringTests =
    [
        (31, "0x1F"),
        (12, "  12  "),
        (NaN(), "1_000"),
        (0, ""),
        (NaN(), "-"),
        (0.5, ".5"),
        (5, "5."),
        (NaN(), "1e"),
        (Inf(1), "Infinity"),
        (Inf(-1), "-Infinity"),
        (Inf(1), "+Infinity"),
        (NaN(), "infinity"),
        (NaN(), "INFINITY"),
        (NaN(), "Infinity1"),
        (NaN(), "+-1"),
        (NaN(), "-+1"),
        (NaN(), "-0x10"),
        (NaN(), "+0x10"),
        (NaN(), "0x"),
        (NaN(), "0b"),
        (NaN(), "0o"),
        (NaN(), "1e5.3"),
        (NaN(), "1.5-3"),
        (NaN(), "1e+-5"),
        (NaN(), "\u0085" + "1"), // NEL is not StrWhiteSpaceChar
        (NaN(), "\u180E" + "1"), // U+180E is no longer Zs
        (1, "\u3000\u1680\u2000\u200A\u202F\u205F" + "1" + "\uFEFF\u2028"),
        (100000, "1e5"),
        (100000, "1E+05"),
        (0.00001, "1e-5"),
        (0, "0e99999999999999999999"),
        (Inf(1), "1e99999999999999999999"),
        (0, "1e-99999999999999999999"),
        (5e-324, "5e-324"),
        (0, "2e-324"),
        (5e-324, "3e-324"),
        (double.MaxValue, "1.7976931348623157e308"),
        (Inf(1), "1.7976931348623159e308"),
        (9007199254740992, "9007199254740993"),
        (9007199254740996, "9007199254740995"),
        (9007199254740994, "9007199254740993.0000000000000000000000000001"),
        (9223372036854775807.0, "9223372036854775807"),
        (9223372036854775808.0, "9223372036854775808"),
        (0.1, "0.1000000000000000055511151231257827021181583404541015625"),
        (NegativeZero, "-0e5"),
        (NaN(), "-0x0"),
        (255, "0xff"),
        (255, "0XFF"),
        (Inf(1), "0x" + new string('f', 300)),
        (NumberFromBits(0x4630000000000000) /* 2**100 */, "0b1" + new string('0', 100)),
        (7, "0o7"),
        (7, "007"),
        (8, "008"),
    ];

    public static TheoryData<ulong, string> FromStringData() => ToTheoryData(s_fromStringTests, s_extraFromStringTests);

    [Theory]
    [MemberData(nameof(StringData))]
    public void FromString_StringTests(ulong bits, string str)
    {
        Number want = NumberFromBits(bits);
        AssertEqualNumber(FromString(str), want, str);
        AssertEqualNumber(FromString(str + " "), want, str + " ");
        AssertEqualNumber(FromString(" " + str), want, " " + str);
    }

    [Theory]
    [MemberData(nameof(FromStringData))]
    public void FromString_FromStringTests(ulong bits, string str)
    {
        Number want = NumberFromBits(bits);
        Number got = FromString(str);
        AssertEqualNumber(got, want, str);
        if (!want.IsNaN())
        {
            // Stronger than Go's assert.Equal: the bits (and so the sign of zero) must match.
            Assert.Equal(bits, NumberToBits(got));
        }
    }

    [Theory]
    [MemberData(nameof(StringData))]
    public void StringRoundtrip(ulong bits, string str)
    {
        _ = bits;
        Assert.Equal(str, FromString(str).String());
    }

    [Fact]
    public void StringJS_StringTests()
    {
        // These tests should roundtrip both ways.
        var cases = new List<(Number number, string str)>(StringTestCases);
        cases.AddRange(s_extraStringTests);
        var results = GetStringResultsFromJS(cases);
        for (int i = 0; i < cases.Count; i++)
        {
            AssertEqualNumber(results[i].number, cases[i].number, cases[i].str);
            Assert.Equal(cases[i].str, results[i].str);
        }
    }

    [Fact]
    public void StringJS_FromStringTests()
    {
        // These tests should convert the string to the same number.
        var cases = new List<(Number number, string str)>(s_fromStringTests);
        cases.AddRange(s_extraFromStringTests);
        var results = GetStringResultsFromJS(cases);
        for (int i = 0; i < cases.Count; i++)
        {
            AssertEqualNumber(results[i].number, cases[i].number, "fromString " + cases[i].str);
            if (!cases[i].number.IsNaN())
            {
                Assert.Equal(NumberToBits(cases[i].number), NumberToBits(results[i].number));
            }
        }
    }

    [Fact]
    public void IsNumericLiteralName()
    {
        string[] yes = ["0", "1", "-1", "1.5", "1e+21", "1e-7", "0.000001", "NaN", "Infinity", "-Infinity", "9007199254740992", "1.7976931348623157e+308"];
        string[] no = ["", " 1", "1 ", "01", "1.0", "+1", "-0", "0x10", "1e21", "1E+21", "0.0000001", ".5", "5.", "1_000", "infinity", "-NaN"];
        foreach (string s in yes)
        {
            Assert.True(JsNumUtil.IsNumericLiteralName(s), s);
        }
        foreach (string s in no)
        {
            Assert.False(JsNumUtil.IsNumericLiteralName(s), s);
        }
    }

    private static List<(Number number, string str)> GetStringResultsFromJS(List<(Number number, string str)> tests)
    {
        var lines = new List<string>(tests.Count);
        foreach (var (number, str) in tests)
        {
            lines.Add(NodeJs.Bits((double)number) + " " + NodeJs.HexUtf8(str));
        }
        string[] results = NodeJs.Eval("\"\" + fromBits(f[0]) + ' ' + toBits(+str(f[1] ?? ''))", lines);
        var output = new List<(Number number, string str)>(results.Length);
        foreach (string r in results)
        {
            int sp = r.LastIndexOf(' ');
            output.Add((NodeJs.FromBits(r[(sp + 1)..]), r[..sp]));
        }
        return output;
    }
}
