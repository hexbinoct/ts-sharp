// Ported from TypeScript v7.1.2: tsc/internal/jsnum/jsnum_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.JsNum;
using Xunit;
using static TsSharp.JsNum.JsNumUtil;

namespace TsSharp.Tests.JsNum;

public class JsNumTests
{
    internal static void AssertEqualNumber(Number got, Number want, string? context = null)
    {
        if (got.IsNaN() || want.IsNaN())
        {
            Assert.True(got.IsNaN() == want.IsNaN(), $"{context}: got: {got}, want: {want}");
        }
        else
        {
            // Go's assert.Equal on float64 is ==, so 0 and -0 compare equal; check the bits too where they matter.
            Assert.True(got == want, $"{context}: got: {got} ({NumberToBits(got):x16}), want: {want} ({NumberToBits(want):x16})");
        }
    }

    // assertWithinOneULP checks that got and want are either equal or differ by
    // at most 1 ULP (unit in the last place).
    internal static void AssertWithinOneULP(Number got, Number want, string? context = null)
    {
        if (got.IsNaN() || want.IsNaN())
        {
            Assert.True(got.IsNaN() == want.IsNaN(), $"{context}: got: {got}, want: {want}");
            return;
        }

        if (got == want)
        {
            return;
        }

        ulong gotBits = NumberToBits(got);
        ulong wantBits = NumberToBits(want);
        if (gotBits == wantBits)
        {
            return;
        }

        ulong ulpDist = gotBits > wantBits ? gotBits - wantBits : wantBits - gotBits;
        Assert.True(ulpDist <= 1,
            $"{context}: got {got} ({gotBits:x16}), want {want} ({wantBits:x16}) within 1 ULP (off by {ulpDist} ULPs)");
    }

    internal static Number NumberFromBits(ulong b) => BitConverter.UInt64BitsToDouble(b);

    internal static ulong NumberToBits(Number n) => BitConverter.DoubleToUInt64Bits((double)n);

    // 0x1pN
    private static double P2(int n) => Math.ScaleB(1.0, n);

    // evalBinaryOp evaluates a binary JS expression (over `a` and `b`) on all cases using Node.js.
    // Skips the calling test if Node.js is not available.
    private static Number[] EvalBinaryOp(string op, IReadOnlyList<Number> xs, IReadOnlyList<Number> ys)
    {
        var lines = new List<string>(xs.Count);
        for (int i = 0; i < xs.Count; i++)
        {
            lines.Add(NodeJs.Bits((double)xs[i]) + " " + NodeJs.Bits((double)ys[i]));
        }
        string[] results = NodeJs.Eval($"(() => {{ const a = fromBits(f[0]); const b = fromBits(f[1]); return toBits({op}); }})()", lines);
        var output = new Number[results.Length];
        for (int i = 0; i < results.Length; i++)
        {
            output[i] = NodeJs.FromBits(results[i]);
        }
        return output;
    }

    // evalUnaryOp evaluates a unary JS expression (over `a`) on all cases using Node.js.
    private static Number[] EvalUnaryOp(string op, IReadOnlyList<Number> xs)
    {
        var lines = new List<string>(xs.Count);
        foreach (Number x in xs)
        {
            lines.Add(NodeJs.Bits((double)x));
        }
        string[] results = NodeJs.Eval($"(() => {{ const a = fromBits(f[0]); return toBits({op}); }})()", lines);
        var output = new Number[results.Length];
        for (int i = 0; i < results.Length; i++)
        {
            output[i] = NodeJs.FromBits(results[i]);
        }
        return output;
    }

