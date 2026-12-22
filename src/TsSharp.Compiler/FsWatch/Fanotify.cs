// Ported from TypeScript v7.1.2: tsc/internal/fswatch/fanotify_linux.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// fanotify_linux.go: Linux fanotify backend
//
// Uses Linux's fanotify(7) API (kernel ≥ 5.13 without CAP_SYS_ADMIN) to watch directory trees. Unlike inotify,
// fanotify uses FID-based event reporting (FAN_REPORT_FID | FAN_REPORT_DFID_NAME): each event carries the parent
// directory's file handle and the child entry name, so watch dispatch is keyed by (fsid, handle_type, handle_bytes)
// instead of a wd integer. This avoids the inotify per-user watch limit (fs.inotify.max_user_watches) entirely.
//
// Goroutines and threading:
//   - One long-lived goroutine (start), launched by watcherBase.run(). It owns the poll(2) loop and runs for the
//     process lifetime. All event reading and dispatch (handleEvents, handleParsedEvent, handleSubscription,
//     handleRenameEvent) execute on this goroutine, under b.mu.
//   - subscribe/closeWatch run on the caller's goroutine under watcherBase.mu. The event loop acquires b.mu for watch
//     map access, providing safe interleaving.
//
// Callback delivery: dirWatch.notify() posts to the shared process-wide debouncer, which invokes the WatchCallbacks on
// its own goroutine; never on the caller's goroutine or the event-loop goroutine.
//
// WatchDirectory flow (caller goroutine):
//  1. Walk the target directory.
//  2. On the first subscribe, probe FAN_RENAME support (Linux 5.17+) by attempting a fanotify_mark with FAN_RENAME. If
//     the kernel returns EINVAL or EOPNOTSUPP, fall back to FAN_MOVED_FROM | FAN_MOVED_TO (two separate events instead
//     of one paired event for renames).
//  3. For every directory found: fanotify_mark(FAN_MARK_ADD | FAN_MARK_ONLYDIR) to watch it, name_to_handle_at(2) to
//     obtain the directory's file handle, statfs(2) to obtain the filesystem ID (fsid), and map
//     (fsid, handle_type, handle_bytes) → fanotifySubscription.
//
// Event dispatch (on start goroutine):
//   - FAN_CREATE / FAN_MOVED_TO → events.create; if the new entry is a directory (FAN_ONDIR), recursively walk and
//     mark it.
//   - FAN_MODIFY → events.update.
//   - FAN_DELETE* / FAN_MOVE* → events.remove; drop subscriptions for the removed path and any descendants.
//   - FAN_RENAME (5.17+) → single paired event with OLD_DFID_NAME + NEW_DFID_NAME info records; handleRenameEvent
//     deletes the old path and creates the new path in one pass.
//   - FAN_Q_OVERFLOW → set ErrOverflow on every active dirWatch.
//   Merged events: fanotify can merge consecutive events on the same object into one event with multiple mask bits.
//   When both create and delete bits are set, handleSubscription stats the path to determine which happened last.
//
// Shutdown: write a byte to pipe[1] → poll sees POLLIN on pipe[0] → loop exits → closeFDs.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using TsSharp.Core;

namespace TsSharp.FsWatch;

/// <summary>
/// Go: <c>fanotifyHandleKey</c>. fanotifyHandleKey uniquely identifies a filesystem object by its fsid and file handle.
/// Used as a map key for watch dispatch.
/// </summary>
internal readonly record struct fanotifyHandleKey(int fsid0, int fsid1, int handleType, string handle)
{
    internal static fanotifyHandleKey makeFanotifyHandleKey(int fsid0, int fsid1, int handleType, ReadOnlySpan<byte> handleBytes) =>
        // Go: string(handleBytes), the raw bytes as a comparable value; Latin-1 keeps every byte as one char.
        new(fsid0, fsid1, handleType, Encoding.Latin1.GetString(handleBytes));
}

/// <summary>Go: <c>fanotifySubscription</c>. fanotifySubscription mirrors inotifySubscription for the fanotify backend.</summary>
internal sealed class fanotifySubscription
{
    internal string path;
    internal string watchPath;
    internal dirWatch dirWatch;
    internal fanotifyHandleKey key;
}

/// <summary>Go: <c>fanotifyDfidName</c>. fanotifyDfidName holds parsed directory FID + name from an info record.</summary>
internal sealed class fanotifyDfidName
{
    internal fanotifyHandleKey key;
    internal string name; // child entry name, or "" for self-events on directories
}

