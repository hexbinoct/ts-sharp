// Ported from Go's math/rand/v2 (pcg.go: PCG; rand.go: Rand.IntN / uint64n on a 64-bit platform), so ported tests that
// seed a generator draw the same sequence as Go.
// Copyright 2023 The Go Authors. All rights reserved. Use of this source code is governed by a BSD-style license.
using System;
using Xunit;

namespace TsSharp.Tests.TestUtil;

/// <summary>Go: <c>rand.New(rand.NewPCG(seed1, seed2))</c>.</summary>
internal sealed class GoRand(ulong seed1, ulong seed2)
{
    private ulong _hi = seed1;
    private ulong _lo = seed2;

    private (ulong hi, ulong lo) Next()
    {
        const ulong mulHi = 2549297995355413924;
        const ulong mulLo = 4865540595714422341;
        const ulong incHi = 6364136223846793005;
        const ulong incLo = 1442695040888963407;

        // state = state * mul + inc
        ulong hi = Math.BigMul(_lo, mulLo, out ulong lo);
        hi += _hi * mulLo + _lo * mulHi;
        ulong sum = lo + incLo;
        ulong carry = sum < lo ? 1UL : 0UL;
        lo = sum;
        hi = hi + incHi + carry;
        _lo = lo;
        _hi = hi;
        return (hi, lo);
    }

    /// <summary>Go: <c>(*PCG).Uint64</c> (DXSM output).</summary>
    public ulong Uint64()
    {
        (ulong hi, ulong lo) = Next();
        const ulong cheapMul = 0xda942042e4dd58b5;
        hi ^= hi >> 32;
        hi *= cheapMul;
        hi ^= hi >> 48;
        hi *= lo | 1;
        return hi;
    }

    private ulong Uint64N(ulong n)
    {
        if ((n & (n - 1)) == 0)
        {
            // n is power of two, can mask
            return Uint64() & (n - 1);
        }
        ulong hi = Math.BigMul(Uint64(), n, out ulong lo);
        if (lo < n)
        {
            ulong thresh = unchecked(0 - n) % n;
            while (lo < thresh)
            {
                hi = Math.BigMul(Uint64(), n, out lo);
            }
        }
        return hi;
    }

    /// <summary>Go: <c>(*Rand).IntN</c>.</summary>
    public int IntN(int n)
    {
        if (n <= 0)
        {
            throw new InvalidOperationException("invalid argument to IntN");
        }
        return (int)Uint64N((ulong)n);
    }
}

public sealed class GoRandTests
{
    [Fact]
    public void TestMatchesGo()
    {
        // Values printed by Go 1.24 for rand.New(rand.NewPCG(1, 2)).
        var rng = new GoRand(1, 2);
        int[][] expected = [[0, 1, 5, 79], [0, 0, 3, 44], [1, 0, 4, 44], [3, 0, 2, 78], [3, 1, 0, 33]];
        foreach (int[] row in expected)
        {
            Assert.Equal(row, new[] { rng.IntN(4), rng.IntN(3), rng.IntN(7), rng.IntN(100) });
        }
        Assert.Equal(14192431797130687760UL, new GoRand(1, 2).Uint64());
    }
}
