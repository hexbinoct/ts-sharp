// Ported from TypeScript v7.1.2: tsc/internal/fswatch/watcher.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TsSharp.Core;
using TsSharp.NativePath;

namespace TsSharp.FsWatch;

public static partial class FsWatchUtil
{
    // Package-level watcher instances. Platform init() functions set the factory (here: watcher.platformInit).
    internal static readonly fsWatcher inotifyWatcher = new("inotify");
    internal static readonly fsWatcher fseventsWatcher = new("fsevents");
    internal static readonly fsWatcher kqueueWatcher = new("kqueue");
    internal static readonly fsWatcher windowsWatcher = new("windows");
    internal static readonly fsWatcher fanotifyWatcher = new("fanotify");
    internal static readonly fallbackWatcher fanotifyFallbackWatcher = new(fanotifyWatcher, inotifyWatcher);

    static FsWatchUtil()
    {
        fsWatcher.platformInit();
    }

    /// <summary>
    /// AllWatchers returns a fresh slice listing every watcher backend the package knows about. Use Watcher.Available
    /// to check which ones work on the current OS.
    /// </summary>
    public static Watcher[] AllWatchers() =>
    [
        inotifyWatcher,
        fseventsWatcher,
        kqueueWatcher,
        windowsWatcher,
        fanotifyFallbackWatcher,
    ];

    /// <summary>Inotify returns the inotify watcher (Linux and Android).</summary>
    public static Watcher Inotify() => inotifyWatcher;

    /// <summary>FSEvents returns the FSEvents watcher (macOS).</summary>
    public static Watcher FSEvents() => fseventsWatcher;

    /// <summary>Kqueue returns the kqueue watcher (macOS, FreeBSD, and other BSDs).</summary>
    public static Watcher Kqueue() => kqueueWatcher;

    /// <summary>Windows returns the ReadDirectoryChangesW watcher (Windows).</summary>
    public static Watcher Windows() => windowsWatcher;

    /// <summary>
    /// Fanotify returns the fanotify watcher (Linux, kernel ≥ 5.13). Directories on filesystems that don't support
    /// fanotify watches automatically use inotify instead.
    /// </summary>
    public static Watcher Fanotify() => fanotifyFallbackWatcher;

    /// <summary>Default returns the recommended watcher for the current OS.</summary>
    public static Watcher Default()
    {
        if (OperatingSystem.IsLinux())
        {
            if (Fanotify().Available())
            {
                return Fanotify();
            }
            return Inotify();
        }
        if (OperatingSystem.IsAndroid())
        {
            return Inotify();
        }
        if (OperatingSystem.IsMacOS())
        {
            if (FSEvents().Available())
            {
                return FSEvents();
            }
            return Kqueue();
        }
        if (OperatingSystem.IsWindows())
        {
            return Windows();
        }
        if (OperatingSystem.IsFreeBSD() || fsWatcher.isOtherBSD())
        {
            return Kqueue();
        }
        return new fsWatcher("unsupported");
    }
}

/// <summary>
/// Go: <c>fallbackWatcher</c>. fallbackWatcher keeps the primary backend for supported filesystems while routing
/// individual unsupported watches to the secondary backend.
/// </summary>
internal sealed class fallbackWatcher(Watcher primary, Watcher secondary) : Watcher
{
    internal readonly Watcher primary = primary;
    internal readonly Watcher secondary = secondary;

    public string Name() => primary.Name();

    public bool Available() => primary.Available();

    public bool HasFastRecursiveBackend() => primary.HasFastRecursiveBackend();

    public (Watch watch, Exception err) WatchDirectory(string dir, WatchCallback fn, params WatchOption[] opts)
    {
        var (watches, err) = WatchDirectories([new WatchDirectoryRequest { Dir = dir, Callback = fn, Options = opts }]);
        if (err != null)
        {
            return (null, err);
        }
        return (watches[0], null);
    }

    public (Watch[] watches, Exception err) WatchDirectories(WatchDirectoryRequest[] requests)
    {
        var (primaryWatches, err) = primary.WatchDirectories(requests);
        if (err == null || !GoErrors.Is(err, FsWatchUtil.ErrFilesystemUnsupported))
        {
            return (primaryWatches, err);
        }

        var watches = new List<Watch>(requests.Length);
        void rollback()
        {
            for (int i = watches.Count - 1; i >= 0; i--)
            {
                watches[i].Close();
            }
        }
        foreach (var request in requests)
        {
            var (watch, werr) = primary.WatchDirectory(request.Dir, request.Callback, request.Options ?? []);
            if (GoErrors.Is(werr, FsWatchUtil.ErrFilesystemUnsupported))
            {
                (watch, werr) = secondary.WatchDirectory(request.Dir, request.Callback, request.Options ?? []);
            }
            if (werr != null)
            {
                rollback();
                return (null, GoErrors.Errorf("fswatch: failed to watch directory " + FsWatchUtil.quote(request.Dir) + ": " + werr.Message, werr));
            }
            watches.Add(watch);
        }
        return (watches.ToArray(), null);
    }

