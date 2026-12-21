// Ported from TypeScript v7.1.2: tsc/internal/vfs/iovfs/iofs.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.TsPath;
using TsSharp.Vfs.Internal;

namespace TsSharp.Vfs.IoVfs;

/// <summary>Go: <c>iovfs.RealpathFS</c>.</summary>
public interface IRealpathFS : IGoFS
{
    (string realpath, Exception? err) Realpath(string path);
}

/// <summary>Go: <c>iovfs.WritableFS</c>. Permission arguments are Go file modes (e.g. 0o666).</summary>
public interface IWritableFS : IGoFS
{
    Exception? WriteFile(string path, string data, FileMode perm);

    Exception? AppendFile(string path, string data, FileMode perm);

    Exception? MkdirAll(string path, FileMode perm);

    /// <summary>Removes <paramref name="path"/> and all its contents. Returns the first error it encounters.</summary>
    Exception? Remove(string path);

    Exception? Chtimes(string path, DateTime aTime, DateTime mTime);
}

/// <summary>Go: <c>iovfs.FsWithSys</c>.</summary>
public interface IFsWithSys : IFS
{
    IGoFS FSys();
}

public static class IoVfsUtil
{
    private const FileMode Perm666 = (FileMode)0x1B6; // 0o666
    private const FileMode Perm777 = (FileMode)0x1FF; // 0o777

    /// <summary>
    /// Go: <c>iovfs.From</c>. Creates a new FS from an <see cref="IGoFS"/>.
    /// For paths like <c>c:/foo/bar</c>, fsys will be used as though it's rooted at <c>/</c> and the path is <c>/c:/foo/bar</c>.
    /// If fsys implements <see cref="IRealpathFS"/>, it is used to implement Realpath; if it implements
    /// <see cref="IWritableFS"/>, it is used to implement the write operations.
    /// From does not handle case-insensitivity; ensure fsys respects case-insensitive file names if needed
    /// (consider <c>VfsTestUtil.FromMap</c> for testing).
    /// </summary>
    public static IFsWithSys From(IGoFS fsys, CaseSensitivity caseSensitivity)
    {
        Func<string, (string, Exception?)> realpath;
        if (fsys is IRealpathFS realpathFs)
        {
            realpath = path =>
            {
                bool hadSlash = path.StartsWith('/');
                string rest = hadSlash ? path[1..] : path;
                (string rp, Exception? err) = realpathFs.Realpath(rest);
                if (err is not null) return ("", err);
                return (hadSlash ? "/" + rp : rp, null);
            };
        }
        else
        {
            realpath = static path => (path, null);
        }

        Func<string, string, Exception?> writeFile;
        Func<string, string, Exception?> appendFile;
        Func<string, Exception?> mkdirAll;
        Func<string, Exception?> remove;
        Func<string, DateTime, DateTime, Exception?> chtimes;
        if (fsys is IWritableFS writable)
        {
            writeFile = (path, content) => writable.WriteFile(CutSlash(path), content, Perm666);
            appendFile = (path, content) => writable.AppendFile(CutSlash(path), content, Perm666);
            mkdirAll = path => writable.MkdirAll(CutSlash(path), Perm777);
            remove = path => writable.Remove(CutSlash(path));
            chtimes = (path, aTime, mTime) => writable.Chtimes(CutSlash(path), aTime, mTime);
        }
        else
        {
            writeFile = static (_, _) => throw new InvalidOperationException("writeFile not supported");
            appendFile = static (_, _) => throw new InvalidOperationException("appendFile not supported");
            mkdirAll = static _ => throw new InvalidOperationException("mkdirAll not supported");
            remove = static _ => throw new InvalidOperationException("remove not supported");
            chtimes = static (_, _, _) => throw new InvalidOperationException("chtimes not supported");
        }

        var common = new Common
        {
            RootFor = root =>
            {
                if (root == "/") return fsys;
                string p = TsPathUtil.RemoveTrailingDirectorySeparator(root);
                (IGoFS? sub, Exception? err) = GoFsUtil.Sub(fsys, p);
                if (err is not null)
                {
                    if (TsPathUtil.IsUrl(root)) return null;
                    throw new InvalidOperationException($"vfs: failed to create sub file system for \"{p}\": {err.Message}");
                }
                return sub;
            },
        };

        return new IoFS(common, caseSensitivity, realpath, writeFile, appendFile, mkdirAll, remove, chtimes, fsys);
    }

    private static string CutSlash(string path) => path.StartsWith('/') ? path[1..] : path;

    /// <summary>Go: <c>iovfs.ioFS</c>.</summary>
    private sealed class IoFS(
        Common common,
        CaseSensitivity caseSensitivity,
        Func<string, (string, Exception?)> realpath,
        Func<string, string, Exception?> writeFile,
        Func<string, string, Exception?> appendFile,
        Func<string, Exception?> mkdirAll,
        Func<string, Exception?> remove,
        Func<string, DateTime, DateTime, Exception?> chtimes,
        IGoFS fsys) : IFsWithSys
    {
        public CaseSensitivity CaseSensitivity() => caseSensitivity;

        public bool DirectoryExists(RootedDirectoryPath path) => common.DirectoryExists(path);

        public bool FileExists(RootedFilePath path) => common.FileExists(path);

        public Entries GetAccessibleEntries(RootedDirectoryPath path) => common.GetAccessibleEntries(path);

        public IFileInfo? Stat(RootedPath path) => common.Stat(path);

        public (string contents, bool ok) ReadFile(RootedFilePath path) => common.ReadFile(path);

        public Exception? Remove(RootedPath path) => remove(path.AsString());

        public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => chtimes(path.AsString(), aTime, mTime);

        public RootedPath Realpath(RootedPath path)
        {
            (RootedDirectoryPath root, string rest) = path.RootAndRelativePath();
            (string rp, Exception? err) = realpath(root.AsString() + rest);
            if (err is not null) return path;
            return TsPathUtil.RootedPathFromAbsolute(rp);
        }

        private Exception? WriteFileEnsuringDir(RootedFilePath path, string content, Func<string, string, Exception?> write)
        {
            string pathString = path.AsString();
            if (write(pathString, content) is null) return null;
            Exception? err = mkdirAll(path.Directory().AsString());
            if (err is not null) return err;
            return write(pathString, content);
        }

        public Exception? WriteFile(RootedFilePath path, string data) => WriteFileEnsuringDir(path, data, writeFile);

        public Exception? AppendFile(RootedFilePath path, string data) => WriteFileEnsuringDir(path, data, appendFile);

        public IGoFS FSys() => fsys;
    }
}
