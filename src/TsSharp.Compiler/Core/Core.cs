// Ported from TypeScript v7.1.2: tsc/internal/core/core.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace TsSharp.Core;

/// <summary>
/// Package-level functions of Go package <c>core</c>.
/// <para>
/// Slice conventions (see PORTING.md): read-only queries take <see cref="ReadOnlySpan{T}"/> (arrays convert implicitly;
/// <see cref="List{T}"/> overloads are provided for the common ones). Functions whose Go version may return the
/// <em>same</em> slice (Filter, SameMap, Concatenate, Deduplicate, ...) take and return <c>T[]?</c> so reference
/// identity is preserved exactly like Go's slice identity; a Go <c>nil</c> slice is a <c>null</c> array.
/// </para>
/// </summary>
public static partial class CoreUtil
{
    /// <summary>
    /// DIVERGENCE: Go sets the goroutine max stack size from TS_GO_DEBUG_STACK_LIMIT; .NET has no per-process
    /// equivalent (thread stack size is fixed at thread creation), so this only validates the variable.
    /// </summary>
    public static void ApplyDebugStackLimit()
    {
        string? v = Environment.GetEnvironmentVariable("TS_GO_DEBUG_STACK_LIMIT");
        if (string.IsNullOrEmpty(v))
        {
            return;
        }
        _ = int.TryParse(v, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _);
    }

    /// <summary>Returns the elements for which <paramref name="f"/> is true; returns <paramref name="slice"/> itself if all are kept.</summary>
    public static T[]? Filter<T>(T[]? slice, Func<T, bool> f)
    {
        if (slice is null)
        {
            return null;
        }
        for (int i = 0; i < slice.Length; i++)
        {
            if (!f(slice[i]))
            {
                // Find the next kept element so the result can be sized to an upper bound up front.
                int j = i + 1;
                while (j < slice.Length && !f(slice[j]))
                {
                    j++;
                }
                var result = new List<T>(i + slice.Length - j);
                result.AddRange(new ReadOnlySpan<T>(slice, 0, i));
                if (j < slice.Length)
                {
                    result.Add(slice[j]);
                    for (j++; j < slice.Length; j++)
                    {
                        T value = slice[j];
                        if (f(value))
                        {
                            result.Add(value);
                        }
                    }
                }
                return result.ToArray();
            }
        }
        return slice;
    }

    /// <summary><see cref="Filter{T}(T[], Func{T, bool})"/> for lists; returns the same list if all are kept.</summary>
    public static List<T>? Filter<T>(List<T>? slice, Func<T, bool> f)
    {
        if (slice is null)
        {
            return null;
        }
        for (int i = 0; i < slice.Count; i++)
        {
            if (!f(slice[i]))
            {
                int j = i + 1;
                while (j < slice.Count && !f(slice[j]))
                {
                    j++;
                }
                var result = new List<T>(i + slice.Count - j);
                result.AddRange(CollectionsMarshal.AsSpan(slice)[..i]);
                if (j < slice.Count)
                {
                    result.Add(slice[j]);
                    for (j++; j < slice.Count; j++)
                    {
                        T value = slice[j];
                        if (f(value))
                        {
                            result.Add(value);
                        }
                    }
                }
                return result;
            }
        }
        return slice;
    }

    /// <summary>Go: <c>FilterSeq</c> (lazy).</summary>
    public static IEnumerable<T> FilterSeq<T>(T[]? slice, Func<T, bool> f)
    {
        if (slice is null)
        {
            yield break;
        }
        foreach (T value in slice)
        {
            if (f(value))
            {
                yield return value;
            }
        }
    }

    public static T[]? FilterIndex<T>(T[]? slice, Func<T, int, T[], bool> f)
    {
        if (slice is null)
        {
            return null;
        }
        for (int i = 0; i < slice.Length; i++)
        {
            if (!f(slice[i], i, slice))
            {
                int j = i + 1;
                while (j < slice.Length && !f(slice[j], j, slice))
                {
                    j++;
                }
                var result = new List<T>(i + slice.Length - j);
                result.AddRange(new ReadOnlySpan<T>(slice, 0, i));
                if (j < slice.Length)
                {
                    result.Add(slice[j]);
                    for (j++; j < slice.Length; j++)
                    {
                        T value = slice[j];
                        if (f(value, j, slice))
                        {
                            result.Add(value);
                        }
                    }
                }
                return result.ToArray();
            }
        }
        return slice;
    }