    public (Watch watch, Exception err) WatchFile(string path, WatchCallback fn)
    {
        var (watch, err) = primary.WatchFile(path, fn);
        if (GoErrors.Is(err, FsWatchUtil.ErrFilesystemUnsupported))
        {
            return secondary.WatchFile(path, fn);
        }
        return (watch, err);
    }
}

/// <summary>
/// Go: <c>watcher</c>. watcher is the concrete implementation of Watcher. Each platform watcher is a package-level
/// watcher whose factory is set by the platform's init() function.
/// </summary>
internal sealed partial class fsWatcher(string name) : Watcher
{
    internal readonly string name = name;
    internal readonly Lock mu = new();
    private watcherImpl impl;
    internal Func<watcherImpl> factory; // nil if not available on this platform
    internal Dictionary<string, dirWatch> dirWatches;
    private debounceState debounce; // lazily created in getOrCreateDirWatch
    internal Func<ulong> sequence;

    internal const int recursiveConsolidateThreshold = 10;

    /// <summary>Go: the platform files' init() functions.</summary>
    internal static void platformInit()
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsAndroid())
        {
            inotifyBackend.init();
            fanotifyBackend.init();
        }
        if (OperatingSystem.IsWindows())
        {
            windowsBackend.init();
        }
        if (OperatingSystem.IsMacOS())
        {
            fsEventsBackend.init();
            kqueueBackend.init();
        }
        if (OperatingSystem.IsFreeBSD() || isOtherBSD())
        {
            kqueueBackend.init();
        }
    }

    /// <summary>Go: GOOS openbsd, netbsd or dragonfly (no .NET runtime; kqueueBackend.init leaves them unavailable).</summary>
    internal static bool isOtherBSD() =>
        System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Create("OPENBSD")) ||
        System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Create("NETBSD")) ||
        System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Create("DRAGONFLY"));

    public string Name() => name;

    public override string ToString() => name;

    public bool Available() => factory != null;

    /// <summary>HasFastRecursiveBackend implements Watcher.HasFastRecursiveBackend.</summary>
    public bool HasFastRecursiveBackend() => name switch
    {
        "windows" or "fsevents" => true,
        _ => false,
    };

    // TODO: Re-enable this for Windows once coalesced recursive watches have
    // more real-world bake time.
    private bool canShareRecursiveDirWatches() => name == "fsevents";

    internal (watcherImpl impl, Exception err) getImpl()
    {
        Func<watcherImpl> f;
        lock (mu)
        {
            if (impl != null)
            {
                return (impl, null);
            }
            f = factory;
        }

        if (f == null)
        {
            return (null, FsWatchUtil.ErrUnavailable);
        }

        var newImpl = f();
        var err = newImpl.run();
        if (err != null)
        {
            return (null, err);
        }

        watcherImpl existing;
        lock (mu)
        {
            existing = impl;
            if (existing == null)
            {
                impl = newImpl;
                return (newImpl, null);
            }
        }
        newImpl.shutdown();
        return (existing, null);
    }

    internal static string keyForDirWatch(string dir, bool recursive) => recursive ? dir + "\0recursive" : dir;

    private dirWatch findCoveringRecursiveWatchLocked(string dir, string physicalDir, pathComparer comparer)
    {
        dirWatch best = null;
        foreach (var (_, dw) in dirWatches)
        {
            if (!dw.recursive || dw.comparer != comparer || !FsWatchUtil.isInDirectoryOrSelf(dw.dir, dir) || !FsWatchUtil.isInDirectoryOrSelf(dw.physicalDir, physicalDir))
            {
                continue;
            }
            if (best == null || dw.dir.Length > best.dir.Length)
            {
                best = dw;
            }
        }
        return best;
    }

    private string findConsolidationDirLocked(string dir, string physicalDir)
    {
        if (!canShareRecursiveDirWatches())
        {
            return "";
        }
        string parent = goFilePath.Dir(dir);
        while (parent != dir && parent != ".")
        {
            if (goFilePath.Dir(parent) == parent)
            {
                break;
            }
            string physicalParent = FsWatchUtil.physicalDirFor(parent);
            if (!FsWatchUtil.isInDirectoryOrSelf(physicalParent, physicalDir))
            {
                return "";
            }
            int count = 1;
            foreach (var (_, dw) in dirWatches)
            {
                if (FsWatchUtil.isInDirectoryOrSelf(parent, dw.dir) && FsWatchUtil.isInDirectoryOrSelf(physicalParent, dw.physicalDir))
                {
                    count++;
                    if (count >= recursiveConsolidateThreshold)
                    {
                        return parent;
                    }
                }
            }
            string next = goFilePath.Dir(parent);
            if (next == parent)
            {
                break;
            }
            dir = parent;
            parent = next;
        }
        return "";
    }

    private (dirWatch dw, Exception err) getOrCreateDirWatch(string dir, string physicalDir, bool recursive, pathComparer comparer)
    {
        lock (mu)
        {
            dirWatches ??= new Dictionary<string, dirWatch>(StringComparer.Ordinal);
            debounce ??= debounceState.newDebounce();

            if (canShareRecursiveDirWatches())
            {
                var covering = findCoveringRecursiveWatchLocked(dir, physicalDir, comparer);
                if (covering != null)
                {
                    return (covering, null);
                }
                string consolidationDir = findConsolidationDirLocked(dir, physicalDir);
                if (consolidationDir != "")
                {
                    var (parentComparer, err) = pathComparerFor(consolidationDir);
                    if (err != null)
                    {
                        return (null, err);
                    }
                    if (parentComparer == comparer)
                    {
                        dir = consolidationDir;
                        physicalDir = FsWatchUtil.physicalDirFor(dir);
                        recursive = true;
                        covering = findCoveringRecursiveWatchLocked(dir, physicalDir, comparer);
                        if (covering != null)
                        {
                            return (covering, null);
                        }
                    }
                }
            }

            string key = keyForDirWatch(dir, recursive);
            if (dirWatches.TryGetValue(key, out var existing))
            {
                return (existing, null);
            }
            var dw = dirWatch.newDirWatch(dir, physicalDir, debounce);
            dw.setComparer(comparer);
            dw.sequence = sequence;
            dw.recursive = recursive;
            dirWatches[key] = dw;
            return (dw, null);
        }
    }

    internal void removeDirWatch(dirWatch dw)
    {
        lock (mu)
        {
            string key = keyForDirWatch(dw.dir, dw.recursive);
            if (dirWatches != null && dirWatches.TryGetValue(key, out var existing) && existing == dw)
            {
                dirWatches.Remove(key);
                dw.destroyDebounce();
            }
        }
    }

    public (Watch watch, Exception err) WatchDirectory(string dir, WatchCallback fn, params WatchOption[] opts)
    {
        var (watches, err) = WatchDirectories([new WatchDirectoryRequest { Dir = dir, Callback = fn, Options = opts }]);
        if (err != null)
        {
            return (null, err);
        }
        return (watches[0], null);
    }

    private struct preparedWatch
    {
        internal dirWatch dw;
        internal ulong id;
        internal bool recursive;
        internal string dir;
    }

    public (Watch[] watches, Exception err) WatchDirectories(WatchDirectoryRequest[] requests)
    {
        if (!Available())
        {
            return (null, FsWatchUtil.ErrUnavailable);
        }
        if (requests == null || requests.Length == 0)
        {
            return (null, null);
        }

        var prepared = new List<preparedWatch>(requests.Length);
        var uniqueDirWatches = new List<dirWatch>(requests.Length);
        var seenDirWatches = new HashSet<dirWatch>(requests.Length, ReferenceEqualityComparer.Instance);
        void rollback()
        {
            for (int i = prepared.Count - 1; i >= 0; i--)
            {
                var p = prepared[i];
                p.dw.unwatch(p.id);
                p.dw.unref(this);
            }
        }

        foreach (var request in requests)
        {
            string dir = request.Dir;
            var fn = request.Callback;
            if (fn == null)
            {
                rollback();
                return (null, FsWatchUtil.errNilCallback);
            }
            if (NativePathUtil.IsNetworkPath(dir))
            {
                rollback();
                return (null, FsWatchUtil.errNetworkPath);
            }
            dir = goFilePath.Clean(dir);
            if (!goFilePath.IsAbs(dir))
            {
                rollback();
                return (null, FsWatchUtil.errNotAbsolute);
            }
            dir = FsWatchUtil.canonicalizePath(dir);
            if (canShareRecursiveDirWatches())
            {
                var verr = FsWatchUtil.validateWatchDirectory(dir);
                if (verr != null)
                {
                    rollback();
                    return (null, verr);
                }
            }
            string physicalDir = FsWatchUtil.physicalDirFor(dir);

            var sopts = new watchOptions();
            foreach (var o in request.Options ?? [])
            {
                o.applyWatchOption(sopts);
            }

            var (comparer, err) = pathComparerFor(dir);
            if (err != null)
            {
                rollback();
                return (null, err);
            }
            var (dw, derr) = getOrCreateDirWatch(dir, physicalDir, sopts.recursive, comparer);
            if (derr != null)
            {
                rollback();
                return (null, derr);
            }
            var (id, _) = dw.addCallback(dir, physicalDir, sopts.recursive, fn, sopts.ignore, sopts.file);
            prepared.Add(new preparedWatch { dw = dw, id = id, recursive = sopts.recursive, dir = dir });
            if (seenDirWatches.Add(dw))
            {
                uniqueDirWatches.Add(dw);
            }
        }

        var (impl, ierr) = getImpl();
        if (ierr != null)
        {
            rollback();
            return (null, ierr);
        }
        var aerr = impl.watchAddMany(uniqueDirWatches);
        if (aerr != null)
        {
            rollback();
            return (null, aerr);
        }

        var watches = new Watch[prepared.Count];
        for (int i = 0; i < prepared.Count; i++)
        {
            watches[i] = new watchHandle { w = this, dw = prepared[i].dw, impl = impl, id = prepared[i].id };
        }
        return (watches, null);
    }

    public (Watch watch, Exception err) WatchFile(string path, WatchCallback fn)
    {
        if (fn == null)
        {
            return (null, FsWatchUtil.errNilCallback);
        }
        if (!Available())
        {
            return (null, FsWatchUtil.ErrUnavailable);
        }
        if (NativePathUtil.IsNetworkPath(path))
        {
            return (null, FsWatchUtil.errNetworkPath);
        }
        path = goFilePath.Clean(path);
        if (!goFilePath.IsAbs(path))
        {
            return (null, FsWatchUtil.errNotAbsolute);
        }
        path = FsWatchUtil.canonicalizePath(path);
        string dir = goFilePath.Dir(path);
        if (dir == path)
        {
            return (null, FsWatchUtil.errRootPath);
        }

        return WatchDirectory(dir, fn, new fileOption(path));
    }
}