    private static readonly (string name, Number input, int want)[] s_toInt32Tests =
    [
        ("0.0", 0, 0),
        ("-0.0", NegativeZero, 0),
        ("NaN", NaN(), 0),
        ("+Inf", Inf(1), 0),
        ("-Inf", Inf(-1), 0),
        ("MaxInt32", int.MaxValue, int.MaxValue),
        ("MaxInt32+1", (long)int.MaxValue + 1, int.MinValue),
        ("MinInt32", int.MinValue, int.MinValue),
        ("MinInt32-1", (long)int.MinValue - 1, int.MaxValue),
        ("MIN_SAFE_INTEGER", MinSafeInteger, 1),
        ("MIN_SAFE_INTEGER-1", MinSafeInteger - 1, 0),
        ("MIN_SAFE_INTEGER+1", MinSafeInteger + 1, 2),
        ("MAX_SAFE_INTEGER", MaxSafeInteger, -1),
        ("MAX_SAFE_INTEGER-1", MaxSafeInteger - 1, -2),
        ("MAX_SAFE_INTEGER+1", MaxSafeInteger + 1, 0),
        ("-8589934590", -8589934590, 2),
        ("0xDEADBEEF", 0xDEADBEEF, -559038737),
        ("4294967808", 4294967808, 512),
        ("-0.4", -0.4, 0),
        ("SmallestNonzeroFloat64", double.Epsilon, 0),
        ("-SmallestNonzeroFloat64", -double.Epsilon, 0),
        ("MaxFloat64", double.MaxValue, 0),
        ("-MaxFloat64", -double.MaxValue, 0),
        ("Largest subnormal number", NumberFromBits(0x000FFFFFFFFFFFFF), 0),
        ("Smallest positive normal number", NumberFromBits(0x0010000000000000), 0),
        ("Largest normal number", double.MaxValue, 0),
        ("-Largest normal number", -double.MaxValue, 0),
        ("1.0", 1.0, 1),
        ("-1.0", -1.0, -1),
        ("1e308", 1e308, 0),
        ("-1e308", -1e308, 0),
        ("math.Pi", Math.PI, 3),
        ("-math.Pi", -Math.PI, -3),
        ("math.E", Math.E, 2),
        ("-math.E", -Math.E, -2),
        ("0.5", 0.5, 0),
        ("-0.5", -0.5, 0),
        ("0.49999999999999994", 0.49999999999999994, 0),
        ("-0.49999999999999994", -0.49999999999999994, 0),
        ("0.5000000000000001", 0.5000000000000001, 0),
        ("-0.5000000000000001", -0.5000000000000001, 0),
        ("2^31 + 0.5", 2147483648.5, -2147483648),
        ("-2^31 - 0.5", -2147483648.5, -2147483648),
        ("2^40", 1099511627776, 0),
        ("-2^40", -1099511627776, 0),
        ("TypeFlagsNarrowable", 536624127, 536624127),
    ];

    public static TheoryData<string> ToInt32Names()
    {
        var data = new TheoryData<string>();
        foreach (var t in s_toInt32Tests)
        {
            data.Add(t.name);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(ToInt32Names))]
    public void ToInt32(string name)
    {
        var test = Array.Find(s_toInt32Tests, t => t.name == name);
        Assert.Equal(test.want, test.input.ToInt32());
    }

    [Fact]
    public void ToInt32_Node()
    {
        var inputs = new Number[s_toInt32Tests.Length];
        var zeros = new Number[s_toInt32Tests.Length];
        for (int i = 0; i < s_toInt32Tests.Length; i++)
        {
            inputs[i] = s_toInt32Tests[i].input;
        }
        Number[] jsResults = EvalBinaryOp("a | b", inputs, zeros);
        for (int i = 0; i < s_toInt32Tests.Length; i++)
        {
            AssertEqualNumber(s_toInt32Tests[i].input.ToInt32(), jsResults[i], s_toInt32Tests[i].name);
        }
    }

    private static readonly (Number x, Number want)[] s_bitwiseNOTTests =
    [
        // Original pairs: ~(-2147483649) == ~(2147483647)
        (-2147483649, -2147483648),
        (2147483647, -2147483648),
        // Original pairs: ~(-4294967296) == ~(0)
        (-4294967296, -1),
        (0, -1),
        // Original pairs: ~(2147483648) == ~(-2147483648)
        (2147483648, 2147483647),
        (-2147483648, 2147483647),
        // Original pairs: ~(4294967296) == ~(0)
        (4294967296, -1),
    ];

    [Fact]
    public void BitwiseNOT()
    {
        foreach (var (x, want) in s_bitwiseNOTTests)
        {
            AssertEqualNumber(x.BitwiseNOT(), want, $"~{x}");
        }
    }

