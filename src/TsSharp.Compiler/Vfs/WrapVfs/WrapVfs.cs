// Ported from TypeScript v7.1.2: tsc/internal/vfs/wrapvfs/wrapvfs.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.TsPath;

namespace TsSharp.Vfs.WrapVfs;

/// <summary>Go: <c>wrapvfs.Replacements</c>. A null member forwards to the wrapped FS.</summary>
public sealed class Replacements
{
    public Func<CaseSensitivity>? CaseSensitivity { get; init; }
    public Func<RootedFilePath, bool>? FileExists { get; init; }
    public Func<RootedFilePath, (string contents, bool ok)>? ReadFile { get; init; }
    public Func<RootedFilePath, string, Exception?>? WriteFile { get; init; }
    public Func<RootedFilePath, string, Exception?>? AppendFile { get; init; }
    public Func<RootedPath, Exception?>? Remove { get; init; }
    public Func<RootedPath, DateTime, DateTime, Exception?>? Chtimes { get; init; }
    public Func<RootedDirectoryPath, bool>? DirectoryExists { get; init; }
    public Func<RootedDirectoryPath, Entries>? GetAccessibleEntries { get; init; }
    public Func<RootedPath, IFileInfo?>? Stat { get; init; }
    public Func<RootedPath, RootedPath>? Realpath { get; init; }
}

public static class WrapVfsUtil
{
    /// <summary>Go: <c>wrapvfs.Wrap</c>.</summary>
    public static IFS Wrap(IFS fs, Replacements replacements) => new WrappedFS(fs, replacements);

    /// <summary>Go: <c>wrapvfs.wrappedFS</c>.</summary>
    private sealed class WrappedFS(IFS fs, Replacements replacements) : IFS
    {
        public CaseSensitivity CaseSensitivity() => replacements.CaseSensitivity is { } f ? f() : fs.CaseSensitivity();

        public bool FileExists(RootedFilePath path) => replacements.FileExists is { } f ? f(path) : fs.FileExists(path);

        public (string contents, bool ok) ReadFile(RootedFilePath path) => replacements.ReadFile is { } f ? f(path) : fs.ReadFile(path);

        public Exception? WriteFile(RootedFilePath path, string data) => replacements.WriteFile is { } f ? f(path, data) : fs.WriteFile(path, data);

        public Exception? AppendFile(RootedFilePath path, string data) => replacements.AppendFile is { } f ? f(path, data) : fs.AppendFile(path, data);

        public Exception? Remove(RootedPath path) => replacements.Remove is { } f ? f(path) : fs.Remove(path);

        public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime) =>
            replacements.Chtimes is { } f ? f(path, aTime, mTime) : fs.Chtimes(path, aTime, mTime);

        public bool DirectoryExists(RootedDirectoryPath path) => replacements.DirectoryExists is { } f ? f(path) : fs.DirectoryExists(path);

        public Entries GetAccessibleEntries(RootedDirectoryPath path) =>
            replacements.GetAccessibleEntries is { } f ? f(path) : fs.GetAccessibleEntries(path);

        public IFileInfo? Stat(RootedPath path) => replacements.Stat is { } f ? f(path) : fs.Stat(path);

        public RootedPath Realpath(RootedPath path) => replacements.Realpath is { } f ? f(path) : fs.Realpath(path);
    }
}
