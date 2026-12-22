// Ported from TypeScript v7.1.2: tsc/internal/fswatch/kqueue.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// kqueue.go: kqueue backend (macOS, FreeBSD, OpenBSD, NetBSD, DragonFlyBSD)
//
// Uses the kernel's kqueue/kevent mechanism to watch individual files and directories via EVFILT_VNODE. Unlike
// inotify, kqueue requires an open file descriptor per watched path, not just per directory. On macOS, O_EVTONLY
// opens files for event monitoring only; on other BSDs, O_RDONLY is used.
//
// Goroutines and threading:
//   - One long-lived goroutine (start), launched by watcherBase.run(). It owns the kevent(2) loop and runs for the
//     process lifetime. All event dispatch (compareDir, handleFileEvent) executes on this goroutine. compareDir and
//     handleFileEvent acquire b.mu for watch/fd lookups.
//   - subscribe/closeWatch run on the caller's goroutine under watcherBase.mu. subscribe acquires b.mu to register fd
//     mappings.
//
// Callback delivery: dirWatch.notify() posts to the shared process-wide debouncer, which invokes the WatchCallbacks on
// its own goroutine; never on the caller's goroutine or the event-loop goroutine.
//
// WatchDirectory flow:
//  1. Walk the target directory, building a path→dirEntry map (caller goroutine).
//  2. For every entry (file or directory), open an fd and register it with kqueue for EVFILT_VNODE events
//     (NOTE_DELETE, NOTE_WRITE, NOTE_EXTEND, NOTE_ATTRIB, NOTE_RENAME, NOTE_REVOKE). Store the fd↔dirEntry mapping.
//
// Event dispatch (on the start goroutine):
//   - NOTE_WRITE on a directory → compareDir: re-read the directory from disk, diff against the in-memory tree, emit
//     update events for new entries (opening + watching them) and delete events for removed ones (closing their fds).
//   - NOTE_DELETE / NOTE_RENAME / NOTE_REVOKE → close the stale fd. For a pure NOTE_DELETE on a file,
//     tryRewatchLocked checks whether the path was immediately recreated (atomic-save pattern) and emits update
//     instead of delete if so. Otherwise emit delete and remove from the tree. Directories skip tryRewatchLocked to
//     avoid spurious updates during RemoveAll races.
//   - NOTE_WRITE / NOTE_ATTRIB / NOTE_EXTEND on a file → emit update.
//   After processing all returned kevents, call dirWatch.notify() on each touched dirWatch to trigger the debouncer.
//
// Shutdown: write a byte to pipe[1] → kevent sees the pipe fd → loop exits → close all tracked fds, the kqueue fd, and
// the pipe.
//
// The port reaches kqueue(2), kevent(2), open(2) and stat(2) through P/Invoke, with the struct kevent and struct stat
// layouts of 64-bit macOS and FreeBSD (Go takes them from x/sys/unix). It has not been run: the sessions that ported
// it were Linux-only. On OpenBSD, NetBSD and DragonFly BSD (no .NET runtime) the backend is left unavailable.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using TsSharp.Core;

namespace TsSharp.FsWatch;

/// <summary>Go: <c>dirEntry</c>. dirEntry tracks a watched path for kqueue's fd↔path mapping.</summary>
internal sealed class kqueueDirEntry
{
    internal string path;
    internal string watchPath;
    internal bool isDir;
    internal int? state; // owns the current open fd, or nil after it is closed
    internal kqueueIdentity identity;
}

/// <summary>Go: <c>kqueueIdentity</c>.</summary>
internal readonly record struct kqueueIdentity(ulong device, ulong inode);

/// <summary>Go: <c>kqueueSubscription</c>.</summary>
internal sealed class kqueueSubscription
{
    internal dirWatch dirWatch;
    internal string path;
    internal Dictionary<string, kqueueDirEntry> entries;
}

/// <summary>Go: <c>kqueueBackend</c>.</summary>
internal sealed class kqueueBackend : watcherBase
{
    internal const short EVFILT_READ = -1;
    internal const short EVFILT_VNODE = -4;
    internal const ushort EV_ADD = 0x0001;
    internal const ushort EV_ENABLE = 0x0004;
    internal const ushort EV_CLEAR = 0x0020;
    internal const ushort EV_ERROR = 0x4000;
    internal const uint NOTE_DELETE = 0x00000001;
    internal const uint NOTE_WRITE = 0x00000002;
    internal const uint NOTE_EXTEND = 0x00000004;
    internal const uint NOTE_ATTRIB = 0x00000008;
    internal const uint NOTE_RENAME = 0x00000020;
    internal const uint NOTE_REVOKE = 0x00000040;
    private const int EINTR = 4;

