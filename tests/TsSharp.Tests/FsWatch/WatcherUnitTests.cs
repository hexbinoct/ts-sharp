// Ported from TypeScript v7.1.2: tsc/internal/fswatch/watcher_test.go (the tests that exercise internal types
// directly: path comparison, consolidation, callbacks, watcherBase / dirWatchError, backend selection).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using TsSharp.Core;
using TsSharp.FsWatch;
using Xunit;
using static TsSharp.Tests.FsWatch.FsWatchTestUtil;

namespace TsSharp.Tests.FsWatch;

public sealed class WatcherUnitTests
{
    [Fact]
    public void TestPathComparer() => run(t =>
    {
        var tests = new (string root, string path, string suffix, bool exact, bool ignoreCase)[]
        {
            ("/root", "/root", "", true, true),
            ("/root", "/root/file.ts", "/file.ts", true, true),
            ("/root", "/ROOT", "", false, true),
            ("/root", "/ROOT/File.ts", "/File.ts", false, true),
            ("/root", "/ROOT/Nested/File.ts", "/Nested/File.ts", false, true),
            ("/root", "/ROOT2/File.ts", "", false, false),
            ("/root", "/roo", "", false, false),
            ("/root/sub", "/ROOT", "", false, false),
            ("/root", "/other/File.ts", "", false, false),
            ("/root", "/ROOTish/File.ts", "", false, false),
            ("/root/sub", "/ROOT/SUB", "", false, true),
            ("/root/sub", "/ROOT/su", "", false, false),
            ("/root/[", "/ROOT/{/File.ts", "", false, false),
            ("/root/@", "/ROOT/`/File.ts", "", false, false),
            ("/", "/File.ts", "File.ts", true, true),
            ("/", "/", "", true, true),
            ("", "", "", false, false),
            ("", "/File.ts", "", false, false),
            ("/caf\u00e9", "/CAF\u00c9/File.ts", "/File.ts", false, true),
            ("/s", "/\u017f/File.ts", "/File.ts", false, true),
            ("/\u017f", "/S/File.ts", "/File.ts", false, true),
            ("/s/sub", "/\u017f/SUB/File.ts", "/File.ts", false, true),
            ("/\u017f/sub", "/S/SUB/File.ts", "/File.ts", false, true),
            ("/s", "/\u017foo/File.ts", "", false, false),
            ("/k", "/\u212a/File.ts", "/File.ts", false, true),
            ("/\u03c3", "/\u03c2/File.ts", "/File.ts", false, true),
            ("/\u00e9", "/\u00c8/File.ts", "", false, false),
            ("/\u00df", "/SS/File.ts", "/File.ts", false, FsWatchUtil.nativePathFolding),
            ("/root/s", "/ROOT/\u017f/File.ts", "/File.ts", false, true),
            ("/root/\u017f", "/ROOT/S", "", false, true),
        };
        foreach (var tt in tests)
        {
            foreach (bool ignoreCase in new[] { false, true })
            {
                var comparer = new pathComparer(ignoreCase);
                bool want = ignoreCase ? tt.ignoreCase : tt.exact;
                var (suffix, ok) = comparer.suffix(tt.root, tt.path);
                if (ok != want || (ok && suffix != tt.suffix))
                {
                    t.Error($"suffix({tt.root}, {tt.path}), ignoreCase={ignoreCase}: got ({suffix}, {ok}), want ({tt.suffix}, {want})");
                }
                if (comparer.contains(tt.root, tt.path) != want)
                {
                    t.Error($"contains({tt.root}, {tt.path}), ignoreCase={ignoreCase}: want {want}");
                }
                foreach (string to in new[] { "/display", "/" })
                {
                    var (rebased, rok) = comparer.rebase(tt.path, tt.root, to);
                    if (rok != want || (rok && rebased != FsWatchUtil.joinPathSuffix(to, tt.suffix)))
                    {
                        t.Error($"rebase({tt.path}, {tt.root}, {to}), ignoreCase={ignoreCase}: got ({rebased}, {rok})");
                    }
                }
            }
        }
    });