/// <summary>Go: <c>watch</c>.</summary>
internal sealed class watchHandle : Watch
{
    private readonly Lock mu = new();
    internal fsWatcher w;
    internal dirWatch dw;
    internal watcherImpl impl;
    internal ulong id;
    private bool cancelled;

    public Exception Close()
    {
        lock (mu)
        {
            if (cancelled)
            {
                return null;
            }
            cancelled = true;
            bool last = dw.unwatch(id);
            if (last)
            {
                impl.watchRemove(dw);
                dw.unref(w);
            }
            return null;
        }
    }
}

/// <summary>Go: <c>watcherImpl</c>. watcherImpl is the internal interface implemented by each platform watcher.</summary>
internal interface watcherImpl
{
    Exception start();
    Exception run();
    void shutdown();

    Exception watchAdd(dirWatch w);
    Exception watchAddMany(List<dirWatch> watches);
    void watchRemove(dirWatch w);
    void handleWatcherError(dirWatchError err);

    Exception subscribe(dirWatch w);
    Exception closeWatch(dirWatch w);
}

/// <summary>Go: the optional <c>subscribeMany</c> method a backend may implement.</summary>
internal interface subscribeManyImpl
{
    Exception subscribeMany(List<dirWatch> watches);
}

/// <summary>
/// Go: <c>watcherBase</c>. watcherBase provides shared watch-tracking and lifecycle logic. Concrete backends derive from
/// it and override subscribe/closeWatch/start (Go: embedding with a self back-reference for virtual dispatch).
/// </summary>
internal abstract class watcherBase : watcherImpl
{
    // Go: sync.Mutex; Monitor because backends lock it from their own methods too (b.mu).
    protected readonly object mu = new();
    private readonly HashSet<dirWatch> subscriptions = new(ReferenceEqualityComparer.Instance);
    private readonly GoDoneChan started = new();
    private Exception startErr;

