// Tests for TsSharp.Core.GoSort (port of Go 1.26 slices/sort sorting). Expected values in GoSortTests.Data.cs were
// produced by running Go's real slices.SortFunc / slices.SortStableFunc / sort.Slice / slices.Sort on inputs from
// the same deterministic generator as below (the Go program is reproduced at the end of this file).
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Core;
using Xunit;

namespace TsSharp.Tests.Core;

public sealed partial class GoSortTests
{
    // ---- generator, mirrored from the Go program -------------------------------------------------------------------

    private struct Rng(ulong seed)
    {
        private ulong _s = seed;

        public ulong Next()
        {
            _s = _s * 6364136223846793005UL + 1442695040888963407UL;
            return _s >> 33;
        }

        public int Intn(int m) => (int)(Next() % (ulong)m);
    }

    private readonly record struct Pair(int Key, int Idx);

    private readonly struct KeyComparer : IComparer<Pair>
    {
        public int Compare(Pair x, Pair y) => x.Key.CompareTo(y.Key);
    }

    private static int[] Gen(int pattern, int n)
    {
        Rng r = new((ulong)pattern * 1000003UL + (ulong)n * 7919UL + 12345UL);
        int[] k = new int[n];
        for (int i = 0; i < n; i++)
        {
            k[i] = pattern switch
            {
                0 => r.Intn(3),
                1 => r.Intn(10),
                2 => r.Intn(n + 1),
                3 or 10 => i,
                4 or 11 => n - i,
                5 => 7,
                6 => i % 7,
                7 => i < n / 2 ? i : n - 1 - i,
                8 => i / 4,
                9 => (n - i) / 4,
                12 => i + 1,
                13 => r.Intn(2),
                14 => i < n / 2 ? i / 3 : (n - 1 - i) / 3,
                _ => throw new ArgumentOutOfRangeException(nameof(pattern)),
            };
        }
        if ((pattern == 10 || pattern == 11) && n > 1)
        {
            for (int s = 0; s < 3; s++)
            {
                int a = r.Intn(n);
                int b = r.Intn(n);
                (k[a], k[b]) = (k[b], k[a]);
            }
        }
        if (pattern == 12 && n > 0)
        {
            k[n - 1] = 0;
        }
        return k;
    }

    private static Pair[] PairsOf(int[] keys)
    {
        Pair[] p = new Pair[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            p[i] = new Pair(keys[i], i);
        }
        return p;
    }

    private static int[] Idxs(ReadOnlySpan<Pair> p)
    {
        int[] r = new int[p.Length];
        for (int i = 0; i < p.Length; i++)
        {
            r[i] = p[i].Idx;
        }
        return r;
    }

    private static ulong Fnv(ReadOnlySpan<Pair> p)
    {
        ulong h = 14695981039346656037UL;
        foreach (Pair e in p)
        {
            uint u = (uint)e.Idx;
            for (int b = 0; b < 4; b++)
            {
                h ^= (byte)(u >> (8 * b));
                h *= 1099511628211UL;
            }
        }
        return h;
    }

    private static readonly Comparison<Pair> s_cmpKey = static (a, b) => a.Key.CompareTo(b.Key);

    private static void AssertNoFailures(List<string> failures) =>
        Assert.True(failures.Count == 0, failures.Count + " mismatches:\n" + string.Join("\n", failures));

    // ---- unstable / stable / sort.Slice against Go -----------------------------------------------------------------

    [Fact]
    public void GeneratorCoversEveryPatternAndSize() =>
        Assert.Equal(NumPatterns * s_sizes.Length, s_hashes.Length);

    [Fact]
    public void SortFunc_MatchesGoSlicesSortFunc()
    {
        List<string> failures = [];
        foreach ((int p, int n, ulong expected, _, _) in s_hashes)
        {
            Pair[] a = PairsOf(Gen(p, n));
            GoSort.SortFunc(a, s_cmpKey);
            if (Fnv(a) != expected) failures.Add($"pattern {p} size {n}");

            Pair[] b = PairsOf(Gen(p, n));
            GoSort.SortFunc(b, default(KeyComparer));
            if (Fnv(b) != expected) failures.Add($"pattern {p} size {n} (struct comparer)");

            List<Pair> c = [.. PairsOf(Gen(p, n))];
            GoSort.SortFunc(c, s_cmpKey);
            if (Fnv(c.ToArray()) != expected) failures.Add($"pattern {p} size {n} (List)");
        }
        AssertNoFailures(failures);
    }

