// Ported from TypeScript v7.1.2: tsc/internal/collections/ordered_map_test.go, ordered_set_test.go, syncmap_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.Core;
using Xunit;

namespace TsSharp.Tests.CollectionsTests;

public class OrderedMapTests
{
    private static string PadInt(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(10);

    private static List<K> Keys<K, V>(OrderedMap<K, V>? m) where K : notnull
    {
        var list = new List<K>();
        foreach (K k in m.Keys())
        {
            list.Add(k);
        }
        return list;
    }

    private static List<V> Values<K, V>(OrderedMap<K, V>? m) where K : notnull
    {
        var list = new List<V>();
        foreach (V v in m.Values())
        {
            list.Add(v);
        }
        return list;
    }

    [Fact]
    public void TestOrderedMapEqualFunc()
    {
        var zero = new OrderedMap<int, string>();
        OrderedMap<int, string> allocated = CollectionsUtil.NewOrderedMapWithSizeHint<int, string>(0);
        OrderedMap<int, string> ordered = CollectionsUtil.NewOrderedMapFromList<int, string>([new(1, "a"), new(2, "b")]);
        OrderedMap<int, string> reversed = CollectionsUtil.NewOrderedMapFromList<int, string>([new(2, "b"), new(1, "a")]);
        OrderedMap<int, string> uppercase = CollectionsUtil.NewOrderedMapFromList<int, string>([new(1, "A"), new(2, "B")]);
        OrderedMap<int, string> different = ordered.Clone()!;
        different.Set(2, "c");
        OrderedMap<int, string> cleared = ordered.Clone()!;
        cleared.Clear();

        var tests = new (string name, OrderedMap<int, string>? a, OrderedMap<int, string>? b, bool equal)[]
        {
            ("nil", null, null, true),
            ("nil versus empty", null, zero, false),
            ("empty allocation", zero, allocated, true),
            ("cleared allocation", zero, cleared, true),
            ("same", ordered, ordered, true),
            ("clone", ordered, ordered.Clone(), true),
            ("different order", ordered, reversed, false),
            ("different values", ordered, different, false),
            ("different length", zero, ordered, false),
            ("custom equality", ordered, uppercase, true),
        };
        foreach (var (name, a, b, equal) in tests)
        {
            Assert.True(a.EqualFunc(b, StringUtil.EqualFold) == equal, name);
            Assert.True(b.EqualFunc(a, StringUtil.EqualFold) == equal, name);
        }
    }

    [Fact]
    public void TestOrderedMap()
    {
        var m = new OrderedMap<int, string>();

        Assert.False(m.Has(1));

        const int N = 1000, start = 1, end = start + N;

        // Seed the map with ascending keys and values for easier testing.
        for (int i = start; i < end; i++)
        {
            m.Set(i, PadInt(i));
        }

        Assert.Equal(N, m.Size());

        // Attempt to overwrite existing keys in reverse order.
        for (int i = end - 1; i >= start; i--)
        {
            m.Set(i, PadInt(i));
        }

        Assert.Equal(N, m.Size());

        for (int i = start; i < end; i++)
        {
            var (v, ok) = m.Get(i);
            Assert.True(ok);
            Assert.Equal(PadInt(i), v);
        }

        foreach (var (k, v) in m.Entries())
        {
            Assert.Equal(PadInt(k), v);
        }

        List<int> keys = Keys(m);
        Assert.Equal(N, keys.Count);
        Assert.True(GoSort.IsSorted<int>(keys.ToArray()));

        List<string> values = Values(m);
        Assert.Equal(N, values.Count);
        for (int i = 1; i < values.Count; i++)
        {
            Assert.True(StringUtil.CompareCodePoints(values[i - 1], values[i]) <= 0);
        }

        foreach (int k in m.Keys())
        {
            Assert.Equal(start, k);
            break;
        }

        foreach (string v in m.Values())
        {
            Assert.Equal(PadInt(start), v);
            break;
        }

        for (int i = start + 1; i < end; i++)
        {
            var (v, ok) = m.Delete(i);
            Assert.True(ok);
            Assert.Equal(PadInt(i), v);
            Assert.False(m.Has(i));

            (v, ok) = m.Get(i);
            Assert.False(ok);
            Assert.Null(v);

            (v, ok) = m.Delete(i);
            Assert.False(ok);
            Assert.Null(v);
        }

        Assert.Equal(1, m.Size());
        Assert.True(m.Has(start));

        var (v1, ok1) = m.Delete(start);
        Assert.True(ok1);
        Assert.Equal(PadInt(start), v1);

        Assert.Equal(0, m.Size());
    }

    [Fact]
    public void TestOrderedMapClone()
    {
        var m = new OrderedMap<int, string>();
        m.Set(1, "one");
        m.Set(2, "two");

        OrderedMap<int, string> clone = m.Clone()!;

        Assert.NotSame(m, clone);
        Assert.Equal(2, clone.Size());
        Assert.Equal([1, 2], Keys(clone));
        Assert.Equal(["one", "two"], Values(clone));

        var (v, ok) = clone.Get(1);
        Assert.True(ok);
        Assert.Equal("one", v);

        m.Delete(1);

        Assert.Equal(1, m.Size());
        Assert.Equal(2, clone.Size());
        Assert.Equal([1, 2], Keys(clone));
        Assert.Equal(["one", "two"], Values(clone));
    }

    [Fact]
    public void TestOrderedMapClear()
    {
        var m = new OrderedMap<int, string>();
        m.Set(1, "one");
        m.Set(2, "two");

        m.Clear();

        Assert.Equal(0, m.Size());
    }

    /// <summary>
    /// Go: TestOrderedMapWithSizeHint (testing.AllocsPerRun &lt; 10). .NET cannot count allocations, so this checks the
    /// property the hint exists for: filling a presized map allocates nothing beyond the presized storage.
    /// </summary>
    [Fact]
    public void TestOrderedMapWithSizeHint()
    {
        const int N = 1024;
        for (int run = 0; run < 2; run++)
        {
            OrderedMap<int, int> m = CollectionsUtil.NewOrderedMapWithSizeHint<int, int>(N);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < N; i++)
            {
                m.Set(i, i);
            }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }

    /// <summary>
    /// Go: TestOrderedMapUnmarshalJSON / testOrderedMapUnmarshalJSON. C#'s OrderedMap is unmarshalled by
    /// JsonUtil.UnmarshalDecode (string keys only), so the OrderedMap[int, any] error case has no counterpart.
    /// </summary>
    [Fact]
    public void TestOrderedMapUnmarshalJSON()
    {
        static Exception? Unmarshal(string text, OrderedMap<string, object?> m) => TsSharp.Json.JsonUtil.UnmarshalDecode(new TsSharp.Json.Decoder(text, default), m);

        var m = new OrderedMap<string, object?>();
        Assert.Null(Unmarshal("""{"a": 1, "b": "two", "c": { "d": 4 } }""", m));
        Assert.Equal(3, m.Size());
        Assert.Equal(1.0, m.GetOrZero("a"));

        Assert.Null(Unmarshal("null", m));

        Exception? err = Unmarshal("\"foo\"", m);
        Assert.NotNull(err);
        Assert.Contains("cannot unmarshal non-object JSON value into Map", err.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TestOrderedMapDeleteSuffix()
    {
        OrderedMap<int, string> m = CollectionsUtil.NewOrderedMapFromList<int, string>(
            [new(1, "one"), new(2, "two"), new(3, "three"), new(4, "four")]);
        foreach (int key in new[] { 4, 3, 2 })
        {
            var (want, _) = m.Get(key);
            var (value, ok) = m.Delete(key);
            Assert.True(ok);
            Assert.Equal(want, value);
            Assert.False(m.Has(key));
        }
        Assert.Equal(1, m.Size());
        Assert.Equal([1], Keys(m));
        m.Set(2, "new");
        Assert.Equal(["one", "new"], Values(m));
    }

    [Fact]
    public void DeletionInMiddlePreservesOrderAndReAddAppends()
    {
        var m = new OrderedMap<string, int>();
        foreach (string k in new[] { "a", "b", "c", "d", "e" })
        {
            m.Set(k, k[0]);
        }
        m.Delete("a"); // front
        m.Delete("c"); // middle
        m.Set("a", 1); // re-add appends
        m.Set("d", 2); // overwrite keeps position
        Assert.Equal(["b", "d", "e", "a"], Keys(m));
        Assert.Equal(("e", (int)'e', true), m.EntryAt(2));
        Assert.False(m.EntryAt(4).ok);
    }

    [Fact]
    public void EntriesAddedDuringIterationAreEnumerated()
    {
        var m = new OrderedMap<int, int>();
        m.Set(0, 0);
        var seen = new List<int>();
        foreach (var (k, _) in m.Entries())
        {
            seen.Add(k);
            if (k < 5)
            {
                m.Set(k + 1, 0);
            }
        }
        Assert.Equal([0, 1, 2, 3, 4, 5], seen);
    }

    [Fact]
    public void NilMapIsEmpty()
    {
        OrderedMap<int, int>? m = null;
        Assert.Equal(0, m.Size());
        Assert.Null(m.Clone());
        foreach (int _ in m.Keys())
        {
            Assert.Fail("nil map has no keys");
        }
    }

    [Fact]
    public void DiffOrderedMaps()
    {
        OrderedMap<string, int> m1 = CollectionsUtil.NewOrderedMapFromList<string, int>([new("a", 1), new("b", 2), new("c", 3)]);
        OrderedMap<string, int> m2 = CollectionsUtil.NewOrderedMapFromList<string, int>([new("d", 4), new("b", 20), new("a", 1)]);
        var log = new List<string>();
        CollectionsUtil.DiffOrderedMaps(m1, m2,
            (k, v) => log.Add($"+{k}={v}"),
            (k, v) => log.Add($"-{k}={v}"),
            (k, a, b) => log.Add($"~{k}:{a}->{b}"));
        Assert.Equal(["+d=4", "~b:2->20", "-c=3"], log);
    }
}

public class OrderedSetTests
{
    /// <summary>Go: TestOrderedSetWithSizeHint (see TestOrderedMapWithSizeHint for the allocation check).</summary>
    [Fact]
    public void TestOrderedSetWithSizeHint()
    {
        const int N = 1024;
        for (int run = 0; run < 2; run++)
        {
            OrderedSet<int> m = CollectionsUtil.NewOrderedSetWithSizeHint<int>(N);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < N; i++)
            {
                m.Add(i);
            }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }

    [Fact]
    public void TestOrderedSet()
    {
        var s = new OrderedSet<int>();

        s.Add(1);
        s.Add(2);
        s.Add(3);

        Assert.True(s.Has(1));
        Assert.True(s.Has(2));
        Assert.True(s.Has(3));

        Assert.True(s.Delete(2));

        var values = new List<int>();
        foreach (int v in s.Values())
        {
            values.Add(v);
        }
        Assert.Equal([1, 3], values);

        s.Clear();

        Assert.Equal(0, s.Size());
        Assert.False(s.Has(1));
        Assert.False(s.Has(2));
        Assert.False(s.Has(3));

        OrderedSet<int> s2 = s.Clone();
        Assert.NotSame(s, s2);
        Assert.Equal(0, s2.Size());
    }
}

public class SyncMapTests
{
    [Fact]
    public void TestSyncMapWithNil()
    {
        var m = new SyncMap<string, object?>();

        var (got1, ok) = m.Load("foo");
        Assert.False(ok);
        Assert.Null(got1);

        m.Store("foo", null);

        var (got2, ok2) = m.Load("foo");
        Assert.True(ok2);
        Assert.Null(got2);

        var (too, loaded) = m.LoadOrStore("too", null);
        Assert.False(loaded);
        Assert.Null(too);

        m.Range((k, v) => true);
    }

    [Fact]
    public void SyncSet()
    {
        var s = new SyncSet<int>();
        Assert.True(s.IsEmpty());
        Assert.True(s.AddIfAbsent(1));
        Assert.False(s.AddIfAbsent(1));
        s.Add(2);
        Assert.True(s.Has(2));
        Assert.Equal(2, s.Size());
        int[] arr = s.ToSlice();
        Array.Sort(arr);
        Assert.Equal([1, 2], arr);
        s.Delete(1);
        Assert.False(s.Has(1));
    }
}

public class SetAndCowTests
{
    [Fact]
    public void SetNilSemantics()
    {
        Set<int>? nil = null;
        Assert.False(nil.Has(1));
        Assert.Equal(0, nil.Len());
        Assert.True(nil.IsSubsetOf(new Set<int>()));
        Assert.False(nil.Intersects(CollectionsUtil.NewSetFromItems(1)));
        Assert.Null(nil.UnionedWith(null));
        Set<int> u = nil.UnionedWith(CollectionsUtil.NewSetFromItems(1, 2))!;
        Assert.True(u.Has(1) && u.Has(2));
        Assert.True(nil.SetEquals(null));
        Assert.False(nil.SetEquals(new Set<int>()));
        Assert.True(new Set<int>().Equals(new Set<int>(4)));

        var s = new Set<int>();
        Assert.True(s.AddIfAbsent(3));
        Assert.False(s.AddIfAbsent(3));
        s.Union(CollectionsUtil.NewSetFromItems(4));
        Assert.Equal(2, s.Len());
    }

    [Fact]
    public void CopyOnWriteScopes()
    {
        var m = new CopyOnWriteMap<string, int>();
        m.Set("a", 1);
        CopyOnWriteMap<string, int>.Scope outer = m.EnterScope();
        Assert.Equal((1, true), m.Get("a"));
        m.Set("b", 2);
        using (m.EnterScope())
        {
            m.Set("c", 3);
            Assert.True(m.Has("b") && m.Has("c"));
        }
        Assert.True(m.Has("b"));
        Assert.False(m.Has("c"));
        outer.Restore();
        Assert.True(m.Has("a"));
        Assert.False(m.Has("b"));

        var s = new CopyOnWriteSet<int>();
        s.Add(1);
        var scope = s.EnterScope();
        s.Add(2);
        scope.Restore();
        Assert.True(s.Has(1));
        Assert.False(s.Has(2));
    }

    [Fact]
    public void MultiMap()
    {
        MultiMap<string, int> m = CollectionsUtil.GroupBy<string, int>([1, 2, 3, 4], static i => i % 2 == 0 ? "even" : "odd");
        Assert.Equal([2, 4], m.Get("even"));
        m.Remove("even", 2);
        Assert.Equal([4], m.Get("even"));
        m.Remove("even", 4);
        Assert.False(m.Has("even"));
        Assert.Null(m.Get("even"));
        Assert.Equal(1, m.Len());
    }
}
