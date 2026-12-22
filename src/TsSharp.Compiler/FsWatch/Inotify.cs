// Ported from TypeScript v7.1.2: tsc/internal/fswatch/inotify_linux.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// inotify_linux.go: Linux inotify backend
//
// Uses the kernel's inotify(7) subsystem to watch directory trees. A single inotify instance serves all
// subscriptions for the process lifetime. One long-lived goroutine (start) owns the poll(2) loop; all event reading
// and dispatch run on it under b.mu. subscribe/closeWatch run on the caller's goroutine under watcherBase.mu.
// dirWatch.notify() posts to the backend's debouncer, which invokes the WatchCallbacks on its own goroutine.
// Shutdown: write a byte to pipe[1] → poll sees POLLIN on pipe[0] → loop exits → closeFDs.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using TsSharp.Core;

namespace TsSharp.FsWatch;

/// <summary>Go: <c>inotifySubscription</c>.</summary>
internal sealed class inotifySubscription
{
    internal string path;
    internal string watchPath;
    internal dirWatch dirWatch;
    internal int wd;
}

/// <summary>Go: <c>inotifyBackend</c>.</summary>
internal sealed unsafe partial class inotifyBackend : watcherBase
{
    private const uint IN_MODIFY = 0x00000002;
    private const uint IN_MOVED_FROM = 0x00000040;
    private const uint IN_MOVED_TO = 0x00000080;
    private const uint IN_CREATE = 0x00000100;
    private const uint IN_DELETE = 0x00000200;
    private const uint IN_DELETE_SELF = 0x00000400;
    private const uint IN_MOVE_SELF = 0x00000800;
    private const uint IN_Q_OVERFLOW = 0x00004000;
    private const uint IN_ONLYDIR = 0x01000000;
    private const uint IN_DONT_FOLLOW = 0x02000000;
    private const uint IN_EXCL_UNLINK = 0x04000000;
    private const uint IN_ISDIR = 0x40000000;
    private const int O_NONBLOCK = 0x800;
    private const int O_CLOEXEC = 0x80000;
    private const int IN_NONBLOCK = O_NONBLOCK;
    private const int IN_CLOEXEC = O_CLOEXEC;
    private const short POLLIN = 1;
    private const int EINTR = 4;
    private const int EAGAIN = 11;
    private const int SizeofInotifyEvent = 16;

    private const uint inotifyMask = IN_CREATE |
        IN_DELETE |
        IN_DELETE_SELF |
        IN_MODIFY |
        IN_MOVE_SELF |
        IN_MOVED_FROM |
        IN_MOVED_TO |
        IN_DONT_FOLLOW |
        IN_ONLYDIR |
        IN_EXCL_UNLINK;
    private const int inotifyBufferSize = 8192;

    private readonly int[] pipeFDs = [-1, -1];
    // pipeWriteFD shadows pipeFDs[1] as an atomic so shutdown (any goroutine)
    // can safely race against the start goroutine's deferred closeFDs.
    // Sentinel -1 once closed.
    private int pipeWriteFD = -1;
    private int inotify = -1;
    private readonly Dictionary<int, List<inotifySubscription>> subscriptions = []; // multimap<wd, sub>
    private readonly GoDoneChan endedSignal = new();

    // Persistent buffers reused across handleEvents calls. Only accessed
    // from the start goroutine, so no synchronization needed.
    private readonly byte[] readBuf = new byte[inotifyBufferSize];
    private readonly HashSet<dirWatch> watchersTouched = new(ReferenceEqualityComparer.Instance);

    internal static void init()
    {
        FsWatchUtil.inotifyWatcher.factory = static () => newInotifyBackend();
    }