    [Fact]
    public void SortStableFunc_MatchesGoSlicesSortStableFunc()
    {
        List<string> failures = [];
        foreach ((int p, int n, _, ulong expected, _) in s_hashes)
        {
            Pair[] a = PairsOf(Gen(p, n));
            GoSort.SortStableFunc(a, s_cmpKey);
            if (Fnv(a) != expected) failures.Add($"pattern {p} size {n}");

            Pair[] b = PairsOf(Gen(p, n));
            GoSort.SortStableFunc(b, default(KeyComparer));
            if (Fnv(b) != expected) failures.Add($"pattern {p} size {n} (struct comparer)");

            List<Pair> c = [.. PairsOf(Gen(p, n))];
            GoSort.SortStableFunc(c, s_cmpKey);
            if (Fnv(c.ToArray()) != expected) failures.Add($"pattern {p} size {n} (List)");

            // A stable sort is unique: also check it really is stable.
            for (int i = 1; i < a.Length; i++)
            {
                if (a[i - 1].Key == a[i].Key && a[i - 1].Idx > a[i].Idx)
                {
                    failures.Add($"pattern {p} size {n} not stable at {i}");
                    break;
                }
            }
        }
        AssertNoFailures(failures);
    }

    [Fact]
    public void SortSlice_MatchesGoSortSlice()
    {
        List<string> failures = [];
        foreach ((int p, int n, _, ulong stable, ulong expected) in s_hashes)
        {
            Pair[] a = PairsOf(Gen(p, n));
            GoSort.SortSlice(a, static (x, y) => x.Key < y.Key);
            if (Fnv(a) != expected) failures.Add($"pattern {p} size {n}");

            Pair[] b = PairsOf(Gen(p, n));
            GoSort.SortSliceStable(b, static (x, y) => x.Key < y.Key);
            if (Fnv(b) != stable) failures.Add($"pattern {p} size {n} (SliceStable)");
        }
        AssertNoFailures(failures);
    }

    [Fact]
    public void PdqsortWithSmallLimit_MatchesGo()
    {
        // Forces the heapsort fallback (limit == 0) and the breakPatterns/limit-- path at every size.
        List<string> failures = [];
        KeyComparer cmp = default;
        foreach ((int p, int n, ulong l0, ulong l1, ulong l2) in s_limitedHashes)
        {
            int[] keys = Gen(p, n);
            ReadOnlySpan<ulong> expected = [l0, l1, l2];
            for (int limit = 0; limit < 3; limit++)
            {
                Pair[] a = PairsOf(keys);
                GoSort.PdqsortCmpFunc(a, 0, a.Length, limit, ref cmp);
                if (Fnv(a) != expected[limit]) failures.Add($"pattern {p} size {n} limit {limit}");
            }
        }
        AssertNoFailures(failures);
    }

    [Fact]
    public void SmallCases_FullSequencesMatchGo()
    {
        foreach ((int p, int n, int[] sortFunc, int[] sortStable) in s_sequences)
        {
            Pair[] a = PairsOf(Gen(p, n));
            GoSort.SortFunc(a, s_cmpKey);
            Assert.Equal(sortFunc, Idxs(a));

            Pair[] b = PairsOf(Gen(p, n));
            GoSort.SortStableFunc(b, s_cmpKey);
            Assert.Equal(sortStable, Idxs(b));
        }
    }

    [Fact]
    public void KillerAdversaryInputs_MatchGo()
    {
        foreach ((int[] keys, ulong sortFunc, ulong sortStable, ulong sortSlice) in s_killers)
        {
            Pair[] a = PairsOf(keys);
            GoSort.SortFunc(a, s_cmpKey);
            Assert.Equal(sortFunc, Fnv(a));

            Pair[] b = PairsOf(keys);
            GoSort.SortStableFunc(b, s_cmpKey);
            Assert.Equal(sortStable, Fnv(b));

            Pair[] c = PairsOf(keys);
            GoSort.SortSlice(c, static (x, y) => x.Key < y.Key);
            Assert.Equal(sortSlice, Fnv(c));
        }
    }

    [Fact]
    public void DotNetSortDiffersFromGo_SanityCheck()
    {
        // Documents why GoSort exists: .NET introsort orders equal keys differently.
        Pair[] go = PairsOf(Gen(0, 200));
        Pair[] net = PairsOf(Gen(0, 200));
        GoSort.SortFunc(go, s_cmpKey);
        Array.Sort(net, s_cmpKey);
        Assert.NotEqual(Fnv(go), Fnv(net));
    }

    // ---- strings ---------------------------------------------------------------------------------------------------

