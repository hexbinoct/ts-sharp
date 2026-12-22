// Ported from TypeScript v7.1.2: tsc/internal/fswatch/fsevents_darwin.go, fsevents_darwin_ffi.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// fsevents_darwin.go: macOS FSEvents backend (event processing)
//
// Uses Apple's FSEvents API to receive file-level notifications for watched directory trees. FSEvents is a high-level,
// path-based API that watches recursively without requiring an fd per file (unlike kqueue). Events are coalesced by
// the kernel and delivered in batches. subscribe/closeWatch rebuild the shared stream set: each FSEventStream watches
// up to N paths on its own serial GCD dispatch queue (UseCFTypes | FileEvents = 0x11).
//
// DIVERGENCE (threading only): Go's FFI is cgo-free, so an assembly callback copies each callback payload on the GCD
// thread and hands it through a pipe to a per-stream goroutine that runs fsEventsCallback. .NET can run managed code
// on the GCD thread directly ([UnmanagedCallersOnly]), so fsEventsCallback runs inside the FSEvents callback; the
// stream's serial queue still serializes a stream's batches, and teardown still waits for queued callbacks
// (dispatch_sync_f) before the stream state is released.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using TsSharp.Core;

namespace TsSharp.FsWatch;

/// <summary>Go: <c>fseventsState</c>.</summary>
internal sealed class fseventsState
{
    private int terminatedFlag;

    internal bool terminatedLoad() => Volatile.Read(ref terminatedFlag) != 0;

    internal void terminatedStore(bool value) => Volatile.Write(ref terminatedFlag, value ? 1 : 0);
}

/// <summary>Go: <c>fseventsStream</c>.</summary>
internal sealed class fseventsStream
{
    internal nint stream; // Go: atomic.Uintptr
    internal streamCallback cb;
}

/// <summary>Go: <c>fseventsWatchSnapshot</c>.</summary>
internal readonly record struct fseventsWatchSnapshot(dirWatch w, fseventsState state);

/// <summary>
/// Go: <c>streamCallback</c>: the per-stream state the FSEvents callback receives as its info pointer (a GCHandle
/// here), with the stream's serial dispatch queue.
/// </summary>
internal sealed class streamCallback
{
    internal nint queue; // per-stream serial dispatch queue
    internal fseventsWatchSnapshot[] watches;
    internal GCHandle handle;

    /// <summary>
    /// newStreamCallback allocates a streamCallback with its own per-stream serial dispatch queue. The per-stream
    /// serial queue serializes this stream's callbacks and prevents cross-stream head-of-line blocking that a
    /// process-wide serial queue would cause.
    /// </summary>
    internal static (streamCallback cb, Exception err) newStreamCallback(List<fseventsWatchSnapshot> watches)
    {
        nint queue = darwinFfi.dispatch_queue_create("typescript.fswatch.fsevents.stream", 0);
        if (queue == 0)
        {
            return (null, fsEventsBackend.errStreamCreateNull);
        }
        var cb = new streamCallback
        {
            queue = queue,
            watches = watches.ToArray(),
        };
        cb.handle = GCHandle.Alloc(cb);
        return (cb, null);
    }

    internal unsafe void waitDispatchQueue()
    {
        if (queue != 0)
        {
            darwinFfi.dispatch_sync_f(queue, 0, &darwinFfi.dispatchNoop);
        }
    }

    /// <summary>close releases the stream's resources (Go: also joins the event loop goroutine).</summary>
    internal void close()
    {
        if (queue != 0)
        {
            darwinFfi.dispatch_release(queue);
            queue = 0;
        }
        if (handle.IsAllocated)
        {
            handle.Free();
        }
    }
}

/// <summary>Go: <c>fsEventsBackend</c>.</summary>
internal sealed unsafe class fsEventsBackend : watcherBase, subscribeManyImpl
{
    // ----- FSEvents flag bits (from FSEvents.h) ------------------------------

    internal const uint flagMustScanSubDirs = 0x00000001;
    internal const uint flagUserDropped = 0x00000002;
    internal const uint flagKernelDropped = 0x00000004;
    internal const uint flagHistoryDone = 0x00000010;

