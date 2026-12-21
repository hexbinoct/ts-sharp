// Ported from Go 1.26.3 (the toolchain tsgo v7.1.2 is built with): src/math/pow.go, frexp.go, ldexp.go,
// modf.go, mod.go, log10.go (log2), bits.go (normalize), and the amd64 assembly src/math/exp_amd64.s and
// src/math/log_amd64.s that math.Exp and math.Log use on amd64.
// Copyright (c) 2009 The Go Authors. All rights reserved. Use of this source code is governed by a BSD-style
// license (https://go.dev/LICENSE).
using System;
using System.Runtime.Intrinsics.X86;

namespace TsSharp.JsNum;

/// <summary>
/// Bit-exact ports of the Go <c>math</c> functions that jsnum relies on, so that JS number semantics produce the
/// same bits as tsgo, not .NET's (C runtime's) results. <see cref="Math"/> is only used where IEEE 754 makes the
/// result exact (<c>Truncate</c>, <c>Floor</c>, <c>Abs</c>, <c>Sqrt</c>, <c>CopySign</c>).
/// </summary>
internal static class GoMath
{
    private const ulong Mask = 0x7FF;
    private const int Shift = 64 - 11 - 1;
    private const int Bias = 1023;
    private const double SmallestNormal = 2.2250738585072014e-308; // 2**-1022

    // Go's math.Log2E = 1 / Ln2 (computed exactly as a constant, then rounded once).
    private const double Log2E = 1.4426950408889634073599246810018920;

    /// <summary>
    /// Mirrors Go's <c>useFMA = cpu.X86.HasAVX &amp;&amp; cpu.X86.HasFMA</c> in <c>math/exp_amd64.go</c>.
    /// </summary>
    // DIVERGENCE: on non-x86 hosts we always take the FMA path of the amd64 code (Math.FusedMultiplyAdd is exact
    // everywhere); tsgo itself uses different code on arm64 (exp_arm64.s and the pure-Go log, with FMA fusion), so
    // tsgo's own results for fractional powers are platform-dependent. We reproduce tsgo-on-amd64.
    internal static readonly bool UseFma = !X86Base.IsSupported || (Avx.IsSupported && Fma.IsSupported);

    private static ulong Float64bits(double f) => BitConverter.DoubleToUInt64Bits(f);

    private static double Float64frombits(ulong b) => BitConverter.UInt64BitsToDouble(b);

    // normalize returns a normal number y and exponent exp
    // satisfying x == y × 2**exp. It assumes x is finite and non-zero.
    private static (double y, int exp) Normalize(double x)
    {
        if (Math.Abs(x) < SmallestNormal)
        {
            return (x * (1L << 52), -52);
        }
        return (x, 0);
    }

    // Frexp breaks f into a normalized fraction
    // and an integral power of two.
    // It returns frac and exp satisfying f == frac × 2**exp,
    // with the absolute value of frac in the interval [½, 1).
    internal static (double frac, int exp) Frexp(double f)
    {
        // special cases
        if (f == 0)
        {
            return (f, 0); // correctly return -0
        }
        if (double.IsInfinity(f) || double.IsNaN(f))
        {
            return (f, 0);
        }
        (f, int exp) = Normalize(f);
        ulong x = Float64bits(f);
        exp += (int)((x >> Shift) & Mask) - Bias + 1;
        x &= ~(Mask << Shift);
        x |= (ulong)(-1 + Bias) << Shift;
        return (Float64frombits(x), exp);
    }

    // Ldexp is the inverse of Frexp.
    // It returns frac × 2**exp.
    internal static double Ldexp(double frac, int exp)
    {
        // special cases
        if (frac == 0)
        {
            return frac; // correctly return -0
        }
        if (double.IsInfinity(frac) || double.IsNaN(frac))
        {
            return frac;
        }
        (frac, int e) = Normalize(frac);
        exp += e;
        ulong x = Float64bits(frac);
        exp += (int)((uint)(x >> Shift) & Mask) - Bias;
        if (exp < -1075)
        {
            return Math.CopySign(0, frac); // underflow
        }
        if (exp > 1023)
        {
            // overflow
            if (frac < 0)
            {
                return double.NegativeInfinity;
            }
            return double.PositiveInfinity;
        }
        double m = 1;
        if (exp < -1022)
        {
            // denormal
            exp += 53;
            m = 1.0 / (1L << 53); // 2**-53
        }
        x &= ~(Mask << Shift);
        x |= (ulong)(exp + Bias) << Shift;
        return m * Float64frombits(x);
    }