    private static string[] GenStrings()
    {
        Rng r = new(999);
        string[] strs = new string[NumStrings];
        StringBuilder sb = new();
        for (int i = 0; i < NumStrings; i++)
        {
            int l = r.Intn(4);
            sb.Clear();
            for (int j = 0; j < l; j++)
            {
                sb.Append(char.ConvertFromUtf32(s_stringPool[r.Intn(s_stringPool.Length)]));
            }
            strs[i] = sb.ToString();
        }
        return strs;
    }

    [Fact]
    public void SortStrings_MatchesGoCodePointOrder()
    {
        string[] a = GenStrings();
        GoSort.SortStrings(a);
        Assert.Equal(s_sortedStrings, a);

        string[] b = GenStrings();
        GoSort.Sort<string>(b);
        Assert.Equal(s_sortedStrings, b);

        List<string> c = [.. GenStrings()];
        GoSort.SortStrings(c);
        Assert.Equal(s_sortedStrings, c.ToArray());

        Assert.True(GoSort.IsSorted<string>(a));

        // The data really distinguishes code point order from UTF-16 ordinal order.
        string[] ordinal = GenStrings();
        Array.Sort(ordinal, StringComparer.Ordinal);
        Assert.NotEqual(s_sortedStrings, ordinal);
        Assert.False(GoSort.IsSorted<string>(ordinal));
    }

    [Fact]
    public void SortFuncOnStringPairs_MatchesGo()
    {
        string[] strs = GenStrings();
        (string S, int Idx)[] a = new (string, int)[strs.Length];
        for (int i = 0; i < strs.Length; i++)
        {
            a[i] = (strs[i], i);
        }
        (string S, int Idx)[] b = (ValueTuple<string, int>[])a.Clone();

        GoSort.SortFunc(a, static (x, y) => StringUtil.CompareCodePoints(x.S, y.S));
        GoSort.SortStableFunc(b, static (x, y) => StringUtil.CompareCodePoints(x.S, y.S));

        int[] ai = new int[a.Length], bi = new int[b.Length];
        for (int i = 0; i < a.Length; i++)
        {
            ai[i] = a[i].Idx;
            bi[i] = b[i].Idx;
        }
        Assert.Equal(s_stringSortFuncIdx, ai);
        Assert.Equal(s_stringSortStableIdx, bi);
    }

    // ---- floats ----------------------------------------------------------------------------------------------------

    [Fact]
    public void SortDoubles_MatchesGoIncludingNaNPayloadsAndSignedZeros()
    {
        Rng r = new(4242);
        double[] x = new double[NumFloats];
        for (int i = 0; i < x.Length; i++)
        {
            x[i] = BitConverter.UInt64BitsToDouble(s_floatPool[r.Intn(s_floatPool.Length)]);
        }
        GoSort.Sort<double>(x);
        ulong[] bits = new ulong[x.Length];
        for (int i = 0; i < x.Length; i++)
        {
            bits[i] = BitConverter.DoubleToUInt64Bits(x[i]);
        }
        Assert.Equal(s_sortedFloats, bits);
        Assert.True(GoSort.IsSorted<double>(x));
    }

    [Fact]
    public void SortInts_Ascending()
    {
        int[] keys = Gen(2, 1000);
        GoSort.Sort<int>(keys);
        Assert.True(GoSort.IsSorted<int>(keys));
        for (int i = 1; i < keys.Length; i++)
        {
            Assert.True(keys[i - 1] <= keys[i]);
        }
    }

    // ---- IsSorted, BinarySearch, Search, Find ----------------------------------------------------------------------

    [Fact]
    public void IsSortedFunc_Basics()
    {
        Pair[] p = [new(1, 0), new(1, 1), new(2, 2)];
        Assert.True(GoSort.IsSortedFunc<Pair>(p, s_cmpKey));
        Assert.True(GoSort.IsSortedFunc<Pair, KeyComparer>(p, default));
        Assert.True(GoSort.IsSortedFunc<Pair>([], s_cmpKey));
        Pair[] q = [new(2, 0), new(1, 1)];
        Assert.False(GoSort.IsSortedFunc<Pair>(q, s_cmpKey));
        Assert.False(GoSort.IsSorted<int>([3, 1, 2]));
        Assert.True(GoSort.IsSorted<int>([1, 1, 2]));
    }

