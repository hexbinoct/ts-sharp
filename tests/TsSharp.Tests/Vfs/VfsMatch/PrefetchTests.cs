// Ported from TypeScript v7.1.2: tsc/internal/vfs/vfsmatch/prefetch_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using TsSharp.Vfs.WrapVfs;
using Xunit;
using static TsSharp.Vfs.VfsMatch.VfsMatchUtil;

namespace TsSharp.Tests.Vfs.VfsMatchTests;

// countingFS counts directory reads per path. When symlinks is non-nil, entries
// report which child directories are symlinks, like the OS file system does;
// otherwise Symlinks is nil and callers must use Realpath.
internal sealed class CountingFS
{
    internal readonly IFS FS;
    private readonly Lock _mu = new();
    private readonly Dictionary<string, int> _reads = [];
    private readonly Dictionary<string, bool>? _symlinks;

    internal CountingFS(Dictionary<string, object> files, bool reportSymlinks)
    {
        if (reportSymlinks)
        {
            _symlinks = [];
        }
        IFS b = VfsTestUtil.FromMap(ToMapFiles(files, _symlinks), CaseSensitivity.CaseSensitive);
        FS = WrapVfsUtil.Wrap(b, new Replacements
        {
            GetAccessibleEntries = path =>
            {
                lock (_mu)
                {
                    _reads[path.AsString()] = _reads.GetValueOrDefault(path.AsString()) + 1;
                }
                Entries entries = b.GetAccessibleEntries(path);
                entries.Symlinks = null;
                if (_symlinks is not null)
                {
                    entries.Symlinks = [];
                    foreach (string name in entries.Directories)
                    {
                        if (_symlinks.GetValueOrDefault(TsPathUtil.CombinePaths(path.AsString(), name)))
                        {
                            entries.Symlinks.Add(name);
                        }
                    }
                }
                return entries;
            },
        });
    }

    private static Dictionary<string, object> ToMapFiles(Dictionary<string, object> files, Dictionary<string, bool>? symlinks)
    {
        Dictionary<string, object> result = new(files.Count);
        foreach ((string path, object file) in files)
        {
            if (file is SymlinkMarker link)
            {
                result[path] = MapFS.Symlink(link.Target);
                if (symlinks is not null)
                {
                    symlinks[path] = true;
                }
                continue;
            }
            result[path] = file;
        }
        return result;
    }

    internal Dictionary<string, int> ReadCounts()
    {
        lock (_mu)
        {
            return new Dictionary<string, int>(_reads);
        }
    }
}

// symlinkMarker declares a directory symlink in a test file map.
internal sealed record SymlinkMarker(string Target);

public class TestPrefetchMatchesSerialWalk
{
    private sealed record Case(
        string Name,
        Dictionary<string, object> Files,
        string[] Includes,
        int Depth,
        // reads are the expected directory reads with the prefetch enabled; each
        // directory spelling must be read at most once.
        Dictionary<string, int> Reads,
        // prefetchOnly lists entries of reads that the serial walk alone does not read.
        string[]? PrefetchOnly = null,
        string[]? Excludes = null,
        // path defaults to /root.
        string Path = "/root");

