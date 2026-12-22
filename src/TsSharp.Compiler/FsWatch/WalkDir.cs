// Ported from TypeScript v7.1.2: tsc/internal/fswatch/walkdir.go, walkdir_unix.go, walkdir_windows.go, walkdir_other.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;

namespace TsSharp.FsWatch;

public static partial class FsWatchUtil
{
    private static readonly EnumerationOptions walkEnumerationOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    /// <summary>
    /// walkDirGeneric is the portable walkDir implementation. It is used as the primary implementation on platforms
    /// without a native version, and is tested on all platforms.
    /// </summary>
    internal static Exception walkDirGeneric(string dir, bool recursive, Func<string, bool, Exception> fn)
    {
        FileSystemInfo info;
        try
        {
            info = new DirectoryInfo(dir);
            if (!info.Exists)
            {
                if (File.Exists(dir))
                {
                    return errnoError.ENOTDIR;
                }
                return GoErrors_lstat(dir);
            }
            if (info.LinkTarget != null)
            {
                return errnoError.ENOTDIR;
            }
        }
        catch (Exception e)
        {
            return e;
        }
        return walkDirGenericVisit(dir, recursive, fn);
    }

    private static Exception GoErrors_lstat(string dir) =>
        TsSharp.Core.GoErrors.Errorf("lstat " + dir + ": no such file or directory", errnoError.ENOENT);

    internal static Exception walkDirGenericVisit(string dir, bool recursive, Func<string, bool, Exception> fn)
    {
        var (entries, err) = readDirEntries(dir);
        if (err != null)
        {
            if (err is UnauthorizedAccessException || err is DirectoryNotFoundException || err is FileNotFoundException)
            {
                return null;
            }
            return err;
        }
        if (fn != null)
        {
            var ferr = fn(dir, true);
            if (ferr != null)
            {
                return ferr;
            }
        }
        foreach (var (name, isDir) in entries)
        {
            string path = dir + goFilePath.Separator + name;
            if (isDir)
            {
                if (recursive)
                {
                    var werr = walkDirGenericVisit(path, recursive, fn);
                    if (werr != null)
                    {
                        return werr;
                    }
                }
                else if (fn != null)
                {
                    var ferr = fn(path, true);
                    if (ferr != null)
                    {
                        return ferr;
                    }
                }
            }
            else if (fn != null)
            {
                var ferr = fn(path, false);
                if (ferr != null)
                {
                    return ferr;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// walkDir walks dir, optionally recursively, invoking fn for each entry: the directory itself first, then its
    /// entries. Symlinked (or reparse-point) directories are reported as non-directories and never followed.
    /// DIVERGENCE: Go reads entries with getdents (unix) or FindFirstFile (Windows); the port uses .NET's directory
    /// enumeration, which reports the same entries and the same directory classification.
    /// </summary>
    internal static Exception walkDir(string dir, bool recursive, Func<string, bool, Exception> fn)
    {
        try
        {
            var info = new DirectoryInfo(dir);
            if (!info.Exists)
            {
                if (File.Exists(dir))
                {
                    return errnoError.ENOTDIR;
                }
                return GoErrors_lstat(dir);
            }
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                // Go: O_NOFOLLOW on unix (ELOOP), the reparse-point check on Windows (ENOTDIR).
                return errnoError.ENOTDIR;
            }
        }
        catch (Exception e)
        {
            return e;
        }
        return iterateDir(dir, recursive, fn, true);
    }

    /// <summary>
    /// iterateDir reads dir's entries, invokes fn for the dir and each entry, and recurses into subdirectories.
    /// Children that cannot be opened (EACCES, ENOTDIR, ENOENT) are skipped.
    /// </summary>
    private static Exception iterateDir(string dirname, bool recursive, Func<string, bool, Exception> fn, bool isRoot)
    {
        // Go opens a child with openat before visiting it and skips it on EACCES, ENOTDIR or ENOENT; here the
        // listing is the open.
        var (entries, err) = readDirEntries(dirname);
        if (err != null && !isRoot && (err is UnauthorizedAccessException || err is DirectoryNotFoundException || err is FileNotFoundException))
        {
            return null;
        }
        if (fn != null)
        {
            var ferr = fn(dirname, true);
            if (ferr != null)
            {
                return ferr;
            }
        }
        if (err != null)
        {
            return err;
        }
        foreach (var (name, isDir) in entries)
        {
            string fullPath = dirname + goFilePath.Separator + name;
            if (!isDir)
            {
                if (fn != null)
                {
                    var ferr = fn(fullPath, false);
                    if (ferr != null)
                    {
                        return ferr;
                    }
                }
                continue;
            }
            if (!recursive)
            {
                if (fn != null)
                {
                    var ferr = fn(fullPath, true);
                    if (ferr != null)
                    {
                        return ferr;
                    }
                }
                continue;
            }
            var ierr = iterateDir(fullPath, recursive, fn, false);
            if (ierr != null)
            {
                return ierr;
            }
        }
        return null;
    }

    /// <summary>Go: <c>readDirEntries</c> / <c>os.ReadDir</c> — the names and directory-ness of dir's entries.</summary>
    internal static (List<(string name, bool isDir)> entries, Exception err) readDirEntries(string dir)
    {
        try
        {
            var result = new List<(string name, bool isDir)>();
            var enumerable = new FileSystemEnumerable<(string name, bool isDir)>(
                dir,
                static (ref FileSystemEntry entry) => (entry.FileName.ToString(), entry.IsDirectory && (entry.Attributes & FileAttributes.ReparsePoint) == 0),
                walkEnumerationOptions);
            foreach (var entry in enumerable)
            {
                result.Add(entry);
            }
            return (result, null);
        }
        catch (Exception e)
        {
            return (null, e);
        }
    }
}
