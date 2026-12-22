// Ported from TypeScript v7.1.2: tsc/internal/fswatch/eventlist_test.go and a subset of watcher_test.go (path helpers,
// and the live WatchFile / WatchDirectory tests, run against the host's default backend).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TsSharp.Core;
using TsSharp.FsWatch;
using Xunit;

namespace TsSharp.Tests.FsWatch;

public sealed class EventListTests
{
    [Fact]
    public void TestEventListCreateThenDelete()
    {
        var el = new eventList();
        el.create("a");
        el.remove("a");
        Assert.Equal(1, el.size());
        Assert.Empty(el.getEvents());
    }

    [Fact]
    public void TestEventListDeleteThenCreate()
    {
        var el = new eventList();
        el.remove("a");
        el.create("a");
        var got = el.getEvents();
        Assert.Single(got);
        // "Assume update event when rapidly removed and created".
        Assert.Equal(EventKind.EventUpdate, got[0].Kind);
    }

    [Fact]
    public void TestEventListCreateDeleteCreate()
    {
        var el = new eventList();
        el.create("a");
        el.remove("a");
        el.create("a");
        var got = el.getEvents();
        Assert.Single(got);
        Assert.Equal(EventKind.EventUpdate, got[0].Kind);
    }

    [Fact]
    public void TestEventListErrorIsLatchedAndCleared()
    {
        var el = new eventList();
        Assert.False(el.hasError());
        Assert.Null(el.getError());
        el.setError(GoErrors.New("first"));
        el.setError(GoErrors.New("second")); // only first wins
        Assert.True(el.hasError());
        Assert.Equal("first", el.getError().Message);
        el.drain();
        Assert.False(el.hasError());
        Assert.Null(el.getError());
    }

    [Fact]
    public void TestEventListDrainIsAtomic()
    {
        var el = new eventList();
        el.create("a");
        el.update("b");
        el.setError(GoErrors.New("oops"));

        var (events, err) = el.drain();
        Assert.NotNull(err);
        Assert.Equal(2, events.Count);

        var (events2, err2) = el.drain();
        Assert.Null(err2);
        Assert.Empty(events2);
    }

    [Fact]
    public void TestEventListDrainReturnsErrorWithEvents()
    {
        var el = new eventList();
        el.create("file.txt");
        el.setError(GoErrors.New("overflow"));

        var (events, err) = el.drain();
        Assert.NotNull(err);
        Assert.Single(events);
    }

    [Fact]
    public void TestEventListDrainForSequences()
    {
        var el = new eventList();
        el.create("file.txt");
        ulong startAfterCreate = el.sequence();
        el.remove("file.txt");

        var (eventsByCallback, err) = el.drainForSequences([0, startAfterCreate]);
        Assert.Null(err);
        Assert.Empty(eventsByCallback[0]);
        Assert.Single(eventsByCallback[1]);
        Assert.Equal(EventKind.EventDelete, eventsByCallback[1][0].Kind);
        Assert.Equal("file.txt", eventsByCallback[1][0].Path);
    }
}

public sealed class FsWatchPathTests
{
    private static string root()
    {
        string volume = OperatingSystem.IsWindows() ? Path.GetPathRoot(Path.GetTempPath())!.TrimEnd('\\') : "";
        return volume + Path.DirectorySeparatorChar;
    }

    private static string join(params string[] parts) => Path.Combine(parts);

    [Fact]
    public void TestRebasePath()
    {
        string r = root();
        string from = join(r, "from");
        string to = join(r, "to");
        Assert.Equal(to, FsWatchUtil.rebasePath(from, from, to)); // exact root
        Assert.Equal(join(to, "child"), FsWatchUtil.rebasePath(join(from, "child"), from, to)); // child
        Assert.Equal(join(r, "from-sibling", "child"), FsWatchUtil.rebasePath(join(r, "from-sibling", "child"), from, to)); // sibling
        Assert.Equal(join(to, "child"), FsWatchUtil.rebasePath(join(r, "child"), r, to)); // from root
        Assert.Equal(join(r, "child"), FsWatchUtil.rebasePath(join(from, "child"), from, r)); // to root
    }

    [Fact]
    public void TestIsInDirectoryOrSelf()
    {
        string r = root();
        string parent = join(r, "parent");
        string child = join(parent, "child");
        string nested = join(child, "nested");
        string siblingPrefix = join(r, "parent-sibling");
        Assert.True(FsWatchUtil.isInDirectoryOrSelf(parent, parent));
        Assert.True(FsWatchUtil.isInDirectoryOrSelf(parent, child));
        Assert.True(FsWatchUtil.isInDirectoryOrSelf(parent, nested));
        Assert.False(FsWatchUtil.isInDirectoryOrSelf(parent, siblingPrefix));
        Assert.True(FsWatchUtil.isInDirectoryOrSelf(r, r));
        Assert.True(FsWatchUtil.isInDirectoryOrSelf(r, join(r, "child")));
        Assert.False(FsWatchUtil.isInDirectoryOrSelf("", child));
    }

