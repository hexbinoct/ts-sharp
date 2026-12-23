// Ported from TypeScript v7.1.2: tsc/internal/lsp/lspwatcher/lspwatcher.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Core;
using TsSharp.FsWatch;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects.Logging;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Lsp;

/// <summary>Go: <c>lspwatcher.watcherBackend</c>. Tests replace it.</summary>
internal interface IWatcherBackend
{
    (IGoCloser? subscription, Exception? err) WatchDirectory(RootedDirectoryPath dir, FileWatchCallback fn, params WatchOption[] opts);
}

internal readonly record struct FileWatchEvent(RootedPath Path, EventKind Kind);

internal delegate void FileWatchCallback(FileWatchEvent[] events, Exception? err);

/// <summary>
/// Go: <c>lspwatcher.Watcher</c>. An in-process file watcher used as a
/// drop-in replacement for LSP-based file watching when the client does not
/// support dynamic registration of file watchers.
///
/// It manages a set of file system subscriptions identified by
/// WatcherID strings (matching the LSP server's project.WatcherID type).
/// Events are delivered to onChanges in batches,
/// shaped exactly like a <c>workspace/didChangeWatchedFiles</c> notification.
/// </summary>
internal sealed class LspFileWatcher(IFS fs, IWatcherBackend backend, Action<FileEvent[]> onChanges, Logger logger)
{
    /// <summary>
    /// throttleWindow mirrors VS Code's parcel watcher integration: give the
    /// first batch a short grace window so adjacent filesystem bursts coalesce.
    /// </summary>
    private const int ThrottleWindowMilliseconds = 75;

    private sealed class DefaultWatcherBackend(Watcher watcher) : IWatcherBackend
    {
        public (IGoCloser? subscription, Exception? err) WatchDirectory(RootedDirectoryPath dir, FileWatchCallback fn, params WatchOption[] opts) =>
            watcher.WatchDirectory(dir.AsString(), (events, err) =>
            {
                var typedEvents = new FileWatchEvent[events?.Count ?? 0];
                for (int i = 0; i < typedEvents.Length; i++)
                {
                    typedEvents[i] = new(TsPathUtil.RootedPathFromAbsolute(events![i].Path), events[i].Kind);
                }
                fn(typedEvents, err);
            }, opts);
    }

    private readonly Lock _lock = new();

    /// <summary>
    /// watches holds the watches associated with each LSP WatcherID. A single id
    /// may map to more than one watch because each FileSystemWatcher in the
    /// registration becomes its own watch (different roots and kinds).
    /// </summary>
    private Dictionary<string, List<DirectoryWatch>> _watches = [];
    private bool _closed;

    // Pending batch state, protected by the lock.
    private Dictionary<string, FileEvent>? _pending;
    private Timer? _flushTimer;

    /// <summary>
    /// Go: <c>New</c>, <c>NewWithFSWatcher</c>. Without <paramref name="watcher"/>, internal/fswatch's platform-default
    /// watcher implementation is used.
    /// </summary>
    public LspFileWatcher(IFS fs, Action<FileEvent[]> onChanges, Logger logger, Watcher? watcher = null)
        : this(fs, new DefaultWatcherBackend(watcher ?? FsWatchUtil.Default()), onChanges, logger)
    {
    }

