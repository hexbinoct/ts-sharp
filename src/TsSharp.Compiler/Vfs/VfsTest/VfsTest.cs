// Ported from TypeScript v7.1.2: tsc/internal/vfs/vfstest/vfstest.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using TsSharp.Core;
using TsSharp.TsPath;
using TsSharp.Vfs.IoVfs;

namespace TsSharp.Vfs.VfsTest;

/// <summary>Go: <c>vfstest.Clock</c>.</summary>
public interface IClock
{
    DateTime Now();

    TimeSpan SinceStart();
}

/// <summary>Go: <c>vfstest.clockImpl</c>.</summary>
internal sealed class ClockImpl : IClock
{
    private readonly long _start = Stopwatch.GetTimestamp();

    public DateTime Now() => DateTime.UtcNow;

    public TimeSpan SinceStart() => Stopwatch.GetElapsedTime(_start);
}

/// <summary>
/// Go: <c>vfstest.MapFS</c> — the in-memory file system used by tests and the baseline harness. Keys of the
/// underlying <see cref="FsTestMapFS"/> are canonical paths (case-folded when case-insensitive) without the leading
/// "/" of POSIX paths; each entry's <c>Sys</c> records its real (original-case) path.
/// </summary>
public sealed class MapFS : IRealpathFS, IWritableFS
{
    // Go: mu sync.RWMutex protects m. A single lock is sufficient as we only use fstest.MapFS's Open method.
    private readonly ReaderWriterLockSlim _mu = new(LockRecursionPolicy.NoRecursion);

    // keys in m are canonical paths
    private readonly FsTestMapFS _m;

    private readonly CaseSensitivity _caseSensitivity;

    private Dictionary<string, string>? _symlinks;

    private readonly IClock _clock;

    private const FileMode Umask = (FileMode)0x12; // 0o022

    private MapFS(int capacity, CaseSensitivity caseSensitivity, IClock clock)
    {
        _m = new FsTestMapFS(capacity);
        _caseSensitivity = caseSensitivity;
        _clock = clock;
    }

    /// <summary>Go: <c>vfstest.sys</c>.</summary>
    private sealed class SysInfo(object? original, string realpath)
    {
        public object? Original => original;

        public string Realpath => realpath;
    }

    internal static MapFS ConvertMapFS(FsTestMapFS input, CaseSensitivity caseSensitivity, IClock? clock)
    {
        clock ??= new ClockImpl();
        var m = new MapFS(input.Count, caseSensitivity, clock);

        // Verify that the input is well-formed.
        var canonicalPaths = new Dictionary<string, string>(input.Count);
        foreach (string path in input.Files.Keys)
        {
            string canonical = m.GetCanonicalPath(path);
            if (canonicalPaths.TryGetValue(canonical, out string? other))
            {
                // Ensure consistent panic messages
                (string a, string b) = StringUtil.CompareCodePoints(path, other) <= 0 ? (path, other) : (other, path);
                throw new InvalidOperationException($"duplicate path: \"{a}\" and \"{b}\" have the same canonical path");
            }
            canonicalPaths[canonical] = path;
        }

        // Sort the input by depth and path so we ensure parent dirs are created
        // before their children, if explicitly specified by the input.
        string[] inputKeys = [.. input.Files.Keys];
        GoSort.SortFunc<string>(inputKeys, ComparePathsByParts);

        foreach (string p in inputKeys)
        {
            MapFile file = input.Files[p];

            // Create all missing intermediate directories so we can attach the realpath to each of them.
            // fstest.MapFS doesn't require this as it synthesizes directories on the fly, but it's a lot
            // harder to reapply a realpath onto those when we're deep in some FileInfo method.
            string dir = DirName(p);
            if (dir.Length != 0)
            {
                Exception? err = m.MkdirAllInternal(dir, (FileMode)0x1FF);
                if (err is not null)
                {
                    throw new InvalidOperationException($"failed to create intermediate directories for \"{p}\": {err.Message}");
                }
            }
            m.SetEntry(p, m.GetCanonicalPath(p), file.Clone());
        }

        return m;
    }

