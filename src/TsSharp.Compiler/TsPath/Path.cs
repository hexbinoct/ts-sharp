// Ported from TypeScript v7.1.2: tsc/internal/tspath/path.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using TsSharp.Core;

namespace TsSharp.TsPath;

public static partial class TsPathUtil
{
    // Internally, we represent paths as strings with '/' as the directory separator.
    // When we make system calls (eg: LanguageServiceHost.getDirectory()),
    // we expect the host to correctly handle paths in our specified format.
    public const char DirectorySeparator = '/';
    internal const string UrlSchemeSeparator = "://";

    /// <summary>Go: the package-level constant <c>tspath.CaseInsensitive</c> (for <c>using static</c> callers).</summary>
    public const CaseSensitivity CaseInsensitive = CaseSensitivity.CaseInsensitive;

    /// <summary>Go: the package-level constant <c>tspath.CaseSensitive</c> (for <c>using static</c> callers).</summary>
    public const CaseSensitivity CaseSensitive = CaseSensitivity.CaseSensitive;

    //// Path Tests

    // Determines whether a byte corresponds to `/` or `\`.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsAnyDirectorySeparator(char ch) => ch == '/' || ch == '\\';

    // Determines whether a path starts with a URL scheme (e.g. starts with `http://`, `ftp://`, `file://`, etc.).
    public static bool IsUrl(string path) => GetEncodedRootLength(path) < 0;

    // Determines whether a path is an absolute disk path (e.g. starts with `/`, or a dos path
    // like `c:`, `c:\` or `c:/`).
    public static bool IsRootedDiskPath(string path) => GetEncodedRootLength(path) > 0;

    /// <summary>
    /// IsDynamicFileName returns true if the file name represents a dynamic/virtual file
    /// that doesn't exist on disk (e.g., untitled files with paths like "^/untitled/...").
    /// </summary>
    public static bool IsDynamicFileName(string fileName) => fileName.StartsWith("^/", StringComparison.Ordinal);

    /// <summary>
    /// Determines whether a path starts with an absolute path component (i.e. `/`, `c:/`, `file://`, etc.).
    /// <code>
    /// // POSIX
    /// PathIsAbsolute("/path/to/file.ext") === true
    /// // DOS
    /// PathIsAbsolute("c:/path/to/file.ext") === true
    /// // URL
    /// PathIsAbsolute("file:///path/to/file.ext") === true
    /// // Non-absolute
    /// PathIsAbsolute("path/to/file.ext") === false
    /// PathIsAbsolute("./path/to/file.ext") === false
    /// </code>
    /// </summary>
    public static bool PathIsAbsolute(string path) => GetEncodedRootLength(path) != 0;

    public static bool HasTrailingDirectorySeparator(string path) =>
        path.Length > 0 && IsAnyDirectorySeparator(path[^1]);