    public abstract Exception start();

    public abstract Exception subscribe(dirWatch w);

    public abstract Exception closeWatch(dirWatch w);

    protected void notifyStarted()
    {
        lock (started)
        {
            if (!started.IsClosed)
            {
                started.Close();
            }
        }
    }

    public virtual void shutdown()
    {
    }

    public Exception run()
    {
        GoRoutine.Go(() =>
        {
            Exception err;
            try
            {
                err = start();
            }
            catch (Exception e)
            {
                err = e;
            }
            if (err != null)
            {
                handleStartError(err);
            }
        });
        started.Wait();
        lock (mu)
        {
            return startErr;
        }
    }

    private void handleStartError(Exception err)
    {
        List<dirWatch> subs;
        lock (mu)
        {
            startErr = err;
            subs = new List<dirWatch>(subscriptions);
        }
        foreach (var w in subs)
        {
            w.notifyError(err);
        }
        notifyStarted();
    }

    public Exception watchAdd(dirWatch w) => watchAddMany([w]);

    public Exception watchAddMany(List<dirWatch> watches)
    {
        lock (mu)
        {
            var toAdd = new List<dirWatch>(watches.Count);
            foreach (var w in watches)
            {
                if (subscriptions.Contains(w))
                {
                    continue;
                }
                toAdd.Add(w);
            }
            if (toAdd.Count == 0)
            {
                return null;
            }

            if (this is subscribeManyImpl subscriber)
            {
                var err = subscriber.subscribeMany(toAdd);
                if (err != null)
                {
                    return err;
                }
                foreach (var w in toAdd)
                {
                    subscriptions.Add(w);
                }
                return null;
            }

            var added = new List<dirWatch>(toAdd.Count);
            foreach (var w in toAdd)
            {
                var err = subscribe(w);
                if (err != null)
                {
                    foreach (var addedWatch in added)
                    {
                        subscriptions.Remove(addedWatch);
                        closeWatch(addedWatch);
                    }
                    return err;
                }
                subscriptions.Add(w);
                added.Add(w);
            }
            return null;
        }
    }

