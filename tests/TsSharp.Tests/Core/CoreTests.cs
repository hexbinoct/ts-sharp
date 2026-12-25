// Ported from TypeScript v7.1.2: tsc/internal/core/bfs_test.go, workgroup_test.go, pattern_test.go (+ C# cases)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Collections;
using TsSharp.Core;
using Xunit;

namespace TsSharp.Tests.CoreTests;

public class BfsTests
{
    private static readonly Dictionary<string, string[]> s_diamond = new()
    {
        ["A"] = ["B", "C"],
        ["B"] = ["D"],
        ["C"] = ["D"],
        ["D"] = [],
    };

    private static string[]? Children(string node) => s_diamond[node];

    [Fact]
    public void FindSpecificNode()
    {
        var result = CoreUtil.BreadthFirstSearchParallel("A", Children, node => (node == "D", true));
        Assert.True(result.Stopped, "Expected search to stop at D");
        Assert.Equal(["D", "B", "A"], result.Path);
    }

    [Fact]
    public void VisitAllNodes()
    {
        var mu = new Lock();
        var visitedNodes = new List<string>();
        var result = CoreUtil.BreadthFirstSearchParallel("A", Children, node =>
        {
            lock (mu)
            {
                visitedNodes.Add(node);
            }
            return (false, false); // Never stop early
        });

        Assert.False(result.Stopped);
        Assert.Null(result.Path);
        GoSort.SortStrings(visitedNodes);
        Assert.Equal(["A", "B", "C", "D"], visitedNodes);
    }

    [Fact]
    public void EarlyTermination()
    {
        var graph = new Dictionary<string, string[]>
        {
            ["Root"] = ["L1A", "L1B"],
            ["L1A"] = ["L2A", "L2B"],
            ["L1B"] = ["L2C"],
            ["L2A"] = ["L3A"],
            ["L2B"] = [],
            ["L2C"] = [],
            ["L3A"] = [],
        };
        var visited = new SyncSet<string>();
        CoreUtil.BreadthFirstSearchParallelEx("Root", n => graph[n], node => (node == "L2B", true),
            new BreadthFirstSearchOptions<string, string> { Visited = visited }, CoreUtil.Identity);

        Assert.True(visited.Has("Root"));
        Assert.True(visited.Has("L1A"));
        Assert.True(visited.Has("L1B"));
        Assert.True(visited.Has("L2A"));
        Assert.True(visited.Has("L2B"));
        // L2C is non-deterministic
        Assert.False(visited.Has("L3A"));
    }

    [Fact]
    public void ReturnsFallbackWhenNoOtherResultFound()
    {
        var visited = new SyncSet<string>();
        var result = CoreUtil.BreadthFirstSearchParallelEx("A", Children, node => (node == "A", false),
            new BreadthFirstSearchOptions<string, string> { Visited = visited }, CoreUtil.Identity);

        Assert.False(result.Stopped);
        Assert.Equal(["A"], result.Path);
        Assert.True(visited.Has("B"));
        Assert.True(visited.Has("C"));
        Assert.True(visited.Has("D"));
    }

    [Fact]
    public void ReturnsAStopResultOverAFallback()
    {
        var result = CoreUtil.BreadthFirstSearchParallel("A", Children, node => node switch
        {
            "A" => (true, false), // Record fallback
            "D" => (true, true), // Stop at D
            _ => (false, false),
        });

        Assert.True(result.Stopped);
        Assert.Equal(["D", "B", "A"], result.Path);
    }
}