    /// <summary>Go: <c>comparePathsByParts</c>.</summary>
    internal static int ComparePathsByParts(string a, string b)
    {
        ReadOnlySpan<char> sa = a, sb = b;
        while (true)
        {
            int ai = sa.IndexOf('/');
            int bi = sb.IndexOf('/');
            if (ai < 0 || bi < 0) return StringUtil.CompareCodePoints(sa, sb);
            int r = StringUtil.CompareCodePoints(sa[..ai], sb[..bi]);
            if (r != 0) return r;
            sa = sa[(ai + 1)..];
            sb = sb[(bi + 1)..];
        }
    }

    private string GetCanonicalPath(string p) => _caseSensitivity.Canonicalize(p);

    private (IGoFile? file, Exception? err) OpenInternal(string p) => _m.Open(p);

    private Exception? RemoveInternal(string path)
    {
        string canonical = GetCanonicalPath(path);
        MapFile? fileInfo = _m[canonical];
        if (fileInfo is null)
        {
            // file does not exist
            return null;
        }
        _m.Files.Remove(canonical);
        _symlinks?.Remove(canonical);

        if (fileInfo.Mode.IsDir())
        {
            string prefix = canonical + "/";
            var toDelete = new List<string>();
            foreach (string p in _m.Files.Keys)
            {
                if (p.StartsWith(prefix, StringComparison.Ordinal)) toDelete.Add(p);
            }
            foreach (string p in toDelete)
            {
                _m.Files.Remove(p);
                _symlinks?.Remove(p);
            }
        }
        return null;
    }

    /// <summary>Go: <c>vfstest.Symlink</c> — a map entry that is a symbolic link to <paramref name="target"/>.</summary>
    public static MapFile Symlink(string target) => new() { Data = Encoding.UTF8.GetBytes(target), Mode = FileMode.ModeSymlink };

    private (MapFile? file, string path, Exception? err) GetFollowingSymlinks(string p) => GetFollowingSymlinksWorker(p, "", "");

    /// <summary>Go: <c>brokenSymlinkError</c>.</summary>
    private sealed class BrokenSymlinkError(string from, string to) : Exception($"broken symlink \"{from}\" -> \"{to}\"");

    private static bool IsBrokenSymlinkError(Exception? err)
    {
        for (Exception? e = err; e is not null; e = e.InnerException)
        {
            if (e is BrokenSymlinkError) return true;
        }
        return false;
    }

    private (MapFile? file, string path, Exception? err) GetFollowingSymlinksWorker(string p, string symlinkFrom, string symlinkTo)
    {
        MapFile? file = _m[p];
        if (file is not null && (file.Mode & FileMode.ModeSymlink) == 0) return (file, p, null);

        if (_symlinks is not null)
        {
            if (_symlinks.TryGetValue(p, out string? target)) return GetFollowingSymlinksWorker(target, p, target);

            // This could be a path underneath a symlinked directory.
            // DIVERGENCE: Go ranges over the symlink map in random order, so with nested symlinks the prefix that wins
            // is nondeterministic; we take the first in insertion order.
            foreach ((string other, string otherTarget) in _symlinks)
            {
                if (other.Length < p.Length && p[other.Length] == '/' && p.StartsWith(other, StringComparison.Ordinal))
                {
                    return GetFollowingSymlinksWorker(otherTarget + p[other.Length..], other, otherTarget);
                }
            }
        }

        Exception err = GoFsUtil.ErrNotExist;
        if (symlinkFrom.Length != 0) err = new BrokenSymlinkError(symlinkFrom, symlinkTo);
        return (null, p, err);
    }

    private void Set(string p, MapFile file) => _m[p] = file;

    private void SetEntry(string realpath, string canonical, MapFile file)
    {
        if (realpath.Length == 0 || canonical.Length == 0) throw new InvalidOperationException("empty path");

        file.Sys = new SysInfo(file.Sys, realpath);
        Set(canonical, file);

        if ((file.Mode & FileMode.ModeSymlink) != 0)
        {
            _symlinks ??= [];
            _symlinks[canonical] = GetCanonicalPath(Encoding.UTF8.GetString(file.Data));
        }
    }

