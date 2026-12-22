// Ported from TypeScript v7.1.2: tsc/internal/fswatch/eventlist_test.go and the path-helper tests of watcher_test.go
// (TestRebasePath, TestIsInDirectoryOrSelf, TestPhysicalDirForResolvesSymlinkAncestor). The rest of watcher_test.go is
// in WatcherUnitTests.cs and WatcherLiveTests.cs.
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