    private static readonly Case[] s_cases =
    [
        new("symlink cycle",
            new()
            {
                ["/root/file.ts"] = "",
                ["/root/a/file.ts"] = "",
                ["/root/a/b"] = new SymlinkMarker("/root/a"),
            },
            Includes: ["**/*"],
            Depth: UnlimitedDepth,
            Reads: new() { ["/root"] = 1, ["/root/a"] = 1 }),
        // The walk reaches z through the alias a first, so it reads a's subtree
        // itself and skips z. The prefetch does not follow symlinks and has read
        // z's subtree under its real spelling; no spelling is read twice.
        new("alias sorts before target",
            new()
            {
                ["/root/a"] = new SymlinkMarker("/root/z"),
                ["/root/z/f.ts"] = "",
                ["/root/z/sub/g.ts"] = "",
                ["/root/z/sub/x/h.ts"] = "",
            },
            Includes: ["**/*"],
            Depth: UnlimitedDepth,
            Reads: new()
            {
                ["/root"] = 1,
                ["/root/a"] = 1, ["/root/a/sub"] = 1, ["/root/a/sub/x"] = 1,
                ["/root/z"] = 1, ["/root/z/sub"] = 1, ["/root/z/sub/x"] = 1,
            },
            PrefetchOnly: ["/root/z", "/root/z/sub", "/root/z/sub/x"]),
        new("alias sorts after target",
            new()
            {
                ["/root/a/f.ts"] = "",
                ["/root/a/sub/g.ts"] = "",
                ["/root/b"] = new SymlinkMarker("/root/a"),
            },
            Includes: ["**/*"],
            Depth: UnlimitedDepth,
            Reads: new() { ["/root"] = 1, ["/root/a"] = 1, ["/root/a/sub"] = 1 }),
        new("depth, excludes, and multiple base paths",
            new()
            {
                ["/root/src/a/b/c/deep.ts"] = "",
                ["/root/src/a/shallow.ts"] = "",
                ["/root/src/skip/x.ts"] = "",
                ["/root/src/node_modules/m.ts"] = "",
                ["/other/lib/l.ts"] = "",
                ["/other/lib/inner/i.ts"] = "",
            },
            Includes: ["src/**/*", "../other/lib/**/*"],
            Excludes: ["src/skip"],
            Depth: 3,
            Reads: new()
            {
                ["/root"] = 1, ["/root/src"] = 1, ["/root/src/a"] = 1, ["/root/src/skip"] = 1,
                ["/other/lib"] = 1, ["/other/lib/inner"] = 1,
            }),
        // The base path /root/src is also below the include base path /root.
        new("include in ancestor directory",
            new()
            {
                ["/root/top.ts"] = "",
                ["/root/src/a/f.ts"] = "",
                ["/root/src/a/b/g.ts"] = "",
                ["/root/lib/sub/h.ts"] = "",
            },
            Path: "/root/src",
            Includes: ["../**/*"],
            Depth: UnlimitedDepth,
            Reads: new()
            {
                ["/root"] = 1, ["/root/lib"] = 1, ["/root/lib/sub"] = 1,
                ["/root/src"] = 1, ["/root/src/a"] = 1, ["/root/src/a/b"] = 1,
            }),
        // Base /root/src is read with the full depth even though base /root
        // reaches it with less remaining depth.
        new("include in ancestor directory with depth",
            new()
            {
                ["/root/src/a/f.ts"] = "",
                ["/root/src/a/b/g.ts"] = "",
                ["/root/src/a/b/c/h.ts"] = "",
            },
            Path: "/root/src",
            Includes: ["**/*", "../**/*"],
            Depth: 3,
            Reads: new()
            {
                ["/root"] = 1, ["/root/src"] = 1, ["/root/src/a"] = 1, ["/root/src/a/b"] = 1,
            }),
    ];

    public static TheoryData<string, bool> Cases()
    {
        TheoryData<string, bool> data = [];
        foreach (Case c in s_cases)
        {
            foreach (bool reportSymlinks in (bool[])[false, true])
            {
                data.Add(c.Name, reportSymlinks);
            }
        }
        return data;
    }

