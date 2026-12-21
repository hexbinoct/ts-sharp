// Ported from TypeScript v7.1.2: tsc/internal/bundled/bundled.go (WrapFS, LibPath), tsc/internal/bundled/embed.go
// (wrappedFS, fileInfo)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Bundled;

public static partial class BundledUtil
{
    /// <summary>Go: <c>bundled.WrapFS</c> — an FS which redirects embedded ("bundled:///") paths to the embedded
    /// file system and forwards everything else to <paramref name="fs"/>.</summary>
    public static IFS WrapFS(IFS fs) => new WrappedFS(fs);

    /// <summary>Go: <c>bundled.LibPath()</c> as a typed directory path.</summary>
    public static RootedDirectoryPath LibDirectoryPath() => TsPathUtil.RootedDirectoryPathFromNormalized(LibPath);

    /// <summary>
    /// Go: <c>wrappedFS</c>. It is implemented directly rather than going through io/fs: our FS works with file
    /// contents as strings, and the embedded libs are decoded to strings once.
    /// </summary>
    private sealed class WrappedFS(IFS fs) : IFS
    {
        public CaseSensitivity CaseSensitivity() => fs.CaseSensitivity();

        public bool FileExists(RootedFilePath path)
        {
            if (TrySplitPath(path.AsString(), out string rest)) return IsEmbedded(rest);
            return fs.FileExists(path);
        }

        public (string contents, bool ok) ReadFile(RootedFilePath path)
        {
            if (TrySplitPath(path.AsString(), out string rest))
            {
                string? contents = EmbeddedContents(rest);
                return contents is null ? ("", false) : (contents, true);
            }
            return fs.ReadFile(path);
        }

        public bool DirectoryExists(RootedDirectoryPath path)
        {
            if (TrySplitPath(path.AsString(), out string rest)) return rest == LibsDirectory;
            return fs.DirectoryExists(path);
        }

        public Entries GetAccessibleEntries(RootedDirectoryPath path)
        {
            if (TrySplitPath(path.AsString(), out string rest))
            {
                var result = new Entries();
                if (rest.Length == 0) result.Directories = [LibsDirectory];
                else if (rest == LibsDirectory) result.Files = LibNames;
                return result;
            }
            return fs.GetAccessibleEntries(path);
        }

        public IFileInfo? Stat(RootedPath path)
        {
            if (TrySplitPath(path.AsString(), out string rest))
            {
                if (rest.Length == 0 || rest == LibsDirectory) return new FileInfo(FileMode.ModeDir, rest, 0);
                string? lib = EmbeddedContents(rest);
                if (lib is not null)
                {
                    // Go reports len(contents), the UTF-8 byte length.
                    return new FileInfo(FileMode.None, rest[LibsPrefix.Length..], System.Text.Encoding.UTF8.GetByteCount(lib));
                }
                return null;
            }
            return fs.Stat(path);
        }

        public RootedPath Realpath(RootedPath path)
        {
            if (TrySplitPath(path.AsString(), out _)) return path;
            return fs.Realpath(path);
        }

        public Exception? WriteFile(RootedFilePath path, string data)
        {
            if (TrySplitPath(path.AsString(), out _)) throw new InvalidOperationException("cannot write to embedded file system");
            return fs.WriteFile(path, data);
        }

        public Exception? AppendFile(RootedFilePath path, string data)
        {
            if (TrySplitPath(path.AsString(), out _)) throw new InvalidOperationException("cannot write to embedded file system");
            return fs.AppendFile(path, data);
        }

        public Exception? Remove(RootedPath path)
        {
            if (TrySplitPath(path.AsString(), out _)) throw new InvalidOperationException("cannot remove from embedded file system");
            return fs.Remove(path);
        }

        public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime)
        {
            if (TrySplitPath(path.AsString(), out _)) throw new InvalidOperationException("cannot change times on embedded file system");
            return fs.Chtimes(path, aTime, mTime);
        }
    }

    /// <summary>Go: <c>embeddedContents[rest]</c> presence ("libs/&lt;name&gt;").</summary>
    private static bool IsEmbedded(string rest) =>
        rest.StartsWith(LibsPrefix, StringComparison.Ordinal) && IndexOfLib(rest[LibsPrefix.Length..]) >= 0;

    /// <summary>Go: <c>embeddedContents[rest]</c>; null if absent.</summary>
    private static string? EmbeddedContents(string rest) =>
        rest.StartsWith(LibsPrefix, StringComparison.Ordinal) ? GetLibContents(rest[LibsPrefix.Length..]) : null;

    /// <summary>Go: <c>bundled.fileInfo</c> (FileInfo and DirEntry).</summary>
    private sealed class FileInfo(FileMode mode, string name, long size) : IFileInfo, IDirEntry
    {
        public bool IsDir => mode.IsDir();

        public DateTime ModTime => DateTime.MinValue;

        public FileMode Mode => mode;

        public string Name => name;

        public long Size => size;

        public object? Sys => null;

        public (IFileInfo? info, Exception? err) Info() => (this, null);

        public FileMode Type => mode.Type();
    }
}