    [Fact]
    public void BinarySearch_GoSemantics()
    {
        // From Go's slices.BinarySearch example.
        string[] names = ["Alice", "Bob", "Vera"];
        Assert.Equal((2, true), GoSort.BinarySearch<string>(names, "Vera"));
        Assert.Equal((1, false), GoSort.BinarySearch<string>(names, "Bill"));

        int[] dup = [1, 2, 2, 2, 3];
        Assert.Equal((1, true), GoSort.BinarySearch<int>(dup, 2));
        Assert.Equal((0, false), GoSort.BinarySearch<int>(dup, 0));
        Assert.Equal((4, true), GoSort.BinarySearch<int>(dup, 3));
        Assert.Equal((5, false), GoSort.BinarySearch<int>(dup, 4));
        Assert.Equal((0, false), GoSort.BinarySearch<int>([], 4));

        double[] f = [double.NaN, -1, 0, 1];
        Assert.Equal((0, true), GoSort.BinarySearch<double>(f, double.NaN));
        Assert.Equal((2, true), GoSort.BinarySearch<double>(f, -0.0));

        // Code point order: U+E000 sorts before U+10000 (ordinal UTF-16 would put the surrogate pair first).
        string[] cp = ["a", "\uE000", "\U00010000"];
        Assert.Equal((2, true), GoSort.BinarySearch<string>(cp, "\U00010000"));
        Assert.Equal((1, true), GoSort.BinarySearch<string>(cp, "\uE000"));
    }

    [Fact]
    public void BinarySearchFunc_GoSemantics()
    {
        // From Go's slices.BinarySearchFunc example.
        (string Name, int Age)[] people = [("Alice", 55), ("Bob", 24), ("Gopher", 13)];
        (int index, bool found) = GoSort.BinarySearchFunc<(string Name, int Age), string>(
            people, "Bob", static (a, b) => StringUtil.CompareCodePoints(a.Name, b));
        Assert.Equal(1, index);
        Assert.True(found);

        (index, found) = GoSort.BinarySearchFunc<(string Name, int Age), string>(
            people, "Carol", static (a, b) => StringUtil.CompareCodePoints(a.Name, b));
        Assert.Equal(2, index);
        Assert.False(found);

        int[] dup = [1, 3, 3, 5];
        Assert.Equal((1, true), GoSort.BinarySearchFunc<int, int>(dup, 3, static (e, t) => e.CompareTo(t)));
        Assert.Equal((4, false), GoSort.BinarySearchFunc<int, int>(dup, 9, static (e, t) => e.CompareTo(t)));
    }

    [Fact]
    public void Search_And_Find_GoSemantics()
    {
        Assert.Equal(23, GoSort.Search(100, static i => i >= 23));
        Assert.Equal(0, GoSort.Search(0, static _ => true));
        Assert.Equal(10, GoSort.Search(10, static _ => false));
        Assert.Equal(0, GoSort.Search(10, static _ => true));

        int[] a = [1, 3, 6, 10, 15, 21, 28, 36, 45, 55];
        Assert.Equal(2, GoSort.Search(a.Length, i => a[i] >= 6));
        Assert.Equal(3, GoSort.Search(a.Length, i => a[i] >= 7));

        Assert.Equal((2, true), GoSort.Find(a.Length, i => 6.CompareTo(a[i])));
        Assert.Equal((3, false), GoSort.Find(a.Length, i => 7.CompareTo(a[i])));
        Assert.Equal((10, false), GoSort.Find(a.Length, i => 99.CompareTo(a[i])));
    }

    // ---- internals -------------------------------------------------------------------------------------------------

    [Fact]
    public void BitsLenAndNextPowerOfTwo_MatchGo()
    {
        Assert.Equal(0, GoSort.BitsLen(0));
        Assert.Equal(1, GoSort.BitsLen(1));
        Assert.Equal(2, GoSort.BitsLen(2));
        Assert.Equal(2, GoSort.BitsLen(3));
        Assert.Equal(13, GoSort.BitsLen(5000));
        Assert.Equal(31, GoSort.BitsLen(int.MaxValue));
        Assert.Equal(1UL, GoSort.NextPowerOfTwo(0));
        Assert.Equal(16UL, GoSort.NextPowerOfTwo(8));
        Assert.Equal(16UL, GoSort.NextPowerOfTwo(15));
    }