    [Fact]
    public void TestPathSuffixASCII()
    {
        Assert.Equal(("/b", true, false), FsWatchUtil.pathSuffixASCII("/A", "/a/b"));
        Assert.Equal(("", false, false), FsWatchUtil.pathSuffixASCII("/a", "/ab"));
        Assert.Equal(("", false, true), FsWatchUtil.pathSuffixASCII("/\u00e9", "/\u00c9/x"));
        Assert.Equal(("/x", true), FsWatchUtil.pathSuffixFoldUnicode("/\u00e9", "/\u00c9/x"));
    }

    [Fact]
    public void TestPhysicalDirForResolvesSymlinkAncestor()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "directory symlinks need privileges on Windows");
        string r = Directory.CreateTempSubdirectory("fswatch").FullName;
        try
        {
            string target = Path.Combine(r, "target");
            Directory.CreateDirectory(Path.Combine(target, "nested"));
            string link = Path.Combine(r, "link");
            Directory.CreateSymbolicLink(link, target);
            string dir = Path.Combine(link, "nested");
            Assert.Equal(FsWatchUtil.physicalDirFor(Path.Combine(target, "nested")), FsWatchUtil.physicalDirFor(dir));
        }
        finally
        {
            Directory.Delete(r, true);
        }
    }
}

/// <summary>Go: the live tests of watcher_test.go (runForEachWatcher), against Default() on the host.</summary>
public sealed class FsWatchLiveTests : IDisposable
{
    private static readonly TimeSpan timeout = TimeSpan.FromSeconds(10);
    private readonly string dir;

