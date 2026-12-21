// Port of the subset of Go's standard io/fs package (go1.27: io/fs/{fs,stat,readdir,readfile,sub}.go) that tsgo's
// vfs packages are built on. tsgo's vfs (internal.Common, iovfs, vfstest) is written against fs.FS, and its exact
// behaviour (sorting of directory listings, synthesized directories, Sub, ValidPath) is observable through it,
// so the C# port keeps the same layering.
// Copyright 2020 The Go Authors. All rights reserved. Use of this source code is governed by a BSD-style license.
using System;
using System.Text;

namespace TsSharp.Vfs;

/// <summary>Go: <c>fs.FileMode</c> (bit values copied from Go).</summary>
[Flags]
public enum FileMode : uint
{
    None = 0,
    ModeDir = 1u << 31,
    ModeAppend = 1u << 30,
    ModeExclusive = 1u << 29,
    ModeTemporary = 1u << 28,
    ModeSymlink = 1u << 27,
    ModeDevice = 1u << 26,
    ModeNamedPipe = 1u << 25,
    ModeSocket = 1u << 24,
    ModeSetuid = 1u << 23,
    ModeSetgid = 1u << 22,
    ModeCharDevice = 1u << 21,
    ModeSticky = 1u << 20,
    ModeIrregular = 1u << 19,

    /// <summary>Mask for the type bits. For regular files, none will be set.</summary>
    ModeType = ModeDir | ModeSymlink | ModeNamedPipe | ModeSocket | ModeDevice | ModeCharDevice | ModeIrregular,

    /// <summary>Unix permission bits.</summary>
    ModePerm = 0x1FF, // 0o777
}

public static class FileModeExtensions
{
    extension(FileMode m)
    {
        /// <summary>Go: <c>FileMode.IsDir</c>.</summary>
        public bool IsDir() => (m & FileMode.ModeDir) != 0;

        /// <summary>Go: <c>FileMode.IsRegular</c>.</summary>
        public bool IsRegular() => (m & FileMode.ModeType) == 0;

        /// <summary>Go: <c>FileMode.Type</c>.</summary>
        public FileMode Type() => m & FileMode.ModeType;

        /// <summary>Go: <c>FileMode.Perm</c>.</summary>
        public FileMode Perm() => m & FileMode.ModePerm;
    }
}

/// <summary>Go: <c>fs.FileInfo</c> (= <c>vfs.FileInfo</c>).</summary>
public interface IFileInfo
{
    /// <summary>Base name of the file.</summary>
    string Name { get; }

    /// <summary>Length in bytes for regular files; system-dependent for others.</summary>
    long Size { get; }

    FileMode Mode { get; }

    /// <summary>Modification time (UTC). Go's zero <c>time.Time</c> is <see cref="DateTime.MinValue"/>.</summary>
    DateTime ModTime { get; }

    bool IsDir { get; }

    /// <summary>Underlying data source (can be null).</summary>
    object? Sys { get; }
}

/// <summary>Go: <c>fs.DirEntry</c> (= <c>vfs.DirEntry</c>).</summary>
public interface IDirEntry
{
    string Name { get; }

    bool IsDir { get; }

    /// <summary>The type bits of the entry (a subset of the usual FileMode bits).</summary>
    FileMode Type { get; }

    /// <summary>Go: <c>Info() (FileInfo, error)</c>.</summary>
    (IFileInfo? info, Exception? err) Info();
}

/// <summary>Go: <c>fs.File</c> — an open file. Close is a no-op for every implementation in this port.</summary>
public interface IGoFile
{
    (IFileInfo? info, Exception? err) Stat();

    /// <summary>
    /// Reads the whole remaining content (Go: the <c>Read</c> loop of <c>fs.ReadFile</c>). The span is only valid
    /// during the callback.
    /// </summary>
    (T value, Exception? err) ReadAll<T>(ReadOnlySpanFunc<byte, T> consume);
}