    public void watchRemove(dirWatch w)
    {
        lock (mu)
        {
            if (!subscriptions.Remove(w))
            {
                return;
            }
            closeWatch(w);
        }
    }

    public void handleWatcherError(dirWatchError werr)
    {
        watchRemove(werr.dirWatch);
        werr.dirWatch.notifyError(GoErrors.Errorf(FsWatchUtil.ErrWatchTerminated.Message + ": " + werr.Message, FsWatchUtil.ErrWatchTerminated, werr));
    }
}

// ----- dirWatch: per-directory watch state -------------------------

/// <summary>Go: <c>callback</c> (a value type in Go, copied into snapshots; mutated in place through dirWatch.callbacks).</summary>
internal struct callbackEntry
{
    internal ulong id;
    internal string dir;
    internal string physicalDir;
    internal string watchDir;
    internal string watchPhysicalDir;
    internal bool recursive;
    internal WatchCallback fn;
    internal Func<string, bool> ignore;
    internal ulong sinceSeq;
    internal Exception terminal;
    internal bool delivered;
    internal pathComparer comparer;
    internal comparisonPath dirComparison;
    internal comparisonPath physicalComparison;
    internal comparisonPath fileComparison;

    internal readonly Event mapEvent(Event e) => mapEventCached(e, null);

    internal readonly Event mapEventCached(Event e, comparisonCache cache)
    {
        if (physicalDir != "" && (physicalDir != dir || comparer.ignoreCase))
        {
            var physicalPath = new comparisonPath { path = eventPhysicalPath(e.Path), cache = cache };
            var root = physicalComparison.Clone();
            if (root.path == "")
            {
                root.path = physicalDir;
            }
            var (path, ok) = comparer.rebasePrepared(physicalPath, root, dir);
            if (ok)
            {
                e.Path = path;
            }
        }
        return e;
    }

    internal readonly string eventPhysicalPath(string path)
    {
        if (watchPhysicalDir != "" && watchDir != "" && watchPhysicalDir != watchDir && FsWatchUtil.isInDirectoryOrSelf(watchDir, path))
        {
            return FsWatchUtil.rebasePath(path, watchDir, watchPhysicalDir);
        }
        return path;
    }
}

