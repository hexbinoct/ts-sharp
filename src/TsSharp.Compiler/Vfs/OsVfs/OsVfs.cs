// Ported from TypeScript v7.1.2: tsc/internal/vfs/osvfs/os.go, ospath.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using Microsoft.Win32.SafeHandles;
using TsSharp.Core;
using TsSharp.NativePath;
using TsSharp.TsPath;
using TsSharp.Vfs.Internal;
using IO = System.IO;

namespace TsSharp.Vfs.OsVfs;

public static class OsVfsUtil
{
    // Semaphore for operations that are effectively blocking syscalls.
    private static readonly LimitedSemaphore BlockingOpSema = CoreUtil.NewLimitedSemaphore(128);

    // Semaphore for file reads.
    private static readonly LimitedSemaphore ReadSema = CoreUtil.NewLimitedSemaphore(128);

    // Semaphore for file writes.
    private static readonly LimitedSemaphore WriteSema = CoreUtil.NewLimitedSemaphore(32);

    // We do this right at startup to minimize the chance that executable gets moved or deleted.
    private static readonly CaseSensitivity FileSystemCaseSensitivity = ComputeFileSystemCaseSensitivity();

    private static readonly IFS OsVFS = new OsFS(new Common
    {
        RootFor = static root => new DirFS(root),
        IsReparsePoint = IsReparsePoint,
    });

    /// <summary>Go: <c>osvfs.FS</c> — the OS file system.</summary>
    public static IFS FS() => OsVFS;

    private static CaseSensitivity ComputeFileSystemCaseSensitivity()
    {
        // win32/win64 are case insensitive platforms
        if (OperatingSystem.IsWindows()) return CaseSensitivity.CaseInsensitive;

        if (OperatingSystem.IsBrowser() || OperatingSystem.IsWasi())
        {
            // !!! Who knows; this depends on the host implementation.
            return CaseSensitivity.CaseSensitive;
        }

        // As a proxy for case-insensitivity, we check if the current executable exists under a different case.
        // This is not entirely correct, since different OSs can have differing case sensitivity in different paths,
        // but this is largely good enough for our purposes (and what sys.ts used to do with __filename).
        string? exe = Environment.ProcessPath;
        if (exe is null) throw new InvalidOperationException("vfs: failed to get executable path");

        // If the current executable exists under a different case, we must be case-insensitive.
        string swapped = SwapCase(exe);
        return IO.File.Exists(swapped) || IO.Directory.Exists(swapped) ? CaseSensitivity.CaseInsensitive : CaseSensitivity.CaseSensitive;
    }

    /// <summary>Go: <c>swapCase</c> — convert all lowercase chars to uppercase, and vice-versa.</summary>
    internal static string SwapCase(string str)
    {
        var sb = new StringBuilder(str.Length);
        foreach (Rune r in str.EnumerateRunes())
        {
            Rune upper = Rune.ToUpperInvariant(r);
            sb.Append(upper == r ? Rune.ToLowerInvariant(r).ToString() : upper.ToString());
        }
        return sb.ToString();
    }

    /// <summary>errNetworkPath is returned when writing to a path that refers to a network location. Such paths are
    /// never accessed; see <see cref="NativePathUtil.IsNetworkPath"/>.</summary>
    private static readonly Exception ErrNetworkPath = GoFsUtil.NewError("network paths are not supported");

    private static RootedPath OsFSRealpath(RootedPath path)
    {
        RootedPath orig = path;
        if (NativePathUtil.IsNetworkPath(orig.AsString())) return orig;
        string nativePath = FromSlash(path.AsString());
        (nativePath, Exception? err) = NativePathUtil.Realpath(nativePath);
        if (err is not null) return orig;
        try
        {
            nativePath = IO.Path.GetFullPath(nativePath);
        }
        catch (Exception)
        {
            return orig;
        }
        // A local path may resolve to a network location, e.g. through a mapped
        // network drive. Keep the original path so later accesses stay on it.
        if (NativePathUtil.IsNetworkPath(nativePath)) return orig;
        return TsPathUtil.RootedPathFromAbsolute(FromOSPath(nativePath, orig.AsString()));
    }

