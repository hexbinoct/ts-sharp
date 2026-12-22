// Ported from TypeScript v7.1.2: tsc/internal/fswatch/fanotify_linux_test.go, fallback_test.go, walkdir_test.go and
// windows_test.go.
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

/// <summary>fanotify_linux_test.go (//go:build linux).</summary>
public sealed class FanotifyTests
{
    private static void requireLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "fanotify is Linux-only (//go:build linux)");

    [Fact]
    public void TestLinuxFanotifyShutdownBeforeStart()
    {
        requireLinux();
        fanotifyBackend.newFanotifyBackend(false).shutdown();
    }

    [Fact]
    public void TestLinuxFanotifyBackendSelection()
    {
        requireLinux();
        Assert.SkipUnless(fanotifyBackend.fanotifyAvailable(), "fanotify not available");
        var (impl, err) = FsWatchUtil.fanotifyWatcher.getImpl();
        Assert.Null(err);
        Assert.IsType<fanotifyBackend>(impl);
    }

    [Fact]
    public void TestLinuxFanotifySubscribeCleansUpAfterMarkFailure()
    {
        requireLinux();
        run(t =>
        {
            string dir = newTmpDir(t);
            var w = newDirectWatcher(t, dir);
            var b = fanotifyBackend.newFanotifyBackend(false);

            var err = b.subscribe(w);
            var (werr, ok) = GoErrors.AsType<dirWatchError>(err);
            if (!ok)
            {
                t.Fatal($"subscribe error = {err?.Message}, want *dirWatchError");
                return;
            }
            if (werr.dirWatch != w)
            {
                t.Fatal("dirWatchError dirWatch is not the subscribed dirWatch");
            }
            if (b.subscriptions.Count != 0)
            {
                t.Fatal($"subscriptions not cleaned up: {b.subscriptions.Count} remaining");
            }
        });
    }

    [Fact]
    public void TestLinuxFanotifyParseDfidNameRoundTrip()
    {
        requireLinux();
        run(t =>
        {
            string dir = newTmpDir(t);
            var (handleType, handle, errno) = fanotifyBackend.nameToHandleAt(fanotifyBackend.AT_FDCWD, dir, 0);
            if (errno != 0)
            {
                t.Skip("NameToHandleAt not supported: errno " + errno);
            }
            var (fsid0, fsid1, serrno) = fanotifyBackend.statfsFsid(dir);
            if (serrno != 0)
            {
                t.Fatal("statfs: errno " + serrno);
            }
            var key = fanotifyHandleKey.makeFanotifyHandleKey(fsid0, fsid1, handleType, handle);
            if (key.handle == "")
            {
                t.Fatal("empty handle bytes");
            }
            var (handleType2, handle2, errno2) = fanotifyBackend.nameToHandleAt(fanotifyBackend.AT_FDCWD, dir, 0);
            if (errno2 != 0)
            {
                t.Fatal("NameToHandleAt: errno " + errno2);
            }
            var key2 = fanotifyHandleKey.makeFanotifyHandleKey(fsid0, fsid1, handleType2, handle2);
            if (key != key2)
            {
                t.Fatal($"handle keys differ for same path:\n  1: {key}\n  2: {key2}");
            }
        });
    }

    [Fact]
    public void TestFanotifyCrossWatcherSameFs_Modify()
    {
        requireLinux();
        Assert.SkipUnless(fanotifyBackend.fanotifyAvailable(), "fanotify not available");
        run(t =>
        {
            string dirA = newTmpDir(t), dirB = newTmpDir(t);
            string pathA = Path.Combine(dirA, "child");
            string pathB = Path.Combine(dirB, "child");
            foreach (string p in new[] { pathA, pathB })
            {
                writeFile(p, "initial");
            }
            var (rA, _) = subscribeFor(t, dirA, FsWatchUtil.Fanotify());
            var (rB, _) = subscribeFor(t, dirB, FsWatchUtil.Fanotify());

            writeFile(pathA, "changed");
            expectContains(t, rA, EventKind.EventUpdate, pathA);

            var gotB = rB.drainQuiet(TimeSpan.FromMilliseconds(200));
            if (gotB.Count != 0)
            {
                t.Fatal("watcher B got phantom events: " + fmt(toWantEvents(gotB)));
            }
        });
    }

    private static readonly errnoError EOPNOTSUPP = new("operation not supported", 95);
    private static readonly errnoError ENODEV = new("no such device", 19);
    private static readonly errnoError EXDEV = new("invalid cross-device link", 18);
    private static readonly errnoError EACCES = new("permission denied", 13);

    [Fact]
    public void TestLinuxFanotifyMaybeWrapUnsupportedFilesystem()
    {
        requireLinux();
        // Errnos that indicate the filesystem cannot support fanotify FID-based
        // watching are tagged with ErrFilesystemUnsupported so higher layers can
        // fall back to inotify (issue #63646).
        foreach (var errno in new[] { EOPNOTSUPP, ENODEV, EXDEV })
        {
            foreach (var err in new[] { errno, GoErrors.Errorf("name_to_handle_at: " + errno.Message, errno) })
            {
                var wrapped = fanotifyBackend.maybeWrapUnsupportedFilesystem(err);
                Assert.True(GoErrors.Is(wrapped, FsWatchUtil.ErrFilesystemUnsupported), $"expected {err.Message} to be tagged ErrFilesystemUnsupported");
                Assert.True(GoErrors.Is(wrapped, errno), $"expected wrapped error to still unwrap to {errno.Message}");
            }
        }

        // Unrelated errnos are returned unchanged.
        var other = fanotifyBackend.maybeWrapUnsupportedFilesystem(EACCES);
        Assert.False(GoErrors.Is(other, FsWatchUtil.ErrFilesystemUnsupported), "EACCES should not be tagged ErrFilesystemUnsupported");
    }

    [Fact]
    public void TestLinuxFanotifyMarkENODEVTagged()
    {
        requireLinux();
        // On NTFS mounted via fuseblk, fanotify_mark itself fails with ENODEV
        // ("no such device") — the bare errno, with no name_to_handle_at wrapping
        // (issue #63678). markDir passes that straight to
        // maybeWrapUnsupportedFilesystem, so it must be tagged and drive the inotify
        // fallback just like the EOPNOTSUPP case.
        var err = fanotifyBackend.maybeWrapUnsupportedFilesystem(ENODEV);
        Assert.True(GoErrors.Is(err, FsWatchUtil.ErrFilesystemUnsupported), "bare ENODEV from fanotify_mark should be tagged ErrFilesystemUnsupported");
        Assert.True(GoErrors.Is(err, ENODEV), "tagged error should still unwrap to ENODEV");
    }

    [Fact]
    public void TestLinuxFanotifyUnsupportedTagSurvivesDirWatchError()
    {
        requireLinux();
        // Closes the loop between maybeWrapUnsupportedFilesystem and the higher
        // layers: the tag must survive the exact wrapping that markDir + subscribe
        // apply (fmt.Errorf with %w, then dirWatchError) so that errors.Is still
        // finds ErrFilesystemUnsupported at the WatchDirectories boundary.
        var inner = fanotifyBackend.maybeWrapUnsupportedFilesystem(GoErrors.Errorf("name_to_handle_at: " + EOPNOTSUPP.Message, EOPNOTSUPP));
        Exception subErr = new dirWatchError(GoErrors.Errorf("fanotify_mark on '/x' failed: " + inner.Message, inner), null);

        Assert.True(GoErrors.Is(subErr, FsWatchUtil.ErrFilesystemUnsupported), "ErrFilesystemUnsupported did not survive dirWatchError wrapping");
        Assert.True(GoErrors.Is(subErr, EOPNOTSUPP), "underlying errno did not survive dirWatchError wrapping");
    }
}