    [Fact]
    public void TestPathComparerUnicodeAlignment() => run(t =>
    {
        // DIVERGENCE: Go's table also has the invalid UTF-8 bytes "\xff", "\xfe" and "\xc3", which a .NET string
        // cannot hold (paths are UTF-16 here); the valid entries are kept.
        string[] parts = ["s", "S", "\u017f", "k", "K", "\u212a", "\u03c3", "\u03c2", "\u00e9", "\u00c9", "\u00c8", "\U00010400", "\U00010428"];
        var comparer = new pathComparer(true);
        for (int padding = 0; padding < 16; padding++)
        {
            string prefix = "/" + new string('a', padding);
            foreach (string a in parts)
            {
                foreach (string b in parts)
                {
                    foreach (string child in new[] { "", "/child" })
                    {
                        string root = prefix + a + child;
                        string path = prefix + b + child.ToUpperInvariant() + "/File.ts";
                        bool want = StringUtil.EqualFold(a, b);
                        var (suffix, ok) = comparer.suffix(root, path);
                        if (ok != want || (ok && suffix != "/File.ts"))
                        {
                            t.Fatal($"suffix({root}, {path}): got ({suffix}, {ok}), want match={want}");
                        }
                    }
                }
            }
        }
    });

    [Fact]
    public void TestFileCallbackCaseSensitivity() => run(t =>
    {
        foreach (bool ignoreCase in new[] { false, true })
        {
            var got = new List<Event>();
            var dw = newDirectWatcher(t, "/root");
            dw.setComparer(new pathComparer(ignoreCase));
            dw.addCallback("/root", "/root", false, (events, err) => got.AddRange(events), null, "/root/file.ts");
            dw.events.update("/root/FILE.ts");
            dw.events.update("/root/other.ts");
            dw.triggerCallbacks();
            if (ignoreCase)
            {
                if (got.Count != 1 || got[0].Path != "/root/file.ts")
                {
                    t.Fatal("case-insensitive callback: got " + fmt(toWantEvents(got)));
                }
            }
            else if (got.Count != 0)
            {
                t.Fatal("case-sensitive callback: got " + fmt(toWantEvents(got)));
            }
        }
    });

    [Fact]
    public void TestPathComparerExactKeys() => run(t =>
    {
        var c = new PathComparer();
        // DIVERGENCE: Go's "/bad\xff.ts" (invalid UTF-8) has no .NET string form.
        foreach (string path in new[] { "/A/File.ts", "/straße/İ.ts", "/cafe\u0301.ts" })
        {
            string got = c.Key(path);
            if (got != path)
            {
                t.Fatal($"Key({path}) = {got}");
            }
        }
        if (c.Rebase("/A/file.ts", "/a", "/target").ok)
        {
            t.Fatal("zero comparer must use exact matching");
        }
        var (rebased, ok) = c.Rebase("/a/file.ts", "/a", "/target");
        if (!ok || rebased != "/target/file.ts")
        {
            t.Fatal($"Rebase = {rebased}, {ok}");
        }
    });

    /// <summary>Go: <c>countingWatcherImpl</c>.</summary>
    private sealed class countingWatcherImpl : watcherBase
    {
        internal readonly List<dirWatch> subscribed = [];
        internal readonly List<dirWatch> closed = [];

        public override Exception start()
        {
            notifyStarted();
            return null;
        }

        public override Exception subscribe(dirWatch w)
        {
            subscribed.Add(w);
            return null;
        }

        public override Exception closeWatch(dirWatch w)
        {
            closed.Add(w);
            return null;
        }
    }

    [Fact]
    public void TestFastRecursiveWatcherConsolidatesSiblingDirectories() => run(t =>
    {
        string root = t.TempDir();
        string parent = Path.Combine(root, "node_modules", ".bun");
        Directory.CreateDirectory(parent);

        countingWatcherImpl impl = null;
        var watcherImpl = new fsWatcher("fsevents")
        {
            factory = () => impl = new countingWatcherImpl(),
        };

        var subs = new List<Watch>();
        for (int i = 0; i < fsWatcher.recursiveConsolidateThreshold + 2; i++)
        {
            string dir = Path.Combine(parent, "pkg" + i);
            Directory.CreateDirectory(dir);
            var (sub, err) = watcherImpl.WatchDirectory(dir, (_, _) => { });
            if (err != null)
            {
                t.Fatal(err.Message);
            }
            subs.Add(sub);
        }
        t.Cleanup(() =>
        {
            foreach (var sub in subs)
            {
                sub.Close();
            }
        });

        int got = impl.subscribed.Count;
        if (got != fsWatcher.recursiveConsolidateThreshold)
        {
            t.Fatal($"expected {fsWatcher.recursiveConsolidateThreshold} subscriptions after consolidation, got {got}");
        }
        var consolidated = impl.subscribed[^1];
        if (consolidated.dir != parent || !consolidated.recursive)
        {
            t.Fatal($"expected consolidated recursive watch on {parent}, got dir={consolidated.dir} recursive={consolidated.recursive}");
        }

        bool hasPkgWatch;
        lock (watcherImpl.mu)
        {
            hasPkgWatch = watcherImpl.dirWatches.ContainsKey(fsWatcher.keyForDirWatch(Path.Combine(parent, "pkg11"), false));
        }
        if (hasPkgWatch)
        {
            t.Fatal("expected later package watch to reuse consolidated parent instead of creating its own stream");
        }
    });