    internal const uint flagItemCreated = 0x00000100;
    internal const uint flagItemRemoved = 0x00000200;
    internal const uint flagItemInodeMetaMod = 0x00000400;
    internal const uint flagItemRenamed = 0x00000800;
    internal const uint flagItemModified = 0x00001000;
    internal const uint flagItemFinderInfoMod = 0x00002000;
    internal const uint flagItemChangeOwner = 0x00004000;
    internal const uint flagItemXattrMod = 0x00008000;
    internal const uint flagItemIsFile = 0x00010000;
    internal const uint flagItemIsDir = 0x00020000;
    internal const uint flagItemIsSymlink = 0x00040000;
    internal const uint flagItemIsHardlink = 0x00100000;
    internal const uint flagItemIsLastHardlink = 0x00200000;
    internal const uint flagItemCloned = 0x00400000;

    // kFSEventStreamCreateFlagUseCFTypes (0x1) | kFSEventStreamCreateFlagFileEvents (0x10)
    internal const uint streamCreateFlags = 0x11;

    internal const uint cfStringEncodingUTF8 = 0x08000100;

    // kFSEventStreamEventIdSinceNow == ((FSEventStreamEventId)0xFFFFFFFFFFFFFFFFULL)
    internal const ulong eventIDSinceNow = 0xFFFFFFFFFFFFFFFF;

    internal const uint ignoredFlags = flagItemIsHardlink | flagItemIsLastHardlink |
        flagItemIsSymlink | flagItemIsDir | flagItemIsFile | flagItemCloned;

    internal static readonly Exception errCFStringCreateNull = GoErrors.New("CFStringCreate returned NULL");
    internal static readonly Exception errCFArrayCreateNull = GoErrors.New("CFArrayCreate returned NULL");
    internal static readonly Exception errStreamCreateNull = GoErrors.New("FSEventStreamCreate returned NULL");
    internal static readonly Exception errStreamStartFailed = GoErrors.New("error starting FSEvents stream");

    internal static readonly Exception errFSEventsUserDropped = GoErrors.Errorf("events were dropped by the FSEvents client: " + FsWatchUtil.ErrOverflow.Message, FsWatchUtil.ErrOverflow);
    internal static readonly Exception errFSEventsKernelDropped = GoErrors.Errorf("events were dropped by the kernel: " + FsWatchUtil.ErrOverflow.Message, FsWatchUtil.ErrOverflow);
    internal static readonly Exception errFSEventsTooMany = GoErrors.Errorf("too many events: " + FsWatchUtil.ErrOverflow.Message, FsWatchUtil.ErrOverflow);

    internal const int fseventsPathsPerStream = 512;

    /// <summary>
    /// FSEventStreamContext mirrors the C struct of the same name.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct fsEventStreamContext
    {
        public nint version;
        public nint info;
        public nint retain;
        public nint release;
        public nint copyDescription;
    }

    private readonly Lock bmu = new(); // Go: fsEventsBackend.mu
    private readonly Dictionary<dirWatch, fseventsState> watches = new(ReferenceEqualityComparer.Instance);
    private List<fseventsStream> streams;

    internal static void init()
    {
        FsWatchUtil.fseventsWatcher.factory = static () => newFSEventsBackend();
        FsWatchUtil.fseventsWatcher.sequence = darwinFfi.FSEventsGetCurrentEventId;
    }

    private static fsEventsBackend newFSEventsBackend() => new();

    public override Exception start()
    {
        notifyStarted();
        return null;
    }

    /// <summary>checkWatcher mirrors the helper of the same name.</summary>
    private static Exception checkWatcher(dirWatch w)
    {
        var err = FsWatchUtil.validateWatchDirectory(w.physicalDir);
        if (err != null)
        {
            return new dirWatchError(err, w);
        }
        return null;
    }

