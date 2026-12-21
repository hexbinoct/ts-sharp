// Not a port: deterministic regression tests over large generated input sets. The expected hashes were computed
// once by running the original Go code (tsc/internal/jsnum and Go's math package, Go 1.26.3, windows/amd64 with
// FMA) on the same SplitMix64-generated inputs, and cross-checked with Node.js v24 where JS defines the result
// (Number::toString, %, ToInt32). See the jsnum lane report for the full differential runs (millions of cases).
using System;
using System.Globalization;
using System.Text;
using TsSharp.JsNum;
using Xunit;

namespace TsSharp.Tests.JsNum;

public class RegressionHashTests
{
    private struct SplitMix64(ulong seed)
    {
        private ulong _s = seed;

        public ulong Next()
        {
            _s += 0x9E3779B97F4A7C15UL;
            ulong z = _s;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    // FNV-1a 64 over the UTF-8 bytes of each item followed by '\n'.
    private struct Fnv()
    {
        public ulong H = 14695981039346656037UL;

        public void Add(string s)
        {
            foreach (byte b in Encoding.UTF8.GetBytes(s))
            {
                H ^= b;
                H *= 1099511628211UL;
            }
            H ^= '\n';
            H *= 1099511628211UL;
        }
    }

    private static string Hb(double x) => BitConverter.DoubleToUInt64Bits(x).ToString("x16", CultureInfo.InvariantCulture);

    private static double Fb(ulong u) => BitConverter.UInt64BitsToDouble(u);

    [Fact]
    public void String_200kRandomBitPatterns()
    {
        var r = new SplitMix64(1);
        var h = new Fnv();
        for (int i = 0; i < 200000; i++)
        {
            Number n = Fb(r.Next());
            string s = n.String();
            h.Add(s);
            if (!n.IsNaN())
            {
                // Round trip (Go's TestStringRoundtrip property, over random inputs).
                Assert.Equal(BitConverter.DoubleToUInt64Bits((double)n) & (n == 0 ? 0x7FFFFFFFFFFFFFFFUL : ulong.MaxValue),
                    BitConverter.DoubleToUInt64Bits((double)JsNumUtil.FromString(s)));
            }
        }
        Assert.Equal(0xfb405fd5af2d9b30UL, h.H);
    }

    [Fact]
    public void Exponentiate_100kPairs()
    {
        var r = new SplitMix64(2);
        var h = new Fnv();
        for (int i = 0; i < 100000; i++)
        {
            ulong z = r.Next();
            double b, e;
            switch (z % 4)
            {
                case 0:
                    b = (long)((z >> 8) % 41) - 20;
                    e = (z >> 20) % 300;
                    break;
                case 1:
                    b = Fb(r.Next());
                    e = (long)((z >> 16) % 121) - 60;
                    break;
                case 2:
                    b = (z >> 8) % 100000 / 1000.0;
                    e = ((long)((z >> 32) % 161) - 80) / 8.0;
                    break;
                default:
                    b = Fb(r.Next());
                    e = Fb(r.Next());
                    break;
            }
            h.Add(Hb((double)((Number)b).Exponentiate(e)));
        }
        Assert.Equal(0x557c0a9e4d1b60f7UL, h.H);
    }

    [Fact]
    public void GoMathExpLog_100k()
    {
        // The expected hash comes from Go's FMA code path (math/exp_amd64.s); our Exp mirrors Go's CPU check.
        Assert.SkipUnless(GoMath.UseFma, "expected hash was computed on the FMA path of math.Exp");
        var r = new SplitMix64(3);
        var h = new Fnv();
        for (int i = 0; i < 100000; i++)
        {
            double x = (r.Next() >> 11) * Math.ScaleB(1.0, -53) * 1460 - 750;
            h.Add(Hb(GoMath.Exp(x)));
            h.Add(Hb(GoMath.Log(Math.Abs(Fb(r.Next())))));
        }
        Assert.Equal(0xa615ee37afc05822UL, h.H);
    }

    [Fact]
    public void RemainderToInt32_100k()
    {
        var r = new SplitMix64(4);
        var h = new Fnv();
        for (int i = 0; i < 100000; i++)
        {
            double x = Fb(r.Next());
            ulong z = r.Next();
            double y = z % 2 == 0 ? Fb(r.Next()) : ((long)((z >> 8) % 2001) - 1000) / 16.0;
            h.Add(Hb((double)((Number)x).Remainder(y)));
            h.Add(((Number)x).ToInt32().ToString(CultureInfo.InvariantCulture));
            h.Add(((Number)((double)(long)z / 1024)).ToInt32().ToString(CultureInfo.InvariantCulture));
        }
        Assert.Equal(0xd2e4b33ac98cda88UL, h.H);
    }

    [Theory]
    // (x bits, expected Go math.Exp(x) bits on the non-FMA path, on the FMA path) of math/exp_amd64.s, for inputs
    // where the two paths differ; checks the path not taken on this machine as well. Expected values from
    // Go 1.26.3 linux/amd64 with GODEBUG=cpu.fma=off and with the default (FMA) path.
    [InlineData(0xc02c238cafa8471aUL, 0x3eaa07a914d0886eUL, 0x3eaa07a914d0886dUL)] // -14.0694327252309
    [InlineData(0x407093695cbae6d4UL, 0x57d89ee87281e48cUL, 0x57d89ee87281e48dUL)] // 265.2132231999251
    [InlineData(0xc0750834cc035069UL, 0x2196db392fede2c2UL, 0x2196db392fede2c1UL)] // -336.51288987440654
    [InlineData(0xc0857a665e0494cdUL, 0x01f5a4325593cca0UL, 0x01f5a4325593cc9fUL)] // -687.2999840124045
    [InlineData(0x402dba35b36b746cUL, 0x4145c334071ecc62UL, 0x4145c334071ecc61UL)] // 14.863690955035246
    [InlineData(0x40174e7eaa0e9cfcUL, 0x4075338dbacb7ce0UL, 0x4075338dbacb7ce1UL)] // 5.826655060903473
    [InlineData(0x3ffc504c44b8a090UL, 0x4017795fa24c71daUL, 0x4017795fa24c71dbUL)] // 1.7696039852544665
    [InlineData(0xc02d909ef16b213eUL, 0x3e99847a26a9fb12UL, 0x3e99847a26a9fb11UL)] // -14.78246263916719
    [InlineData(0xc028304810806090UL, 0x3ed7739b32eb4e26UL, 0x3ed7739b32eb4e27UL)] // -12.094299808188481
    [InlineData(0x402c3afcde8875f8UL, 0x4134974dd1742a4eUL, 0x4134974dd1742a4fUL)] // 14.115210489423575
    public void GoMathExp_BothPaths(ulong x, ulong noFma, ulong fma)
    {
        Assert.Equal(noFma, BitConverter.DoubleToUInt64Bits(GoMath.Exp(Fb(x), useFma: false)));
        Assert.Equal(fma, BitConverter.DoubleToUInt64Bits(GoMath.Exp(Fb(x), useFma: true)));
    }
}