    public FsWatchLiveTests()
    {
        dir = FsWatchUtil.physicalDirFor(Directory.CreateTempSubdirectory("fswatch").FullName);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(dir, true);
        }
        catch (IOException)
        {
        }
    }

    private static Watcher watcher()
    {
        var w = FsWatchUtil.Default();
        Assert.SkipWhen(!w.Available(), "no fswatch backend on this platform");
        return w;
    }

    /// <summary>Go: <c>recordingWatcher</c>.</summary>
    private sealed class recordingWatcher
    {
        private readonly object mu = new();
        private readonly List<Event> events = [];
        internal Exception err;

        internal void callback(List<Event> batch, Exception e)
        {
            lock (mu)
            {
                if (batch != null)
                {
                    events.AddRange(batch);
                }
                err ??= e;
                Monitor.PulseAll(mu);
            }
        }

        internal bool waitFor(Func<List<Event>, bool> pred)
        {
            var deadline = DateTime.UtcNow + timeout;
            lock (mu)
            {
                while (!pred(events))
                {
                    var left = deadline - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero)
                    {
                        return false;
                    }
                    Monitor.Wait(mu, left);
                }
                return true;
            }
        }

        internal bool waitForEvent(EventKind kind, string path) =>
            waitFor(list => list.Exists(e => e.Kind == kind && e.Path == path));

        internal string dump()
        {
            lock (mu)
            {
                return string.Join(", ", events.ConvertAll(e => e.Kind.String() + " " + e.Path));
            }
        }
    }

    private static void settle() => Thread.Sleep(100);

    [Fact]
    public void TestSubscribeSubfileCreate()
    {
        var r = new recordingWatcher();
        var (w, err) = watcher().WatchDirectory(dir, r.callback);
        Assert.Null(err);
        try
        {
            settle();
            string file = Path.Combine(dir, "test.txt");
            File.WriteAllText(file, "hello");
            Assert.True(r.waitForEvent(EventKind.EventUpdate, file), r.dump());
        }
        finally
        {
            w.Close();
        }
    }

    [Fact]
    public void TestSubscribeSubfileUpdateAndDelete()
    {
        string file = Path.Combine(dir, "test.txt");
        File.WriteAllText(file, "hello");
        var r = new recordingWatcher();
        var (w, err) = watcher().WatchDirectory(dir, r.callback);
        Assert.Null(err);
        try
        {
            settle();
            File.AppendAllText(file, " world");
            Assert.True(r.waitForEvent(EventKind.EventUpdate, file), r.dump());
            settle();
            File.Delete(file);
            Assert.True(r.waitForEvent(EventKind.EventDelete, file), r.dump());
        }
        finally
        {
            w.Close();
        }
    }

    [Fact]
    public void TestRecursiveSubdirCreate()
    {
        var r = new recordingWatcher();
        var (w, err) = watcher().WatchDirectory(dir, r.callback, FsWatchUtil.WithRecursive());
        Assert.Null(err);
        try
        {
            settle();
            string sub = Path.Combine(dir, "sub");
            Directory.CreateDirectory(sub);
            Assert.True(r.waitForEvent(EventKind.EventUpdate, sub), r.dump());
            settle();
            string file = Path.Combine(sub, "nested.txt");
            File.WriteAllText(file, "x");
            Assert.True(r.waitForEvent(EventKind.EventUpdate, file), r.dump());
        }
        finally
        {
            w.Close();
        }
    }

    [Fact]
    public void TestNonRecursiveIgnoresNested()
    {
        string sub = Path.Combine(dir, "sub");
        Directory.CreateDirectory(sub);
        var r = new recordingWatcher();
        var (w, err) = watcher().WatchDirectory(dir, r.callback);
        Assert.Null(err);
        try
        {
            settle();
            File.WriteAllText(Path.Combine(sub, "nested.txt"), "x");
            string direct = Path.Combine(dir, "direct.txt");
            File.WriteAllText(direct, "x");
            Assert.True(r.waitForEvent(EventKind.EventUpdate, direct), r.dump());
            Thread.Sleep(300);
            Assert.DoesNotContain("nested.txt", r.dump(), StringComparison.Ordinal);
        }
        finally
        {
            w.Close();
        }
    }

    [Fact]
    public void TestWatchFileCreate()
    {
        string file = Path.Combine(dir, "watched.txt");
        var r = new recordingWatcher();
        var (w, err) = watcher().WatchFile(file, r.callback);
        Assert.Null(err);
        try
        {
            settle();
            File.WriteAllText(Path.Combine(dir, "other.txt"), "x");
            File.WriteAllText(file, "x");
            Assert.True(r.waitForEvent(EventKind.EventUpdate, file), r.dump());
            Assert.DoesNotContain("other.txt", r.dump(), StringComparison.Ordinal);
        }
        finally
        {
            w.Close();
        }
    }

    [Fact]
    public void TestWithIgnore()
    {
        var r = new recordingWatcher();
        var (w, err) = watcher().WatchDirectory(dir, r.callback, FsWatchUtil.WithIgnore(p => p.EndsWith(".ignored", StringComparison.Ordinal)));
        Assert.Null(err);
        try
        {
            settle();
            File.WriteAllText(Path.Combine(dir, "a.ignored"), "x");
            string kept = Path.Combine(dir, "b.txt");
            File.WriteAllText(kept, "x");
            Assert.True(r.waitForEvent(EventKind.EventUpdate, kept), r.dump());
            Assert.DoesNotContain(".ignored", r.dump(), StringComparison.Ordinal);
        }
        finally
        {
            w.Close();
        }
    }

    [Fact]
    public void TestWatchDirectoriesBatch()
    {
        string a = Path.Combine(dir, "a");
        string b = Path.Combine(dir, "b");
        Directory.CreateDirectory(a);
        Directory.CreateDirectory(b);
        var ra = new recordingWatcher();
        var rb = new recordingWatcher();
        var (watches, err) = watcher().WatchDirectories(
        [
            new WatchDirectoryRequest { Dir = a, Callback = ra.callback },
            new WatchDirectoryRequest { Dir = b, Callback = rb.callback },
        ]);
        Assert.Null(err);
        try
        {
            Assert.Equal(2, watches.Length);
            settle();
            File.WriteAllText(Path.Combine(a, "x.txt"), "x");
            File.WriteAllText(Path.Combine(b, "y.txt"), "y");
            Assert.True(ra.waitForEvent(EventKind.EventUpdate, Path.Combine(a, "x.txt")), ra.dump());
            Assert.True(rb.waitForEvent(EventKind.EventUpdate, Path.Combine(b, "y.txt")), rb.dump());
        }
        finally
        {
            foreach (var w in watches ?? [])
            {
                w.Close();
            }
        }
    }

    [Fact]
    public void TestWatchedDirDeleted()
    {
        string sub = Path.Combine(dir, "gone");
        Directory.CreateDirectory(sub);
        var r = new recordingWatcher();
        var (w, err) = watcher().WatchDirectory(sub, r.callback);
        Assert.Null(err);
        try
        {
            settle();
            Directory.Delete(sub);
            Assert.True(r.waitFor(_ => r.err != null), r.dump());
            Assert.True(GoErrors.Is(r.err, FsWatchUtil.ErrWatchTerminated), GoErrors.Error(r.err));
        }
        finally
        {
            w.Close();
        }
    }

    [Fact]
    public void TestWatchRejectsNetworkAndRelativePaths()
    {
        var w = watcher();
        var (_, err) = w.WatchDirectory("//server/share", static (_, _) => { });
        Assert.Same(FsWatchUtil.errNetworkPath, err);
        (_, err) = w.WatchDirectory("relative/dir", static (_, _) => { });
        Assert.Same(FsWatchUtil.errNotAbsolute, err);
        (_, err) = w.WatchDirectory(dir, null);
        Assert.Same(FsWatchUtil.errNilCallback, err);
    }
}