    /// <summary>kqueueVnodeFflags lists the file and directory changes each watch reports.</summary>
    internal const uint kqueueVnodeFflags = NOTE_DELETE | NOTE_WRITE | NOTE_EXTEND | NOTE_ATTRIB | NOTE_RENAME | NOTE_REVOKE;

    // Go: mu sync.Mutex, the local lock for kqueue-specific maps (it shadows watcherBase.mu).
    private readonly Lock kqMu = new();
    internal int kq = -1;
    // pipeFDs[0] is read in the Start goroutine only. pipeFDs[1] is written
    // by Shutdown (any goroutine) to wake the loop, so it lives in
    // pipeWriteFD as an atomic with a sentinel of -1 once closed.
    private readonly int[] pipeFDs = [-1, -1];
    private int pipeWriteFD = -1;
    private Dictionary<string, List<kqueueSubscription>> subsByPath = new(StringComparer.Ordinal); // multimap<path, sub>
    private Dictionary<int, kqueueDirEntry> fdToEntry = [];
    private Dictionary<dirWatch, Dictionary<string, kqueueDirEntry>> entriesByWatch = new(ReferenceEqualityComparer.Instance);
    private readonly GoDoneChan endedSignal = new();

    // Persistent buffer reused across event batches. Only accessed
    // from the start goroutine, so no synchronization needed.
    private readonly HashSet<dirWatch> watchersTouched = new(ReferenceEqualityComparer.Instance);

    internal static void init()
    {
        if (kqueueSys.supported())
        {
            FsWatchUtil.kqueueWatcher.factory = static () => newKqueueBackend();
        }
    }

    private static kqueueBackend newKqueueBackend() => new();

    /// <summary>
    /// openForEvents opens a path for kqueue event monitoring. On darwin, O_EVTONLY opens the file for event
    /// notification without granting read access. On other BSDs, falls back to O_RDONLY.
    /// </summary>
    private static (int fd, Exception err) openForEvents(string path)
    {
        int flags = 0; // O_RDONLY
        if (OperatingSystem.IsMacOS())
        {
            flags = 0x8000; // O_EVTONLY, darwin-only
        }
        int fd = kqueueSys.open(path, flags);
        if (fd < 0)
        {
            return (-1, kqueueSys.lastErrno());
        }
        return (fd, null);
    }

    public override Exception start()
    {
        int kqfd = kqueueSys.kqueue();
        if (kqfd < 0)
        {
            var e = kqueueSys.lastErrno();
            return GoErrors.Errorf("unable to open kqueue: " + e.Message, e);
        }
        kq = kqfd;
        try
        {
            var (p0, p1, perr) = kqueueSys.pipe();
            if (perr != null)
            {
                return GoErrors.Errorf("unable to open pipe: " + perr.Message, perr);
            }
            pipeFDs[0] = p0;
            pipeFDs[1] = p1;
            Volatile.Write(ref pipeWriteFD, pipeFDs[1]);

            // WatchDirectory kqueue to the read side of the pipe so we can break the
            // loop on shutdown.
            var pipeEv = new kqueueSys.kevent_t { ident = (ulong)pipeFDs[0], filter = EVFILT_READ, flags = EV_ADD | EV_CLEAR };
            var kerr = kqueueSys.keventChange(kq, pipeEv);
            if (kerr != null)
            {
                return GoErrors.Errorf("unable to watch pipe: " + kerr.Message, kerr);
            }

            notifyStarted();

            var events = new kqueueSys.kevent_t[128];
            while (true)
            {
                var (n, err) = kqueueSys.keventWait(kq, events);
                if (err != null)
                {
                    if (err.errno == EINTR)
                    {
                        continue;
                    }
                    return GoErrors.Errorf("kevent error: " + err.Message, err);
                }

                var touched = watchersTouched;
                bool stop = false;
                for (int i = 0; i < n; i++)
                {
                    uint fflags = events[i].fflags;
                    ushort flags = events[i].flags;
                    int fd = (int)events[i].ident;
                    if (fd == pipeFDs[0])
                    {
                        stop = true;
                        break;
                    }

                    // EV_ERROR indicates kevent couldn't apply a changelist
                    // entry or that the kernel rejected the registration.
                    // Data carries the errno. Skip dispatching as a normal
                    // event since fflags are not meaningful in this case.
                    if ((flags & EV_ERROR) != 0)
                    {
                        continue;
                    }

                    kqueueDirEntry entry;
                    lock (kqMu)
                    {
                        fdToEntry.TryGetValue(fd, out entry);
                    }
                    if (entry == null)
                    {
                        continue;
                    }

                    if ((fflags & NOTE_WRITE) != 0 && entry.isDir)
                    {
                        compareDir(fd, entry.path, touched);
                        // NOTE_WRITE on a dir already ran compareDir above.
                        // On DragonFlyBSD, rename-over coalesces NOTE_DELETE
                        // with NOTE_WRITE on the parent directory (rather than
                        // firing NOTE_DELETE on the replaced file's fd).
                        // Skip handleFileEvent so we don't misinterpret the
                        // coalesced NOTE_DELETE as the directory itself being
                        // removed.
                        fflags &= ~NOTE_DELETE;
                    }
                    if ((fflags & ~NOTE_WRITE) != 0 || !entry.isDir)
                    {
                        handleFileEvent(fflags, entry, touched);
                    }
                }

                foreach (var w in touched)
                {
                    w.notify();
                }
                touched.Clear();
                if (stop)
                {
                    break;
                }
            }

            return null;
        }
        finally
        {
            closeSubscriptions();
            closeFDs();
            endedSignal.Close();
        }
    }