    [Fact]
    public void TestFastRecursiveWatcherDoesNotConsolidateSymlinkOutsideRoot() => run(t =>
    {
        string root = t.TempDir();
        string parent = Path.Combine(root, "node_modules", ".bun");
        Directory.CreateDirectory(parent);

        countingWatcherImpl impl = null;
        var watcherImpl = new fsWatcher("fsevents")
        {
            factory = () => impl = new countingWatcherImpl(),
        };

        var subs = new List<Watch>();
        for (int i = 0; i < fsWatcher.recursiveConsolidateThreshold; i++)
        {
            string dir = Path.Combine(parent, "pkg" + i);
            Directory.CreateDirectory(dir);
            var (s, err) = watcherImpl.WatchDirectory(dir, (_, _) => { });
            if (err != null)
            {
                t.Fatal(err.Message);
            }
            subs.Add(s);
        }
        t.Cleanup(() =>
        {
            foreach (var s in subs)
            {
                s.Close();
            }
        });

        var consolidated = impl.subscribed[^1];
        if (consolidated.dir != parent || !consolidated.recursive)
        {
            t.Fatal($"expected consolidated recursive watch on {parent}, got dir={consolidated.dir} recursive={consolidated.recursive}");
        }

        string target = Path.Combine(root, "outside");
        Directory.CreateDirectory(target);
        string link = Path.Combine(parent, "linked");
        makeDirSymlink(t, target, link);

        var (sub, serr) = watcherImpl.WatchDirectory(link, (_, _) => { });
        if (serr != null)
        {
            t.Fatal(serr.Message);
        }
        t.Cleanup(() => sub.Close());

        var watch = (watchHandle)sub;
        if (watch.dw == consolidated)
        {
            t.Fatal("symlink outside consolidated physical root should keep its own watch");
        }
        if (watch.dw.dir != link || watch.dw.physicalDir != FsWatchUtil.physicalDirFor(link))
        {
            t.Fatal($"expected watch on symlink root {link} ({FsWatchUtil.physicalDirFor(link)}), got {watch.dw.dir} ({watch.dw.physicalDir})");
        }
    });

    [Fact]
    public void TestConsolidatedSymlinkChildMapsSharedLogicalPath() => run(t =>
    {
        string root = t.TempDir();
        string physicalParent = Path.Combine(root, "physical-parent");
        Directory.CreateDirectory(Path.Combine(physicalParent, "target"));
        string logicalParent = Path.Combine(root, "logical-parent");
        makeDirSymlink(t, physicalParent, logicalParent);
        string link = Path.Combine(logicalParent, "link");
        makeDirSymlink(t, Path.Combine(physicalParent, "target"), link);

        var cb = new callbackEntry
        {
            dir = link,
            physicalDir = FsWatchUtil.physicalDirFor(link),
            watchDir = logicalParent,
            watchPhysicalDir = FsWatchUtil.physicalDirFor(logicalParent),
            physicalComparison = new comparisonPath(),
        };
        var ev = new Event { Kind = EventKind.EventUpdate, Path = Path.Combine(logicalParent, "target", "file.ts") };
        var got = cb.mapEvent(ev);
        string want = Path.Combine(link, "file.ts");
        if (got.Path != want)
        {
            t.Fatal($"mapEvent path = {got.Path}, want {want}");
        }
    });

