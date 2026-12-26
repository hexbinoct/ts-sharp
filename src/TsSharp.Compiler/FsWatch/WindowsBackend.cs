// Ported from TypeScript v7.1.2: tsc/internal/fswatch/windows.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// windows.go: Windows ReadDirectoryChangesW backend
//
// Uses the Win32 ReadDirectoryChangesW API with overlapped (asynchronous) I/O to monitor directory trees. Unlike the
// Unix backends, there is no shared event loop; each watch owns its own goroutine (here: background thread) that
// independently waits for directory changes. subscribe opens the directory handle, starts run()
// and waits until it has armed the first ReadDirectoryChangesW (so any filesystem operation after WatchDirectory returns
// is observed). closeWatch signals stop (CancelIoEx) and waits for run() to exit; run() closes the handle.
//
// Error recovery:
//   - ERROR_OPERATION_ABORTED → normal shutdown (CancelIoEx was called).
//   - ERROR_INVALID_PARAMETER → shrink buffer to 64 KB (network share limit).
//   - ERROR_NOTIFY_ENUM_DIR  → ErrOverflow (too many changes queued).
//   - ERROR_ACCESS_DENIED    → check if the watched dir was deleted.
#nullable disable
using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using TsSharp.Core;

namespace TsSharp.FsWatch;