    /// <summary>
    /// WatchFiles subscribes to each FileSystemWatcher under the given id.
    ///
    /// A watcher whose directory does not exist yet is not an error: an ancestor
    /// watch is installed on the nearest existing ancestor and the subscription is
    /// reported as successful, so the session's notion of "this watcher is alive"
    /// stays true for the subscription's whole lifetime. Only a genuine backend
    /// failure (e.g. resource exhaustion while watching an existing directory)
    /// causes WatchFiles to roll back the whole id and return an error, so the
    /// session's pending/retry path re-registers it on the next reevaluation.
    /// </summary>
    public Exception? WatchFiles(string id, ReadOnlySpan<FileSystemWatcher> fileSystemWatchers)
    {
        lock (_lock)
        {
            if (_closed) return GoErrors.New("lspwatcher: closed");
            // Mark the id as existing before installing any watches so a concurrent
            // WatchFiles for the same id is rejected.
            if (!_watches.TryAdd(id, [])) return GoErrors.New($"lspwatcher: watcher \"{id}\" already exists");
        }

        foreach (FileSystemWatcher fileSystemWatcher in fileSystemWatchers)
        {
            (RootedDirectoryPath directory, bool ok) = watchRoot(fileSystemWatcher);
            if (!ok || directory == default)
            {
                logger.Log($"lspwatcher: skipping watcher \"{id}\": unrecognized pattern \"{watchPatternString(fileSystemWatcher)}\"");
                continue;
            }
            var newWatch = new DirectoryWatch(this, directory, effectiveKind(fileSystemWatcher), isRecursiveGlob(fileSystemWatcher));
            if (newWatch.Reconcile(emitSyntheticCreates: false) is { } err)
            {
                logger.Log($"lspwatcher: failed to register watcher \"{id}\" for \"{directory}\": {err.Message}");
                newWatch.Close();
                // Roll back the whole id so the session's retry (MarkPending) can
                // cleanly re-register it. The session treats an id as a single unit.
                _ = UnwatchFiles(id);
                return GoErrors.New($"lspwatcher: failed to register one or more watchers for \"{id}\"");
            }
            bool isAdded;
            lock (_lock)
            {
                // DIVERGENCE: Go only asks whether the watcher is closed, and would keep a watch whose id was removed meanwhile.
                isAdded = !_closed && _watches.TryGetValue(id, out List<DirectoryWatch>? watches);
                if (isAdded) _watches[id].Add(newWatch);
            }
            if (!isAdded)
            {
                newWatch.Close();
                return GoErrors.New("lspwatcher: closed");
            }
        }
        return null;
    }

    /// <summary>UnwatchFiles tears down all subscriptions associated with id.</summary>
    public Exception? UnwatchFiles(string id)
    {
        List<DirectoryWatch>? watches;
        lock (_lock)
        {
            if (!_watches.Remove(id, out watches)) return GoErrors.New($"lspwatcher: no watcher with id \"{id}\"");
        }
        foreach (DirectoryWatch watch in watches)
        {
            watch.Close();
        }
        return null;
    }

    /// <summary>Close removes every subscription. Safe to call multiple times.</summary>
    public void Close()
    {
        Dictionary<string, List<DirectoryWatch>> watchesByID;
        lock (_lock)
        {
            if (_closed) return;
            _closed = true;
            watchesByID = _watches;
            _watches = [];
            _flushTimer?.Dispose();
            _flushTimer = null;
            _pending = null;
        }
        foreach (List<DirectoryWatch> watches in watchesByID.Values)
        {
            foreach (DirectoryWatch watch in watches)
            {
                watch.Close();
            }
        }
    }

    /// <summary>
    /// Go: <c>watch</c>. Represents one FileSystemWatcher from the LSP registration.
    ///
    /// The directory the session asks to watch may not exist yet (common in
    /// granular mode, where each probed-but-missing package directory becomes a
    /// watch) or may be deleted while watched. To honor the watch across those
    /// transitions, a watch maintains either:
    ///
    ///   - a "target" subscription rooted directly at the requested directory, once
    ///     it exists, or
    ///   - an "ancestor" subscription on the nearest existing ancestor
    ///     (non-recursive), used to detect the requested directory — or an
    ///     intermediate path component — being created, after which the watch
    ///     descends toward and eventually promotes to the target.
    ///
    /// When the target materializes, synthetic create events are emitted for it
    /// (and, depending on whether the watch is recursive, its immediate children or
    /// its whole subtree) so the session re-resolves files that appeared in the gap
    /// before the real subscription was installed.
    /// </summary>
    private sealed class DirectoryWatch(LspFileWatcher watcher, RootedDirectoryPath requestedDirectory, WatchKind kind, bool recursive)
    {
        private readonly Lock _lock = new();

        /// <summary>Current subscription (target or ancestor); null if none.</summary>
        private IGoCloser? _subscription;

        /// <summary>The directory <see cref="_subscription"/> is rooted at.</summary>
        private RootedDirectoryPath _watchedDirectory;

        /// <summary>Whether <see cref="_subscription"/> is rooted at the target directory.</summary>
        private bool _watchingTarget;
        private bool _closed;