    private void closeFDs()
    {
        if (pipeFDs[0] >= 0)
        {
            kqueueSys.close(pipeFDs[0]);
            pipeFDs[0] = -1;
        }
        int fd = Interlocked.Exchange(ref pipeWriteFD, -1);
        if (fd >= 0)
        {
            kqueueSys.close(fd);
        }
        pipeFDs[1] = -1;
        if (kq >= 0)
        {
            kqueueSys.close(kq);
            kq = -1;
        }
    }

    private void closeSubscriptions()
    {
        lock (kqMu)
        {
            foreach (var (_, entries) in entriesByWatch)
            {
                cleanupEntriesLocked(entries);
            }
            subsByPath = new Dictionary<string, List<kqueueSubscription>>(StringComparer.Ordinal);
            fdToEntry = [];
            entriesByWatch = new Dictionary<dirWatch, Dictionary<string, kqueueDirEntry>>(ReferenceEqualityComparer.Instance);
        }
    }

    public override void shutdown()
    {
        int fd = Volatile.Read(ref pipeWriteFD);
        if (fd < 0)
        {
            return;
        }
        kqueueSys.writeByte(fd, (byte)'X');
        endedSignal.Wait();
    }

    private void handleFileEvent(uint fflags, kqueueDirEntry entry, HashSet<dirWatch> touched)
    {
        lock (kqMu)
        {
            if (entry.state == null)
            {
                return;
            }
            var subs = findSubscriptionsLocked(entry.path);

            if ((fflags & (NOTE_DELETE | NOTE_RENAME | NOTE_REVOKE)) != 0)
            {
                // Close the stale fd; the watched inode is gone.
                closeEntryLocked(entry);

                bool recreated = false;
                if ((fflags & NOTE_DELETE) != 0 && (fflags & (NOTE_RENAME | NOTE_REVOKE)) == 0 && !entry.isDir)
                {
                    recreated = tryRewatchLocked(entry);
                }
                if (!recreated)
                {
                    removePathLocked(entry, touched);
                    return;
                }
                foreach (var sub in subs)
                {
                    touched.Add(sub.dirWatch);
                    sub.dirWatch.events.update(sub.path);
                }
                return;
            }

            foreach (var sub in subs)
            {
                touched.Add(sub.dirWatch);
                if ((fflags & (NOTE_WRITE | NOTE_ATTRIB | NOTE_EXTEND)) != 0)
                {
                    sub.dirWatch.events.update(sub.path);
                }
            }
        }
    }

    /// <summary>
    /// An ancestor's removal may be the only event the kernel reports. Clean the affected trees, including entries
    /// without descriptors, but preserve watches already attached to a replacement inode at the same path.
    /// </summary>
    private void removePathLocked(kqueueDirEntry removed, HashSet<dirWatch> touched)
    {
        string root = removed.path;
        string prefix = root + goFilePath.Separator;
        foreach (var (w, entries) in new List<KeyValuePair<dirWatch, Dictionary<string, kqueueDirEntry>>>(entriesByWatch))
        {
            bool affected = false;
            if (entries.TryGetValue(root, out var rootEntry) && rootEntry != null)
            {
                affected = rootEntry == removed || rootEntry.state == null || rootEntry.identity == removed.identity;
            }
            else if (w.dir.StartsWith(prefix, StringComparison.Ordinal))
            {
                // A nested watch has no entry for the removed ancestor.
                // Its root fd still identifies whether it follows the
                // current path or belongs to the tree that moved away.
                var entry = entries[w.dir];
                var (st, err) = kqueueSys.stat(entry.watchPath);
                affected = err != null || entry.identity != new kqueueIdentity(st.device, st.inode);
            }
            if (!affected)
            {
                continue;
            }
            foreach (var (path, entry) in new List<KeyValuePair<string, kqueueDirEntry>>(entries))
            {
                if (path != root && !path.StartsWith(prefix, StringComparison.Ordinal))
                {
                    continue;
                }
                closeEntryLocked(entry);
                removeSubsForEntryLocked(path, entry);
                entries.Remove(path);
                w.events.remove(path);
                touched.Add(w);
                if (path == w.dir)
                {
                    w.events.setError(GoErrors.Errorf(FsWatchUtil.ErrWatchTerminated.Message + ": watched directory removed", FsWatchUtil.ErrWatchTerminated));
                    entriesByWatch.Remove(w);
                }
            }
        }
    }

