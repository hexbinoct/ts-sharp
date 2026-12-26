// Ported from TypeScript v7.1.2: tsc/internal/execute/watchmanager/watchmanager.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TsSharp.Core;
using TsSharp.FsWatch;
using TsSharp.TsPath;

namespace TsSharp.Execute.WatchManaging;

/// <summary>Go: <c>watchedDir</c>.</summary>
internal sealed class watchedDir
{
    internal RootedDirectoryPath dir;
    internal IGoCloser closer;
    internal bool recursive;
}

/// <summary>Go: <c>dirWatchUpdate</c>.</summary>
internal struct dirWatchUpdate
{
    internal PathKey key;
    internal RootedDirectoryPath dir;
    internal bool recursive;
}

/// <summary>
/// Go: <c>watchmanager.WatchManager</c>. WatchManager manages fswatch directory watches, event accumulation, and DoCycle
/// signaling. It is shared by the CLI watcher and the build mode orchestrator.
///
/// Locking contract:
///   - Call Lock/Unlock around the entire DoCycle body.
///   - ReconcileWatches must be called under Lock.
///   - CloseAllWatches and handleWatchTerminated manage their own locking.
/// </summary>
public sealed class WatchManager
{
    // Go: sync.Mutex. Monitor (not System.Threading.Lock) because Lock/Unlock are separate calls.
    private readonly object mu = new();
    private WatchBackend backend;
    private readonly Dictionary<PathKey, watchedDir> watchedDirs;
    // Go: doCycleCh chan struct{} with a buffer of 1.
    private readonly SemaphoreSlim doCycleCh;
    private readonly CaseSensitivity caseSensitivity;

    /// <summary>DebugLog receives verbose watch diagnostics when non-nil</summary>
    public TextWriter DebugLog;

    private readonly TextWriter warnWriter;
    private readonly Func<RootedDirectoryPath, bool> dirExists;

    private readonly Lock changedMu = new();
    private Dictionary<RootedPath, EventKind> changedPaths;
    private bool changedOverflow;

    internal WatchManager(TextWriter warnWriter, Func<RootedDirectoryPath, bool> dirExists, CaseSensitivity caseSensitivity)
    {
        watchedDirs = new Dictionary<PathKey, watchedDir>();
        doCycleCh = new SemaphoreSlim(0, 1);
        this.warnWriter = warnWriter;
        this.dirExists = dirExists;
        this.caseSensitivity = caseSensitivity;
    }

    public void SetBackend(WatchBackend b) => backend = b;

    public WatchBackend Backend() => backend;

    public void EnsureDefaultBackend()
    {
        if (backend == null)
        {
            var fsw = FsWatchUtil.Default();
            backend = new FSWatchBackend { Inner = fsw };
            if (DebugLog != null)
            {
                DebugLog.Write("[watch] using " + fsw.Name() + " backend\n");
            }
        }
    }

    public void Lock() => Monitor.Enter(mu);

    public void Unlock() => Monitor.Exit(mu);