    private static (string before, string after) SplitPath(string s, int offset)
    {
        int idx = s.AsSpan(offset).IndexOf('/');
        if (idx < 0) return (s, "");
        return (s[..(idx + offset)], s[(idx + 1 + offset)..]);
    }

    private static string DirName(string p)
    {
        (string dir, _) = GoPath.Split(p);
        return dir.EndsWith('/') ? dir[..^1] : dir;
    }

    private static string BaseName(string p)
    {
        (_, string file) = GoPath.Split(p);
        return file;
    }

    private Exception? MkdirAllInternal(string p, FileMode perm)
    {
        if (p.Length == 0) throw new InvalidOperationException("empty path");

        // Fast path; already exists.
        (MapFile? existing, _, Exception? existingErr) = GetFollowingSymlinks(GetCanonicalPath(p));
        if (existingErr is null)
        {
            if (!existing!.Mode.IsDir()) return GoFsUtil.NewError($"mkdir \"{p}\": path exists but is not a directory");
            return null;
        }

        var toCreate = new List<string>();
        int offset = 0;
        while (true)
        {
            (string dir, string rest) = SplitPath(p, offset);
            string canonical = GetCanonicalPath(dir);
            (MapFile? other, string otherPath, Exception? err) = GetFollowingSymlinks(canonical);
            if (err is not null)
            {
                if (!GoFsUtil.ErrorIs(err, GoFsUtil.ErrNotExist)) return err;
                toCreate.Add(dir);
            }
            else
            {
                if (!other!.Mode.IsDir()) return GoFsUtil.NewError($"mkdir \"{otherPath}\": path exists but is not a directory");
                if (canonical != otherPath)
                {
                    // We have a symlinked parent, reset and start again.
                    p = ((SysInfo)other.Sys!).Realpath + "/" + rest;
                    toCreate.Clear();
                    offset = 0;
                    continue;
                }
            }
            if (rest.Length == 0) break;
            offset = dir.Length + 1;
        }

        foreach (string dir in toCreate)
        {
            SetEntry(dir, GetCanonicalPath(dir), new MapFile
            {
                Mode = FileMode.ModeDir | (perm & ~Umask),
                ModTime = _clock.Now(),
            });
        }

        return null;
    }

    /// <summary>Go: <c>vfstest.fileInfo</c>.</summary>
    private sealed class FileInfo(IFileInfo inner, object? sys, string realpath) : IFileInfo
    {
        public string Name => BaseName(realpath);

        public long Size => inner.Size;

        public FileMode Mode => inner.Mode;

        public DateTime ModTime => inner.ModTime;

        public bool IsDir => inner.IsDir;

        public object? Sys => sys;

        internal string Realpath => realpath;
    }

    /// <summary>Go: <c>vfstest.file</c>.</summary>
    private sealed class File(IGoFile inner, FileInfo fileInfo) : IGoFile
    {
        public (IFileInfo? info, Exception? err) Stat() => (fileInfo, null);

        public (T value, Exception? err) ReadAll<T>(ReadOnlySpanFunc<byte, T> consume) => inner.ReadAll(consume);
    }

    /// <summary>Go: <c>vfstest.readDirFile</c>.</summary>
    private sealed class ReadDirFile(IReadDirFile inner, FileInfo fileInfo) : IReadDirFile
    {
        public (IFileInfo? info, Exception? err) Stat() => (fileInfo, null);

        public (T value, Exception? err) ReadAll<T>(ReadOnlySpanFunc<byte, T> consume) => inner.ReadAll(consume);

        public (IDirEntry[]? entries, Exception? err) ReadDir(int count)
        {
            (IDirEntry[]? list, Exception? err) = inner.ReadDir(count);
            if (err is not null) return (null, err);

            var entries = new IDirEntry[list!.Length];
            for (int i = 0; i < list.Length; i++)
            {
                IFileInfo info = Must(list[i].Info());
                FileInfo? newInfo = ConvertInfo(info);
                if (newInfo is null) throw new InvalidOperationException($"unexpected synthesized dir: \"{info.Name}\"");
                entries[i] = GoFsUtil.FileInfoToDirEntry(newInfo)!;
            }
            return (entries, null);
        }
    }

