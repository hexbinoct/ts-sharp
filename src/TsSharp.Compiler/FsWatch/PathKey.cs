// Ported from TypeScript v7.1.2: tsc/internal/fswatch/pathkey.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable

namespace TsSharp.FsWatch;

/// <summary>
/// Go: <c>fswatch.PathComparer</c>. PathComparer describes the filename equivalence of a watched volume. Its zero value
/// compares bytes exactly. It is immutable and safe to share.
/// </summary>
public readonly struct PathComparer
{
    internal readonly pathComparer comparer;

    internal PathComparer(pathComparer comparer) => this.comparer = comparer;

    /// <summary>
    /// Key returns a watch-only comparison key, not a filesystem path or a compiler identity. Native Darwin comparers
    /// use the same CoreFoundation folding as the watcher. Other comparers preserve bytes, including malformed UTF-8.
    /// </summary>
    public string Key(string path)
    {
        if (!comparer.ignoreCase || !FsWatchUtil.nativePathFolding)
        {
            return path;
        }
        if (path.Contains('\0'))
        {
            return path;
        }
        string folded = FsWatchUtil.foldNativePath(path);
        if (folded != "")
        {
            return folded;
        }
        // Invalid UTF-8 and NUL-containing names are opaque, not Unicode aliases.
        return path;
    }

    /// <summary>Rebase replaces a matching directory prefix while preserving the spelling and byte boundaries of the remaining event path.</summary>
    public (string path, bool ok) Rebase(string path, string from, string to)
    {
        if (!FsWatchUtil.validUnicode(path) || !FsWatchUtil.validUnicode(from) || path.Contains('\0') || from.Contains('\0'))
        {
            return default(pathComparer).rebase(path, from, to);
        }
        return comparer.rebase(path, from, to);
    }
}

public static partial class FsWatchUtil
{
    /// <summary>NativePathComparisonAvailable reports whether this platform implements the native watch-name comparison. Volume sensitivity is queried separately.</summary>
    public static bool NativePathComparisonAvailable => nativePathFolding;

    /// <summary>UTF16: Go's utf8.ValidString; a .NET string is invalid only with unpaired surrogates.</summary>
    internal static bool validUnicode(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1]))
                {
                    return false;
                }
                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return false;
            }
        }
        return true;
    }
}
