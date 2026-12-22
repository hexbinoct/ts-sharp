// Go's path/filepath (Clean, IsAbs, Dir, Separator) and os.IsPathSeparator for the host OS, as fswatch uses them.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Text;
using TsSharp.Vfs;

namespace TsSharp.FsWatch;

internal static class goFilePath
{
    internal static readonly bool isWindows = OperatingSystem.IsWindows();

    /// <summary>Go: <c>filepath.Separator</c>.</summary>
    internal static char Separator => isWindows ? '\\' : '/';

    /// <summary>Go: <c>os.IsPathSeparator</c>.</summary>
    internal static bool IsPathSeparator(char c) => isWindows ? c is '\\' or '/' : c == '/';

    /// <summary>Go: <c>filepath.IsAbs</c>.</summary>
    internal static bool IsAbs(string path)
    {
        if (!isWindows)
        {
            return path.StartsWith('/');
        }
        int l = volumeNameLen(path);
        if (l == 0)
        {
            return false;
        }
        // If the volume name starts with a double slash, this is an absolute path.
        if (IsPathSeparator(path[0]) && IsPathSeparator(path[1]))
        {
            return true;
        }
        path = path[l..];
        if (path == "")
        {
            return false;
        }
        return IsPathSeparator(path[0]);
    }

    /// <summary>Go: <c>filepath.Dir</c>.</summary>
    internal static string Dir(string path)
    {
        if (!isWindows)
        {
            return GoPath.Dir(path);
        }
        string vol = path[..volumeNameLen(path)];
        int i = path.Length - 1;
        while (i >= vol.Length && !IsPathSeparator(path[i]))
        {
            i--;
        }
        string dir = Clean(path[vol.Length..(i + 1)]);
        if (dir == "." && vol.Length > 2)
        {
            // must be UNC
            return vol;
        }
        return vol + dir;
    }

    /// <summary>Go: <c>filepath.Clean</c>.</summary>
    internal static string Clean(string path)
    {
        if (!isWindows)
        {
            return GoPath.Clean(path);
        }
        string originalPath = path;
        int volLen = volumeNameLen(path);
        path = path[volLen..];
        if (path == "")
        {
            if (volLen > 1 && IsPathSeparator(originalPath[0]) && IsPathSeparator(originalPath[1]))
            {
                // should be UNC
                return originalPath.Replace('/', '\\');
            }
            return originalPath + ".";
        }
        bool rooted = IsPathSeparator(path[0]);

        // Invariants:
        //	reading from path; r is index of next byte to process.
        //	writing to buf; w is index of next byte to write.
        //	dotdot is index in buf where .. must stop, either because
        //		it is the leading slash or it is a leading ../../.. prefix.
        int n = path.Length;
        var buf = new StringBuilder(n);
        int r = 0, dotdot = 0;
        if (rooted)
        {
            buf.Append('\\');
            r = 1;
            dotdot = 1;
        }

        while (r < n)
        {
            if (IsPathSeparator(path[r]))
            {
                // empty path element
                r++;
            }
            else if (path[r] == '.' && (r + 1 == n || IsPathSeparator(path[r + 1])))
            {
                // . element
                r++;
            }
            else if (path[r] == '.' && path[r + 1] == '.' && (r + 2 == n || IsPathSeparator(path[r + 2])))
            {
                // .. element: remove to last separator
                r += 2;
                if (buf.Length > dotdot)
                {
                    // can backtrack
                    int w = buf.Length - 1;
                    while (w > dotdot && !IsPathSeparator(buf[w]))
                    {
                        w--;
                    }
                    buf.Length = w;
                }
                else if (!rooted)
                {
                    // cannot backtrack, but not rooted, so append .. element.
                    if (buf.Length > 0)
                    {
                        buf.Append('\\');
                    }
                    buf.Append("..");
                    dotdot = buf.Length;
                }
            }
            else
            {
                // real path element.
                // add slash if needed
                if ((rooted && buf.Length != 1) || (!rooted && buf.Length != 0))
                {
                    buf.Append('\\');
                }
                // copy element
                for (; r < n && !IsPathSeparator(path[r]); r++)
                {
                    buf.Append(path[r]);
                }
            }
        }

        // Turn empty string into "."
        if (buf.Length == 0)
        {
            buf.Append('.');
        }

        // postClean: a colon in the first path element of a relative path would make it a volume name.
        if (volLen == 0 && buf.Length > 0)
        {
            for (int i = 0; i < buf.Length; i++)
            {
                if (IsPathSeparator(buf[i]))
                {
                    break;
                }
                if (buf[i] == ':')
                {
                    buf.Insert(0, ".\\");
                    break;
                }
            }
        }

        return originalPath[..volLen].Replace('/', '\\') + buf.ToString().Replace('/', '\\');
    }

    /// <summary>Go: <c>filepath.volumeNameLen</c> (Windows): drive letters and UNC paths.</summary>
    private static int volumeNameLen(string path)
    {
        if (path.Length >= 2 && path[1] == ':' && ((path[0] >= 'a' && path[0] <= 'z') || (path[0] >= 'A' && path[0] <= 'Z')))
        {
            return 2;
        }
        // UNC: \\host\share
        if (path.Length >= 5 && IsPathSeparator(path[0]) && IsPathSeparator(path[1]) && !IsPathSeparator(path[2]) && path[2] != '.' && path[2] != '?')
        {
            int n = 3;
            while (n < path.Length && !IsPathSeparator(path[n]))
            {
                n++;
            }
            if (n + 1 < path.Length)
            {
                n++;
                int start = n;
                while (n < path.Length && !IsPathSeparator(path[n]))
                {
                    n++;
                }
                if (n > start)
                {
                    return n;
                }
            }
        }
        return 0;
    }
}
