using System;
using System.Collections.Generic;

namespace TsSharp.Baselines.Infrastructure;

/// <summary>
/// The few tspath operations the harness needs on POSIX-style virtual paths ("/.src/a.ts"). Deliberately private
/// to the runner: the real port of tspath lives in TsSharp.Compiler and will replace this once available.
/// </summary>
internal static class HarnessPath
{
    public static string NormalizeSlashes(string path) => path.Replace('\\', '/');

    /// <summary>Length of the root of a path: "/" → 1, "c:/" → 3, "c:" → 2, "scheme://authority/" → up to the slash.</summary>
    public static int GetRootLength(string path)
    {
        if (path.Length == 0) return 0;
        char c0 = path[0];
        if (c0 == '/' || c0 == '\\')
        {
            if (path.Length == 1 || (path[1] != '/' && path[1] != '\\')) return 1;
            int p1 = path.IndexOfAny(['/', '\\'], 2);
            return p1 < 0 ? path.Length : p1 + 1;
        }
        if (path.Length >= 2 && char.IsAsciiLetter(c0) && path[1] == ':')
        {
            if (path.Length == 2) return 2;
            if (path[2] == '/' || path[2] == '\\') return 3;
        }
        int scheme = path.IndexOf("://", StringComparison.Ordinal);
        if (scheme > 0)
        {
            int authorityEnd = path.IndexOf('/', scheme + 3);
            return authorityEnd < 0 ? path.Length : authorityEnd + 1;
        }
        return 0;
    }

    public static bool IsRootedDiskPath(string path) => GetRootLength(path) > 0;

    public static string RemoveTrailingDirectorySeparator(string path) =>
        path.Length > 1 && path[^1] == '/' && GetRootLength(path) < path.Length ? path[..^1] : path;

    public static string GetBaseFileName(string path)
    {
        path = NormalizeSlashes(path);
        int rootLength = GetRootLength(path);
        if (rootLength == path.Length) return "";
        path = RemoveTrailingDirectorySeparator(path);
        return path[Math.Max(GetRootLength(path), path.LastIndexOf('/') + 1)..];
    }

    /// <summary>tspath.GetAnyExtensionFromPath with no extension list: the base name from its last '.'.</summary>
    public static string GetAnyExtensionFromPath(string path)
    {
        string baseName = GetBaseFileName(path);
        int dot = baseName.LastIndexOf('.');
        return dot >= 0 ? baseName[dot..] : "";
    }

    public static string GetDirectoryPath(string path)
    {
        path = NormalizeSlashes(path);
        int rootLength = GetRootLength(path);
        if (rootLength == path.Length) return path;
        path = RemoveTrailingDirectorySeparator(path);
        return path[..Math.Max(rootLength, path.LastIndexOf('/'))];
    }

    /// <summary>tspath.GetNormalizedAbsolutePath: combine with <paramref name="currentDirectory"/> unless rooted, then
    /// resolve "." and ".." components.</summary>
    public static string GetNormalizedAbsolutePath(string fileName, string currentDirectory)
    {
        fileName = NormalizeSlashes(fileName);
        if (!IsRootedDiskPath(fileName)) fileName = currentDirectory.TrimEnd('/') + "/" + fileName;
        int rootLength = GetRootLength(fileName);
        string root = fileName[..rootLength];
        var parts = new List<string>();
        foreach (string part in fileName[rootLength..].Split('/'))
        {
            if (part.Length == 0 || part == ".") continue;
            if (part == "..")
            {
                if (parts.Count > 0 && parts[^1] != "..") parts.RemoveAt(parts.Count - 1);
                else if (rootLength == 0) parts.Add(part);
                continue;
            }
            parts.Add(part);
        }
        string result = root + string.Join('/', parts);
        return result.Length == 0 ? "/" : result;
    }

    public static bool FileExtensionIs(string path, string extension) =>
        path.Length > extension.Length && path.EndsWith(extension, StringComparison.Ordinal);
}