    private static void AssertSameCounts(Dictionary<string, int> expected, Dictionary<string, int> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        foreach ((string k, int v) in expected)
        {
            Assert.True(actual.TryGetValue(k, out int got), "missing read of " + k);
            Assert.True(v == got, $"read count of {k}: want {v}, got {got}");
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Run(string name, bool reportSymlinks)
    {
        Case tc = Array.Find(s_cases, c => c.Name == name)!;
        RootedDirectoryPath path = (RootedDirectoryPath)tc.Path;
        CountingFS serialFS = new(tc.Files, reportSymlinks);
        RootedFilePath[] expected = MatchFileNamesWithPrefetch<string>(path, [".ts"], tc.Excludes, tc.Includes, tc.Depth, serialFS.FS, 0);
        Dictionary<string, int> serialReads = new(tc.Reads);
        foreach (string p in tc.PrefetchOnly ?? [])
        {
            serialReads.Remove(p);
        }
        AssertSameCounts(serialReads, serialFS.ReadCounts());

        foreach (int workers in (int[])[1, 4])
        {
            CountingFS fs = new(tc.Files, reportSymlinks);
            RootedFilePath[] got = MatchFileNamesWithPrefetch<string>(path, [".ts"], tc.Excludes, tc.Includes, tc.Depth, fs.FS, workers);
            Assert.Equal(expected, got);
            AssertSameCounts(tc.Reads, fs.ReadCounts());
        }
    }
}

public class TestPrefetchBoundsConcurrency
{
    [Fact]
    public async Task Run()
    {
        const int width = 2000;
        const int workers = 4;

        Dictionary<string, string> files = [];
        for (int i = 0; i < width; i++)
        {
            files[$"/root/d{i}/f.ts"] = "";
        }
        IFS b = VfsTestUtil.FromMap(files, CaseSensitivity.CaseSensitive);

        using ManualResetEventSlim release = new(false);
        int inFlight = 0, maxInFlight = 0, blocked = 0;
        IFS host = WrapVfsUtil.Wrap(b, new Replacements
        {
            GetAccessibleEntries = path =>
            {
                int n = Interlocked.Increment(ref inFlight);
                while (true)
                {
                    int m = Volatile.Read(ref maxInFlight);
                    if (n <= m || Interlocked.CompareExchange(ref maxInFlight, n, m) == m)
                    {
                        break;
                    }
                }
                try
                {
                    if (path != (RootedDirectoryPath)"/root")
                    {
                        Interlocked.Increment(ref blocked);
                        release.Wait();
                    }
                    return b.GetAccessibleEntries(path);
                }
                finally
                {
                    Interlocked.Decrement(ref inFlight);
                }
            },
        });

        Task<RootedFilePath[]> done = Task.Factory.StartNew(
            () => MatchFileNamesWithPrefetch<string>((RootedDirectoryPath)"/root", [".ts"], null, ["**/*"], UnlimitedDepth, host, workers),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        // C#: Go relies on the test timeout; fail instead of spinning forever if the walk dies early.
        long deadline = Environment.TickCount64 + 30_000;
        while (Volatile.Read(ref blocked) < workers)
        {
            if (done.IsCompleted || Environment.TickCount64 > deadline)
            {
                release.Set();
                Assert.Fail("workers never blocked on the host");
            }
            Thread.Yield();
        }
        // All workers are blocked on the host; no other read may have started.
        Thread.Sleep(10);
        Assert.Equal(workers, Volatile.Read(ref inFlight));

        release.Set();
        RootedFilePath[] got = await done;
        Assert.Equal(width, got.Length);
        Assert.Equal(workers, Volatile.Read(ref maxInFlight));
    }
}

public class TestPrefetchRethrowsHostPanic
{
    [Fact]
    public void Run()
    {
        IFS b = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/root/a/f.ts"] = "",
            ["/root/b/g.ts"] = "",
        }, CaseSensitivity.CaseSensitive);
        int panicked = 0;
        IFS host = WrapVfsUtil.Wrap(b, new Replacements
        {
            GetAccessibleEntries = path =>
            {
                if (path == (RootedDirectoryPath)"/root/a" && Interlocked.CompareExchange(ref panicked, 1, 0) == 0)
                {
                    throw new InvalidOperationException("host failure");
                }
                return b.GetAccessibleEntries(path);
            },
        });

        // The host fails only once, so a walk that retried the directory after
        // swallowing the prefetch panic would succeed.
        InvalidOperationException recovered = Assert.Throws<InvalidOperationException>(
            () => MatchFileNamesWithPrefetch<string>((RootedDirectoryPath)"/root", [".ts"], null, ["**/*"], UnlimitedDepth, host, 4));
        Assert.Equal("host failure", recovered.Message);
    }
}