    private static inotifyBackend newInotifyBackend() => new();

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int fd;
        public short events;
        public short revents;
    }

    [LibraryImport("libc", EntryPoint = "pipe2", SetLastError = true)]
    private static partial int pipe2(int* fds, int flags);

    [LibraryImport("libc", EntryPoint = "inotify_init1", SetLastError = true)]
    private static partial int inotify_init1(int flags);

    [LibraryImport("libc", EntryPoint = "inotify_add_watch", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int inotify_add_watch(int fd, string pathname, uint mask);

    [LibraryImport("libc", EntryPoint = "inotify_rm_watch", SetLastError = true)]
    private static partial int inotify_rm_watch(int fd, int wd);

    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static partial int poll(PollFd* fds, nuint nfds, int timeout);

    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    private static partial nint read(int fd, byte* buf, nuint count);

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    private static partial nint write(int fd, byte* buf, nuint count);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    private static partial int close(int fd);

    private static Exception errnoErr(string what, int errno) =>
        GoErrors.Errorf(what + ": " + Marshal.GetPInvokeErrorMessage(errno), new errnoError(Marshal.GetPInvokeErrorMessage(errno), errno));

    /// <summary>start mirrors <c>inotifyBackend::start</c>.</summary>
    public override Exception start()
    {
        // Create a pipe so we can wake the poll(2) loop on shutdown.
        int* fds = stackalloc int[2];
        if (pipe2(fds, O_CLOEXEC | O_NONBLOCK) != 0)
        {
            return errnoErr("unable to open pipe", Marshal.GetLastPInvokeError());
        }
        pipeFDs[0] = fds[0];
        pipeFDs[1] = fds[1];
        Volatile.Write(ref pipeWriteFD, pipeFDs[1]);
        try
        {
            int fd = inotify_init1(IN_NONBLOCK | IN_CLOEXEC);
            if (fd < 0)
            {
                return errnoErr("unable to initialize inotify", Marshal.GetLastPInvokeError());
            }
            inotify = fd;

            PollFd* pollfds = stackalloc PollFd[2];
            pollfds[0] = new PollFd { fd = pipeFDs[0], events = POLLIN };
            pollfds[1] = new PollFd { fd = inotify, events = POLLIN };

            notifyStarted();

            while (true)
            {
                pollfds[0].revents = 0;
                pollfds[1].revents = 0;
                int n = poll(pollfds, 2, 500);
                if (n < 0)
                {
                    int errno = Marshal.GetLastPInvokeError();
                    if (errno == EINTR)
                    {
                        continue;
                    }
                    return errnoErr("unable to poll", errno);
                }
                if (pollfds[0].revents != 0)
                {
                    break;
                }
                if (pollfds[1].revents != 0)
                {
                    var err = handleEvents();
                    if (err != null)
                    {
                        return err;
                    }
                }
            }

            return null;
        }
        finally
        {
            closeFDs();
            endedSignal.Close();
        }
    }

    /// <summary>
    /// closeFDs runs in the start goroutine after the poll loop exits. Takes b.mu so the writes to b.inotify /
    /// b.pipeFDs synchronize-against the reads in closeWatch / subscribe (both of which run under b.mu).
    /// </summary>
    private void closeFDs()
    {
        lock (mu)
        {
            if (pipeFDs[0] >= 0)
            {
                close(pipeFDs[0]);
                pipeFDs[0] = -1;
            }
            int fd = Interlocked.Exchange(ref pipeWriteFD, -1);
            if (fd >= 0)
            {
                close(fd);
            }
            pipeFDs[1] = -1;
            if (inotify >= 0)
            {
                close(inotify);
                inotify = -1;
            }
        }
    }

    /// <summary>
    /// shutdown is the equivalent of the destructor's pipe-write+wait. Reads the pipe write fd via atomic so it's safe
    /// to race against the start goroutine's deferred closeFDs.
    /// </summary>
    public override void shutdown()
    {
        int fd = Volatile.Read(ref pipeWriteFD);
        if (fd < 0)
        {
            return;
        }
        byte x = (byte)'X';
        write(fd, &x, 1);
        endedSignal.Wait();
    }

    /// <summary>
    /// subscribe mirrors <c>inotifyBackend::subscribe</c>. Called via the watcherBase virtual dispatch under b.mu (so
    /// it's serialized against handleEvent).
    /// </summary>
    public override Exception subscribe(dirWatch w)
    {
        if (!w.recursive)
        {
            var (_, err) = watchDir(w, w.dir, w.physicalDir);
            if (err != null)
            {
                return new dirWatchError(GoErrors.Errorf("inotify_add_watch on '" + w.dir + "' failed: " + err.Message, err), w);
            }
            return null;
        }
        var werr = FsWatchUtil.walkDir(w.physicalDir, true, (watchPath, isDir) =>
        {
            if (!isDir)
            {
                return null;
            }
            string path = w.displayPath(watchPath);
            var (_, err) = watchDir(w, path, watchPath);
            if (err != null)
            {
                return new dirWatchError(GoErrors.Errorf("inotify_add_watch on '" + path + "' failed: " + err.Message, err), w);
            }
            return null;
        });
        if (werr != null)
        {
            closeWatch(w);
            return werr;
        }
        return null;
    }

    /// <summary>watchDir registers an inotify watch on path and records the resulting subscription. Returns the kernel watch descriptor on success.</summary>
    private (int wd, Exception err) watchDir(dirWatch w, string path, string watchPath)
    {
        int wd = inotify_add_watch(inotify, watchPath, inotifyMask);
        if (wd < 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            return (0, new errnoError(Marshal.GetPInvokeErrorMessage(errno), errno));
        }
        var sub = new inotifySubscription { path = path, watchPath = watchPath, dirWatch = w, wd = wd };
        if (!subscriptions.TryGetValue(wd, out var list))
        {
            subscriptions[wd] = list = [];
        }
        list.Add(sub);
        return (wd, null);
    }

    /// <summary>handleEvents mirrors <c>inotifyBackend::handleEvents</c>.</summary>
    private Exception handleEvents()
    {
        var buf = readBuf;
        var touched = watchersTouched;

        while (true)
        {
            nint n;
            fixed (byte* p = buf)
            {
                n = read(inotify, p, (nuint)buf.Length);
            }
            if (n < 0)
            {
                int errno = Marshal.GetLastPInvokeError();
                if (errno == EAGAIN)
                {
                    break;
                }
                return errnoErr("Error reading from inotify", errno);
            }
            if (n == 0)
            {
                break;
            }
            // Walk the buffer.
            for (int offset = 0; offset < n;)
            {
                // read(2) on an inotify fd only returns whole, suitably aligned event records,
                // so a full header starts at every record offset below n.
                int wd = BitConverter.ToInt32(buf, offset);
                uint mask = BitConverter.ToUInt32(buf, offset + 4);
                uint len = BitConverter.ToUInt32(buf, offset + 12);
                int recordSize = SizeofInotifyEvent + (int)len;
                string name = "";
                if (len > 0)
                {
                    // Name is NUL-terminated; trim trailing zeros.
                    var nameBytes = buf.AsSpan(offset + SizeofInotifyEvent, (int)len);
                    int nul = nameBytes.IndexOf((byte)0);
                    if (nul >= 0)
                    {
                        nameBytes = nameBytes[..nul];
                    }
                    name = Encoding.UTF8.GetString(nameBytes);
                }

                if ((mask & IN_Q_OVERFLOW) != 0)
                {
                    lock (mu)
                    {
                        foreach (var (_, subs) in subscriptions)
                        {
                            foreach (var sub in subs)
                            {
                                sub.dirWatch.events.setError(FsWatchUtil.ErrOverflow);
                                touched.Add(sub.dirWatch);
                            }
                        }
                    }
                    offset += recordSize;
                    continue;
                }

                handleEvent(wd, mask, name, touched);
                offset += recordSize;
            }
        }
        foreach (var w in touched)
        {
            w.notify();
        }
        touched.Clear();
        return null;
    }

    /// <summary>handleEvent mirrors <c>inotifyBackend::handleEvent</c>.</summary>
    private void handleEvent(int wd, uint mask, string name, HashSet<dirWatch> touched)
    {
        lock (mu)
        {
            // b.subscriptions[wd] holds at most one entry per inotifySubscription (watchDir always appends a fresh
            // object), so no dedup is necessary.
            if (!subscriptions.TryGetValue(wd, out var subs))
            {
                return;
            }
            foreach (var s in subs.ToArray())
            {
                if (handleSubscription(mask, name, s))
                {
                    touched.Add(s.dirWatch);
                }
            }
        }
    }

    /// <summary>handleSubscription mirrors <c>inotifyBackend::handleSubscription</c>.</summary>
    private bool handleSubscription(uint mask, string name, inotifySubscription sub)
    {
        var w = sub.dirWatch;
        string path = sub.path;
        string watchPath = sub.watchPath;
        bool isDir = (mask & IN_ISDIR) != 0;
        if (name != "")
        {
            path = path + "/" + name;
            watchPath = watchPath + "/" + name;
        }

        if ((mask & (IN_CREATE | IN_MOVED_TO)) != 0)
        {
            w.events.create(path);
            if (isDir && w.recursive)
            {
                FsWatchUtil.walkDir(watchPath, true, (p, pIsDir) =>
                {
                    if (!pIsDir)
                    {
                        return null;
                    }
                    watchDir(w, w.displayPath(p), p);
                    return null;
                });
            }
        }
        else if ((mask & IN_MODIFY) != 0)
        {
            w.events.update(path);
        }
        else if ((mask & (IN_DELETE | IN_DELETE_SELF | IN_MOVED_FROM | IN_MOVE_SELF)) != 0)
        {
            bool isSelfEvent = (mask & (IN_DELETE_SELF | IN_MOVE_SELF)) != 0;
            // Ignore delete/move self events unless this is the watch root.
            if (isSelfEvent && path != w.dir)
            {
                return false;
            }
            // If deleted item is a dir, drop matching subscriptions.
            // XXX: self events don't have IN_ISDIR set.
            if (isSelfEvent || isDir)
            {
                foreach (var swd in new List<int>(subscriptions.Keys))
                {
                    var list = subscriptions[swd];
                    var kept = new List<inotifySubscription>(list.Count);
                    foreach (var s in list)
                    {
                        if (s.path == path || (s.path.Length > path.Length && s.path[path.Length] == '/' && s.path.StartsWith(path, StringComparison.Ordinal)))
                        {
                            continue;
                        }
                        kept.Add(s);
                    }
                    if (kept.Count == 0)
                    {
                        inotify_rm_watch(inotify, swd);
                        subscriptions.Remove(swd);
                    }
                    else
                    {
                        subscriptions[swd] = kept;
                    }
                }
            }
            w.events.remove(path);
            // If the watched root itself is gone the kernel has already
            // auto-removed every wd associated with this dirWatch and no
            // further events will fire. Surface ErrWatchTerminated so the
            // caller knows to clean up; the delete event above still
            // flows through the same callback.
            if (isSelfEvent && path == w.dir)
            {
                w.events.setError(GoErrors.Errorf(FsWatchUtil.ErrWatchTerminated.Message + ": watched directory removed", FsWatchUtil.ErrWatchTerminated));
            }
        }
        return true;
    }

    /// <summary>
    /// closeWatch mirrors <c>inotifyBackend::closeWatch</c>. Iterates every wd that referenced w and removes the
    /// matching subscriptions. If a kernel InotifyRmWatch fails we keep processing remaining wds and return the first
    /// error encountered; bailing early would leave the internal state half-cleaned.
    /// </summary>
    public override Exception closeWatch(dirWatch w)
    {
        Exception firstErr = null;
        foreach (var wd in new List<int>(subscriptions.Keys))
        {
            var list = subscriptions[wd];
            var kept = new List<inotifySubscription>(list.Count);
            bool removedAny = false;
            foreach (var s in list)
            {
                if (s.dirWatch == w)
                {
                    removedAny = true;
                    continue;
                }
                kept.Add(s);
            }
            if (!removedAny)
            {
                continue;
            }
            if (kept.Count == 0)
            {
                if (inotify_rm_watch(inotify, wd) != 0 && firstErr == null)
                {
                    int errno = Marshal.GetLastPInvokeError();
                    firstErr = new dirWatchError(errnoErr("unable to remove dirWatch", errno), w);
                }
                subscriptions.Remove(wd);
            }
            else
            {
                subscriptions[wd] = kept;
            }
        }
        return firstErr;
    }
}
