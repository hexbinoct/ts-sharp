// Ported from TypeScript v7.1.2: tsc/internal/fswatch/kqueue_test.go (//go:build darwin || freebsd || openbsd ||
// netbsd || dragonfly) and windows_test.go (//go:build windows). Both skip on other OSes.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using TsSharp.Core;
using TsSharp.FsWatch;
using Xunit;
using static TsSharp.Tests.FsWatch.FsWatchTestUtil;

namespace TsSharp.Tests.FsWatch;

/// <summary>kqueue_test.go. These control descriptor reuse within the process, so they run alone (Go: not parallel).</summary>
[Collection(nameof(FsWatchSequentialCollection))]
public sealed class KqueueTests
{
    private const ushort EV_DISABLE = 0x0008;
    private const int EBADF = 9;

    private static void requireKqueue() =>
        Assert.SkipUnless(kqueueSys.supported(), "kqueue runs on macOS and the BSDs (//go:build darwin || freebsd || openbsd || netbsd || dragonfly)");

    private static (Watcher w, kqueueBackend impl) newTestKqueueWatcher(testingT t)
    {
        var impl = new kqueueBackend();
        t.Cleanup(impl.shutdown);
        return (new fsWatcher("kqueue") { factory = () => impl }, impl);
    }

    private static FileStream openKqueueTestFile(testingT t, string path)
    {
        var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite);
        t.Cleanup(file.Dispose);
        return file;
    }

    private static int fd(FileStream f) => (int)f.SafeFileHandle.DangerousGetHandle();

    /// <summary>
    /// Find the descriptor opened by a subscription using its inode, not backend bookkeeping. The caller keeps a file
    /// open below the subscription's fds.
    /// </summary>
    private static int kqueueTestDescriptor(testingT t, string path, int lower)
    {
        using var upper = new FileStream("/dev/null", FileMode.Open, FileAccess.Read);
        var (want, err) = kqueueSys.stat(path);
        if (err != null)
        {
            t.Fatal(err.Message);
        }
        int found = -1;
        for (int i = lower + 1; i < fd(upper); i++)
        {
            var (st, serr) = kqueueSys.fstat(i);
            if (serr == null && st.device == want.device && st.inode == want.inode)
            {
                if (found != -1)
                {
                    t.Fatal("multiple descriptors for " + path);
                }
                found = i;
            }
        }
        if (found == -1)
        {
            t.Fatal("no descriptor for " + path);
        }
        return found;
    }

    private static void requireKqueueDescriptorClosed(testingT t, int descriptor)
    {
        var (_, err) = kqueueSys.fstat(descriptor);
        if (err == null || err.errno != EBADF)
        {
            t.Error($"descriptor {descriptor} was not released: {err?.Message}");
        }
    }

    [Theory]
    [InlineData("close-watch")]
    [InlineData("shutdown")]
    public void TestKqueueReplacedFileDescriptorLifetime(string name)
    {
        requireKqueue();
        bool shutdown = name == "shutdown";
        run(t =>
        {
            var (w, impl) = newTestKqueueWatcher(t);
            string root = newTmpDir(t);
            // Start the backend before reserving a lower descriptor slot.
            var (_, anchor) = subscribeFor(t, newTmpDir(t), w);
            string dir = Path.Combine(root, "watched");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "file");
            string replacement = Path.Combine(root, "replacement");
            foreach (string p in new[] { path, replacement })
            {
                writeFile(p, "before");
            }
            var spare = openKqueueTestFile(t, Path.Combine(root, "spare"));
            int spareFD = fd(spare);
            var (rec, sub) = subscribeFor(t, dir, w);
            int oldFD = kqueueTestDescriptor(t, path, spareFD);

            // Atomic replacement must rewatch the new inode. Freeing a lower
            // slot ensures the rewatch cannot retain the old fd number.
            spare.Dispose();
            rename(replacement, path);
            expectContains(t, rec, EventKind.EventUpdate, path);
            int currentFD = kqueueTestDescriptor(t, path, spareFD - 1);
            if (currentFD == oldFD)
            {
                t.Fatal("replacement did not reuse the lower descriptor slot");
            }
            writeFile(path, "after");
            expectContains(t, rec, EventKind.EventUpdate, path);

            // Put an unrelated live file in the old descriptor slot.
            FileStream reused;
            while (true)
            {
                var file = openKqueueTestFile(t, Path.Combine(root, "unrelated"));
                if (fd(file) > oldFD)
                {
                    t.Fatal("old descriptor is still in use");
                }
                if (fd(file) == oldFD)
                {
                    reused = file;
                    break;
                }
            }
            if (shutdown)
            {
                impl.shutdown();
            }
            else
            {
                var cerr = sub.Close();
                if (cerr != null)
                {
                    t.Fatal(cerr.Message);
                }
            }
            try
            {
                reused.Write("still open"u8);
                reused.Flush();
            }
            catch (IOException e)
            {
                t.Error("closing the watch closed an unrelated file: " + e.Message);
            }
            requireKqueueDescriptorClosed(t, currentFD);
            if (sub.Close() is { } err1)
            {
                t.Fatal(err1.Message);
            }
            if (anchor.Close() is { } err2)
            {
                t.Fatal(err2.Message);
            }
        });
    }

    [Theory]
    [InlineData("delete")]
    [InlineData("rename")]
    public void TestKqueueRootReplacementDescriptorLifetime(string name)
    {
        requireKqueue();
        bool doRename = name == "rename";
        run(t =>
        {
            var (w, _) = newTestKqueueWatcher(t);
            string root = newTmpDir(t);
            string dir = Path.Combine(root, "watched");
            Directory.CreateDirectory(dir);
            var (parentRec, parent) = subscribeFor(t, root, w);
            string unrelated = newTmpDir(t);
            var lower = openKqueueTestFile(t, Path.Combine(unrelated, "lower"));
            var terminated = new BlockingQueue();
            var (sub, err) = w.WatchDirectory(dir, (_, e) =>
            {
                if (e != null)
                {
                    terminated.TryPost(e);
                }
            });
            if (err != null)
            {
                t.Fatal(err.Message);
            }
            t.Cleanup(() => sub.Close());
            int oldFD = kqueueTestDescriptor(t, dir, fd(lower));
            if (doRename)
            {
                rename(dir, Path.Combine(unrelated, "moved"));
            }
            else
            {
                remove(dir);
            }
            var terr = terminated.Take(watcherEventTimeout(t, w));
            if (terr == null)
            {
                t.Fatal("root watch did not terminate");
            }
            if (!GoErrors.Is(terr, FsWatchUtil.ErrWatchTerminated))
            {
                t.Fatal("unexpected root error: " + terr.Message);
            }
            expectContains(t, parentRec, EventKind.EventDelete, dir);
            requireKqueueDescriptorClosed(t, oldFD);
            if (sub.Close() is { } cerr)
            {
                t.Fatal(cerr.Message);
            }
            Directory.CreateDirectory(dir);
            expectContains(t, parentRec, EventKind.EventUpdate, dir);
            int parentFD = kqueueTestDescriptor(t, dir, -1);

            var lowerNew = openKqueueTestFile(t, Path.Combine(unrelated, "lower-new"));
            var (rec, replacementWatch) = subscribeFor(t, dir, w);
            int currentFD = kqueueTestDescriptor(t, dir, fd(lowerNew));
            if (parent.Close() is { } perr)
            {
                t.Fatal(perr.Message);
            }
            requireKqueueDescriptorClosed(t, parentFD);
            string file = Path.Combine(dir, "new-file");
            writeFile(file, "after");
            expectContains(t, rec, EventKind.EventUpdate, file);
            if (replacementWatch.Close() is { } rerr)
            {
                t.Fatal(rerr.Message);
            }
            requireKqueueDescriptorClosed(t, currentFD);
        });
    }

    /// <summary>Go: <c>make(chan error, 1)</c> with a non-blocking send.</summary>
    private sealed class BlockingQueue
    {
        private readonly object mu = new();
        private Exception value;

        internal void TryPost(Exception e)
        {
            lock (mu)
            {
                if (value == null)
                {
                    value = e;
                    Monitor.PulseAll(mu);
                }
            }
        }

        internal Exception Take(TimeSpan d)
        {
            var deadline = DateTime.UtcNow + d;
            lock (mu)
            {
                while (value == null)
                {
                    var left = deadline - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero)
                    {
                        return null;
                    }
                    Monitor.Wait(mu, left);
                }
                return value;
            }
        }
    }

    [Fact]
    public void TestKqueueSymlinkWatchSurvivesParentChange()
    {
        requireKqueue();
        run(t =>
        {
            var (w, _) = newTestKqueueWatcher(t);
            string root = newTmpDir(t);
            string target = newTmpDir(t);
            string link = Path.Combine(root, "link");
            Directory.CreateSymbolicLink(link, target);
            var (parentRec, parent) = subscribeFor(t, root, w);
            var (linkRec, _) = subscribeFor(t, link, w);

            string sibling = Path.Combine(root, "sibling");
            writeFile(sibling, "");
            expectContains(t, parentRec, EventKind.EventUpdate, sibling);
            string file = Path.Combine(target, "file");
            writeFile(file, "before parent close");
            expectContains(t, linkRec, EventKind.EventUpdate, Path.Combine(link, "file"));
            if (parent.Close() is { } err)
            {
                t.Fatal(err.Message);
            }
            writeFile(file, "after parent close");
            expectContains(t, linkRec, EventKind.EventUpdate, Path.Combine(link, "file"));
            if (linkRec.errCount() != 0)
            {
                t.Fatal("unchanged symlink watch received errors: " + string.Join(", ", linkRec.takeErrs().ConvertAll(e => e.Message)));
            }
        });
    }

    [Fact]
    public void TestKqueueUnopenedRecursiveEntryRemoval()
    {
        requireKqueue();
        run(t =>
        {
            var (w, _) = newTestKqueueWatcher(t);
            string root = newTmpDir(t);
            var (rec, _) = subscribeFor(t, root, w);
            string staging = Path.Combine(newTmpDir(t), "staging");
            Directory.CreateDirectory(staging);
            File.CreateSymbolicLink(Path.Combine(staging, "dangling"), Path.Combine(staging, "missing"));
            string destination = Path.Combine(root, "subtree");
            rename(staging, destination);
            string link = Path.Combine(destination, "dangling");
            expectContains(t, rec, EventKind.EventUpdate, link);
            remove(link);
            expectContains(t, rec, EventKind.EventDelete, link);
            writeFile(link, "replacement");
            expectContains(t, rec, EventKind.EventUpdate, link);
        });
    }

    [Fact]
    public void TestKqueueReplacementWatchBeforeParentDispatch()
    {
        requireKqueue();
        run(t =>
        {
            var (w, impl) = newTestKqueueWatcher(t);
            subscribeFor(t, newTmpDir(t), w);
            string root = newTmpDir(t);
            string child = Path.Combine(root, "child");
            Directory.CreateDirectory(child);
            var lower = openKqueueTestFile(t, Path.Combine(newTmpDir(t), "lower"));
            var (parentRec, _) = subscribeFor(t, root, w);
            int rootFD = kqueueTestDescriptor(t, root, fd(lower));
            int childFD = kqueueTestDescriptor(t, child, fd(lower));

            // Pause kernel event delivery while the public API subscribes to the
            // replacement. On macOS, EV_DISABLE and EV_ENABLE also set the watch's
            // event mask, so both pass the backend's full mask.
            foreach (int d in new[] { rootFD, childFD })
            {
                var change = new kqueueSys.kevent_t { ident = (ulong)d, filter = kqueueBackend.EVFILT_VNODE, flags = EV_DISABLE, fflags = kqueueBackend.kqueueVnodeFflags };
                if (kqueueSys.keventChange(impl.kq, change) is { } kerr)
                {
                    t.Fatal(kerr.Message);
                }
            }
            rename(child, Path.Combine(newTmpDir(t), "old-child"));
            Directory.CreateDirectory(child);
            var (childRec, _) = subscribeFor(t, child, w);
            var enable = new kqueueSys.kevent_t { ident = (ulong)rootFD, filter = kqueueBackend.EVFILT_VNODE, flags = kqueueBackend.EV_ENABLE, fflags = kqueueBackend.kqueueVnodeFflags };
            if (kqueueSys.keventChange(impl.kq, enable) is { } eerr)
            {
                t.Fatal(eerr.Message);
            }
            string barrier = Path.Combine(root, "barrier");
            writeFile(barrier, "");
            expectContains(t, parentRec, EventKind.EventUpdate, barrier);

            string file = Path.Combine(child, "file");
            writeFile(file, "replacement");
            expectContains(t, childRec, EventKind.EventUpdate, file);
            if (childRec.errCount() != 0)
            {
                t.Fatal("replacement watch received errors: " + string.Join(", ", childRec.takeErrs().ConvertAll(e => e.Message)));
            }
        });
    }

    [Theory]
    [InlineData("non-recursive")]
    [InlineData("recursive")]
    public void TestKqueueAncestorRenameTerminatesNestedWatch(string name)
    {
        requireKqueue();
        bool recursive = name == "recursive";
        run(t =>
        {
            var (w, _) = newTestKqueueWatcher(t);
            string root = newTmpDir(t);
            string ancestor = Path.Combine(root, "moved");
            string nested = Path.Combine(ancestor, "nested");
            string sibling = Path.Combine(root, "moved-other");
            foreach (string d in new[] { nested, sibling })
            {
                Directory.CreateDirectory(d);
                writeFile(Path.Combine(d, "file"), "before");
            }
            var opts = new List<WatchOption>();
            if (recursive)
            {
                opts.Add(FsWatchUtil.WithRecursive());
            }
            var (parentRec, parent) = subscribeForOpts(t, root, w, [.. opts]);
            var (nestedRec, nestedSub) = subscribeFor(t, nested, w);
            var (siblingRec, siblingSub) = subscribeFor(t, sibling, w);
            string destination = Path.Combine(newTmpDir(t), "renamed");
            rename(ancestor, destination);
            expectContains(t, parentRec, EventKind.EventDelete, ancestor);
            expectContains(t, nestedRec, EventKind.EventDelete, nested);
            bool terminated = nestedRec.takeErrs().Exists(e => GoErrors.Is(e, FsWatchUtil.ErrWatchTerminated));
            if (!terminated)
            {
                t.Fatal("nested watch did not receive ErrWatchTerminated");
            }

            writeFile(Path.Combine(destination, "nested", "file"), "after");
            var events = nestedRec.next(watcherEventTimeout(t, w));
            if (events != null && events.Count != 0)
            {
                t.Fatal("terminated watch delivered stale events: " + fmt(toWantEvents(events)));
            }
            if (nestedSub.Close() is { } e1)
            {
                t.Fatal(e1.Message);
            }
            if (nestedSub.Close() is { } e2)
            {
                t.Fatal(e2.Message);
            }

            string file = Path.Combine(root, "parent-file");
            writeFile(file, "parent");
            expectContains(t, parentRec, EventKind.EventUpdate, file);
            if (parent.Close() is { } e3)
            {
                t.Fatal(e3.Message);
            }
            string siblingFile = Path.Combine(sibling, "file");
            writeFile(siblingFile, "sibling");
            expectContains(t, siblingRec, EventKind.EventUpdate, siblingFile);
            if (siblingSub.Close() is { } e4)
            {
                t.Fatal(e4.Message);
            }
        });
    }
}

