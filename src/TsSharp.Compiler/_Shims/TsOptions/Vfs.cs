// SHIM (lane tsoptions): stands for the vfs lane's TsSharp.Vfs (IFS, Entries, IFileInfo) and nativepath
// (NativePathUtil.IsNetworkPath), copied with the signatures that lane committed. Delete when the real ones land on main.
// Ported from TypeScript v7.1.2: tsc/internal/vfs/vfs.go, tsc/internal/nativepath/network.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.TsPath;

namespace TsSharp.Vfs
{
    /// <summary>Go: <c>vfs.FS</c>.</summary>
    public interface IFS
    {
        CaseSensitivity CaseSensitivity();

        bool FileExists(RootedFilePath path);

        (string contents, bool ok) ReadFile(RootedFilePath path);

        Exception? WriteFile(RootedFilePath path, string data);

        Exception? AppendFile(RootedFilePath path, string data);

        Exception? Remove(RootedPath path);

        Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime);

        bool DirectoryExists(RootedDirectoryPath path);

        Entries GetAccessibleEntries(RootedDirectoryPath path);

        IFileInfo? Stat(RootedPath path);

        RootedPath Realpath(RootedPath path);
    }

    /// <summary>Go: <c>fs.FileInfo</c> (members omitted in this shim).</summary>
    public interface IFileInfo
    {
    }

    /// <summary>Go: <c>vfs.Entries</c>.</summary>
    public struct Entries
    {
        public string[] Files { readonly get => field ?? []; set; }

        public string[] Directories { readonly get => field ?? []; set; }

        public HashSet<string>? Symlinks;

        public Entries(string[] files, string[] directories, HashSet<string>? symlinks = null)
        {
            Files = files;
            Directories = directories;
            Symlinks = symlinks;
        }
    }
}

namespace TsSharp.NativePath
{
    public static partial class NativePathUtil
    {
        /// <summary>Go: <c>nativepath.IsNetworkPath</c>.</summary>
        public static bool IsNetworkPath(ReadOnlySpan<char> path)
        {
            if (path.Length < 2 || !IsAnyDirectorySeparator(path[0])) return false;
            if (IsAnyDirectorySeparator(path[1])) return true;
            return path.Length >= 3 && path[1] == '?' && path[2] == '?' && (path.Length == 3 || IsAnyDirectorySeparator(path[3]));
        }

        private static bool IsAnyDirectorySeparator(char c) => c is '/' or '\\';
    }
}
