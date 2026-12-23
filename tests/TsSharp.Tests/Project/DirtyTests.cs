// Ported from TypeScript v7.1.2: tsc/internal/project/dirty/syncmap_test.go, with tests of the types that Go does not test.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Dirty = TsSharp.Projects.Dirty;

namespace TsSharp.Tests.Projects;

public sealed class DirtyTests
{
    /// <summary>testValue is a simple cloneable type for testing</summary>
    private sealed class TestValue(string data) : Dirty.Cloneable<TestValue>
    {
        public string Data = data;

        public TestValue Clone() => new(Data);
    }

    private static Dirty.SyncMapEntry<string, TestValue> load(Dirty.SyncMap<string, TestValue> map, string key)
    {
        var (entry, ok) = map.Load(key);
        Assert.True(ok);
        return entry!;
    }

    /// <summary>Two entries of one key that both changed: the one that lost the race, and the other.</summary>
    private static (Dirty.SyncMapEntry<string, TestValue> proxy, Dirty.SyncMapEntry<string, TestValue> target) makeProxy(Dirty.SyncMap<string, TestValue> map, string key)
    {
        var entry1 = load(map, key);
        var entry2 = load(map, key);
        entry1.Change(v => v.Data = "modified");
        entry2.Change(v => v.Data = "modified2");
        return entry1.proxyFor != null ? (entry1, entry2) : (entry2, entry1);
    }

    [Fact]
    public async Task ProxyForRaceCondition()
    {
        for (int i = 0; i < 200; i++)
        {
            var syncMap = new Dirty.SyncMap<string, TestValue>(new() { ["key1"] = new("original") });
            var entries = await Task.WhenAll(Task.Run(() => load(syncMap, "key1"), TestContext.Current.CancellationToken), Task.Run(() => load(syncMap, "key1"), TestContext.Current.CancellationToken));
            var (entry1, entry2) = (entries[0], entries[1]);
            Assert.Equal("original", entry1.Value()!.Data);
            Assert.Equal("original", entry2.Value()!.Data);
            Assert.False(entry1.Dirty());
            Assert.False(entry2.Dirty());

            using var start = new Barrier(2);
            await Task.WhenAll(
                Task.Run(() =>
                {
                    start.SignalAndWait(TestContext.Current.CancellationToken);
                    entry1.Change(v => v.Data = "changed_by_entry1");
                }, TestContext.Current.CancellationToken),
                Task.Run(() =>
                {
                    start.SignalAndWait(TestContext.Current.CancellationToken);
                    entry2.Change(v => v.Data = "changed_by_entry2");
                }, TestContext.Current.CancellationToken));

            // Both entries should be consistent, whichever won, and exactly one stands for the other.
            Assert.Equal(entry1.Value()!.Data, entry2.Value()!.Data);
            Assert.True(entry1.Dirty());
            Assert.True(entry2.Dirty());
            Assert.True(entry1.proxyFor == entry2 ^ entry2.proxyFor == entry1);
        }
    }

    [Fact]
    public void ProxyOperationsDelegation()
    {
        var syncMap = new Dirty.SyncMap<string, TestValue>(new() { ["key1"] = new("original") });
        var (proxy, target) = makeProxy(syncMap, "key1");

        proxy.Change(v => v.Data = "changed_through_proxy");
        Assert.Equal("changed_through_proxy", target.Value()!.Data);
        Assert.Equal("changed_through_proxy", proxy.Value()!.Data);

        Assert.True(proxy.ChangeIf(v => v.Data == "changed_through_proxy", v => v.Data = "conditional_change"));
        Assert.Equal("conditional_change", target.Value()!.Data);
        Assert.Equal("conditional_change", proxy.Value()!.Data);

        Assert.Equal(target.Dirty(), proxy.Dirty());

        proxy.Locked(v => v.Change(val => val.Data = "locked_change"));
        Assert.Equal("locked_change", target.Value()!.Data);
        Assert.Equal("locked_change", proxy.Value()!.Data);
    }

    [Fact]
    public void ProxyDeleteOperations()
    {
        var syncMap = new Dirty.SyncMap<string, TestValue>(new() { ["key1"] = new("original") });
        makeProxy(syncMap, "key1").proxy.Delete();
        Assert.False(syncMap.Load("key1").ok, "key should be deleted from sync map");

        var syncMap2 = new Dirty.SyncMap<string, TestValue>(new() { ["key2"] = new("test") });
        makeProxy(syncMap2, "key2").proxy.DeleteIf(v => v.Data is "modified2" or "modified");
        Assert.False(syncMap2.Load("key2").ok, "key2 should be deleted conditionally");
    }

    [Fact]
    public void NoProxyWhenNoRace()
    {
        var syncMap = new Dirty.SyncMap<string, TestValue>(new() { ["key1"] = new("original") });
        var entry = load(syncMap, "key1");
        entry.Change(v => v.Data = "changed");
        Assert.Null(entry.proxyFor);
        Assert.True(entry.Dirty());
        Assert.Equal("changed", entry.Value()!.Data);
    }