        /// <summary>
        /// Close tears down the watch's current subscription and prevents any in-flight
        /// reconcile from reinstalling one.
        /// </summary>
        public void Close()
        {
            IGoCloser? subscription;
            lock (_lock)
            {
                _closed = true;
                subscription = Take();
            }
            _ = subscription?.Close();
        }

        private IGoCloser? Take()
        {
            IGoCloser? subscription = _subscription;
            _subscription = null;
            _watchedDirectory = default;
            _watchingTarget = false;
            return subscription;
        }

        /// <summary>
        /// Reconcile installs or advances this watch toward the target directory based
        /// on the current filesystem state. It is called at registration, whenever an
        /// ancestor watch observes activity, and after a target watch is terminated by
        /// deletion.
        ///
        /// emitSyntheticCreates controls whether promoting to the target emits synthetic
        /// create events: false for the initial install when the target already exists
        /// (the session already knows about those files), true for any missing→present
        /// recovery.
        ///
        /// It returns an error only on a genuine backend failure to install a
        /// watch; a missing target directory is handled by installing an ancestor watch
        /// and returns null.
        /// </summary>
        public Exception? Reconcile(bool emitSyntheticCreates)
        {
            lock (_lock)
            {
                while (true)
                {
                    if (_closed) return null;
                    if (watcher.DirectoryExists(requestedDirectory))
                    {
                        if (_watchingTarget && _subscription is not null) return null; // already watching the target
                        if (Subscribe(requestedDirectory, TargetCallback, recursive ? [FsWatchUtil.WithRecursive()] : []) is { } err) return err;
                        _watchingTarget = true;
                        if (emitSyntheticCreates) watcher.EmitSyntheticCreates(requestedDirectory, kind, recursive);
                        return null;
                    }

                    (RootedDirectoryPath ancestor, bool ok) = watcher.NearestExistingAncestor(requestedDirectory);
                    if (!ok)
                    {
                        // Nothing exists to watch (even the root is gone); drop any subscription.
                        _ = Take()?.Close();
                        return null;
                    }
                    if (!_watchingTarget && _subscription is not null && _watchedDirectory == ancestor) return null; // already watching the correct ancestor
                    if (Subscribe(ancestor, AncestorCallback, []) is { } ancestorErr) return ancestorErr;
                    _watchingTarget = false;
                    // The target may have appeared between the DirectoryExists check above
                    // and installing this ancestor subscription (e.g. an atomic tree
                    // creation), so loop to descend further or promote immediately. Any
                    // promotion from here on is a missing→present transition, so synthesize
                    // creates.
                    emitSyntheticCreates = true;
                }
            }
        }

        private Exception? Subscribe(RootedDirectoryPath directory, FileWatchCallback callback, WatchOption[] options)
        {
            (IGoCloser? subscription, Exception? err) = watcher.Backend.WatchDirectory(directory, callback, options);
            if (err is not null) return err;
            IGoCloser? previous = _subscription;
            _subscription = subscription;
            _watchedDirectory = directory;
            _ = previous?.Close();
            return null;
        }

        /// <summary>
        /// The fswatch callback for a target watch. It forwards events to the session and, on ErrWatchTerminated
        /// (the watched directory was deleted), falls back to watching the nearest
        /// existing ancestor so the watch re-attaches when the directory is recreated.
        /// </summary>
        private void TargetCallback(FileWatchEvent[] events, Exception? err)
        {
            bool terminated = false;
            if (err is not null)
            {
                if (GoErrors.Is(err, FsWatchUtil.ErrOverflow))
                {
                    watcher.Logger.Log($"lspwatcher: watch overflow in \"{requestedDirectory}\" (some events may have been dropped): {err.Message}");
                }
                else if (GoErrors.Is(err, FsWatchUtil.ErrWatchTerminated))
                {
                    terminated = true;
                    watcher.Logger.Log($"lspwatcher: watch terminated in \"{requestedDirectory}\" (directory removed): {err.Message}");
                }
                else watcher.Logger.Log($"lspwatcher: watch error in \"{requestedDirectory}\": {err.Message}");
            }
            if (events.Length > 0) watcher.ForwardEvents(kind, events);
            // The delete event for the directory was forwarded above; now
            // re-attach to the nearest existing ancestor.
            if (terminated) HandleTerminated();
        }