/// <summary>fallback_test.go.</summary>
public sealed class FallbackWatcherTests
{
    private sealed class fakeFallbackWatch(fakeFallbackWatcher watcher, string dir) : Watch
    {
        public Exception Close()
        {
            lock (watcher.mu)
            {
                watcher.closed.Add(dir);
            }
            return null;
        }
    }

    private sealed class fakeFallbackWatcher : Watcher
    {
        internal readonly object mu = new();
        internal string name;
        internal Exception failWith;
        internal Func<string, bool> failDir;
        internal readonly List<string> watched = [];
        internal readonly List<string> closed = [];

        public string Name() => name;

        public bool Available() => true;

        public bool HasFastRecursiveBackend() => false;

        private bool shouldFail(string dir) => failWith != null && (failDir == null || failDir(dir));

        public (Watch watch, Exception err) WatchDirectory(string dir, WatchCallback fn, params WatchOption[] opts)
        {
            lock (mu)
            {
                if (shouldFail(dir))
                {
                    return (null, GoErrors.Errorf(name + ": " + failWith.Message, failWith));
                }
                watched.Add(dir);
                return (new fakeFallbackWatch(this, dir), null);
            }
        }

        public (Watch[] watches, Exception err) WatchDirectories(WatchDirectoryRequest[] requests)
        {
            lock (mu)
            {
                foreach (var request in requests)
                {
                    if (shouldFail(request.Dir))
                    {
                        return (null, GoErrors.Errorf(name + ": " + failWith.Message, failWith));
                    }
                }
                var watches = new Watch[requests.Length];
                for (int i = 0; i < requests.Length; i++)
                {
                    watched.Add(requests[i].Dir);
                    watches[i] = new fakeFallbackWatch(this, requests[i].Dir);
                }
                return (watches, null);
            }
        }

