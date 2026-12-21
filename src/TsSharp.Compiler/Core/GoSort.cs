// Ported from Go 1.26 standard library: src/slices/sort.go, src/slices/zsortanyfunc.go, src/slices/zsortordered.go,
// src/sort/sort.go, src/sort/zsortfunc.go, src/sort/slice.go, src/sort/search.go
// Copyright (c) The Go Authors. BSD-style license.
// Go's license (BSD 3-Clause, https://go.dev/LICENSE) requires this notice to be kept with the ported code.
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TsSharp.Core;

/// <summary>
/// Exact ports of Go's standard-library sorting and searching (<c>slices</c> and <c>sort</c> packages).
/// Go's unstable sorts are pattern-defeating quicksort; .NET's <c>Array.Sort</c> is introsort, which orders equal
/// elements differently. Use these wherever tsgo sorts and the order can reach output, so equal keys end up in the
/// same order as in tsgo. Nothing here allocates while sorting (beyond what the caller's comparer does).
/// </summary>
/// <remarks>
/// Strings: Go orders strings by UTF-8 bytes (= code point order). <see cref="SortStrings(Span{string})"/>,
/// <see cref="Sort{T}(Span{T})"/>, <see cref="IsSorted{T}(ReadOnlySpan{T})"/> and
/// <see cref="BinarySearch{T}(ReadOnlySpan{T}, T)"/> use <see cref="StringUtil.CompareCodePoints(string, string)"/>
/// for <see cref="string"/>; when passing your own comparison, use that function rather than ordinal comparison.
/// </remarks>
public static partial class GoSort
{
    // ---- slices.Sort / slices.SortFunc / slices.SortStableFunc --------------------------------------------------

    /// <summary>
    /// Go <c>slices.Sort</c> (<c>pdqsortOrdered</c>): sorts <paramref name="x"/> in ascending order using
    /// <see cref="IComparable{T}.CompareTo(T)"/>. Not stable. For <see cref="string"/> it compares by code point,
    /// like Go. For <see cref="double"/>/<see cref="float"/>, <c>CompareTo</c> orders NaN before all other values
    /// and treats -0.0 equal to 0.0, which is exactly Go's <c>cmp.Less</c>.
    /// </summary>
    public static void Sort<T>(Span<T> x) where T : IComparable<T>
    {
        if (typeof(T) == typeof(string))
        {
            SortStrings(AsStringSpan(x));
            return;
        }
        int n = x.Length;
        OrderedComparer<T> cmp = default;
        PdqsortCmpFunc(x, 0, n, BitsLen(n), ref cmp);
    }

    /// <summary>
    /// Go <c>slices.Sort</c> / <c>sort.Strings</c> on <c>[]string</c>: ascending code point order (Go compares the
    /// UTF-8 bytes). Not stable (irrelevant for strings, whose equal elements are indistinguishable).
    /// </summary>
    public static void SortStrings(Span<string> x)
    {
        int n = x.Length;
        CodePointComparer cmp = default;
        PdqsortCmpFunc(x, 0, n, BitsLen(n), ref cmp);
    }

    /// <summary>Go <c>slices.Sort</c> / <c>sort.Strings</c> on the elements of a <see cref="List{T}"/>.</summary>
    public static void SortStrings(List<string> x) => SortStrings(CollectionsMarshal.AsSpan(x));

    /// <summary>
    /// Go <c>slices.SortFunc</c> (<c>pdqsortCmpFunc</c>): sorts <paramref name="x"/> in ascending order as
    /// determined by <paramref name="cmp"/>. Not stable; equal elements end up in the same order as in Go.
    /// <paramref name="cmp"/> must be a strict weak ordering; only its sign relative to zero (<c>&lt; 0</c>) is used.
    /// </summary>
    public static void SortFunc<T>(Span<T> x, Comparison<T> cmp)
    {
        ArgumentNullException.ThrowIfNull(cmp);
        SortFunc(x, new ComparisonComparer<T>(cmp));
    }

    /// <summary>
    /// Go <c>slices.SortFunc</c> with a comparer struct (no delegate call per comparison). Same algorithm and same
    /// result as <see cref="SortFunc{T}(Span{T}, Comparison{T})"/>.
    /// </summary>
    public static void SortFunc<T, TComparer>(Span<T> x, TComparer cmp)
        where TComparer : IComparer<T>, allows ref struct
    {
        int n = x.Length;
        PdqsortCmpFunc(x, 0, n, BitsLen(n), ref cmp);
    }

    /// <summary>Go <c>slices.SortFunc</c> on the elements of a <see cref="List{T}"/>.</summary>
    public static void SortFunc<T>(List<T> x, Comparison<T> cmp) => SortFunc(CollectionsMarshal.AsSpan(x), cmp);