        /// <summary>
        /// HandleTerminated clears the dead target watch (the backend has already
        /// removed it) and re-evaluates, falling back to an ancestor watch on the nearest
        /// existing ancestor so the watch re-attaches when the directory reappears.
        /// Clearing the state first is essential: Reconcile would otherwise conclude the target is already
        /// watched, even though the subscription is dead — losing recovery if the
        /// directory is recreated before Reconcile runs.
        /// </summary>
        private void HandleTerminated()
        {
            IGoCloser? previous;
            lock (_lock)
            {
                if (_closed) return;
                previous = Take();
            }
            _ = previous?.Close();
            _ = Reconcile(emitSyntheticCreates: true);
        }

        /// <summary>
        /// The fswatch callback for an ancestor watch. Ancestor
        /// watches exist only to detect the target — or an intermediate path component —
        /// being created; their events are about ancestor directories the session
        /// doesn't track, so they are ignored and the watch is simply re-evaluated.
        /// </summary>
        private void AncestorCallback(FileWatchEvent[] events, Exception? err) => _ = Reconcile(emitSyntheticCreates: true);
    }

    private IWatcherBackend Backend => backend;

    private Logger Logger => logger;

    private bool DirectoryExists(RootedDirectoryPath directory) => fs.DirectoryExists(directory);

    /// <summary>
    /// NearestExistingAncestor returns the deepest existing directory that is dir or
    /// an ancestor of dir, walking upward. ok is false only if nothing in the chain
    /// (including the root) exists.
    /// </summary>
    private (RootedDirectoryPath directory, bool ok) NearestExistingAncestor(RootedDirectoryPath dir)
    {
        while (true)
        {
            if (fs.DirectoryExists(dir)) return (dir, true);
            RootedDirectoryPath parent = dir.AsPath().Directory();
            if (parent == dir) return (default, false);
            dir = parent;
        }
    }

    /// <summary>
    /// ForwardEvents translates fswatch events into LSP file events and enqueues
    /// them for the next debounced flush.
    /// </summary>
    private void ForwardEvents(WatchKind kind, FileWatchEvent[] events)
    {
        lock (_lock)
        {
            if (_closed) return;
            _pending ??= new(events.Length);
            foreach (FileWatchEvent e in events)
            {
                FileChangeType changeType;
                switch (e.Kind)
                {
                    case EventKind.EventUpdate:
                        // fswatch intentionally doesn't distinguish create vs update.
                        // For LSP consumers this is fine: callers infer create/update
                        // from their own cache and both should invalidate stale state.
                        if ((kind & (WatchKind.Create | WatchKind.Change)) == 0) continue;
                        changeType = FileChangeType.Changed;
                        break;
                    case EventKind.EventDelete:
                        if ((kind & WatchKind.Delete) == 0) continue;
                        changeType = FileChangeType.Deleted;
                        break;
                    default:
                        continue;
                }

                DocumentUri uri = LsConvUtil.PathToDocumentURI(e.Path);
                _pending[uri] = new FileEvent { Uri = uri, Type = changeType };
            }
            ScheduleFlushLocked();
        }
    }

    /// <summary>
    /// EmitSyntheticCreates enqueues synthetic create events after a target watch is
    /// (re)installed following a missing→present transition, so the session
    /// re-resolves files that appeared before the real watch existed. The target
    /// directory itself is always included; for a non-recursive watch its immediate
    /// children are added, and for a recursive watch its whole subtree is walked.
    /// Nothing is emitted if the watch doesn't request create notifications.
    /// </summary>
    private void EmitSyntheticCreates(RootedDirectoryPath directory, WatchKind kind, bool recursive)
    {
        if ((kind & WatchKind.Create) == 0) return;
        List<RootedPath> paths = [directory.AsPath()];
        if (recursive)
        {
            _ = VfsUtil.WalkDir(fs, directory.AsPath(), (path, _, err) =>
            {
                if (err is null && path != directory.AsPath()) paths.Add(path);
                return null;
            });
        }
        else
        {
            Entries entries = fs.GetAccessibleEntries(directory);
            foreach (string name in entries.Files) paths.Add(directory.ResolveFile(name).AsPath());
            foreach (string name in entries.Directories) paths.Add(directory.ResolveDirectory(name).AsPath());
        }

        lock (_lock)
        {
            if (_closed) return;
            _pending ??= new(paths.Count);
            foreach (RootedPath path in paths)
            {
                DocumentUri uri = LsConvUtil.PathToDocumentURI(path);
                // Do not clobber a more specific event already pending for the same path (e.g. a real delete).
                _pending.TryAdd(uri, new FileEvent { Uri = uri, Type = FileChangeType.Created });
            }
            ScheduleFlushLocked();
        }
    }