    /// <summary>Go: <c>MapFS.Open</c>.</summary>
    public (IGoFile? file, Exception? err) Open(string name)
    {
        _mu.EnterReadLock();
        try
        {
            (_, string cp, _) = GetFollowingSymlinks(GetCanonicalPath(name));
            (IGoFile? f, Exception? err) = OpenInternal(cp);
            if (err is not null) return (null, err);

            IFileInfo info = Must(f!.Stat());

            FileInfo? newInfo = ConvertInfo(info);
            if (newInfo is null)
            {
                // This is a synthesized dir.
                if (name != ".") throw new InvalidOperationException($"unexpected synthesized dir: \"{name}\"");
                return (new ReadDirFile((IReadDirFile)f, new FileInfo(info, info.Sys, ".")), null);
            }

            if (f is IReadDirFile rdf) return (new ReadDirFile(rdf, newInfo), null);
            return (new File(f, newInfo), null);
        }
        finally
        {
            _mu.ExitReadLock();
        }
    }

    /// <summary>Go: <c>MapFS.Realpath</c>.</summary>
    public (string realpath, Exception? err) Realpath(string name)
    {
        _mu.EnterReadLock();
        try
        {
            (MapFile? file, _, Exception? err) = GetFollowingSymlinks(GetCanonicalPath(name));
            if (err is not null) return ("", err);
            return (((SysInfo)file!.Sys!).Realpath, null);
        }
        finally
        {
            _mu.ExitReadLock();
        }
    }

    private static FileInfo? ConvertInfo(IFileInfo info)
    {
        if (info.Sys is not SysInfo sys) return null;
        return new FileInfo(info, sys.Original, sys.Realpath);
    }

    public Exception? MkdirAll(string path, FileMode perm)
    {
        _mu.EnterWriteLock();
        try
        {
            return MkdirAllInternal(path, perm);
        }
        finally
        {
            _mu.ExitWriteLock();
        }
    }

    public void AddSymlink(string path, string target)
    {
        _mu.EnterWriteLock();
        try
        {
            string canonical = GetCanonicalPath(path);
            SetEntry(path, canonical, new MapFile { Data = Encoding.UTF8.GetBytes(target), Mode = FileMode.ModeSymlink });
        }
        finally
        {
            _mu.ExitWriteLock();
        }
    }

    public Exception? WriteFile(string path, string data, FileMode perm)
    {
        _mu.EnterWriteLock();
        try
        {
            string parent = DirName(path);
            if (parent.Length != 0)
            {
                string canonical = GetCanonicalPath(parent);
                (MapFile? parentFile, _, Exception? err) = GetFollowingSymlinks(canonical);
                if (err is not null) return new GoError($"write \"{path}\": {err.Message}", err);
                if (!parentFile!.Mode.IsDir()) return GoFsUtil.NewError($"write \"{path}\": parent path exists but is not a directory");
            }

            (MapFile? file, string cp, Exception? fileErr) = GetFollowingSymlinks(GetCanonicalPath(path));
            if (fileErr is not null)
            {
                // No other errors are possible.
                if (!GoFsUtil.ErrorIs(fileErr, GoFsUtil.ErrNotExist) && !IsBrokenSymlinkError(fileErr)) throw fileErr;
            }
            else if (!file!.Mode.IsRegular())
            {
                return GoFsUtil.NewError($"write \"{path}\": path exists but is not a regular file");
            }

            SetEntry(path, cp, new MapFile
            {
                Data = Encoding.UTF8.GetBytes(data),
                ModTime = _clock.Now(),
                Mode = perm & ~Umask,
            });
            return null;
        }
        finally
        {
            _mu.ExitWriteLock();
        }
    }

