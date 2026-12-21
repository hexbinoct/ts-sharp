// SHIM (lane tsoptions): stands for the vfs lane's port of tsc/internal/vfs/vfsmatch (namespace and names guessed from
// that lane's conventions: TsSharp.Vfs.VfsMatch, VfsMatchUtil). Delete when the real one lands on main.
// Ported from TypeScript v7.1.2: tsc/internal/vfs/vfsmatch/vfsmatch.go (signatures; bodies not ported here)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.TsPath;

namespace TsSharp.Vfs.VfsMatch;

/// <summary>Go: <c>vfsmatch.Usage</c>.</summary>
public enum Usage : sbyte
{
    Files = 0,
    Directories = 1,
    Exclude = 2,
    ContentMapperInclude = 3,
}

/// <summary>Go: <c>vfsmatch.SpecMatcher</c>.</summary>
public sealed partial class SpecMatcher
{
    public bool MatchString(string path) => throw new NotImplementedException("port: vfs/vfsmatch/vfsmatch.go:MatchString (needs vfs lane)");

    public bool MatchFileName(RootedFilePath path) => MatchString(path.AsString());

    public int MatchIndex(string path) => throw new NotImplementedException("port: vfs/vfsmatch/vfsmatch.go:MatchIndex (needs vfs lane)");

    public int MatchFileNameIndex(RootedFilePath path) => MatchIndex(path.AsString());
}

public static partial class VfsMatchUtil
{
    /// <summary>Go: <c>vfsmatch.UnlimitedDepth</c>.</summary>
    public const int UnlimitedDepth = int.MaxValue;

    /// <summary>Go: <c>vfsmatch.ReadDirectory[tspath.PathPattern]</c>.</summary>
    public static RootedFilePath[] ReadDirectory(IFS host, RootedDirectoryPath path, string[]? extensions, PathPattern[]? excludes, PathPattern[]? includes, int depth) =>
        throw new NotImplementedException("port: vfs/vfsmatch/vfsmatch.go:ReadDirectory (needs vfs lane)");

    /// <summary>Go: <c>vfsmatch.ReadDirectorySingleThreaded[tspath.PathPattern]</c>.</summary>
    public static RootedFilePath[] ReadDirectorySingleThreaded(IFS host, RootedDirectoryPath path, string[]? extensions, PathPattern[]? excludes, PathPattern[]? includes, int depth) =>
        throw new NotImplementedException("port: vfs/vfsmatch/vfsmatch.go:ReadDirectorySingleThreaded (needs vfs lane)");

    /// <summary>Go: <c>vfsmatch.IsImplicitGlob</c>.</summary>
    public static bool IsImplicitGlob(string lastPathComponent) => lastPathComponent.AsSpan().IndexOfAny(".*?") < 0;

    /// <summary>Go: <c>vfsmatch.NewSpecMatcher[tspath.PathPattern]</c>.</summary>
    public static SpecMatcher? NewSpecMatcher(PathPattern[]? specs, RootedDirectoryPath basePath, Usage usage, CaseSensitivity caseSensitivity)
    {
        if (specs is null || specs.Length == 0)
        {
            return null;
        }
        throw new NotImplementedException("port: vfs/vfsmatch/vfsmatch.go:NewSpecMatcher (needs vfs lane)");
    }

    /// <summary>Go: <c>vfsmatch.NewSpecMatcher[string]</c>.</summary>
    public static SpecMatcher? NewSpecMatcher(string[]? specs, RootedDirectoryPath basePath, Usage usage, CaseSensitivity caseSensitivity)
    {
        if (specs is null || specs.Length == 0)
        {
            return null;
        }
        throw new NotImplementedException("port: vfs/vfsmatch/vfsmatch.go:NewSpecMatcher (needs vfs lane)");
    }
}
