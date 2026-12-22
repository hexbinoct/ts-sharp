// Ported from TypeScript v7.1.2: tsc/internal/execute/tsctests/mock_watch_backend.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using TsSharp.Core;
using TsSharp.Execute.WatchManaging;
using TsSharp.FsWatch;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Baselines.Tsc;

/// <summary>
/// Go: <c>tsctests.MockWatchBackend</c>. MockWatchBackend implements watchmanager.WatchBackend for testing. It records
/// all WatchDirectory calls so tests can verify that the correct watches are registered. Events can be delivered
/// through SendEvents, which routes them only through watches whose paths match, enforcing that tests fail if the
/// wrong watches are set up.
/// </summary>
public sealed class MockWatchBackend : WatchBackend
{
    private readonly Lock mu = new();
    public Dictionary<RootedDirectoryPath, MockWatch> Dirs;
    public Func<RootedDirectoryPath, bool> DirectoryExists; // if set, WatchDirectory fails for non-existent dirs
    public CaseSensitivity CaseSensitivity;

    /// <summary>NewMockWatchBackend creates a ready-to-use mock backend.</summary>
    public static MockWatchBackend NewMockWatchBackend() => new() { Dirs = new Dictionary<RootedDirectoryPath, MockWatch>() };

    /// <summary>HasWatches reports whether any watches have been registered.</summary>
    public bool HasWatches()
    {
        lock (mu)
        {
            return Dirs.Count > 0;
        }
    }

    public (IGoCloser[] closers, Exception err) WatchDirectories(TsSharp.Execute.WatchManaging.WatchDirectoryRequest[] requests)
    {
        lock (mu)
        {
            foreach (var request in requests)
            {
                if (DirectoryExists != null && !DirectoryExists(request.Dir))
                {
                    return (null, GoErrors.New("directory does not exist: " + request.Dir.AsString()));
                }
            }
            var closers = new IGoCloser[requests.Length];
            for (int i = 0; i < requests.Length; i++)
            {
                var request = requests[i];
                var w = new MockWatch { Path = request.Dir, Callback = request.Callback, Recursive = request.Recursive, Ignore = request.Ignore };
                Dirs[request.Dir] = w;
                closers[i] = w;
            }
            return (closers, null);
        }
    }

    private sealed class watchTarget
    {
        internal TsSharp.Execute.WatchManaging.WatchCallback cb;
        internal List<WatchEvent> events;
    }

    /// <summary>
    /// SendEvents routes events through the registered watch callbacks that match each event's path. Directory watches
    /// match if the event path is a child (or recursive descendant) of the watched directory. Events that match no
    /// watch are silently dropped — this is by design so that tests fail when the production code doesn't register
    /// the needed watches.
    /// </summary>
    public void SendEvents(List<Event> events)
    {
        // Snapshot callbacks under the lock, then invoke outside the lock
        // to avoid deadlock if the callback re-enters the mock.
        var targets = new Dictionary<MockWatch, watchTarget>(ReferenceEqualityComparer.Instance);
        lock (mu)
        {
            foreach (var e in events)
            {
                // Check directory watches.
                foreach (var (_, w) in Dirs)
                {
                    if (w.Closed)
                    {
                        continue;
                    }
                    var eventPath = TsPathUtil.ToRootedPath(e.Path, w.Path);
                    if (w.Ignore != null && w.Ignore(eventPath))
                    {
                        continue;
                    }
                    if (!pathIsUnder(eventPath, w.Path, w.Recursive, CaseSensitivity))
                    {
                        continue;
                    }
                    if (targets.TryGetValue(w, out var t))
                    {
                        t.events.Add(new WatchEvent { Path = eventPath, Kind = e.Kind });
                    }
                    else
                    {
                        targets[w] = new watchTarget { cb = w.Callback, events = [new WatchEvent { Path = eventPath, Kind = e.Kind }] };
                    }
                }
            }
        }

        foreach (var (_, t) in targets)
        {
            t.cb(t.events, null);
        }
    }