    private List<fseventsWatchSnapshot> activeWatchesLocked()
    {
        var result = new List<fseventsWatchSnapshot>(watches.Count);
        foreach (var (w, state) in watches)
        {
            if (state.terminatedLoad())
            {
                continue;
            }
            result.Add(new fseventsWatchSnapshot(w, state));
        }
        return result;
    }

    private (List<fseventsStream> streams, Exception err) startStreams(List<fseventsWatchSnapshot> watches) =>
        startFSEventsStreams(watches, startStream);

    internal static (List<fseventsStream> streams, Exception err) startFSEventsStreams(List<fseventsWatchSnapshot> watches, Func<List<string>, List<fseventsWatchSnapshot>, (fseventsStream stream, Exception err)> startStream)
    {
        if (watches.Count == 0)
        {
            return (null, null);
        }
        var seen = new HashSet<string>(watches.Count, StringComparer.Ordinal);
        var paths = new List<string>(watches.Count);
        foreach (var watch in watches)
        {
            string path = watch.w.physicalDir;
            if (!seen.Add(path))
            {
                continue;
            }
            paths.Add(path);
        }
        var sortedPaths = paths.ToArray();
        GoSort.SortFunc<string>(sortedPaths, static (a, b) => string.CompareOrdinal(a, b) switch { < 0 => -1, > 0 => 1, _ => 0 });
        paths = [.. sortedPaths];

        var (stream, err) = startStream(paths, watches);
        if (err == null)
        {
            return ([stream], null);
        }

        var result = new List<fseventsStream>((paths.Count + fseventsPathsPerStream - 1) / fseventsPathsPerStream);
        int start = 0;
        while (start < paths.Count)
        {
            int chunkLen = Math.Min(paths.Count - start, fseventsPathsPerStream);
            var chunkPaths = paths.GetRange(start, chunkLen);
            var (chunkStream, cerr) = startStream(chunkPaths, watchesForFSEventsPaths(watches, chunkPaths));
            if (cerr != null)
            {
                stopFSEventsStreams(result);
                return (null, cerr);
            }
            result.Add(chunkStream);
            start += chunkLen;
        }
        return (result, null);
    }

    internal static List<fseventsWatchSnapshot> watchesForFSEventsPaths(List<fseventsWatchSnapshot> watches, List<string> paths)
    {
        if (paths.Count == 0)
        {
            return null;
        }
        var filtered = new List<fseventsWatchSnapshot>(watches.Count);
        var set = new HashSet<string>(paths, StringComparer.Ordinal);
        foreach (var watch in watches)
        {
            if (set.Contains(watch.w.physicalDir))
            {
                filtered.Add(watch);
            }
        }
        return filtered;
    }

    /// <summary>startStream creates and starts one FSEventStream watching all supplied paths.</summary>
    private (fseventsStream stream, Exception err) startStream(List<string> paths, List<fseventsWatchSnapshot> watches)
    {
        if (paths.Count == 0)
        {
            return (null, null);
        }

        var cfStrings = new nint[paths.Count];
        int created = 0;
        try
        {
            foreach (var path in paths)
            {
                nint cfDir = darwinFfi.CFStringCreateWithCString(0, path, cfStringEncodingUTF8);
                if (cfDir == 0)
                {
                    return (null, errCFStringCreateNull);
                }
                cfStrings[created++] = cfDir;
            }

            nint pathsToWatch;
            fixed (nint* values = cfStrings)
            {
                pathsToWatch = darwinFfi.CFArrayCreate(0, values, cfStrings.Length, 0);
            }
            if (pathsToWatch == 0)
            {
                return (null, errCFArrayCreateNull);
            }
            try
            {
                var (cb, err) = streamCallback.newStreamCallback(watches);
                if (err != null)
                {
                    return (null, err);
                }
                var state = new fseventsStream { cb = cb };

                var ctx = new fsEventStreamContext { info = GCHandle.ToIntPtr(cb.handle) };

                nint stream = darwinFfi.FSEventStreamCreate(
                    0,
                    &fsEventsCallbackNative,
                    &ctx,
                    pathsToWatch,
                    eventIDSinceNow,
                    0.001,
                    streamCreateFlags);
                if (stream == 0)
                {
                    cb.close();
                    state.cb = null;
                    return (null, errStreamCreateNull);
                }

                darwinFfi.FSEventStreamSetDispatchQueue(stream, cb.queue);
                if (darwinFfi.FSEventStreamStart(stream) == 0)
                {
                    darwinFfi.FSEventStreamInvalidate(stream);
                    darwinFfi.FSEventStreamRelease(stream);
                    cb.close();
                    state.cb = null;
                    return (null, errStreamStartFailed);
                }
                darwinFfi.FSEventStreamFlushSync(stream);
                Volatile.Write(ref state.stream, stream);
                return (state, null);
            }
            finally
            {
                darwinFfi.CFRelease(pathsToWatch);
            }
        }
        finally
        {
            for (int i = 0; i < created; i++)
            {
                darwinFfi.CFRelease(cfStrings[i]);
            }
        }
    }