public class WorkGroupTests
{
    [Fact]
    public void TestWorkGroupConcurrencyLimit()
    {
        const int limit = 3;
        const int depth = 2;
        const int children = 4;
        IWorkGroup wg = CoreUtil.NewWorkGroup(limit);
        int running = 0, maxRunning = 0, completed = 0;
        using var allRootsRunning = new CountdownEvent(limit);
        void Queue(int remaining)
        {
            wg.Queue(() =>
            {
                int now = Interlocked.Increment(ref running);
                while (true)
                {
                    int seen = Volatile.Read(ref maxRunning);
                    if (now <= seen || Interlocked.CompareExchange(ref maxRunning, now, seen) == seen)
                    {
                        break;
                    }
                }
                if (remaining == depth)
                {
                    allRootsRunning.Signal();
                    allRootsRunning.Wait();
                }
                if (remaining > 0)
                {
                    for (int i = 0; i < children; i++)
                    {
                        Queue(remaining - 1);
                    }
                }
                Thread.Yield();
                Interlocked.Decrement(ref running);
                Interlocked.Increment(ref completed);
            });
        }
        for (int i = 0; i < limit; i++)
        {
            Queue(depth);
        }
        wg.RunAndWait();
        Assert.Equal(limit * (1 + children + children * children), completed);
        Assert.Equal(limit, maxRunning);
    }

    [Fact]
    public void UnlimitedRunsEverything()
    {
        IWorkGroup wg = CoreUtil.NewWorkGroup(0);
        int completed = 0;
        for (int i = 0; i < 100; i++)
        {
            wg.Queue(() =>
            {
                wg.Queue(() => Interlocked.Increment(ref completed));
                Interlocked.Increment(ref completed);
            });
        }
        wg.RunAndWait();
        Assert.Equal(200, completed);
        Assert.Throws<InvalidOperationException>(() => wg.Queue(() => { }));
    }

    [Fact]
    public void SingleThreadedIsLifo()
    {
        IWorkGroup wg = CoreUtil.NewWorkGroup(1);
        var order = new List<int>();
        wg.Queue(() => order.Add(1));
        wg.Queue(() =>
        {
            order.Add(2);
            wg.Queue(() => order.Add(3));
        });
        wg.RunAndWait();
        Assert.Equal([2, 3, 1], order);
    }
}

public class PatternTests
{
    [Fact]
    public void TestPatternOverlappingMatch()
    {
        Pattern p = CoreUtil.TryParsePattern("ab*ab");
        Assert.False(p.Matches("ab"));
        Assert.True(p.Matches("abXab"));
        Assert.Equal("X", p.MatchedText("abXab"));
        Assert.True(p.Matches("abab"));
        Assert.Equal("", p.MatchedText("abab"));
    }

    [Fact]
    public void InvalidAndBestMatch()
    {
        Assert.Null(CoreUtil.TryParsePattern("a*b*").Text);
        Pattern[] patterns = [CoreUtil.TryParsePattern("*"), CoreUtil.TryParsePattern("foo/*"), CoreUtil.TryParsePattern("foo/bar")];
        Assert.Equal("foo/*", CoreUtil.FindBestPatternMatch<Pattern>(patterns, p => p, "foo/x").Text);
        Assert.Equal("foo/bar", CoreUtil.FindBestPatternMatch<Pattern>(patterns, p => p, "foo/bar").Text);
        Assert.Equal("*", CoreUtil.FindBestPatternMatch<Pattern>(patterns, p => p, "baz").Text);
    }
}

public class CoreUtilTests
{
    [Fact]
    public void FilterAndSameMapPreserveIdentity()
    {
        int[] a = [1, 2, 3];
        Assert.Same(a, CoreUtil.Filter(a, static x => x > 0));
        Assert.Equal([1, 3], CoreUtil.Filter(a, static x => x != 2)!);
        Assert.Null(CoreUtil.Filter((int[]?)null, static x => true));
        Assert.Same(a, CoreUtil.SameMap(a, static x => x));
        Assert.Equal([1, 4, 3], CoreUtil.SameMap(a, static x => x == 2 ? 4 : x)!);
        Assert.Same(a, CoreUtil.Concatenate(a, []));
        Assert.Same(a, CoreUtil.Deduplicate(a));
        Assert.Equal([1, 2], CoreUtil.Deduplicate([1, 2, 1, 2])!);
        Assert.True(CoreUtil.Same<int>(a, a));
        Assert.False(CoreUtil.Same<int>(a, (int[])a.Clone()));
    }

