// Ported from TypeScript v7.1.2: tsc/internal/vfs/cachedvfs/cachedvfs.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Threading;
using TsSharp.Collections;
using TsSharp.TsPath;

namespace TsSharp.Vfs.CachedVfs;

/// <summary>Go: <c>cachedvfs.FS</c> — caches existence checks, directory listings, realpaths and stats (not file
/// contents) of the wrapped FS while enabled.</summary>
public sealed class CachedFS : IFS
{
    private readonly IFS _fs;
    private int _enabled; // Go: atomic.Bool

    private readonly SyncMap<RootedDirectoryPath, bool> _directoryExistsCache = new();
    private readonly SyncMap<RootedFilePath, bool> _fileExistsCache = new();
    private readonly SyncMap<RootedDirectoryPath, Entries> _getAccessibleEntriesCache = new();
    private readonly SyncMap<RootedPath, RootedPath> _realpathCache = new();
    private readonly SyncMap<RootedPath, IFileInfo?> _statCache = new();

    private CachedFS(IFS fs) => _fs = fs;

    /// <summary>Go: <c>cachedvfs.From</c>.</summary>
    public static CachedFS From(IFS fs)
    {
        var fsys = new CachedFS(fs);
        Volatile.Write(ref fsys._enabled, 1);
        return fsys;
    }

    private bool Enabled => Volatile.Read(ref _enabled) != 0;

    public void DisableAndClearCache()
    {
        if (Interlocked.CompareExchange(ref _enabled, 0, 1) == 1) ClearCache();
    }

    public void Enable() => Volatile.Write(ref _enabled, 1);

    public void ClearCache()
    {
        _directoryExistsCache.Clear();
        _fileExistsCache.Clear();
        _getAccessibleEntriesCache.Clear();
        _realpathCache.Clear();
        _statCache.Clear();
    }

    public bool DirectoryExists(RootedDirectoryPath path)
    {
        if (Enabled && _directoryExistsCache.TryLoad(path, out bool cached)) return cached;
        bool ret = _fs.DirectoryExists(path);
        if (Enabled) _directoryExistsCache.Store(path, ret);
        return ret;
    }

    public bool FileExists(RootedFilePath path)
    {
        if (Enabled && _fileExistsCache.TryLoad(path, out bool cached)) return cached;
        bool ret = _fs.FileExists(path);
        if (Enabled) _fileExistsCache.Store(path, ret);
        return ret;
    }

    public Entries GetAccessibleEntries(RootedDirectoryPath path)
    {
        if (Enabled && _getAccessibleEntriesCache.TryLoad(path, out Entries cached)) return cached;
        Entries ret = _fs.GetAccessibleEntries(path);
        if (Enabled) _getAccessibleEntriesCache.Store(path, ret);
        return ret;
    }

    public (string contents, bool ok) ReadFile(RootedFilePath path) => _fs.ReadFile(path);

    public RootedPath Realpath(RootedPath path)
    {
        if (Enabled && _realpathCache.TryLoad(path, out RootedPath cached)) return cached;
        RootedPath ret = _fs.Realpath(path);
        if (Enabled) _realpathCache.Store(path, ret);
        return ret;
    }

    public Exception? Remove(RootedPath path) => _fs.Remove(path);

    public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => _fs.Chtimes(path, aTime, mTime);

    public IFileInfo? Stat(RootedPath path)
    {
        if (Enabled && _statCache.TryLoad(path, out IFileInfo? cached)) return cached;
        IFileInfo? ret = _fs.Stat(path);
        if (Enabled) _statCache.Store(path, ret);
        return ret;
    }

    public CaseSensitivity CaseSensitivity() => _fs.CaseSensitivity();

    public Exception? WriteFile(RootedFilePath path, string data) => _fs.WriteFile(path, data);

    public Exception? AppendFile(RootedFilePath path, string data) => _fs.AppendFile(path, data);
}