    /// <summary>
    /// teardownStream performs the full FSEventStream cleanup. Stop and Invalidate prevent new callbacks,
    /// waitDispatchQueue waits for callbacks already queued on the stream's serial dispatch queue, and cb.close
    /// releases the stream state.
    /// </summary>
    private static void teardownStream(nint stream, streamCallback cb)
    {
        darwinFfi.FSEventStreamStop(stream);
        if (cb != null)
        {
            darwinFfi.FSEventStreamInvalidate(stream);
            cb.waitDispatchQueue();
            cb.close();
        }
        else
        {
            darwinFfi.FSEventStreamInvalidate(stream);
        }
        darwinFfi.FSEventStreamRelease(stream);
    }

    /// <summary>
    /// The atomic Swap gates teardown so concurrent or repeated calls are safe: only the goroutine that observes a
    /// non-zero stream performs the cleanup.
    /// </summary>
    private static void stopFSEventsStreams(List<fseventsStream> streams)
    {
        foreach (var stream in streams ?? [])
        {
            stopFSEventsStream(stream);
        }
    }

    private static void stopFSEventsStream(fseventsStream state)
    {
        if (state == null)
        {
            return;
        }
        nint stream = Interlocked.Exchange(ref state.stream, 0);
        if (stream == 0)
        {
            return;
        }
        var cb = state.cb;
        teardownStream(stream, cb);
        state.cb = null;
    }

    /// <summary>subscribe mirrors <c>fsEventsBackend::subscribe</c>.</summary>
    public override Exception subscribe(dirWatch w) => subscribeMany([w]);

    public Exception subscribeMany(List<dirWatch> watchesToAdd)
    {
        if (watchesToAdd.Count == 0)
        {
            return null;
        }
        var states = new Dictionary<dirWatch, fseventsState>(watchesToAdd.Count, ReferenceEqualityComparer.Instance);
        foreach (var w in watchesToAdd)
        {
            var err = checkWatcher(w);
            if (err != null)
            {
                return err;
            }
            states[w] = new fseventsState();
        }

        List<fseventsWatchSnapshot> active;
        lock (bmu)
        {
            foreach (var (w, state) in states)
            {
                w.state = state;
                watches[w] = state;
            }
            active = activeWatchesLocked();
        }

        var (newStreams, serr) = startStreams(active);
        if (serr != null)
        {
            lock (bmu)
            {
                foreach (var (w, state) in states)
                {
                    if (watches.TryGetValue(w, out var existing) && existing == state)
                    {
                        watches.Remove(w);
                        w.state = null;
                    }
                }
            }
            return new dirWatchError(serr, watchesToAdd[0]);
        }

        List<fseventsStream> oldStreams;
        lock (bmu)
        {
            oldStreams = streams;
            streams = newStreams;
        }
        stopFSEventsStreams(oldStreams);
        return null;
    }