    [Fact]
    public void TestConsolidatedSymlinkChildTerminatesFromSharedLogicalPath() => run(t =>
    {
        string root = t.TempDir();
        string physicalParent = Path.Combine(root, "physical-parent");
        Directory.CreateDirectory(Path.Combine(physicalParent, "target"));
        string logicalParent = Path.Combine(root, "logical-parent");
        makeDirSymlink(t, physicalParent, logicalParent);
        string link = Path.Combine(logicalParent, "link");
        makeDirSymlink(t, Path.Combine(physicalParent, "target"), link);

        var dw = newDirectWatcher(t, logicalParent);
        dw.physicalDir = FsWatchUtil.physicalDirFor(logicalParent);
        var (id, _) = dw.watch(link, FsWatchUtil.physicalDirFor(link), true, (_, _) => { }, null);
        var err = GoErrors.New("terminated");
        if (!dw.terminateCallbacksForDeletedRoot(Path.Combine(logicalParent, "target"), 1, err))
        {
            t.Fatal("expected symlink child callback to terminate");
        }
        lock (dw.mu)
        {
            foreach (var cb in dw.callbacks)
            {
                if (cb.id == id && !GoErrors.Is(cb.terminal, err))
                {
                    t.Fatal($"terminal error = {cb.terminal?.Message}, want {err.Message}");
                }
            }
        }
    });

    [Fact]
    public void TestConsolidatedChildWatchFiltersAgainstRequestedDir() => run(t =>
    {
        string parent = Path.Combine(t.TempDir(), "parent");
        string child = Path.Combine(parent, "child");
        string sibling = Path.Combine(parent, "sibling");
        var dw = newDirectWatcher(t, parent);

        var got = new List<Event>();
        dw.watch(child, child, false, (events, err) =>
        {
            if (err != null)
            {
                t.Fatal(err.Message);
            }
            got.AddRange(events);
        }, null);
        dw.events.updateWatchRootAt(child, 1);
        dw.events.update(Path.Combine(child, "file.ts"));
        dw.events.update(Path.Combine(child, "nested", "file.ts"));
        dw.events.update(Path.Combine(sibling, "file.ts"));
        dw.triggerCallbacks();

        var w = want((EventKind.EventUpdate, child), (EventKind.EventUpdate, Path.Combine(child, "file.ts")));
        // Go sorts both sides and compares them in full (no path filtering).
        var gotW = toWantEvents(got);
        gotW.Sort((a, b) => a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : string.CompareOrdinal(a.Path, b.Path));
        w.Sort((a, b) => a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : string.CompareOrdinal(a.Path, b.Path));
        if (!System.Linq.Enumerable.SequenceEqual(gotW, w))
        {
            t.Fatal("event mismatch\nwant: " + fmt(w) + "\n got: " + fmt(gotW));
        }
    });

    [Fact]
    public void TestConsolidatedChildWatchIgnoresEventsBeforeSubscribe() => run(t =>
    {
        string parent = Path.Combine(t.TempDir(), "parent");
        string child = Path.Combine(parent, "child");
        var dw = newDirectWatcher(t, parent);

        dw.events.update(child);
        var got = new List<Event>();
        dw.watch(child, child, true, (events, err) =>
        {
            if (err != null)
            {
                t.Fatal(err.Message);
            }
            got.AddRange(events);
        }, null);
        dw.events.remove(child);
        dw.triggerCallbacks();

        assertEventSequence(t, got, want((EventKind.EventDelete, child)));
    });

    [Fact]
    public void TestRecursiveWatchWithIgnoreDoesNotFilterByLogicalRoot() => run(t =>
    {
        string dir = Path.Combine(t.TempDir(), "root");
        var dw = newDirectWatcher(t, dir);

        var got = new List<Event>();
        string outsidePath = Path.Combine(t.TempDir(), "outside", "pkg", "index.ts");
        dw.watch(dir, dir, true, (events, err) =>
        {
            if (err != null)
            {
                t.Fatal(err.Message);
            }
            got.AddRange(events);
        }, _ => false);
        dw.events.update(outsidePath);
        dw.triggerCallbacks();

        assertEventSequence(t, got, want((EventKind.EventUpdate, outsidePath)));
    });

    /// <summary>Go: <c>failingBackend</c>.</summary>
    private sealed class failingBackend(Exception err) : watcherBase
    {
        public override Exception start() => err;

        public override Exception subscribe(dirWatch w) => null;

        public override Exception closeWatch(dirWatch w) => null;
    }

    [Fact]
    public void TestBackendRunReturnsStartError()
    {
        var want = GoErrors.New("startup failed");
        var b = new failingBackend(want);
        var err = b.run();
        Assert.True(GoErrors.Is(err, want), $"run() error = {err?.Message}, want {want.Message}");
    }