        public (Watch watch, Exception err) WatchFile(string path, WatchCallback fn) => WatchDirectory(path, fn);

        internal List<string> watchedDirs()
        {
            lock (mu)
            {
                var dirs = new List<string>(watched);
                dirs.Sort(StringComparer.Ordinal);
                return dirs;
            }
        }

        internal List<string> closedDirs()
        {
            lock (mu)
            {
                var dirs = new List<string>(closed);
                dirs.Sort(StringComparer.Ordinal);
                return dirs;
            }
        }
    }

    private static WatchDirectoryRequest req(string dir) => new() { Dir = dir, Callback = (_, _) => { } };

    [Fact]
    public void TestFallbackWatcherRoutesUnsupportedDirectories()
    {
        var primary = new fakeFallbackWatcher
        {
            name = "fanotify",
            failWith = FsWatchUtil.ErrFilesystemUnsupported,
            failDir = dir => dir.StartsWith("/mnt/fuse", StringComparison.Ordinal),
        };
        var secondary = new fakeFallbackWatcher { name = "inotify" };
        var watcher = new fallbackWatcher(primary, secondary);

        var (watches, err) = watcher.WatchDirectories([req("/project"), req("/project/src"), req("/mnt/fuse/deps"), req("/mnt/fuse/deps/a")]);
        Assert.Null(err);
        try
        {
            Assert.Equal(["/project", "/project/src"], primary.watchedDirs());
            Assert.Equal(["/mnt/fuse/deps", "/mnt/fuse/deps/a"], secondary.watchedDirs());
        }
        finally
        {
            foreach (var watch in watches)
            {
                watch.Close();
            }
        }
    }

    [Fact]
    public void TestFallbackWatcherDoesNotFallbackForUnrelatedError()
    {
        var primary = new fakeFallbackWatcher { name = "fanotify", failWith = FsWatchUtil.ErrUnavailable };
        var secondary = new fakeFallbackWatcher { name = "inotify" };
        var watcher = new fallbackWatcher(primary, secondary);

        var (_, err) = watcher.WatchDirectory("/project", (_, _) => { });
        Assert.True(GoErrors.Is(err, FsWatchUtil.ErrUnavailable), $"WatchDirectory error = {err?.Message}, want ErrUnavailable");
        Assert.Empty(secondary.watchedDirs());
    }