/// <summary>Go: <c>fanotifyBackend</c>. fanotifyBackend is the fanotify-based watcher backend for Linux.</summary>
internal sealed unsafe partial class fanotifyBackend : watcherBase
{
    internal const uint FAN_CLASS_NOTIF = 0x00000000;
    internal const uint FAN_CLOEXEC = 0x00000001;
    internal const uint FAN_NONBLOCK = 0x00000002;
    internal const uint FAN_REPORT_FID = 0x00000200;
    internal const uint FAN_REPORT_DIR_FID = 0x00000400;
    internal const uint FAN_REPORT_NAME = 0x00000800;
    internal const uint FAN_REPORT_DFID_NAME = FAN_REPORT_DIR_FID | FAN_REPORT_NAME;

    internal const ulong FAN_MODIFY = 0x00000002;
    internal const ulong FAN_MOVED_FROM = 0x00000040;
    internal const ulong FAN_MOVED_TO = 0x00000080;
    internal const ulong FAN_CREATE = 0x00000100;
    internal const ulong FAN_DELETE = 0x00000200;
    internal const ulong FAN_DELETE_SELF = 0x00000400;
    internal const ulong FAN_MOVE_SELF = 0x00000800;
    internal const ulong FAN_Q_OVERFLOW = 0x00004000;
    internal const ulong FAN_EVENT_ON_CHILD = 0x08000000;
    internal const ulong FAN_RENAME = 0x10000000;
    internal const ulong FAN_ONDIR = 0x40000000;

    internal const uint FAN_MARK_ADD = 0x00000001;
    internal const uint FAN_MARK_REMOVE = 0x00000002;
    internal const uint FAN_MARK_DONT_FOLLOW = 0x00000004;
    internal const uint FAN_MARK_ONLYDIR = 0x00000008;

    internal const byte FAN_EVENT_INFO_TYPE_DFID_NAME = 2;
    internal const byte FAN_EVENT_INFO_TYPE_DFID = 3;
    internal const byte FAN_EVENT_INFO_TYPE_OLD_DFID_NAME = 10;
    internal const byte FAN_EVENT_INFO_TYPE_NEW_DFID_NAME = 12;

    internal const byte FANOTIFY_METADATA_VERSION = 3;
    internal const int SizeofFanotifyEventMetadata = 24;

    private const int O_RDONLY = 0;
    private const int O_NONBLOCK = 0x800;
    private const int O_CLOEXEC = 0x80000;
    internal const int AT_FDCWD = -100;
    private const short POLLIN = 1;
    private const int EINTR = 4;
    private const int EAGAIN = 11; // == EWOULDBLOCK on Linux
    private const int EXDEV = 18;
    private const int ENODEV = 19;
    private const int EINVAL = 22;
    private const int EOVERFLOW = 75;
    private const int EOPNOTSUPP = 95; // == ENOTSUP on Linux

    internal const uint fanotifyInitFlags = FAN_CLASS_NOTIF | FAN_CLOEXEC | FAN_NONBLOCK | FAN_REPORT_FID | FAN_REPORT_DFID_NAME;

    internal const ulong fanotifyMarkMaskBase = FAN_CREATE | FAN_DELETE | FAN_MODIFY | FAN_DELETE_SELF | FAN_MOVE_SELF | FAN_ONDIR | FAN_EVENT_ON_CHILD;

    /// <summary>Used when FAN_RENAME is available (Linux 5.17+).</summary>
    internal const ulong fanotifyMarkMaskRename = fanotifyMarkMaskBase | FAN_RENAME;

    /// <summary>Fallback when FAN_RENAME is not available.</summary>
    internal const ulong fanotifyMarkMaskMovedFromTo = fanotifyMarkMaskBase | FAN_MOVED_FROM | FAN_MOVED_TO;

    internal const uint fanotifyMarkAddFlags = FAN_MARK_ADD | FAN_MARK_ONLYDIR | FAN_MARK_DONT_FOLLOW;

    private const int fanotifyBufferSize = 8192;

    private readonly int[] pipeFDs = [-1, -1];
    private int pipeWriteFD = -1;
    private int fanotifyFD = -1;
    internal ulong markMask; // fanotifyMarkMaskRename or fanotifyMarkMaskMovedFromTo; 0 until first subscribe
    private readonly bool noRename; // when true, skip FAN_RENAME probe (for testing fallback path)