    [Fact]
    public void TestDirWatchErrorImplementsError()
    {
        Exception err = new dirWatchError(GoErrors.New("boom"), null);
        Assert.Equal("boom", err.Message);
    }

    [Fact]
    public void TestFileCallbackForwardsErrAlongsideEvents() => run(t =>
    {
        string target = "/abs/dir/target.txt";
        string other = "/abs/dir/sibling.txt";
        var overflow = GoErrors.New("overflow");

        var got = new List<(List<Event> events, Exception err)>();
        var dw = newDirectWatcher(t, "/abs/dir");
        dw.addCallback("/abs/dir", "/abs/dir", false, (events, err) => got.Add((events, err)), null, target);
        void cb(List<Event> events, Exception err)
        {
            foreach (var e in events ?? [])
            {
                if (e.Kind == EventKind.EventDelete)
                {
                    dw.events.remove(e.Path);
                }
                else
                {
                    dw.events.update(e.Path);
                }
            }
            if (err != null)
            {
                dw.events.setError(err);
            }
            dw.triggerCallbacks();
        }

        // Plain events: only target events pass through, sibling dropped.
        cb([new Event { Kind = EventKind.EventUpdate, Path = target }, new Event { Kind = EventKind.EventUpdate, Path = other }], null);
        if (got.Count != 1 || got[0].events.Count != 1 || got[0].events[0].Path != target || got[0].err != null)
        {
            t.Fatal("plain delivery: got " + got.Count);
        }

        // Err only, no matching events: still forwarded with empty slice.
        got.Clear();
        cb([new Event { Kind = EventKind.EventUpdate, Path = other }], overflow);
        if (got.Count != 1 || (got[0].events?.Count ?? 0) != 0 || !GoErrors.Is(got[0].err, overflow))
        {
            t.Fatal("err-only delivery: got " + got.Count);
        }

        // Err with matching events: deliver both the filtered events and err.
        got.Clear();
        cb([new Event { Kind = EventKind.EventDelete, Path = target }, new Event { Kind = EventKind.EventUpdate, Path = other }], overflow);
        if (got.Count != 1 || got[0].events.Count != 1 || got[0].events[0].Path != target ||
            got[0].events[0].Kind != EventKind.EventDelete || !GoErrors.Is(got[0].err, overflow))
        {
            t.Fatal("combined delivery: got " + got.Count);
        }

        // No events, no err: callback not invoked at all.
        got.Clear();
        cb(null, null);
        if (got.Count != 0)
        {
            t.Fatal("no-op delivery: got " + got.Count);
        }
    });

    [Fact]
    public void TestDefaultBackendMatchesPlatform()
    {
        var d = FsWatchUtil.Default();
        string wantName;
        if (OperatingSystem.IsAndroid())
        {
            wantName = "inotify";
        }
        else if (OperatingSystem.IsLinux())
        {
            wantName = FsWatchUtil.Fanotify().Available() ? "fanotify" : "inotify";
        }
        else if (OperatingSystem.IsMacOS())
        {
            wantName = "fsevents";
        }
        else if (OperatingSystem.IsWindows())
        {
            wantName = "windows";
        }
        else if (OperatingSystem.IsFreeBSD() || fsWatcher.isOtherBSD())
        {
            wantName = "kqueue";
        }
        else
        {
            Assert.Skip("no expected default watcher for this OS");
            return;
        }
        Assert.True(d.Available(), "Default() should be available");
        Assert.Equal(wantName, d.Name());
    }

    [Fact]
    public void TestUnavailableBackendReturnsError() => run(t =>
    {
        // Pick a watcher that is definitely unavailable on the current OS.
        Watcher unavailable = null;
        foreach (var w in FsWatchUtil.AllWatchers())
        {
            if (!w.Available())
            {
                unavailable = w;
                break;
            }
        }
        if (unavailable == null)
        {
            t.Skip("all watchers are available on this platform");
        }
        string dir = newTmpDir(t);
        var (_, err) = unavailable.WatchDirectory(dir, (_, _) => { });
        if (!GoErrors.Is(err, FsWatchUtil.ErrUnavailable))
        {
            t.Fatal($"expected ErrUnavailable from {unavailable.Name()}, got {err?.Message}");
        }
    });
}
