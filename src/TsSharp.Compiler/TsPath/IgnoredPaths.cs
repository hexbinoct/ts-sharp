// Ported from TypeScript v7.1.2: tsc/internal/tspath/ignoredpaths.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;

namespace TsSharp.TsPath;

public static partial class TsPathUtil
{
    internal static readonly string[] IgnoredPaths =
    [
        "/node_modules/.",
        "/.git",
        ".#",
    ];

    // Go's unexported containsIgnoredPath(string); "Internal" because the exported overloads share the name.
    internal static bool ContainsIgnoredPathInternal(string path)
    {
        foreach (string pattern in IgnoredPaths)
        {
            if (path.Contains(pattern, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    public static bool ContainsIgnoredPath(RootedPath path) => ContainsIgnoredPathInternal(path.AsString());

    public static bool ContainsIgnoredDirectory(RootedDirectoryPath directory) => ContainsIgnoredPathInternal(directory.AsString());

    public static bool ContainsIgnoredPathKey(PathKey path) => ContainsIgnoredPathInternal(path.AsString());
}
