// Ported from TypeScript v7.1.2: tsc/internal/vfs/walkdir.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.Vfs;

public static partial class VfsUtil
{
    /// <summary>
    /// Go: <c>vfs.WalkDir</c>. Calls walkFn for root and each accessible descendant in lexical order.
    /// Symbolic links are reported but not followed. Directory read failures are indistinguishable from empty
    /// directories because <see cref="IFS.GetAccessibleEntries"/> does not return errors. The FileInfo returned by
    /// DirEntry.Info for a symbolic link contains only its name and mode because FS does not provide lstat.
    /// </summary>
    public static Exception? WalkDir(IFS fileSystem, RootedPath root, WalkDirFunc walkFn)
    {
        RootedPath rootPath = root;
        IFileInfo? rootInfo = fileSystem.Stat(rootPath);
        if (rootInfo is null)
        {
            return NormalizeWalkDirError(walkFn(rootPath, null, ErrNotExist));
        }

        CaseSensitivity caseSensitivity = fileSystem.CaseSensitivity();
        (RootedDirectoryPath rootPrefix, _) = rootPath.RootAndRelativePath();
        bool SameRoot(RootedPath path)
        {
            (RootedDirectoryPath pathRoot, _) = path.RootAndRelativePath();
            return caseSensitivity.ComparePaths(pathRoot.AsPath(), rootPrefix.AsPath()) == 0;
        }
        bool Equivalent(RootedPath left, RootedPath right) => caseSensitivity.ComparePaths(left, right) == 0;
        PathKey Canonicalize(RootedPath path) => caseSensitivity.PathKey(path);

        var visited = new HashSet<PathKey>();
        Exception? Visit(RootedPath path, IDirEntry entry, RootedPath realpath)
        {
            if (entry.IsDir)
            {
                PathKey canonicalRealpath = Canonicalize(realpath);
                if (!visited.Add(canonicalRealpath)) return null;
            }

            Exception? err = walkFn(path, entry, null);
            if (err is not null)
            {
                if (GoFsUtil.ErrorIs(err, SkipDir) && entry.IsDir) return null;
                return err;
            }
            if (!entry.IsDir) return null;

            RootedDirectoryPath directory = TsPathUtil.RootedDirectoryPathFromPath(path);
            Entries entries = fileSystem.GetAccessibleEntries(directory);
            var directories = new HashSet<string>(entries.Directories);
            string[] names = new string[entries.Directories.Length + entries.Files.Length];
            entries.Directories.CopyTo(names, 0);
            entries.Files.CopyTo(names, entries.Directories.Length);
            GoSort.SortStrings(names);
            foreach (string name in names)
            {
                FileMode mode = FileMode.None;
                if (directories.Contains(name)) mode = FileMode.ModeDir;
                RootedPath childPath = mode.IsDir()
                    ? directory.ResolveDirectory(name).AsPath()
                    : directory.ResolveFile(name).AsPath();
                if (!SameRoot(childPath)) continue;

                RootedPath childRealpath = default;
                bool isSymlink = false;
                if (entries.Symlinks is not null)
                {
                    isSymlink = entries.Symlinks.Contains(name);
                    if (!isSymlink && mode.IsDir())
                    {
                        childRealpath = TsPathUtil.RootedDirectoryPathFromPath(realpath).ResolveDirectory(name).AsPath();
                    }
                }
                else
                {
                    childRealpath = fileSystem.Realpath(childPath);
                    RootedDirectoryPath realDirectory = TsPathUtil.RootedDirectoryPathFromPath(realpath);
                    RootedPath expectedRealpath = mode.IsDir()
                        ? realDirectory.ResolveDirectory(name).AsPath()
                        : realDirectory.ResolveFile(name).AsPath();
                    isSymlink = !Equivalent(childRealpath, expectedRealpath);
                }
                if (isSymlink) mode = FileMode.ModeSymlink;
                var childEntry = new WalkDirEntry(fileSystem, childPath, name, mode);
                if (!mode.IsDir())
                {
                    Exception? childErr = Visit(childPath, childEntry, default);
                    if (childErr is not null)
                    {
                        if (GoFsUtil.ErrorIs(childErr, SkipDir)) return null;
                        return childErr;
                    }
                    continue;
                }

                if (childRealpath.IsEmpty) childRealpath = fileSystem.Realpath(childPath);
                Exception? dirErr = Visit(childPath, childEntry, childRealpath);
                if (dirErr is not null)
                {
                    if (GoFsUtil.ErrorIs(dirErr, SkipDir)) return null;
                    return dirErr;
                }
            }
            return null;
        }

        IDirEntry rootEntry = GoFsUtil.FileInfoToDirEntry(rootInfo)!;
        RootedPath rootRealpath = fileSystem.Realpath(rootPath);
        if (rootPath != rootPrefix.AsPath())
        {
            RootedDirectoryPath parent = rootPath.Directory();
            RootedPath expectedRealpath = TsPathUtil.RootedDirectoryPathFromPath(fileSystem.Realpath(parent.AsPath()))
                .ResolveDirectory(rootPath.BaseName()).AsPath();
            if (!Equivalent(rootRealpath, expectedRealpath))
            {
                rootEntry = new WalkDirEntry(fileSystem, rootPath, rootPath.BaseName(), FileMode.ModeSymlink);
            }
        }
        return NormalizeWalkDirError(Visit(rootPath, rootEntry, rootRealpath));
    }

    private static Exception? NormalizeWalkDirError(Exception? err)
    {
        if (GoFsUtil.ErrorIs(err, SkipDir) || GoFsUtil.ErrorIs(err, SkipAll)) return null;
        return err;
    }

    /// <summary>Go: <c>walkDirEntry</c>.</summary>
    private sealed class WalkDirEntry(IFS fileSystem, RootedPath path, string name, FileMode mode) : IDirEntry
    {
        public string Name => name;

        public bool IsDir => mode.IsDir();

        public FileMode Type => mode.Type();

        public (IFileInfo? info, Exception? err) Info()
        {
            if ((mode & FileMode.ModeSymlink) != 0) return (new WalkDirFileInfo(name, mode), null);
            IFileInfo? info = fileSystem.Stat(path);
            if (info is null) return (null, ErrNotExist);
            return (info, null);
        }
    }

    /// <summary>Go: <c>walkDirFileInfo</c>.</summary>
    private sealed class WalkDirFileInfo(string name, FileMode mode) : IFileInfo
    {
        public string Name => name;

        public long Size => 0;

        public FileMode Mode => mode;

        public DateTime ModTime => DateTime.MinValue;

        public bool IsDir => mode.IsDir();

        public object? Sys => null;
    }
}