    /// <summary>Maps each element; null (Go nil) maps to null.</summary>
    public static U[]? Map<T, U>(T[]? slice, Func<T, U> f)
    {
        if (slice is null)
        {
            return null;
        }
        var result = new U[slice.Length];
        var dst = result.AsSpan(); // checks the array type once; span stores skip StelemRef
        for (int i = 0; i < slice.Length; i++)
        {
            dst[i] = f(slice[i]);
        }
        return result;
    }

    /// <summary>Maps each element of a list; null (Go nil) maps to null.</summary>
    public static U[]? Map<T, U>(List<T>? slice, Func<T, U> f)
    {
        if (slice is null)
        {
            return null;
        }
        var result = new U[slice.Count];
        var dst = result.AsSpan(); // checks the array type once; span stores skip StelemRef
        for (int i = 0; i < slice.Count; i++)
        {
            dst[i] = f(slice[i]);
        }
        return result;
    }

    /// <summary>Maps each element of a span (never null).</summary>
    public static U[] Map<T, U>(ReadOnlySpan<T> slice, Func<T, U> f)
    {
        var result = new U[slice.Length];
        var dst = result.AsSpan(); // checks the array type once; span stores skip StelemRef
        for (int i = 0; i < slice.Length; i++)
        {
            dst[i] = f(slice[i]);
        }
        return result;
    }

    /// <summary>Go: <c>TryMap</c>. The Go <c>error</c> result is an <see cref="Exception"/>.</summary>
    public static (U[]? result, Exception? err) TryMap<T, U>(ReadOnlySpan<T> slice, Func<T, (U value, Exception? err)> f)
    {
        if (slice.Length == 0)
        {
            return (null, null);
        }
        var result = new U[slice.Length];
        for (int i = 0; i < slice.Length; i++)
        {
            var (mapped, err) = f(slice[i]);
            if (err is not null)
            {
                return (null, err);
            }
            result[i] = mapped;
        }
        return (result, null);
    }

    public static U[]? MapIndex<T, U>(T[]? slice, Func<T, int, U> f)
    {
        if (slice is null)
        {
            return null;
        }
        var result = new U[slice.Length];
        var dst = result.AsSpan(); // checks the array type once; span stores skip StelemRef
        for (int i = 0; i < slice.Length; i++)
        {
            dst[i] = f(slice[i], i);
        }
        return result;
    }

    /// <summary>Maps and drops zero values (Go: <c>mapped != *new(U)</c>). Returns null if nothing is kept.</summary>
    public static List<U>? MapNonNil<T, U>(ReadOnlySpan<T> slice, Func<T, U> f)
    {
        List<U>? result = null;
        foreach (T value in slice)
        {
            U mapped = f(value);
            if (!EqualityComparer<U>.Default.Equals(mapped, default!))
            {
                (result ??= []).Add(mapped);
            }
        }
        return result;
    }

    public static List<U>? MapFiltered<T, U>(ReadOnlySpan<T> slice, Func<T, (U value, bool ok)> f)
    {
        List<U>? result = null;
        foreach (T value in slice)
        {
            var (mapped, ok) = f(value);
            if (!ok)
            {
                continue;
            }
            (result ??= []).Add(mapped);
        }
        return result;
    }

    public static List<U>? FlatMap<T, U>(ReadOnlySpan<T> slice, Func<T, U[]?> f)
    {
        List<U>? result = null;
        foreach (T value in slice)
        {
            U[]? mapped = f(value);
            if (mapped is { Length: > 0 })
            {
                (result ??= []).AddRange(mapped);
            }
        }
        return result;
    }

    /// <summary>Maps each element; returns <paramref name="slice"/> itself if no element changed (reference/value equality).</summary>
    public static T[]? SameMap<T>(T[]? slice, Func<T, T> f)
    {
        if (slice is null)
        {
            return null;
        }
        for (int i = 0; i < slice.Length; i++)
        {
            T value = slice[i];
            T mapped = f(value);
            if (!EqualityComparer<T>.Default.Equals(mapped, value))
            {
                var result = new T[slice.Length];
                Array.Copy(slice, result, i);
                result[i] = mapped;
                for (int j = i + 1; j < slice.Length; j++)
                {
                    result[j] = f(slice[j]);
                }
                return result;
            }
        }
        return slice;
    }

    public static T[]? SameMapIndex<T>(T[]? slice, Func<T, int, T> f)
    {
        if (slice is null)
        {
            return null;
        }
        for (int i = 0; i < slice.Length; i++)
        {
            T value = slice[i];
            T mapped = f(value, i);
            if (!EqualityComparer<T>.Default.Equals(mapped, value))
            {
                var result = new T[slice.Length];
                Array.Copy(slice, result, i);
                result[i] = mapped;
                for (int j = i + 1; j < slice.Length; j++)
                {
                    result[j] = f(slice[j], j);
                }
                return result;
            }
        }
        return slice;
    }