/// <summary>Go: <c>dirWatchError</c>. dirWatchError associates an error with a specific directory watch.</summary>
internal sealed class dirWatchError(Exception err, dirWatch dirWatch) : Exception(err.Message, err)
{
    internal readonly Exception err = err;
    internal readonly dirWatch dirWatch = dirWatch;
}

/// <summary>
/// Go: <c>dirWatch</c>. dirWatch holds per-directory state: pending events, registered callbacks, and a reference to
/// the shared debounceState. Each watched directory has one.
/// </summary>
internal sealed class dirWatch
{
    /// <summary>dir is the caller-visible watch root used in delivered event paths.</summary>
    internal string dir;
    /// <summary>
    /// physicalDir is the path passed to OS watcher APIs. It differs from dir when dir or an ancestor is a symlink or
    /// reparse point to a directory.
    /// </summary>
    internal string physicalDir;
    internal bool recursive;
    internal readonly eventList events = new();
    internal pathComparer comparer;
    internal string dirFold = "";
    internal string physicalDirFold = "";

    /// <summary>state stores per-directory platform-specific bookkeeping (fsevents, windows).</summary>
    internal object state;
    /// <summary>sequence returns a backend event sequence cutoff for new logical callbacks.</summary>
    internal Func<ulong> sequence;

    internal readonly Lock mu = new();
    internal List<callbackEntry> callbacks = [];
    private debounceState debounce;
    private ulong nextCBID;

    internal static dirWatch newDirWatch(string dir, string physicalDir, debounceState db)
    {
        var dw = new dirWatch { dir = dir, physicalDir = physicalDir };
        dw.debounce = db;
        dw.debounce.add(dw, dw.triggerCallbacks);
        return dw;
    }

    internal void setComparer(pathComparer comparer)
    {
        this.comparer = comparer;
        dirFold = comparer.prepare(dir).folded;
        if (physicalDir == dir)
        {
            physicalDirFold = dirFold;
        }
        else
        {
            physicalDirFold = comparer.prepare(physicalDir).folded;
        }
    }

    /// <summary>displayPath maps a physical event path back under the caller-visible watch root.</summary>
    internal string displayPath(string watchPath) => FsWatchUtil.rebasePath(watchPath, physicalDir, dir);

    /// <summary>physicalPath maps a caller-visible path to the physical watched root.</summary>
    internal string physicalPath(string displayPath) => FsWatchUtil.rebasePath(displayPath, dir, physicalDir);

    internal void destroyDebounce()
    {
        debounceState db;
        lock (mu)
        {
            db = debounce;
            debounce = null;
        }
        db?.remove(this);
    }

    internal void notify()
    {
        bool hasPendingCBs = false, hasTerminal = false;
        bool hasEvents, hasError;
        debounceState db;
        lock (mu)
        {
            foreach (var cb in callbacks)
            {
                if (!cb.delivered)
                {
                    hasPendingCBs = true;
                    if (cb.terminal != null)
                    {
                        hasTerminal = true;
                    }
                }
            }
            hasEvents = events.size() > 0;
            hasError = events.hasError();
            db = debounce;
        }

        if (hasPendingCBs && (hasEvents || hasError || hasTerminal) && db != null)
        {
            db.trigger();
        }
    }

    internal void notifyError(Exception err)
    {
        List<callbackEntry> cbs;
        lock (mu)
        {
            cbs = new List<callbackEntry>(callbacks);
            callbacks = [];
        }
        foreach (var cb in cbs)
        {
            cb.fn(null, err);
        }
    }