    /// <summary>closeWatch mirrors <c>fsEventsBackend::closeWatch</c>.</summary>
    public override Exception closeWatch(dirWatch w)
    {
        var state = w.state as fseventsState;
        w.state = null;
        if (state == null)
        {
            return null;
        }
        state.terminatedStore(true);

        List<fseventsWatchSnapshot> active;
        lock (bmu)
        {
            watches.Remove(w);
            active = activeWatchesLocked();
        }

        var (newStreams, err) = startStreams(active);
        if (err != null)
        {
            return err;
        }

        List<fseventsStream> oldStreams;
        lock (bmu)
        {
            oldStreams = streams;
            streams = newStreams;
        }
        stopFSEventsStreams(oldStreams);
        return null;
    }

    /// <summary>The FSEventStreamCallback: runs on the stream's dispatch queue thread.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void fsEventsCallbackNative(nint streamRef, nint clientCallBackInfo, nuint numEvents, nint eventPaths, uint* eventFlags, ulong* eventIds)
    {
        try
        {
            if (clientCallBackInfo == 0)
            {
                return;
            }
            var cb = GCHandle.FromIntPtr(clientCallBackInfo).Target as streamCallback;
            if (cb == null)
            {
                return;
            }
            fsEventsCallback(cb, (int)numEvents, eventPaths, eventFlags, eventIds);
        }
        catch (Exception)
        {
            // An exception must not unwind into FSEvents.
        }
    }

    /// <summary>fsEventsCallback processes a batch of FSEvents.</summary>
    private static void fsEventsCallback(streamCallback cb, int numEvents, nint paths, uint* flags, ulong* ids)
    {
        if (paths == 0 || flags == null || ids == null)
        {
            return;
        }

        var watches = cb.watches;
        var touched = new HashSet<dirWatch>(ReferenceEqualityComparer.Instance);

        for (int i = 0; i < numEvents; i++)
        {
            uint flag = flags[i];
            ulong eventID = ids[i];
            nint pathRef = darwinFfi.CFArrayGetValueAtIndex(paths, i);
            string path = darwinFfi.cfStringToNFC(pathRef);
            if (path == "")
            {
                continue;
            }
            var comparison = new comparisonPath { path = path };

            bool isRemoved = (flag & flagItemRemoved) != 0;
            bool isRenamed = (flag & flagItemRenamed) != 0;
            bool isCreated = (flag & flagItemCreated) != 0;
            bool isDone = (flag & flagHistoryDone) != 0;

            if ((flag & flagMustScanSubDirs) != 0)
            {
                Exception overflow;
                if ((flag & flagUserDropped) != 0)
                {
                    overflow = errFSEventsUserDropped;
                }
                else if ((flag & flagKernelDropped) != 0)
                {
                    overflow = errFSEventsKernelDropped;
                }
                else
                {
                    overflow = errFSEventsTooMany;
                }
                foreach (var watch in watches)
                {
                    if (watch.state.terminatedLoad())
                    {
                        continue;
                    }
                    if (fseventsOverflowMatchesPrepared(watch.w, comparison))
                    {
                        watch.w.events.setError(overflow);
                        touched.Add(watch.w);
                    }
                }
            }

            if (isDone)
            {
                break;
            }

            if ((flag & ~ignoredFlags) == 0)
            {
                continue;
            }

            string rawPath = path;
            bool pathExists = false;
            bool pathExistsKnown = false;

            foreach (var watch in watches)
            {
                if (watch.state.terminatedLoad())
                {
                    continue;
                }
                var w = watch.w;
                var (displayPath, ok) = fseventsDisplayPathPrepared(w, comparison);
                if (!ok)
                {
                    continue;
                }

                // Skip events for the watched directory itself unless it's been
                // removed. fseventsd reports a change on the watched dir when a
                // child is added or removed; subscribers observe changes *within*
                // the directory, not the dir's own metadata churn.
                // (A removal of the dir is still propagated because Watcher
                // relies on it to tear down the stream.)
                if (displayPath == w.dir && !isRemoved && !isRenamed)
                {
                    continue;
                }

                if (isRemoved && !isCreated)
                {
                    if (displayPath == w.dir)
                    {
                        w.events.removeWatchRootAt(displayPath, eventID);
                    }
                    else
                    {
                        w.events.removeAt(displayPath, eventID);
                    }
                    if (w.terminateCallbacksForDeletedRoot(displayPath, eventID, watchedDirectoryRemoved()))
                    {
                        touched.Add(w);
                    }
                    if (displayPath == w.dir)
                    {
                        watch.state.terminatedStore(true);
                        w.events.setError(watchedDirectoryRemoved());
                    }
                }
                else if (isRenamed || (isRemoved && isCreated))
                {
                    if (!pathExistsKnown)
                    {
                        pathExists = darwinFfi.lstatExists(rawPath);
                        pathExistsKnown = true;
                    }
                    if (pathExists)
                    {
                        if (displayPath == w.dir)
                        {
                            w.events.updateWatchRootAt(displayPath, eventID);
                        }
                        else
                        {
                            w.events.updateAt(displayPath, eventID);
                        }
                    }
                    else
                    {
                        if (displayPath == w.dir)
                        {
                            w.events.removeWatchRootAt(displayPath, eventID);
                        }
                        else
                        {
                            w.events.removeAt(displayPath, eventID);
                        }
                        if (w.terminateCallbacksForDeletedRoot(displayPath, eventID, watchedDirectoryRemoved()))
                        {
                            touched.Add(w);
                        }
                        if (displayPath == w.dir)
                        {
                            watch.state.terminatedStore(true);
                            w.events.setError(watchedDirectoryRemoved());
                        }
                    }
                }
                else
                {
                    if (displayPath == w.dir)
                    {
                        w.events.updateWatchRootAt(displayPath, eventID);
                    }
                    else
                    {
                        w.events.updateAt(displayPath, eventID);
                    }
                }
                touched.Add(w);
            }
        }

        foreach (var w in touched)
        {
            w.notify();
        }
    }