    /// <summary>Go <c>slices.SortFunc</c> on the elements of a <see cref="List{T}"/>, with a comparer struct.</summary>
    public static void SortFunc<T, TComparer>(List<T> x, TComparer cmp)
        where TComparer : IComparer<T>, allows ref struct
    {
        Span<T> span = CollectionsMarshal.AsSpan(x);
        int n = span.Length;
        PdqsortCmpFunc(span, 0, n, BitsLen(n), ref cmp);
    }

    /// <summary>
    /// Go <c>slices.SortStableFunc</c> (<c>stableCmpFunc</c>: insertion sort of blocks of 20, then SymMerge):
    /// sorts <paramref name="x"/> keeping the original order of equal elements.
    /// </summary>
    public static void SortStableFunc<T>(Span<T> x, Comparison<T> cmp)
    {
        ArgumentNullException.ThrowIfNull(cmp);
        SortStableFunc(x, new ComparisonComparer<T>(cmp));
    }

    /// <summary>Go <c>slices.SortStableFunc</c> with a comparer struct.</summary>
    public static void SortStableFunc<T, TComparer>(Span<T> x, TComparer cmp)
        where TComparer : IComparer<T>, allows ref struct
    {
        StableCmpFunc(x, x.Length, ref cmp);
    }

    /// <summary>Go <c>slices.SortStableFunc</c> on the elements of a <see cref="List{T}"/>.</summary>
    public static void SortStableFunc<T>(List<T> x, Comparison<T> cmp) =>
        SortStableFunc(CollectionsMarshal.AsSpan(x), cmp);

    /// <summary>Go <c>slices.SortStableFunc</c> on the elements of a <see cref="List{T}"/>, with a comparer struct.</summary>
    public static void SortStableFunc<T, TComparer>(List<T> x, TComparer cmp)
        where TComparer : IComparer<T>, allows ref struct
    {
        Span<T> span = CollectionsMarshal.AsSpan(x);
        StableCmpFunc(span, span.Length, ref cmp);
    }

    // ---- sort.Slice / sort.SliceStable -------------------------------------------------------------------------

    /// <summary>
    /// Go <c>sort.Slice</c> (<c>pdqsort_func</c>). Go's <c>less(i, j)</c> receives indices into the slice being
    /// sorted and reads <c>x[i]</c>, <c>x[j]</c> at call time; here <paramref name="less"/> receives those two
    /// elements directly. <c>pdqsort_func</c> is generated from the same template as <c>pdqsortCmpFunc</c> and the
    /// algorithm only ever asks "less?", so the result equals <see cref="SortFunc{T}(Span{T}, Comparison{T})"/> with
    /// a comparison whose negative results are exactly <paramref name="less"/>.
    /// </summary>
    public static void SortSlice<T>(Span<T> x, Func<T, T, bool> less)
    {
        ArgumentNullException.ThrowIfNull(less);
        int length = x.Length;
        LessComparer<T> cmp = new(less);
        PdqsortCmpFunc(x, 0, length, BitsLen(length), ref cmp);
    }

    /// <summary>Go <c>sort.Slice</c> on the elements of a <see cref="List{T}"/>.</summary>
    public static void SortSlice<T>(List<T> x, Func<T, T, bool> less) => SortSlice(CollectionsMarshal.AsSpan(x), less);

    /// <summary>Go <c>sort.SliceStable</c> (<c>stable_func</c>); same algorithm as <c>slices.SortStableFunc</c>.</summary>
    public static void SortSliceStable<T>(Span<T> x, Func<T, T, bool> less)
    {
        ArgumentNullException.ThrowIfNull(less);
        LessComparer<T> cmp = new(less);
        StableCmpFunc(x, x.Length, ref cmp);
    }

    /// <summary>Go <c>sort.SliceStable</c> on the elements of a <see cref="List{T}"/>.</summary>
    public static void SortSliceStable<T>(List<T> x, Func<T, T, bool> less) =>
        SortSliceStable(CollectionsMarshal.AsSpan(x), less);

    // ---- slices.IsSorted / slices.IsSortedFunc -------------------------------------------------------------------

    /// <summary>Go <c>slices.IsSorted</c>: whether <paramref name="x"/> is in ascending order (code point order for strings).</summary>
    public static bool IsSorted<T>(ReadOnlySpan<T> x) where T : IComparable<T>
    {
        if (typeof(T) == typeof(string))
        {
            CodePointComparer scmp = default;
            return IsSortedCore(AsStringSpan(x), ref scmp);
        }
        OrderedComparer<T> cmp = default;
        return IsSortedCore(x, ref cmp);
    }