    /// <summary>Go: <c>filepath.FromSlash</c>.</summary>
    private static string FromSlash(string path) => OperatingSystem.IsWindows() ? path.Replace('/', '\\') : path;

    /// <summary>Go: <c>fromOSPath</c> (ospath.go, non-wasip1).</summary>
    private static string FromOSPath(string path, string original)
    {
        _ = original;
        return path;
    }

    private static bool IsReparsePoint(string path)
    {
        if (NativePathUtil.IsNetworkPath(path)) return false;
        return NativePathUtil.IsSymlinkOrReparsePoint(FromSlash(path));
    }

    /// <summary>Go: <c>osvfs.GetGlobalTypingsCacheLocation</c>.</summary>
    public static RootedDirectoryPath GetGlobalTypingsCacheLocation()
    {
        string? cacheDir = UserCacheDir();
        if (cacheDir is null) return default;
        (RootedPath cachePath, bool ok) = TsPathUtil.TryRootedPathFromAbsolute(cacheDir);
        if (!ok) return default;

        string subdir = OperatingSystem.IsWindows() ? "Microsoft/TypeScript" : "typescript";
        return TsPathUtil.RootedDirectoryPathFromPath(cachePath).ResolveDirectory(subdir).ResolveDirectory(CoreUtil.VersionMajorMinor());
    }

