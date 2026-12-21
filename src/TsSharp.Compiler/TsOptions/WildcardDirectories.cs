// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/wildcarddirectories.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsMatch;

namespace TsSharp.TsOptions;

/// <summary>Go: <c>wildcardDirectoryMatch</c> — the result of a wildcard directory match.</summary>
internal readonly record struct WildcardDirectoryMatch(RootedDirectoryPath Path, bool Recursive);

public static partial class TsOptionsUtil
{
    /// <summary>Go: <c>getWildcardDirectories[string]</c>.</summary>
    internal static Dictionary<RootedDirectoryPath, bool>? GetWildcardDirectories(string[]? include, string[]? exclude, RootedDirectoryPath currentDirectory, CaseSensitivity caseSensitivity) =>
        GetWildcardDirectories(
            CoreUtil.Map(include, static (string s) => TsPathUtil.ToPathPattern(s)),
            CoreUtil.Map(exclude, static (string s) => TsPathUtil.ToPathPattern(s)),
            currentDirectory,
            caseSensitivity);

    /// <summary>Go: <c>getWildcardDirectories[tspath.PathPattern]</c>.</summary>
    internal static Dictionary<RootedDirectoryPath, bool>? GetWildcardDirectories(PathPattern[]? include, PathPattern[]? exclude, RootedDirectoryPath currentDirectory, CaseSensitivity caseSensitivity)
    {
        // We watch a directory recursively if it contains a wildcard anywhere in a directory segment
        // of the pattern:
        //
        //  /a/b/**/d   - Watch /a/b recursively to catch changes to any d in any subfolder recursively
        //  /a/b/*/d    - Watch /a/b recursively to catch any d in any immediate subfolder, even if a new subfolder is added
        //  /a/b        - Watch /a/b recursively to catch changes to anything in any recursive subfoler
        //
        // We watch a directory without recursion if it contains a wildcard in the file segment of
        // the pattern:
        //
        //  /a/b/*      - Watch /a/b directly to catch any new file
        //  /a/b/a?z    - Watch /a/b directly to catch any new file matching a?z

        if (include is null || include.Length == 0)
        {
            return null;
        }

        SpecMatcher? excludeMatcher = VfsMatchUtil.NewSpecMatcher(exclude, currentDirectory, Usage.UsageExclude, caseSensitivity);

        var wildcardDirectories = new Dictionary<RootedDirectoryPath, bool>();
        var wildCardKeyToPath = new Dictionary<PathKey, RootedDirectoryPath>();

        var recursiveKeys = new List<PathKey>();

        foreach (PathPattern file in include)
        {
            string spec = TsPathUtil.NormalizePath(TsPathUtil.CombinePaths(currentDirectory.AsString(), file.AsString()));
            if (excludeMatcher is not null && excludeMatcher.MatchString(spec))
            {
                continue;
            }

            WildcardDirectoryMatch? match = GetWildcardDirectoryFromSpec(spec);
            if (match is { } m)
            {
                RootedDirectoryPath path = m.Path;
                if (path.IsEmpty)
                {
                    path = TsPathUtil.RootedDirectoryPathFromNormalized(spec[..TsPathUtil.GetRootLength(spec)]);
                }
                PathKey key = caseSensitivity.PathKey(path.AsPath());
                bool recursive = m.Recursive;

                bool existsPath = wildCardKeyToPath.TryGetValue(key, out RootedDirectoryPath existingPath);
                bool existingRecursive = false;

                if (existsPath)
                {
                    wildcardDirectories.TryGetValue(existingPath, out existingRecursive);
                }

                if (!existsPath || (!existingRecursive && recursive))
                {
                    RootedDirectoryPath pathToUse = path;
                    if (existsPath)
                    {
                        pathToUse = existingPath;
                    }
                    wildcardDirectories[pathToUse] = recursive;

                    if (!existsPath)
                    {
                        wildCardKeyToPath[key] = path;
                    }

                    if (recursive)
                    {
                        recursiveKeys.Add(key);
                    }
                }
            }

            // Remove any subpaths under an existing recursively watched directory
            // (Go deletes while ranging over the map; collect first, the result is order-independent).
            List<RootedDirectoryPath>? toDelete = null;
            foreach (RootedDirectoryPath path in wildcardDirectories.Keys)
            {
                foreach (PathKey recursiveKey in recursiveKeys)
                {
                    PathKey key = caseSensitivity.PathKey(path.AsPath());
                    if (key != recursiveKey && recursiveKey.ContainsPath(key))
                    {
                        (toDelete ??= []).Add(path);
                    }
                }
            }
            if (toDelete is not null)
            {
                foreach (RootedDirectoryPath path in toDelete)
                {
                    wildcardDirectories.Remove(path);
                }
            }
        }

        return wildcardDirectories;
    }

    internal static WildcardDirectoryMatch? GetWildcardDirectoryFromSpec(string spec)
    {
        // Find the first occurrence of a wildcard character
        ReadOnlySpan<char> s = spec;
        int firstWildcard = s.IndexOfAny('*', '?');
        if (firstWildcard != -1)
        {
            // Find the last directory separator before the wildcard
            int lastSepBeforeWildcard = s[..firstWildcard].LastIndexOf(TsPathUtil.DirectorySeparator);
            if (lastSepBeforeWildcard != -1)
            {
                RootedDirectoryPath path = default;
                if (lastSepBeforeWildcard > 0)
                {
                    path = TsPathUtil.RootedDirectoryPathFromAbsolute(spec[..lastSepBeforeWildcard]);
                }
                int lastDirectorySeparatorIndex = s.LastIndexOf(TsPathUtil.DirectorySeparator);

                // Determine if this should be watched recursively:
                // recursive if the wildcard appears in a directory segment (not just the final file segment)
                bool recursive = firstWildcard < lastDirectorySeparatorIndex;

                return new WildcardDirectoryMatch(path, recursive);
            }
        }

        int lastSep = s.LastIndexOf(TsPathUtil.DirectorySeparator);
        if (lastSep >= 0)
        {
            string lastSegment = spec[(lastSep + 1)..];
            if (VfsMatchUtil.IsImplicitGlob(lastSegment))
            {
                RootedDirectoryPath path = TsPathUtil.RootedDirectoryPathFromAbsolute(TsPathUtil.RemoveTrailingDirectorySeparator(spec));
                return new WildcardDirectoryMatch(path, true);
            }
        }

        return null;
    }
}