    private static Exception watchedDirectoryRemoved() =>
        GoErrors.Errorf(FsWatchUtil.ErrWatchTerminated.Message + ": watched directory removed", FsWatchUtil.ErrWatchTerminated);

    internal static (string path, bool ok) fseventsDisplayPath(dirWatch w, string rawPath) =>
        fseventsDisplayPathPrepared(w, new comparisonPath { path = rawPath });

    internal static (string path, bool ok) fseventsDisplayPathPrepared(dirWatch w, comparisonPath rawPath)
    {
        var physical = new comparisonPath { path = w.physicalDir, folded = w.physicalDirFold, ready = w.physicalDirFold != "" };
        var (path, ok) = w.comparer.rebasePrepared(rawPath, physical, w.dir);
        if (ok)
        {
            return (path, true);
        }
        if (w.physicalDir != w.dir)
        {
            var logical = new comparisonPath { path = w.dir, folded = w.dirFold, ready = w.dirFold != "" };
            return w.comparer.rebasePrepared(rawPath, logical, w.dir);
        }
        return ("", false);
    }

    internal static bool fseventsOverflowMatches(dirWatch w, string rawPath) =>
        fseventsOverflowMatchesPrepared(w, new comparisonPath { path = rawPath });

    internal static bool fseventsOverflowMatchesPrepared(dirWatch w, comparisonPath rawPath)
    {
        var physical = new comparisonPath { path = w.physicalDir, folded = w.physicalDirFold, ready = w.physicalDirFold != "" };
        if (w.comparer.suffixPrepared(physical, rawPath).ok)
        {
            return true;
        }
        if (w.comparer.suffixPrepared(rawPath.Clone(), physical).ok)
        {
            return true;
        }
        if (w.physicalDir != w.dir)
        {
            var logical = new comparisonPath { path = w.dir, folded = w.dirFold, ready = w.dirFold != "" };
            if (w.comparer.suffixPrepared(logical, rawPath).ok)
            {
                return true;
            }
            return w.comparer.suffixPrepared(rawPath.Clone(), logical).ok;
        }
        return false;
    }
}

/// <summary>Go: the CoreFoundation / CoreServices / libdispatch / libc imports of fsevents_darwin_ffi.go.</summary>
internal static unsafe partial class darwinFfi
{
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string CoreServices = "/System/Library/Frameworks/CoreServices.framework/CoreServices";
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";

