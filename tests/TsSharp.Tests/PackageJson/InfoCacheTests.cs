// Ported from TypeScript v7.1.2: tsc/internal/packagejson/cache_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using TsSharp.PackageJsonParsing;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.PackageJson;

public class InfoCacheTests
{
    private static PackageDirectory InfoCacheDirectory(string name) =>
        PackageJsonUtil.NewPackageDirectory(TsPathUtil.RootedDirectoryPathFromAbsolute("/" + name), CaseSensitivity.CaseSensitive);

    private static InfoCacheEntry NewInfoCacheEntry(string name, bool exists)
    {
        var entry = new InfoCacheEntry { PackageDirectory = InfoCacheDirectory(name), DirectoryExists = exists };
        if (exists) entry.Contents = new PackageJsonParsing.PackageJson();
        return entry;
    }

    private static Dictionary<string, InfoCacheEntry> InfoCacheKeys(InfoCache cache)
    {
        var result = new Dictionary<string, InfoCacheEntry>();
        cache.Range((key, value) =>
        {
            result[key.AsString()] = value;
            return true;
        });
        return result;
    }

    private static void AssertMapsEqual(Dictionary<string, InfoCacheEntry> want, Dictionary<string, InfoCacheEntry> got)
    {
        Assert.Equal(want.Count, got.Count);
        foreach ((string key, InfoCacheEntry value) in want) Assert.Same(value, got[key]);
    }

    [Fact]
    public void TestInfoCacheCloneIsolation()
    {
        InfoCacheEntry a = NewInfoCacheEntry("a", true);
        InfoCacheEntry missing = NewInfoCacheEntry("missing", false);
        InfoCacheEntry b = NewInfoCacheEntry("b", true);
        InfoCacheEntry c = NewInfoCacheEntry("c", true);

        InfoCache gen1 = PackageJsonUtil.NewInfoCache(CaseSensitivity.CaseSensitive);
        Assert.Same(a, gen1.Set(a.PackageDirectory, a));
        Assert.Same(missing, gen1.Set(missing.PackageDirectory, missing));

        InfoCache gen2 = gen1.Clone();
        Assert.Same(b, gen2.Set(b.PackageDirectory, b));
        InfoCache gen3 = gen2.Clone();
        Assert.Same(c, gen1.Set(c.PackageDirectory, c));

        AssertMapsEqual(new() { ["/a"] = a, ["/missing"] = missing, ["/c"] = c }, InfoCacheKeys(gen1));
        AssertMapsEqual(new() { ["/a"] = a, ["/missing"] = missing, ["/b"] = b }, InfoCacheKeys(gen2));
        AssertMapsEqual(new() { ["/a"] = a, ["/missing"] = missing, ["/b"] = b }, InfoCacheKeys(gen3));

        Assert.Null(gen2.Get(c.PackageDirectory));
        Assert.Null(gen1.Get(b.PackageDirectory));

        // Negative entries are cached like any other entry.
        InfoCacheEntry? got = gen3.Get(missing.PackageDirectory);
        Assert.Same(missing, got);
        Assert.False(got.Exists());
    }

    [Fact]
    public void TestInfoCacheFirstWriterWins()
    {
        InfoCacheEntry first = NewInfoCacheEntry("a", true);
        InfoCacheEntry second = NewInfoCacheEntry("a", false);

        InfoCache cache = PackageJsonUtil.NewInfoCache(CaseSensitivity.CaseSensitive);
        Assert.Same(first, cache.Set(first.PackageDirectory, first));
        Assert.Same(first, cache.Set(second.PackageDirectory, second)); // overlay entry must win

        InfoCache clone = cache.Clone();
        Assert.Same(first, clone.Set(second.PackageDirectory, second)); // base entry must win
        Assert.Same(first, clone.Get(second.PackageDirectory));
    }

    [Fact]
    public void TestInfoCacheRangeStopsEarly()
    {
        InfoCache cache = PackageJsonUtil.NewInfoCache(CaseSensitivity.CaseSensitive);
        foreach (string name in new[] { "a", "b" })
        {
            InfoCacheEntry entry = NewInfoCacheEntry(name, true);
            cache.Set(entry.PackageDirectory, entry);
        }
        cache = cache.Clone();
        foreach (string name in new[] { "c", "d" })
        {
            InfoCacheEntry entry = NewInfoCacheEntry(name, true);
            cache.Set(entry.PackageDirectory, entry);
        }

        for (int stopAfter = 1; stopAfter <= 4; stopAfter++)
        {
            int visited = 0;
            cache.Range((_, _) =>
            {
                visited++;
                return visited < stopAfter;
            });
            Assert.Equal(stopAfter, visited);
        }
    }

    [Fact]
    public async Task TestInfoCacheConcurrentUse()
    {
        const int writers = 8;
        const int keys = 200;

        InfoCache @base = PackageJsonUtil.NewInfoCache(CaseSensitivity.CaseSensitive);
        for (int i = 0; i < keys / 2; i++)
        {
            InfoCacheEntry entry = NewInfoCacheEntry("k" + i, true);
            @base.Set(entry.PackageDirectory, entry);
        }
        InfoCache cache = @base.Clone();

        var winners = new InfoCacheEntry[writers][];
        var clones = new ConcurrentDictionary<string, InfoCache>();
        var tasks = new Task[writers];
        for (int w = 0; w < writers; w++)
        {
            int writer = w;
            winners[writer] = new InfoCacheEntry[keys];
            tasks[writer] = Task.Run(() =>
            {
                for (int i = 0; i < keys; i++)
                {
                    InfoCacheEntry entry = NewInfoCacheEntry("k" + i, writer % 2 == 0);
                    winners[writer][i] = cache.Set(entry.PackageDirectory, entry);
                    Assert.Same(winners[writer][i], cache.Get(entry.PackageDirectory));
                    if (i % 50 == 0) clones[writer + "-" + i] = cache.Clone();
                }
            }, TestContext.Current.CancellationToken);
        }
        await Task.WhenAll(tasks);

        InfoCache final = cache.Clone();
        for (int i = 0; i < keys; i++)
        {
            PackageDirectory directory = InfoCacheDirectory("k" + i);
            InfoCacheEntry? winner = final.Get(directory);
            Assert.NotNull(winner);
            for (int w = 0; w < writers; w++) Assert.Same(winner, winners[w][i]);
            if (i < keys / 2) Assert.Same(@base.Get(directory), winner);
        }
        // Every snapshot taken during the writes agrees with the final winners.
        foreach (InfoCache snapshot in clones.Values)
        {
            snapshot.Range((key, entry) =>
            {
                Assert.Same(final.Get(entry.PackageDirectory), entry);
                return true;
            });
        }
    }
}