    // Modf returns integer and fractional floating-point numbers
    // that sum to f. Both values have the same sign as f.
    internal static (double integer, double fractional) Modf(double f)
    {
        double integer = Math.Truncate(f);
        double fractional = Math.CopySign(f - integer, f);
        return (integer, fractional);
    }

    // Mod returns the floating-point remainder of x/y.
    // The magnitude of the result is less than y and its
    // sign agrees with that of x.
    internal static double Mod(double x, double y)
    {
        if (y == 0 || double.IsInfinity(x) || double.IsNaN(x) || double.IsNaN(y))
        {
            return (double)JsNumUtil.NaN();
        }
        y = Math.Abs(y);

        (double yfr, int yexp) = Frexp(y);
        double r = x;
        if (x < 0)
        {
            r = -x;
        }

        while (r >= y)
        {
            (double rfr, int rexp) = Frexp(r);
            if (rfr < yfr)
            {
                rexp = rexp - 1;
            }
            r = r - Ldexp(y, rexp - yexp);
        }
        if (x < 0)
        {
            r = -r;
        }
        return r;
    }

    // Log2 returns the binary logarithm of x. (Go math.Log2 → log2; there is no amd64 assembly for it.)
    internal static double Log2(double x)
    {
        (double frac, int exp) = Frexp(x);
        // Make sure exact powers of two give an exact answer.
        // Don't depend on Log(0.5)*(1/Ln2)+exp being exactly exp-1.
        if (frac == 0.5)
        {
            return exp - 1;
        }
        return Log(frac) * Log2E + exp;
    }

    private static bool IsOddInt(double x)
    {
        if (Math.Abs(x) >= (1L << 53))
        {
            // 1 << 53 is the largest exact integer in the float64 format.
            // Any number outside this range will be truncated before the decimal point and therefore will always be
            // an even integer.
            // Without this check and if x overflows int64 the int64(xi) conversion below may produce incorrect results
            // on some architectures (and does so on arm64). See issue #57465.
            return false;
        }

        (double xi, double xf) = Modf(x);
        return xf == 0 && ((long)xi & 1) == 1;
    }

    // Pow returns x**y, the base-x exponential of y. (Go math.Pow → pow; there is no amd64 assembly for it.)
    internal static double Pow(double x, double y)
    {
        if (y == 0 || x == 1)
        {
            return 1;
        }
        if (y == 1)
        {
            return x;
        }
        if (double.IsNaN(x) || double.IsNaN(y))
        {
            return (double)JsNumUtil.NaN();
        }
        if (x == 0)
        {
            if (y < 0)
            {
                if (double.IsNegative(x) && IsOddInt(y))
                {
                    return double.NegativeInfinity;
                }
                return double.PositiveInfinity;
            }
            if (y > 0)
            {
                if (double.IsNegative(x) && IsOddInt(y))
                {
                    return x;
                }
                return 0;
            }
            // unreachable (y == 0 handled above); Go's switch falls out of the case here.
        }
        else if (double.IsInfinity(y))
        {
            if (x == -1)
            {
                return 1;
            }
            if ((Math.Abs(x) < 1) == double.IsPositiveInfinity(y))
            {
                return 0;
            }
            return double.PositiveInfinity;
        }
        else if (double.IsInfinity(x))
        {
            if (double.IsNegativeInfinity(x))
            {
                return Pow(1 / x, -y); // Pow(-0, -y)
            }
            if (y < 0)
            {
                return 0;
            }
            if (y > 0)
            {
                return double.PositiveInfinity;
            }
        }
        else if (y == 0.5)
        {
            return Math.Sqrt(x);
        }
        else if (y == -0.5)
        {
            return 1 / Math.Sqrt(x);
        }

        (double yi, double yf) = Modf(Math.Abs(y));
        if (yf != 0 && x < 0)
        {
            return (double)JsNumUtil.NaN();
        }
        if (yi >= 9223372036854775808.0 /* 0x1p63 */)
        {
            // yi is a large even int that will lead to overflow (or underflow to 0)
            // for all x except -1 (x == 1 was handled earlier)
            if (x == -1)
            {
                return 1;
            }
            if ((Math.Abs(x) < 1) == (y > 0))
            {
                return 0;
            }
            return double.PositiveInfinity;
        }

        // ans = a1 * 2**ae (= 1 for now).
        double a1 = 1.0;
        int ae = 0;

        // ans *= x**yf
        if (yf != 0)
        {
            if (yf > 0.5)
            {
                yf--;
                yi++;
            }
            a1 = Exp(yf * Log(x));
        }

        // ans *= x**yi
        // by multiplying in successive squarings
        // of x according to bits of yi.
        // accumulate powers of two into exp.
        (double x1, int xe) = Frexp(x);
        for (long i = (long)yi; i != 0; i >>= 1)
        {
            if (xe < -(1 << 12) || (1 << 12) < xe)
            {
                // catch xe before it overflows the left shift below
                // Since i !=0 it has at least one bit still set, so ae will accumulate xe
                // on at least one more iteration, ae += xe is a lower bound on ae
                // the lower bound on ae exceeds the size of a float64 exp
                // so the final call to Ldexp will produce under/overflow (0/Inf)
                ae += xe;
                break;
            }
            if ((i & 1) == 1)
            {
                a1 *= x1;
                ae += xe;
            }
            x1 *= x1;
            xe <<= 1;
            if (x1 < .5)
            {
                x1 += x1;
                xe--;
            }
        }

        // ans = a1*2**ae
        // if y < 0 { ans = 1 / ans }
        // but in the opposite order
        if (y < 0)
        {
            a1 = 1 / a1;
            ae = -ae;
        }
        return Ldexp(a1, ae);
    }