    private const int cfStringNormalizationFormC = 2; // kCFStringNormalizationFormC
    private const uint cfCompareCaseInsensitive = 1;

    [LibraryImport(CoreFoundation)]
    internal static partial void CFRelease(nint cf);

    [LibraryImport(CoreFoundation, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint CFStringCreateWithCString(nint alloc, string cStr, uint encoding);

    [LibraryImport(CoreFoundation)]
    internal static partial nint CFArrayCreate(nint allocator, nint* values, nint numValues, nint callBacks);

    [LibraryImport(CoreFoundation)]
    internal static partial nint CFArrayGetValueAtIndex(nint theArray, nint idx);

    [LibraryImport(CoreFoundation)]
    internal static partial nint CFStringCreateMutableCopy(nint alloc, nint maxLength, nint theString);

    [LibraryImport(CoreFoundation)]
    internal static partial void CFStringNormalize(nint theString, nint theForm);

    [LibraryImport(CoreFoundation)]
    internal static partial void CFStringFold(nint theString, nuint theFlags, nint theLocale);

    [LibraryImport(CoreFoundation)]
    internal static partial nint CFStringGetLength(nint theString);

    [LibraryImport(CoreFoundation)]
    internal static partial nint CFStringGetMaximumSizeForEncoding(nint length, uint encoding);

    [LibraryImport(CoreFoundation)]
    internal static partial byte CFStringGetCString(nint theString, byte* buffer, nint bufferSize, uint encoding);

    [LibraryImport(LibSystem, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint dispatch_queue_create(string label, nint attr);

    [LibraryImport(LibSystem)]
    internal static partial void dispatch_release(nint obj);

    [LibraryImport(LibSystem)]
    internal static partial void dispatch_sync_f(nint queue, nint context, delegate* unmanaged[Cdecl]<nint, void> work);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    internal static void dispatchNoop(nint context)
    {
    }

    [LibraryImport(CoreServices)]
    internal static partial nint FSEventStreamCreate(
        nint allocator,
        delegate* unmanaged[Cdecl]<nint, nint, nuint, nint, uint*, ulong*, void> callback,
        fsEventsBackend.fsEventStreamContext* context,
        nint pathsToWatch,
        ulong sinceWhen,
        double latency,
        uint flags);

    [LibraryImport(CoreServices)]
    internal static partial void FSEventStreamSetDispatchQueue(nint streamRef, nint q);

    [LibraryImport(CoreServices)]
    internal static partial byte FSEventStreamStart(nint streamRef);

    [LibraryImport(CoreServices)]
    internal static partial void FSEventStreamFlushSync(nint streamRef);

    [LibraryImport(CoreServices, EntryPoint = "FSEventsGetCurrentEventId")]
    private static partial ulong FSEventsGetCurrentEventIdNative();

    internal static ulong FSEventsGetCurrentEventId() => FSEventsGetCurrentEventIdNative();

    [LibraryImport(CoreServices)]
    internal static partial void FSEventStreamStop(nint streamRef);

    [LibraryImport(CoreServices)]
    internal static partial void FSEventStreamInvalidate(nint streamRef);

    [LibraryImport(CoreServices)]
    internal static partial void FSEventStreamRelease(nint streamRef);

    [LibraryImport(LibSystem, EntryPoint = "pathconf", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint pathconfNative(string path, int name);

    internal static long pathconf(string path, int name) => pathconfNative(path, name);

    [LibraryImport(LibSystem, EntryPoint = "lstat", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int lstatNative(string path, byte* buf);

    /// <summary>Go: <c>unix.Lstat(path, &amp;st) == nil</c>.</summary>
    internal static bool lstatExists(string path)
    {
        byte* buf = stackalloc byte[512];
        return lstatNative(path, buf) == 0;
    }

    /// <summary>
    /// isASCII reports whether every unit in s is below 0x80. Pure-ASCII paths are identical in every Unicode
    /// normalization form, so we can skip the CoreFoundation round-trip entirely, which is the overwhelming common case.
    /// </summary>
    private static bool isASCII(string s)
    {
        foreach (char c in s)
        {
            if (c >= 0x80)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>foldNativePath is a comparison form, never a displayed or opened path.</summary>
    internal static string foldNativePath(string s)
    {
        if (isASCII(s))
        {
            return s.ToLowerInvariant();
        }
        if (!FsWatchUtil.validUnicode(s) || s.Contains('\0'))
        {
            return "";
        }
        nint src = CFStringCreateWithCString(0, s, fsEventsBackend.cfStringEncodingUTF8);
        if (src == 0)
        {
            throw new InvalidOperationException("fswatch: cannot create CFString for path folding");
        }
        try
        {
            nint mut = CFStringCreateMutableCopy(0, 0, src);
            if (mut == 0)
            {
                throw new InvalidOperationException("fswatch: cannot copy CFString for path folding");
            }
            try
            {
                // Normalize before folding as well: a decomposed capital I with dot
                // must have the same comparison form as precomposed dotted capital I.
                CFStringNormalize(mut, cfStringNormalizationFormC);
                CFStringFold(mut, cfCompareCaseInsensitive, 0);
                CFStringNormalize(mut, cfStringNormalizationFormC);
                string folded = cfStringToGo(mut);
                if (folded == "")
                {
                    throw new InvalidOperationException("fswatch: cannot extract folded CFString");
                }
                return folded;
            }
            finally
            {
                CFRelease(mut);
            }
        }
        finally
        {
            CFRelease(src);
        }
    }

    /// <summary>
    /// cfStringToNFC returns the CFString at src as a NFC-normalized string. If normalization fails, it falls back to
    /// the unnormalized contents. Returns "" only if both conversions fail.
    /// </summary>
    internal static string cfStringToNFC(nint src)
    {
        if (src == 0)
        {
            return "";
        }
        string s = cfStringNormalizedToGo(src);
        if (s != "")
        {
            return s;
        }
        return cfStringToGo(src);
    }

    /// <summary>cfStringNormalizedToGo returns the CFString at src as a NFC-normalized string, or "" on any failure.</summary>
    private static string cfStringNormalizedToGo(nint src)
    {
        nint mut = CFStringCreateMutableCopy(0, 0, src);
        if (mut == 0)
        {
            return "";
        }
        try
        {
            CFStringNormalize(mut, cfStringNormalizationFormC);
            return cfStringToGo(mut);
        }
        finally
        {
            CFRelease(mut);
        }
    }

    /// <summary>cfStringToGo extracts the UTF-8 contents of the CFString at src, or "" on failure.</summary>
    private static string cfStringToGo(nint src)
    {
        nint length = CFStringGetLength(src);
        nint bufSize = CFStringGetMaximumSizeForEncoding(length, fsEventsBackend.cfStringEncodingUTF8) + 1;
        var buf = new byte[bufSize];
        fixed (byte* p = buf)
        {
            if (CFStringGetCString(src, p, bufSize, fsEventsBackend.cfStringEncodingUTF8) == 0)
            {
                return "";
            }
        }
        // CFStringGetCString writes a NUL terminator; trim it.
        int n = Array.IndexOf(buf, (byte)0);
        if (n < 0)
        {
            n = buf.Length;
        }
        return Encoding.UTF8.GetString(buf, 0, n);
    }

    /// <summary>
    /// normalizeNFC returns s in Unicode NFC (canonical composed) form. ASCII inputs are returned unchanged. Non-ASCII
    /// inputs go through CoreFoundation; if any step fails, the original string is returned.
    /// </summary>
    internal static string normalizeNFC(string s)
    {
        if (isASCII(s))
        {
            return s;
        }
        nint src = CFStringCreateWithCString(0, s, fsEventsBackend.cfStringEncodingUTF8);
        if (src == 0)
        {
            return s;
        }
        try
        {
            string normalized = cfStringToNFC(src);
            if (normalized == "")
            {
                return s;
            }
            return normalized;
        }
        finally
        {
            CFRelease(src);
        }
    }
}