    /// <summary>Go: <c>os.UserCacheDir</c>.</summary>
    private static string? UserCacheDir()
    {
        string? dir;
        if (OperatingSystem.IsWindows())
        {
            dir = Environment.GetEnvironmentVariable("LocalAppData");
            return string.IsNullOrEmpty(dir) ? null : dir;
        }
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS())
        {
            dir = Environment.GetEnvironmentVariable("HOME");
            return string.IsNullOrEmpty(dir) ? null : dir + "/Library/Caches";
        }
        dir = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (string.IsNullOrEmpty(dir))
        {
            dir = Environment.GetEnvironmentVariable("HOME");
            if (string.IsNullOrEmpty(dir)) return null;
            dir += "/.cache";
        }
        else if (!IO.Path.IsPathRooted(dir))
        {
            return null;
        }
        return dir;
    }

    /// <summary>Go: <c>osvfs.osFS</c>.</summary>
    private sealed class OsFS(Common common) : IFS
    {
        public CaseSensitivity CaseSensitivity() => FileSystemCaseSensitivity;

        public (string contents, bool ok) ReadFile(RootedFilePath path)
        {
            if (NativePathUtil.IsNetworkPath(path.AsString())) return ("", false);
            Action release = ReadSema.Acquire();
            try
            {
                return common.ReadFile(path);
            }
            finally
            {
                release();
            }
        }

        public bool DirectoryExists(RootedDirectoryPath path)
        {
            if (NativePathUtil.IsNetworkPath(path.AsString())) return false;
            Action release = BlockingOpSema.Acquire();
            try
            {
                return common.DirectoryExists(path);
            }
            finally
            {
                release();
            }
        }

        public bool FileExists(RootedFilePath path)
        {
            if (NativePathUtil.IsNetworkPath(path.AsString())) return false;
            Action release = BlockingOpSema.Acquire();
            try
            {
                return common.FileExists(path);
            }
            finally
            {
                release();
            }
        }

        public Entries GetAccessibleEntries(RootedDirectoryPath path)
        {
            if (NativePathUtil.IsNetworkPath(path.AsString())) return default;
            Action release = BlockingOpSema.Acquire();
            try
            {
                return common.GetAccessibleEntries(path);
            }
            finally
            {
                release();
            }
        }

        public IFileInfo? Stat(RootedPath path)
        {
            if (NativePathUtil.IsNetworkPath(path.AsString())) return null;
            Action release = BlockingOpSema.Acquire();
            try
            {
                return common.Stat(path);
            }
            finally
            {
                release();
            }
        }

        public RootedPath Realpath(RootedPath path)
        {
            Action release = BlockingOpSema.Acquire();
            try
            {
                return OsFSRealpath(path);
            }
            finally
            {
                release();
            }
        }

        /// <summary>
        /// The error of os.OpenFile or os.MkdirAll in the words of Go, since TS5033 shows them. Only on Windows, where the
        /// exceptions have the code of the system; elsewhere the words are those of .NET (KNOWN_DIFFS.md).
        /// </summary>
        private static Exception GoWriteError(string op, string path, Exception e)
        {
            const int errorPathNotFound = 3, errorAccessDenied = 5;
            if (!OperatingSystem.IsWindows() || (e.HResult & 0xFFFF0000) != 0x80070000) return e;
            int code = e.HResult & 0xFFFF;
            if (op == "open" && code == errorAccessDenied && IO.Directory.Exists(path)) return new PathError(op, path, GoFsUtil.NewError("is a directory"));
            if (op == "mkdir")
            {
                // os.MkdirAll: a file where a directory should be is ENOTDIR, which is this code on Windows.
                for (string? p = path; !string.IsNullOrEmpty(p); p = IO.Path.GetDirectoryName(p)?.Replace('\\', '/'))
                {
                    if (!IO.File.Exists(p)) continue;
                    (path, code) = (p, errorPathNotFound);
                    break;
                }
            }
            return new PathError(op, path, new IO.IOException(System.Runtime.InteropServices.Marshal.GetPInvokeErrorMessage(code), e));
        }

        private static Exception? WriteFileWithFlag(string path, string content, bool append)
        {
            Action release = WriteSema.Acquire();
            byte[]? buffer = null;
            try
            {
                using var file = new IO.FileStream(path, append ? IO.FileMode.Append : IO.FileMode.Create, IO.FileAccess.Write,
                    IO.FileShare.ReadWrite | IO.FileShare.Delete, bufferSize: 1);
                // Go: file.WriteString(content) writes the UTF-8 bytes of the string. A file-sized content is encoded
                // and written in chunks, rather than through a file-sized buffer (BufferPool); the bytes are the same.
                if (Encoding.UTF8.GetMaxByteCount(content.Length) <= BufferPool<byte>.MaxPooledLength)
                {
                    buffer = BufferPool.RentUtf8(content, out int written);
                    file.Write(buffer.AsSpan(0, written));
                    return null;
                }
                const int charsPerChunk = 16384;
                buffer = BufferPool<byte>.Rent(3 * charsPerChunk);
                ReadOnlySpan<char> rest = content;
                while (!rest.IsEmpty)
                {
                    bool last = rest.Length <= charsPerChunk;
                    Utf8.FromUtf16(last ? rest : rest[..charsPerChunk], buffer, out int read, out int written,
                        replaceInvalidSequences: true, isFinalBlock: last);
                    file.Write(buffer.AsSpan(0, written));
                    rest = rest[read..];
                }
                return null;
            }
            catch (Exception e)
            {
                return GoWriteError("open", path, e);
            }
            finally
            {
                if (buffer is not null) BufferPool<byte>.Return(buffer);
                release();
            }
        }

        private static Exception? EnsureDirectoryExists(string directoryPath)
        {
            Action release = BlockingOpSema.Acquire();
            try
            {
                IO.Directory.CreateDirectory(directoryPath);
                return null;
            }
            catch (Exception e)
            {
                return GoWriteError("mkdir", directoryPath, e);
            }
            finally
            {
                release();
            }
        }

        private static Exception? WriteFileEnsuringDir(RootedFilePath path, string content, bool append)
        {
            if (NativePathUtil.IsNetworkPath(path.AsString())) return ErrNetworkPath;
            string pathString = path.AsString();
            if (WriteFileWithFlag(pathString, content, append) is null) return null;
            Exception? err = EnsureDirectoryExists(path.Directory().AsString());
            if (err is not null) return err;
            return WriteFileWithFlag(pathString, content, append);
        }

        public Exception? WriteFile(RootedFilePath path, string data) => WriteFileEnsuringDir(path, data, append: false);

        public Exception? AppendFile(RootedFilePath path, string data) => WriteFileEnsuringDir(path, data, append: true);

        public Exception? Remove(RootedPath path)
        {
            if (NativePathUtil.IsNetworkPath(path.AsString())) return ErrNetworkPath;
            Action release = BlockingOpSema.Acquire();
            try
            {
                // todo: #701 add retry mechanism?
                return RemoveAll(path.AsString());
            }
            finally
            {
                release();
            }
        }

        /// <summary>Go: <c>os.RemoveAll</c> — removes path and any children; a missing path is not an error.</summary>
        private static Exception? RemoveAll(string path)
        {
            try
            {
                var info = new IO.FileInfo(path);
                if (info.Exists)
                {
                    if ((info.Attributes & IO.FileAttributes.ReadOnly) != 0) info.Attributes &= ~IO.FileAttributes.ReadOnly;
                    info.Delete();
                    return null;
                }
                var dir = new IO.DirectoryInfo(path);
                if (dir.Exists)
                {
                    // A symlinked directory: delete the link, not the target's contents.
                    if (dir.LinkTarget is not null) dir.Delete();
                    else dir.Delete(recursive: true);
                }
                return null;
            }
            catch (Exception e)
            {
                return e;
            }
        }

        public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime)
        {
            if (NativePathUtil.IsNetworkPath(path.AsString())) return ErrNetworkPath;
            Action release = BlockingOpSema.Acquire();
            try
            {
                string p = path.AsString();
                if (!IO.File.Exists(p) && !IO.Directory.Exists(p)) return new PathError("chtimes", p, GoFsUtil.ErrNotExist);
                // A zero time.Time value leaves the corresponding file time unchanged.
                if (aTime != DateTime.MinValue) IO.File.SetLastAccessTimeUtc(p, aTime.ToUniversalTime());
                if (mTime != DateTime.MinValue) IO.File.SetLastWriteTimeUtc(p, mTime.ToUniversalTime());
                return null;
            }
            catch (Exception e)
            {
                return e;
            }
            finally
            {
                release();
            }
        }
    }

    /// <summary>Go: <c>os.DirFS(root)</c> — an <see cref="IGoFS"/> over the OS directory tree rooted at root.</summary>
    internal sealed class DirFS(string root) : IStatFS, IReadDirFS, IReadFileFS
    {
        /// <summary>Go: <c>dirFS.join</c>.</summary>
        private (string full, Exception? err) Join(string op, string name)
        {
            if (root.Length == 0) return ("", GoFsUtil.NewError("os: DirFS with empty root"));
            if (!GoFsUtil.ValidPath(name)) return ("", new PathError(op, name, GoFsUtil.ErrInvalid));
            if (OperatingSystem.IsWindows())
            {
                // filepathlite.Localize: no backslashes, colons or NUL in elements.
                if (name.AsSpan().IndexOfAny('\\', ':', '\0') >= 0) return ("", new PathError(op, name, GoFsUtil.ErrInvalid));
                name = name.Replace('/', '\\');
            }
            char last = root[^1];
            if (last == '/' || (OperatingSystem.IsWindows() && last == '\\')) return (root + name, null);
            return (root + IO.Path.DirectorySeparatorChar + name, null);
        }

        private static Exception MapException(string op, string name, Exception e) => e switch
        {
            IO.FileNotFoundException or IO.DirectoryNotFoundException => new PathError(op, name, GoFsUtil.ErrNotExist),
            UnauthorizedAccessException => new PathError(op, name, GoFsUtil.ErrPermission),
            _ => new PathError(op, name, e),
        };

        public (IGoFile? file, Exception? err) Open(string name)
        {
            (IFileInfo? info, Exception? err) = Stat(name);
            if (err is not null) return (null, err);
            return (new OsFile(this, name, info!), null);
        }

        /// <summary>Go: <c>os.Stat</c> — follows symbolic links.</summary>
        public (IFileInfo? info, Exception? err) Stat(string name)
        {
            (string full, Exception? err) = Join("stat", name);
            if (err is not null) return (null, err);
            try
            {
                IO.FileSystemInfo? info = GetInfo(full);
                if (info is null) return (null, new PathError("stat", name, GoFsUtil.ErrNotExist));
                if ((info.Attributes & IO.FileAttributes.ReparsePoint) != 0 && info.LinkTarget is not null)
                {
                    IO.FileSystemInfo? target = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (target is null || !target.Exists) return (null, new PathError("stat", name, GoFsUtil.ErrNotExist));
                    info = target;
                }
                return (new OsFileInfo(GoBase(full), info), null);
            }
            catch (Exception e)
            {
                return (null, MapException("stat", name, e));
            }
        }

        private static IO.FileSystemInfo? GetInfo(string full)
        {
            var file = new IO.FileInfo(full);
            if (file.Exists) return file;
            var dir = new IO.DirectoryInfo(full);
            if (dir.Exists) return dir;
            return null;
        }

        /// <summary>Go: <c>filepath.Base</c>.</summary>
        private static string GoBase(string path)
        {
            ReadOnlySpan<char> p = path;
            if (p.IsEmpty) return ".";
            if (OperatingSystem.IsWindows())
            {
                int vol = TsPathUtil.GetRootLength(path);
                p = p.TrimEnd(['\\', '/']);
                if (p.Length <= vol) return IO.Path.DirectorySeparatorChar.ToString();
                int i = p.LastIndexOfAny('\\', '/');
                if (i >= 0) p = p[(i + 1)..];
            }
            else
            {
                p = p.TrimEnd('/');
                int i = p.LastIndexOf('/');
                if (i >= 0) p = p[(i + 1)..];
            }
            return p.IsEmpty ? IO.Path.DirectorySeparatorChar.ToString() : new string(p);
        }

        /// <summary>Go: <c>os.ReadDir</c> — the entries sorted by file name; entry types come from the directory
        /// listing (Lstat-like: symlinks are not followed).</summary>
        public (IDirEntry[]? entries, Exception? err) ReadDir(string name)
        {
            (string full, Exception? err) = Join("readdir", name);
            if (err is not null) return (null, err);
            try
            {
                var dir = new IO.DirectoryInfo(full);
                var list = new System.Collections.Generic.List<IDirEntry>();
                foreach (IO.FileSystemInfo info in dir.EnumerateFileSystemInfos("*", new IO.EnumerationOptions
                {
                    AttributesToSkip = 0,
                    IgnoreInaccessible = false,
                    RecurseSubdirectories = false,
                    ReturnSpecialDirectories = false,
                    MatchType = IO.MatchType.Win32,
                }))
                {
                    list.Add(new OsDirEntry(info));
                }
                IDirEntry[] entries = list.ToArray();
                GoFsUtil.SortByName(entries);
                return (entries, null);
            }
            catch (Exception e)
            {
                return (null, MapException("readdir", name, e));
            }
        }

        /// <summary>Go: <c>os.ReadFile</c>. PERF: reads into a pooled buffer and hands it to <paramref name="consume"/>
        /// as a span (Go allocates a fresh slice per file). Files over 1 MB get a fresh buffer, as in Go (BufferPool).</summary>
        public (T value, Exception? err) ReadFile<T>(string name, ReadOnlySpanFunc<byte, T> consume)
        {
            (string full, Exception? err) = Join("read", name);
            if (err is not null) return (default!, err);
            byte[]? buffer = null;
            try
            {
                using SafeFileHandle handle = IO.File.OpenHandle(full, IO.FileMode.Open, IO.FileAccess.Read,
                    IO.FileShare.ReadWrite | IO.FileShare.Delete, IO.FileOptions.SequentialScan);
                long length = IO.RandomAccess.GetLength(handle);
                if (length >= Array.MaxLength) return (default!, new PathError("read", name, GoFsUtil.NewError("file too large")));
                if (length >= BufferPool<byte>.MaxPooledLength)
                {
                    return (readLarge(handle, (int)length, consume), null);
                }
                // Like Go, read until EOF rather than trusting the size (the file may change underneath us).
                buffer = BufferPool<byte>.Rent(Math.Max((int)length + 1, 512));
                int total = 0;
                while (true)
                {
                    if (total == buffer.Length)
                    {
                        byte[] bigger = BufferPool<byte>.Rent(buffer.Length * 2);
                        buffer.AsSpan(0, total).CopyTo(bigger);
                        BufferPool<byte>.Return(buffer);
                        buffer = bigger;
                    }
                    int n = IO.RandomAccess.Read(handle, buffer.AsSpan(total), total);
                    if (n == 0) break;
                    total += n;
                }
                return (consume(buffer.AsSpan(0, total)), null);
            }
            catch (Exception e)
            {
                return (default!, MapException("read", name, e));
            }
            finally
            {
                if (buffer is not null) BufferPool<byte>.Return(buffer);
            }
        }

        /// <summary>
        /// For files over 1 MB, whose buffer would not go back to a pool: memory that the garbage collector does not know, and that the
        /// process does not keep.
        /// </summary>
        private static unsafe T readLarge<T>(SafeFileHandle handle, int length, ReadOnlySpanFunc<byte, T> consume)
        {
            long capacity = (long)length + 1;
            byte* buffer = (byte*)NativeMemory.Alloc((nuint)capacity);
            try
            {
                int total = 0;
                while (true)
                {
                    if (total == capacity) // it has grown since
                    {
                        capacity = Math.Min(capacity * 2, Array.MaxLength);
                        if (total == capacity) throw new IO.IOException("file too large");
                        buffer = (byte*)NativeMemory.Realloc(buffer, (nuint)capacity);
                    }
                    int n = IO.RandomAccess.Read(handle, new Span<byte>(buffer + total, (int)capacity - total), total);
                    if (n == 0) break;
                    total += n;
                }
                return consume(new ReadOnlySpan<byte>(buffer, total));
            }
            finally
            {
                NativeMemory.Free(buffer);
            }
        }

        /// <summary>An open OS file or directory (Go: <c>*os.File</c> from <c>dirFS.Open</c>).</summary>
        private sealed class OsFile(DirFS fsys, string name, IFileInfo info) : IReadDirFile
        {
            public (IFileInfo? info, Exception? err) Stat() => (info, null);

            public (T value, Exception? err) ReadAll<T>(ReadOnlySpanFunc<byte, T> consume) => fsys.ReadFile(name, consume);

            public (IDirEntry[]? entries, Exception? err) ReadDir(int count) => fsys.ReadDir(name);
        }
    }

    /// <summary>Go: <c>os.fileStat</c> (as returned by os.Stat).</summary>
    private sealed class OsFileInfo(string name, IO.FileSystemInfo info) : IFileInfo
    {
        public string Name => name;

        public long Size => info is IO.FileInfo f ? f.Length : 0;

        public FileMode Mode
        {
            get
            {
                bool isDir = (info.Attributes & IO.FileAttributes.Directory) != 0;
                if (OperatingSystem.IsWindows())
                {
                    // Go (os/types_windows.go): read-only files are 0o444, others 0o666; directories add 0o111 and ModeDir.
                    FileMode m = (info.Attributes & IO.FileAttributes.ReadOnly) != 0 ? (FileMode)0x124 : (FileMode)0x1B6;
                    if (isDir) m |= FileMode.ModeDir | (FileMode)0x49;
                    return m;
                }
                FileMode mode = (FileMode)((uint)info.UnixFileMode & 0x1FF);
                if (isDir) mode |= FileMode.ModeDir;
                return mode;
            }
        }

        public DateTime ModTime => info.LastWriteTimeUtc;

        public bool IsDir => (info.Attributes & IO.FileAttributes.Directory) != 0;

        public object? Sys => info;
    }

    /// <summary>A directory entry from <c>os.ReadDir</c>.</summary>
    private sealed class OsDirEntry(IO.FileSystemInfo info) : IDirEntry
    {
        public string Name => info.Name;

        public bool IsDir => Type.IsDir();

        /// <summary>
        /// Go 1.23+: symbolic links are ModeSymlink; other reparse points (mount points, cloud files, ...) are
        /// ModeIrregular, which internal.Common re-checks with IsReparsePoint. .NET reports a LinkTarget for both
        /// symlinks and junctions; both end up stat'ed and recorded as symlinks by internal.Common, so the
        /// difference is not observable.
        /// </summary>
        public FileMode Type
        {
            get
            {
                IO.FileAttributes attributes = info.Attributes;
                if ((attributes & IO.FileAttributes.ReparsePoint) != 0)
                {
                    return info.LinkTarget is not null ? FileMode.ModeSymlink : FileMode.ModeIrregular;
                }
                return (attributes & IO.FileAttributes.Directory) != 0 ? FileMode.ModeDir : FileMode.None;
            }
        }

        public (IFileInfo? info, Exception? err) Info() => (new OsFileInfo(info.Name, info), null);
    }
}