    /// <summary>
    /// Combines paths. If a path is absolute, it replaces any previous path. Relative paths are not simplified.
    /// <code>
    /// // Non-rooted
    /// CombinePaths("path", "to", "file.ext") === "path/to/file.ext"
    /// CombinePaths("path", "dir", "..", "to", "file.ext") === "path/dir/../to/file.ext"
    /// // POSIX
    /// CombinePaths("/path", "to", "file.ext") === "/path/to/file.ext"
    /// CombinePaths("/path", "/to", "file.ext") === "/to/file.ext"
    /// // DOS
    /// CombinePaths("c:/path", "to", "file.ext") === "c:/path/to/file.ext"
    /// CombinePaths("c:/path", "c:/to", "file.ext") === "c:/to/file.ext"
    /// // URL
    /// CombinePaths("file:///path", "to", "file.ext") === "file:///path/to/file.ext"
    /// CombinePaths("file:///path", "file:///to", "file.ext") === "file:///to/file.ext"
    /// </code>
    /// </summary>
    public static string CombinePaths(string firstPath, params ReadOnlySpan<string> paths)
    {
        // TODO (drosen): There is potential for a fast path here.
        // In the case where we find the last absolute path and just path.Join from there.
        firstPath = NormalizeSlashes(firstPath);
        if (paths.Length == 0)
        {
            return firstPath;
        }

        // PERF: Go writes into a strings.Builder and keeps a `start` offset so that "setting" the result is an
        // append followed by a re-slice. We do the same in one exact-size char buffer (each trailing path adds at
        // most one separator), normalizing slashes in place instead of allocating NormalizeSlashes copies.
        int size = firstPath.Length + paths.Length;
        foreach (string p in paths)
        {
            size += p.Length;
        }

        char[]? rented = null;
        Span<char> buffer = size <= 512 ? stackalloc char[512] : (rented = ArrayPool<char>.Shared.Rent(size));
        try
        {
            firstPath.CopyTo(buffer);
            int length = firstPath.Length;

            // To provide a way to "set" the path, keep track of the start and then slice.
            int start = 0;

            foreach (string p in paths)
            {
                if (p.Length == 0)
                {
                    continue;
                }
                // trailingPath = NormalizeSlashes(trailingPath), written at the end of the buffer; it either
                // becomes the new result (start moves) or is appended (after an optional separator).
                bool resultIsEmpty = length == start;
                int writeAt = length;
                bool needsSeparator = false;
                if (!resultIsEmpty && !IsAnyDirectorySeparator(buffer[length - 1]))
                {
                    needsSeparator = true;
                    writeAt++;
                }
                Span<char> trailing = buffer.Slice(writeAt, p.Length);
                p.CopyTo(trailing);
                trailing.Replace('\\', '/');
                bool trailingPathIsRooted = !resultIsEmpty && GetRootLength(trailing) != 0;
                if (resultIsEmpty || trailingPathIsRooted)
                {
                    // `trailingPath` is absolute.
                    start = writeAt;
                    length = writeAt + p.Length;
                }
                else
                {
                    if (needsSeparator)
                    {
                        buffer[length] = DirectorySeparator;
                    }
                    length = writeAt + p.Length;
                }
            }
            return start == 0 && length == firstPath.Length ? firstPath : new string(buffer[start..length]);
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    public static string[] GetPathComponents(string path)
    {
        path = NormalizeSlashes(path);
        return PathComponents(path, GetRootLength(path));
    }

    internal static string[] ResolvePathComponents(string path, string currentDirectory)
    {
        path = CombinePaths(currentDirectory, path);
        return PathComponents(path, GetRootLength(path));
    }

    internal static string[] PathComponents(string path, int rootLength)
    {
        string root = path[..rootLength];
        // rest := strings.Split(path[rootLength:], "/"), minus a trailing empty element, prefixed by root.
        ReadOnlySpan<char> restText = path.AsSpan(rootLength);
        int count = restText.Count('/') + 1;
        bool dropLast = restText.Length == 0 || restText[^1] == '/';
        if (dropLast)
        {
            count--;
        }
        string[] result = new string[1 + count];
        result[0] = root;
        int index = 1;
        int segmentStart = rootLength;
        for (int i = rootLength; i < path.Length && index <= count; i++)
        {
            if (path[i] == '/')
            {
                result[index++] = path[segmentStart..i];
                segmentStart = i + 1;
            }
        }
        if (index <= count)
        {
            result[index] = path[segmentStart..];
        }
        return result;
    }

    public static bool IsVolumeCharacter(char ch) => ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    internal static int GetFileUrlVolumeSeparatorEnd(ReadOnlySpan<char> url, int start)
    {
        if (url.Length <= start)
        {
            return -1;
        }
        char ch0 = url[start];
        if (ch0 == ':')
        {
            return start + 1;
        }
        if (ch0 == '%' && url.Length > start + 2 && url[start + 1] == '3')
        {
            char ch2 = url[start + 2];
            if (ch2 == 'a' || ch2 == 'A')
            {
                return start + 3;
            }
        }
        return -1;
    }

    public static int GetEncodedRootLength(string path) => GetEncodedRootLength(path.AsSpan());

    /// <inheritdoc cref="GetEncodedRootLength(string)"/>
    // UTF16: every test below compares single units with ASCII characters (or ASCII substrings), and ASCII bytes
    // never occur inside multi-byte UTF-8 sequences, so UTF-16 offsets are exactly as meaningful as Go's byte offsets.
    public static int GetEncodedRootLength(ReadOnlySpan<char> path)
    {
        int ln = path.Length;
        if (ln == 0)
        {
            return 0;
        }
        char ch0 = path[0];

        // POSIX or UNC
        if (ch0 == '/' || ch0 == '\\')
        {
            if (ln == 1 || path[1] != ch0)
            {
                return 1; // POSIX: "/" (or non-normalized "\")
            }

            const int offset = 2;
            int p1 = path[offset..].IndexOf(ch0);
            if (p1 < 0)
            {
                return ln; // UNC: "//server" or "\\server"
            }

            return p1 + offset + 1; // UNC: "//server/" or "\\server\"
        }

        // DOS
        if (IsVolumeCharacter(ch0) && ln > 1 && path[1] == ':')
        {
            if (ln == 2)
            {
                return 2; // DOS: "c:" (but not "c:d")
            }
            char ch2 = path[2];
            if (ch2 == '/' || ch2 == '\\')
            {
                return 3; // DOS: "c:/" or "c:\"
            }
        }

        // Untitled paths (e.g., "^/untitled/ts-nul-authority/Untitled-1")
        if (ch0 == '^' && ln > 1 && path[1] == '/')
        {
            if (path.StartsWith(DynamicURIFileNamePrefix))
            {
                int dynamicSchemeEnd = path[DynamicURIFileNamePrefix.Length..].IndexOf('/');
                if (dynamicSchemeEnd != -1)
                {
                    int dynamicAuthorityStart = DynamicURIFileNamePrefix.Length + dynamicSchemeEnd + 1;
                    int dynamicAuthorityEnd = path[dynamicAuthorityStart..].IndexOf('/');
                    if (dynamicAuthorityEnd != -1)
                    {
                        return dynamicAuthorityStart + dynamicAuthorityEnd + 1;
                    }
                    return ~ln;
                }
            }
            return 2; // Untitled: "^/"
        }

        // URL
        int schemeEnd = path.IndexOf(UrlSchemeSeparator);
        if (schemeEnd != -1)
        {
            int authorityStart = schemeEnd + UrlSchemeSeparator.Length;
            int authorityLength = path[authorityStart..].IndexOf('/');
            if (authorityLength != -1)
            { // URL: "file:///", "file://server/", "file://server/path"
                int authorityEnd = authorityStart + authorityLength;

                // For local "file" URLs, include the leading DOS volume (if present).
                // Per https://www.ietf.org/rfc/rfc1738.txt, a host of "" or "localhost" is a
                // special case interpreted as "the machine from which the URL is being interpreted".
                ReadOnlySpan<char> scheme = path[..schemeEnd];
                ReadOnlySpan<char> authority = path[authorityStart..authorityEnd];
                if (StringUtil.EqualFold(scheme, "file") &&
                    (authority.IsEmpty || StringUtil.EqualFold(authority, "localhost")) &&
                    (path.Length > authorityEnd + 2) &&
                    IsVolumeCharacter(path[authorityEnd + 1]))
                {
                    int volumeSeparatorEnd = GetFileUrlVolumeSeparatorEnd(path, authorityEnd + 2);
                    if (volumeSeparatorEnd != -1)
                    {
                        if (volumeSeparatorEnd == path.Length)
                        {
                            // URL: "file:///c:", "file://localhost/c:", "file:///c$3a", "file://localhost/c%3a"
                            // but not "file:///c:d" or "file:///c%3ad"
                            return ~volumeSeparatorEnd;
                        }
                        if (path[volumeSeparatorEnd] == '/')
                        {
                            // URL: "file:///c:/", "file://localhost/c:/", "file:///c%3a/", "file://localhost/c%3a/"
                            return ~(volumeSeparatorEnd + 1);
                        }
                    }
                }
                return ~(authorityEnd + 1); // URL: "file://server/", "http://server/"
            }
            return ~ln; // URL: "file://server", "http://server"
        }

        // relative
        return 0;
    }

    public static int GetRootLength(string path) => GetRootLength(path.AsSpan());

    /// <inheritdoc cref="GetRootLength(string)"/>
    public static int GetRootLength(ReadOnlySpan<char> path)
    {
        int rootLength = GetEncodedRootLength(path);
        if (rootLength < 0)
        {
            return ~rootLength;
        }
        return rootLength;
    }

    public static string GetDirectoryPath(string path) => GetDirectoryPathFromNormalized(NormalizeSlashes(path));

    internal static string GetDirectoryPathFromNormalized(string path)
    {
        // If the path provided is itself a root, then return it.
        int rootLength = GetRootLength(path);
        if (rootLength == path.Length)
        {
            return path;
        }

        // return the leading portion of the path up to the last (non-terminal) directory separator
        // but not including any trailing directory separator.
        path = RemoveTrailingDirectorySeparator(path);
        return path[..Math.Max(rootLength, path.LastIndexOf('/'))];
    }

    public static string GetPathFromPathComponents(ReadOnlySpan<string> pathComponents)
    {
        if (pathComponents.Length == 0)
        {
            return "";
        }

        string root = pathComponents[0];
        if (root != "")
        {
            root = EnsureTrailingDirectorySeparator(root);
        }

        return string.Concat(root, string.Join("/", pathComponents[1..]));
    }

    public static string NormalizeSlashes(string path) => path.Replace('\\', '/');

    internal static string[] ReducePathComponents(ReadOnlySpan<string> components)
    {
        if (components.Length == 0)
        {
            return [];
        }
        // PERF: Go appends to a fresh slice; the result is never longer than the input, so fill an array of
        // the input's length and trim it.
        string[] reduced = new string[components.Length];
        reduced[0] = components[0];
        int count = 1;
        for (int i = 1; i < components.Length; i++)
        {
            string component = components[i];
            if (component == "")
            {
                continue;
            }
            if (component == ".")
            {
                continue;
            }
            if (component == "..")
            {
                if (count > 1)
                {
                    if (reduced[count - 1] != "..")
                    {
                        count--;
                        continue;
                    }
                }
                else if (reduced[0] != "")
                {
                    continue;
                }
            }
            reduced[count++] = component;
        }
        if (count != reduced.Length)
        {
            Array.Resize(ref reduced, count);
        }
        return reduced;
    }

    /// <summary>
    /// Combines and resolves paths. If a path is absolute, it replaces any previous path. Any
    /// `.` and `..` path components are resolved. Trailing directory separators are preserved.
    /// <code>
    /// resolvePath("/path", "to", "file.ext") == "path/to/file.ext"
    /// resolvePath("/path", "to", "file.ext/") == "path/to/file.ext/"
    /// resolvePath("/path", "dir", "..", "to", "file.ext") == "path/to/file.ext"
    /// </code>
    /// </summary>
    public static string ResolvePath(string path, params ReadOnlySpan<string> paths)
    {
        string combinedPath;
        if (paths.Length > 0)
        {
            combinedPath = CombinePaths(path, paths);
        }
        else
        {
            combinedPath = NormalizeSlashes(path);
        }
        return NormalizePath(combinedPath);
    }

    public static string ResolvePathWithoutTrailingDirectorySeparator(string path, params ReadOnlySpan<string> paths)
    {
        string resolved = ResolvePath(path, paths);
        if (resolved.Length > GetRootLength(resolved))
        {
            return RemoveTrailingDirectorySeparator(resolved);
        }
        return resolved;
    }

    public static string[] GetNormalizedPathComponents(string path, string currentDirectory)
    {
        string combined = CombinePaths(currentDirectory, path);
        return GetNormalizedPathComponentsFromCombined(combined);
    }

    internal static string[] GetNormalizedPathComponentsFromCombined(string path)
    {
        int rootLength = GetRootLength(path);
        // Always include the root component (empty string for relative paths).
        List<string> components = new(8) { path[..rootLength] };

        for (int i = rootLength; i < path.Length;)
        {
            // Skip directory separators (handles consecutive separators and trailing '/').
            while (i < path.Length && path[i] == '/')
            {
                i++;
            }
            if (i >= path.Length)
            {
                break;
            }

            int start = i;
            while (i < path.Length && path[i] != '/')
            {
                i++;
            }
            string component = path[start..i];

            if (component == "" || component == ".")
            {
                continue;
            }
            if (component == "..")
            {
                if (components.Count > 1)
                {
                    if (components[^1] != "..")
                    {
                        components.RemoveAt(components.Count - 1);
                        continue;
                    }
                }
                else if (components[0] != "")
                {
                    // If this is an absolute path, we can't go above the root.
                    continue;
                }
            }

            components.Add(component);
        }

        return components.ToArray();
    }

    public static string GetNormalizedAbsolutePath(string fileName, RootedDirectoryPath currentDirectory)
    {
        int rootLength = GetRootLength(fileName);
        if (rootLength == 0 && !currentDirectory.IsEmpty)
        {
            fileName = CombinePaths(currentDirectory.AsString(), fileName);
        }
        else
        {
            // CombinePaths normalizes slashes, so not necessary in other branch
            fileName = NormalizeSlashes(fileName);
        }
        return GetNormalizedAbsolutePathFromNormalizedSlashes(fileName);
    }

    internal static string GetNormalizedAbsolutePathFromDirectory(string fileName, RootedDirectoryPath currentDirectory)
    {
        int rootLength = GetRootLength(fileName);
        if (rootLength == 0 && !currentDirectory.IsEmpty)
        {
            if (fileName == "")
            {
                fileName = currentDirectory.AsString();
            }
            else
            {
                fileName = AppendPathToDirectory(currentDirectory, NormalizeSlashes(fileName));
            }
        }
        else
        {
            // CombinePaths normalizes slashes, so not necessary in other branch
            fileName = NormalizeSlashes(fileName);
        }
        return GetNormalizedAbsolutePathFromNormalizedSlashes(fileName);
    }

    internal static string GetNormalizedAbsolutePathFromNormalizedSlashes(string fileName)
    {
        int rootLength = GetRootLength(fileName);
        (string simpleNormalized, bool ok) = SimpleNormalizePath(fileName);
        if (ok)
        {
            int simpleLength = simpleNormalized.Length;
            if (simpleLength > rootLength)
            {
                return RemoveTrailingDirectorySeparator(simpleNormalized);
            }
            if (simpleLength == rootLength && rootLength != 0)
            {
                return EnsureTrailingDirectorySeparator(simpleNormalized);
            }
            return simpleNormalized;
        }

        // PERF: Go keeps `normalized` as a string built from substrings of fileName and `+=`. We keep it in a
        // char buffer (`normalized`), so re-slicing is a length change and appends do not allocate.
        int length = fileName.Length;
        ReadOnlySpan<char> text = fileName;
        // `normalized` is only initialized once `fileName` is determined to be non-normalized.
        // `changed` is set at the same time.
        PathCharBuffer normalized = new(stackalloc char[256]);
        try
        {
            bool changed = false;
            int segmentStart;
            int index = rootLength;
            int normalizedUpTo = index;
            bool seenNonDotDotSegment = rootLength != 0;
            while (index < length)
            {
                // At beginning of segment
                segmentStart = index;
                char ch = text[index];
                while (ch == '/')
                {
                    index++;
                    if (index < length)
                    {
                        ch = text[index];
                    }
                    else
                    {
                        break;
                    }
                }
                if (index > segmentStart)
                {
                    // Seen superfluous separator
                    if (!changed)
                    {
                        normalized.Set(text[..Math.Max(rootLength, segmentStart - 1)]);
                        changed = true;
                    }
                    if (index == length)
                    {
                        break;
                    }
                    segmentStart = index;
                }
                // Past any superfluous separators
                int segmentEnd = text[(index + 1)..].IndexOf('/');
                if (segmentEnd == -1)
                {
                    segmentEnd = length;
                }
                else
                {
                    segmentEnd += index + 1;
                }
                int segmentLength = segmentEnd - segmentStart;
                if (segmentLength == 1 && text[index] == '.')
                {
                    // "." segment (skip)
                    if (!changed)
                    {
                        normalized.Set(text[..normalizedUpTo]);
                        changed = true;
                    }
                }
                else if (segmentLength == 2 && text[index] == '.' && text[index + 1] == '.')
                {
                    // ".." segment
                    if (!seenNonDotDotSegment)
                    {
                        if (changed)
                        {
                            if (normalized.Length == rootLength)
                            {
                                normalized.Append("..");
                            }
                            else
                            {
                                normalized.Append("/..");
                            }
                        }
                        else
                        {
                            normalizedUpTo = index + 2;
                        }
                    }
                    else if (!changed)
                    {
                        if (normalizedUpTo - 1 >= 0)
                        {
                            normalized.Set(text[..Math.Max(rootLength, text[..(normalizedUpTo - 1)].LastIndexOf('/'))]);
                        }
                        else
                        {
                            normalized.Set(text[..normalizedUpTo]);
                        }
                        changed = true;
                        seenNonDotDotSegment = ComputeSeenNonDotDotSegment(normalized.AsSpan(), rootLength);
                    }
                    else
                    {
                        int lastSlash = normalized.AsSpan().LastIndexOf('/');
                        if (lastSlash != -1)
                        {
                            normalized.Length = Math.Max(rootLength, lastSlash);
                        }
                        else
                        {
                            normalized.Set(text[..rootLength]);
                        }
                        seenNonDotDotSegment = ComputeSeenNonDotDotSegment(normalized.AsSpan(), rootLength);
                    }
                }
                else if (changed)
                {
                    if (normalized.Length != rootLength)
                    {
                        normalized.Append("/");
                    }
                    seenNonDotDotSegment = true;
                    normalized.Append(text[segmentStart..segmentEnd]);
                }
                else
                {
                    seenNonDotDotSegment = true;
                    normalizedUpTo = segmentEnd;
                }
                index = segmentEnd + 1;
            }
            if (changed)
            {
                return normalized.AsSpan().SequenceEqual(text) ? fileName : normalized.ToString();
            }
        }
        finally
        {
            normalized.Dispose();
        }
        if (length > rootLength)
        {
            return RemoveTrailingDirectorySeparators(fileName);
        }
        if (length == rootLength)
        {
            return EnsureTrailingDirectorySeparator(fileName);
        }
        return fileName;
    }

    // seenNonDotDotSegment = (len(normalized) != rootLength || rootLength != 0) && normalized != ".." && !strings.HasSuffix(normalized, "/..")
    private static bool ComputeSeenNonDotDotSegment(ReadOnlySpan<char> normalized, int rootLength) =>
        (normalized.Length != rootLength || rootLength != 0) && !normalized.SequenceEqual("..") && !normalized.EndsWith("/..");

    internal static (string path, bool ok) SimpleNormalizePath(string path)
    {
        // Most paths don't require normalization
        if (!HasRelativePathSegment(path))
        {
            return (path, true);
        }
        // Some paths only require cleanup of `/./` or leading `./`
        string simplified = path.Replace("/./", "/");
        string trimmed = simplified.StartsWith("./", StringComparison.Ordinal) ? simplified[2..] : simplified;
        if (trimmed != path && !HasRelativePathSegment(trimmed) &&
            !(trimmed != simplified && trimmed.StartsWith('/')))
        {
            // If we trimmed a leading "./" and the path now starts with "/", we changed the meaning
            path = trimmed;
            return (path, true);
        }
        return ("", false);
    }

    internal static bool HasRelativePathSegment(string p) => HasRelativePathSegment(p.AsSpan());

    /// <summary>
    /// hasRelativePathSegment reports whether p contains ".", "..", "./", "../", "/.", "/..", "//", "/./", or "/../".
    /// </summary>
    internal static bool HasRelativePathSegment(ReadOnlySpan<char> p)
    {
        int n = p.Length;
        if (n == 0)
        {
            return false;
        }

        if (p is "." or "..")
        {
            return true;
        }

        // Leading "./" OR "../"
        if (p[0] == '.')
        {
            if (n >= 2 && p[1] == '/')
            {
                return true;
            }
            // Leading "../"
            if (n >= 3 && p[1] == '.' && p[2] == '/')
            {
                return true;
            }
        }
        // Trailing "/." OR "/.."
        if (p[n - 1] == '.')
        {
            if (n >= 2 && p[n - 2] == '/')
            {
                return true;
            }
            if (n >= 3 && p[n - 2] == '.' && p[n - 3] == '/')
            {
                return true;
            }
        }

        // Now look for any `//` or `/./` or `/../`

        bool prevSlash = false;
        int segLen = 0; // length of current segment since last slash
        int dotCount = 0; // consecutive dots at start of the current segment; -1 => not only dots

        for (int i = 0; i < n; i++)
        {
            char c = p[i];
            if (c == '/')
            {
                // "//"
                if (prevSlash)
                {
                    return true;
                }
                // "/./" or "/../"
                if ((segLen == 1 && dotCount == 1) || (segLen == 2 && dotCount == 2))
                {
                    return true;
                }
                prevSlash = true;
                segLen = 0;
                dotCount = 0;
                continue;
            }

            if (c == '.')
            {
                if (dotCount >= 0)
                {
                    dotCount++;
                }
            }
            else
            {
                dotCount = -1;
            }
            segLen++;
            prevSlash = false;
        }

        // Trailing "/." or "/.."
        return (segLen == 1 && dotCount == 1) || (segLen == 2 && dotCount == 2);
    }

    public static string NormalizePath(string path)
    {
        path = NormalizeSlashes(path);
        string normalized = GetNormalizedAbsolutePathFromNormalizedSlashes(path);
        if (normalized != "" && HasTrailingDirectorySeparator(path))
        {
            normalized = EnsureTrailingDirectorySeparator(normalized);
        }
        return normalized;
    }

    /// <summary>
    /// trimRuneCount returns the suffix of s after skipping up to runeCount runes,
    /// clamping to the end of s if it has fewer runes than runeCount.
    /// </summary>
    // UTF16: runes are code points here; a surrogate pair is one rune (2 units), a lone surrogate counts as one.
    internal static string TrimRuneCount(string s, int runeCount)
    {
        int i = 0;
        for (int n = 0; n < runeCount; n++)
        {
            if (i >= s.Length)
            {
                break;
            }
            CharUtil.CodePointAt(s, i, out int size);
            i += size;
        }
        return s[i..];
    }

    // We convert the file names to lower case as key for file name on case insensitive file system
    // While doing so we need to handle special characters (eg \u0130) to ensure that we dont convert
    // it to lower case, fileName with its lowercase form can exist along side it.
    // Handle special characters and make those case sensitive instead
    //
    // |-#--|-Unicode--|-Char code-|-Desc-------------------------------------------------------------------|
    // | 1. | i        | 105       | Ascii i                                                                |
    // | 2. | I        | 73        | Ascii I                                                                |
    // |-------- Special characters ------------------------------------------------------------------------|
    // | 3. | \u0130   | 304       | Upper case I with dot above                                            |
    // | 4. | i,\u0307 | 105,775   | i, followed by 775: Lower case of (3rd item)                           |
    // | 5. | I,\u0307 | 73,775    | I, followed by 775: Upper case of (4th item), lower case is (4th item) |
    // | 6. | \u0131   | 305       | Lower case i without dot, upper case is I (2nd item)                   |
    // | 7. | \u00DF   | 223       | Lower case sharp s                                                     |
    //
    // Because item 3 is special where in its lowercase character has its own
    // upper case form we cant convert its case.
    // Rest special characters are either already in lower case format or
    // they have corresponding upper case character so they dont need special handling

    public static string ToFileNameLowerCase(string fileName)
    {
        const int IWithDot = '\u0130';

        bool ascii = true;
        bool needsLower = false;
        int fileNameLen = fileName.Length;
        for (int i = 0; i < fileNameLen; i++)
        {
            char c = fileName[i];
            if (c >= 0x80)
            {
                ascii = false;
                break;
            }
            if (c is >= 'A' and <= 'Z')
            {
                needsLower = true;
            }
        }
        if (ascii)
        {
            if (!needsLower)
            {
                return fileName;
            }
            // Go builds the bytes and aliases them with unsafe.String; string.Create is the C# equivalent.
            return string.Create(fileNameLen, fileName, static (span, source) =>
            {
                for (int i = 0; i < span.Length; i++)
                {
                    char c = source[i];
                    if (c is >= 'A' and <= 'Z')
                    {
                        c = (char)(c + ('a' - 'A')); // +32
                    }
                    span[i] = c;
                }
            });
        }

        // strings.Map(func(r rune) rune { if r == IWithDot { return r }; return unicode.ToLower(r) }, fileName)
        // UTF16: lone surrogates map to themselves (CharUtil convention); Go would see invalid UTF-8 instead.
        int pos = 0;
        while (pos < fileNameLen)
        {
            int r = CharUtil.CodePointAt(fileName, pos, out int size);
            int mapped = r == IWithDot ? r : CharUtil.ToLower(r);
            if (mapped != r)
            {
                break;
            }
            pos += size;
        }
        if (pos == fileNameLen)
        {
            return fileName;
        }
        StringBuilder b = new(fileNameLen);
        b.Append(fileName, 0, pos);
        while (pos < fileNameLen)
        {
            int r = CharUtil.CodePointAt(fileName, pos, out int size);
            CharUtil.AppendCodePoint(b, r == IWithDot ? r : CharUtil.ToLower(r));
            pos += size;
        }
        return b.ToString();
    }

    public static string RemoveTrailingDirectorySeparator(string path)
    {
        if (HasTrailingDirectorySeparator(path))
        {
            return path[..^1];
        }
        return path;
    }

    internal static string RemoveTrailingDirectorySeparators(string path)
    {
        while (HasTrailingDirectorySeparator(path))
        {
            path = RemoveTrailingDirectorySeparator(path);
        }
        return path;
    }

    public static string EnsureTrailingDirectorySeparator(string path)
    {
        if (!HasTrailingDirectorySeparator(path))
        {
            return path + "/";
        }

        return path;
    }

    //// Relative Paths

    public static string[] GetPathComponentsRelativeTo(string from, string to, CaseSensitivity caseSensitivity) =>
        GetPathComponentsRelativeToInternal(
            ReducePathComponents(GetPathComponents(from)),
            ReducePathComponents(GetPathComponents(to)),
            caseSensitivity);

    internal static string[] ResolvePathComponentsRelativeTo(string from, string to, RootedDirectoryPath currentDirectory, CaseSensitivity caseSensitivity) =>
        GetPathComponentsRelativeToInternal(
            ReducePathComponents(ResolvePathComponents(from, currentDirectory.AsString())),
            ReducePathComponents(ResolvePathComponents(to, currentDirectory.AsString())),
            caseSensitivity);

    internal static string[] GetPathComponentsRelativeToInternal(string[] fromComponents, string[] toComponents, CaseSensitivity caseSensitivity)
    {
        int start = 0;
        int maxCommonComponents = Math.Min(fromComponents.Length, toComponents.Length);
        Func<string, string, bool> stringEqualer = caseSensitivity.GetEqualityComparer();
        for (; start < maxCommonComponents; start++)
        {
            string fromComponent = fromComponents[start];
            string toComponent = toComponents[start];
            if (start == 0)
            {
                if (!StringUtil.EquateStringCaseInsensitive(fromComponent, toComponent))
                {
                    break;
                }
            }
            else
            {
                if (!stringEqualer(fromComponent, toComponent))
                {
                    break;
                }
            }
        }

        if (start == 0)
        {
            return toComponents;
        }

        int numDotDotSlashes = fromComponents.Length - start;
        string[] result = new string[1 + numDotDotSlashes + toComponents.Length - start];

        result[0] = "";
        int i = 1;
        // Add all the relative components until we hit a common directory.
        for (int n = 0; n < numDotDotSlashes; n++)
        {
            result[i] = "..";
            i++;
        }
        // Now add all the remaining components of the "to" path.
        for (int n = start; n < toComponents.Length; n++)
        {
            result[i] = toComponents[n];
            i++;
        }

        return result;
    }

    public static string GetRelativePathFromDirectory(string fromDirectory, string to, CaseSensitivity caseSensitivity)
    {
        if ((GetRootLength(fromDirectory) > 0) != (GetRootLength(to) > 0))
        {
            throw new InvalidOperationException("paths must either both be absolute or both be relative");
        }
        if (TryGetRelativePathWithoutComponents(fromDirectory, to, caseSensitivity) is { } relative)
        {
            return relative;
        }
        string[] pathComponents = GetPathComponentsRelativeTo(fromDirectory, to, caseSensitivity);
        return GetPathFromPathComponents(pathComponents);
    }

    /// <summary>
    /// C#-only: <see cref="GetRelativePathFromDirectory"/> without an array and a string for each component. Only for the usual case, two
    /// normalized paths that start with a slash, on a file system that is case-sensitive. Null otherwise.
    /// </summary>
    internal static string? TryGetRelativePathWithoutComponents(string from, string to, CaseSensitivity caseSensitivity)
    {
        static bool isSimple(ReadOnlySpan<char> path) =>
            path.StartsWith('/') && !path.Contains('\\') && path.IndexOf("//", StringComparison.Ordinal) < 0 && path.IndexOf("/.", StringComparison.Ordinal) < 0;
        if (!caseSensitivity.IsCaseSensitive() || !isSimple(from) || !isSimple(to) || to.EndsWith('/'))
        {
            return null;
        }
        ReadOnlySpan<char> directory = from.AsSpan().TrimEnd('/');
        int common = directory.CommonPrefixLength(to);
        bool endsInDirectory = common == directory.Length || directory[common] == '/';
        bool endsInTo = common == to.Length || to[common] == '/';
        if (!endsInDirectory || !endsInTo)
        {
            common = directory[..common].LastIndexOf('/'); // back to the last directory that both are in
        }
        int up = directory[common..].Count('/');
        int rest = Math.Min(common + 1, to.Length);
        if (up == 0)
        {
            return to[rest..];
        }
        int length = 3 * up + to.Length - rest;
        if (rest == to.Length)
        {
            length--; // "../..", without a slash at the end
        }
        return string.Create(length, (up, to, rest), static (result, parts) =>
        {
            for (int i = 0; i < 3 * parts.up && i < result.Length; i++)
            {
                result[i] = "../"[i % 3];
            }
            parts.to.AsSpan(parts.rest).CopyTo(result[Math.Min(3 * parts.up, result.Length)..]);
        });
    }

    public static string ResolveRelativePathFromDirectory(string fromDirectory, string to, RootedDirectoryPath currentDirectory, CaseSensitivity caseSensitivity)
    {
        if ((GetRootLength(fromDirectory) > 0) != (GetRootLength(to) > 0))
        {
            throw new InvalidOperationException("paths must either both be absolute or both be relative");
        }
        string[] pathComponents = ResolvePathComponentsRelativeTo(fromDirectory, to, currentDirectory, caseSensitivity);
        return GetPathFromPathComponents(pathComponents);
    }

    public static string GetRelativePathFromFile(string from, string to, CaseSensitivity caseSensitivity) =>
        EnsurePathIsNonModuleName(GetRelativePathFromDirectory(GetDirectoryPath(from), to, caseSensitivity));

    public static string ConvertToRelativePath(string absoluteOrRelativePath, RootedDirectoryPath currentDirectory, CaseSensitivity caseSensitivity)
    {
        if (!IsRootedDiskPath(absoluteOrRelativePath))
        {
            return absoluteOrRelativePath;
        }

        return ResolveRelativePathToDirectoryOrUrl(currentDirectory.AsString(), absoluteOrRelativePath, false /*isAbsolutePathAnUrl*/, currentDirectory, caseSensitivity);
    }

    public static string GetRelativePathToDirectoryOrUrl(string directoryPathOrUrl, string relativeOrAbsolutePath, bool isAbsolutePathAnUrl, CaseSensitivity caseSensitivity)
    {
        string[] pathComponents = GetPathComponentsRelativeTo(
            directoryPathOrUrl,
            relativeOrAbsolutePath,
            caseSensitivity);
        return GetRelativePathToDirectoryOrUrlInternal(pathComponents, isAbsolutePathAnUrl);
    }

    public static string ResolveRelativePathToDirectoryOrUrl(string directoryPathOrUrl, string relativeOrAbsolutePath, bool isAbsolutePathAnUrl, RootedDirectoryPath currentDirectory, CaseSensitivity caseSensitivity)
    {
        string[] pathComponents = ResolvePathComponentsRelativeTo(
            directoryPathOrUrl,
            relativeOrAbsolutePath,
            currentDirectory,
            caseSensitivity);
        return GetRelativePathToDirectoryOrUrlInternal(pathComponents, isAbsolutePathAnUrl);
    }

    internal static string GetRelativePathToDirectoryOrUrlInternal(string[] pathComponents, bool isAbsolutePathAnUrl)
    {
        string firstComponent = pathComponents[0];
        if (isAbsolutePathAnUrl && IsRootedDiskPath(firstComponent))
        {
            string prefix;
            if (firstComponent[0] == DirectorySeparator)
            {
                prefix = "file://";
            }
            else
            {
                prefix = "file:///";
            }
            pathComponents[0] = prefix + firstComponent;
        }

        return GetPathFromPathComponents(pathComponents);
    }

    /// <summary>
    /// Gets the portion of a path following the last (non-terminal) separator (`/`).
    /// Semantics align with NodeJS's `path.basename` except that we support URL's as well.
    /// If the base name has any one of the provided extensions, it is removed.
    /// <code>
    /// // POSIX
    /// GetBaseFileName("/path/to/file.ext") == "file.ext"
    /// GetBaseFileName("/path/to/") == "to"
    /// GetBaseFileName("/") == ""
    /// // DOS
    /// GetBaseFileName("c:/path/to/file.ext") == "file.ext"
    /// GetBaseFileName("c:/path/to/") == "to"
    /// GetBaseFileName("c:/") == ""
    /// GetBaseFileName("c:") == ""
    /// // URL
    /// GetBaseFileName("http://typescriptlang.org/path/to/file.ext") == "file.ext"
    /// GetBaseFileName("http://typescriptlang.org/path/to/") == "to"
    /// GetBaseFileName("http://typescriptlang.org/") == ""
    /// GetBaseFileName("http://typescriptlang.org") == ""
    /// GetBaseFileName("file://server/path/to/file.ext") == "file.ext"
    /// GetBaseFileName("file://server/path/to/") == "to"
    /// GetBaseFileName("file://server/") == ""
    /// GetBaseFileName("file://server") == ""
    /// GetBaseFileName("file:///path/to/file.ext") == "file.ext"
    /// GetBaseFileName("file:///path/to/") == "to"
    /// GetBaseFileName("file:///") == ""
    /// GetBaseFileName("file://") == ""
    /// </code>
    /// </summary>
    public static string GetBaseFileName(string path) => GetBaseFileNameFromNormalized(NormalizeSlashes(path));

    internal static string GetBaseFileNameFromNormalized(string path)
    {
        // if the path provided is itself the root, then it has no file name.
        int rootLength = GetRootLength(path);
        if (rootLength == path.Length)
        {
            return "";
        }

        // return the trailing portion of the path starting after the last (non-terminal) directory
        // separator but not including any trailing directory separator.
        path = RemoveTrailingDirectorySeparator(path);
        return path[Math.Max(GetRootLength(path), path.LastIndexOf(DirectorySeparator) + 1)..];
    }

    /// <summary>
    /// Gets the file extension for a path.
    /// If extensions are provided, gets the file extension for a path, provided it is one of the provided extensions.
    /// <code>
    /// GetAnyExtensionFromPath("/path/to/file.ext", nil, CaseSensitive) == ".ext"
    /// GetAnyExtensionFromPath("/path/to/file.ext/", nil, CaseSensitive) == ".ext"
    /// GetAnyExtensionFromPath("/path/to/file", nil, CaseSensitive) == ""
    /// GetAnyExtensionFromPath("/path/to.ext/file", nil, CaseSensitive) == ""
    /// GetAnyExtensionFromPath("/path/to/file.ext", ".ext", CaseInsensitive) === ".ext"
    /// GetAnyExtensionFromPath("/path/to/file.js", ".ext", CaseInsensitive) === ""
    /// GetAnyExtensionFromPath("/path/to/file.js", [".ext", ".js"], CaseInsensitive) === ".js"
    /// GetAnyExtensionFromPath("/path/to/file.ext", ".EXT", CaseSensitive) === ""
    /// </code>
    /// </summary>
    public static string GetAnyExtensionFromPath(string path, ReadOnlySpan<string> extensions, CaseSensitivity caseSensitivity)
    {
        // Retrieves any string from the final "." onwards from a base file name.
        // Unlike extensionFromPath, which throws an exception on unrecognized extensions.
        if (extensions.Length > 0)
        {
            return GetAnyExtensionFromPathWorker(RemoveTrailingDirectorySeparator(path), extensions, caseSensitivity.GetEqualityComparer());
        }

        return GetAnyExtensionFromNormalizedPath(NormalizeSlashes(path));
    }

    internal static string GetAnyExtensionFromNormalizedPath(string path)
    {
        string baseFileName = GetBaseFileNameFromNormalized(path);
        int extensionIndex = baseFileName.LastIndexOf('.');
        if (extensionIndex >= 0)
        {
            return baseFileName[extensionIndex..];
        }
        return "";
    }

    public static string GetLongestExtensionFromPath(string path, ReadOnlySpan<string> extensions, CaseSensitivity caseSensitivity)
    {
        path = RemoveTrailingDirectorySeparator(path);
        Func<string, string, bool> comparer = caseSensitivity.GetEqualityComparer();
        string longest = "";
        foreach (string extension in extensions)
        {
            if (extension.Length > longest.Length)
            {
                string matched = TryGetExtensionFromPath(path, extension, comparer);
                if (matched != "")
                {
                    longest = matched;
                }
            }
        }
        return longest;
    }

    internal static string GetAnyExtensionFromPathWorker(string path, ReadOnlySpan<string> extensions, Func<string, string, bool> stringEqualityComparer)
    {
        foreach (string extension in extensions)
        {
            string result = TryGetExtensionFromPath(path, extension, stringEqualityComparer);
            if (result != "")
            {
                return result;
            }
        }
        return "";
    }

    // UTF16: the suffix is cut by the extension's UTF-16 length rather than its UTF-8 byte length. The two agree
    // whenever the comparer matches (case-sensitive), and for every ASCII extension; a non-ASCII case-insensitive
    // extension whose case variants have different UTF-8 lengths (e.g. U+212A vs 'k') can differ from Go.
    internal static string TryGetExtensionFromPath(string path, string extension, Func<string, string, bool> stringEqualityComparer)
    {
        if (!extension.StartsWith('.'))
        {
            extension = "." + extension;
        }
        if (path.Length >= extension.Length && path[^extension.Length] == '.')
        {
            string pathExtension = path[^extension.Length..];
            if (stringEqualityComparer(pathExtension, extension))
            {
                return pathExtension;
            }
        }
        return "";
    }

    public static bool PathIsRelative(string path)
    {
        // True if path is ".", "..", or starts with "./", "../", ".\\", or "..\\".

        if (path is "." or "..")
        {
            return true;
        }

        if (path.Length >= 2 && path[0] == '.' && (path[1] == '/' || path[1] == '\\'))
        {
            return true;
        }

        if (path.Length >= 3 && path[0] == '.' && path[1] == '.' && (path[2] == '/' || path[2] == '\\'))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// EnsurePathIsNonModuleName ensures a path is either absolute (prefixed with `/` or `c:`) or dot-relative (prefixed
    /// with `./` or `../`) so as not to be confused with an unprefixed module name.
    /// </summary>
    public static string EnsurePathIsNonModuleName(string path)
    {
        if (!PathIsAbsolute(path) && !PathIsRelative(path))
        {
            return "./" + path;
        }
        return path;
    }

    public static bool IsExternalModuleNameRelative(string moduleName)
    {
        // TypeScript 1.0 spec (April 2014): 11.2.1
        // An external module name is "relative" if the first term is "." or "..".
        // Update: We also consider a path like `C:\foo.ts` "relative" because we do not search for it in `node_modules` or treat it as an ambient module.
        return PathIsRelative(moduleName) || IsRootedDiskPath(moduleName);
    }

    public static int ComparePathsRelativeTo(string a, string b, RootedDirectoryPath currentDirectory, CaseSensitivity caseSensitivity)
    {
        a = CombinePaths(currentDirectory.AsString(), a);
        b = CombinePaths(currentDirectory.AsString(), b);
        return ComparePaths(a, b, caseSensitivity);
    }

    public static int ComparePaths(string a, string b, CaseSensitivity caseSensitivity)
    {
        a = CombinePaths("", a);
        b = CombinePaths("", b);
        if (a == b)
        {
            return 0;
        }
        if (a == "")
        {
            return -1;
        }
        if (b == "")
        {
            return 1;
        }

        // NOTE: Performance optimization - shortcut if the root segments differ as there would be no
        //       need to perform path reduction.
        string aRoot = a[..GetRootLength(a)];
        string bRoot = b[..GetRootLength(b)];
        int result = StringUtil.CompareStringsCaseInsensitive(aRoot, bRoot);
        if (result != 0)
        {
            return result;
        }

        // NOTE: Performance optimization - shortcut if there are no relative path segments in
        //       the non-root portion of the path
        string aRest = a[aRoot.Length..];
        string bRest = b[bRoot.Length..];
        if (!HasRelativePathSegment(aRest) && !HasRelativePathSegment(bRest))
        {
            return caseSensitivity.GetComparer()(aRest, bRest);
        }

        // The path contains a relative path segment. Normalize the paths and perform a slower component
        // by component comparison.
        string[] aComponents = ReducePathComponents(GetPathComponents(a));
        string[] bComponents = ReducePathComponents(GetPathComponents(b));
        int sharedLength = Math.Min(aComponents.Length, bComponents.Length);
        for (int i = 1; i < sharedLength; i++)
        {
            int componentResult = caseSensitivity.GetComparer()(aComponents[i], bComponents[i]);
            if (componentResult != 0)
            {
                return componentResult;
            }
        }
        return CompareInts(aComponents.Length, bComponents.Length);
    }

    // Go: cmp.Compare for ints.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int CompareInts(int a, int b) => a < b ? -1 : a > b ? 1 : 0;

    public static bool ContainsPath(string parent, string child, CaseSensitivity caseSensitivity)
    {
        parent = CombinePaths("", parent);
        child = CombinePaths("", child);
        if (parent == "" || child == "")
        {
            return false;
        }
        if (parent == child)
        {
            return true;
        }
        string[] parentComponents = ReducePathComponents(GetPathComponents(parent));
        string[] childComponents = ReducePathComponents(GetPathComponents(child));
        if (childComponents.Length < parentComponents.Length)
        {
            return false;
        }

        Func<string, string, bool> componentComparer = caseSensitivity.GetEqualityComparer();
        for (int i = 0; i < parentComponents.Length; i++)
        {
            string parentComponent = parentComponents[i];
            Func<string, string, bool> comparer;
            if (i == 0)
            {
                comparer = StringUtil.EquateStringCaseInsensitive;
            }
            else
            {
                comparer = componentComparer;
            }
            if (!comparer(parentComponent, childComponents[i]))
            {
                return false;
            }
        }

        return true;
    }

    public static bool FileExtensionIs(string path, string extension) =>
        path.Length > extension.Length && path.EndsWith(extension, StringComparison.Ordinal);

    /// <summary>
    /// Calls `callback` on `directory` and every ancestor directory it has, returning the first defined result.
    /// Stops at global cache location
    /// </summary>
    public static T ForEachAncestorDirectoryStoppingAtGlobalCache<T>(
        string globalCacheLocation,
        string directory,
        Func<string, (T result, bool stop)> callback)
    {
        (T result, _) = ForEachAncestorDirectory(directory, ancestorDirectory =>
        {
            (T result, bool stop) = callback(ancestorDirectory);
            if (stop || ancestorDirectory == globalCacheLocation)
            {
                return (result, true);
            }
            return (result, false);
        });
        return result;
    }

    public static (T result, bool ok) ForEachAncestorDirectory<T>(string directory, Func<string, (T result, bool stop)> callback)
    {
        while (true)
        {
            (T result, bool stop) = callback(directory);
            if (stop)
            {
                return (result, true);
            }

            string parentPath = GetDirectoryPath(directory);
            if (parentPath == directory)
            {
                return (default!, false);
            }

            directory = parentPath;
        }
    }

    public static bool HasExtension(string fileName) => GetBaseFileName(fileName).Contains('.');

    public static (string volume, string rest, bool ok) SplitVolumePath(string path)
    {
        if (path.Length >= 2 && IsVolumeCharacter(path[0]) && path[1] == ':')
        {
            return (StringUtil.GoToLower(path[0..2]), path[2..], true);
        }
        return ("", path, false);
    }

    /// <summary>
    /// GetCommonParents returns the smallest set of directories that are parents of all paths with
    /// at least `minComponents` directory components. Any path that has fewer than `minComponents` directory components
    /// will be returned in the second return value. Examples:
    /// <code>
    /// /a/b/c/d, /a/b/c/e, /a/b/f/g  =>  /a/b
    /// /a/b/c/d, /a/b/c/e, /a/b/f/g, /x/y  =>  /
    /// /a/b/c/d, /a/b/c/e, /a/b/f/g, /x/y  (minComponents: 2)	=>  /a/b, /x/y
    /// c:/a/b/c/d, d:/a/b/c/d =>	c:/a/b/c/d, d:/a/b/c/d
    /// </code>
    /// Go returns <c>nil</c> slices/maps in some cases; those are <c>null</c> here.
    /// </summary>
    internal static (string[]? parents, HashSet<string>? ignored) GetCommonParents(
        string[] paths,
        int minComponents,
        Func<string, string[]> getPathComponents,
        CaseSensitivity caseSensitivity)
    {
        if (minComponents < 1)
        {
            throw new InvalidOperationException("minComponents must be at least 1");
        }
        if (paths.Length == 0)
        {
            return (null, null);
        }
        if (paths.Length == 1)
        {
            if (ReducePathComponents(getPathComponents(paths[0])).Length < minComponents)
            {
                return (null, new HashSet<string> { paths[0] });
            }
            return (paths, null);
        }

        HashSet<string> ignored = [];
        List<string[]> pathComponents = new(paths.Length);
        foreach (string path in paths)
        {
            string[] components = ReducePathComponents(getPathComponents(path));
            if (components.Length < minComponents)
            {
                ignored.Add(path);
            }
            else
            {
                pathComponents.Add(components);
            }
        }

        List<string[]>? results = GetCommonParentsWorker(pathComponents, minComponents, caseSensitivity);
        int resultCount = results?.Count ?? 0;
        string[] resultPaths = new string[resultCount];
        for (int i = 0; i < resultCount; i++)
        {
            resultPaths[i] = GetPathFromPathComponents(results![i]);
        }

        return (resultPaths, ignored);
    }

    // Component groups are immutable string[] copies here; Go shares backing arrays via sub-slicing, but nothing
    // writes through them, so copying is unobservable.
    internal static List<string[]>? GetCommonParentsWorker(List<string[]> componentGroups, int minComponents, CaseSensitivity caseSensitivity)
    {
        if (componentGroups.Count == 0)
        {
            return null;
        }
        // Determine the maximum depth we can consider
        int maxDepth = componentGroups[0].Length;
        for (int k = 1; k < componentGroups.Count; k++)
        {
            int l = componentGroups[k].Length;
            if (l < maxDepth)
            {
                maxDepth = l;
            }
        }

        Func<string, string, bool> equality = caseSensitivity.GetEqualityComparer();
        for (int lastCommonIndex = 0; lastCommonIndex < maxDepth; lastCommonIndex++)
        {
            string candidate = componentGroups[0][lastCommonIndex];
            for (int j = 0; j < componentGroups.Count - 1; j++)
            {
                string[] comps = componentGroups[j + 1];
                if (!equality(candidate, comps[lastCommonIndex]))
                { // divergence
                    if (lastCommonIndex < minComponents)
                    {
                        // Not enough components, we need to fan out
                        List<string> orderedGroups = new(componentGroups.Count - j);
                        Dictionary<string, (string[] head, List<string[]> tails)> newGroups = [];
                        foreach (string[] g in componentGroups)
                        {
                            string key = caseSensitivity.Canonicalize(g[lastCommonIndex]);
                            if (!newGroups.TryGetValue(key, out (string[] head, List<string[]> tails) existing))
                            {
                                orderedGroups.Add(key);
                                existing = (null!, []);
                            }
                            existing.tails.Add(g[(lastCommonIndex + 1)..]);
                            newGroups[key] = (g[..(lastCommonIndex + 1)], existing.tails);
                        }
                        // Go: slices.Sort (code point order).
                        GoSort.SortStrings(orderedGroups);
                        List<string[]> result = new(newGroups.Count);
                        foreach (string key in orderedGroups)
                        {
                            (string[] head, List<string[]> tails) group = newGroups[key];
                            List<string[]>? subResults = GetCommonParentsWorker(group.tails, minComponents - (lastCommonIndex + 1), caseSensitivity);
                            if (subResults == null)
                            {
                                continue;
                            }
                            foreach (string[] sr in subResults)
                            {
                                if (sr.Length == 0)
                                {
                                    result.Add(group.head);
                                }
                                else
                                {
                                    result.Add([.. group.head, .. sr]);
                                }
                            }
                        }
                        return result;
                    }
                    return [componentGroups[0][..lastCommonIndex]];
                }
            }
        }

        return [componentGroups[0][..maxDepth]];
    }

    public static bool StartsWithDirectory(string fileName, string directoryName, CaseSensitivity caseSensitivity)
    {
        if (directoryName == "")
        {
            return false;
        }

        string canonicalFileName = caseSensitivity.Canonicalize(fileName);
        ReadOnlySpan<char> canonicalDirectoryName = caseSensitivity.Canonicalize(directoryName);
        if (canonicalDirectoryName.EndsWith('/'))
        {
            canonicalDirectoryName = canonicalDirectoryName[..^1];
        }
        if (canonicalDirectoryName.EndsWith('\\'))
        {
            canonicalDirectoryName = canonicalDirectoryName[..^1];
        }

        // strings.HasPrefix(canonicalFileName, canonicalDirectoryName+"/") ||
        // strings.HasPrefix(canonicalFileName, canonicalDirectoryName+"\\")
        int n = canonicalDirectoryName.Length;
        return canonicalFileName.Length > n &&
            canonicalFileName.AsSpan().StartsWith(canonicalDirectoryName) &&
            IsAnyDirectorySeparator(canonicalFileName[n]);
    }

    public static int CompareNumberOfDirectorySeparators(string path1, string path2) =>
        CompareInts(path1.AsSpan().Count('/'), path2.AsSpan().Count('/'));

    /// <summary>
    /// A growable char buffer (stack first, then <see cref="ArrayPool{T}"/>) used where Go re-slices and
    /// concatenates strings.
    /// </summary>
    private ref struct PathCharBuffer
    {
        private Span<char> _chars;
        private char[]? _rented;
        private int _length;

        public PathCharBuffer(Span<char> initial)
        {
            _chars = initial;
            _rented = null;
            _length = 0;
        }

        public int Length
        {
            readonly get => _length;
            set
            {
                Debug.Assert((uint)value <= (uint)_length);
                _length = value;
            }
        }

        public readonly ReadOnlySpan<char> AsSpan() => _chars[.._length];

        public void Set(ReadOnlySpan<char> value)
        {
            _length = 0;
            Append(value);
        }

        public void Append(ReadOnlySpan<char> value)
        {
            if (_length + value.Length > _chars.Length)
            {
                Grow(_length + value.Length);
            }
            value.CopyTo(_chars[_length..]);
            _length += value.Length;
        }

        private void Grow(int required)
        {
            char[] next = ArrayPool<char>.Shared.Rent(Math.Max(required, _chars.Length * 2));
            _chars[.._length].CopyTo(next);
            if (_rented != null)
            {
                ArrayPool<char>.Shared.Return(_rented);
            }
            _rented = next;
            _chars = next;
        }

        public override readonly string ToString() => new(AsSpan());

        public void Dispose()
        {
            if (_rented != null)
            {
                ArrayPool<char>.Shared.Return(_rented);
                _rented = null;
            }
        }
    }
}

/// <summary>
/// CaseSensitivity controls canonical path identity and comparison.
/// Its zero value is CaseInsensitive. (Go: <c>type CaseSensitivity uint8</c>; its methods are C# extension members
/// in <see cref="CaseSensitivityExtensions"/>.)
/// </summary>
public enum CaseSensitivity : byte
{
    CaseInsensitive = 0,
    CaseSensitive = 1,
}

/// <summary>Methods of Go's <c>tspath.CaseSensitivity</c>, as C# extension members (one partial per Go file).</summary>
public static partial class CaseSensitivityExtensions
{
    extension(CaseSensitivity c)
    {
        public bool IsCaseSensitive() => c == CaseSensitivity.CaseSensitive;

        public bool IsCaseInsensitive() => c == CaseSensitivity.CaseInsensitive;

        /// <summary>Canonicalize applies c to text used for path comparison or keys.</summary>
        public string Canonicalize(string text)
        {
            if (c.IsCaseSensitive())
            {
                return text;
            }
            return TsPathUtil.ToFileNameLowerCase(text);
        }

        /// <summary>
        /// TrimPrefix removes prefix from text according to c. It
        /// returns text unchanged and false when the prefix does not match.
        ///
        /// This must not slice text using len(prefix): canonicalization can change a
        /// string's UTF-8 byte length without changing its rune count.
        /// </summary>
        // UTF16: canonicalization can also change a string's UTF-16 length (U+212A KELVIN SIGN is one unit and
        // folds to 'k', but e.g. U+2C6F -> U+0250 keeps it); counting code points keeps the Go behaviour.
        public (string text, bool ok) TrimPrefix(string text, string prefix)
        {
            if (c.IsCaseSensitive())
            {
                if (text.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return (text[prefix.Length..], true);
                }
                return (text, false);
            }
            string canonicalPrefix = c.Canonicalize(prefix);
            if (!c.Canonicalize(text).StartsWith(canonicalPrefix, StringComparison.Ordinal))
            {
                return (text, false);
            }
            return (TsPathUtil.TrimRuneCount(text, CharUtil.CodePointCount(canonicalPrefix)), true);
        }

        /// <summary>Go: <c>func (c CaseSensitivity) String() string</c> (enums cannot override ToString).</summary>
        public string String() => c switch
        {
            CaseSensitivity.CaseInsensitive => "false",
            CaseSensitivity.CaseSensitive => "true",
            _ => "unknown",
        };

        public Comparison<string> GetComparer() => StringUtil.GetStringComparer(!c.IsCaseSensitive());

        internal Func<string, string, bool> GetEqualityComparer() => StringUtil.GetStringEqualityComparer(!c.IsCaseSensitive());
    }
}