    [Fact]
    public void BitwiseNOT_Node()
    {
        var xs = new Number[s_bitwiseNOTTests.Length];
        for (int i = 0; i < xs.Length; i++)
        {
            xs[i] = s_bitwiseNOTTests[i].x;
        }
        Number[] jsResults = EvalUnaryOp("~a", xs);
        for (int i = 0; i < xs.Length; i++)
        {
            AssertEqualNumber(xs[i].BitwiseNOT(), jsResults[i], $"~{xs[i]}");
        }
    }

    public delegate Number BinaryOp(Number x, Number y);

    private static readonly Dictionary<string, (string js, BinaryOp op, (Number x, Number y, Number want)[] tests)> s_binaryOps = new()
    {
        ["BitwiseAND"] = ("a & b", static (x, y) => x.BitwiseAND(y),
        [
            (0, 0, 0),
            (0, 1, 0),
            (1, 0, 0),
            (1, 1, 1),
        ]),
        ["BitwiseOR"] = ("a | b", static (x, y) => x.BitwiseOR(y),
        [
            (0, 0, 0),
            (0, 1, 1),
            (1, 0, 1),
            (1, 1, 1),
        ]),
        ["BitwiseXOR"] = ("a ^ b", static (x, y) => x.BitwiseXOR(y),
        [
            (0, 0, 0),
            (0, 1, 1),
            (1, 0, 1),
            (1, 1, 0),
        ]),
        ["SignedRightShift"] = ("a >> b", static (x, y) => x.SignedRightShift(y),
        [
            (1, 0, 1),
            (1, 1, 0),
            (1, 2, 0),
            (1, 31, 0),
            (1, 32, 1),
            (-4, 0, -4),
            (-4, 1, -2),
            (-4, 2, -1),
            (-4, 3, -1),
            (-4, 4, -1),
            (-4, 31, -1),
            (-4, 32, -4),
            (-4, 33, -2),
        ]),
        ["UnsignedRightShift"] = ("a >>> b", static (x, y) => x.UnsignedRightShift(y),
        [
            (1, 0, 1),
            (1, 1, 0),
            (1, 2, 0),
            (1, 31, 0),
            (1, 32, 1),
            (-4, 0, 4294967292),
            (-4, 1, 2147483646),
            (-4, 2, 1073741823),
            (-4, 3, 536870911),
            (-4, 4, 268435455),
            (-4, 31, 1),
            (-4, 32, 4294967292),
            (-4, 33, 2147483646),
        ]),
        ["LeftShift"] = ("a << b", static (x, y) => x.LeftShift(y),
        [
            (1, 0, 1),
            (1, 1, 2),
            (1, 2, 4),
            (1, 31, -2147483648),
            (1, 32, 1),
            (-4, 0, -4),
            (-4, 1, -8),
            (-4, 2, -16),
            (-4, 3, -32),
            (-4, 31, 0),
            (-4, 32, -4),
        ]),
        ["Remainder"] = ("a % b", static (x, y) => x.Remainder(y),
        [
            (NaN(), 1, NaN()),
            (1, NaN(), NaN()),
            (Inf(1), 1, NaN()),
            (Inf(-1), 1, NaN()),
            (123, Inf(1), 123),
            (123, Inf(-1), 123),
            (123, 0, NaN()),
            (123, NegativeZero, NaN()),
            (0, 123, 0),
            (NegativeZero, 123, NegativeZero),
            // Normal cases
            (10, 3, 1),
            (-10, 3, -1),
            (10, -3, 1),
            (-10, -3, -1),
            (5.5, 2, 1.5),
            (-5.5, 2, -1.5),
            (1, 0.5, 0),
            (-1, 0.5, NegativeZero),
            (1.5, 1, 0.5),
            (-1.5, 1, -0.5),
            // Edge cases that prove the bug in the manual formula:
            // The manual formula n - d*(n/d).trunc() accumulates floating-point
            // rounding errors that IEEE 754 fmod (math.Mod) avoids.
            // (Expected values are Go's math.Mod results, as bits.)
            (7, 0.1, NumberFromBits(0x3fb999999999997e)),
            (7, 0.2, NumberFromBits(0x3fc999999999998c)),
            (7, 0.3, NumberFromBits(0x3fb99999999999ac)),
            (100, 0.3, NumberFromBits(0x3fb9999999999aa4)),
        ]),
        ["Exponentiate"] = ("a ** b", static (x, y) => x.Exponentiate(y),
        [
            (2, 3, 8),
            (Inf(1), 3, Inf(1)),
            (Inf(1), -5, 0),
            (Inf(-1), 3, Inf(-1)),
            (Inf(-1), 4, Inf(1)),
            (Inf(-1), -3, NegativeZero),
            (Inf(-1), -4, 0),
            (0, 3, 0),
            (0, -10, Inf(1)),
            (NegativeZero, 3, NegativeZero),
            (NegativeZero, 4, 0),
            (NegativeZero, -3, Inf(-1)),
            (NegativeZero, -4, Inf(1)),
            (3, Inf(1), Inf(1)),
            (-3, Inf(1), Inf(1)),
            (3, Inf(-1), 0),
            (-3, Inf(-1), 0),
            (NaN(), 3, NaN()),
            (1, Inf(1), NaN()),
            (1, Inf(-1), NaN()),
            (-1, Inf(1), NaN()),
            (-1, Inf(-1), NaN()),
            (1, NaN(), NaN()),
            (P2(63), 1, P2(63)),
            (P2(63), 2, P2(126)),
            (P2(63), 3, P2(189)),
            (-P2(63), 1, -P2(63)),
            (-P2(63), 2, P2(126)),
            (-P2(63), 3, -P2(189)),
            (NumberFromBits(0x43DFFFFFFFFFFFFF) /* 0x1.fffffffffffffp62 */, 1, NumberFromBits(0x43DFFFFFFFFFFFFF)),
            // Cases where math.Pow diverges from V8 by >1 ULP.
            // Expected values are the correctly-rounded IEEE 754 results
            // computed via exact integer arithmetic (big.Int).
            // Cross-engine testing (V8, SpiderMonkey, QuickJS, XS via jsvu)
            // confirmed these match the majority of JS engines.
            (10, 308, NumberFromBits(0x7fe1ccf385ebc8a0)),
            (5, 210, NumberFromBits(0x5e68557f31326bbb)),
            (10, 200, NumberFromBits(0x6974e718d7d7625a)),
        ]),
    };