/// <summary>windows_test.go.</summary>
public sealed class WindowsBackendTests
{
    /// <summary>Not in Go. Windows cancels what a thread has asked for when it ends, and threads end more often here than in Go.</summary>
    [Fact]
    public void TestWatchOutlivesTheThreadThatStartedIt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "ReadDirectoryChangesW is Windows-only (//go:build windows)");
        run(t =>
        {
            string dir = newTmpDir(t);
            using var seen = new ManualResetEventSlim();
            Watch watch = null;
            Exception err = null;
            var thread = new Thread(() => (watch, err) = FsWatchUtil.Windows().WatchDirectory(dir, (_, _) => seen.Set()));
            thread.Start();
            thread.Join();
            Assert.Null(err);
            Thread.Sleep(200);
            File.WriteAllText(Path.Combine(dir, "a.ts"), "a");
            bool ok = seen.Wait(TimeSpan.FromSeconds(5));
            watch.Close();
            Assert.True(ok, "no event after the thread that started the watch had ended");
        });
    }

    [Fact]
    public unsafe void TestWindowsZeroByteCompletionReportsOverflow()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("ReadDirectoryChangesW is Windows-only (//go:build windows)");
            return;
        }
        var s = new windowsSubscription { dirWatch = new dirWatch { dir = @"C:\watch", physicalDir = @"C:\watch" } };
        var read = new windowsRead { buf = (byte*)NativeMemory.AllocZeroed(64), bufLen = 64 };
        try
        {
            Assert.False(s.processCompletion(0, read, 0), "processCompletion stopped the subscription");
            var err = s.dirWatch.events.getError();
            Assert.True(GoErrors.Is(err, FsWatchUtil.ErrOverflow), $"got error {err?.Message}, want {FsWatchUtil.ErrOverflow.Message}");
        }
        finally
        {
            NativeMemory.Free(read.buf);
            read.buf = null;
        }
    }
}