    /// <summary>
    /// SendOverflow simulates a kernel event-queue overflow by invoking every active watch callback with
    /// fswatch.ErrOverflow. The watch manager treats this as a signal that events were dropped and a full rebuild is
    /// required.
    /// </summary>
    public void SendOverflow()
    {
        var cbs = new List<TsSharp.Execute.WatchManaging.WatchCallback>();
        lock (mu)
        {
            foreach (var (_, w) in Dirs)
            {
                if (!w.Closed)
                {
                    cbs.Add(w.Callback);
                }
            }
        }
        foreach (var cb in cbs)
        {
            cb(null, FsWatchUtil.ErrOverflow);
        }
    }

    /// <summary>
    /// SendChangedPaths converts a list of file changes into fswatch events with appropriate event kinds and routes them
    /// through registered watches via SendEvents. For new/modified files, it also emits update events for their parent
    /// directories, simulating how real filesystem watchers report directory events.
    /// </summary>
    public void SendChangedPaths(List<FileChange> changes)
    {
        var events = new List<Event>((changes?.Count ?? 0) * 2);
        var seenDirs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in changes ?? [])
        {
            var kind = EventKind.EventUpdate;
            if (c.Deleted)
            {
                kind = EventKind.EventDelete;
            }
            events.Add(new Event { Kind = kind, Path = c.Path });
            // Emit update events for parent directories of changed files.
            // Real filesystem watchers deliver events to non-recursive watches
            // when a child directory is created, which the mock must replicate.
            string dir = GoPath.Dir(c.Path);
            while (dir != "" && dir != "/" && dir != ".")
            {
                if (!seenDirs.Add(dir))
                {
                    break;
                }
                events.Add(new Event { Kind = EventKind.EventUpdate, Path = dir });
                string parent = GoPath.Dir(dir);
                if (parent == dir)
                {
                    break;
                }
                dir = parent;
            }
        }
        SendEvents(events);
    }

    /// <summary>pathIsUnder reports whether eventPath is inside dir. If recursive is false, only direct children match.</summary>
    private static bool pathIsUnder(RootedPath eventPath, RootedDirectoryPath dir, bool recursive, CaseSensitivity caseSensitivity)
    {
        var dirKey = caseSensitivity.PathKey(dir.AsPath());
        var eventKey = caseSensitivity.PathKey(eventPath);
        if (dirKey == eventKey || !dirKey.ContainsPath(eventKey))
        {
            return false;
        }
        if (recursive)
        {
            return true;
        }
        return caseSensitivity.PathKey(eventPath.Directory().AsPath()) == dirKey;
    }

    /// <summary>
    /// WatchState returns a deterministic, human-readable summary of all active watches. This is intended to be
    /// included in test baselines so that watch registration correctness is verified via snapshot diffs.
    /// </summary>
    public string WatchState()
    {
        lock (mu)
        {
            var b = new StringBuilder();
            b.Append("Watch Registrations::\n");

            // Directory watches, sorted by path.
            var dirs = new List<RootedDirectoryPath>();
            foreach (var (dir, w) in Dirs)
            {
                if (!w.Closed)
                {
                    dirs.Add(dir);
                }
            }
            var sorted = dirs.ToArray();
            GoSort.SortFunc<RootedDirectoryPath>(sorted, static (a, b) => a.Compare(b));

            b.Append("Directory watches::\n");
            if (sorted.Length == 0)
            {
                b.Append("  (none)\n");
            }
            foreach (var d in sorted)
            {
                var w = Dirs[d];
                if (w.Recursive)
                {
                    b.Append("  ").Append(d.AsString()).Append(" (recursive)\n");
                }
                else
                {
                    b.Append("  ").Append(d.AsString()).Append('\n');
                }
            }

            return b.ToString();
        }
    }
}

/// <summary>Go: <c>tsctests.MockWatch</c>. MockWatch records a single registered watch.</summary>
public sealed class MockWatch : IGoCloser
{
    public RootedDirectoryPath Path;
    public TsSharp.Execute.WatchManaging.WatchCallback Callback;
    public bool Recursive;
    public Func<RootedPath, bool> Ignore;
    public bool Closed;

    public Exception Close()
    {
        Closed = true;
        return null;
    }
}
