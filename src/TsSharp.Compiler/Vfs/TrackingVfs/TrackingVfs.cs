// Ported from TypeScript v7.1.2: tsc/internal/vfs/trackingvfs/trackingvfs.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Collections;
using TsSharp.TsPath;

namespace TsSharp.Vfs.TrackingVfs;

/// <summary>
/// Go: <c>trackingvfs.FS</c> — wraps an <see cref="IFS"/> and records every path accessed via read-like operations,
/// so watch mode knows exactly which files and directories the compiler depended on, including non-existent paths
/// from failed module resolution. Write operations (WriteFile, Remove, Chtimes) are not tracked since they represent
/// outputs, not dependencies.
/// </summary>
public sealed class TrackingFS(IFS inner) : IFS
{
    public IFS Inner { get; } = inner;

    public SyncSet<RootedPath> SeenFiles { get; } = new();

    public (string contents, bool ok) ReadFile(RootedFilePath path)
    {
        SeenFiles.Add(path.AsPath());
        return Inner.ReadFile(path);
    }

    public bool FileExists(RootedFilePath path)
    {
        SeenFiles.Add(path.AsPath());
        return Inner.FileExists(path);
    }

    public CaseSensitivity CaseSensitivity() => Inner.CaseSensitivity();

    public Exception? WriteFile(RootedFilePath path, string data) => Inner.WriteFile(path, data);

    public Exception? AppendFile(RootedFilePath path, string data) => Inner.AppendFile(path, data);

    public Exception? Remove(RootedPath path) => Inner.Remove(path);

    public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => Inner.Chtimes(path, aTime, mTime);

    public bool DirectoryExists(RootedDirectoryPath path)
    {
        SeenFiles.Add(path.AsPath());
        return Inner.DirectoryExists(path);
    }

    public Entries GetAccessibleEntries(RootedDirectoryPath path)
    {
        SeenFiles.Add(path.AsPath());
        return Inner.GetAccessibleEntries(path);
    }

    public IFileInfo? Stat(RootedPath path)
    {
        SeenFiles.Add(path);
        return Inner.Stat(path);
    }

    public RootedPath Realpath(RootedPath path)
    {
        SeenFiles.Add(path);
        return Inner.Realpath(path);
    }
}