    [Fact]
    public void TestFallbackWatcherDoesNotUseSecondaryOnHappyPath()
    {
        var primary = new fakeFallbackWatcher { name = "fanotify" };
        var secondary = new fakeFallbackWatcher { name = "inotify", failWith = GoErrors.New("secondary should not be used") };
        var watcher = new fallbackWatcher(primary, secondary);

        var (watches, err) = watcher.WatchDirectories([req("/project"), req("/project/src")]);
        Assert.Null(err);
        try
        {
            Assert.Empty(secondary.watchedDirs());
        }
        finally
        {
            foreach (var watch in watches)
            {
                watch.Close();
            }
        }
    }

    [Fact]
    public void TestFallbackWatcherRollsBackRoutedWatchesOnFailure()
    {
        var primary = new fakeFallbackWatcher
        {
            name = "fanotify",
            failWith = FsWatchUtil.ErrFilesystemUnsupported,
            failDir = dir => dir != "/project",
        };
        var secondary = new fakeFallbackWatcher
        {
            name = "inotify",
            failWith = FsWatchUtil.ErrUnavailable,
            failDir = dir => dir == "/broken",
        };
        var watcher = new fallbackWatcher(primary, secondary);

        var (_, err) = watcher.WatchDirectories([req("/project"), req("/mnt/fuse"), req("/broken")]);
        Assert.True(GoErrors.Is(err, FsWatchUtil.ErrUnavailable), $"WatchDirectories error = {err?.Message}, want ErrUnavailable");
        Assert.Equal(["/project"], primary.closedDirs());
        Assert.Equal(["/mnt/fuse"], secondary.closedDirs());
    }

    [Fact]
    public void TestFanotifyUsesInternalInotifyFallback()
    {
        var fallback = Assert.IsType<fallbackWatcher>(FsWatchUtil.Fanotify());
        Assert.Same(FsWatchUtil.fanotifyWatcher, fallback.primary);
        Assert.Same(FsWatchUtil.inotifyWatcher, fallback.secondary);
    }
}

/// <summary>walkdir_test.go: each test runs against walkDir ("native") and walkDirGeneric ("generic").</summary>
public sealed class WalkDirTests
{
    public static TheoryData<string> Walkers() => ["native", "generic"];

    private static Func<string, bool, Func<string, bool, Exception>, Exception> walker(string name) =>
        name == "native" ? FsWatchUtil.walkDir : FsWatchUtil.walkDirGeneric;

    [Theory, MemberData(nameof(Walkers))]
    public void TestWalkDirDoesNotFollowSymlinkedDir(string impl) => run(t =>
    {
        var walk = walker(impl);
        string root = newTmpDir(t);
        string target = Path.Combine(t.TempDir(), "target");
        Directory.CreateDirectory(target);
        writeFile(Path.Combine(target, "child"), "hidden");

        string link = Path.Combine(root, "link");
        makeDirSymlink(t, target, link);

        var found = new Dictionary<string, bool>();
        var err = walk(root, true, (path, isDir) =>
        {
            found[path] = isDir;
            return null;
        });
        if (err != null)
        {
            t.Fatal(err.Message);
        }
        if (!found.TryGetValue(link, out bool isDir))
        {
            t.Fatal($"symlink {link} missing from walk");
        }
        if (isDir)
        {
            t.Fatal($"symlink {link} was treated as a directory");
        }
        if (found.ContainsKey(Path.Combine(link, "child")))
        {
            t.Fatal("walkDir followed symlinked directory");
        }
    });

    [Theory, MemberData(nameof(Walkers))]
    public void TestWalkDirDoesNotFollowRootSymlinkedDir(string impl) => run(t =>
    {
        var walk = walker(impl);
        string root = newTmpDir(t);
        string target = Path.Combine(t.TempDir(), "target");
        Directory.CreateDirectory(target);

        string link = Path.Combine(root, "link");
        makeDirSymlink(t, target, link);

        if (walk(link, true, null) == null)
        {
            t.Fatal("expected error for root symlinked directory");
        }
    });