    /// <summary>Go <c>slices.IsSortedFunc</c>: whether <paramref name="x"/> is in ascending order according to <paramref name="cmp"/>.</summary>
    public static bool IsSortedFunc<T>(ReadOnlySpan<T> x, Comparison<T> cmp)
    {
        ArgumentNullException.ThrowIfNull(cmp);
        ComparisonComparer<T> c = new(cmp);
        return IsSortedCore(x, ref c);
    }

    /// <summary>Go <c>slices.IsSortedFunc</c> with a comparer struct.</summary>
    public static bool IsSortedFunc<T, TComparer>(ReadOnlySpan<T> x, TComparer cmp)
        where TComparer : IComparer<T>, allows ref struct
    {
        return IsSortedCore(x, ref cmp);
    }

    private static bool IsSortedCore<T, TComparer>(ReadOnlySpan<T> x, ref TComparer cmp)
        where TComparer : IComparer<T>, allows ref struct
    {
        for (int i = x.Length - 1; i > 0; i--)
        {
            if (cmp.Compare(x[i], x[i - 1]) < 0)
            {
                return false;
            }
        }
        return true;
    }

    // ---- slices.BinarySearch / slices.BinarySearchFunc / sort.Search / sort.Find ---------------------------------

    /// <summary>
    /// Go <c>slices.BinarySearch</c>: searches for <paramref name="target"/> in the ascending
    /// <paramref name="x"/> and returns the earliest position where it is found, or the position where it would be
    /// inserted, plus whether it was found. Strings compare by code point; NaN matches NaN (as in Go).
    /// </summary>
    public static (int index, bool found) BinarySearch<T>(ReadOnlySpan<T> x, T target) where T : IComparable<T>
    {
        if (typeof(T) == typeof(string))
        {
            CodePointComparer scmp = default;
            return BinarySearchCore(AsStringSpan(x), Unsafe.As<T, string>(ref target), ref scmp);
        }
        OrderedComparer<T> cmp = default;
        return BinarySearchCore(x, target, ref cmp);
    }

    // Go: `cmp.Less(x[h], target)` while searching and `x[i] == target || (isNaN(x[i]) && isNaN(target))` at the end;
    // for the IComparable types Go has (integers, floats, strings) that is `Compare(x[i], target) == 0`.
    private static (int index, bool found) BinarySearchCore<T, TComparer>(ReadOnlySpan<T> x, T target, ref TComparer cmp)
        where TComparer : IComparer<T>, allows ref struct
    {
        int n = x.Length;
        // Define x[-1] < target and x[n] >= target.
        // Invariant: x[i-1] < target, x[j] >= target.
        int i = 0, j = n;
        while (i < j)
        {
            int h = (int)((uint)(i + j) >> 1); // avoid overflow when computing h
            // i ≤ h < j
            if (cmp.Compare(x[h], target) < 0)
            {
                i = h + 1; // preserves x[i-1] < target
            }
            else
            {
                j = h; // preserves x[j] >= target
            }
        }
        // i == j, x[i-1] < target, and x[j] (= x[i]) >= target  =>  answer is i.
        return (i, i < n && cmp.Compare(x[i], target) == 0);
    }

    /// <summary>
    /// Go <c>slices.BinarySearchFunc</c>: like <see cref="BinarySearch{T}(ReadOnlySpan{T}, T)"/> but with
    /// <paramref name="cmp"/>(element, target), which returns 0 on a match, a negative number if the element
    /// precedes the target and a positive number if it follows it.
    /// </summary>
    public static (int index, bool found) BinarySearchFunc<T, TTarget>(ReadOnlySpan<T> x, TTarget target, Func<T, TTarget, int> cmp)
    {
        ArgumentNullException.ThrowIfNull(cmp);
        int n = x.Length;
        // Define cmp(x[-1], target) < 0 and cmp(x[n], target) >= 0 .
        // Invariant: cmp(x[i - 1], target) < 0, cmp(x[j], target) >= 0.
        int i = 0, j = n;
        while (i < j)
        {
            int h = (int)((uint)(i + j) >> 1); // avoid overflow when computing h
            // i ≤ h < j
            if (cmp(x[h], target) < 0)
            {
                i = h + 1; // preserves cmp(x[i - 1], target) < 0
            }
            else
            {
                j = h; // preserves cmp(x[j], target) >= 0
            }
        }
        // i == j, cmp(x[i-1], target) < 0, and cmp(x[j], target) (= cmp(x[i], target)) >= 0  =>  answer is i.
        return (i, i < n && cmp(x[i], target) == 0);
    }