    [Fact]
    public void SortingDoesNotAllocate()
    {
        Pair[] a = PairsOf(Gen(1, 5000));
        Pair[] b = PairsOf(Gen(1, 5000));
        // Warm up (JIT) first.
        GoSort.SortFunc(PairsOf(Gen(1, 100)), default(KeyComparer));
        GoSort.SortStableFunc(PairsOf(Gen(1, 100)), default(KeyComparer));
        GoSort.SortFunc(PairsOf(Gen(1, 100)), s_cmpKey);

        // The runtime can, rarely, allocate something of its own on this thread (seen once: 4,456 bytes). A sort that
        // allocates does so every time, so one round without any allocation is proof.
        long allocated = long.MaxValue;
        for (int round = 0; round < 5 && allocated != 0; round++)
        {
            PairsOf(Gen(1, 5000)).CopyTo(a, 0);
            PairsOf(Gen(1, 5000)).CopyTo(b, 0);
            long before = GC.GetAllocatedBytesForCurrentThread();
            GoSort.SortFunc(a, default(KeyComparer));
            GoSort.SortStableFunc(b, default(KeyComparer));
            GoSort.SortFunc(a, s_cmpKey);
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        Assert.Equal(0, allocated);
    }
}

// ==== GENERATOR (reproduces GoSortTests.Data.cs) ==========================================================
// Setup: put main.go and go.mod ("module gosortgen\n\ngo 1.26") in an empty directory outside the repo, then
// create zsort_copy.go there with gen_copy.py (a copy of Go's slices/zsortanyfunc.go in package main with
// coverage counters; behaviour unchanged, cross-checked against slices.SortFunc on every case), then run
// `go -C <dir> run . <repo>/tests/TsSharp.Tests/Core/GoSortTests.Data.cs`.
//
// ---- gen_copy.py ----
// # Copies Go's slices/zsortanyfunc.go into package main with coverage counters (behaviour unchanged).
// import re, sys, pathlib
// src = pathlib.Path(r"C:/Program Files/Go/src/slices/zsortanyfunc.go").read_text()
// src = src.replace("package slices", "package main", 1)
// for fn in ["heapSortCmpFunc", "breakPatternsCmpFunc", "partitionEqualCmpFunc", "partialInsertionSortCmpFunc",
//            "reverseRangeCmpFunc", "symMergeCmpFunc", "rotateCmpFunc", "partitionCmpFunc", "insertionSortCmpFunc"]:
//     pat = re.compile(r"(func " + fn + r"\[E any\]\([^\n]*\{\n)")
//     src, n = pat.subn(lambda m: m.group(1) + "\tcov[\"" + fn + "\"]++\n", src)
//     assert n == 1, fn
// pathlib.Path(sys.argv[1]).write_text(src)
//
// ---- main.go ----
// // Generates expected outputs of Go's sort algorithms for ts-sharp's GoSortTests.
// // Usage: go run . <output .cs path>
// package main
//
// import (
// 	"cmp"
// 	"fmt"
// 	"math"
// 	"math/bits"
// 	"os"
// 	"slices"
// 	"sort"
// 	"strings"
// )
//
// // ---- support copied from slices/sort.go (needed by zsort_copy.go) ----
//
// type sortedHint int
//
// const (
// 	unknownHint sortedHint = iota
// 	increasingHint
// 	decreasingHint
// )
//
// type xorshift uint64
//
// func (r *xorshift) Next() uint64 {
// 	*r ^= *r << 13
// 	*r ^= *r >> 7
// 	*r ^= *r << 17
// 	return uint64(*r)
// }
//
// func nextPowerOfTwo(length int) uint {
// 	return 1 << bits.Len(uint(length))
// }
//
// var cov = map[string]int{}
//
// // ---- deterministic generator (mirrored in C#) ----
//
// type rng struct{ s uint64 }
//
// func (r *rng) next() uint64 {
// 	r.s = r.s*6364136223846793005 + 1442695040888963407
// 	return r.s >> 33
// }
//
// func (r *rng) intn(m int) int { return int(r.next() % uint64(m)) }
//
// const numPatterns = 15
//
// func gen(pattern, n int) []int {
// 	r := rng{uint64(pattern)*1000003 + uint64(n)*7919 + 12345}
// 	k := make([]int, n)
// 	for i := range k {
// 		switch pattern {
// 		case 0:
// 			k[i] = r.intn(3)
// 		case 1:
// 			k[i] = r.intn(10)
// 		case 2:
// 			k[i] = r.intn(n + 1)
// 		case 3, 10:
// 			k[i] = i
// 		case 4, 11:
// 			k[i] = n - i
// 		case 5:
// 			k[i] = 7
// 		case 6:
// 			k[i] = i % 7
// 		case 7:
// 			if i < n/2 {
// 				k[i] = i
// 			} else {
// 				k[i] = n - 1 - i
// 			}
// 		case 8:
// 			k[i] = i / 4
// 		case 9:
// 			k[i] = (n - i) / 4
// 		case 12:
// 			k[i] = i + 1
// 		case 13:
// 			k[i] = r.intn(2)
// 		case 14:
// 			if i < n/2 {
// 				k[i] = i / 3
// 			} else {
// 				k[i] = (n - 1 - i) / 3
// 			}
// 		}
// 	}
// 	if (pattern == 10 || pattern == 11) && n > 1 {
// 		for s := 0; s < 3; s++ {
// 			a := r.intn(n)
// 			b := r.intn(n)
// 			k[a], k[b] = k[b], k[a]
// 		}
// 	}
// 	if pattern == 12 && n > 0 {
// 		k[n-1] = 0
// 	}
// 	return k
// }
//
// type pair struct{ key, idx int }
//
// func pairsOf(keys []int) []pair {
// 	p := make([]pair, len(keys))
// 	for i, k := range keys {
// 		p[i] = pair{k, i}
// 	}
// 	return p
// }
//
// func cmpKey(a, b pair) int { return cmp.Compare(a.key, b.key) }
//
// func idxs(p []pair) []int {
// 	r := make([]int, len(p))
// 	for i := range p {
// 		r[i] = p[i].idx
// 	}
// 	return r
// }
//
// func fnv(seq []int) uint64 {
// 	h := uint64(14695981039346656037)
// 	for _, v := range seq {
// 		u := uint32(v)
// 		for b := 0; b < 4; b++ {
// 			h ^= uint64(byte(u >> (8 * b)))
// 			h *= 1099511628211
// 		}
// 	}
// 	return h
// }
//
// // McIlroy, "A Killer Adversary for Quicksort" (1999), run against slices.SortFunc.
// func killer(n int) []int {
// 	gas := n
// 	val := make([]int, n)
// 	for i := range val {
// 		val[i] = gas
// 	}
// 	candidate, nsolid := 0, 0
// 	ptr := make([]int, n)
// 	for i := range ptr {
// 		ptr[i] = i
// 	}
// 	sortFn := killerSort
// 	sortFn(ptr, func(x, y int) int {
// 		if val[x] == gas && val[y] == gas {
// 			if x == candidate {
// 				val[x] = nsolid
// 			} else {
// 				val[y] = nsolid
// 			}
// 			nsolid++
// 		}
// 		if val[x] == gas {
// 			candidate = x
// 		} else if val[y] == gas {
// 			candidate = y
// 		}
// 		return val[x] - val[y]
// 	})
// 	return val
// }
//
// func sortAll(keys []int) (sf, st, sl []int) {
// 	a := pairsOf(keys)
// 	slices.SortFunc(a, cmpKey)
// 	b := pairsOf(keys)
// 	slices.SortStableFunc(b, cmpKey)
// 	c := pairsOf(keys)
// 	sort.Slice(c, func(i, j int) bool { return c[i].key < c[j].key })
// 	// cross-checks
// 	d := pairsOf(keys)
// 	n := len(d)
// 	pdqsortCmpFunc(d, 0, n, bits.Len(uint(n)), cmpKey)
// 	e := pairsOf(keys)
// 	sort.SliceStable(e, func(i, j int) bool { return e[i].key < e[j].key })
// 	if !slices.Equal(idxs(a), idxs(d)) {
// 		fmt.Fprintln(os.Stderr, "MISMATCH copy vs slices.SortFunc n=", n)
// 	}
// 	if !slices.Equal(idxs(a), idxs(c)) {
// 		fmt.Fprintln(os.Stderr, "NOTE sort.Slice differs from slices.SortFunc n=", n)
// 	}
// 	if !slices.Equal(idxs(b), idxs(e)) {
// 		fmt.Fprintln(os.Stderr, "MISMATCH SliceStable vs SortStableFunc n=", n)
// 	}
// 	return idxs(a), idxs(b), idxs(c)
// }
//
// func limited(keys []int, limit int) []int {
// 	d := pairsOf(keys)
// 	pdqsortCmpFunc(d, 0, len(d), limit, cmpKey)
// 	return idxs(d)
// }
//
// func intList(s []int) string {
// 	var b strings.Builder
// 	b.WriteString("[")
// 	for i, v := range s {
// 		if i > 0 {
// 			b.WriteString(", ")
// 		}
// 		fmt.Fprintf(&b, "%d", v)
// 	}
// 	b.WriteString("]")
// 	return b.String()
// }
//
// func csString(cps []rune) string {
// 	var b strings.Builder
// 	b.WriteString("\"")
// 	for _, c := range cps {
// 		if c >= 'a' && c <= 'z' {
// 			b.WriteRune(c)
// 		} else if c > 0xFFFF {
// 			fmt.Fprintf(&b, "\\U%08X", c)
// 		} else {
// 			fmt.Fprintf(&b, "\\u%04X", c)
// 		}
// 	}
// 	b.WriteString("\"")
// 	return b.String()
// }
//
// func main() {
// 	out := &strings.Builder{}
// 	w := func(format string, args ...any) { fmt.Fprintf(out, format, args...) }
// 	sizes := []int{0, 1, 2, 5, 12, 13, 20, 21, 33, 50, 51, 100, 200, 1000, 5000}
// 	killerSizes := []int{50, 100, 500, 1000}
//
// 	w("    internal static readonly int[] s_sizes = %s;\n\n", intList(sizes))
// 	w("    internal const int NumPatterns = %d;\n\n", numPatterns)
//
// 	w("    // (pattern, size, slices.SortFunc, slices.SortStableFunc, sort.Slice) FNV-1a 64 of the originalIndex sequence.\n")
// 	w("    internal static readonly (int Pattern, int Size, ulong SortFunc, ulong SortStable, ulong SortSlice)[] s_hashes =\n    [\n")
// 	for p := 0; p < numPatterns; p++ {
// 		for _, n := range sizes {
// 			sf, st, sl := sortAll(gen(p, n))
// 			w("        (%d, %d, 0x%016XUL, 0x%016XUL, 0x%016XUL),\n", p, n, fnv(sf), fnv(st), fnv(sl))
// 		}
// 	}
// 	w("    ];\n\n")
//
// 	w("    // pdqsortCmpFunc(data, 0, n, limit) with limit 0, 1, 2 (forces the heapsort fallback early).\n")
// 	w("    internal static readonly (int Pattern, int Size, ulong Limit0, ulong Limit1, ulong Limit2)[] s_limitedHashes =\n    [\n")
// 	for p := 0; p < numPatterns; p++ {
// 		for _, n := range sizes {
// 			keys := gen(p, n)
// 			w("        (%d, %d, 0x%016XUL, 0x%016XUL, 0x%016XUL),\n", p, n, fnv(limited(keys, 0)), fnv(limited(keys, 1)), fnv(limited(keys, 2)))
// 		}
// 	}
// 	w("    ];\n\n")
//
// 	w("    // Full originalIndex sequences for a few small cases: (pattern, size, SortFunc, SortStable).\n")
// 	w("    internal static readonly (int Pattern, int Size, int[] SortFunc, int[] SortStable)[] s_sequences =\n    [\n")
// 	for _, p := range []int{0, 1, 13} {
// 		for _, n := range []int{5, 12, 13, 20, 21, 33, 50} {
// 			sf, st, _ := sortAll(gen(p, n))
// 			w("        (%d, %d, %s, %s),\n", p, n, intList(sf), intList(st))
// 		}
// 	}
// 	w("    ];\n\n")
//
// 	before := cov["heapSortCmpFunc"]
// 	w("    // McIlroy killer-adversary inputs generated against slices.SortFunc, and the expected hashes.\n")
// 	w("    internal static readonly (int[] Keys, ulong SortFunc, ulong SortStable, ulong SortSlice)[] s_killers =\n    [\n")
// 	for _, n := range killerSizes {
// 		keys := killer(n)
// 		sf, st, sl := sortAll(keys)
// 		w("        (%s, 0x%016XUL, 0x%016XUL, 0x%016XUL),\n", intList(keys), fnv(sf), fnv(st), fnv(sl))
// 	}
// 	w("    ];\n\n")
// 	fmt.Fprintln(os.Stderr, "heapsort calls on killer inputs (via copy):", cov["heapSortCmpFunc"]-before)
//
// 	// Strings: code points chosen to exercise UTF-8 (code point) vs UTF-16 ordering.
// 	pool := []rune{'a', 'b', 'c', 0xE9, 0x3042, 0xD7FF, 0xE000, 0xFFFD, 0xFFFF, 0x10000, 0x1F600, 0x10FFFF}
// 	r := rng{999}
// 	const numStrings = 300
// 	strs := make([]string, numStrings)
// 	cps := make([][]rune, numStrings)
// 	for i := range strs {
// 		l := r.intn(4)
// 		c := make([]rune, l)
// 		for j := range c {
// 			c[j] = pool[r.intn(len(pool))]
// 		}
// 		cps[i] = c
// 		strs[i] = string(c)
// 	}
// 	w("    internal static readonly int[] s_stringPool = %s;\n", intList(func() []int {
// 		x := make([]int, len(pool))
// 		for i, c := range pool {
// 			x[i] = int(c)
// 		}
// 		return x
// 	}()))
// 	w("    internal const int NumStrings = %d;\n\n", numStrings)
// 	sorted := slices.Clone(strs)
// 	slices.Sort(sorted)
// 	sorted2 := slices.Clone(strs)
// 	sort.Strings(sorted2)
// 	if !slices.Equal(sorted, sorted2) {
// 		fmt.Fprintln(os.Stderr, "MISMATCH sort.Strings")
// 	}
// 	w("    // slices.Sort on the generated strings.\n    internal static readonly string[] s_sortedStrings =\n    [\n")
// 	for _, s := range sorted {
// 		w("        %s,\n", csString([]rune(s)))
// 	}
// 	w("    ];\n\n")
// 	type spair struct {
// 		s   string
// 		idx int
// 	}
// 	sp := make([]spair, numStrings)
// 	for i := range sp {
// 		sp[i] = spair{strs[i], i}
// 	}
// 	sp2 := slices.Clone(sp)
// 	slices.SortFunc(sp, func(a, b spair) int { return strings.Compare(a.s, b.s) })
// 	slices.SortStableFunc(sp2, func(a, b spair) int { return strings.Compare(a.s, b.s) })
// 	si := make([]int, numStrings)
// 	si2 := make([]int, numStrings)
// 	for i := range sp {
// 		si[i] = sp[i].idx
// 		si2[i] = sp2[i].idx
// 	}
// 	w("    // slices.SortFunc / SortStableFunc over (string, index) by strings.Compare: index sequences.\n")
// 	w("    internal static readonly int[] s_stringSortFuncIdx = %s;\n", intList(si))
// 	w("    internal static readonly int[] s_stringSortStableIdx = %s;\n\n", intList(si2))
//
// 	// Floats: NaN payloads, signed zeros, infinities.
// 	fpool := []uint64{
// 		math.Float64bits(math.NaN()), 0x7FF8000000000000, 0xFFF8000000000000,
// 		math.Float64bits(math.Copysign(0, -1)), 0, math.Float64bits(1), math.Float64bits(-1),
// 		math.Float64bits(math.Inf(1)), math.Float64bits(math.Inf(-1)), math.Float64bits(2.5),
// 	}
// 	r = rng{4242}
// 	const numFloats = 120
// 	fl := make([]float64, numFloats)
// 	for i := range fl {
// 		fl[i] = math.Float64frombits(fpool[r.intn(len(fpool))])
// 	}
// 	fpoolS := make([]string, len(fpool))
// 	for i, b := range fpool {
// 		fpoolS[i] = fmt.Sprintf("0x%016XUL", b)
// 	}
// 	w("    internal static readonly ulong[] s_floatPool = [%s];\n", strings.Join(fpoolS, ", "))
// 	w("    internal const int NumFloats = %d;\n", numFloats)
// 	slices.Sort(fl)
// 	fb := make([]string, numFloats)
// 	for i, f := range fl {
// 		fb[i] = fmt.Sprintf("0x%016XUL", math.Float64bits(f))
// 	}
// 	w("    // slices.Sort on the generated float64 values: bit patterns of the result.\n")
// 	w("    internal static readonly ulong[] s_sortedFloats =\n    [\n")
// 	for i := 0; i < len(fb); i += 6 {
// 		end := min(i+6, len(fb))
// 		w("        %s,\n", strings.Join(fb[i:end], ", "))
// 	}
// 	w("    ];\n")
//
// 	header := "// Generated by a Go 1.26 program (see the comment at the end of GoSortTests.cs); do not edit by hand.\n" +
// 		"// Expected outputs of Go's slices.SortFunc, slices.SortStableFunc, sort.Slice and slices.Sort.\n" +
// 		"namespace TsSharp.Tests.Core;\n\npublic sealed partial class GoSortTests\n{\n"
// 	if err := os.WriteFile(os.Args[1], []byte(header+out.String()+"}\n"), 0o644); err != nil {
// 		panic(err)
// 	}
// 	keys := make([]string, 0, len(cov))
// 	for k := range cov {
// 		keys = append(keys, k)
// 	}
// 	slices.Sort(keys)
// 	for _, k := range keys {
// 		fmt.Fprintf(os.Stderr, "cov %s = %d\n", k, cov[k])
// 	}
// }
//
// // killerSort is slices.SortFunc via the (behaviour-identical) instrumented copy, so coverage is visible.
// func killerSort(x []int, c func(a, b int) int) {
// 	n := len(x)
// 	pdqsortCmpFunc(x, 0, n, bits.Len(uint(n)), c)
// }
