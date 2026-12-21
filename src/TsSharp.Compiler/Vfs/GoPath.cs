// Port of Go's standard "path" package functions used by io/fs, testing/fstest and vfstest (go1.27: path/path.go).
// Copyright 2009 The Go Authors. All rights reserved. Use of this source code is governed by a BSD-style license.
using System;

namespace TsSharp.Vfs;

/// <summary>Go: package <c>path</c> (slash-separated paths).</summary>
public static class GoPath
{
    /// <summary>Go: <c>path.Clean</c>.</summary>
    public static string Clean(string path)
    {
        if (path.Length == 0) return ".";

        bool rooted = path[0] == '/';
        int n = path.Length;

        // lazybuf: only allocate when the output diverges from the input.
        char[]? buf = null;
        int w = 0;
        void Append(char c)
        {
            if (buf is null)
            {
                if (w < path.Length && path[w] == c)
                {
                    w++;
                    return;
                }
                buf = new char[path.Length];
                path.AsSpan(0, w).CopyTo(buf);
            }
            buf[w++] = c;
        }
        char Index(int i) => buf is not null ? buf[i] : path[i];

        int r = 0, dotdot = 0;
        if (rooted)
        {
            Append('/');
            r = 1;
            dotdot = 1;
        }

        while (r < n)
        {
            if (path[r] == '/')
            {
                // empty path element
                r++;
            }
            else if (path[r] == '.' && (r + 1 == n || path[r + 1] == '/'))
            {
                // . element
                r++;
            }
            else if (path[r] == '.' && path[r + 1] == '.' && (r + 2 == n || path[r + 2] == '/'))
            {
                // .. element: remove to last /
                r += 2;
                if (w > dotdot)
                {
                    // can backtrack
                    w--;
                    while (w > dotdot && Index(w) != '/') w--;
                }
                else if (!rooted)
                {
                    // cannot backtrack, but not rooted, so append .. element.
                    if (w > 0) Append('/');
                    Append('.');
                    Append('.');
                    dotdot = w;
                }
            }
            else
            {
                // real path element. add slash if needed
                if ((rooted && w != 1) || (!rooted && w != 0)) Append('/');
                // copy element
                for (; r < n && path[r] != '/'; r++) Append(path[r]);
            }
        }

        // Turn empty string into "."
        if (w == 0) return ".";
        return buf is null ? path[..w] : new string(buf, 0, w);
    }

    /// <summary>Go: <c>path.Split</c>.</summary>
    public static (string dir, string file) Split(string path)
    {
        int i = path.LastIndexOf('/');
        return (path[..(i + 1)], path[(i + 1)..]);
    }

    /// <summary>Go: <c>path.Join</c>.</summary>
    public static string Join(params ReadOnlySpan<string> elem)
    {
        int size = 0;
        foreach (string e in elem) size += e.Length;
        if (size == 0) return "";
        var sb = new System.Text.StringBuilder(size + elem.Length - 1);
        foreach (string e in elem)
        {
            if (sb.Length > 0 || e.Length != 0)
            {
                if (sb.Length > 0) sb.Append('/');
                sb.Append(e);
            }
        }
        return Clean(sb.ToString());
    }

    /// <summary>Go: <c>path.Base</c>.</summary>
    public static string Base(string path)
    {
        if (path.Length == 0) return ".";
        // Strip trailing slashes.
        ReadOnlySpan<char> p = path.AsSpan().TrimEnd('/');
        // Find the last element
        int i = p.LastIndexOf('/');
        if (i >= 0) p = p[(i + 1)..];
        // If empty now, it had only slashes.
        if (p.IsEmpty) return "/";
        return p.Length == path.Length ? path : new string(p);
    }

    /// <summary>Go: <c>path.IsAbs</c>.</summary>
    public static bool IsAbs(string path) => path.Length > 0 && path[0] == '/';

    /// <summary>Go: <c>path.Dir</c>.</summary>
    public static string Dir(string path)
    {
        (string dir, _) = Split(path);
        return Clean(dir);
    }
}