    [Theory, MemberData(nameof(Walkers))]
    public void TestWalkDirIgnoresUnreadableSubdir(string impl) => run(t =>
    {
        var walk = walker(impl);
        if (OperatingSystem.IsWindows() || OperatingSystem.IsBrowser() || OperatingSystem.IsWasi())
        {
            t.Skip("directory permission bits are not enforced on this OS");
        }
        if (Environment.IsPrivilegedProcess)
        {
            t.Skip("root can read directories regardless of mode bits");
        }

        string root = newTmpDir(t);
        string denied = Path.Combine(root, "denied");
        Directory.CreateDirectory(denied);
        string child = Path.Combine(denied, "child");
        writeFile(child, "hidden");
        chmod(denied, UnixFileMode.None);
        t.Cleanup(() => chmod(denied, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));

        var found = new Dictionary<string, bool>();
        var err = walk(root, true, (path, isDir) =>
        {
            found[path] = isDir;
            return null;
        });
        if (err != null)
        {
            t.Fatal(err.Message);
        }
        if (found.ContainsKey(denied))
        {
            t.Fatal($"unreadable directory should be ignored, found {denied}");
        }
        if (found.ContainsKey(child))
        {
            t.Fatal($"unreadable child should be ignored, found {child}");
        }
    });

    [Theory, MemberData(nameof(Walkers))]
    public void TestWalkDirMissingDir(string impl) => run(t =>
    {
        string dir = Path.Combine(t.TempDir(), "nonexistent");
        if (walker(impl)(dir, true, null) == null)
        {
            t.Fatal("expected error for missing directory");
        }
    });

    [Theory, MemberData(nameof(Walkers))]
    public void TestWalkDirNotADir(string impl) => run(t =>
    {
        string f = Path.Combine(t.TempDir(), "file");
        writeFile(f, "x");
        if (walker(impl)(f, true, null) == null)
        {
            t.Fatal("expected error for non-directory");
        }
    });

    [Theory, MemberData(nameof(Walkers))]
    public void TestWalkDirEntries(string impl) => run(t =>
    {
        string root = newTmpDir(t);
        writeFile(Path.Combine(root, "a.txt"), "a");
        string sub = Path.Combine(root, "sub");
        Directory.CreateDirectory(sub);
        writeFile(Path.Combine(sub, "b.txt"), "b");

        var found = new Dictionary<string, bool>();
        var err = walker(impl)(root, true, (path, isDir) =>
        {
            found[path] = isDir;
            return null;
        });
        if (err != null)
        {
            t.Fatal(err.Message);
        }
        if (!found.ContainsKey(Path.Combine(root, "a.txt")))
        {
            t.Fatal("missing a.txt");
        }
        if (!found.ContainsKey(sub))
        {
            t.Fatal("missing sub/");
        }
        if (!found.ContainsKey(Path.Combine(sub, "b.txt")))
        {
            t.Fatal("missing sub/b.txt");
        }
    });

    [Theory, MemberData(nameof(Walkers))]
    public void TestWalkDirCallback(string impl) => run(t =>
    {
        string root = newTmpDir(t);
        string sub = Path.Combine(root, "sub");
        Directory.CreateDirectory(sub);
        writeFile(Path.Combine(sub, "f.txt"), "f");

        var dirs = new List<string>();
        var files = new List<string>();
        var err = walker(impl)(root, true, (path, isDir) =>
        {
            (isDir ? dirs : files).Add(path);
            return null;
        });
        if (err != null)
        {
            t.Fatal(err.Message);
        }
        if (dirs.Count < 2)
        {
            t.Fatal($"expected at least 2 dirs (root + sub), got {dirs.Count}: {string.Join(", ", dirs)}");
        }
        if (files.Count < 1)
        {
            t.Fatal($"expected at least 1 file, got {files.Count}");
        }
    });

    [Theory, MemberData(nameof(Walkers))]
    public void TestWalkDirCallbackError(string impl) => run(t =>
    {
        string root = newTmpDir(t);
        writeFile(Path.Combine(root, "a.txt"), "a");

        var sentinel = GoErrors.New("stop");
        var err = walker(impl)(root, true, (_, _) => sentinel);
        if (!GoErrors.Is(err, sentinel))
        {
            t.Fatal($"expected sentinel error, got {err?.Message}");
        }
    });
}