    internal void triggerCallbacks()
    {
        List<callbackEntry> cbs;
        List<Event>[] eventsByCallback;
        Exception err;
        lock (mu)
        {
            bool hasError = events.hasError();
            bool hasEvents = events.size() > 0;
            cbs = new List<callbackEntry>(callbacks.Count);
            bool hasTerminal = false;
            foreach (var cb in callbacks)
            {
                if (cb.delivered)
                {
                    continue;
                }
                if (cb.terminal != null)
                {
                    hasTerminal = true;
                }
                cbs.Add(cb);
            }
            if (cbs.Count == 0)
            {
                if (hasEvents || hasError)
                {
                    events.drain();
                }
                return;
            }
            if (!hasEvents && !hasError && !hasTerminal)
            {
                return;
            }
            var startSeqs = new ulong[cbs.Count];
            for (int i = 0; i < cbs.Count; i++)
            {
                startSeqs[i] = cbs[i].sinceSeq;
            }
            (eventsByCallback, err) = events.drainForSequences(startSeqs);
            foreach (var cb in cbs)
            {
                if (cb.terminal == null)
                {
                    continue;
                }
                for (int i = 0; i < callbacks.Count; i++)
                {
                    if (callbacks[i].id == cb.id)
                    {
                        var updated = callbacks[i];
                        updated.delivered = true;
                        callbacks[i] = updated;
                        break;
                    }
                }
            }
        }

        var comparisons = new comparisonCache();
        for (int i = 0; i < cbs.Count; i++)
        {
            var cb = cbs[i];
            var cbEvents = eventsByCallback[i];
            if (cb.ignore != null || !cb.recursive || cb.dir != dir || cb.fileComparison.path != "")
            {
                var filtered = new List<Event>(cbEvents.Count);
                foreach (var ev in cbEvents)
                {
                    var e = cb.mapEventCached(ev, comparisons);
                    if (cb.fileComparison.path != "")
                    {
                        var path = new comparisonPath { path = e.Path, cache = comparisons };
                        var (suffix, ok) = cb.comparer.suffixPrepared(cb.fileComparison, path);
                        if (!ok || suffix != "")
                        {
                            continue;
                        }
                        e.Path = cb.fileComparison.path;
                    }
                    if (cb.ignore != null && cb.ignore(e.Path))
                    {
                        continue;
                    }
                    if (cb.dir != dir && !e.includedWatchRoot && e.Path == cb.dir && e.Kind == EventKind.EventUpdate)
                    {
                        continue;
                    }
                    if (cb.recursive)
                    {
                        if (cb.dir != dir && !FsWatchUtil.isInDirectoryOrSelf(cb.dir, e.Path))
                        {
                            continue;
                        }
                    }
                    else if (!FsWatchUtil.isDirectChild(cb.dir, e.Path) && !(cb.dir != dir && e.Path == cb.dir))
                    {
                        continue;
                    }
                    filtered.Add(e);
                }
                cbEvents = filtered;
            }
            var cbErr = err;
            if (cb.terminal != null)
            {
                cbErr = cb.terminal;
            }
            if (cbEvents.Count > 0 || cbErr != null)
            {
                cb.fn(cbEvents, cbErr);
            }
        }
    }

    internal bool terminateCallbacksForDeletedRoot(string path, ulong seq, Exception err)
    {
        lock (mu)
        {
            bool changed = false;
            var comparisons = new comparisonCache();
            var deleted = new comparisonPath { path = path, cache = comparisons };
            for (int i = 0; i < callbacks.Count; i++)
            {
                var cb = callbacks[i];
                if (cb.delivered || cb.terminal != null || cb.sinceSeq >= seq)
                {
                    continue;
                }
                var physicalPath = new comparisonPath { path = cb.eventPhysicalPath(path), cache = comparisons };
                var d = cb.dirComparison.Clone();
                var physical = cb.physicalComparison.Clone();
                var (_, logicalMatch) = cb.comparer.suffixPrepared(deleted, d);
                var (_, physicalMatch) = cb.comparer.suffixPrepared(physicalPath, physical);
                if (logicalMatch || physicalMatch)
                {
                    cb.terminal = err;
                    callbacks[i] = cb;
                    changed = true;
                }
            }
            return changed;
        }
    }

    internal (ulong id, bool ok) watch(string dir, string physicalDir, bool recursive, WatchCallback fn, Func<string, bool> ignore) =>
        addCallback(dir, physicalDir, recursive, fn, ignore, "");

    internal (ulong id, bool ok) addCallback(string dir, string physicalDir, bool recursive, WatchCallback fn, Func<string, bool> ignore, string file)
    {
        lock (mu)
        {
            nextCBID++;
            ulong id = nextCBID;
            ulong sinceSeq = events.sequence();
            if (sequence != null)
            {
                sinceSeq = sequence();
            }
            callbacks.Add(new callbackEntry
            {
                id = id,
                dir = dir,
                physicalDir = physicalDir,
                watchDir = this.dir,
                watchPhysicalDir = this.physicalDir,
                recursive = recursive,
                fn = fn,
                ignore = ignore,
                sinceSeq = sinceSeq,
                comparer = comparer,
                dirComparison = comparer.prepare(dir),
                physicalComparison = comparer.prepare(physicalDir),
                fileComparison = comparer.prepare(file ?? ""),
            });
            return (id, true);
        }
    }

    internal bool unwatch(ulong id)
    {
        lock (mu)
        {
            for (int i = 0; i < callbacks.Count; i++)
            {
                if (callbacks[i].id == id)
                {
                    callbacks.RemoveAt(i);
                    return callbacks.Count == 0;
                }
            }
            return false;
        }
    }