    [Fact]
    public void SpliceLikeJs()
    {
        int[] a = [1, 2, 3, 4];
        Assert.Equal([1, 9, 4], CoreUtil.Splice(a, 1, 2, 9)!);
        Assert.Equal([1, 2, 3], CoreUtil.Splice(a, -1, 1)!);
        Assert.Same(a, CoreUtil.Splice(a, 2, 0));
        Assert.Equal([1, 2, 3, 4, 5], CoreUtil.Splice(a, 10, 0, 5)!);
    }

    [Fact]
    public void Queries()
    {
        int[] a = [5, 6, 7, 6];
        Assert.True(CoreUtil.Some<int>(a, static x => x == 7));
        Assert.True(CoreUtil.Every<int>(a, static x => x > 4));
        Assert.Equal(3, CoreUtil.FindLastIndex<int>(a, static x => x == 6));
        Assert.Equal(1, CoreUtil.FindIndex<int>(a, static x => x == 6));
        Assert.Equal(0, CoreUtil.FirstOrNil<int>(Array.Empty<int>()));
        Assert.Null(CoreUtil.FirstOrNil<string>(Array.Empty<string>()));
        Assert.Equal(2, CoreUtil.CountWhere<int>(a, static x => x == 6));
        Assert.Equal([6, 6], CoreUtil.MinAllFunc<int>([7, 6, 8, 6], static (x, y) => x.CompareTo(y)));
        var list = new List<int> { 1, 3, 5 };
        CoreUtil.InsertSorted(list, 4, static (x, y) => x.CompareTo(y));
        Assert.Equal([1, 3, 4, 5], list);
        Assert.Equal(1, CoreUtil.CompareBooleans(true, false));
    }

    [Fact]
    public void LineStarts()
    {
        Assert.Equal([0, 2, 5, 6, 8], CoreUtil.ComputeECMALineStarts("a\nb\r\n\rc\u2028d"));
        Assert.Equal([0], CoreUtil.ComputeECMALineStarts(""));
        int[] starts = CoreUtil.ComputeECMALineStarts("ab\ncd\nef");
        Assert.Equal((1, 1), CoreUtil.PositionToLineAndByteOffset(4, starts));
        Assert.Equal((2, 2), CoreUtil.PositionToLineAndByteOffset(8, starts));
        Assert.Equal((0, 0), CoreUtil.PositionToLineAndByteOffset(0, starts));
    }

    [Fact]
    public void SpellingSuggestions()
    {
        Assert.Equal("length", CoreUtil.GetSpellingSuggestionForStrings("lenght", ["length", "width", "height"]));
        Assert.Equal("Foo", CoreUtil.GetSpellingSuggestionForStrings("foo", ["Foo", "bar"]));
        Assert.Null(CoreUtil.GetSpellingSuggestionForStrings("ab", ["xy", "zz"]));
        Assert.Null(CoreUtil.GetSpellingSuggestionForStrings("abcdef", ["zzzzzz"]));
    }

    [Fact]
    public void TextRanges()
    {
        var r = new TextRange(2, 5);
        Assert.Equal(3, r.Len);
        Assert.True(r.Contains(2) && !r.Contains(5));
        Assert.True(r.ContainsInclusive(5));
        Assert.False(r.Overlaps(new TextRange(5, 10)));
        Assert.True(r.Intersects(new TextRange(5, 10)));
        Assert.False(CoreUtil.UndefinedTextRange().IsValid());
        Assert.True(CoreUtil.CompareTextRanges(new TextRange(1, 2), new TextRange(1, 3)) < 0);
        Assert.Equal("aXYd", new TextChange(new TextRange(1, 3), "XY").ApplyTo("abcd"));
        Assert.Equal("_bc__", CoreUtil.ApplyBulkEdits("abcd", [new(new TextRange(0, 1), "_"), new(new TextRange(3, 4), "__")]));
    }