    /// <summary>
    /// tryRewatchLocked checks whether a deleted path was immediately recreated with the same type. If so, it opens a
    /// new fd, registers a kqueue watch, and returns true. The caller should emit update instead of delete.
    /// </summary>
    private bool tryRewatchLocked(kqueueDirEntry entry)
    {
        var (st, err) = kqueueSys.lstat(entry.watchPath);
        if (err != null)
        {
            return false;
        }

        // Only fast-path when the recreated path has the same type;
        // a file→dir change needs a full tree rebuild via compareDir.
        bool newIsDir = st.isDir;
        if (newIsDir != entry.isDir)
        {
            return false;
        }

        return openEntryLocked(entry) == null;
    }

    private Exception openEntryLocked(kqueueDirEntry entry)
    {
        var (fd, err) = openForEvents(entry.watchPath);
        if (err != null)
        {
            return err;
        }
        var (st, serr) = kqueueSys.fstat(fd);
        if (serr != null)
        {
            kqueueSys.close(fd);
            return serr;
        }
        var ev = new kqueueSys.kevent_t { ident = (ulong)fd, filter = EVFILT_VNODE, flags = EV_ADD | EV_CLEAR | EV_ENABLE, fflags = kqueueVnodeFflags };
        var kerr = kqueueSys.keventChange(kq, ev);
        if (kerr != null)
        {
            kqueueSys.close(fd);
            return kerr;
        }
        entry.state = fd;
        entry.identity = new kqueueIdentity(st.device, st.inode);
        fdToEntry[fd] = entry;
        return null;
    }

    private void closeEntryLocked(kqueueDirEntry entry)
    {
        if (entry.state is int fd)
        {
            kqueueSys.close(fd);
            fdToEntry.Remove(fd);
            entry.state = null;
        }
    }

    private void removeSubsForEntryLocked(string path, kqueueDirEntry entry)
    {
        if (!subsByPath.TryGetValue(path, out var list))
        {
            return;
        }
        var kept = list.FindAll(sub => !(sub.entries.TryGetValue(path, out var e) && e == entry));
        if (kept.Count == 0)
        {
            subsByPath.Remove(path);
        }
        else
        {
            subsByPath[path] = kept;
        }
    }

    private List<kqueueSubscription> findSubscriptionsLocked(string path) =>
        subsByPath.TryGetValue(path, out var subs) ? [.. subs] : [];

    /// <summary>subscribe mirrors <c>kqueueBackend::subscribe</c>. Called under watcherBase.mu via watchAdd.</summary>
    public override Exception subscribe(dirWatch w)
    {
        // Build the entries map without registering any watches or
        // subscriptions. This avoids a data race: registering a subscription
        // publishes the entries map to the event loop (via subsByPath),
        // which could read it via compareDir while we're still populating it.
        var entries = new Dictionary<string, kqueueDirEntry>(StringComparer.Ordinal);
        var werr = FsWatchUtil.walkDir(w.physicalDir, w.recursive, (watchPath, isDir) =>
        {
            string path = w.displayPath(watchPath);
            entries[path] = new kqueueDirEntry { path = path, watchPath = watchPath, isDir = isDir };
            return null;
        });
        if (werr != null)
        {
            return werr;
        }

        // Open fds, register kevents, and publish subscriptions under b.mu.
        // Holding the lock for the entire block ensures that the event loop
        // cannot see a partially-built entries map, and that fds are always
        // tracked in fdToEntry (no leak on early return).
        lock (kqMu)
        {
            foreach (var (path, entry) in new List<KeyValuePair<string, kqueueDirEntry>>(entries))
            {
                var err = openEntryLocked(entry);
                if (err != null)
                {
                    if (path == w.dir)
                    {
                        cleanupEntriesLocked(entries);
                        return new dirWatchError(GoErrors.Errorf("error watching " + w.dir + ": " + err.Message, err), w);
                    }
                    entries.Remove(path);
                    continue;
                }
            }

            entriesByWatch[w] = entries;
            foreach (var path in entries.Keys)
            {
                var sub = new kqueueSubscription { dirWatch = w, path = path, entries = entries };
                if (!subsByPath.TryGetValue(path, out var list))
                {
                    subsByPath[path] = list = [];
                }
                list.Add(sub);
            }
            return null;
        }
    }