/// <summary>Go: <c>fs.ReadDirFile</c>.</summary>
public interface IReadDirFile : IGoFile
{
    /// <summary>Go: <c>ReadDir(n)</c>; this port only needs n &lt;= 0 (all entries).</summary>
    (IDirEntry[]? entries, Exception? err) ReadDir(int count);
}

/// <summary>A function over a span (spans cannot be generic arguments of <see cref="Func{T, TResult}"/>).</summary>
public delegate TResult ReadOnlySpanFunc<T, TResult>(ReadOnlySpan<T> span);

/// <summary>Go: <c>fs.FS</c>.</summary>
public interface IGoFS
{
    /// <summary>Opens the named file. Go: <c>Open(name string) (File, error)</c>.</summary>
    (IGoFile? file, Exception? err) Open(string name);
}

/// <summary>Go: <c>fs.StatFS</c>.</summary>
public interface IStatFS : IGoFS
{
    (IFileInfo? info, Exception? err) Stat(string name);
}

/// <summary>Go: <c>fs.ReadDirFS</c>. Implementations must return entries sorted by name.</summary>
public interface IReadDirFS : IGoFS
{
    (IDirEntry[]? entries, Exception? err) ReadDir(string name);
}

/// <summary>
/// Go: <c>fs.ReadFileFS</c>, shaped so the bytes can come from a pooled buffer: the content is passed to
/// <paramref name="consume"/> as a span that is only valid during the call.
/// </summary>
public interface IReadFileFS : IGoFS
{
    (T value, Exception? err) ReadFile<T>(string name, ReadOnlySpanFunc<byte, T> consume);
}

/// <summary>Go: <c>fs.SubFS</c>.</summary>
public interface ISubFS : IGoFS
{
    (IGoFS? fsys, Exception? err) Sub(string dir);
}