    internal readonly Dictionary<fanotifyHandleKey, List<fanotifySubscription>> subscriptions = [];
    private readonly GoDoneChan endedSignal = new();

    // Persistent buffers reused across handleEvents calls. Only accessed
    // from the start goroutine, so no synchronization needed.
    private readonly byte[] readBuf = new byte[fanotifyBufferSize];
    private readonly HashSet<dirWatch> watchersTouched = new(ReferenceEqualityComparer.Instance);

    internal static void init()
    {
        if (fanotifyAvailable())
        {
            FsWatchUtil.fanotifyWatcher.factory = static () => newFanotifyBackend(false);
        }
    }

    /// <summary>
    /// fanotifyAvailable probes whether fanotify_init succeeds with the flags this backend needs. DIVERGENCE: also false
    /// on a CPU architecture whose statfs(2) layout the port does not know (see statfsFsid), so Default() picks inotify
    /// there, as Go does when the probe fails.
    /// </summary>
    internal static bool fanotifyAvailable()
    {
        if (OperatingSystem.IsAndroid() || !OperatingSystem.IsLinux() || statfsFsidOffset() < 0)
        {
            return false;
        }
        int fd;
        try
        {
            fd = fanotify_init(fanotifyInitFlags, O_RDONLY | O_CLOEXEC);
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
        if (fd < 0)
        {
            return false;
        }
        close(fd);
        return true;
    }

    /// <summary>
    /// newFanotifyBackend creates a fanotify backend. If noRename is true, the backend skips the FAN_RENAME probe and
    /// forces the FAN_MOVED_FROM/FAN_MOVED_TO fallback path; this is only used by the fanotify-no-rename test watcher to
    /// exercise the fallback path on kernels that natively support FAN_RENAME.
    /// </summary>
    internal static fanotifyBackend newFanotifyBackend(bool noRename) => new(noRename);

    private fanotifyBackend(bool noRename)
    {
        this.noRename = noRename;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int fd;
        public short events;
        public short revents;
    }

    [LibraryImport("libc", EntryPoint = "pipe2", SetLastError = true)]
    private static partial int pipe2(int* fds, int flags);

    [LibraryImport("libc", EntryPoint = "fanotify_init", SetLastError = true)]
    private static partial int fanotify_init(uint flags, int eventFFlags);

    [LibraryImport("libc", EntryPoint = "fanotify_mark", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int fanotify_mark(int fd, uint flags, ulong mask, int dirfd, string pathname);

    [LibraryImport("libc", EntryPoint = "name_to_handle_at", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int name_to_handle_at(int dirfd, string pathname, byte* handle, int* mountId, int flags);

    [LibraryImport("libc", EntryPoint = "statfs", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int statfs(string path, byte* buf);

    [LibraryImport("libc", EntryPoint = "statfs64", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int statfs64(string path, byte* buf);

    [LibraryImport("libc", EntryPoint = "lstat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int lstat(string path, byte* buf);

    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static partial int poll(PollFd* fds, nuint nfds, int timeout);

    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    private static partial nint read(int fd, byte* buf, nuint count);

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    private static partial nint write(int fd, byte* buf, nuint count);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    private static partial int close(int fd);

    private static Exception errnoErr(string what, int errno) =>
        GoErrors.Errorf(what + ": " + Marshal.GetPInvokeErrorMessage(errno), errno_(errno));

    private static errnoError errno_(int errno) => new(Marshal.GetPInvokeErrorMessage(errno), errno);

    /// <summary>
    /// The offset of f_fsid in the statfs buffer the port fills, or -1 for an architecture it does not know. Go reads
    /// unix.Statfs_t, whose layout x/sys generates per architecture: on 64-bit Linux (generic layout) every field
    /// before f_fsid is 8 bytes wide; s390x has 4-byte f_type and f_bsize; 32-bit targets use statfs64, whose 4-byte
    /// f_type and f_bsize are followed by 8-byte counts.
    /// </summary>
    private static int statfsFsidOffset() => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 or Architecture.Arm64 or Architecture.RiscV64 or Architecture.LoongArch64 or Architecture.Ppc64le => 56,
        Architecture.S390x => 48,
        Architecture.X86 or Architecture.Arm or Architecture.Armv6 => 48,
        _ => -1,
    };

    /// <summary>Go: <c>unix.Statfs(path, &amp;st)</c>, returning <c>st.Fsid.Val</c>.</summary>
    internal static (int fsid0, int fsid1, int errno) statfsFsid(string path)
    {
        byte* buf = stackalloc byte[256];
        int rc = Environment.Is64BitProcess ? statfs(path, buf) : statfs64(path, buf);
        if (rc != 0)
        {
            return (0, 0, Marshal.GetLastPInvokeError());
        }
        int off = statfsFsidOffset();
        return (*(int*)(buf + off), *(int*)(buf + off + 4), 0);
    }

    /// <summary>
    /// Go: <c>unix.NameToHandleAt(dirfd, path, flags)</c>: first with room for a 32-byte handle, then once more with the
    /// size the kernel asked for on EOVERFLOW. Returns the handle type and bytes.
    /// </summary>
    internal static (int handleType, byte[] handle, int errno) nameToHandleAt(int dirfd, string path, int flags)
    {
        const int fileHandleHeader = 8; // struct file_handle { unsigned int handle_bytes; int handle_type; }
        uint size = 32 + fileHandleHeader;
        bool didResize = false;
        while (true)
        {
            var buf = new byte[size];
            int mid;
            int rc;
            fixed (byte* p = buf)
            {
                *(uint*)p = size - fileHandleHeader;
                rc = name_to_handle_at(dirfd, path, p, &mid, flags);
            }
            if (rc != 0)
            {
                int errno = Marshal.GetLastPInvokeError();
                if (errno == EOVERFLOW)
                {
                    if (didResize)
                    {
                        // We shouldn't need to resize more than once
                        return (0, null, errno);
                    }
                    didResize = true;
                    size = BitConverter.ToUInt32(buf, 0) + fileHandleHeader;
                    continue;
                }
                return (0, null, errno);
            }
            uint handleBytes = BitConverter.ToUInt32(buf, 0);
            int handleType = BitConverter.ToInt32(buf, 4);
            return (handleType, buf.AsSpan(fileHandleHeader, (int)handleBytes).ToArray(), 0);
        }
    }

    public override Exception start()
    {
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
            int fd = fanotify_init(fanotifyInitFlags, O_RDONLY | O_CLOEXEC);
            if (fd < 0)
            {
                return errnoErr("unable to initialize fanotify", Marshal.GetLastPInvokeError());
            }
            fanotifyFD = fd;

            PollFd* pollfds = stackalloc PollFd[2];
            pollfds[0] = new PollFd { fd = pipeFDs[0], events = POLLIN };
            pollfds[1] = new PollFd { fd = fanotifyFD, events = POLLIN };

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
            if (fanotifyFD >= 0)
            {
                close(fanotifyFD);
                fanotifyFD = -1;
            }
        }
    }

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

    public override Exception subscribe(dirWatch w)
    {
        // Probe FAN_RENAME on the first subscribe using the actual watch
        // directory. FAN_RENAME (Linux 5.17+) yields a single paired event
        // for renames; when unavailable we fall back to FAN_MOVED_FROM/
        // FAN_MOVED_TO which produces two separate events but is otherwise
        // equivalent. The kernel rejects unknown mask bits with EINVAL.
        if (markMask == 0)
        {
            if (noRename)
            {
                markMask = fanotifyMarkMaskMovedFromTo;
            }
            else
            {
                markMask = fanotifyMarkMaskRename;
                int rc = fanotify_mark(fanotifyFD, fanotifyMarkAddFlags, fanotifyMarkMaskRename, AT_FDCWD, w.physicalDir);
                int errno = rc != 0 ? Marshal.GetLastPInvokeError() : 0;
                if (rc == 0)
                {
                    // B5: pair the probe Add with a matching Remove. If
                    // Remove fails (rare; only EINTR or kernel resource
                    // pressure realistically) we leave the probe mark
                    // attached for the life of the process, but since
                    // markDir below will Add the real mask with the same
                    // flags the kernel just merges them. The probe is the
                    // only failure path we explicitly retry.
                    while (true)
                    {
                        int rmRc = fanotify_mark(fanotifyFD, FAN_MARK_REMOVE | FAN_MARK_ONLYDIR, fanotifyMarkMaskRename, AT_FDCWD, w.physicalDir);
                        if (rmRc == 0 || Marshal.GetLastPInvokeError() != EINTR)
                        {
                            break;
                        }
                    }
                }
                else if (errno == EINVAL || errno == EOPNOTSUPP)
                {
                    markMask = fanotifyMarkMaskMovedFromTo;
                }
            }
        }
        if (!w.recursive)
        {
            var err = markDir(w, w.dir, w.physicalDir);
            if (err != null)
            {
                return new dirWatchError(GoErrors.Errorf("fanotify_mark on '" + w.dir + "' failed: " + err.Message, err), w);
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
            var err = markDir(w, path, watchPath);
            if (err != null)
            {
                return new dirWatchError(GoErrors.Errorf("fanotify_mark on '" + path + "' failed: " + err.Message, err), w);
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

    private Exception markDir(dirWatch w, string path, string markPath)
    {
        if (fanotify_mark(fanotifyFD, fanotifyMarkAddFlags, markMask, AT_FDCWD, markPath) != 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            return maybeWrapUnsupportedFilesystem(errno_(errno));
        }
        var (handleType, handle, herrno) = nameToHandleAt(AT_FDCWD, markPath, 0);
        if (herrno != 0)
        {
            // Unmark since we can't track this directory without a handle.
            fanotify_mark(fanotifyFD, FAN_MARK_REMOVE | FAN_MARK_ONLYDIR, markMask, AT_FDCWD, markPath);
            return maybeWrapUnsupportedFilesystem(GoErrors.Errorf("name_to_handle_at: " + Marshal.GetPInvokeErrorMessage(herrno), errno_(herrno)));
        }
        var (fsid0, fsid1, serrno) = statfsFsid(markPath);
        if (serrno != 0)
        {
            fanotify_mark(fanotifyFD, FAN_MARK_REMOVE | FAN_MARK_ONLYDIR, markMask, AT_FDCWD, markPath);
            return errnoErr("statfs", serrno);
        }
        var key = fanotifyHandleKey.makeFanotifyHandleKey(fsid0, fsid1, handleType, handle);
        var sub = new fanotifySubscription { path = path, watchPath = markPath, dirWatch = w, key = key };
        if (!subscriptions.TryGetValue(key, out var list))
        {
            subscriptions[key] = list = [];
        }
        list.Add(sub);
        return null;
    }

    /// <summary>Go: <c>maybeWrapUnsupportedFilesystem</c> (errors.Is against the syscall.Errno in err's chain).</summary>
    internal static Exception maybeWrapUnsupportedFilesystem(Exception err)
    {
        int errno = GoErrors.AsType<errnoError>(err).value?.errno ?? 0;
        if (errno == EOPNOTSUPP || errno == ENODEV || errno == EXDEV)
        {
            return GoErrors.Errorf(err.Message + ": " + FsWatchUtil.ErrFilesystemUnsupported.Message, err, FsWatchUtil.ErrFilesystemUnsupported);
        }
        return err;
    }

    /// <summary>handleEvents reads and dispatches fanotify events from the fd.</summary>
    private Exception handleEvents()
    {
        var buf = readBuf;
        var touched = watchersTouched;

        while (true)
        {
            nint n;
            fixed (byte* p = buf)
            {
                n = read(fanotifyFD, p, (nuint)buf.Length);
            }
            if (n < 0)
            {
                int errno = Marshal.GetLastPInvokeError();
                if (errno == EAGAIN)
                {
                    break;
                }
                return errnoErr("Error reading from fanotify", errno);
            }
            if (n == 0)
            {
                break;
            }

            var data = buf.AsSpan(0, (int)n);
            while (data.Length >= SizeofFanotifyEventMetadata)
            {
                // The kernel writes whole, suitably aligned event records into buf, and the loop condition
                // guarantees a full metadata header remains.
                uint eventLenU = BitConverter.ToUInt32(data);
                byte vers = data[4];
                ushort metadataLen = BitConverter.ToUInt16(data[6..]);
                ulong mask = BitConverter.ToUInt64(data[8..]);
                int fd = BitConverter.ToInt32(data[16..]);
                if (vers != FANOTIFY_METADATA_VERSION)
                {
                    return GoErrors.New("unsupported fanotify metadata version: " + vers);
                }
                int eventLen = (int)eventLenU;
                if (eventLen < metadataLen || eventLen > data.Length)
                {
                    break;
                }

                // FID mode: fd should be FAN_NOFD, but close if somehow set.
                if (fd >= 0)
                {
                    close(fd);
                }

                if ((mask & FAN_Q_OVERFLOW) != 0)
                {
                    handleOverflow(touched);
                    data = data[eventLen..];
                    continue;
                }

                var infoData = data[metadataLen..eventLen];
                var (primary, renameTo) = parseFanotifyDfidNames(infoData);
                if ((mask & FAN_RENAME) != 0)
                {
                    if (primary != null || renameTo != null)
                    {
                        handleRenameEvent(mask, primary, renameTo, touched);
                    }
                }
                else if (primary != null)
                {
                    handleParsedEvent(mask, primary, touched);
                }
                data = data[eventLen..];
            }
        }

        foreach (var w in touched)
        {
            w.notify();
        }
        touched.Clear();
        return null;
    }

    private void handleOverflow(HashSet<dirWatch> touched)
    {
        lock (mu)
        {
            var seen = new HashSet<dirWatch>(ReferenceEqualityComparer.Instance);
            foreach (var (_, subs) in subscriptions)
            {
                foreach (var s in subs)
                {
                    if (!seen.Add(s.dirWatch))
                    {
                        continue;
                    }
                    s.dirWatch.events.setError(FsWatchUtil.ErrOverflow);
                    touched.Add(s.dirWatch);
                }
            }
        }
    }

    private void handleRenameEvent(ulong mask, fanotifyDfidName dfidOld, fanotifyDfidName dfidNew, HashSet<dirWatch> touched)
    {
        lock (mu)
        {
            bool isDir = (mask & FAN_ONDIR) != 0;

            // Remove from old location.
            if (dfidOld != null && dfidOld.name != "" && dfidOld.name != "." && subscriptions.TryGetValue(dfidOld.key, out var oldSubs))
            {
                foreach (var s in oldSubs.ToArray())
                {
                    string oldPath = s.path + "/" + dfidOld.name;
                    // If the renamed item is a dir, drop its subscriptions and
                    // all descendant subscriptions. The kernel marks themselves
                    // leak when the destination is outside our watched tree:
                    // fanotify has no path-independent unmark and we don't
                    // keep fds open for marked directories.
                    if (isDir)
                    {
                        dropSubsForPathAndDescendantsLocked(oldPath);
                    }
                    s.dirWatch.events.remove(oldPath);
                    touched.Add(s.dirWatch);
                }
            }

            // Create at new location.
            if (dfidNew != null && dfidNew.name != "" && dfidNew.name != "." && subscriptions.TryGetValue(dfidNew.key, out var newSubs))
            {
                foreach (var s in newSubs.ToArray())
                {
                    string newPath = s.path + "/" + dfidNew.name;
                    s.dirWatch.events.create(newPath);
                    if (isDir && s.dirWatch.recursive)
                    {
                        var sw = s.dirWatch;
                        FsWatchUtil.walkDir(sw.physicalPath(newPath), true, (p, pIsDir) =>
                        {
                            if (!pIsDir)
                            {
                                return null;
                            }
                            markDir(sw, sw.displayPath(p), p);
                            return null;
                        });
                    }
                    touched.Add(s.dirWatch);
                }
            }
        }
    }

    private void handleParsedEvent(ulong mask, fanotifyDfidName dfid, HashSet<dirWatch> touched)
    {
        lock (mu)
        {
            // b.subscriptions[key] holds at most one entry per fanotifySubscription
            // (markDir always appends a fresh object), so no dedup is necessary.
            if (!subscriptions.TryGetValue(dfid.key, out var subs))
            {
                return;
            }
            foreach (var s in subs.ToArray())
            {
                if (handleSubscription(mask, dfid, s))
                {
                    touched.Add(s.dirWatch);
                }
            }
        }
    }

    private bool handleSubscription(ulong mask, fanotifyDfidName dfid, fanotifySubscription sub)
    {
        var w = sub.dirWatch;

        // Compute full path. Self-events (name empty or ".") use the
        // watch path directly.
        bool isSelfEvent = dfid.name == "" || dfid.name == ".";
        string path = sub.path;
        if (!isSelfEvent)
        {
            path = sub.path + "/" + dfid.name;
        }

        bool isDir = (mask & FAN_ONDIR) != 0;
        bool touched = false;

        bool hasDelete = (mask & (FAN_DELETE | FAN_MOVED_FROM)) != 0;
        bool hasCreate = (mask & (FAN_CREATE | FAN_MOVED_TO)) != 0;

        // Fanotify can merge consecutive events on the same object into a
        // single event with multiple mask bits. When both create and delete
        // bits are set, we can't tell the temporal order from the mask alone.
        // Stat the path: if it exists, the last op was create (delete→create
        // = "update"); if gone, the last op was delete (create→delete =
        // cancel out).
        if (hasCreate && hasDelete && !isSelfEvent)
        {
            if (!lstatExists(path))
            {
                // File was created then deleted: record both so they cancel.
                w.events.create(path);
                w.events.remove(path);
                return true;
            }
            // File exists: was deleted then recreated. Fall through to the
            // normal delete-first processing which produces "update".
        }

        // Process delete/move-from FIRST so that a merged DELETE+CREATE
        // coalesces to "update" via the eventList's rapid-recreate logic.
        if ((mask & (FAN_DELETE | FAN_DELETE_SELF | FAN_MOVED_FROM | FAN_MOVE_SELF)) != 0)
        {
            bool isSelfMask = (mask & (FAN_DELETE_SELF | FAN_MOVE_SELF)) != 0;
            // Ignore delete/move self events unless this is the watch root.
            if (!(isSelfMask && path != w.dir))
            {
                // If the deleted/moved item is a dir, drop subscriptions
                // for both the path itself and every descendant; otherwise
                // later events for the (now-moved) inodes would be reported
                // against stale paths. For FAN_MOVED_FROM that takes the
                // inode out of our watched tree the kernel mark on the
                // inode itself unfortunately leaks: fanotify has no
                // path-independent way to unmark and the destination is
                // outside everything we can resolve.
                // Self events may not have FAN_ONDIR set (like inotify).
                if (isSelfMask || isDir)
                {
                    dropSubsForPathAndDescendantsLocked(path);
                }
                else
                {
                    dropSubsForPathLocked(path);
                }
                w.events.remove(path);
                touched = true;
                // Root-of-watch deletion: the kernel has dropped the mark.
                // Surface ErrWatchTerminated alongside the delete so callers
                // know to clean up; no more events will arrive for w.
                if (isSelfMask && path == w.dir)
                {
                    w.events.setError(GoErrors.Errorf(FsWatchUtil.ErrWatchTerminated.Message + ": watched directory removed", FsWatchUtil.ErrWatchTerminated));
                }
            }
        }

        if (hasCreate)
        {
            w.events.create(path);
            if (isDir && w.recursive)
            {
                FsWatchUtil.walkDir(w.physicalPath(path), true, (p, pIsDir) =>
                {
                    if (!pIsDir)
                    {
                        return null;
                    }
                    markDir(w, w.displayPath(p), p);
                    return null;
                });
            }
            touched = true;
        }

        if ((mask & FAN_MODIFY) != 0)
        {
            w.events.update(path);
            touched = true;
        }

        return touched;
    }

    /// <summary>Go: <c>unix.Lstat(path, &amp;st) == nil</c>.</summary>
    private static bool lstatExists(string path)
    {
        byte* buf = stackalloc byte[256];
        return lstat(path, buf) == 0;
    }

    /// <summary>
    /// parseFanotifyDfidNames extracts DFID_NAME info records from the event's info record area. Returns a primary
    /// record (DFID_NAME or OLD_DFID_NAME) and an optional second record (NEW_DFID_NAME, for FAN_RENAME events).
    /// </summary>
    internal static (fanotifyDfidName primary, fanotifyDfidName rename) parseFanotifyDfidNames(ReadOnlySpan<byte> data)
    {
        const int infoHdrSize = 4; // fanotify_event_info_header
        fanotifyDfidName primary = null;
        fanotifyDfidName rename = null;
        for (int offset = 0; offset + infoHdrSize <= data.Length;)
        {
            byte infoType = data[offset];
            int infoLen = BitConverter.ToUInt16(data[(offset + 2)..(offset + 4)]);
            if (infoLen < infoHdrSize || offset + infoLen > data.Length)
            {
                break;
            }

            switch (infoType)
            {
                case FAN_EVENT_INFO_TYPE_DFID_NAME:
                case FAN_EVENT_INFO_TYPE_OLD_DFID_NAME:
                {
                    var parsed = parseFanotifyFidRecord(data[offset..(offset + infoLen)], true);
                    if (parsed != null)
                    {
                        primary = parsed;
                    }
                    break;
                }
                case FAN_EVENT_INFO_TYPE_NEW_DFID_NAME:
                {
                    var parsed = parseFanotifyFidRecord(data[offset..(offset + infoLen)], true);
                    if (parsed != null)
                    {
                        rename = parsed;
                    }
                    break;
                }
                case FAN_EVENT_INFO_TYPE_DFID:
                    // DFID without name: the handle identifies the directory itself.
                    // Use as fallback if we haven't found a DFID_NAME record.
                    if (primary == null)
                    {
                        var parsed = parseFanotifyFidRecord(data[offset..(offset + infoLen)], false);
                        if (parsed != null)
                        {
                            primary = parsed;
                        }
                    }
                    break;
            }

            if (primary != null && rename != null)
            {
                return (primary, rename);
            }

            offset += infoLen;
        }
        return (primary, rename);
    }

    /// <summary>parseFanotifyFidRecord parses a single fanotify_event_info_fid record.</summary>
    internal static fanotifyDfidName parseFanotifyFidRecord(ReadOnlySpan<byte> data, bool hasName)
    {
        const int infoHdrSize = 4;
        const int fsidSize = 8;
        const int fhHdrSize = 8;
        const int minSize = infoHdrSize + fsidSize + fhHdrSize;
        if (data.Length < minSize)
        {
            return null;
        }
        var body = data[infoHdrSize..];

        int fsid0 = BitConverter.ToInt32(body[0..4]);
        int fsid1 = BitConverter.ToInt32(body[4..8]);

        int handleBytes = (int)BitConverter.ToUInt32(body[8..12]);
        int handleType = BitConverter.ToInt32(body[12..16]);

        int handleStart = fsidSize + fhHdrSize;
        if (handleBytes < 0 || handleStart + handleBytes > body.Length)
        {
            return null;
        }
        var handleData = body[handleStart..(handleStart + handleBytes)];
        var key = fanotifyHandleKey.makeFanotifyHandleKey(fsid0, fsid1, handleType, handleData);

        string name = "";
        if (hasName)
        {
            int nameStart = handleStart + handleBytes;
            if (nameStart < body.Length)
            {
                var nameData = body[nameStart..];
                int nul = nameData.IndexOf((byte)0);
                if (nul >= 0)
                {
                    nameData = nameData[..nul];
                }
                name = Encoding.UTF8.GetString(nameData);
            }
        }

        return new fanotifyDfidName { key = key, name = name };
    }

    /// <summary>
    /// dropSubsForPathLocked removes every subscription whose s.path equals path, regardless of which fanotify handle
    /// key it lives under. Must be called with b.mu held.
    /// </summary>
    private void dropSubsForPathLocked(string path)
    {
        foreach (var key in new List<fanotifyHandleKey>(subscriptions.Keys))
        {
            var list = subscriptions[key];
            var kept = list.FindAll(s => s.path != path);
            if (kept.Count == 0)
            {
                subscriptions.Remove(key);
            }
            else
            {
                subscriptions[key] = kept;
            }
        }
    }

    /// <summary>
    /// dropSubsForPathAndDescendantsLocked removes every subscription whose s.path equals path or lives strictly under
    /// path. The kernel mark on the moved-out inode itself remains active (fanotify provides no path-independent
    /// unmark) but dropping the bookkeeping prevents later events from being reported against the no-longer-valid
    /// path. Must be called with b.mu held.
    /// </summary>
    private void dropSubsForPathAndDescendantsLocked(string path)
    {
        foreach (var key in new List<fanotifyHandleKey>(subscriptions.Keys))
        {
            var list = subscriptions[key];
            var kept = list.FindAll(s => !(s.path == path || (s.path.Length > path.Length && s.path[path.Length] == '/' && s.path.StartsWith(path, StringComparison.Ordinal))));
            if (kept.Count == 0)
            {
                subscriptions.Remove(key);
            }
            else
            {
                subscriptions[key] = kept;
            }
        }
    }

    public override Exception closeWatch(dirWatch w)
    {
        foreach (var key in new List<fanotifyHandleKey>(subscriptions.Keys))
        {
            var list = subscriptions[key];
            var kept = new List<fanotifySubscription>(list.Count);
            bool removedAny = false;
            string removedPath = null;
            foreach (var s in list)
            {
                if (s.dirWatch == w)
                {
                    removedAny = true;
                    removedPath = s.watchPath;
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
                // Try to unmark. Skip the call entirely when markMask is
                // still 0 (closeWatch racing with a shutdown that happened
                // before subscribe ever set markMask); fanotify_mark with
                // mask=0 is undocumented. Ignore ENOENT (directory may have
                // been deleted) and EBADF (fanotify fd may already be
                // closed during shutdown).
                if (markMask != 0)
                {
                    fanotify_mark(fanotifyFD, FAN_MARK_REMOVE, markMask, AT_FDCWD, removedPath);
                }
                subscriptions.Remove(key);
            }
            else
            {
                subscriptions[key] = kept;
            }
        }
        return null;
    }
}