    /// <summary>Go: <c>DoCycleCh</c>; waits for a pending DoCycle signal (true) or for the token (false).</summary>
    public bool WaitDoCycle(CancellationToken token)
    {
        try
        {
            doCycleCh.Wait(token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    public (Dictionary<RootedPath, EventKind> changed, bool overflow) DrainEvents()
    {
        Dictionary<RootedPath, EventKind> changed;
        bool overflow;
        lock (changedMu)
        {
            changed = changedPaths;
            overflow = changedOverflow;
            changedPaths = null;
            changedOverflow = false;
        }
        return (changed, overflow);
    }

    public void ForceOverflow()
    {
        lock (changedMu)
        {
            changedOverflow = true;
        }
    }

    private void signalDoCycle()
    {
        lock (doCycleCh)
        {
            if (doCycleCh.CurrentCount == 0)
            {
                // Signal sent; the DoCycle loop will pick it up.
                doCycleCh.Release();
            }
            // else: A signal is already pending; coalesced.
        }
    }

    private void onWatchEvents(List<WatchEvent> events, Exception err)
    {
        if (err != null)
        {
            if (GoErrors.Is(err, FsWatchUtil.ErrOverflow))
            {
                DebugLog?.Write("[watch] event overflow, triggering rebuild\n");
                lock (changedMu)
                {
                    changedOverflow = true;
                }
                signalDoCycle();
                return;
            }
            warnWriter.Write("Warning: File watch error: " + GoErrors.Error(err) + "\n");
            return;
        }

        if (events != null && events.Count > 0)
        {
            if (DebugLog != null)
            {
                var sb = new System.Text.StringBuilder();
                sb.Append("[watch] ").Append(events.Count).Append(" event(s): ");
                for (int i = 0; i < events.Count; i++)
                {
                    var e = events[i];
                    if (i > 0)
                    {
                        sb.Append(", ");
                    }
                    if (i >= 5)
                    {
                        sb.Append("... and ").Append(events.Count - i).Append(" more");
                        break;
                    }
                    sb.Append(e.Kind.String()).Append(' ').Append(e.Path.AsString());
                }
                sb.Append('\n');
                DebugLog.Write(sb.ToString());
            }
            lock (changedMu)
            {
                changedPaths ??= new Dictionary<RootedPath, EventKind>(events.Count);
                foreach (var e in events)
                {
                    changedPaths[e.Path] = e.Kind;
                }
            }
            signalDoCycle();
        }
    }

    private void handleWatchTerminated(PathKey key, watchedDir identity)
    {
        DebugLog?.Write("[watch] watch terminated: " + identity.dir.AsString() + "\n");
        IGoCloser staleCloser = null;
        lock (mu)
        {
            if (watchedDirs.TryGetValue(key, out var wd) && wd == identity)
            {
                staleCloser = wd.closer;
                watchedDirs.Remove(key);
            }
        }
        staleCloser?.Close();
        lock (changedMu)
        {
            changedOverflow = true;
        }
        signalDoCycle();
    }

    public void CloseAllWatches()
    {
        List<IGoCloser> closers;
        lock (mu)
        {
            closers = new List<IGoCloser>(watchedDirs.Count);
            foreach (var (dir, wd) in watchedDirs)
            {
                closers.Add(wd.closer);
            }
            watchedDirs.Clear();
        }
        foreach (var c in closers)
        {
            c.Close();
        }
    }

    private WatchDirectoryRequest createDirWatchRequest(dirWatchUpdate update, watchedDir entry) => new()
    {
        Dir = update.dir,
        Recursive = entry.recursive,
        Ignore = WatchManagerUtil.ShouldIgnoreWatchPath,
        Callback = (events, err) =>
        {
            if (err != null && GoErrors.Is(err, FsWatchUtil.ErrWatchTerminated))
            {
                handleWatchTerminated(update.key, entry);
                return;
            }
            onWatchEvents(events, err);
        },
    };

    public Dictionary<RootedDirectoryPath, bool> ResolveDesiredDirs(Dictionary<RootedDirectoryPath, bool> desiredDirs)
    {
        var resolvedByPath = new Dictionary<PathKey, dirWatchUpdate>(desiredDirs.Count);
        foreach (var (dir, recursive) in desiredDirs)
        {
            // Only directories on disk can be watched. The embedded libs (bundled:///libs) exist in the FS but not on disk.
            if (!TsPathUtil.IsRootedDiskPath(dir.AsString()))
            {
                DebugLog?.Write("[watch] not a disk path: " + dir.AsString() + "\n");
                continue;
            }
            var watchDir = dir;
            bool watchRecursive = recursive;
            while (!dirExists(watchDir))
            {
                var parent = watchDir.AsPath().Directory();
                if (parent == watchDir)
                {
                    break;
                }
                watchDir = parent;
                watchRecursive = false; // ancestor fallbacks are always non-recursive
            }
            // CanWatchDirectory only guards against falling back to an ancestor that is too generic to watch
            // (/, /home, ...). A directory that exists and was asked for is watched at any depth, otherwise a
            // project that lives near the filesystem root (say /app or /srv/app) would never be watched.
            if (!dirExists(watchDir) || (watchDir != dir && !WatchManagerUtil.CanWatchDirectory(watchDir)))
            {
                DebugLog?.Write("[watch] no watchable ancestor for " + dir.AsString() + "\n");
                continue;
            }
            if (watchDir != dir && DebugLog != null)
            {
                DebugLog.Write("[watch] resolved " + dir.AsString() + " to ancestor " + watchDir.AsString() + "\n");
            }
            var key = caseSensitivity.PathKey(watchDir.AsPath());
            if (resolvedByPath.TryGetValue(key, out var existing))
            {
                existing.recursive = existing.recursive || watchRecursive;
                resolvedByPath[key] = existing;
            }
            else
            {
                resolvedByPath[key] = new dirWatchUpdate { key = key, dir = watchDir, recursive = watchRecursive };
            }
        }
        var resolved = new Dictionary<RootedDirectoryPath, bool>(resolvedByPath.Count);
        foreach (var (_, watch) in resolvedByPath)
        {
            resolved[watch.dir] = watch.recursive;
        }
        return resolved;
    }

    public Exception ReconcileWatches(Dictionary<RootedDirectoryPath, bool> desiredDirs)
    {
        if (backend == null)
        {
            return null;
        }

        var desiredByPath = new Dictionary<PathKey, dirWatchUpdate>(desiredDirs.Count);
        foreach (var (dir, recursive) in desiredDirs)
        {
            var key = caseSensitivity.PathKey(dir.AsPath());
            if (desiredByPath.TryGetValue(key, out var existing))
            {
                existing.recursive = existing.recursive || recursive;
                desiredByPath[key] = existing;
            }
            else
            {
                desiredByPath[key] = new dirWatchUpdate { key = key, dir = dir, recursive = recursive };
            }
        }

        var additions = new List<dirWatchUpdate>();
        var changes = new List<dirWatchUpdate>();

        CoreUtil.DiffMapsFunc<PathKey, watchedDir, dirWatchUpdate>(
            watchedDirs,
            desiredByPath,
            static (wd, desired) => wd.recursive == desired.recursive,
            (_, desired) =>
            {
                DebugLog?.Write("[watch] watching directory " + desired.dir.AsString() + " (recursive=" + (desired.recursive ? "true" : "false") + ")\n");
                additions.Add(desired);
            },
            (key, wd) =>
            {
                DebugLog?.Write("[watch] closing stale dir watch: " + wd.dir.AsString() + "\n");
                wd.closer.Close();
                watchedDirs.Remove(key);
            },
            (key, wd, desired) =>
            {
                DebugLog?.Write("[watch] recreating dir watch " + wd.dir.AsString() + " (recursive " + (wd.recursive ? "true" : "false") + "→" + (desired.recursive ? "true" : "false") + ")\n");
                wd.closer.Close();
                watchedDirs.Remove(key);
                changes.Add(desired);
            });
        additions.AddRange(changes);
        return createDirWatches(additions);
    }

    private Exception createDirWatches(List<dirWatchUpdate> updates)
    {
        if (updates.Count == 0)
        {
            return null;
        }
        var requests = new WatchDirectoryRequest[updates.Count];
        var entries = new watchedDir[updates.Count];
        for (int i = 0; i < updates.Count; i++)
        {
            var update = updates[i];
            var entry = new watchedDir { dir = update.dir, recursive = update.recursive };
            entries[i] = entry;
            requests[i] = createDirWatchRequest(update, entry);
        }
        var (closers, err) = backend.WatchDirectories(requests);
        if (err == null)
        {
            for (int i = 0; i < updates.Count; i++)
            {
                entries[i].closer = closers[i];
                watchedDirs[updates[i].key] = entries[i];
            }
            return null;
        }
        if (DebugLog != null)
        {
            foreach (var update in updates)
            {
                DebugLog.Write("[watch] failed to watch directory " + update.dir.AsString() + ": " + GoErrors.Error(err) + "\n");
            }
        }
        return err;
    }

    public bool IsPathUnderWatch(RootedPath path)
    {
        foreach (var (_, watch) in watchedDirs)
        {
            if (caseSensitivity.ContainsPath(watch.dir, path))
            {
                return true;
            }
        }
        return false;
    }

    public void RunLoop(Context ctx, Action<Context> doCycle)
    {
        while (true)
        {
            // DIVERGENCE: Go's stdout is unbuffered; the CLI buffers its writer (warnWriter is sys.Writer()), so
            // flush what the last cycle reported before waiting for the next change.
            warnWriter.Flush();
            GcHints.WaitsForChanges();
            if (!WaitDoCycle(ctx.CancellationToken))
            {
                CloseAllWatches();
                return;
            }
            doCycle(ctx);
        }
    }
}

/// <summary>
/// Go: <c>watchmanager.DirWatchSet</c>. DirWatchSet accumulates the set of directories that should be watched while
/// answering coverage queries efficiently. A directory is "covered" when it is already present in the set, or when it
/// is contained within a recursive watch directory already in the set.
/// </summary>
public sealed class DirWatchSet
{
    private readonly CaseSensitivity caseSensitivity;
    private readonly Dictionary<PathKey, dirWatchUpdate> dirs;

    internal DirWatchSet(CaseSensitivity caseSensitivity)
    {
        this.caseSensitivity = caseSensitivity;
        dirs = new Dictionary<PathKey, dirWatchUpdate>();
    }

    public void Set(RootedDirectoryPath dir, bool recursive)
    {
        var key = caseSensitivity.PathKey(dir.AsPath());
        if (dirs.TryGetValue(key, out var existing))
        {
            existing.recursive = existing.recursive || recursive;
            dirs[key] = existing;
        }
        else
        {
            dirs[key] = new dirWatchUpdate { dir = dir, recursive = recursive };
        }
    }

    public bool Covered(RootedDirectoryPath dir)
    {
        var path = caseSensitivity.PathKey(dir.AsPath());
        if (dirs.ContainsKey(path))
        {
            return true;
        }
        while (true)
        {
            var parent = path.Parent();
            if (parent == path)
            {
                return false;
            }
            path = parent;
            if (dirs.TryGetValue(path, out var watch) && watch.recursive)
            {
                return true;
            }
        }
    }

    public Dictionary<RootedDirectoryPath, bool> Dirs()
    {
        var result = new Dictionary<RootedDirectoryPath, bool>(dirs.Count);
        foreach (var (_, watch) in dirs)
        {
            result[watch.dir] = watch.recursive;
        }
        return result;
    }
}

public static partial class WatchManagerUtil
{
    public static WatchManager NewWatchManager(TextWriter warnWriter, Func<RootedDirectoryPath, bool> dirExists, CaseSensitivity caseSensitivity) =>
        new(warnWriter, dirExists, caseSensitivity);

    public static DirWatchSet NewDirWatchSet(CaseSensitivity caseSensitivity) => new(caseSensitivity);
}