    // ---- math.Exp on amd64: src/math/exp_amd64.s (archExp) ----

    private const double ExpLn2U = 0.69314718055966295651160180568695068359375; // upper half LN2
    private const double ExpLn2L = 0.28235290563031577122588448175013436025525412068e-12; // lower half LN2
    private const double ExpOverflow = 7.09782712893384e+02;
    private const ulong PosInfBits = 0x7FF0000000000000UL;
    private const ulong NegInfBits = 0xFFF0000000000000UL;

    // exprodata<>
    private const double E0 = 0.5;
    private const double E8 = 1.0;
    private const double E16 = 2.0;
    private const double E24 = 1.6666666666666666667e-1;
    private const double E32 = 4.1666666666666666667e-2;
    private const double E40 = 8.3333333333333333333e-3;
    private const double E48 = 1.3888888888888888889e-3;
    private const double E56 = 1.9841269841269841270e-4;
    private const double E64 = 2.4801587301587301587e-5;

    internal static double Exp(double x) => Exp(x, UseFma);

    // The method is based on a paper by Naoki Shibata: "Efficient evaluation
    // methods of elementary functions suitable for SIMD computation", Proc.
    // of International Supercomputing Conference 2010 (ISC'10), pp. 25 -- 32
    // (May 2010). (This is a register-level transcription of Go's amd64 assembly.)
    internal static double Exp(double x, bool useFma)
    {
        // test bits for not-finite
        ulong bx = Float64bits(x);
        ulong dx = bx & ~(1UL << 63);
        if (PosInfBits <= dx)
        {
            // notFinite: test bits for -Inf
            if (bx == NegInfBits)
            {
                return 0; // -Inf, return 0
            }
            return x; // NaN or +Inf, return x
        }
        // check if argument will overflow
        if (x > ExpOverflow)
        {
            return double.PositiveInfinity;
        }
        double x1 = Log2E * x;
        int k = Cvtsd2si(x1); // BX = exponent
        x1 = k;
        double x0 = x;
        if (useFma)
        {
            x0 = Math.FusedMultiplyAdd(-x1, ExpLn2U, x0); // VFNMADD231SD
            x0 = Math.FusedMultiplyAdd(-x1, ExpLn2L, x0);
            // reduce argument
            x0 *= 0.0625;
            // Taylor series evaluation
            double t = E64;
            t = Math.FusedMultiplyAdd(t, x0, E56);
            t = Math.FusedMultiplyAdd(t, x0, E48);
            t = Math.FusedMultiplyAdd(t, x0, E40);
            t = Math.FusedMultiplyAdd(t, x0, E32);
            t = Math.FusedMultiplyAdd(t, x0, E24);
            t = Math.FusedMultiplyAdd(t, x0, E0);
            t = Math.FusedMultiplyAdd(t, x0, E8);
            x0 *= t;
            t = x0 + E16;
            x0 *= t;
            t = x0 + E16;
            x0 *= t;
            t = x0 + E16;
            x0 *= t;
            t = x0 + E16;
            x0 = Math.FusedMultiplyAdd(x0, t, E8);
        }
        else
        {
            x0 -= ExpLn2U * x1;
            x0 -= ExpLn2L * x1;
            // reduce argument
            x0 *= 0.0625;
            // Taylor series evaluation
            double t = E64 * x0;
            t += E56;
            t *= x0;
            t += E48;
            t *= x0;
            t += E40;
            t *= x0;
            t += E32;
            t *= x0;
            t += E24;
            t *= x0;
            t += E0;
            t *= x0;
            t += E8;
            x0 *= t;
            t = E16 + x0;
            x0 *= t;
            t = E16 + x0;
            x0 *= t;
            t = E16 + x0;
            x0 *= t;
            t = E16 + x0;
            x0 *= t;
            x0 += E8;
        }

        // return fr * 2**exponent
        long b = (long)k + 0x3FF; // add bias
        if (b <= 0)
        {
            // denormal
            if (b < -52)
            {
                return 0; // underflow
            }
            b += 0x3FE; // add bias - 1
            x0 *= Float64frombits((ulong)b << 52);
            b = 1;
        }
        else if (b >= 0x7FF)
        {
            return double.PositiveInfinity; // overflow
        }
        // lastStep
        return x0 * Float64frombits((ulong)b << 52);
    }