    [Fact]
    public void TristateAndVersion()
    {
        Assert.True(Tristate.TSUnknown.IsTrueOrUnknown());
        Assert.Equal(Tristate.TSTrue, Tristate.TSUnknown.DefaultIfUnknown(Tristate.TSTrue));
        Assert.Equal("TSFalse", Tristate.TSFalse.String());
        Assert.Equal("7.1", CoreUtil.VersionMajorMinor());
        Assert.Equal("CommonJS", ModuleKind.CommonJS.String());
        Assert.Equal("ModuleKind(42)", ((ModuleKind)42).String());
        Assert.Equal("ScriptKindTSX", ScriptKind.TSX.String());
        Assert.Equal("react-jsx", JsxEmit.ReactJSX.String());
        Assert.Equal("node", CoreUtil.NonRelativeModuleNameForTypingCache("node:fs"));
        Assert.Equal("node", CoreUtil.NonRelativeModuleNameForTypingCache("fs"));
        Assert.Equal("node", CoreUtil.NonRelativeModuleNameForTypingCache("node:test"));
        Assert.Equal("test", CoreUtil.NonRelativeModuleNameForTypingCache("test"));
        Assert.Equal("lodash", CoreUtil.NonRelativeModuleNameForTypingCache("lodash"));
    }

    private struct Links
    {
        public int Value;
        public string? Text;
    }

    [Fact]
    public void LinkStores()
    {
        var paged = new PagedLinkStore<Links>();
        Assert.False(paged.TryGet(1000, out _));
        paged.Get(1000).Value = 7;
        Assert.Equal(7, paged.Get(1000).Value);
        Assert.True(paged.Has(1000));
        Assert.False(paged.Has(1001));
        Assert.False(paged.Has(5));

        var store = new LinkStore<string, Links>();
        Assert.False(store.Has("a"));
        store.Get("a").Value = 1;
        Assert.True(store.TryGet("a", out var links));
        Assert.Equal(1, links.Value);

        // References stay valid while the stores grow, like Go's pointers into its arena.
        ref var first = ref store.Get("a");
        ref var firstPaged = ref paged.Get(1000);
        var keys = new string[5000];
        for (int i = 0; i < keys.Length; i++)
        {
            keys[i] = "k" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Assert.False(store.Has(keys[i]));
            store.Get(keys[i]).Text = keys[i];
            paged.Get((ulong)(2000 + i * 7)).Value = i;
        }
        first.Value = 5;
        firstPaged.Value = 6;
        Assert.Equal(5, store.Get("a").Value);
        Assert.Equal(6, paged.Get(1000).Value);
        for (int i = 0; i < keys.Length; i++)
        {
            Assert.Same(keys[i], store.Get(keys[i]).Text);
            Assert.Equal(i, paged.Get((ulong)(2000 + i * 7)).Value);
            Assert.False(paged.Has((ulong)(2001 + i * 7)));
        }

        // Of two links with zeros in them, only the created one exists.
        paged.Get(1500);
        Assert.True(paged.Has(1500));
        Assert.False(paged.Has(1501));

        var objects = new ObjectLinkStore<string, List<int>>();
        Assert.Null(objects.TryGet("a"));
        Assert.Same(objects.Get("a"), objects.TryGet("a"));
        Assert.True(objects.Has("a"));
    }
}