    public static TheoryData<string> BinaryOpNames() => new(s_binaryOps.Keys);

    [Theory]
    [MemberData(nameof(BinaryOpNames))]
    public void BinaryOp_Cases(string name)
    {
        var (js, op, tests) = s_binaryOps[name];
        foreach (var (x, y, want) in tests)
        {
            Number got = op(x, y);
            AssertEqualNumber(got, want, $"{x} {js} {y}");
            if (want == 0)
            {
                // Go's assert.Equal cannot see the sign of zero; we can, and the expected sign is meaningful.
                Assert.True(double.IsNegative((double)got) == double.IsNegative((double)want), $"{x} {js} {y}: sign of zero");
            }
        }
    }

    [Theory]
    [MemberData(nameof(BinaryOpNames))]
    public void BinaryOp_Node(string name)
    {
        var (js, op, tests) = s_binaryOps[name];
        var xs = new Number[tests.Length];
        var ys = new Number[tests.Length];
        for (int i = 0; i < tests.Length; i++)
        {
            xs[i] = tests[i].x;
            ys[i] = tests[i].y;
        }
        Number[] jsResults = EvalBinaryOp(js, xs, ys);
        for (int i = 0; i < tests.Length; i++)
        {
            if (name == "Exponentiate")
            {
                // The ES spec says exponentiate is "implementation-approximated".
                // Different JS engines (V8, SpiderMonkey, JSC) use different pow
                // implementations that can differ by 1 ULP. Allow that tolerance.
                AssertWithinOneULP(op(xs[i], ys[i]), jsResults[i], $"{xs[i]} {js} {ys[i]}");
            }
            else
            {
                AssertEqualNumber(op(xs[i], ys[i]), jsResults[i], $"{xs[i]} {js} {ys[i]}");
            }
        }
    }
}
