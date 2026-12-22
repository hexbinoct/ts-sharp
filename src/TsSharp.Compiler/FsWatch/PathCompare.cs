// Ported from TypeScript v7.1.2: tsc/internal/fswatch/pathcompare.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// UTF16: Go compares UTF-8 bytes; the port compares UTF-16 units. ASCII handling is identical (every non-ASCII code
// point has all units >= 0x80 in both encodings), and the Unicode paths compare whole components.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Core;

namespace TsSharp.FsWatch;

/// <summary>Go: <c>pathComparer</c>.</summary>
internal readonly record struct pathComparer(bool ignoreCase)
{
    internal comparisonPath prepare(string path)
    {
        var p = new comparisonPath { path = path };
        if (ignoreCase && FsWatchUtil.nativePathFolding)
        {
            p.fold();
        }
        return p;
    }

    /// <summary>suffix returns the part of path below root, respecting directory boundaries.</summary>
    internal (string suffix, bool ok) suffix(string root, string path)
    {
        var p = new comparisonPath { path = path };
        return suffixPrepared(new comparisonPath { path = root }, p);
    }

    internal (string suffix, bool ok) suffixPrepared(comparisonPath root, comparisonPath path)
    {
        if (FsWatchUtil.isInDirectoryOrSelf(root.path, path.path))
        {
            return (path.path[root.path.Length..], true);
        }
        if (!ignoreCase || root.path == "")
        {
            return ("", false);
        }
        var (suffix, ok, unicode) = FsWatchUtil.pathSuffixASCII(root.path, path.path);
        if (!unicode)
        {
            return (suffix, ok);
        }
        return suffixUnicode(root, path);
    }

    internal (string suffix, bool ok) suffixUnicode(comparisonPath root, comparisonPath path)
    {
        if (!FsWatchUtil.nativePathFolding)
        {
            return FsWatchUtil.pathSuffixFoldUnicode(root.path, path.path);
        }
        string a = root.fold(), b = path.fold();
        if (a == "" || b == "")
        {
            // CFString cannot represent invalid UTF-8. Retain the simple-fold
            // behavior for malformed paths rather than truncating or losing bytes.
            return FsWatchUtil.pathSuffixFoldUnicode(root.path, path.path);
        }
        if (!FsWatchUtil.isInDirectoryOrSelf(a, b))
        {
            return ("", false);
        }
        if (a == b)
        {
            return ("", true);
        }
        // Folding and canonical normalization preserve separators, but not byte
        // lengths. Find the matching boundary in the original event, not its fold.
        int offset = 0;
        int separators = 0;
        foreach (char ch in root.path)
        {
            if (ch == '/')
            {
                separators++;
            }
        }
        bool trailingSeparator = root.path[^1] == '/';
        if (!trailingSeparator)
        {
            separators++;
        }
        for (int s = 0; s < separators; s++)
        {
            int i = path.path.IndexOf('/', offset);
            if (i < 0)
            {
                throw new InvalidOperationException("fswatch: folded path lost a directory boundary");
            }
            offset = i + 1;
        }
        if (trailingSeparator)
        {
            return (path.path[offset..], true);
        }
        return (path.path[(offset - 1)..], true);
    }

    internal bool contains(string root, string path) => suffix(root, path).ok;

    internal (string path, bool ok) rebase(string path, string from, string to)
    {
        var p = new comparisonPath { path = path };
        return rebasePrepared(p, new comparisonPath { path = from }, to);
    }

    internal (string path, bool ok) rebasePrepared(comparisonPath path, comparisonPath from, string to)
    {
        if (FsWatchUtil.isInDirectoryOrSelf(from.path, path.path))
        {
            return (FsWatchUtil.rebasePath(path.path, from.path, to), true);
        }
        if (!ignoreCase || from.path == "")
        {
            return ("", false);
        }
        var (suffix, ok, unicode) = FsWatchUtil.pathSuffixASCII(from.path, path.path);
        if (unicode)
        {
            (suffix, ok) = suffixUnicode(from, path);
        }
        if (!ok)
        {
            return ("", false);
        }
        return (FsWatchUtil.joinPathSuffix(to, suffix), true);
    }
}

