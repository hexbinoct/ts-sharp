// Ported from TypeScript v7.1.2: tsc/internal/fswatch/watcher.go (public API: errors, Watcher, options, Watch)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Core;

namespace TsSharp.FsWatch;

/// <summary>
/// Go: <c>fswatch.WatchCallback</c>. WatchCallback receives batched filesystem events. Rapid changes are coalesced
/// before delivery. For a given Watch, the callback is never invoked concurrently with itself. It runs on a library
/// goroutine, not the caller's. When err is non-nil, use GoErrors.Is to check for ErrOverflow (recoverable) or
/// ErrWatchTerminated (terminal).
/// </summary>
public delegate void WatchCallback(List<Event> events, Exception err);

/// <summary>
/// Go: <c>fswatch.Watcher</c>. Watcher represents a filesystem watching implementation. Use one of the constructor
/// functions (Inotify, FSEvents, Kqueue, Windows) to obtain a value, or Default for the platform default. All watchers
/// exist on every platform. Subscribing with a watcher that is not supported on the current OS returns ErrUnavailable.
/// </summary>
public interface Watcher
{
    /// <summary>Name returns a stable identifier ("inotify", "fsevents", "kqueue", "windows").</summary>
    string Name();

    /// <summary>Available reports whether this watcher works on the current OS.</summary>
    bool Available();

    /// <summary>
    /// HasFastRecursiveBackend reports whether this watcher supports efficient recursive watching without requiring a
    /// full userspace tree walk. This is true for Windows (ReadDirectoryChangesW subtree mode) and macOS FSEvents
    /// (inherently recursive), and false for all other backends.
    /// </summary>
    bool HasFastRecursiveBackend();

    /// <summary>
    /// WatchDirectory watches dir for changes, calling fn with batched events. By default, only direct children are
    /// watched. Use WithRecursive to watch the entire directory tree. dir must be an absolute path to an existing
    /// directory.
    /// </summary>
    (Watch watch, Exception err) WatchDirectory(string dir, WatchCallback fn, params WatchOption[] opts);

    /// <summary>
    /// WatchDirectories watches multiple directories as a batch. Returned watches are in the same order as requests.
    /// </summary>
    (Watch[] watches, Exception err) WatchDirectories(WatchDirectoryRequest[] requests);

    /// <summary>
    /// WatchFile watches a single file for changes, calling fn with batched events. path must be an absolute path. The
    /// file does not need to exist at subscribe time; its creation will be reported. The parent directory must exist.
    /// </summary>
    (Watch watch, Exception err) WatchFile(string path, WatchCallback fn);
}

/// <summary>Go: <c>fswatch.WatchOption</c>. WatchOption configures a watch.</summary>
public interface WatchOption
{
    internal void applyWatchOption(watchOptions opts);
}

/// <summary>Go: <c>fswatch.WatchDirectoryRequest</c>. Describes one directory subscription in a WatchDirectories batch.</summary>
public struct WatchDirectoryRequest
{
    public string Dir;
    public WatchCallback Callback;
    public WatchOption[] Options;
}

/// <summary>Go: <c>watchOptions</c>.</summary>
public sealed class watchOptions
{
    internal Func<string, bool> ignore;
    internal bool recursive;
    internal string file = "";
}

/// <summary>
/// Go: <c>fileOption</c>. fileOption defers the file filter until the parent directory's comparer is available, so
/// WatchFile does not need a second filesystem query.
/// </summary>
internal sealed class fileOption(string path) : WatchOption
{
    internal readonly string path = path;

    void WatchOption.applyWatchOption(watchOptions opts) => opts.file = path;
}

/// <summary>Go: <c>ignoreOption</c>.</summary>
internal sealed class ignoreOption(Func<string, bool> fn) : WatchOption
{
    internal readonly Func<string, bool> fn = fn;

    void WatchOption.applyWatchOption(watchOptions opts) => opts.ignore = fn;
}

/// <summary>Go: <c>recursiveOption</c>.</summary>
internal sealed class recursiveOption : WatchOption
{
    void WatchOption.applyWatchOption(watchOptions opts) => opts.recursive = true;
}

/// <summary>Go: <c>fswatch.Watch</c>. Watch represents a live watch. Close stops watching and releases resources. It is idempotent.</summary>
public interface Watch : IGoCloser
{
}

public static partial class FsWatchUtil
{
    internal static readonly Exception errNilCallback = GoErrors.New("fswatch: callback must not be nil");

    /// <summary>errRootPath is returned by WatchFile when the supplied path is a filesystem root with no parent directory to watch.</summary>
    internal static readonly Exception errRootPath = GoErrors.New("fswatch: cannot watch a root path");

    /// <summary>errNotAbsolute is returned by WatchDirectory and WatchFile when the supplied path is not absolute.</summary>
    internal static readonly Exception errNotAbsolute = GoErrors.New("fswatch: path must be absolute");

    /// <summary>errNetworkPath is returned by WatchDirectory and WatchFile when the supplied path may refer to a network location.</summary>
    internal static readonly Exception errNetworkPath = GoErrors.New("fswatch: network paths are not supported");

    /// <summary>
    /// ErrOverflow indicates that the kernel event queue overflowed and some filesystem changes were missed. The watch
    /// remains active; further events will continue to be delivered. Callers should treat this as a signal to rescan
    /// the watched directory.
    /// </summary>
    public static readonly Exception ErrOverflow = GoErrors.New("fswatch: event overflow; some changes were missed");

    /// <summary>
    /// ErrWatchTerminated indicates that the watch was terminated due to an unrecoverable error (e.g. the watched
    /// directory was deleted or the watch descriptor was revoked). No further events will be delivered. Call Close to
    /// release remaining state.
    /// </summary>
    public static readonly Exception ErrWatchTerminated = GoErrors.New("fswatch: watch terminated");

    /// <summary>ErrUnavailable indicates that a requested watcher is not available on the current platform.</summary>
    public static readonly Exception ErrUnavailable = GoErrors.New("fswatch: watcher not available on this platform");

    /// <summary>
    /// ErrFilesystemUnsupported indicates that the active watcher backend cannot operate on the target filesystem, even
    /// though the backend is available on the current platform.
    /// </summary>
    public static readonly Exception ErrFilesystemUnsupported = GoErrors.New("fswatch: watcher backend unsupported on this filesystem");

    /// <summary>
    /// WithIgnore returns a WatchOption that filters events before delivery. If the function returns true for a path,
    /// events for that path are silently dropped. The filtering is per-subscriber.
    /// </summary>
    public static WatchOption WithIgnore(Func<string, bool> fn) => new ignoreOption(fn);

    /// <summary>
    /// WithRecursive returns a WatchOption that enables recursive watching of the entire directory tree. Without this
    /// option, WatchDirectory watches only direct children of dir.
    /// </summary>
    public static WatchOption WithRecursive() => new recursiveOption();
}