    public Exception? AppendFile(string path, string data, FileMode perm)
    {
        _mu.EnterWriteLock();
        try
        {
            string parent = DirName(path);
            if (parent.Length != 0)
            {
                string canonical = GetCanonicalPath(parent);
                (MapFile? parentFile, _, Exception? err) = GetFollowingSymlinks(canonical);
                if (err is not null) return new GoError($"append \"{path}\": {err.Message}", err);
                if (!parentFile!.Mode.IsDir()) return GoFsUtil.NewError($"append \"{path}\": parent path exists but is not a directory");
            }

            byte[] existing = [];
            FileMode existingMode = FileMode.None;
            (MapFile? file, string cp, Exception? fileErr) = GetFollowingSymlinks(GetCanonicalPath(path));
            if (fileErr is not null)
            {
                // No other errors are possible.
                if (!GoFsUtil.ErrorIs(fileErr, GoFsUtil.ErrNotExist) && !IsBrokenSymlinkError(fileErr)) throw fileErr;
            }
            else
            {
                if (!file!.Mode.IsRegular()) return GoFsUtil.NewError($"append \"{path}\": path exists but is not a regular file");
                existing = file.Data;
                existingMode = file.Mode;
            }

            int extra = Encoding.UTF8.GetByteCount(data);
            byte[] combined = new byte[existing.Length + extra];
            existing.CopyTo(combined, 0);
            Encoding.UTF8.GetBytes(data, combined.AsSpan(existing.Length));

            FileMode mode = existingMode;
            if (mode == FileMode.None) mode = perm & ~Umask;

            SetEntry(path, cp, new MapFile
            {
                Data = combined,
                ModTime = _clock.Now(),
                Mode = mode,
            });
            return null;
        }
        finally
        {
            _mu.ExitWriteLock();
        }
    }

    public Exception? Remove(string path)
    {
        _mu.EnterWriteLock();
        try
        {
            return RemoveInternal(path);
        }
        finally
        {
            _mu.ExitWriteLock();
        }
    }

    public Exception? Chtimes(string path, DateTime aTime, DateTime mTime)
    {
        _mu.EnterWriteLock();
        try
        {
            string canonical = GetCanonicalPath(path);
            MapFile? fileInfo = _m[canonical];
            if (fileInfo is null)
            {
                // file does not exist
                return GoFsUtil.ErrNotExist;
            }
            fileInfo.ModTime = mTime;
            return null;
        }
        finally
        {
            _mu.ExitWriteLock();
        }
    }

    public (string target, bool ok) GetTargetOfSymlink(string path)
    {
        if (path.StartsWith('/')) path = path[1..];
        _mu.EnterReadLock();
        try
        {
            string canonical = GetCanonicalPath(path);
            MapFile? fileInfo = _m[canonical];
            if (fileInfo is not null && (fileInfo.Mode & FileMode.ModeSymlink) != 0)
            {
                return ("/" + Encoding.UTF8.GetString(fileInfo.Data), true);
            }
            return ("", false);
        }
        finally
        {
            _mu.ExitReadLock();
        }
    }

    public DateTime GetModTime(string path)
    {
        if (path.StartsWith('/')) path = path[1..];
        _mu.EnterReadLock();
        try
        {
            MapFile? fileInfo = _m[GetCanonicalPath(path)];
            return fileInfo?.ModTime ?? DateTime.MinValue;
        }
        finally
        {
            _mu.ExitReadLock();
        }
    }

    /// <summary>Go: <c>MapFS.Entries</c> — every entry with its real path (POSIX paths get their leading "/"
    /// back), ordered by <see cref="ComparePathsByParts"/>. Go yields lazily under the read lock; this returns a
    /// snapshot.</summary>
    public List<(string path, MapFile file)> Entries()
    {
        _mu.EnterReadLock();
        try
        {
            string[] inputKeys = [.. _m.Files.Keys];
            GoSort.SortFunc<string>(inputKeys, ComparePathsByParts);
            var result = new List<(string, MapFile)>(inputKeys.Length);
            foreach (string p in inputKeys)
            {
                MapFile file = _m.Files[p];
                string path = ((SysInfo)file.Sys!).Realpath;
                if (!TsPathUtil.PathIsAbsolute(path)) path = "/" + path;
                result.Add((path, file));
            }
            return result;
        }
        finally
        {
            _mu.ExitReadLock();
        }
    }