/// <summary>
/// Go: <c>comparisonPath</c>. Watch roots are prepared before publication and are immutable thereafter. Event paths
/// are local to one routing operation and folded only on demand. A class here: Go passes it by pointer to fold lazily.
/// </summary>
internal sealed class comparisonPath
{
    internal string path = "";
    internal string folded = "";
    internal bool ready;
    internal comparisonCache cache;

    internal comparisonPath Clone() => new() { path = path, folded = folded, ready = ready, cache = cache };

    internal string fold()
    {
        if (!ready)
        {
            if (cache != null)
            {
                if (cache.m != null && cache.m.TryGetValue(path, out var cachedFold))
                {
                    folded = cachedFold;
                    ready = true;
                    return cachedFold;
                }
            }
            folded = FsWatchUtil.foldNativePath(path);
            ready = true;
            if (cache != null)
            {
                cache.m ??= new Dictionary<string, string>(StringComparer.Ordinal);
                cache.m[path] = folded;
            }
        }
        return folded;
    }
}

/// <summary>
/// Go: <c>comparisonCache</c>. Shared only within a synchronous callback/termination pass, never published to a
/// subscriber or stored on a watch.
/// </summary>
internal sealed class comparisonCache
{
    internal Dictionary<string, string> m;
}

public static partial class FsWatchUtil
{
    /// <summary>
    /// The third result requests Unicode comparison; an ASCII rejection must not reject an expanding alias just because
    /// the other spelling is ASCII.
    /// </summary>
    internal static (string suffix, bool ok, bool unicode) pathSuffixASCII(string root, string path)
    {
        const char runeSelf = (char)0x80;
        int i = 0;
        // Skip shared prefixes a word at a time, which is common when routing an
        // event past sibling watches.
        while (i + 8 <= root.Length && i + 8 <= path.Length && root.AsSpan(i, 8).SequenceEqual(path.AsSpan(i, 8)))
        {
            i += 8;
        }
        for (; i < root.Length && i < path.Length; i++)
        {
            char a = root[i], b = path[i];
            if (a >= runeSelf || b >= runeSelf)
            {
                return ("", false, true);
            }
            if (a == b)
            {
                continue;
            }
            a = (char)(a | 0x20);
            b = (char)(b | 0x20);
            if (a != b || a < 'a' || a > 'z')
            {
                return ("", false, false);
            }
        }
        if (i == root.Length && (i == path.Length || path[i] == '/'))
        {
            return (path[i..], true, false);
        }
        return ("", false, (i < root.Length && root[i] >= runeSelf) || (i < path.Length && path[i] >= runeSelf));
    }

    /// <summary>
    /// Comparing the remaining components avoids assuming case-equivalent UTF-8 strings have the same byte length (for
    /// example, s and long s).
    /// </summary>
    internal static (string suffix, bool ok) pathSuffixFoldUnicode(string root, string path)
    {
        while (true)
        {
            var (rootPart, rootRest, rootMore) = cut(root, '/');
            var (pathPart, pathRest, pathMore) = cut(path, '/');
            if (!StringUtil.EqualFold(rootPart, pathPart))
            {
                return ("", false);
            }
            if (!rootMore)
            {
                if (pathMore)
                {
                    return (path[pathPart.Length..], true);
                }
                return ("", true);
            }
            if (!pathMore)
            {
                return ("", false);
            }
            root = rootRest;
            path = pathRest;
        }

        static (string before, string after, bool found) cut(string s, char sep)
        {
            int i = s.IndexOf(sep);
            if (i < 0)
            {
                return (s, "", false);
            }
            return (s[..i], s[(i + 1)..], true);
        }
    }
}
