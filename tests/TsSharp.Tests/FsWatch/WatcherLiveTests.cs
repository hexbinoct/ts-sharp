// Ported from TypeScript v7.1.2: tsc/internal/fswatch/watcher_test.go (the tests that run against every watcher
// available on the host OS: runForEachWatcher). Each Go subtest (one per backend) is one theory row here.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TsSharp.Core;
using TsSharp.FsWatch;
using Xunit;
using static TsSharp.Tests.FsWatch.FsWatchTestUtil;

namespace TsSharp.Tests.FsWatch;

// The test classes are split by section of watcher_test.go so xUnit runs them in parallel (Go: t.Parallel).

/// <summary>watcher_test.go "files" and "directories".</summary>
public sealed class WatcherFileAndDirTests
{
    private const EventKind U = EventKind.EventUpdate;
    private const EventKind D = EventKind.EventDelete;

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestWatchFileCreate(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeFor(t, dir, w);

        string f = subPath(dir);
        writeFile(f, "hello");
        expectEventSequence(t, r, want((U, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestWatchFileUpdate(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeFor(t, dir, w);
        string f = subPath(dir);
        // Mirror upstream JS: create file AFTER subscribe so the create
        // event populates the watcherImpl's internal tree, then update it so
        // the subsequent modify event is correctly classified as update.
        writeFile(f, "v1");
        r.waitForEvent(r.deadline(), _ => true); // consume the create event
        writeFile(f, "v2-longer");
        expectEventSequence(t, r, want((U, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestWatchFileRename(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string f1 = subPath(dir);
        string f2 = subPath(dir);
        writeFile(f1, "x");
        var (r, _) = subscribeFor(t, dir, w);
        rename(f1, f2);
        expectEventSet(t, r, want((D, f1), (U, f2)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestWatchFileRenameExisting(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        // Existing file present at subscribe time.
        string f1 = subPath(dir);
        writeFile(f1, "hi");
        var (r, _) = subscribeFor(t, dir, w);
        string f2 = subPath(dir);
        rename(f1, f2);
        expectEventSet(t, r, want((D, f1), (U, f2)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestWatchFileDelete(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string f = subPath(dir);
        writeFile(f, "x");
        var (r, _) = subscribeFor(t, dir, w);
        remove(f);
        expectEventSequence(t, r, want((D, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeDirCreate(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeFor(t, dir, w);
        string f = subPath(dir);
        Directory.CreateDirectory(f);
        expectEventSequence(t, r, want((U, f)));
    });

    /// <summary>
    /// TestSubscribeNonASCIIPath checks that every backend round-trips a non-ASCII path byte-for-byte: subscribe to a
    /// directory whose name contains precomposed (NFC) Unicode, create a child with non-ASCII bytes in its name, and
    /// assert the event's Path equals what we would have produced with filepath.Join.
    /// </summary>
    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeNonASCIIPath(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string parent = newTmpDir(t);
        // "café" + "résumé"; both precomposed NFC.
        string dir = Path.Combine(parent, "caf\u00e9-dir");
        Directory.CreateDirectory(dir);
        var (r, _) = subscribeFor(t, dir, w);

        string child = Path.Combine(dir, "r\u00e9sum\u00e9.txt");
        writeFile(child, "hi");
        expectEventSequence(t, r, want((U, child)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeDirRename(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string f1 = subPath(dir);
        Directory.CreateDirectory(f1);
        var (r, _) = subscribeFor(t, dir, w);
        string f2 = subPath(dir);
        rename(f1, f2);
        expectEventSet(t, r, want((D, f1), (U, f2)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeDirDelete(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string f = subPath(dir);
        Directory.CreateDirectory(f);
        var (r, _) = subscribeFor(t, dir, w);
        removeAll(f);
        expectEventSequence(t, r, want((D, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeWatchedDirDeleted(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeFor(t, dir, w);
        removeAll(dir);
        expectEventSequence(t, r, want((D, dir)));

        // Give the backend a moment to surface ErrWatchTerminated alongside
        // the delete; some backends batch the error into a later debounce
        // tick than the event itself.
        var deadline = DateTime.UtcNow + r.deadline();
        while (DateTime.UtcNow < deadline)
        {
            if (r.errCount() > 0)
            {
                break;
            }
            Thread.Sleep(20);
        }
        var errs = r.takeErrs();
        bool sawTerminated = errs.Exists(e => GoErrors.Is(e, FsWatchUtil.ErrWatchTerminated));
        if (!sawTerminated)
        {
            t.Fatal("expected ErrWatchTerminated after watched dir delete, got errs=[" + string.Join(", ", errs.ConvertAll(e => e.Message)) + "]");
        }

        // Re-create; should not emit events for a now-stale watch.
        Directory.CreateDirectory(dir);
        var extra = r.drainQuiet(TimeSpan.FromMilliseconds(200));
        if (extra.Count != 0)
        {
            t.Fatal("expected no follow-up events, got " + fmt(toWantEvents(extra)));
        }
    });
}

/// <summary>watcher_test.go "sub-files", "sub-directories" and "symlinks".</summary>
public sealed class WatcherSubEntryTests
{
    private const EventKind U = EventKind.EventUpdate;
    private const EventKind D = EventKind.EventDelete;

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeSubfileCreate(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeFor(t, dir, w);

        string sub = subPath(dir);
        Directory.CreateDirectory(sub);
        expectContains(t, r, U, sub);
        // Wait for the inotify watcherImpl to finish setting up the watch on
        // the new dir before mutating it.
        Thread.Sleep(100);

        string f = subPath(sub);
        writeFile(f, "hi");
        expectEventSequence(t, r, want((U, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeSubfileUpdate(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string sub = subPath(dir);
        Directory.CreateDirectory(sub);
        var (r, _) = subscribeFor(t, dir, w);
        string f = subPath(sub);
        // WatchDirectory-then-create so the create event populates the
        // watcherImpl's tree before the modify arrives.
        writeFile(f, "v1");
        r.waitForEvent(r.deadline(), _ => true);
        writeFile(f, "v2-longer");
        expectContains(t, r, U, f);
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeSubfileRename(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string sub = subPath(dir);
        Directory.CreateDirectory(sub);
        string f1 = subPath(sub);
        writeFile(f1, "x");
        var (r, _) = subscribeFor(t, dir, w);
        string f2 = subPath(sub);
        rename(f1, f2);
        // Wait for both events to arrive before checking the set.
        var wnt = want((D, f1), (U, f2));
        var got = r.waitForAll(r.deadline(), wnt);
        var filtered = filterEventsForPaths(got, f1, f2);
        assertEventSet(t, filtered, wnt);
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeSubfileDelete(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string sub = subPath(dir);
        Directory.CreateDirectory(sub);
        string f = subPath(sub);
        writeFile(f, "x");
        var (r, _) = subscribeFor(t, dir, w);
        remove(f);
        var wnt = want((D, f));
        var got = r.waitForAll(r.deadline(), wnt);
        var filtered = filterEventsForPaths(got, f);
        assertEventSequence(t, filtered, wnt);
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeSubdirCreate(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string sub = subPath(dir);
        Directory.CreateDirectory(sub);
        var (r, _) = subscribeFor(t, dir, w);
        string nested = subPath(sub);
        Directory.CreateDirectory(nested);
        var wnt = want((U, nested));
        var got = r.waitForAll(r.deadline(), wnt);
        var filtered = filterEventsForPaths(got, nested);
        assertEventSequence(t, filtered, wnt);
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeSubdirDeleteWithFiles(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string subDir = subPath(dir);
        Directory.CreateDirectory(subDir);
        string child = subPath(subDir);
        writeFile(child, "x");
        var (r, _) = subscribeFor(t, dir, w);
        removeAll(subDir);
        expectEventSet(t, r, want((D, subDir), (D, child)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeSymlinkCreate(string watcher)
    {
        // Go: skipped on dragonfly ("DragonFlyBSD kqueue doesn't fire NOTE_WRITE on symlink creation"); no .NET there.
        runForEachWatcher(watcher, (t, w) =>
        {
            string dir = newTmpDir(t);
            string f1 = subPath(dir);
            writeFile(f1, "x");
            var (r, _) = subscribeFor(t, dir, w);
            string f2 = subPath(dir);
            File.CreateSymbolicLink(f2, f1);
            expectEventSequence(t, r, want((U, f2)));
        });
    }

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeSymlinkDelete(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string f1 = subPath(dir);
        string f2 = subPath(dir);
        writeFile(f1, "x");
        File.CreateSymbolicLink(f2, f1);
        var (r, _) = subscribeFor(t, dir, w);
        remove(f2);
        expectEventSequence(t, r, want((D, f2)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeSymlinkedDirectoryRebasesTargetEvents(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string target = Path.Combine(dir, "target");
        Directory.CreateDirectory(target);
        string link = Path.Combine(dir, "link");
        makeDirSymlink(t, target, link);

        var (r, _) = subscribeFor(t, link, w);
        string targetChild = Path.Combine(target, "child");
        writeFile(targetChild, "x");
        expectContains(t, r, U, Path.Combine(link, "child"));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestRecursiveSubscribeSymlinkedDirectoryDoesNotFollowDescendantSymlink(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        if (w.HasFastRecursiveBackend())
        {
            t.Skip("fast recursive backends do not use the userspace recursive walk");
        }
        string dir = newTmpDir(t);
        string target = Path.Combine(dir, "target");
        Directory.CreateDirectory(target);
        string link = Path.Combine(dir, "link");
        makeDirSymlink(t, target, link);

        string descendantTarget = Path.Combine(dir, "descendant-target");
        Directory.CreateDirectory(descendantTarget);
        string descendantLink = Path.Combine(target, "descendant-link");
        makeDirSymlink(t, descendantTarget, descendantLink);

        var (r, _) = subscribeFor(t, link, w);
        string logicalGrandchild = Path.Combine(link, "descendant-link", "grandchild");
        string physicalGrandchild = Path.Combine(descendantTarget, "grandchild");
        writeFile(logicalGrandchild, "x");

        string marker = Path.Combine(target, "marker");
        writeFile(marker, "flush");

        var got = expectContains(t, r, U, Path.Combine(link, "marker"));
        got.AddRange(r.drainQuiet(2 * maxWaitTime));
        assertNoEventsForPath(t, got, logicalGrandchild, "expected no events through descendant symlink");
        assertNoEventsForPath(t, got, physicalGrandchild, "expected no events for descendant symlink target");
    });
}

/// <summary>watcher_test.go "event coalescing" and "multiple subscriptions".</summary>
public sealed class WatcherCoalesceTests
{
    private const EventKind U = EventKind.EventUpdate;
    private const EventKind D = EventKind.EventDelete;

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeCoalesceCreateUpdate(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeFor(t, dir, w);
        string f = subPath(dir);
        writeFile(f, "v1");
        writeFile(f, "v2");
        // The two writes should net to one update. Under host load the
        // debounce may split them across batches, so check the coalesced
        // effect via replayEventList rather than insisting on a single
        // delivered event.
        var got = r.gatherUntilQuiet(r.deadline(), 3 * maxWaitTime);
        var net = replayEventList(filterEventsForPaths(got, f));
        assertEventSet(t, net, want((U, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeCoalesceDeleteCreateAsUpdate(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeFor(t, dir, w);
        string f = subPath(dir);
        writeFile(f, "v1");
        r.waitForEvent(r.deadline(), _ => true);
        remove(f);
        writeFile(f, "v2");
        // Net: delete+create coalesces to update.
        var got = r.gatherUntilQuiet(r.deadline(), 3 * maxWaitTime);
        var net = replayEventList(filterEventsForPaths(got, f));
        assertEventSet(t, net, want((U, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeCoalesceCreateThenDelete(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeFor(t, dir, w);
        string f1 = subPath(dir);
        string f2 = subPath(dir);
        writeFile(f1, "x");
        writeFile(f2, "x");
        remove(f2);
        // Whether all three operations land in one debounce batch (perfect
        // coalescing → just [update f1]) or split across batches (we may
        // see [update f1] + [update f2] + [delete f2]) depends on kernel
        // timing. Either is correct as long as the *net effect*,
        // replaying the events through eventList, leaves only [update f1].
        var got = r.gatherUntilQuiet(r.deadline(), 3 * maxWaitTime);
        var net = replayEventList(got);
        assertEventSet(t, net, want((U, f1)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeCoalesceMultipleUpdates(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeFor(t, dir, w);
        string f = subPath(dir);
        writeFile(f, "v1");
        r.waitForEvent(r.deadline(), _ => true); // consume initial update
        foreach (string v in new[] { "v2", "v3", "v4" })
        {
            writeFile(f, v);
        }
        var got = r.gatherUntilQuiet(r.deadline(), 3 * maxWaitTime);
        var net = replayEventList(filterEventsForPaths(got, f));
        assertEventSet(t, net, want((U, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeCoalesceUpdateDelete(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeFor(t, dir, w);
        string f = subPath(dir);
        // Upstream's debouncer (by design) fires the first event in a quiet
        // window immediately. To exercise the coalescing path, we create
        // the file post-subscribe and consume that initial event so the
        // debouncer's lastTime is recent before the update+delete pair.
        writeFile(f, "v1");
        r.waitForEvent(r.deadline(), _ => true);
        writeFile(f, "v2");
        remove(f);
        var got = r.gatherUntilQuiet(r.deadline(), 3 * maxWaitTime);
        var net = replayEventList(filterEventsForPaths(got, f));
        assertEventSet(t, net, want((D, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeMultipleSameDir(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        // Let fseventsd register the freshly-created tmpDir before we
        // subscribe; otherwise the dir's own creation can appear in the
        // initial event batch on macOS.
        Thread.Sleep(50);

        var r1 = new recordingWatcher(t);
        var (s1, err) = w.WatchDirectory(dir, r1.callback);
        if (err != null)
        {
            t.Fatal(err.Message);
        }
        t.Cleanup(() => s1.Close());

        var r2 = new recordingWatcher(t);
        var (s2, err2) = w.WatchDirectory(dir, r2.callback);
        if (err2 != null)
        {
            t.Fatal(err2.Message);
        }
        t.Cleanup(() => s2.Close());

        Thread.Sleep(100);
        string f = subPath(dir);
        writeFile(f, "hi");
        assertEventSequence(t, r1.next(r1.deadline()), want((U, f)));
        assertEventSequence(t, r2.next(r2.deadline()), want((U, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeMultipleDifferentDirs(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir1 = newTmpDir(t);
        string dir2 = newTmpDir(t);

        var (r1, _) = subscribeFor(t, dir1, w);
        var (r2, _) = subscribeFor(t, dir2, w);

        string f1 = subPath(dir1);
        string f2 = subPath(dir2);
        writeFile(f1, "a");
        writeFile(f2, "b");
        assertEventSequence(t, r1.next(r1.deadline()), want((U, f1)));
        assertEventSequence(t, r2.next(r2.deadline()), want((U, f2)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestWatchDirectoriesBatch(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir1 = newTmpDir(t);
        string dir2 = newTmpDir(t);
        var r1 = new recordingWatcher(t) { watcher = w };
        var r2 = new recordingWatcher(t) { watcher = w };

        var (watches, err) = w.WatchDirectories(
        [
            new WatchDirectoryRequest { Dir = dir1, Callback = r1.callback, Options = [FsWatchUtil.WithRecursive()] },
            new WatchDirectoryRequest { Dir = dir2, Callback = r2.callback, Options = [FsWatchUtil.WithRecursive()] },
        ]);
        if (err != null)
        {
            t.Fatal(err.Message);
        }
        t.Cleanup(() =>
        {
            foreach (var watch in watches)
            {
                watch.Close();
            }
        });
        Thread.Sleep(settleSleep(w));

        string f1 = subPath(dir1);
        string f2 = subPath(dir2);
        writeFile(f1, "a");
        writeFile(f2, "b");
        assertEventSequence(t, r1.next(r1.deadline()), want((U, f1)));
        assertEventSequence(t, r2.next(r2.deadline()), want((U, f2)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestWatchRejectsNetworkPaths(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var r = new recordingWatcher(t) { watcher = w };

        var networkPaths = new List<string> { @"\\server\share", @"\??\UNC\server\share" };
        if (!OperatingSystem.IsWindows())
        {
            // On POSIX systems, //dir resolves to /dir, so this is an existing
            // directory that must still be refused.
            networkPaths.Add("/" + dir);
        }
        foreach (string networkPath in networkPaths)
        {
            var (_, err) = w.WatchDirectories(
            [
                new WatchDirectoryRequest { Dir = dir, Callback = r.callback },
                new WatchDirectoryRequest { Dir = networkPath, Callback = r.callback },
            ]);
            if (!GoErrors.Is(err, FsWatchUtil.errNetworkPath))
            {
                t.Fatal($"WatchDirectories({networkPath}) error = {err?.Message}, want {FsWatchUtil.errNetworkPath.Message}");
            }
            var (_, ferr) = w.WatchFile(networkPath + "/file.ts", r.callback);
            if (!GoErrors.Is(ferr, FsWatchUtil.errNetworkPath))
            {
                t.Fatal($"WatchFile({networkPath}) error = {ferr?.Message}, want {FsWatchUtil.errNetworkPath.Message}");
            }
        }
    });
}

/// <summary>watcher_test.go "errors" and "watch lifecycle".</summary>
public sealed class WatcherLifecycleTests
{
    private const EventKind U = EventKind.EventUpdate;

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeMissingDirError(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string bogus = Path.Combine(newTmpDir(t), "definitely-not-here");
        var (_, err) = w.WatchDirectory(bogus, (_, _) => { });
        if (err == null)
        {
            t.Fatal("expected error subscribing to non-existent dir");
        }
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeNotADirError(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string f = subPath(dir);
        writeFile(f, "x");
        var (_, err) = w.WatchDirectory(f, (_, _) => { });
        if (err == null)
        {
            t.Fatal("expected error subscribing to a file");
        }
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeRejectsNilCallback(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        if (w.WatchDirectory(t.TempDir(), null).err == null)
        {
            t.Fatal("WatchDirectory(nil callback) should return an error");
        }
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeRejectsRelativePath(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        var (_, err) = w.WatchDirectory("relative/path", (_, _) => { });
        if (err == null)
        {
            t.Fatal("WatchDirectory with relative path should return an error");
        }
        (_, err) = w.WatchFile("relative/path/file.txt", (_, _) => { });
        if (err == null)
        {
            t.Fatal("WatchFile with relative path should return an error");
        }
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeUnsubscribeIdempotent(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var r = new recordingWatcher(t);
        var (sub, err) = w.WatchDirectory(dir, r.callback);
        if (err != null)
        {
            t.Fatal(err.Message);
        }
        var cerr = sub.Close();
        if (cerr != null)
        {
            t.Fatal(cerr.Message);
        }
        cerr = sub.Close();
        if (cerr != null)
        {
            t.Fatal("second Close should be a no-op, got " + cerr.Message);
        }
    });

    /// <summary>
    /// TestSubscribeCloseThenReSubscribe verifies that Close fully tears down any kernel-side resources before
    /// returning, so a follow-on subscribe on the same path immediately afterwards observes events from a fresh watch
    /// instead of getting stuck on a stale handle / fd / mark.
    /// </summary>
    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeCloseThenReSubscribe(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);

        var r1 = new recordingWatcher(t);
        var (s1, err) = w.WatchDirectory(dir, r1.callback);
        if (err != null)
        {
            t.Fatal(err.Message);
        }
        err = s1.Close();
        if (err != null)
        {
            t.Fatal(err.Message);
        }

        // Immediately re-watch the same directory and verify a fresh
        // event still flows. Use a separate recorder so we know the
        // event isn't a leftover from the first watch.
        var r2 = new recordingWatcher(t);
        var (s2, err2) = w.WatchDirectory(dir, r2.callback);
        if (err2 != null)
        {
            t.Fatal("re-WatchDirectory after Close: " + err2.Message);
        }
        t.Cleanup(() => s2.Close());

        // Give the second watcher a moment to settle (fsevents/kqueue
        // need it; inotify/fanotify/Windows don't but the wait is cheap).
        Thread.Sleep(isSlowBackend(w) ? 300 : 60);

        string f = subPath(dir);
        writeFile(f, "hi");
        expectEventSequence(t, r2, want((U, f)));

        // The first recorder must not have seen the event meant for r2.
        var stale = r1.drainQuiet(TimeSpan.FromMilliseconds(50));
        if (stale.Count != 0)
        {
            t.Fatal("closed watch saw events: " + fmt(toWantEvents(stale)));
        }
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeConcurrentSubscribeUnsubscribe(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var done = new CountdownEvent(8);
        for (int i = 0; i < 8; i++)
        {
            GoRoutine.Go(() =>
            {
                try
                {
                    var rec = new recordingWatcher(t);
                    var (sub, err) = w.WatchDirectory(dir, rec.callback);
                    if (err != null)
                    {
                        return;
                    }
                    sub.Close();
                }
                finally
                {
                    done.Signal();
                }
            });
        }
        done.Wait();
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeNoEventsAfterUnsubscribe(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, sub) = subscribeFor(t, dir, w);
        var err = sub.Close();
        if (err != null)
        {
            t.Fatal(err.Message);
        }
        // Create a file after closeWatch; should produce nothing.
        string f = subPath(dir);
        writeFile(f, "x");
        var got = r.drainQuiet(TimeSpan.FromMilliseconds(500));
        if (got.Count != 0)
        {
            t.Fatal("expected no events after closeWatch, got " + fmt(toWantEvents(got)));
        }
    });
}

/// <summary>watcher_test.go "additional coverage".</summary>
public sealed class WatcherAdditionalTests
{
    private const EventKind U = EventKind.EventUpdate;
    private const EventKind D = EventKind.EventDelete;

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeDeepNestedCreate(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeFor(t, dir, w);

        // Create a/b/c one level at a time so the watcher can keep up.
        string a = Path.Combine(dir, "a");
        string b = Path.Combine(a, "b");
        string c = Path.Combine(b, "c");
        foreach (string d in new[] { a, b, c })
        {
            Directory.CreateDirectory(d);
            Thread.Sleep(150);
        }
        string f = Path.Combine(c, "deep.txt");
        writeFile(f, "deep");
        var wnt = want((U, a), (U, f));
        var got = r.waitForAll(r.deadline(), wnt);
        foreach (var x in wnt)
        {
            if (!containsEvent(got, x.Kind, x.Path))
            {
                t.Fatal($"expected {x.Kind.String()} for {x.Path}, got {fmt(toWantEvents(got))}");
            }
        }
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeManyFilesAtOnce(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeFor(t, dir, w);

        const int count = 50;
        var paths = new string[count];
        for (int i = 0; i < count; i++)
        {
            paths[i] = subPath(dir);
            writeFile(paths[i], "x");
        }

        var wnt = new List<wantEvent>(count);
        foreach (string p in paths)
        {
            wnt.Add(new wantEvent(U, p));
        }
        // Some kqueue kernels coalesce dir-NOTE_WRITE events under
        // load and miss a few. Retry the missing files (a fresh write
        // provokes a new NOTE_WRITE on the parent) up to a couple of
        // times before declaring failure.
        var got = r.waitForAll(r.deadline(), wnt);
        for (int attempt = 0; attempt < 3 && !haveAll(got, wnt); attempt++)
        {
            foreach (string p in paths)
            {
                if (!containsEvent(got, U, p))
                {
                    writeFile(p, "x");
                }
            }
            var more = r.waitForAll(r.deadline(), wnt);
            got.AddRange(more);
        }
        foreach (string p in paths)
        {
            if (!containsEvent(got, U, p))
            {
                t.Fatal($"missing create for {p} (got {got.Count} events total)");
            }
        }
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeTruncateFile(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string f = subPath(dir);
        writeFile(f, "hello world");
        var (r, _) = subscribeFor(t, dir, w);

        using (var fs = new FileStream(f, FileMode.Open, FileAccess.Write))
        {
            fs.SetLength(0);
        }
        expectEventSequence(t, r, want((U, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeRenameDir(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string sub = Path.Combine(dir, "before");
        Directory.CreateDirectory(sub);
        string child = Path.Combine(sub, "file.txt");
        writeFile(child, "x");
        var (r, _) = subscribeFor(t, dir, w);

        string after = Path.Combine(dir, "after");
        rename(sub, after);
        var wnt = want((U, after), (D, sub));
        var got = r.waitForAll(r.deadline(), wnt);
        foreach (var x in wnt)
        {
            if (!containsEvent(got, x.Kind, x.Path))
            {
                t.Fatal($"expected {x.Kind.String()} for {x.Path}, got {fmt(toWantEvents(got))}");
            }
        }
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeReplaceFileWithDir(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string target = subPath(dir);
        writeFile(target, "file");
        var (r, _) = subscribeFor(t, dir, w);

        remove(target);
        Directory.CreateDirectory(target);
        // Should see at least one event for target (delete and/or update).
        var got = r.waitForEvent(r.deadline(), e => e.Path == target);
        if (!containsEvent(got, D, target) && !containsEvent(got, U, target))
        {
            t.Fatal("expected events for file-to-dir replacement, got " + fmt(toWantEvents(got)));
        }
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeAppendToFile(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string f = subPath(dir);
        writeFile(f, "initial");
        var (r, _) = subscribeFor(t, dir, w);

        File.AppendAllText(f, " appended");

        expectEventSequence(t, r, want((U, f)));
    });

    /// <summary>
    /// TestRenameDirOutOfTreeNoStaleEvents pins the cross-backend contract: once a subdirectory is renamed out of the
    /// watched root, modifications to files at its new location must not surface against the old paths.
    /// </summary>
    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestRenameDirOutOfTreeNoStaleEvents(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string watched = newTmpDir(t);
        string outside = newTmpDir(t); // separate watch root, NOT watched.

        // Build a nested subtree under sub/. The descendant subdirs are
        // the ones that exercise the bug: with the broken fanotify
        // handleSubscription, sub itself got cleaned (exact-match) but
        // sub/inner stayed in b.subscriptions with a stale path.
        string sub = Path.Combine(watched, "sub");
        string inner = Path.Combine(sub, "inner");
        Directory.CreateDirectory(inner);
        string nested = Path.Combine(inner, "leaf.txt");
        writeFile(nested, "v1");

        var (r, _) = subscribeForOpts(t, watched, w, FsWatchUtil.WithRecursive());

        // Rename the whole subtree out of the watched dir.
        string dest = Path.Combine(outside, "moved");
        rename(sub, dest);
        // Consume the rename-away events.
        r.drainQuiet(TimeSpan.FromMilliseconds(500));

        // Modify the file at its new location.
        string movedNested = Path.Combine(dest, "inner", "leaf.txt");
        writeFile(movedNested, "v2-longer");

        var extra = r.drainQuiet(TimeSpan.FromMilliseconds(800));
        // Allow events for unrelated parts of the watched dir, but no
        // event whose path is at or under the moved subtree may appear.
        string oldPrefix = sub + Path.DirectorySeparatorChar;
        foreach (var e in extra)
        {
            if (e.Path == sub || e.Path.StartsWith(oldPrefix, StringComparison.Ordinal))
            {
                t.Fatal($"stale event for moved-out path {e.Path}\nall extras: {fmt(toWantEvents(extra))}");
            }
        }
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeNestedDirDeletionCleansDescendants(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string sub = Path.Combine(dir, "parent");
        string nested = Path.Combine(sub, "child");
        Directory.CreateDirectory(nested);
        string childFile = Path.Combine(nested, "file.txt");
        writeFile(childFile, "x");

        var (r, _) = subscribeFor(t, dir, w);

        removeAll(sub);

        expectContains(t, r, D, sub);
    });
}

/// <summary>watcher_test.go "non-recursive tests".</summary>
public sealed class WatcherNonRecursiveTests
{
    private const EventKind U = EventKind.EventUpdate;
    private const EventKind D = EventKind.EventDelete;

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestNonRecursiveFileCreate(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeForOpts(t, dir, w);

        string f = subPath(dir);
        writeFile(f, "hello");
        expectEventSequence(t, r, want((U, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestNonRecursiveFileUpdate(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeForOpts(t, dir, w);

        string f = subPath(dir);
        writeFile(f, "v1");
        r.waitForEvent(r.deadline(), _ => true); // consume create
        writeFile(f, "v2-longer");
        expectEventSequence(t, r, want((U, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestNonRecursiveFileDelete(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string f = subPath(dir);
        writeFile(f, "x");
        var (r, _) = subscribeForOpts(t, dir, w);

        remove(f);
        expectEventSequence(t, r, want((D, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestNonRecursiveDirCreate(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeForOpts(t, dir, w);

        string sub = subPath(dir);
        Directory.CreateDirectory(sub);
        expectContains(t, r, U, sub);
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestNonRecursiveGrandchildIgnored(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string sub = Path.Combine(dir, "child");
        Directory.CreateDirectory(sub);

        var (r, _) = subscribeForOpts(t, dir, w);

        // Create a file inside the child directory (grandchild).
        string grandchild = subPath(sub);
        writeFile(grandchild, "deep");

        string marker = subPath(dir);
        writeFile(marker, "flush");

        // The marker proves the non-recursive watcher processed a later
        // direct-child batch. It still must not report the grandchild.
        var got = expectContains(t, r, U, marker);
        got.AddRange(r.drainQuiet(2 * maxWaitTime));
        assertNoEventsForPath(t, got, grandchild, "expected no events for grandchild");
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestNonRecursiveNewSubdirContentIgnored(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        var (r, _) = subscribeForOpts(t, dir, w);

        // Create a new subdirectory.
        string sub = subPath(dir);
        Directory.CreateDirectory(sub);
        // Wait for the dir create event.
        expectContains(t, r, U, sub);

        // Write a file inside the new subdirectory.
        string grandchild = subPath(sub);
        writeFile(grandchild, "nested");

        string marker = subPath(dir);
        writeFile(marker, "flush");

        // Should NOT see the grandchild event.
        var got = expectContains(t, r, U, marker);
        got.AddRange(r.drainQuiet(2 * maxWaitTime));
        assertNoEventsForPath(t, got, grandchild, "expected no events for nested file");
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestNonRecursiveAndRecursiveSameDir(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string sub = Path.Combine(dir, "child");
        Directory.CreateDirectory(sub);

        var (rNonRec, _) = subscribeForOpts(t, dir, w);
        var (rRec, _) = subscribeForOpts(t, dir, w, FsWatchUtil.WithRecursive());

        // Create a grandchild file.
        string grandchild = subPath(sub);
        writeFile(grandchild, "deep");
        string marker = subPath(dir);
        writeFile(marker, "flush");

        // Recursive should see the grandchild.
        expectContains(t, rRec, U, grandchild);

        // Non-recursive should NOT see the grandchild.
        var gotNonRec = expectContains(t, rNonRec, U, marker);
        gotNonRec.AddRange(rNonRec.drainQuiet(2 * maxWaitTime));
        assertNoEventsForPath(t, gotNonRec, grandchild, "non-recursive: expected no events for");
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestNonRecursiveWithDeniedSubdir(string watcher)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "chmod is not meaningful on Windows");
        runForEachWatcher(watcher, (t, w) =>
        {
            string dir = newTmpDir(t);

            // Create a permission-denied subdirectory.
            string denied = Path.Combine(dir, "denied");
            Directory.CreateDirectory(denied);
            chmod(denied, UnixFileMode.None);
            t.Cleanup(() => chmod(denied, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));

            // Non-recursive watch should succeed despite the inaccessible child.
            var (r, _) = subscribeForOpts(t, dir, w);

            string f = subPath(dir);
            writeFile(f, "hello");
            expectEventSequence(t, r, want((U, f)));
        });
    }

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestRecursiveWithDeniedSubdir(string watcher)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "chmod is not meaningful on Windows");
        runForEachWatcher(watcher, (t, w) =>
        {
            string dir = newTmpDir(t);
            string accessible = Path.Combine(dir, "ok");
            Directory.CreateDirectory(accessible);
            string denied = Path.Combine(dir, "denied");
            Directory.CreateDirectory(denied);
            chmod(denied, UnixFileMode.None);
            t.Cleanup(() => chmod(denied, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));

            // Recursive watch should succeed despite the inaccessible child.
            var (r, _) = subscribeFor(t, dir, w);

            // Events in the accessible sibling should still work.
            string f = Path.Combine(accessible, "test.txt");
            writeFile(f, "hello");
            expectContains(t, r, U, f);
        });
    }
}

/// <summary>watcher_test.go "file watch tests".</summary>
public sealed class WatcherFileWatchTests
{
    private const EventKind U = EventKind.EventUpdate;
    private const EventKind D = EventKind.EventDelete;

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestFileWatchCreate(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string f = Path.Combine(dir, "target.txt");

        var (r, _) = subscribeFileFor(t, f, w);

        writeFile(f, "hello");
        expectEventSequence(t, r, want((U, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestFileWatchUpdate(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string f = Path.Combine(dir, "target.txt");
        writeFile(f, "v1");

        var (r, _) = subscribeFileFor(t, f, w);

        writeFile(f, "v2-longer");
        expectEventSequence(t, r, want((U, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestFileWatchDelete(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string f = Path.Combine(dir, "target.txt");
        writeFile(f, "x");

        var (r, _) = subscribeFileFor(t, f, w);

        remove(f);
        expectEventSequence(t, r, want((D, f)));
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestFileWatchIgnoresSiblings(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string target = Path.Combine(dir, "target.txt");
        string sibling = Path.Combine(dir, "sibling.txt");

        var (r, _) = subscribeFileFor(t, target, w);
        var (witness, _) = subscribeForOpts(t, dir, w);

        // Write to sibling; should NOT see this.
        writeFile(sibling, "noise");
        expectContains(t, witness, U, sibling);
        expectNoBufferedEvents(t, r, "expected no events for sibling");
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestFileWatchMultipleSameDir(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string f1 = Path.Combine(dir, "a.txt");
        string f2 = Path.Combine(dir, "b.txt");

        var (r1, _) = subscribeFileFor(t, f1, w);
        var (r2, _) = subscribeFileFor(t, f2, w);

        // Write to f1; only r1 should see it.
        writeFile(f1, "hello");
        var got1 = r1.next(r1.deadline());
        assertEventSequence(t, got1, want((U, f1)));

        expectNoBufferedEvents(t, r2, "r2 should not see f1 events");

        // Write to f2; only r2 should see it.
        writeFile(f2, "world");
        var got2 = r2.next(r2.deadline());
        assertEventSequence(t, got2, want((U, f2)));

        expectNoBufferedEvents(t, r1, "r1 should not see f2 events");
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestFileWatchDeleteAndRecreate(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string f = Path.Combine(dir, "config.json");
        writeFile(f, "{\"v\":1}");

        var (r, _) = subscribeFileFor(t, f, w);

        // Delete the file.
        remove(f);
        expectEventSequence(t, r, want((D, f)));

        // Recreate it.
        writeFile(f, "{\"v\":2}");
        expectContains(t, r, U, f);
    });

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestFileWatchNonExistentTarget(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string f = Path.Combine(dir, "doesnotexist.txt");

        // File doesn't exist; subscribe should still succeed
        // (watches the parent dir).
        var (r, _) = subscribeFileFor(t, f, w);

        // Now create it.
        writeFile(f, "appeared");
        expectEventSequence(t, r, want((U, f)));
    });

    /// <summary>TestAtomicSaveFileWatch verifies atomic save detection through WatchFile.</summary>
    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestAtomicSaveFileWatch(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string target = Path.Combine(dir, "target.txt");
        writeFile(target, "v1");
        var (r, _) = subscribeFileFor(t, target, w);

        string tmp = target + ".tmp";
        writeFile(tmp, "v2");
        rename(tmp, target);
        var got = r.waitForEvent(r.deadline(), e => e.Path == target);
        got = filterEventsForPaths(got, target);
        if (got.Count == 0)
        {
            t.Fatal($"expected events for {target} after atomic save, got none");
        }
    });
}

/// <summary>watcher_test.go: replacement, atomic save and moved-in trees.</summary>
public sealed class WatcherReplaceTests
{
    private const EventKind U = EventKind.EventUpdate;
    private const EventKind D = EventKind.EventDelete;

    /// <summary>The retry loop of TestRecursiveMoveInPrePopulated, TestRecreateSubdirAndModify and TestReplaceParentDirWithDifferent.</summary>
    private static void nudgeUntilSeen(testingT t, recordingWatcher r, string inDir, string prefix, TimeSpan total, string what)
    {
        var deadline = DateTime.UtcNow + total;
        var allSeen = new List<Event>();
        string under = inDir + Path.DirectorySeparatorChar;
        for (int attempt = 0; DateTime.UtcNow < deadline; attempt++)
        {
            string f = Path.Combine(inDir, prefix + "-" + attempt + ".txt");
            writeFile(f, prefix == "deep" ? "hello" : "hi");
            var more = r.waitForEvent(TimeSpan.FromMilliseconds(750), e => e.Kind == U && e.Path.StartsWith(under, StringComparison.Ordinal));
            allSeen.AddRange(more);
            foreach (var e in more)
            {
                if (e.Kind == U && e.Path.StartsWith(under, StringComparison.Ordinal))
                {
                    return;
                }
            }
        }
        t.Fatal($"expected update for a file inside {what} (gave up after {total}), got {fmt(toWantEvents(allSeen))}");
    }

    /// <summary>TestRecursiveMoveInPrePopulated verifies that moving a pre-populated directory tree into a recursive watch detects changes in nested subdirs.</summary>
    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestRecursiveMoveInPrePopulated(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string outside = newTmpDir(t);

        // Build a tree outside the watched directory.
        string nested = Path.Combine(outside, "a", "b", "c");
        Directory.CreateDirectory(nested);

        var (r, _) = subscribeForOpts(t, dir, w, FsWatchUtil.WithRecursive());

        // Move the pre-populated tree into the watched directory.
        string dest = Path.Combine(dir, "tree");
        rename(outside, dest);
        // Consume the move-in events.
        r.drainQuiet(TimeSpan.FromMilliseconds(500));

        // Now modify a file deep inside the moved tree. There's a
        // race against the backend's recursive re-arm of the moved
        // subtree, so retry with fresh filenames until one surfaces
        // rather than betting on the first write being seen.
        string nestedDir = Path.Combine(dest, "a", "b", "c");
        nudgeUntilSeen(t, r, nestedDir, "deep", r.deadline(), "moved-in tree");
    });

    /// <summary>TestAtomicSave verifies that the "safe save" pattern (write tmp, rename over target) is detected as an update, not a delete+create or nothing.</summary>
    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestAtomicSave(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string target = Path.Combine(dir, "config.json");
        writeFile(target, "{\"v\":1}");
        var (r, _) = subscribeFor(t, dir, w);

        // Atomic save: write to temp, rename over target.
        string tmp = target + ".tmp";
        writeFile(tmp, "{\"v\":2}");
        rename(tmp, target);
        // Any event for target proves the atomic save was observed.
        var got = r.waitForEvent(r.deadline(), e => e.Path == target);
        got = filterEventsForPaths(got, target);
        if (got.Count == 0)
        {
            t.Fatal($"expected events for {target} after atomic save, got none");
        }
    });

    /// <summary>TestReplaceDirWithFile verifies that replacing a directory with a file of the same name emits appropriate events.</summary>
    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestReplaceDirWithFile(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string child = Path.Combine(dir, "child");
        Directory.CreateDirectory(child);
        var (r, _) = subscribeFor(t, dir, w);

        remove(child);
        writeFile(child, "now a file");

        var got = r.waitForEvent(r.deadline(), e => e.Path == child);
        got = filterEventsForPaths(got, child);
        if (got.Count == 0)
        {
            t.Fatal($"expected events for dir->file replacement at {child}, got none");
        }
    });

    /// <summary>TestRecreateSubdirAndModify verifies that after deleting and recreating a subdirectory, changes inside it are still detected.</summary>
    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestRecreateSubdirAndModify(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string sub = Path.Combine(dir, "sub");
        Directory.CreateDirectory(sub);
        string inner = Path.Combine(sub, "file.txt");
        writeFile(inner, "v1");
        var (r, _) = subscribeFor(t, dir, w);

        // Delete the subdirectory tree.
        removeAll(sub);
        r.drainQuiet(TimeSpan.FromMilliseconds(500));

        // Recreate the same path.
        Directory.CreateDirectory(sub);

        // Give the backend a chance to observe the FAN_CREATE /
        // IN_CREATE / compareDir on the parent and install its watch
        // on the new sub inode BEFORE we write inside it.
        Thread.Sleep(150);

        // Keep nudging with a fresh file until one surfaces.
        nudgeUntilSeen(t, r, sub, "attempt", r.deadline() * 2, "recreated sub");
    });

    /// <summary>
    /// TestReplaceParentDirWithDifferent verifies that replacing a subtree with a different pre-populated directory of
    /// the same name still detects changes inside the new tree.
    /// </summary>
    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestReplaceParentDirWithDifferent(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        string dir = newTmpDir(t);
        string sub = Path.Combine(dir, "pkg");
        Directory.CreateDirectory(Path.Combine(sub, "old"));
        writeFile(Path.Combine(sub, "old", "a.txt"), "a");
        var (r, _) = subscribeFor(t, dir, w);

        // Replace: remove old tree, create new tree at same path.
        removeAll(sub);
        Directory.CreateDirectory(Path.Combine(sub, "new"));
        writeFile(Path.Combine(sub, "new", "b.txt"), "b");
        r.drainQuiet(TimeSpan.FromMilliseconds(500));

        // Now modify something inside the replaced tree. The same
        // "watch may not yet be armed on the replaced subtree" race
        // applies as TestRecreateSubdirAndModify; retry with fresh
        // filenames.
        string newDir = Path.Combine(sub, "new");
        nudgeUntilSeen(t, r, newDir, "attempt", r.deadline(), "replaced tree");
    });

    /// <summary>
    /// TestRoundTripRename renames a file away and back within a short window. The net result is that the file is
    /// unchanged, but we should see at least some events (coalescing may merge them).
    /// </summary>
    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestRoundTripRename(string watcher) => runForEachWatcher(watcher, (t, w) =>
    {
        if (ReferenceEquals(w, FsWatchUtil.Kqueue()))
        {
            t.Skip("kqueue fd-based tracking delivers stale delete before parent NOTE_WRITE reconciles");
        }
        string dir = newTmpDir(t);
        string orig = Path.Combine(dir, "data.txt");
        writeFile(orig, "content");
        var (r, _) = subscribeFor(t, dir, w);

        string tmp = Path.Combine(dir, "data.txt.bak");
        rename(orig, tmp);
        rename(tmp, orig);
        // Either some events or zero events (coalesced to no-op) are
        // both acceptable. As long as a subsequent update follows a
        // transient delete, the watcher correctly recovered.
        var got = r.gatherUntilQuiet(r.deadline(), TimeSpan.FromMilliseconds(500));
        got = filterEventsForPaths(got, orig);
        bool hasDelete = containsEvent(got, D, orig);
        bool hasUpdate = containsEvent(got, U, orig);
        if (hasDelete && !hasUpdate)
        {
            t.Fatal($"round-trip rename left a stale delete without recovery for {orig}; events: {fmt(toWantEvents(got))}");
        }
    });
}

[CollectionDefinition(nameof(FsWatchSequentialCollection), DisableParallelization = true)]
public sealed class FsWatchSequentialCollection;

/// <summary>Go: TestSubscribeNoGoroutineLeak (not parallel: goroutine counting requires sequential execution).</summary>
[Collection(nameof(FsWatchSequentialCollection))]
public sealed class WatcherLeakTests
{
    /// <summary>
    /// Go counts goroutines (runtime.NumGoroutine); goroutines are threads here (GoRoutine.Go), so the port counts the
    /// process's threads, in a collection that runs alone.
    /// </summary>
    private static int numGoroutine() => System.Diagnostics.Process.GetCurrentProcess().Threads.Count;

    [Theory, MemberData(nameof(WatcherNames), MemberType = typeof(FsWatchTestUtil))]
    public void TestSubscribeNoGoroutineLeak(string watcher)
    {
        var b = availableWatchers.Find(x => x.Name() == watcher);
        Assert.SkipWhen(b == null, "no fswatch backend is available on this platform");
        run(t =>
        {
            string dir = newTmpDir(t);
            // Warm up: trigger any lazy singleton init (backend,
            // debouncer) so it doesn't inflate the post-loop count.
            var (warmup, err) = b.WatchDirectory(dir, (_, _) => { });
            if (err != null)
            {
                t.Fatal(err.Message);
            }
            err = warmup.Close();
            if (err != null)
            {
                t.Fatal(err.Message);
            }
            GC.Collect();
            Thread.Sleep(100);

            int baseline = numGoroutine();
            for (int i = 0; i < 8; i++)
            {
                var r = new recordingWatcher(t);
                var (sub, serr) = b.WatchDirectory(dir, r.callback);
                if (serr != null)
                {
                    t.Fatal(serr.Message);
                }
                serr = sub.Close();
                if (serr != null)
                {
                    t.Fatal(serr.Message);
                }
            }
            // Allow lazy backend/debounce shutdown to settle.
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
            while (DateTime.UtcNow < deadline)
            {
                GC.Collect();
                if (numGoroutine() <= baseline + 2)
                {
                    return;
                }
                Thread.Sleep(50);
            }
            t.Fatal($"goroutine leak: baseline={baseline} now={numGoroutine()}");
        });
    }
}