    public MapFile? GetFileInfo(string path)
    {
        if (path.StartsWith('/')) path = path[1..];
        _mu.EnterReadLock();
        try
        {
            return _m[GetCanonicalPath(path)];
        }
        finally
        {
            _mu.ExitReadLock();
        }
    }

    private static T Must<T>((T? value, Exception? err) result) where T : class
    {
        if (result.err is not null) throw result.err;
        return result.value!;
    }
}

public static class VfsTestUtil
{
    /// <summary>
    /// Go: <c>vfstest.FromMap</c>. Creates a new <see cref="IFS"/> from a map of paths to file contents, which may
    /// be <see cref="string"/>s, <see cref="byte"/> arrays, or <see cref="MapFile"/>s (see <see cref="MapFS.Symlink"/>).
    /// The paths must be normalized absolute paths according to tspath, without trailing directory separators, and
    /// must be all POSIX-style or all Windows-style, but not both.
    /// </summary>
    public static IFsWithSys FromMap<TFile>(IEnumerable<KeyValuePair<string, TFile>>? m, CaseSensitivity caseSensitivity) =>
        FromMapWithClock(m, caseSensitivity, new ClockImpl());

    /// <summary>Go: <c>vfstest.FromMapWithClock</c>.</summary>
    public static IFsWithSys FromMapWithClock<TFile>(IEnumerable<KeyValuePair<string, TFile>>? m, CaseSensitivity caseSensitivity, IClock clock)
    {
        bool posix = false;
        bool windows = false;

        void CheckPath(string p)
        {
            if (!TsPathUtil.IsRootedDiskPath(p)) throw new InvalidOperationException($"non-rooted path \"{p}\"");

            string normal = TsPathUtil.RemoveTrailingDirectorySeparator(TsPathUtil.NormalizePath(p));
            if (normal != p) throw new InvalidOperationException($"non-normalized path \"{p}\"");

            if (p.StartsWith('/')) posix = true;
            else windows = true;
        }

        var input = new Dictionary<string, TFile>();
        // Go: ranging over a nil map does nothing.
        foreach (KeyValuePair<string, TFile> kv in m ?? []) input[kv.Key] = kv.Value;

        var mfs = new FsTestMapFS(input.Count);
        // Sorted creation to ensure times are always guaranteed to be in order.
        string[] keys = [.. input.Keys];
        GoSort.SortFunc<string>(keys, MapFS.ComparePathsByParts);
        foreach (string key in keys)
        {
            string p = key;
            TFile f = input[p];
            CheckPath(p);

            MapFile file = f switch
            {
                string s => new MapFile { Data = Encoding.UTF8.GetBytes(s), ModTime = clock.Now() },
                byte[] b => new MapFile { Data = b, ModTime = clock.Now() },
                MapFile mf => CloneWithTime(mf, clock.Now()),
                _ => throw new InvalidOperationException($"invalid file type {f?.GetType().Name ?? "null"}"),
            };

            if ((file.Mode & FileMode.ModeSymlink) != 0)
            {
                string target = Encoding.UTF8.GetString(file.Data);
                CheckPath(target);

                if (target.StartsWith('/')) target = target[1..];
                MapFile fileCopy = file.Clone();
                fileCopy.Data = Encoding.UTF8.GetBytes(target);
                file = fileCopy;
            }

            if (p.StartsWith('/')) p = p[1..];
            mfs[p] = file;
        }

        if (posix && windows) throw new InvalidOperationException("mixed posix and windows paths");

        return IoVfsUtil.From(MapFS.ConvertMapFS(mfs, caseSensitivity, clock), caseSensitivity);
    }

    private static MapFile CloneWithTime(MapFile f, DateTime now)
    {
        MapFile copy = f.Clone();
        copy.ModTime = now;
        return copy;
    }
}