    // CVTSD2SL under the default MXCSR rounding mode (round to nearest even); out-of-range and NaN inputs give
    // the "integer indefinite" value 0x80000000.
    private static int Cvtsd2si(double v)
    {
        double r = Math.Round(v, MidpointRounding.ToEven);
        if (!(r >= -2147483648.0 && r <= 2147483647.0))
        {
            return int.MinValue;
        }
        return (int)r;
    }

    // ---- math.Log on amd64: src/math/log_amd64.s (archLog) ----

    private const double HSqrt2 = 7.07106781186547524401e-01; // sqrt(2)/2
    private const double Ln2Hi = 6.93147180369123816490e-01; // 0x3fe62e42fee00000
    private const double Ln2Lo = 1.90821492927058770002e-10; // 0x3dea39ef35793c76
    private const double L1 = 6.666666666666735130e-01; // 0x3FE5555555555593
    private const double L2 = 3.999999999940941908e-01; // 0x3FD999999997FA04
    private const double L3 = 2.857142874366239149e-01; // 0x3FD2492494229359
    private const double L4 = 2.222219843214978396e-01; // 0x3FCC71C51D8E78AF
    private const double L5 = 1.818357216161805012e-01; // 0x3FC7466496CB03DE
    private const double L6 = 1.531383769920937332e-01; // 0x3FC39A09D078C69F
    private const double L7 = 1.479819860511658591e-01; // 0x3FC2F112DF3E5244

    // (This is a register-level transcription of Go's amd64 assembly, which differs from the pure-Go log.go in
    // that it does not normalize subnormal inputs and adjusts k when f1 <= Sqrt2/2 rather than f1 < Sqrt2/2.)
    internal static double Log(double x)
    {
        // test bits for special cases
        ulong bx = Float64bits(x);
        if ((bx & ~(1UL << 63)) == 0)
        {
            return double.NegativeInfinity; // isZero
        }
        if ((long)bx < 0)
        {
            return Float64frombits(0x7FF8000000000001UL); // isNegative: return NaN
        }
        if (PosInfBits <= bx)
        {
            return x; // isInfOrNaN: +Inf or NaN, return x
        }
        // f1, ki := math.Frexp(x); k := float64(ki)
        double f1 = Float64frombits((bx & 0x000FFFFFFFFFFFFFUL) | 0x3FE0000000000000UL);
        double k = (int)((bx >> 52) & 0x7FF) - 0x3FE;
        // if f1 < math.Sqrt2/2 { k -= 1; f1 *= 2 }   (CMPSD ..., 5 = not-less-than: mask = !(HSqrt2 < f1))
        double x3 = !(HSqrt2 < f1) ? 1.0 : 0.0;
        k -= x3;
        x3 += 1.0;
        f1 *= x3;
        // f := f1 - 1
        double f = f1 - 1.0;
        // s := f / (2 + f)
        double s = f / (2.0 + f);
        // s2 := s * s
        double s2 = s * s;
        // s4 := s2 * s2
        double s4 = s2 * s2;
        // t1 := s2 * (L1 + s4*(L3+s4*(L5+s4*L7)))
        double x6 = L7 * s4;
        x6 += L5;
        x6 *= s4;
        x6 += L3;
        x6 *= s4;
        x6 += L1;
        double t1 = s2 * x6;
        // t2 := s4 * (L2 + s4*(L4+s4*L6))
        x6 = L6 * s4;
        x6 += L4;
        x6 *= s4;
        x6 += L2;
        double t2 = s4 * x6;
        // R := t1 + t2
        double r = t1 + t2;
        // hfsq := 0.5 * f * f
        double hfsq = 0.5 * f;
        hfsq *= f;
        // return k*Ln2Hi - ((hfsq - (s*(hfsq+R) + k*Ln2Lo)) - f)
        double x4 = r + hfsq;
        x3 = s * x4;
        x4 = Ln2Lo * k;
        x3 += x4;
        double x0 = hfsq - x3;
        x0 -= f;
        double x1 = k * Ln2Hi;
        return x1 - x0;
    }
}