/// <summary>Go: <c>windowsBackend</c>.</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class windowsBackend : watcherBase
{
    internal static readonly Exception errGetFileInfo = GoErrors.New("could not get file information");
    internal static readonly Exception errReadChanges = GoErrors.New("failed to read changes");
    internal static readonly Exception errGetOverlappedResult = GoErrors.New("GetOverlappedResult failed");
    internal static readonly Exception errUnknown = GoErrors.New("unknown error");

    internal const int defaultBufSize = 1024 * 1024;
    internal const int networkBufSize = 64 * 1024;

    internal const uint FILE_NOTIFY_CHANGE_FILE_NAME = 0x00000001;
    internal const uint FILE_NOTIFY_CHANGE_DIR_NAME = 0x00000002;
    internal const uint FILE_NOTIFY_CHANGE_SIZE = 0x00000008;
    internal const uint FILE_NOTIFY_CHANGE_LAST_WRITE = 0x00000010;
    internal const uint notifyChangeFilter = FILE_NOTIFY_CHANGE_FILE_NAME |
        FILE_NOTIFY_CHANGE_DIR_NAME |
        FILE_NOTIFY_CHANGE_SIZE |
        FILE_NOTIFY_CHANGE_LAST_WRITE;

    internal const uint FILE_LIST_DIRECTORY = 0x00000001;
    internal const uint FILE_SHARE_READ = 0x00000001;
    internal const uint FILE_SHARE_WRITE = 0x00000002;
    internal const uint FILE_SHARE_DELETE = 0x00000004;
    internal const uint OPEN_EXISTING = 3;
    internal const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    internal const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    internal const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
    internal const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400;
    internal const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;

    internal const int ERROR_ACCESS_DENIED = 5;
    internal const int ERROR_INVALID_PARAMETER = 87;
    internal const int ERROR_OPERATION_ABORTED = 995;
    internal const int ERROR_NOTIFY_ENUM_DIR = 1022;

    internal const uint FILE_ACTION_ADDED = 1;
    internal const uint FILE_ACTION_REMOVED = 2;
    internal const uint FILE_ACTION_MODIFIED = 3;
    internal const uint FILE_ACTION_RENAMED_OLD_NAME = 4;
    internal const uint FILE_ACTION_RENAMED_NEW_NAME = 5;

    // Pack: a FILETIME is two 32-bit fields, so the 64-bit ones here are not aligned.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct Win32FileAttributeData
    {
        public uint FileAttributes;
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public uint FileSizeHigh;
        public uint FileSizeLow;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, nint securityAttributes, uint creationDisposition, uint flagsAndAttributes, nint templateFile);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation info);

    [LibraryImport("kernel32.dll", EntryPoint = "ReadDirectoryChangesW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ReadDirectoryChanges(SafeFileHandle directory, void* buffer, uint bufferLength, [MarshalAs(UnmanagedType.Bool)] bool watchSubtree, uint notifyFilter, uint* bytesReturned, NativeOverlapped* overlapped, nint completionRoutine);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetOverlappedResult(SafeFileHandle file, NativeOverlapped* overlapped, uint* bytesTransferred, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CancelIoEx(SafeFileHandle file, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileAttributesW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint GetFileAttributes(string fileName);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileAttributesExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetFileAttributesEx(string fileName, int infoLevelId, out Win32FileAttributeData data);

    internal static void init()
    {
        FsWatchUtil.windowsWatcher.factory = static () => newWindowsBackend();
    }

    private static windowsBackend newWindowsBackend() => new();

    /// <summary>start notifies that the watcherImpl is ready. Each watch owns its own goroutine, so there's no shared event loop to start.</summary>
    public override Exception start()
    {
        notifyStarted();
        return null;
    }

    /// <summary>subscribe mirrors <c>windowsBackend::subscribe</c>.</summary>
    public override Exception subscribe(dirWatch w)
    {
        var (sub, err) = windowsSubscription.newWindowsSubscription(this, w);
        if (err != null)
        {
            return err;
        }
        // The first ReadDirectoryChangesW is armed before subscribe returns, so that any file
        // operation a caller performs afterwards is guaranteed to be observed.
        // DIVERGENCE: Go arms it on the caller's goroutine. Windows cancels the pending I/O of a thread that ends, and
        // the caller may be a thread that does (RequestThreads), so run() arms it and subscribe waits for that.
        w.state = sub;
        GoRoutine.Go(sub.run);
        sub.armedCh.Wait();
        if (sub.armErr != null)
        {
            w.state = null;
            return sub.armErr;
        }
        return null;
    }

    /// <summary>
    /// closeWatch mirrors <c>windowsBackend::closeWatch</c>. Signals the watch goroutine to stop and waits for it to
    /// finish; that way the directory handle is guaranteed to be closed before this returns.
    /// </summary>
    public override Exception closeWatch(dirWatch w)
    {
        var sub = w.state as windowsSubscription;
        w.state = null;
        if (sub == null)
        {
            return null;
        }
        sub.stop();
        sub.doneCh.Wait();
        return null;
    }

    /// <summary>shutdown mirrors <c>windowsBackend::~windowsBackend</c>. Nothing to do; each watch owns its goroutine and is stopped by closeWatch.</summary>
    public override void shutdown()
    {
    }
}

/// <summary>Go: <c>windowsRead</c>. The buffer and OVERLAPPED live in native memory, since the kernel writes them asynchronously.</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class windowsRead
{
    internal byte* buf;
    internal int bufLen;
    internal NativeOverlapped* overlapped;
    internal ManualResetEvent ev;

    internal void free()
    {
        if (buf != null)
        {
            NativeMemory.AlignedFree(buf); // from AlignedAlloc: on Windows, Free corrupts the heap
            buf = null;
        }
        if (overlapped != null)
        {
            NativeMemory.Free(overlapped);
            overlapped = null;
        }
        ev?.Dispose();
        ev = null;
    }

    /// <summary>Go: <c>(*windowsRead).wait</c>: (bytes, waitErr, completionErr) with Win32 error codes (0 = none).</summary>
    internal (uint bytes, int waitErr, int completionErr) wait(windowsSubscription s)
    {
        // Go waits in a helper goroutine for stopCh to cancel the read (CancelIoEx); waiting on both handles here is
        // the same select.
        int index = WaitHandle.WaitAny([ev, s.stopCh]);
        if (index == 1)
        {
            windowsBackend.CancelIoEx(s.handle, overlapped);
            ev.WaitOne();
        }
        uint bytes = 0;
        int completionErr = 0;
        if (!windowsBackend.GetOverlappedResult(s.handle, overlapped, &bytes, false))
        {
            completionErr = Marshal.GetLastPInvokeError();
        }
        ev.Dispose();
        ev = null;
        return (bytes, 0, completionErr);
    }
}

/// <summary>Go: <c>windowsSubscription</c>.</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class windowsSubscription
{
    private readonly Lock mu = new();
    internal windowsBackend watcherImpl;
    internal dirWatch dirWatch;
    internal SafeFileHandle handle;
    private bool stopped;
    internal readonly ManualResetEvent stopCh = new(false);
    internal readonly GoDoneChan doneCh = new();
    private int bufBytes;
    internal readonly GoDoneChan armedCh = new();
    internal Exception armErr;

    internal static (windowsSubscription sub, Exception err) newWindowsSubscription(windowsBackend watcherImpl, dirWatch w)
    {
        var h = windowsBackend.CreateFile(
            w.physicalDir,
            windowsBackend.FILE_LIST_DIRECTORY,
            windowsBackend.FILE_SHARE_READ | windowsBackend.FILE_SHARE_WRITE | windowsBackend.FILE_SHARE_DELETE,
            0,
            windowsBackend.OPEN_EXISTING,
            windowsBackend.FILE_FLAG_BACKUP_SEMANTICS | windowsBackend.FILE_FLAG_OVERLAPPED,
            0);
        if (h.IsInvalid)
        {
            int code = Marshal.GetLastPInvokeError();
            h.Dispose();
            return (null, new dirWatchError(GoErrors.Errorf("invalid handle: " + Marshal.GetPInvokeErrorMessage(code), new errnoError(Marshal.GetPInvokeErrorMessage(code), code)), w));
        }
        if (!windowsBackend.GetFileInformationByHandle(h, out var info))
        {
            h.Dispose();
            return (null, new dirWatchError(windowsBackend.errGetFileInfo, w));
        }
        if ((info.FileAttributes & windowsBackend.FILE_ATTRIBUTE_DIRECTORY) == 0)
        {
            h.Dispose();
            return (null, new dirWatchError(errnoError.ENOTDIR, w));
        }
        return (new windowsSubscription
        {
            watcherImpl = watcherImpl,
            dirWatch = w,
            handle = h,
            bufBytes = windowsBackend.defaultBufSize,
        }, null);
    }

    internal (windowsRead req, Exception err) beginRead()
    {
        int bufSize;
        lock (mu)
        {
            if (stopped)
            {
                return (null, null);
            }
            bufSize = bufBytes;
        }

        var req = new windowsRead
        {
            buf = (byte*)NativeMemory.AlignedAlloc((nuint)bufSize, 8),
            bufLen = bufSize,
            overlapped = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped)),
            ev = new ManualResetEvent(false),
        };
        req.overlapped->EventHandle = req.ev.SafeWaitHandle.DangerousGetHandle();

        uint bytesReturned = 0;
        if (!windowsBackend.ReadDirectoryChanges(
            handle,
            req.buf,
            (uint)req.bufLen,
            dirWatch.recursive, // recursive
            windowsBackend.notifyChangeFilter,
            &bytesReturned,
            req.overlapped,
            0))
        {
            req.free();
            return (null, new dirWatchError(windowsBackend.errReadChanges, dirWatch));
        }
        return (req, null);
    }

    /// <summary>
    /// run is the per-watch goroutine. It loops on ReadDirectoryChangesW until the watch is stopped or an
    /// unrecoverable error occurs. The directory handle is closed here (not in stop()) to guarantee that any in-flight
    /// ReadDirectoryChangesW has completed and GetOverlappedResult has returned before the handle becomes invalid.
    /// </summary>
    internal void run()
    {
        windowsRead current = null;
        try
        {
            // subscribe waits for this; see there.
            (current, armErr) = beginRead();
            armedCh.Close();
            if (current == null)
            {
                return;
            }
            while (true)
            {
                var (bytes, waitErr, gErr) = current.wait(this);
                if (waitErr != 0 && gErr != 0)
                {
                    fatal(new dirWatchError(windowsBackend.errGetOverlappedResult, dirWatch));
                    return;
                }

                lock (mu)
                {
                    if (stopped)
                    {
                        return;
                    }
                }

                if (gErr != 0)
                {
                    if (processCompletion(gErr, current, bytes))
                    {
                        return;
                    }
                    var (next, err) = beginRead();
                    if (err != null)
                    {
                        fatal(err);
                        return;
                    }
                    if (next == null)
                    {
                        return;
                    }
                    current.free();
                    current = next;
                    continue;
                }

                var (nextRead, nerr) = beginRead();
                if (nerr != null)
                {
                    fatal(nerr);
                    return;
                }
                if (nextRead == null)
                {
                    return;
                }
                bool shouldStop = processCompletion(0, current, bytes);
                current.free();
                current = nextRead;
                if (shouldStop)
                {
                    return;
                }
            }
        }
        finally
        {
            current?.free();
            lock (mu)
            {
                // From here on, stop() must not use the handle.
                stopped = true;
            }
            handle.Dispose();
            if (!armedCh.IsClosed)
            {
                armedCh.Close();
            }
            doneCh.Close();
        }
    }

    /// <summary>processCompletion mirrors the body of <c>Watch::processEvents</c>.</summary>
    internal bool processCompletion(int callErr, windowsRead read, uint bytes)
    {
        if (callErr != 0)
        {
            switch (callErr)
            {
                case windowsBackend.ERROR_OPERATION_ABORTED:
                    return true;
                case windowsBackend.ERROR_INVALID_PARAMETER:
                    lock (mu)
                    {
                        bufBytes = windowsBackend.networkBufSize;
                    }
                    return false;
                case windowsBackend.ERROR_NOTIFY_ENUM_DIR:
                    dirWatch.events.setError(FsWatchUtil.ErrOverflow);
                    dirWatch.notify();
                    return false;
                case windowsBackend.ERROR_ACCESS_DENIED:
                {
                    // Possibly the watched dir was deleted; check and handle.
                    uint attrs = windowsBackend.GetFileAttributes(dirWatch.physicalDir);
                    if (attrs == windowsBackend.INVALID_FILE_ATTRIBUTES || (attrs & windowsBackend.FILE_ATTRIBUTE_DIRECTORY) == 0)
                    {
                        dirWatch.events.remove(dirWatch.dir);
                        dirWatch.events.setError(GoErrors.Errorf(FsWatchUtil.ErrWatchTerminated.Message + ": watched directory removed", FsWatchUtil.ErrWatchTerminated));
                        dirWatch.notify();
                        stop();
                        return true;
                    }
                    goto default;
                }
                default:
                    fatal(new dirWatchError(windowsBackend.errUnknown, dirWatch));
                    return true;
            }
        }

        // A successful read of 0 bytes means the buffer was too small
        // to hold all the events
        if (bytes == 0)
        {
            dirWatch.events.setError(FsWatchUtil.ErrOverflow);
            dirWatch.notify();
            return false;
        }

        // Walk the FILE_NOTIFY_INFORMATION chain.
        uint offset = 0;
        while (offset < bytes)
        {
            // ReadDirectoryChangesW fills buf with DWORD-aligned FILE_NOTIFY_INFORMATION
            // records, and offset only follows NextEntryOffset links between them.
            byte* fni = read.buf + offset;
            uint nextEntryOffset = *(uint*)fni;
            uint action = *(uint*)(fni + 4);
            uint fileNameLength = *(uint*)(fni + 8);
            int nameLen = (int)fileNameLength / 2;
            string name = new string((char*)(fni + 12), 0, nameLen);
            int nul = name.IndexOf('\0');
            if (nul >= 0)
            {
                name = name[..nul];
            }

            processOne(action, name);

            if (nextEntryOffset == 0)
            {
                break;
            }
            offset += nextEntryOffset;
        }
        dirWatch.notify();
        return false;
    }

    private void processOne(uint action, string name)
    {
        string path = dirWatch.dir + "\\" + name;
        string watchPath = dirWatch.physicalDir + "\\" + name;
        switch (action)
        {
            case windowsBackend.FILE_ACTION_ADDED:
            case windowsBackend.FILE_ACTION_RENAMED_NEW_NAME:
                // Always emit the event, even if the file is already gone by the
                // time we look it up. The kernel told us it was added, and a
                // subsequent REMOVED needs to find this entry in the eventList so
                // the create+delete pair coalesces away.
                dirWatch.events.create(path);
                break;
            case windowsBackend.FILE_ACTION_MODIFIED:
                if (windowsBackend.GetFileAttributesEx(watchPath, 0 /* GetFileExInfoStandard */, out var data))
                {
                    if ((data.FileAttributes & windowsBackend.FILE_ATTRIBUTE_DIRECTORY) == 0)
                    {
                        dirWatch.events.update(path);
                    }
                }
                break;
            case windowsBackend.FILE_ACTION_REMOVED:
            case windowsBackend.FILE_ACTION_RENAMED_OLD_NAME:
                ulong seq = dirWatch.events.removeAndGetSequence(path);
                if (dirWatch.terminateCallbacksForDeletedRoot(path, seq, GoErrors.Errorf(FsWatchUtil.ErrWatchTerminated.Message + ": watched directory removed", FsWatchUtil.ErrWatchTerminated)))
                {
                    dirWatch.notify();
                }
                break;
        }
    }

    /// <summary>
    /// fatal is invoked when the run goroutine hits an unrecoverable error. handleWatcherError eventually calls
    /// closeWatch which waits on doneCh, but doneCh isn't closed until run() returns, so the cleanup runs on another
    /// goroutine.
    /// </summary>
    private void fatal(Exception err)
    {
        var werr = new dirWatchError(err, dirWatch);
        GoRoutine.Go(() => watcherImpl.handleWatcherError(werr));
        stop();
    }

    private void stopLocked()
    {
        if (stopped)
        {
            return;
        }
        stopped = true;
        stopCh.Set();
        // Cancel any in-flight IO so the wait returns; the run goroutine
        // closes the handle in its deferred cleanup once the IO has fully
        // finished and GetOverlappedResult has returned.
        windowsBackend.CancelIoEx(handle, null);
    }

    internal void stop()
    {
        lock (mu)
        {
            stopLocked();
        }
    }
}