public class PerfPrimitiveTests
{
    [Fact]
    public void StringInternerSharesInstances()
    {
        var interner = new StringInterner();
        string text = "let foo = foo + bar;";
        string a = interner.Intern(text.AsSpan(4, 3));
        string b = interner.Intern(text.AsSpan(10, 3));
        Assert.Equal("foo", a);
        Assert.Same(a, b);
        Assert.Same(a, interner.Intern("foo"));
        Assert.Equal(1, interner.Count);
        Assert.True(interner.TryGet("foo".AsSpan(), out string? got) && ReferenceEquals(got, a));
        Assert.False(interner.TryGet("bar".AsSpan(), out _));
        Assert.Same("", interner.Intern(ReadOnlySpan<char>.Empty));

        // Warm lookups by span must not allocate.
        interner.Intern(text.AsSpan(16, 3));
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            interner.Intern(text.AsSpan(10, 3));
            interner.Intern(text.AsSpan(16, 3));
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void ConcurrentStringInterner()
    {
        var interner = new ConcurrentStringInterner();
        var results = new string[8][];
        var threads = new Thread[8];
        for (int t = 0; t < threads.Length; t++)
        {
            int tt = t;
            threads[t] = new Thread(() =>
            {
                var r = new string[20000];
                for (int i = 0; i < 20000; i++)
                {
                    r[i] = interner.Intern(("id" + (i % 5000)).AsSpan());
                }
                results[tt] = r;
            });
            threads[t].Start();
        }
        foreach (Thread t in threads)
        {
            t.Join();
        }
        Assert.Equal(5000, interner.Count);
        for (int t = 1; t < results.Length; t++)
        {
            for (int i = 0; i < 20000; i++)
            {
                Assert.Same(results[0][i], results[t][i]);
            }
        }
    }

    [Fact]
    public void InternersShareStrings()
    {
        var shared = new ConcurrentStringInterner();
        var a = new StringInterner { Shared = shared };
        var b = new StringInterner { Shared = shared };
        Assert.Same(a.Intern("name".AsSpan()), b.Intern("name".AsSpan()));
        Assert.Same(a.Intern("other".AsSpan()), b.Intern(new string("other".AsSpan())));
        Assert.Same("", a.Intern(""));
        Assert.Same(TsSharp.Core.ConcurrentStringInterner.ForParsing(), TsSharp.Core.ConcurrentStringInterner.ForParsing());
    }

    [Fact]
    public void ValueListBuilderGrowsFromStackIntoPool()
    {
        using var list = new ValueListBuilder<int>(stackalloc int[4]);
        for (int i = 0; i < 100; i++)
        {
            list.Append(i);
        }
        Assert.Equal(100, list.Length);
        Assert.True(list.Capacity >= 100);
        Assert.Equal(42, list[42]);
        list.Append([100, 101]);
        list.Insert(0, -1);
        Assert.Equal(-1, list[0]);
        list.RemoveAt(0);
        Assert.Equal(101, list.Pop());
        Assert.Equal(101, list.ToArray().Length);
        Span<int> tail = list.AppendSpan(2);
        tail[0] = 7;
        tail[1] = 8;
        Assert.Equal(8, list.AsSpan()[^1]);
        list.Clear();
        Assert.Equal(0, list.Length);
    }

    [Fact]
    public void ValueListBuilderWithReferences()
    {
        var list = new ValueListBuilder<string>(2);
        try
        {
            list.Append("a");
            list.Append("b");
            list.Append("c");
            Assert.Equal(["a", "b", "c"], list.ToList());
        }
        finally
        {
            list.Dispose();
        }
    }

    [Fact]
    public void PooledList()
    {
        using var list = new PooledList<string>();
        list.Add("x");
        list.AddRange(["y", "z"]);
        Assert.Equal(3, list.Count);
        Assert.Equal("y", list[1]);
        Assert.Equal(["x", "y", "z"], list.ToArray());
        list.Clear();
        Assert.Equal(0, list.Count);
    }
}

public class CompilerOptionsTests
{
    [Fact]
    public void DerivedDefaults()
    {
        var o = new CompilerOptions();
        Assert.Equal(ScriptTarget.ES2026, o.GetEmitScriptTarget());
        Assert.Equal(ModuleKind.ESNext, new CompilerOptions { Target = ScriptTarget.ESNext }.GetEmitModuleKind());
        Assert.Equal(ModuleKind.ES2022, o.GetEmitModuleKind());
        Assert.Equal(ModuleKind.CommonJS, new CompilerOptions { Target = ScriptTarget.ES5 }.GetEmitModuleKind());
        Assert.Equal(ModuleResolutionKind.Bundler, o.GetModuleResolutionKind());
        Assert.Equal(ModuleResolutionKind.NodeNext, new CompilerOptions { Module = ModuleKind.NodeNext }.GetModuleResolutionKind());
        Assert.Equal(ModuleDetectionKind.Force, new CompilerOptions { Module = ModuleKind.Node20 }.GetEmitModuleDetectionKind());
        Assert.True(o.GetResolveJsonModule());
        Assert.True(o.GetStrictOptionValue(Tristate.TSUnknown));
        Assert.False(new CompilerOptions { Strict = Tristate.TSFalse }.GetStrictOptionValue(Tristate.TSUnknown));
        Assert.True(o.GetUseDefineForClassFields());
        Assert.True(new CompilerOptions { CheckJs = Tristate.TSTrue }.GetAllowJS());
        Assert.True(ModuleKind.ESNext.SupportsImportAttributes());
        Assert.Equal("\r\n", CoreUtil.GetNewLineKind("\r\n").GetNewLineCharacter());
    }