    [Fact]
    public void SyncMapLoadClean()
    {
        var @base = new Dictionary<string, TestValue> { ["a"] = new("a"), ["b"] = new("b"), ["c"] = new("c") };
        var m = new Dirty.SyncMap<string, TestValue>(@base);

        Assert.Equal((@base["a"], true), m.LoadClean("a"));
        Assert.False(m.LoadClean("missing").ok);

        load(m, "a").Change(v => v.Data = "changed");
        Assert.False(m.LoadClean("a").ok, "changed keys must fall back to Load");
        Assert.Equal("changed", load(m, "a").Value()!.Data);
        Assert.Equal("a", @base["a"].Data);

        m.Delete("b");
        Assert.False(m.LoadClean("b").ok, "deleted keys must fall back to Load");
        Assert.False(m.Load("b").ok);

        m.LoadOrStore("d", new("d"));
        Assert.False(m.LoadClean("d").ok, "stored keys must fall back to Load");

        Assert.Equal((@base["c"], true), m.LoadClean("c"));
    }

    [Fact]
    public void SyncMapFinalize()
    {
        var @base = new Dictionary<string, TestValue> { ["a"] = new("a"), ["b"] = new("b"), ["c"] = new("c") };
        var m = new Dirty.SyncMap<string, TestValue>(@base);
        load(m, "a");
        Assert.Equal((@base, false), m.Finalize());

        load(m, "a").Change(v => v.Data = "changed");
        m.Delete("b");
        m.LoadOrStore("d", new("d"));
        List<string> visited = [];
        m.Range(entry =>
        {
            visited.Add(entry.Key() + "=" + entry.Value()!.Data);
            return true;
        });
        Assert.Equal(["a=changed", "c=c", "d=d"], visited.Order());

        List<string> hooks = [];
        var (result, changed) = m.FinalizeWith(new()
        {
            OnAdd = (key, value) => hooks.Add($"add {key}={value.Data}"),
            OnChange = (key, old, value) => hooks.Add($"change {key}={old.Data}->{value.Data}"),
            OnDelete = (key, _) => hooks.Add($"delete {key}"),
        });
        Assert.True(changed);
        Assert.Equal(["add d=d", "change a=a->changed", "delete b"], hooks.Order());
        Assert.Equal(["a=changed", "c=c", "d=d"], result!.Select(kv => kv.Key + "=" + kv.Value.Data).Order());
        Assert.Same(@base["c"], result!["c"]);
        Assert.Equal(["a", "b", "c"], @base.Values.Select(v => v.Data));
    }

    [Fact]
    public void MapChangesCopies()
    {
        var @base = new Dictionary<string, TestValue> { ["a"] = new("a"), ["b"] = new("b"), ["c"] = new("c") };
        var m = new Dirty.Map<string, TestValue>(@base);
        Assert.False(m.Get("a").entry!.ChangeIf(v => v.Data == "x", v => v.Data = "y"));
        Assert.Equal((@base, false), m.Finalize());

        // An entry may change, and add others, while it is visited.
        m.Range(entry =>
        {
            if (entry.Key() == "a")
            {
                entry.Change(v => v.Data = "changed");
                m.Add("d", new("d"));
            }
            return true;
        });
        m.Change("a", v => v.Data += "!");
        m.Delete("b");
        Assert.False(m.TryDelete("b"));
        Assert.False(m.Get("b").ok);
        m.Get("c").entry!.Replace(new("replaced"));
        int visits = 0;
        m.Range(_ => ++visits < 2);
        Assert.Equal(2, visits);

        var (result, changed) = m.Finalize();
        Assert.True(changed);
        Assert.Equal(["a=changed!", "c=replaced", "d=d"], result!.Select(kv => kv.Key + "=" + kv.Value.Data).Order());
        Assert.Equal(["a", "b", "c"], @base.Values.Select(v => v.Data));

        m.Clear();
        Assert.False(m.Get("a").ok);
    }

    [Fact]
    public void MapBuilderBuildsOnlyIfChanged()
    {
        var @base = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 };
        Dirty.MapBuilder<string, int, string> create() => new(@base, i => i.ToString(), int.Parse);
        Assert.Same(@base, create().Build());

        var mb = create();
        mb.Set("c", "3");
        mb.Delete("a");
        Assert.Equal([false, true, true], [mb.Has("a"), mb.Has("b"), mb.Has("c")]);
        Assert.Equal(["b=2", "c=3"], mb.Build()!.Select(kv => $"{kv.Key}={kv.Value}").Order());

        mb.Clear();
        mb.Set("b", "4");
        Assert.Equal(["b=4"], mb.Build()!.Select(kv => $"{kv.Key}={kv.Value}"));
        Assert.Equal(2, @base.Count);
    }

    [Fact]
    public void BoxClonesOnce()
    {
        var original = new TestValue("a");
        var box = new Dirty.Box<TestValue>(original);
        Assert.Equal((original, false), box.Finalize());
        box.Change(v => v.Data = "b");
        var changed = box.Value();
        box.Change(v => v.Data = "c");
        Assert.Same(changed, box.Value());
        Assert.Equal("a", original.Data);
        box.Delete();
        Assert.Equal((null, true), box.Finalize());
        box.Set(original);
        Assert.Equal((original, true), box.Finalize());
    }

    [Fact]
    public void CloneMapIfNil()
    {
        var original = new Dirty.CloneableMap<string, int> { ["a"] = 1 };
        var clone = original.Clone();
        clone["a"] = 2;
        Assert.Equal(1, original["a"]);
        var none = new List<int>();
        Assert.Empty(Dirty.DirtyUtil.CloneMapIfNil(none, null, _ => (Dictionary<string, int>?)null));
        Dictionary<string, int> copy = Dirty.DirtyUtil.CloneMapIfNil(none, [1], l => l == none ? null : original);
        Assert.Equal(original, copy);
        Assert.NotSame(original, copy);
        Assert.Same(original, Dirty.DirtyUtil.CloneMapIfNil(none, null, _ => (Dictionary<string, int>?)original));
    }
}