    /// <summary>
    /// Go <c>sort.Search</c>: the smallest index i in [0, n) at which <paramref name="f"/>(i) is true, assuming f is
    /// false then true over the range; returns <paramref name="n"/> if there is no such index.
    /// </summary>
    public static int Search(int n, Func<int, bool> f)
    {
        ArgumentNullException.ThrowIfNull(f);
        // Define f(-1) == false and f(n) == true.
        // Invariant: f(i-1) == false, f(j) == true.
        int i = 0, j = n;
        while (i < j)
        {
            int h = (int)((uint)(i + j) >> 1); // avoid overflow when computing h
            // i ≤ h < j
            if (!f(h))
            {
                i = h + 1; // preserves f(i-1) == false
            }
            else
            {
                j = h; // preserves f(j) == true
            }
        }
        // i == j, f(i-1) == false, and f(j) (= f(i)) == true  =>  answer is i.
        return i;
    }

    /// <summary>
    /// Go <c>sort.Find</c>: the smallest index i in [0, n) at which <paramref name="cmp"/>(i) &lt;= 0 (n if none),
    /// and whether <paramref name="cmp"/>(i) == 0 there.
    /// </summary>
    public static (int i, bool found) Find(int n, Func<int, int> cmp)
    {
        ArgumentNullException.ThrowIfNull(cmp);
        // The invariants here are similar to the ones in Search.
        // Define cmp(-1) > 0 and cmp(n) <= 0
        // Invariant: cmp(i-1) > 0, cmp(j) <= 0
        int i = 0, j = n;
        while (i < j)
        {
            int h = (int)((uint)(i + j) >> 1); // avoid overflow when computing h
            // i ≤ h < j
            if (cmp(h) > 0)
            {
                i = h + 1; // preserves cmp(i-1) > 0
            }
            else
            {
                j = h; // preserves cmp(j) <= 0
            }
        }
        // i == j, cmp(i-1) > 0 and cmp(j) <= 0
        return (i, i < n && cmp(i) == 0);
    }

    // ---- support (slices/sort.go) --------------------------------------------------------------------------------

    // sortedHint is a hint for pdqsort when choosing the pivot.
    internal enum SortedHint
    {
        UnknownHint = 0,
        IncreasingHint = 1,
        DecreasingHint = 2,
    }

    // xorshift paper: https://www.jstatsoft.org/article/view/v008i14/xorshift.pdf
    internal struct Xorshift(ulong seed)
    {
        private ulong _r = seed;

        public ulong Next()
        {
            _r ^= _r << 13;
            _r ^= _r >> 7;
            _r ^= _r << 17;
            return _r;
        }
    }

    // Go: `1 << bits.Len(uint(length))` (uint is 64-bit in Go).
    internal static ulong NextPowerOfTwo(int length) => 1UL << BitsLen(length);

    // Go: `bits.Len(uint(n))` for a non-negative int n: the number of bits needed to represent n (0 for 0).
    internal static int BitsLen(int n) => 32 - BitOperations.LeadingZeroCount((uint)n);

    // Reinterprets a span of T as a span of string; only called after checking typeof(T) == typeof(string).
    private static Span<string> AsStringSpan<T>(Span<T> x) =>
        MemoryMarshal.CreateSpan(ref Unsafe.As<T, string>(ref MemoryMarshal.GetReference(x)), x.Length);

    private static ReadOnlySpan<string> AsStringSpan<T>(ReadOnlySpan<T> x) =>
        MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, string>(ref MemoryMarshal.GetReference(x)), x.Length);

    // ---- comparer structs ------------------------------------------------------------------------------------------

    /// <summary>Go string order (<c>&lt;</c> / <c>strings.Compare</c>): code point order.</summary>
    internal readonly struct CodePointComparer : IComparer<string>
    {
        public int Compare(string? x, string? y) => StringUtil.CompareCodePoints(x, y);
    }

    // Go cmp.Less / cmp.Compare for the ordered types, via IComparable<T>.
    private readonly struct OrderedComparer<T> : IComparer<T> where T : IComparable<T>
    {
        public int Compare(T? x, T? y) => x!.CompareTo(y!);
    }

    private readonly struct ComparisonComparer<T>(Comparison<T> cmp) : IComparer<T>
    {
        public int Compare(T? x, T? y) => cmp(x!, y!);
    }

    // sort.Slice's lessSwap: only `Compare(a, b) < 0` is ever evaluated, so "less" maps to -1 and "not less" to 0.
    private readonly struct LessComparer<T>(Func<T, T, bool> less) : IComparer<T>
    {
        public int Compare(T? x, T? y) => less(x!, y!) ? -1 : 0;
    }
}