    /// <summary>Go: same length and (empty or same first element address).</summary>
    public static bool Same<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2)
    {
        if (s1.Length == s2.Length)
        {
            return s1.Length == 0 || Unsafe.AreSame(ref MemoryMarshal.GetReference(s1), ref MemoryMarshal.GetReference(s2));
        }
        return false;
    }

    public static bool Some<T>(ReadOnlySpan<T> slice, Func<T, bool> f)
    {
        foreach (T value in slice)
        {
            if (f(value))
            {
                return true;
            }
        }
        return false;
    }

    public static bool Some<T>(List<T>? slice, Func<T, bool> f) => Some(AsSpan(slice), f);

    public static bool Every<T>(ReadOnlySpan<T> slice, Func<T, bool> f)
    {
        foreach (T value in slice)
        {
            if (!f(value))
            {
                return false;
            }
        }
        return true;
    }

    public static bool Every<T>(List<T>? slice, Func<T, bool> f) => Every(AsSpan(slice), f);

    public static Func<T, bool> Or<T>(params ReadOnlySpan<Func<T, bool>> funcsSpan)
    {
        Func<T, bool>[] funcs = funcsSpan.ToArray();
        return input =>
        {
            foreach (Func<T, bool> f in funcs)
            {
                if (f(input))
                {
                    return true;
                }
            }
            return false;
        };
    }

    public static T? Find<T>(ReadOnlySpan<T> slice, Func<T, bool> f)
    {
        foreach (T value in slice)
        {
            if (f(value))
            {
                return value;
            }
        }
        return default;
    }

    public static T? Find<T>(List<T>? slice, Func<T, bool> f) => Find(AsSpan(slice), f);

    public static T? FindLast<T>(ReadOnlySpan<T> slice, Func<T, bool> f)
    {
        for (int i = slice.Length - 1; i >= 0; i--)
        {
            if (f(slice[i]))
            {
                return slice[i];
            }
        }
        return default;
    }

    public static T? FindLast<T>(List<T>? slice, Func<T, bool> f) => FindLast(AsSpan(slice), f);

    public static int FindIndex<T>(ReadOnlySpan<T> slice, Func<T, bool> f)
    {
        for (int i = 0; i < slice.Length; i++)
        {
            if (f(slice[i]))
            {
                return i;
            }
        }
        return -1;
    }

    public static int FindIndex<T>(List<T>? slice, Func<T, bool> f) => FindIndex(AsSpan(slice), f);

    public static int FindLastIndex<T>(ReadOnlySpan<T> slice, Func<T, bool> f)
    {
        for (int i = slice.Length - 1; i >= 0; i--)
        {
            if (f(slice[i]))
            {
                return i;
            }
        }
        return -1;
    }

    public static int FindLastIndex<T>(List<T>? slice, Func<T, bool> f) => FindLastIndex(AsSpan(slice), f);

    public static T? FirstOrNil<T>(ReadOnlySpan<T> slice) => slice.Length != 0 ? slice[0] : default;

    public static T? FirstOrNil<T>(List<T>? slice) => FirstOrNil(AsSpan(slice));

    public static T? LastOrNil<T>(ReadOnlySpan<T> slice) => slice.Length != 0 ? slice[^1] : default;

    public static T? LastOrNil<T>(List<T>? slice) => LastOrNil(AsSpan(slice));

    /// <summary>Go: <c>ElementOrNil</c> (index must be non-negative, as in Go).</summary>
    public static T? ElementOrNil<T>(ReadOnlySpan<T> slice, int index) => index < slice.Length ? slice[index] : default;

    public static T? ElementOrNil<T>(List<T>? slice, int index) => ElementOrNil(AsSpan(slice), index);

    public static T? FirstOrNilSeq<T>(IEnumerable<T>? seq)
    {
        if (seq is not null)
        {
            foreach (T value in seq)
            {
                return value;
            }
        }
        return default;
    }

    public static U? FirstNonNil<T, U>(ReadOnlySpan<T> slice, Func<T, U> f)
    {
        foreach (T value in slice)
        {
            U mapped = f(value);
            if (!EqualityComparer<U>.Default.Equals(mapped, default!))
            {
                return mapped;
            }
        }
        return default;
    }

    public static U? FirstNonNil<T, U>(List<T>? slice, Func<T, U> f) => FirstNonNil(AsSpan(slice), f);

    public static T? FirstNonZero<T>(params ReadOnlySpan<T> values)
    {
        foreach (T value in values)
        {
            if (!EqualityComparer<T>.Default.Equals(value, default!))
            {
                return value;
            }
        }
        return default;
    }

    /// <summary>Returns s1 if s2 is empty, s2 if s1 is empty, otherwise a new concatenated array.</summary>
    public static T[]? Concatenate<T>(T[]? s1, T[]? s2)
    {
        if (s2 is null || s2.Length == 0)
        {
            return s1;
        }
        if (s1 is null || s1.Length == 0)
        {
            return s2;
        }
        var result = new T[s1.Length + s2.Length];
        s1.CopyTo(result, 0);
        s2.CopyTo(result, s1.Length);
        return result;
    }

    /// <summary>JS-style splice returning a new array (or <paramref name="s1"/> itself when nothing changes).</summary>
    public static T[]? Splice<T>(T[]? s1, int start, int deleteCount, params ReadOnlySpan<T> items)
    {
        int len = s1?.Length ?? 0;
        if (start < 0)
        {
            start = len + start;
        }
        if (start < 0)
        {
            start = 0;
        }
        if (start > len)
        {
            start = len;
        }
        if (deleteCount < 0)
        {
            deleteCount = 0;
        }
        int end = Math.Min(start + Math.Max(deleteCount, 0), len);
        if (start == end && items.Length == 0)
        {
            return s1;
        }
        // Go: slices.Concat(s1[:start], items, s1[end:]) — returns nil when the result is empty.
        int total = start + items.Length + (len - end);
        if (total == 0)
        {
            return null;
        }
        var result = new T[total];
        ReadOnlySpan<T> src = s1;
        src[..start].CopyTo(result);
        items.CopyTo(result.AsSpan(start));
        src[end..].CopyTo(result.AsSpan(start + items.Length));
        return result;
    }

    public static int CountWhere<T>(ReadOnlySpan<T> slice, Func<T, bool> f)
    {
        int count = 0;
        foreach (T value in slice)
        {
            if (f(value))
            {
                count++;
            }
        }
        return count;
    }

    public static int CountWhere<T>(List<T>? slice, Func<T, bool> f) => CountWhere(AsSpan(slice), f);

    public static T[] ReplaceElement<T>(ReadOnlySpan<T> slice, int i, T t)
    {
        T[] result = slice.ToArray();
        result[i] = t;
        return result;
    }

    /// <summary>Inserts <paramref name="element"/> at its sorted position (Go: BinarySearchFunc + slices.Insert).</summary>
    public static void InsertSorted<T>(List<T> slice, T element, Comparison<T> cmp)
    {
        int i = BinarySearchFuncInternal(CollectionsMarshal.AsSpan(slice), element, cmp);
        slice.Insert(i, element);
    }

    /// <summary>Array form of <see cref="InsertSorted{T}(List{T}, T, Comparison{T})"/>; returns a new array.</summary>
    public static T[] InsertSorted<T>(T[]? slice, T element, Comparison<T> cmp)
    {
        ReadOnlySpan<T> s = slice;
        int i = BinarySearchFuncInternal(s, element, cmp);
        var result = new T[s.Length + 1];
        s[..i].CopyTo(result);
        result[i] = element;
        s[i..].CopyTo(result.AsSpan(i + 1));
        return result;
    }

    // Go: slices.BinarySearchFunc (insertion position only).
    private static int BinarySearchFuncInternal<T>(ReadOnlySpan<T> x, T target, Comparison<T> cmp)
    {
        int n = x.Length;
        int i = 0, j = n;
        while (i < j)
        {
            int h = (int)((uint)(i + j) >> 1);
            if (cmp(x[h], target) < 0)
            {
                i = h + 1;
            }
            else
            {
                j = h;
            }
        }
        return i;
    }

    /// <summary>Returns all minimum elements from <paramref name="xs"/> according to <paramref name="cmp"/>.</summary>
    public static List<T>? MinAllFunc<T>(ReadOnlySpan<T> xs, Comparison<T> cmp)
    {
        if (xs.Length == 0)
        {
            return null;
        }

        T m = xs[0];
        var mins = new List<T> { m };

        foreach (T x in xs[1..])
        {
            int c = cmp(x, m);
            if (c < 0)
            {
                m = x;
                mins.Clear();
                mins.Add(x);
            }
            else if (c == 0)
            {
                mins.Add(x);
            }
        }

        return mins;
    }

    /// <summary>Go: <c>append</c> if not already contained. Creates the list if null.</summary>
    public static List<T> AppendIfUnique<T>(List<T>? slice, T element)
    {
        slice ??= [];
        if (!slice.Contains(element))
        {
            slice.Add(element);
        }
        return slice;
    }

    /// <summary>Array form; returns <paramref name="slice"/> itself when already contained.</summary>
    public static T[] AppendIfUnique<T>(T[]? slice, T element)
    {
        ReadOnlySpan<T> s = slice;
        if (s.IndexOf(element, EqualityComparer<T>.Default) >= 0)
        {
            return slice!;
        }
        var result = new T[s.Length + 1];
        s.CopyTo(result);
        result[^1] = element;
        return result;
    }

    /// <summary>Returns a function that calls <paramref name="create"/> once and caches the result (not thread-safe, as in Go).</summary>
    public static Func<T> Memoize<T>(Func<T> create)
    {
        T value = default!;
        Func<T>? c = create;
        return () =>
        {
            if (c is not null)
            {
                value = c();
                c = null;
            }
            return value;
        };
    }

    /// <summary>Returns whenTrue if b is true; otherwise whenFalse (both evaluated, as in Go).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T IfElse<T>(bool b, T whenTrue, T whenFalse) => b ? whenTrue : whenFalse;

    /// <summary>
    /// Returns value if it is not the zero value of T; otherwise defaultValue. The zero value of a Go string is "",
    /// which a C# string holds as either null or "".
    /// </summary>
    public static T OrElse<T>(T value, T defaultValue)
    {
        if (typeof(T) == typeof(string))
        {
            return string.IsNullOrEmpty((string?)(object?)value) ? defaultValue : value;
        }
        return !EqualityComparer<T>.Default.Equals(value, default!) ? value : defaultValue;
    }

    /// <summary>Returns a if not null; otherwise b (non-short-circuiting, as in Go).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T? Coalesce<T>(T? a, T? b) where T : class => a ?? b;

    // ---- line starts -------------------------------------------------------------------------------------------

    /// <summary>Go: <c>ComputeECMALineStarts</c> (Go type ECMALineStarts = []TextPos; positions are UTF-16 offsets).</summary>
    public static int[] ComputeECMALineStarts(string text)
    {
        var result = new List<int>(text.AsSpan().Count('\n') + 1);
        ReadOnlySpan<char> s = text;
        int textLen = s.Length;
        int pos = 0;
        int lineStart = 0;
        while (pos < textLen)
        {
            char b = s[pos];
            pos++;
            if (b < CharUtil.RuneSelf)
            {
                switch (b)
                {
                    case '\r':
                        if (pos < textLen && s[pos] == '\n')
                        {
                            pos++;
                        }
                        goto case '\n';
                    case '\n':
                        result.Add(lineStart);
                        lineStart = pos;
                        break;
                }
            }
            else if (StringUtil.IsLineBreak(b))
            {
                // UTF16: line separators are BMP characters; decoding surrogate pairs is unnecessary.
                result.Add(lineStart);
                lineStart = pos;
            }
        }
        result.Add(lineStart);
        return result.ToArray();
    }

    /// <summary>Go: <c>ComputeECMALineStartsSeq</c>.</summary>
    public static IEnumerable<int> ComputeECMALineStartsSeq(string text)
    {
        int[] starts = ComputeECMALineStarts(text);
        foreach (int s in starts)
        {
            yield return s;
        }
    }

    /// <summary>
    /// Returns the 0-based line and the offset from the start of that line for the given position.
    /// UTF16: Go returns a UTF-8 byte offset; our positions are UTF-16 so this is a UTF-16 offset.
    /// </summary>
    public static (int line, int byteOffset) PositionToLineAndByteOffset(int position, ReadOnlySpan<int> lineStarts)
    {
        // Go: sort.Search(len(lineStarts), i => lineStarts[i] > position) - 1
        int lo = 0, hi = lineStarts.Length;
        while (lo < hi)
        {
            int h = (int)((uint)(lo + hi) >> 1);
            if (!(lineStarts[h] > position))
            {
                lo = h + 1;
            }
            else
            {
                hi = h;
            }
        }
        int line = Math.Max(lo - 1, 0);
        return (line, position - lineStarts[line]);
    }

    /// <summary>UTF16: Go converts a UTF-8 string's length to UTF-16 units; our strings are UTF-16 already.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int UTF16Len(string s) => s.Length;

    public static List<T>? Flatten<T>(ReadOnlySpan<T[]?> array)
    {
        List<T>? result = null;
        foreach (T[]? subArray in array)
        {
            if (subArray is { Length: > 0 })
            {
                (result ??= []).AddRange(subArray);
            }
        }
        return result;
    }

    /// <summary>Go: <c>Must</c> — throws if <paramref name="err"/> is non-null.</summary>
    public static T Must<T>(T v, Exception? err)
    {
        if (err is not null)
        {
            throw new InvalidOperationException(err.Message, err);
        }
        return v;
    }

    /// <summary>Go: <c>FirstResult</c>.</summary>
    public static T1 FirstResult<T1>(T1 t1) => t1;

    /// <summary>Go: <c>StringifyJson</c>.</summary>
    public static (string, Exception?) StringifyJson(object? input, string prefix, string indent) =>
        TsSharp.Json.JsonUtil.MarshalIndent(input, prefix, indent);

    // ---- spelling suggestions ----------------------------------------------------------------------------------

    /// <summary>
    /// Given a name and candidates that are not equal to the name, returns a spelling suggestion if one is close
    /// enough (smallest Levenshtein distance, within 0.34 length difference and 0.4 distance of the name length).
    /// Names less than length 3 only check for case-insensitive equality.
    /// </summary>
    public static T? GetSpellingSuggestion<T>(string name, IEnumerable<T> candidates, Func<T, string> getName, Comparison<T> compare)
    {
        return GetSpellingSuggestionInternal(name, candidates, getName, compare, 0 /*maxCandidates*/);
    }

    public static T? GetSpellingSuggestionWithMaxCandidateCount<T>(string name, IEnumerable<T> candidates, Func<T, string> getName,
        Comparison<T> compare, int maxCandidates)
    {
        return GetSpellingSuggestionInternal(name, candidates, getName, compare, maxCandidates);
    }

    [ThreadStatic]
    private static LevenshteinBuffers? t_levenshteinBuffers;

    internal static T? GetSpellingSuggestionInternal<T>(string name, IEnumerable<T> candidates, Func<T, string> getName,
        Comparison<T> compare, int maxCandidates)
    {
        int[] runeName = ToRunes(name);
        int maximumLengthDifference = Math.Max(2, (int)(runeName.Length * 0.34));
        double bestDistance = Math.Floor(runeName.Length * 0.4) + 0.9; // If the best result is worse than this, don't bother.
        LevenshteinBuffers buffers = t_levenshteinBuffers ?? new LevenshteinBuffers();
        t_levenshteinBuffers = null; // sync.Pool Get
        try
        {
            T? bestCandidate = default;
            bool hasBest = false;
            int checkedCandidates = 0;
            foreach (T candidate in candidates)
            {
                checkedCandidates++;
                if (maxCandidates > 0 && checkedCandidates > maxCandidates)
                {
                    return default;
                }
                string candidateName = getName(candidate);
                // UTF16: Go compares len(candidateName) — UTF-8 bytes — against the rune count of name.
                int candidateByteLen = Encoding.UTF8.GetByteCount(candidateName);
                int maxLen = Math.Max(candidateByteLen, runeName.Length);
                int minLen = Math.Min(candidateByteLen, runeName.Length);
                if (candidateName != "" && maxLen - minLen <= maximumLengthDifference)
                {
                    if (candidateName == name)
                    {
                        continue;
                    }
                    // Only consider candidates less than 3 characters long when they differ by case.
                    if (candidateByteLen < 3 && !StringUtil.EqualFold(candidateName, name))
                    {
                        continue;
                    }
                    double distance = LevenshteinWithMax(buffers, runeName, ToRunes(candidateName), bestDistance);
                    if (distance < 0)
                    {
                        continue;
                    }
                    Debug.Assert(distance <= bestDistance); // Else `levenshteinWithMax` should return undefined
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        bestCandidate = candidate;
                        hasBest = true;
                    }
                    else if (!hasBest || compare(candidate, bestCandidate!) < 0)
                    {
                        bestCandidate = candidate;
                        hasBest = true;
                    }
                }
            }
            return bestCandidate;
        }
        finally
        {
            t_levenshteinBuffers = buffers; // sync.Pool Put
        }
    }

    private static readonly Func<string, string> s_identityString = static s => s;
    private static readonly Comparison<string> s_compareStrings = StringUtil.CompareCodePoints;

    public static string? GetSpellingSuggestionForStrings(string name, IEnumerable<string> candidates)
    {
        return GetSpellingSuggestion(name, candidates, s_identityString, s_compareStrings);
    }

    private sealed class LevenshteinBuffers
    {
        public double[] Previous = [];
        public double[] Current = [];
    }

    /// <summary>Go: <c>[]rune(s)</c>.</summary>
    private static int[] ToRunes(string s)
    {
        var runes = new int[CharUtil.CodePointCount(s)];
        int n = 0;
        for (int i = 0; i < s.Length;)
        {
            runes[n++] = CharUtil.CodePointAt(s, i, out int size);
            i += size;
        }
        return runes;
    }

    private static double LevenshteinWithMax(LevenshteinBuffers buffers, int[] s1, int[] s2, double maxValue)
    {
        int bufferSize = s2.Length + 1;
        if (buffers.Previous.Length < bufferSize)
        {
            buffers.Previous = new double[bufferSize];
            buffers.Current = new double[bufferSize];
        }

        double[] previous = buffers.Previous;
        double[] current = buffers.Current;

        double big = maxValue + 0.01;
        for (int i = 0; i < bufferSize; i++)
        {
            previous[i] = i;
        }
        for (int i = 1; i <= s1.Length; i++)
        {
            int c1 = s1[i - 1];
            int minJ = Math.Max((int)Math.Ceiling(i - maxValue), 1);
            int maxJ = Math.Min((int)Math.Floor(maxValue + i), s2.Length);
            double colMin = i;
            current[0] = colMin;
            for (int j = 1; j < minJ; j++)
            {
                current[j] = big;
            }
            for (int j = minJ; j <= maxJ; j++)
            {
                double substitutionDistance, dist;
                if (CharUtil.ToLower(s1[i - 1]) == CharUtil.ToLower(s2[j - 1]))
                {
                    substitutionDistance = previous[j - 1] + 0.1;
                }
                else
                {
                    substitutionDistance = previous[j - 1] + 2;
                }
                if (c1 == s2[j - 1])
                {
                    dist = previous[j - 1];
                }
                else
                {
                    dist = Math.Min(previous[j] + 1, Math.Min(current[j - 1] + 1, substitutionDistance));
                }
                current[j] = dist;
                colMin = Math.Min(colMin, dist);
            }
            for (int j = maxJ + 1; j <= s2.Length; j++)
            {
                current[j] = big;
            }
            if (colMin > maxValue)
            {
                // Give up -- everything in this column is > max and it can't get better in future columns.
                return -1;
            }
            (previous, current) = (current, previous);
        }
        double res = previous[s2.Length];
        if (res > maxValue)
        {
            return -1;
        }
        return res;
    }

    // ---- misc ---------------------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Identity<T>(T t) => t;

    public static T?[] CheckEachDefined<T>(T?[] s, string msg) where T : class
    {
        foreach (T? value in s)
        {
            if (value is null)
            {
                throw new InvalidOperationException(msg);
            }
        }
        return s;
    }

    public static int IndexAfter(string s, string pattern, int startIndex)
    {
        int matched = s.AsSpan(startIndex).IndexOf(pattern, StringComparison.Ordinal);
        if (matched == -1)
        {
            return -1;
        }
        return matched + startIndex;
    }

    public static T[]? SingleElementSlice<T>(T? element) where T : class => element is null ? null : [element];

    public static IEnumerable<T> ConcatenateSeq<T>(params ReadOnlySpan<IEnumerable<T>?> seqs) => ConcatenateSeqIterator(seqs.ToArray());

    private static IEnumerable<T> ConcatenateSeqIterator<T>(IEnumerable<T>?[] seqs)
    {
        foreach (IEnumerable<T>? seq in seqs)
        {
            if (seq is null)
            {
                continue;
            }
            foreach (T e in seq)
            {
                yield return e;
            }
        }
    }

    /// <summary>Returns a sequence of (index, value) pairs from the input sequence.</summary>
    public static IEnumerable<(int index, T value)> Enumerate<T>(IEnumerable<T> seq)
    {
        int i = 0;
        foreach (T v in seq)
        {
            yield return (i, v);
            i++;
        }
    }

    /// <summary>
    /// Compares two maps and calls the callbacks for added, removed, and changed entries. Go iterates maps in random
    /// order; callers must not depend on callback order.
    /// </summary>
    public static void DiffMaps<K, V>(IReadOnlyDictionary<K, V>? m1, IReadOnlyDictionary<K, V>? m2, Action<K, V>? onAdded,
        Action<K, V>? onRemoved, Action<K, V, V>? onChanged) where K : notnull
    {
        DiffMapsFunc(m1, m2, static (a, b) => EqualityComparer<V>.Default.Equals(a, b), onAdded, onRemoved, onChanged);
    }

    public static void DiffMapsFunc<K, V1, V2>(IReadOnlyDictionary<K, V1>? m1, IReadOnlyDictionary<K, V2>? m2, Func<V1, V2, bool> equalValues,
        Action<K, V2>? onAdded, Action<K, V1>? onRemoved, Action<K, V1, V2>? onChanged) where K : notnull
    {
        if (onAdded is not null && m2 is not null)
        {
            foreach (KeyValuePair<K, V2> kv in m2)
            {
                if (m1 is null || !m1.ContainsKey(kv.Key))
                {
                    onAdded(kv.Key, kv.Value);
                }
            }
        }
        if (onChanged is null && onRemoved is null)
        {
            return;
        }
        if (m1 is null)
        {
            return;
        }
        foreach (KeyValuePair<K, V1> kv in m1)
        {
            if (m2 is not null && m2.TryGetValue(kv.Key, out V2? v2))
            {
                if (onChanged is not null && !equalValues(kv.Value, v2))
                {
                    onChanged(kv.Key, kv.Value, v2);
                }
            }
            else
            {
                onRemoved!(kv.Key, kv.Value);
            }
        }
    }

    /// <summary>maps.Copy, unless dst is null, in which case it clones and returns src.</summary>
    public static Dictionary<K, V>? CopyMapInto<K, V>(Dictionary<K, V>? dst, Dictionary<K, V>? src) where K : notnull
    {
        if (dst is null)
        {
            return src is null ? null : new Dictionary<K, V>(src, src.Comparer);
        }
        if (src is not null)
        {
            foreach (KeyValuePair<K, V> kv in src)
            {
                dst[kv.Key] = kv.Value;
            }
        }
        return dst;
    }

    /// <summary>Returns true if s1 and s2 contain the same elements, regardless of order.</summary>
    public static bool UnorderedEqual<T>(ReadOnlySpan<T> s1, ReadOnlySpan<T> s2) where T : notnull
    {
        if (s1.Length != s2.Length)
        {
            return false;
        }
        var counts = new Dictionary<T, int>();
        foreach (T v in s1)
        {
            CollectionsMarshal.GetValueRefOrAddDefault(counts, v, out _)++;
        }
        foreach (T v in s2)
        {
            ref int c = ref CollectionsMarshal.GetValueRefOrAddDefault(counts, v, out _);
            c--;
            if (c < 0)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Removes later duplicates; returns <paramref name="slice"/> itself if there are none.</summary>
    public static T[]? Deduplicate<T>(T[]? slice)
    {
        if (slice is { Length: > 1 })
        {
            EqualityComparer<T> eq = EqualityComparer<T>.Default;
            for (int i = 0; i < slice.Length; i++)
            {
                T value = slice[i];
                if (new ReadOnlySpan<T>(slice, 0, i).IndexOf(value, eq) >= 0)
                {
                    var result = new List<T>(slice.Length - 1);
                    result.AddRange(new ReadOnlySpan<T>(slice, 0, i));
                    for (i++; i < slice.Length; i++)
                    {
                        value = slice[i];
                        if (!result.Contains(value))
                        {
                            result.Add(value);
                        }
                    }
                    return result.ToArray();
                }
            }
        }
        return slice;
    }

    /// <summary>
    /// Go: <c>DeduplicateSorted</c>. Go compacts in place into the same backing array; we compact a copy-free prefix of
    /// <paramref name="slice"/> in place and return it trimmed (a new array only if something was removed).
    /// </summary>
    public static T[]? DeduplicateSorted<T>(T[]? slice, Func<T, T, bool> isEqual)
    {
        if (slice is null || slice.Length == 0)
        {
            return slice;
        }
        T last = slice[0];
        int n = 1;
        for (int i = 1; i < slice.Length; i++)
        {
            T next = slice[i];
            if (isEqual(last, next))
            {
                continue;
            }
            slice[n++] = next; // Go: deduplicated = append(slice[:k], next) writes into the same array.
            last = next;
        }
        return n == slice.Length ? slice : slice[..n];
    }

    /// <summary>Treats true as greater than false.</summary>
    public static int CompareBooleans(bool a, bool b)
    {
        if (a && !b)
        {
            return 1;
        }
        if (!a && b)
        {
            return -1;
        }
        return 0;
    }

    // ---- C#-only helpers -----------------------------------------------------------------------------------------

    /// <summary>Span over a possibly-null list (Go: ranging over a nil slice).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ReadOnlySpan<T> AsSpan<T>(List<T>? list) => CollectionsMarshal.AsSpan(list);

    /// <summary>Go: <c>slices.Equal</c> (nil and empty are equal).</summary>
    public static bool SliceEqual<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b) => a.SequenceEqual(b, EqualityComparer<T>.Default);

    /// <summary>Go: <c>(a == nil) == (b == nil) &amp;&amp; slices.Equal(a, b)</c>.</summary>
    public static bool SliceEqualNilAware<T>(T[]? a, T[]? b) => (a is null) == (b is null) && SliceEqual<T>(a, b);

    /// <summary>Go: <c>slices.Contains</c>.</summary>
    public static bool Contains<T>(ReadOnlySpan<T> s, T v) => s.IndexOf(v, EqualityComparer<T>.Default) >= 0;

    /// <summary>Go: <c>slices.Index</c>.</summary>
    public static int Index<T>(ReadOnlySpan<T> s, T v) => s.IndexOf(v, EqualityComparer<T>.Default);
}
