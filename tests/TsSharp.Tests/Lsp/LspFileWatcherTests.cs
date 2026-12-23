// Ported from TypeScript v7.1.2: tsc/internal/lsp/lspwatcher/lspwatcher_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Core;
using TsSharp.FsWatch;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects.Logging;
using TsSharp.TsPath;
using TsSharp.Vfs.OsVfs;
using Xunit;
using FileSystemWatcher = TsSharp.Lsp.LsProto.FileSystemWatcher;

namespace TsSharp.Tests.Lsp;

public sealed class LspFileWatcherTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("lspwatcher").FullName;
    private readonly FakeBackend _backend = new();
    private readonly List<FileEvent> _events = [];
    private readonly LspFileWatcher _watcher;

    public LspFileWatcherTests() =>
        _watcher = new LspFileWatcher(OsVfsUtil.FS(), _backend, Collect, LoggingUtil.NewNopLogger());

    public void Dispose()
    {
        _watcher.Close();
        Directory.Delete(_directory, recursive: true);
    }

    private void Collect(FileEvent[] changes)
    {
        lock (_events) _events.AddRange(changes);
    }

    private bool Saw(FileChangeType type, string suffix = "")
    {
        lock (_events) return _events.Exists(e => e.Type == type && e.Uri.ToString().EndsWith(suffix, StringComparison.Ordinal));
    }

    private static void WaitFor(Func<bool> condition, string message) => Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(30)), "timed out waiting for " + message);

    private string At(string relative) => TsPathUtil.NormalizeSlashes(Path.Combine(_directory, relative));

    private string Root => TsPathUtil.NormalizeSlashes(_directory);

    private static FileSystemWatcher Glob(string pattern, WatchKind? kind = null) => new() { GlobPattern = pattern, Kind = kind };

    private static FileWatchEvent Update(string path) => new(TsPathUtil.RootedPathFromAbsolute(path), EventKind.EventUpdate);

    private static FileWatchEvent Delete(string path) => new(TsPathUtil.RootedPathFromAbsolute(path), EventKind.EventDelete);

    private sealed class FakeBackend : IWatcherBackend
    {
        private readonly Dictionary<string, (FileWatchCallback callback, int options)> _byDirectory = [];
        internal readonly Dictionary<string, Exception> FailDirectories = [];

        private sealed class Subscription(Action close) : IGoCloser
        {
            public Exception? Close()
            {
                close();
                return null;
            }
        }

        public (IGoCloser? subscription, Exception? err) WatchDirectory(RootedDirectoryPath dir, FileWatchCallback fn, params WatchOption[] opts)
        {
            string path = dir.AsString();
            lock (_byDirectory)
            {
                if (FailDirectories.TryGetValue(path, out Exception? err)) return (null, err);
                _byDirectory[path] = (fn, opts.Length);
            }
            return (new Subscription(() =>
            {
                lock (_byDirectory) _byDirectory.Remove(path);
            }), null);
        }

        internal string[] WatchedDirectories
        {
            get
            {
                lock (_byDirectory) return [.. _byDirectory.Keys];
            }
        }

        internal bool IsWatching(string directory) => Array.IndexOf(WatchedDirectories, directory) >= 0;

        internal int OptionCount(string directory)
        {
            lock (_byDirectory) return _byDirectory[directory].options;
        }

        internal void Emit(string directory, FileWatchEvent[] events, Exception? err = null)
        {
            FileWatchCallback callback;
            lock (_byDirectory) callback = _byDirectory[directory].callback;
            callback(events, err);
        }
    }

    [Fact]
    public void CreateChangeDelete()
    {
        var watcher = new LspFileWatcher(OsVfsUtil.FS(), Collect, LoggingUtil.NewNopLogger());
        try
        {
            Assert.Null(watcher.WatchFiles("test", [Glob(Root + "/**/*", WatchKind.Create | WatchKind.Change | WatchKind.Delete)]));
            Thread.Sleep(200);
            string file = Path.Combine(_directory, "a.ts");
            File.WriteAllText(file, "export {}");
            WaitFor(() => Saw(FileChangeType.Changed), "update event");
            File.Delete(file);
            WaitFor(() => Saw(FileChangeType.Deleted), "delete event");
            Assert.Null(watcher.UnwatchFiles("test"));
        }
        finally
        {
            watcher.Close();
        }
    }

    [Fact]
    public void KindFilter()
    {
        Assert.Null(_watcher.WatchFiles("test", [Glob(Root + "/**/*", WatchKind.Delete)]));
        _backend.Emit(Root, [Update(At("x.ts")), Delete(At("x.ts"))]);
        WaitFor(() => Saw(FileChangeType.Deleted), "delete event");
        lock (_events) Assert.All(_events, static e => Assert.Equal(FileChangeType.Deleted, e.Type));
    }

    [Theory]
    [InlineData("/abs/path/**/*", "/abs/path")]
    [InlineData("/abs/path/", "/abs/path")]
    [InlineData("/abs/path/?.ts", "/abs/path")]
    [InlineData("/abs/path/{a,b}/*", "/abs/path")]
    [InlineData("/abs/path/../shared/*", "/abs/shared")]
    public void RootFromGlob(string pattern, string want) => Assert.Equal(want, LspFileWatcher.rootFromGlob(pattern));

    [Theory]
    [InlineData("**/*", "/workspace/project")]
    [InlineData("src/**/*", "/workspace/project/src")]
    [InlineData("../shared/*", "/workspace/shared")]
    public void WatchRootFromRelativePattern(string pattern, string want)
    {
        var watcher = new FileSystemWatcher { GlobPattern = new RelativePattern { BaseUri = new URI("file:///workspace/project"), Pattern = pattern } };
        (RootedDirectoryPath root, bool ok) = LspFileWatcher.watchRoot(watcher);
        Assert.True(ok);
        Assert.Equal(want, root.AsString());
    }

    [Fact]
    public void BookkeepingAndOverflow()
    {
        FileSystemWatcher all = Glob(Root + "/**/*");
        Assert.Null(_watcher.WatchFiles("id", [all]));
        Assert.NotNull(_watcher.WatchFiles("id", [all])); // duplicate
        _backend.Emit(Root, [Update(At("a.ts"))], FsWatchUtil.ErrOverflow);
        WaitFor(() => Saw(FileChangeType.Changed), "events after overflow");
        Assert.NotNull(_watcher.UnwatchFiles("missing"));
        Assert.Null(_watcher.UnwatchFiles("id"));
        Assert.Null(_watcher.WatchFiles("id2", []));
        _watcher.Close();
        Assert.NotNull(_watcher.WatchFiles("id3", []));
    }

    [Fact]
    public void NonRecursiveGlobIsNotRecursive()
    {
        Directory.CreateDirectory(At("sub"));
        Assert.Null(_watcher.WatchFiles("id", [Glob(Root + "/**/*"), Glob(At("sub") + "/*")]));
        Assert.Equal(1, _backend.OptionCount(Root));
        Assert.Equal(0, _backend.OptionCount(At("sub")));
    }

    [Fact]
    public void RealBackendMissingThenCreate()
    {
        var watcher = new LspFileWatcher(OsVfsUtil.FS(), Collect, LoggingUtil.NewNopLogger());
        try
        {
            // Watch a directory that does not exist yet.
            Assert.Null(watcher.WatchFiles("test", [Glob(At("pkg") + "/*")]));
            Thread.Sleep(200);
            // The real backend's ancestor watch should fire, promote to the target, and
            // the file should ultimately surface.
            Directory.CreateDirectory(At("pkg"));
            File.WriteAllText(At("pkg/index.ts"), "export {}");
            WaitFor(() => Saw(FileChangeType.Created, "/pkg/index.ts") || Saw(FileChangeType.Changed, "/pkg/index.ts"), "event for file created in a previously-missing directory");
        }
        finally
        {
            watcher.Close();
        }
    }

    [Fact]
    public void MissingDirectoryTracksAncestor()
    {
        Assert.Null(_watcher.WatchFiles("id", [Glob(At("pkg") + "/*")]));
        // A missing target directory installs an ancestor watch on the nearest
        // existing ancestor (the base dir), not on the target.
        Assert.Equal([Root], _backend.WatchedDirectories);
        Assert.Null(_watcher.UnwatchFiles("id"));
        Assert.Empty(_backend.WatchedDirectories);
    }

    [Fact]
    public void MissingDirectoryPromotesOnCreate()
    {
        Assert.Null(_watcher.WatchFiles("id", [Glob(At("pkg") + "/*")]));
        // Create the target directory with a file, then notify the ancestor watch.
        Directory.CreateDirectory(At("pkg"));
        File.WriteAllText(At("pkg/index.ts"), "export {}");
        _backend.Emit(Root, [Update(At("pkg"))]);
        Assert.True(_backend.IsWatching(At("pkg")));
        // Synthetic creates must cover the target dir and its immediate child so
        // the session re-resolves files created before the watch was installed.
        WaitFor(() => Saw(FileChangeType.Created, "/pkg") && Saw(FileChangeType.Created, "/pkg/index.ts"), "synthetic create events for target and child");
    }

    [Fact]
    public void MultiLevelDescend()
    {
        Assert.Null(_watcher.WatchFiles("id", [Glob(At("a/b/c") + "/*")]));
        Assert.True(_backend.IsWatching(Root));
        // Reveal one path component at a time; the ancestor watch should descend.
        string parent = Root;
        foreach (string relative in (string[])["a", "a/b", "a/b/c"])
        {
            Directory.CreateDirectory(At(relative));
            _backend.Emit(parent, [Update(At(relative))]);
            Assert.Equal([At(relative)], _backend.WatchedDirectories);
            parent = At(relative);
        }
    }

    [Fact]
    public void AtomicTreeCreateRace()
    {
        Assert.Null(_watcher.WatchFiles("id", [Glob(At("a/b/c") + "/*")]));
        // The whole tree appears at once (e.g. an extraction/symlink). A single
        // notification on the base ancestor watch must descend all the way and
        // promote to the target in one reconcile pass.
        Directory.CreateDirectory(At("a/b/c"));
        _backend.Emit(Root, [Update(At("a"))]);
        Assert.Equal([At("a/b/c")], _backend.WatchedDirectories);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SyntheticCreateDepth(bool recursive)
    {
        Assert.Null(_watcher.WatchFiles("id", [Glob(At("pkg") + (recursive ? "/**/*" : "/*"))]));
        // Materialize the target with a nested file under a subdirectory.
        Directory.CreateDirectory(At("pkg/sub"));
        File.WriteAllText(At("pkg/top.ts"), "export {}");
        File.WriteAllText(At("pkg/sub/deep.ts"), "export {}");
        _backend.Emit(Root, [Update(At("pkg"))]);
        // Both modes must synthesize the immediate child. All come in one batch.
        WaitFor(() => Saw(FileChangeType.Created, "/pkg/top.ts"), "synthetic create for immediate child");
        // Only the recursive watch should synthesize the deep descendant.
        Assert.Equal(recursive, Saw(FileChangeType.Created, "/pkg/sub/deep.ts"));
    }

    [Fact]
    public void TerminatedFallsBackAndRecovers()
    {
        Directory.CreateDirectory(At("pkg"));
        Assert.Null(_watcher.WatchFiles("id", [Glob(At("pkg") + "/*")]));
        Assert.True(_backend.IsWatching(At("pkg")));

        // Delete the directory and deliver ErrWatchTerminated together with the
        // directory's own delete event (as the real backends do).
        Directory.Delete(At("pkg"));
        _backend.Emit(At("pkg"), [Delete(At("pkg"))], GoErrors.Join(FsWatchUtil.ErrWatchTerminated, GoErrors.New("removed")));
        // The delete must be forwarded, and the watch must fall back to watching
        // the ancestor.
        WaitFor(() => Saw(FileChangeType.Deleted, "/pkg"), "forwarded delete of terminated dir");
        Assert.Equal([Root], _backend.WatchedDirectories);

        // Recreate the directory; the ancestor watch must promote back to target.
        Directory.CreateDirectory(At("pkg"));
        _backend.Emit(Root, [Update(At("pkg"))]);
        Assert.Equal([At("pkg")], _backend.WatchedDirectories);
    }

    [Fact]
    public void GenuineFailureRollsBackForRetry()
    {
        // Inject a genuine backend failure for the existing directory.
        _backend.FailDirectories[Root] = GoErrors.New("too many open files");
        Assert.NotNull(_watcher.WatchFiles("id", [Glob(Root + "/*")]));
        // The id must have been rolled back so a retry can re-register cleanly
        // (rather than hitting the duplicate-id error).
        _backend.FailDirectories.Clear();
        Assert.Null(_watcher.WatchFiles("id", [Glob(Root + "/*")]));
        Assert.True(_backend.IsWatching(Root));
    }

    [Fact]
    public void WatchTerminatedDoesNotDropEvents()
    {
        Assert.Null(_watcher.WatchFiles("id", [Glob(Root + "/**/*")]));
        _backend.Emit(Root, [Update(At("b.ts"))], GoErrors.Join(FsWatchUtil.ErrWatchTerminated, GoErrors.New("simulated")));
        WaitFor(() => Saw(FileChangeType.Changed), "events with watch-terminated error");
    }

    private sealed class BlockingBackend : IWatcherBackend
    {
        internal readonly ManualResetEventSlim Entered = new(), Release = new();
        internal int Open;

        private sealed class Subscription(BlockingBackend backend) : IGoCloser
        {
            public Exception? Close()
            {
                Interlocked.Decrement(ref backend.Open);
                return null;
            }
        }

        public (IGoCloser? subscription, Exception? err) WatchDirectory(RootedDirectoryPath dir, FileWatchCallback fn, params WatchOption[] opts)
        {
            Entered.Set();
            Release.Wait();
            Interlocked.Increment(ref Open);
            return (new Subscription(this), null);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CloseWhileWatchFilesReconciles(bool closes)
    {
        var backend = new BlockingBackend();
        var watcher = new LspFileWatcher(OsVfsUtil.FS(), backend, static _ => { }, LoggingUtil.NewNopLogger());
        Task<Exception?> done = Task.Factory.StartNew(() => watcher.WatchFiles("id", [Glob(Root + "/**/*")]), TaskCreationOptions.LongRunning);
        backend.Entered.Wait(TestContext.Current.CancellationToken);
        if (closes) watcher.Close();
        else Assert.Null(watcher.UnwatchFiles("id"));
        backend.Release.Set();
        Assert.NotNull(await done);
        Assert.Equal(0, backend.Open);
        watcher.Close();
    }
}