    internal void unref(fsWatcher w)
    {
        bool empty;
        lock (mu)
        {
            empty = callbacks.Count == 0;
        }
        if (empty)
        {
            w.removeDirWatch(this);
        }
    }
}

public static partial class FsWatchUtil
{
    internal static Exception validateWatchDirectory(string dir)
    {
        if (Directory.Exists(dir))
        {
            return null;
        }
        if (File.Exists(dir))
        {
            return errnoError.ENOTDIR;
        }
        return GoErrors.Errorf("stat " + dir + ": no such file or directory", errnoError.ENOENT);
    }

    /// <summary>
    /// physicalDirFor returns the physical path to watch for dir. If dir, or an ancestor of dir, is a symlink or
    /// reparse point, events are subscribed on its realpath while callbacks still use dir.
    /// </summary>
    internal static string physicalDirFor(string dir)
    {
        var (realpath, err) = NativePathUtil.Realpath(dir);
        if (err != null)
        {
            return dir;
        }
        // A mapped drive resolves to the network share behind it; keep watching
        // it through the drive letter rather than opening the share directly.
        if (realpath == dir || NativePathUtil.IsNetworkPath(realpath))
        {
            return dir;
        }
        return canonicalizePath(goFilePath.Clean(realpath));
    }

    /// <summary>
    /// rebasePath replaces the from root in path with to, preserving any child suffix. Prefix matches must end at a
    /// path separator so sibling paths like "/foo2" are not rebased from "/foo".
    /// </summary>
    internal static string rebasePath(string path, string from, string to)
    {
        if (from == to)
        {
            return path;
        }
        if (path == from)
        {
            return to;
        }
        if (!path.StartsWith(from, StringComparison.Ordinal))
        {
            return path;
        }
        string suffix = path[from.Length..];
        if (from.Length > 0 && goFilePath.IsPathSeparator(from[^1]))
        {
            return joinPathSuffix(to, suffix);
        }
        if (suffix.Length == 0 || !goFilePath.IsPathSeparator(suffix[0]))
        {
            return path;
        }
        return joinPathSuffix(to, suffix);
    }

    internal static string joinPathSuffix(string root, string suffix)
    {
        if (suffix == "")
        {
            return root;
        }
        if (goFilePath.IsPathSeparator(suffix[0]))
        {
            if (root.Length > 0 && goFilePath.IsPathSeparator(root[^1]))
            {
                return root + suffix[1..];
            }
            return root + suffix;
        }
        if (root.Length > 0 && goFilePath.IsPathSeparator(root[^1]))
        {
            return root + suffix;
        }
        return root + goFilePath.Separator + suffix;
    }

    internal static bool isInDirectoryOrSelf(string dir, string path)
    {
        if (string.IsNullOrEmpty(dir))
        {
            return false;
        }
        if (path == dir)
        {
            return true;
        }
        if (!path.StartsWith(dir, StringComparison.Ordinal))
        {
            return false;
        }
        var rest = path.AsSpan(dir.Length);
        if (rest.Length == 0)
        {
            return false;
        }
        if (goFilePath.IsPathSeparator(dir[^1]))
        {
            return true;
        }
        return goFilePath.IsPathSeparator(rest[0]);
    }

    /// <summary>isDirectChild reports whether path is an immediate child of dir. Both paths must be absolute. Returns false for path == dir.</summary>
    internal static bool isDirectChild(string dir, string path)
    {
        if (!path.StartsWith(dir, StringComparison.Ordinal))
        {
            return false;
        }
        var rest = path.AsSpan(dir.Length);
        if (rest.Length == 0)
        {
            return false;
        }
        if (rest[0] != '/' && rest[0] != goFilePath.Separator)
        {
            return false;
        }
        rest = rest[1..];
        return rest.Length > 0 && !rest.Contains('/') && !rest.Contains(goFilePath.Separator);
    }

    /// <summary>Go: <c>%q</c> of a string (strconv.Quote) for error messages.</summary>
    internal static string quote(string s) => "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}

/// <summary>Go: <c>syscall.Errno</c> values fswatch returns, with Go's messages.</summary>
internal sealed class errnoError(string message, int errno) : Exception(message)
{
    internal readonly int errno = errno;

    internal static readonly errnoError ENOTDIR = new("not a directory", 20);
    internal static readonly errnoError ENOENT = new("no such file or directory", 2);
}