    /// <summary>
    /// cleanupEntriesLocked closes fds for all entries that have been opened. Called on subscribe failure to avoid fd
    /// leaks. Must be called under b.mu.
    /// </summary>
    private void cleanupEntriesLocked(Dictionary<string, kqueueDirEntry> entries)
    {
        foreach (var (_, e) in entries)
        {
            closeEntryLocked(e);
        }
    }

    /// <summary>watchPathLocked registers an entry while b.mu is held.</summary>
    private bool watchPathLocked(dirWatch w, string path, Dictionary<string, kqueueDirEntry> entries)
    {
        if (!entries.TryGetValue(path, out var entry) || entry == null)
        {
            return false;
        }
        var sub = new kqueueSubscription { dirWatch = w, path = path, entries = entries };
        if (entry.state == null)
        {
            if (openEntryLocked(entry) != null)
            {
                return false;
            }
        }
        if (!subsByPath.TryGetValue(path, out var list))
        {
            subsByPath[path] = list = [];
        }
        list.Add(sub);
        return true;
    }

    private sealed class diskSnapshot
    {
        internal List<(string name, bool isDir)> entries;
        internal HashSet<string> currentDisplayPaths;
    }

    /// <summary>
    /// compareDir mirrors <c>kqueueBackend::compareDir</c>. Triggered when a watched directory has NOTE_WRITE: list the
    /// dir, diff against the tree, emit create/remove events.
    /// </summary>
    private bool compareDir(int _, string path, HashSet<dirWatch> touched)
    {
        lock (kqMu)
        {
            var subs = findSubscriptionsLocked(path);

            // For non-recursive subscriptions, only compareDir on the root dir.
            // NOTE_WRITE on a child dir means something changed inside it, but
            // non-recursive mode shouldn't report those changes. Emit an update
            // for the child dir itself (its metadata changed) and return.
            var filteredSubs = new List<kqueueSubscription>();
            foreach (var s in subs)
            {
                if (!s.dirWatch.recursive && path != s.dirWatch.dir)
                {
                    s.dirWatch.events.update(path);
                    touched.Add(s.dirWatch);
                }
                else
                {
                    filteredSubs.Add(s);
                }
            }
            if (filteredSubs.Count == 0)
            {
                return true;
            }
            subs = filteredSubs;

            string dirStart = path + goFilePath.Separator;
            var snapshots = new Dictionary<string, diskSnapshot>(StringComparer.Ordinal);

            // Each subscription has its own entries map (built in subscribe).
            // Multiple subs at the same path arise from multiple dirWatches
            // covering overlapping subtrees; their maps are always distinct, so
            // we iterate subs directly rather than trying to dedup by map identity.
            foreach (var sub in subs)
            {
                if (!sub.entries.TryGetValue(path, out var baseEntry) || baseEntry == null)
                {
                    continue;
                }
                string watchPath = baseEntry.watchPath;
                string watchDirStart = watchPath + goFilePath.Separator;

                if (!snapshots.TryGetValue(watchPath, out var snapshot))
                {
                    var (diskEntries, err) = readEntries(watchPath);
                    if (err != null)
                    {
                        continue;
                    }
                    snapshot = new diskSnapshot { entries = diskEntries, currentDisplayPaths = new HashSet<string>(diskEntries.Count, StringComparer.Ordinal) };
                    foreach (var ent in diskEntries)
                    {
                        snapshot.currentDisplayPaths.Add(dirStart + ent.name);
                    }
                    snapshots[watchPath] = snapshot;
                }

                var entries = sub.entries;
                foreach (var ent in snapshot.entries)
                {
                    string fullPath = dirStart + ent.name;
                    string fullWatchPath = watchDirStart + ent.name;

                    if (entries.TryGetValue(fullPath, out var existing) && existing != null)
                    {
                        if (existing.state != null)
                        {
                            // Check if the fd still refers to the same inode as
                            // the path on disk. On DragonFlyBSD, rename-over
                            // doesn't fire NOTE_DELETE on the replaced file's fd,
                            // leaving a stale entry whose fd points to the old
                            // (now unlinked) inode.
                            if (existing.state is int fd)
                            {
                                // Event descriptors follow symlinks. Use the link's
                                // own identity only when its target cannot be resolved.
                                var (pathSt, pathErr) = kqueueSys.stat(fullWatchPath);
                                if (pathErr != null)
                                {
                                    (pathSt, pathErr) = kqueueSys.lstat(fullWatchPath);
                                }
                                var (fdSt, fdErr) = kqueueSys.fstat(fd);
                                if (fdErr == null && pathErr == null)
                                {
                                    if (fdSt.device != pathSt.device || fdSt.inode != pathSt.inode)
                                    {
                                        // Inode changed: path was replaced.
                                        removePathLocked(existing, touched);
                                        entries[fullPath] = existing;
                                        existing.isDir = ent.isDir;
                                    }
                                }
                            }
                        }
                        if (existing.state != null)
                        {
                            continue;
                        }
                        // Entry exists but fd is stale: the file was replaced.
                        // Re-watch it and emit an update.
                        if (!watchPathLocked(sub.dirWatch, fullPath, entries))
                        {
                            continue;
                        }
                        sub.dirWatch.events.create(fullPath);
                        touched.Add(sub.dirWatch);
                        if (ent.isDir && sub.dirWatch.recursive)
                        {
                            walkNewDir(sub.dirWatch, fullWatchPath, entries);
                        }
                        continue;
                    }
                    var e = new kqueueDirEntry { path = fullPath, watchPath = fullWatchPath, isDir = ent.isDir };
                    entries[fullPath] = e;
                    if (!watchPathLocked(sub.dirWatch, fullPath, entries))
                    {
                        entries.Remove(fullPath);
                        continue;
                    }
                    sub.dirWatch.events.create(fullPath);
                    touched.Add(sub.dirWatch);

                    // For recursive subscriptions, walk into the new directory
                    // to catch pre-populated subdirectories (e.g. a directory
                    // tree moved into the watched area).
                    if (ent.isDir && sub.dirWatch.recursive)
                    {
                        walkNewDir(sub.dirWatch, fullWatchPath, entries);
                    }
                }

                // Detect removals: entries directly under dirStart that no longer
                // exist on disk.
                var toRemove = new List<string>();
                foreach (var p in entries.Keys)
                {
                    if (!p.StartsWith(dirStart, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    string rest = p[dirStart.Length..];
                    if (rest.Contains(goFilePath.Separator, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (snapshot.currentDisplayPaths.Contains(p))
                    {
                        continue;
                    }
                    toRemove.Add(p);
                }
                foreach (var p in toRemove)
                {
                    // Go: b.removePathLocked(entries[p], touched); an earlier removal may already have dropped p.
                    if (entries.TryGetValue(p, out var removed))
                    {
                        removePathLocked(removed, touched);
                    }
                }
            }
            return true;
        }
    }

    /// <summary>The walkDir callback compareDir runs over a newly seen directory (both of Go's copies are identical).</summary>
    private void walkNewDir(dirWatch w, string fullWatchPath, Dictionary<string, kqueueDirEntry> entries)
    {
        FsWatchUtil.walkDir(fullWatchPath, true, (p, pIsDir) =>
        {
            if (p == fullWatchPath)
            {
                return null; // already handled above
            }
            string displayPath = w.displayPath(p);
            entries[displayPath] = new kqueueDirEntry { path = displayPath, watchPath = p, isDir = pIsDir };
            w.events.create(displayPath);
            watchPathLocked(w, displayPath, entries);
            return null;
        });
    }

    /// <summary>readEntries lists directory entries (excluding "." and "..") at path, sorted by name (os.ReadDir).</summary>
    private static (List<(string name, bool isDir)> entries, Exception err) readEntries(string path)
    {
        var (entries, err) = FsWatchUtil.readDirEntries(path);
        if (err != null)
        {
            return (null, err);
        }
        entries.Sort(static (a, b) => string.CompareOrdinal(a.name, b.name));
        return (entries, null);
    }

    /// <summary>closeWatch mirrors <c>kqueueBackend::closeWatch</c>.</summary>
    public override Exception closeWatch(dirWatch w)
    {
        lock (kqMu)
        {
            if (entriesByWatch.TryGetValue(w, out var entries))
            {
                foreach (var (path, entry) in entries)
                {
                    closeEntryLocked(entry);
                    removeSubsForEntryLocked(path, entry);
                }
            }
            entriesByWatch.Remove(w);
            return null;
        }
    }
}

/// <summary>
/// The kqueue(2), kevent(2), open(2), stat(2) and pipe(2) calls kqueue.go makes through x/sys/unix, with the struct
/// kevent and struct stat layouts of 64-bit macOS and FreeBSD.
/// </summary>
internal static unsafe partial class kqueueSys
{
    /// <summary>Go: <c>unix.Kevent_t</c> (the fields both platforms share; FreeBSD appends <c>ext[4]</c>).</summary>
    internal struct kevent_t
    {
        internal ulong ident;
        internal short filter;
        internal ushort flags;
        internal uint fflags;
        internal long data;
        internal nint udata;
    }

    /// <summary>The fields of <c>unix.Stat_t</c> kqueue.go reads.</summary>
    internal readonly record struct statResult(ulong device, ulong inode, bool isDir);

    private const uint S_IFMT = 0xF000;
    private const uint S_IFDIR = 0x4000;

    private static bool isDarwin => OperatingSystem.IsMacOS();

    /// <summary>Whether the port knows the kevent and stat layouts of this OS and architecture.</summary>
    internal static bool supported() =>
        (OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD()) && Environment.Is64BitProcess;

    private static int keventSize => isDarwin ? 32 : 64;

    internal static errnoError lastErrno()
    {
        int errno = Marshal.GetLastPInvokeError();
        return new errnoError(Marshal.GetPInvokeErrorMessage(errno), errno);
    }

    internal static int kqueue() => isDarwin ? DarwinLibc.kqueue() : FreeBsdLibc.kqueue();

    internal static int open(string path, int flags) => isDarwin ? DarwinLibc.open(path, flags) : FreeBsdLibc.open(path, flags);

    internal static int close(int fd) => isDarwin ? DarwinLibc.close(fd) : FreeBsdLibc.close(fd);

    internal static void writeByte(int fd, byte b)
    {
        if (isDarwin)
        {
            DarwinLibc.write(fd, &b, 1);
        }
        else
        {
            FreeBsdLibc.write(fd, &b, 1);
        }
    }

    /// <summary>Go: <c>unix.Pipe(fds)</c>.</summary>
    internal static (int r, int w, errnoError err) pipe()
    {
        int* fds = stackalloc int[2];
        int rc = isDarwin ? DarwinLibc.pipe(fds) : FreeBsdLibc.pipe(fds);
        if (rc != 0)
        {
            return (-1, -1, lastErrno());
        }
        return (fds[0], fds[1], null);
    }

    private static void writeKevent(byte* p, in kevent_t ev)
    {
        new Span<byte>(p, keventSize).Clear();
        *(ulong*)p = ev.ident;
        *(short*)(p + 8) = ev.filter;
        *(ushort*)(p + 10) = ev.flags;
        *(uint*)(p + 12) = ev.fflags;
        *(long*)(p + 16) = ev.data;
        *(nint*)(p + 24) = ev.udata;
    }

    private static kevent_t readKevent(byte* p) => new()
    {
        ident = *(ulong*)p,
        filter = *(short*)(p + 8),
        flags = *(ushort*)(p + 10),
        fflags = *(uint*)(p + 12),
        data = *(long*)(p + 16),
        udata = *(nint*)(p + 24),
    };

    /// <summary>Go: <c>unix.Kevent(kq, []unix.Kevent_t{ev}, nil, nil)</c>.</summary>
    internal static errnoError keventChange(int kq, in kevent_t ev)
    {
        byte* buf = stackalloc byte[64];
        writeKevent(buf, ev);
        int rc = isDarwin ? DarwinLibc.kevent(kq, buf, 1, null, 0, null) : FreeBsdLibc.kevent(kq, buf, 1, null, 0, null);
        return rc < 0 ? lastErrno() : null;
    }

    /// <summary>Go: <c>unix.Kevent(kq, nil, events, nil)</c>: blocks until at least one event arrives.</summary>
    internal static (int n, errnoError err) keventWait(int kq, kevent_t[] events)
    {
        int size = keventSize;
        var raw = new byte[size * events.Length];
        int n;
        fixed (byte* p = raw)
        {
            n = isDarwin ? DarwinLibc.kevent(kq, null, 0, p, events.Length, null) : FreeBsdLibc.kevent(kq, null, 0, p, events.Length, null);
            if (n < 0)
            {
                return (0, lastErrno());
            }
            for (int i = 0; i < n; i++)
            {
                events[i] = readKevent(p + (i * size));
            }
        }
        return (n, null);
    }

    private static statResult decodeStat(byte* buf)
    {
        if (isDarwin)
        {
            // struct stat (64-bit inodes): dev_t st_dev (int32) @0, mode_t st_mode (uint16) @4, ino_t st_ino @8.
            ulong dev = (ulong)(long)*(int*)buf;
            uint mode = *(ushort*)(buf + 4);
            ulong ino = *(ulong*)(buf + 8);
            return new statResult(dev, ino, (mode & S_IFMT) == S_IFDIR);
        }
        // FreeBSD ≥ 12: dev_t st_dev (uint64) @0, ino_t st_ino (uint64) @8, nlink_t @16, mode_t st_mode (uint16) @24.
        ulong fdev = *(ulong*)buf;
        ulong fino = *(ulong*)(buf + 8);
        uint fmode = *(ushort*)(buf + 24);
        return new statResult(fdev, fino, (fmode & S_IFMT) == S_IFDIR);
    }

    /// <summary>Go: <c>unix.Stat(path, &amp;st)</c>.</summary>
    internal static (statResult st, errnoError err) stat(string path)
    {
        byte* buf = stackalloc byte[512];
        int rc = isDarwin ? DarwinLibc.stat64(path, buf) : FreeBsdLibc.stat(path, buf);
        return rc != 0 ? (default, lastErrno()) : (decodeStat(buf), null);
    }

    /// <summary>Go: <c>unix.Lstat(path, &amp;st)</c>.</summary>
    internal static (statResult st, errnoError err) lstat(string path)
    {
        byte* buf = stackalloc byte[512];
        int rc = isDarwin ? DarwinLibc.lstat64(path, buf) : FreeBsdLibc.lstat(path, buf);
        return rc != 0 ? (default, lastErrno()) : (decodeStat(buf), null);
    }

    /// <summary>Go: <c>unix.Fstat(fd, &amp;st)</c>.</summary>
    internal static (statResult st, errnoError err) fstat(int fd)
    {
        byte* buf = stackalloc byte[512];
        int rc = isDarwin ? DarwinLibc.fstat64(fd, buf) : FreeBsdLibc.fstat(fd, buf);
        return rc != 0 ? (default, lastErrno()) : (decodeStat(buf), null);
    }

    /// <summary>libSystem imports (Go's x/sys/unix calls the same libc entry points on darwin).</summary>
    private static partial class DarwinLibc
    {
        private const string LibSystem = "/usr/lib/libSystem.B.dylib";

        [LibraryImport(LibSystem, SetLastError = true)]
        internal static partial int kqueue();

        [LibraryImport(LibSystem, SetLastError = true)]
        internal static partial int kevent(int kq, byte* changelist, int nchanges, byte* eventlist, int nevents, void* timeout);

        // open(2) is variadic; the mode argument is only read with O_CREAT, which kqueue.go never passes.
        [LibraryImport(LibSystem, SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        internal static partial int open(string path, int flags);

        [LibraryImport(LibSystem, SetLastError = true)]
        internal static partial int close(int fd);

        [LibraryImport(LibSystem, SetLastError = true)]
        internal static partial nint write(int fd, byte* buf, nuint count);

        [LibraryImport(LibSystem, SetLastError = true)]
        internal static partial int pipe(int* fds);

        [LibraryImport(LibSystem, SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        internal static partial int stat64(string path, byte* buf);

        [LibraryImport(LibSystem, SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        internal static partial int lstat64(string path, byte* buf);

        [LibraryImport(LibSystem, SetLastError = true)]
        internal static partial int fstat64(int fd, byte* buf);
    }

    /// <summary>FreeBSD libc imports.</summary>
    private static partial class FreeBsdLibc
    {
        private const string LibC = "libc.so.7";

        [LibraryImport(LibC, SetLastError = true)]
        internal static partial int kqueue();

        [LibraryImport(LibC, SetLastError = true)]
        internal static partial int kevent(int kq, byte* changelist, int nchanges, byte* eventlist, int nevents, void* timeout);

        // open(2) is variadic; the mode argument is only read with O_CREAT, which kqueue.go never passes.
        [LibraryImport(LibC, SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        internal static partial int open(string path, int flags);

        [LibraryImport(LibC, SetLastError = true)]
        internal static partial int close(int fd);

        [LibraryImport(LibC, SetLastError = true)]
        internal static partial nint write(int fd, byte* buf, nuint count);

        [LibraryImport(LibC, SetLastError = true)]
        internal static partial int pipe(int* fds);

        [LibraryImport(LibC, SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        internal static partial int stat(string path, byte* buf);

        [LibraryImport(LibC, SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        internal static partial int lstat(string path, byte* buf);

        [LibraryImport(LibC, SetLastError = true)]
        internal static partial int fstat(int fd, byte* buf);
    }
}