/// <summary>An error with a Go-style message, used for Go's sentinel errors (<c>fs.ErrNotExist</c> etc.).</summary>
public sealed class GoError(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Go: <c>fs.PathError</c> — records an error and the operation and file path that caused it. The wrapped
/// error is the <see cref="Exception.InnerException"/>, so <see cref="GoFsUtil.ErrorIs"/> sees through it.</summary>
public sealed class PathError(string op, string path, Exception err) : Exception(op + " " + path + ": " + err.Message, err)
{
    public string Op { get; } = op;

    /// <summary>Mutable like Go's (<c>subFS.fixErr</c> shortens it); <see cref="Exception.Message"/> keeps the original.</summary>
    public string Path { get; set; } = path;

    public Exception Err => InnerException!;

    /// <summary>Go: <c>(*PathError).Error()</c>.</summary>
    public string Error() => Op + " " + Path + ": " + Err.Message;

    public override string ToString() => Error();
}

/// <summary>Package-level functions of Go's io/fs.</summary>
public static class GoFsUtil
{
    public static readonly Exception ErrInvalid = new GoError("invalid argument");
    public static readonly Exception ErrPermission = new GoError("permission denied");
    public static readonly Exception ErrExist = new GoError("file already exists");
    public static readonly Exception ErrNotExist = new GoError("file does not exist");
    public static readonly Exception ErrClosed = new GoError("file already closed");

    /// <summary>Go: <c>fs.SkipDir</c>.</summary>
    public static readonly Exception SkipDir = new GoError("skip this directory");

    /// <summary>Go: <c>fs.SkipAll</c>.</summary>
    public static readonly Exception SkipAll = new GoError("skip everything and stop the walk");

    /// <summary>Go: <c>errors.Is</c> — true if <paramref name="target"/> is <paramref name="err"/> or any error it wraps
    /// (the <see cref="Exception.InnerException"/> chain).</summary>
    public static bool ErrorIs(Exception? err, Exception target)
    {
        for (Exception? e = err; e is not null; e = e.InnerException)
        {
            if (ReferenceEquals(e, target)) return true;
        }
        return false;
    }

    /// <summary>Go: <c>errors.New</c>.</summary>
    public static Exception NewError(string message) => new GoError(message);

    /// <summary>
    /// Go: <c>fs.ValidPath</c>. Names are unrooted, slash-separated sequences of elements; no element is empty, "."
    /// or "..", except the special name ".". Go also requires valid UTF-8; for UTF-16 that is "no lone surrogates".
    /// </summary>
    public static bool ValidPath(string name)
    {
        if (!IsWellFormedUtf16(name)) return false;
        if (name == ".") return true;
        ReadOnlySpan<char> rest = name;
        while (true)
        {
            int i = rest.IndexOf('/');
            ReadOnlySpan<char> elem = i < 0 ? rest : rest[..i];
            if (elem.Length == 0 || elem is "." or "..") return false;
            if (i < 0) return true;
            rest = rest[(i + 1)..];
        }
    }

    internal static bool IsWellFormedUtf16(ReadOnlySpan<char> s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1])) return false;
                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Go: <c>fs.Stat</c>.</summary>
    public static (IFileInfo? info, Exception? err) Stat(IGoFS fsys, string name)
    {
        if (fsys is IStatFS statFs) return statFs.Stat(name);
        (IGoFile? file, Exception? err) = fsys.Open(name);
        if (err is not null) return (null, err);
        return file!.Stat();
    }

    /// <summary>Go: <c>fs.ReadDir</c> — the entries sorted by name (byte order, i.e. code-point order).</summary>
    public static (IDirEntry[]? entries, Exception? err) ReadDir(IGoFS fsys, string name)
    {
        if (fsys is IReadDirFS readDirFs) return readDirFs.ReadDir(name);
        (IGoFile? file, Exception? err) = fsys.Open(name);
        if (err is not null) return (null, err);
        if (file is not IReadDirFile dir)
        {
            return (null, new PathError("readdir", name, NewError("not implemented")));
        }
        (IDirEntry[]? list, Exception? listErr) = dir.ReadDir(-1);
        if (list is not null) SortByName(list);
        return (list, listErr);
    }

    /// <summary>Sorts directory entries by name like Go's <c>slices.SortFunc(list, CompareString(a.Name(), b.Name()))</c>.</summary>
    internal static void SortByName(IDirEntry[] list) =>
        Core.GoSort.SortFunc<IDirEntry>(list, static (a, b) => Core.StringUtil.CompareCodePoints(a.Name, b.Name));

    /// <summary>Go: <c>fs.ReadFile</c>, passing the content to <paramref name="consume"/> instead of returning a copy.</summary>
    public static (T value, Exception? err) ReadFile<T>(IGoFS fsys, string name, ReadOnlySpanFunc<byte, T> consume)
    {
        if (fsys is IReadFileFS readFileFs) return readFileFs.ReadFile(name, consume);
        (IGoFile? file, Exception? err) = fsys.Open(name);
        if (err is not null) return (default!, err);
        return file!.ReadAll(consume);
    }

    /// <summary>Go: <c>fs.ReadFile</c> returning a byte array.</summary>
    public static (byte[]? data, Exception? err) ReadFile(IGoFS fsys, string name)
    {
        (byte[] data, Exception? err) = ReadFile(fsys, name, static span => span.ToArray());
        return err is null ? (data, null) : (null, err);
    }

    /// <summary>Go: <c>fs.Sub</c>.</summary>
    public static (IGoFS? fsys, Exception? err) Sub(IGoFS fsys, string dir)
    {
        if (!ValidPath(dir)) return (null, new PathError("sub", dir, ErrInvalid));
        if (dir == ".") return (fsys, null);
        if (fsys is ISubFS subFs) return subFs.Sub(dir);
        return (new SubFS(fsys, dir), null);
    }

    /// <summary>Go: <c>fs.FileInfoToDirEntry</c>. Returns null for a null info.</summary>
    public static IDirEntry? FileInfoToDirEntry(IFileInfo? info) => info is null ? null : new DirInfo(info);

    /// <summary>Go: <c>path.Join(dir, name)</c> for a valid dir and a valid name (both already clean).</summary>
    internal static string JoinValid(string dir, string name) => name == "." ? dir : dir + "/" + name;

    /// <summary>Go: <c>fs.FormatFileInfo</c>.</summary>
    public static string FormatFileInfo(IFileInfo info)
    {
        var sb = new StringBuilder();
        sb.Append(FormatMode(info.Mode));
        sb.Append(' ');
        long size = info.Size;
        sb.Append(size.ToString(System.Globalization.CultureInfo.InvariantCulture));
        sb.Append(' ');
        sb.Append(info.ModTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
        sb.Append(' ');
        sb.Append(info.Name);
        if (info.IsDir) sb.Append('/');
        return sb.ToString();
    }

    /// <summary>Go: <c>FileMode.String</c>.</summary>
    public static string FormatMode(FileMode m)
    {
        const string str = "dalTLDpSugct?";
        Span<char> buf = stackalloc char[32];
        int w = 0;
        for (int i = 0; i < str.Length; i++)
        {
            if (((uint)m & (1u << (32 - 1 - i))) != 0) buf[w++] = str[i];
        }
        if (w == 0) buf[w++] = '-';
        const string rwx = "rwxrwxrwx";
        for (int i = 0; i < rwx.Length; i++)
        {
            buf[w++] = ((uint)m & (1u << (9 - 1 - i))) != 0 ? rwx[i] : '-';
        }
        return new string(buf[..w]);
    }

    /// <summary>Go: <c>fs.dirInfo</c>, a DirEntry based on a FileInfo.</summary>
    private sealed class DirInfo(IFileInfo fileInfo) : IDirEntry
    {
        public string Name => fileInfo.Name;

        public bool IsDir => fileInfo.Mode.IsDir();

        public FileMode Type => fileInfo.Mode.Type();

        public (IFileInfo? info, Exception? err) Info() => (fileInfo, null);

        public override string ToString() => FormatFileInfo(fileInfo);
    }

    /// <summary>Go: <c>fs.subFS</c>.</summary>
    private sealed class SubFS(IGoFS fsys, string dir) : IReadDirFS, IReadFileFS, ISubFS
    {
        private (string full, Exception? err) FullName(string op, string name)
        {
            if (!ValidPath(name)) return ("", new PathError(op, name, ErrInvalid));
            return (JoinValid(dir, name), null);
        }

        private (string rel, bool ok) Shorten(string name)
        {
            if (name == dir) return (".", true);
            if (name.Length >= dir.Length + 2 && name[dir.Length] == '/' && name.StartsWith(dir, StringComparison.Ordinal))
            {
                return (name[(dir.Length + 1)..], true);
            }
            return ("", false);
        }

        private Exception? FixErr(Exception? err)
        {
            if (err is PathError e)
            {
                (string shortName, bool ok) = Shorten(e.Path);
                if (ok) e.Path = shortName;
            }
            return err;
        }

        public (IGoFile? file, Exception? err) Open(string name)
        {
            (string full, Exception? err) = FullName("open", name);
            if (err is not null) return (null, err);
            (IGoFile? file, Exception? openErr) = fsys.Open(full);
            return (file, FixErr(openErr));
        }

        public (IDirEntry[]? entries, Exception? err) ReadDir(string name)
        {
            (string full, Exception? err) = FullName("read", name);
            if (err is not null) return (null, err);
            (IDirEntry[]? entries, Exception? readErr) = GoFsUtil.ReadDir(fsys, full);
            return (entries, FixErr(readErr));
        }

        public (T value, Exception? err) ReadFile<T>(string name, ReadOnlySpanFunc<byte, T> consume)
        {
            (string full, Exception? err) = FullName("read", name);
            if (err is not null) return (default!, err);
            (T value, Exception? readErr) = GoFsUtil.ReadFile(fsys, full, consume);
            return (value, FixErr(readErr));
        }

        public (IGoFS? fsys, Exception? err) Sub(string subDir)
        {
            if (subDir == ".") return (this, null);
            (string full, Exception? err) = FullName("sub", subDir);
            if (err is not null) return (null, err);
            return (new SubFS(fsys, full), null);
        }
    }
}