    [Fact]
    public void EqualsAndClone()
    {
        var a = new CompilerOptions { Lib = ["es2020"], Checkers = 4, Paths = new() };
        a.Paths.Set("@/*", ["src/*"]);
        CompilerOptions b = a.Clone();
        Assert.NotSame(a, b);
        Assert.True(a.Equals(b));
        b.Checkers = 4;
        Assert.True(a.Equals(b));
        b.Checkers = 3;
        Assert.False(a.Equals(b));
        b.Checkers = 4;
        b.Lib = [];
        Assert.False(a.Equals(b)); // contents differ
        Assert.False(CompilerOptions.AreEqual(new CompilerOptions { Types = [] }, new CompilerOptions())); // nil vs empty
        Assert.True(CompilerOptions.AreEqual(null, null));
        Assert.False(CompilerOptions.AreEqual(a, null));
    }

    [Fact]
    public void ScriptKinds()
    {
        var cwd = (TsSharp.TsPath.RootedDirectoryPath)"/";
        Assert.Equal(ScriptKind.TS, CoreUtil.GetScriptKindFromFileName(TsSharp.TsPath.TsPathUtil.ToRootedFilePath("/a.d.ts", cwd)));
        Assert.Equal(ScriptKind.JS, CoreUtil.GetScriptKindFromFileName(TsSharp.TsPath.TsPathUtil.ToRootedFilePath("/a.MJS", cwd)));
        Assert.Equal(ScriptKind.TSX, CoreUtil.GetScriptKindFromFileName(TsSharp.TsPath.TsPathUtil.ToRootedFilePath("/a.tsx", cwd)));
        Assert.Equal(ScriptKind.Unknown, CoreUtil.GetScriptKindFromFileName(TsSharp.TsPath.TsPathUtil.ToRootedFilePath("/a.vue", cwd)));
        Assert.Equal(ScriptKind.TS, CoreUtil.EnsureScriptKindFromFileName(TsSharp.TsPath.TsPathUtil.ToRootedFilePath("/a.vue", cwd)));
        Assert.Equal(".jsx", CoreUtil.GetDefaultExtensionForScriptKind(ScriptKind.JSX));
    }

    [Fact]
    public void EffectiveTypeRoots()
    {
        var o = new CompilerOptions();
        var (roots, fromConfig) = o.GetEffectiveTypeRoots((TsSharp.TsPath.RootedDirectoryPath)"/a/b");
        Assert.False(fromConfig);
        Assert.Equal(["/a/b/node_modules/@types", "/a/node_modules/@types", "/node_modules/@types"],
            Array.ConvertAll(roots, static r => r.AsString()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("a")]
    [InlineData("a\nb\r\nc\rd\u2028e\u2029f\r\r\n\n")]
    [InlineData("\r\r\r\r")]
    [InlineData("a line that is longer than one vector of 16 characters\r\n\r\nand one more \u4e2d\n")]
    public void EcmaLineStarts(string text)
    {
        var expected = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
        {
            if (StringUtil.IsLineBreak(text[i]) && !(text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n'))
            {
                expected.Add(i + 1);
            }
        }
        Assert.Equal(expected, CoreUtil.ComputeECMALineStarts(text));
    }

    [Fact]
    public void IdentityMapComparesReferences()
    {
        var map = new IdentityMap<string, string>();
        string[] keys = Array.ConvertAll(new int[1000], static _ => new string('k', 3)); // equal, but not the same
        Assert.Null(map[keys[0]]);
        for (int i = 0; i < keys.Length; i++)
        {
            map[keys[i]] = i.ToString();
        }
        map[keys[7]] = null; // removed
        map[keys[8]] = "new";
        for (int i = 0; i < keys.Length; i++)
        {
            Assert.Equal(i == 7 ? null : i == 8 ? "new" : i.ToString(), map[keys[i]]);
        }
        Assert.Null(map["kkk"]);
    }
}