    /// <summary>
    /// ScheduleFlushLocked arms the debounce flush timer if it isn't already armed.
    /// Callers must hold the lock.
    /// </summary>
    private void ScheduleFlushLocked() => _flushTimer ??= new Timer(static self => ((LspFileWatcher)self!).Flush(), this, ThrottleWindowMilliseconds, Timeout.Infinite);

    private void Flush()
    {
        FileEvent[] changes;
        lock (_lock)
        {
            if (_closed) return;
            changes = _pending is null ? [] : [.. _pending.Values];
            _pending = null;
            _flushTimer?.Dispose();
            _flushTimer = null;
        }
        if (changes.Length > 0) onChanges(changes);
    }

    /// <summary>
    /// watchRoot extracts the directory the fswatch subscription should be
    /// rooted at from a FileSystemWatcher. The patterns the project layer
    /// produces are of the form <c>&lt;dir&gt;/**/*</c> (recursive) or <c>&lt;dir&gt;/*</c>
    /// (non-recursive, used by granular watch mode), either as a Pattern
    /// with a fully-qualified directory or as a RelativePattern with a
    /// file:// BaseUri, so the heuristic of "everything before the first
    /// glob meta character" is reliable. Use <see cref="isRecursiveGlob"/> to determine
    /// whether the subscription should be recursive.
    ///
    /// Returned roots are tspath-normalized (forward-slash) absolute paths.
    /// </summary>
    internal static (RootedDirectoryPath root, bool ok) watchRoot(FileSystemWatcher fileSystemWatcher)
    {
        if (fileSystemWatcher.GlobPattern.Pattern is { } pattern)
        {
            string root = rootFromGlob(pattern);
            if (root == "" || !TsPathUtil.PathIsAbsolute(root)) return (default, false);
            return (TsPathUtil.RootedDirectoryPathFromNormalized(root), true);
        }
        if (fileSystemWatcher.GlobPattern.RelativePattern is { BaseUri.URI: { } uri } relativePattern)
        {
            RootedFilePath @base = new DocumentUri(uri).FileName();
            if (@base != default)
            {
                return (TsPathUtil.RootedDirectoryPathFromPath(@base.AsPath()).ResolveDirectory(rootFromGlob(relativePattern.Pattern)), true);
            }
        }
        return (default, false);
    }

    internal static string rootFromGlob(string pattern)
    {
        pattern = TsPathUtil.NormalizeSlashes(pattern);
        int metaIndex = pattern.AsSpan().IndexOfAny("*?[{");
        string directory = (metaIndex < 0 ? pattern : pattern[..metaIndex]).TrimEnd('/');
        return metaIndex >= 0 && directory == "" ? "" : TsPathUtil.NormalizePath(directory);
    }

    private static string watchPatternString(FileSystemWatcher fileSystemWatcher)
    {
        if (fileSystemWatcher.GlobPattern.Pattern is { } pattern) return pattern;
        if (fileSystemWatcher.GlobPattern.RelativePattern is { } relativePattern) return relativePattern.BaseUri.URI?.ToString() + "/" + relativePattern.Pattern;
        return "";
    }

    /// <summary>
    /// isRecursiveGlob reports whether a FileSystemWatcher's pattern requests
    /// recursive watching (contains a <c>**</c> segment). Granular watch mode emits
    /// non-recursive <c>&lt;dir&gt;/*</c> patterns, which watch only the immediate directory.
    /// </summary>
    private static bool isRecursiveGlob(FileSystemWatcher fileSystemWatcher) => watchPatternString(fileSystemWatcher).Contains("**", StringComparison.Ordinal);

    private static WatchKind effectiveKind(FileSystemWatcher fileSystemWatcher) => fileSystemWatcher.Kind ?? WatchKind.Create | WatchKind.Change | WatchKind.Delete;
}
