// Ported from TypeScript v7.1.2: tsc/internal/vfs/vfs.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.TsPath;

namespace TsSharp.Vfs;

/// <summary>
/// Go: <c>vfs.FS</c>. A file system abstraction over rooted, normalized paths. Operations
/// declare whether they require a file, directory, or either kind of path.
/// Go <c>error</c> results are <see cref="Exception"/>? return values (never thrown); null is Go's nil.
/// </summary>
public interface IFS
{
    /// <summary>Returns whether path comparison is case-sensitive.</summary>
    CaseSensitivity CaseSensitivity();

    /// <summary>Returns true if the file exists.</summary>
    bool FileExists(RootedFilePath path);

    /// <summary>Reads the file specified by path and returns the content. If the file fails to be read, ok is false.</summary>
    (string contents, bool ok) ReadFile(RootedFilePath path);

    Exception? WriteFile(RootedFilePath path, string data);

    /// <summary>Appends data to the file at path, creating it if it does not exist.</summary>
    Exception? AppendFile(RootedFilePath path, string data);

    /// <summary>Removes <paramref name="path"/> and all its contents. Returns the first error it encounters.</summary>
    Exception? Remove(RootedPath path);

    /// <summary>Changes the access and modification times of the named file.</summary>
    Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime);

    /// <summary>Returns true if the path is a directory.</summary>
    bool DirectoryExists(RootedDirectoryPath path);

    /// <summary>Returns the files/directories in the specified directory. If any entry is a symlink, it is followed.</summary>
    Entries GetAccessibleEntries(RootedDirectoryPath path);

    /// <summary>Go returns a nil FileInfo when the path does not exist.</summary>
    IFileInfo? Stat(RootedPath path);

    /// <summary>Returns the "real path" of the specified path, following symlinks and correcting filename casing.</summary>
    RootedPath Realpath(RootedPath path);
}

/// <summary>Go: <c>vfs.Entries</c>.</summary>
public struct Entries
{
    /// <summary>Go nil slices read as empty arrays (Go never distinguishes nil from empty here).</summary>
    public string[] Files { readonly get => field ?? []; set; }

    public string[] Directories { readonly get => field ?? []; set; }

    /// <summary>
    /// Names of entries in Files or Directories that were originally symbolic links (or reparse points) on disk.
    /// The names are the same as those in Files/Directories (the link name, not the target).
    /// null means symlink information is not available and the entries may need to be re-checked for symlinks.
    /// </summary>
    public HashSet<string>? Symlinks;

    public Entries(string[] files, string[] directories, HashSet<string>? symlinks = null)
    {
        Files = files;
        Directories = directories;
        Symlinks = symlinks;
    }
}

/// <summary>Go: <c>vfs.WalkDirFunc</c> — like <c>fs.WalkDirFunc</c>, but reports rooted, normalized paths.</summary>
public delegate Exception? WalkDirFunc(RootedPath path, IDirEntry? d, Exception? err);

public static partial class VfsUtil
{
    /// <summary>"invalid argument"</summary>
    public static readonly Exception ErrInvalid = GoFsUtil.ErrInvalid;

    /// <summary>"permission denied"</summary>
    public static readonly Exception ErrPermission = GoFsUtil.ErrPermission;

    /// <summary>"file already exists"</summary>
    public static readonly Exception ErrExist = GoFsUtil.ErrExist;

    /// <summary>"file does not exist"</summary>
    public static readonly Exception ErrNotExist = GoFsUtil.ErrNotExist;

    /// <summary>"file already closed"</summary>
    public static readonly Exception ErrClosed = GoFsUtil.ErrClosed;

    /// <summary>Go: <c>vfs.SkipAll</c> (= <c>fs.SkipAll</c>).</summary>
    public static readonly Exception SkipAll = GoFsUtil.SkipAll;

    /// <summary>Go: <c>vfs.SkipDir</c> (= <c>fs.SkipDir</c>).</summary>
    public static readonly Exception SkipDir = GoFsUtil.SkipDir;
}
