// Ported from TypeScript v7.1.2: tsc/internal/bundled/bundled.go, tsc/internal/bundled/embed.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// The lib .d.ts files under Bundled/libs are copied verbatim from the reference by
// scripts/sync_bundled_libs.py and embedded as manifest resources named "libs/<file name>".
// Each file starts with the Microsoft copyright notice (Bundled/CopyrightNotice.txt), which must be kept.
//
// Not ported yet (needs the vfs package): WrapFS / wrappedFS (an FS that serves the "bundled:///"
// scheme from the embedded files and forwards everything else). The path logic it needs is here:
// IsBundled, TryReadFile, FileExists, DirectoryExists, GetAccessibleEntries, Stat-like queries.
using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;

namespace TsSharp.Bundled;

public static partial class BundledUtil
{
    /// <summary>True if the bundled files are implemented through an embedded FS (Go: <c>bundled.Embedded</c>;
    /// ts-sharp always embeds).</summary>
    public const bool Embedded = true;

    /// <summary>URI scheme of the virtual bundled file system (Go: <c>scheme</c> in embed.go).</summary>
    public const string Scheme = "bundled:///";

    /// <summary>The directory containing the bundled lib.d.ts files (Go: <c>bundled.LibPath()</c>).</summary>
    public const string LibPath = Scheme + "libs";

    private const string LibsDirectory = "libs";
    private const string LibsPrefix = "libs/";

    /// <summary>Go: <c>splitPath</c>. Returns the part of <paramref name="path"/> after the scheme.</summary>
    internal static bool TrySplitPath(string path, out string rest)
    {
        if (path.StartsWith(Scheme, StringComparison.Ordinal))
        {
            rest = path.Substring(Scheme.Length);
            return true;
        }
        rest = "";
        return false;
    }

    /// <summary>Go: <c>bundled.IsBundled</c>.</summary>
    public static bool IsBundled(string path) => path.StartsWith(Scheme, StringComparison.Ordinal);

    // Go: embeddedContents (map "libs/<name>" -> contents). Contents are decoded lazily, once. (A nested class so the
    // array is created after LibNames, which lives in another part of this partial class.)
    private static class Contents
    {
        internal static readonly string?[] Texts = new string?[LibNames.Length];
    }

    private static int IndexOfLib(string name) => Array.BinarySearch(LibNames, name, StringComparer.Ordinal);

    /// <summary>Returns the contents of the bundled lib file <paramref name="libName"/> (e.g. "lib.es5.d.ts"),
    /// or null if there is no such lib.</summary>
    public static string? GetLibContents(string libName)
    {
        int i = IndexOfLib(libName);
        if (i < 0) return null;
        string? text = Volatile.Read(ref Contents.Texts[i]);
        if (text is null)
        {
            text = LoadResource(LibsPrefix + libName);
            text = Interlocked.CompareExchange(ref Contents.Texts[i], text, null) ?? text;
        }
        return text;
    }

    private static string LoadResource(string resourceName)
    {
        using Stream stream = typeof(BundledUtil).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException("bundled: missing embedded resource " + resourceName);
        // Go embeds the raw bytes as a string; the files are UTF-8 without a BOM, so a plain UTF-8 decode
        // (no BOM stripping) gives the same text.
        if (stream is UnmanagedMemoryStream memory)
        {
            unsafe
            {
                // The resource is a part of the executable, which stays mapped: decode it where it is.
                return Encoding.UTF8.GetString(memory.PositionPointer, checked((int)memory.Length));
            }
        }
        using var reader = new StreamReader(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), detectEncodingFromByteOrderMarks: false);
        return reader.ReadToEnd();
    }

    /// <summary>Go: <c>wrappedFS.ReadFile</c> for bundled paths. Returns false if <paramref name="path"/> is not a
    /// bundled path or no such bundled file exists.</summary>
    public static bool TryReadFile(string path, out string contents)
    {
        if (TrySplitPath(path, out string rest) && rest.StartsWith(LibsPrefix, StringComparison.Ordinal))
        {
            string? text = GetLibContents(rest.Substring(LibsPrefix.Length));
            if (text is not null)
            {
                contents = text;
                return true;
            }
        }
        contents = "";
        return false;
    }

    /// <summary>Go: <c>wrappedFS.FileExists</c> for a bundled path.</summary>
    public static bool FileExists(string path) =>
        TrySplitPath(path, out string rest) && rest.StartsWith(LibsPrefix, StringComparison.Ordinal) &&
        IndexOfLib(rest.Substring(LibsPrefix.Length)) >= 0;

    /// <summary>Go: <c>wrappedFS.DirectoryExists</c> for a bundled path.</summary>
    public static bool DirectoryExists(string path) => TrySplitPath(path, out string rest) && rest == LibsDirectory;

    /// <summary>Go: <c>wrappedFS.GetAccessibleEntries</c> for a bundled path.</summary>
    public static (string[] Directories, string[] Files) GetAccessibleEntries(string path)
    {
        if (TrySplitPath(path, out string rest))
        {
            if (rest.Length == 0) return ([LibsDirectory], []);
            if (rest == LibsDirectory) return ([], LibNames);
        }
        return ([], []);
    }

    /// <summary>Go: <c>wrappedFS.Stat</c> for a bundled path: whether it exists, whether it is a directory, its
    /// name and its size in UTF-8 bytes (Go reports <c>len(contents)</c>).</summary>
    public static bool TryStat(string path, out bool isDirectory, out string name, out long size)
    {
        isDirectory = false;
        name = "";
        size = 0;
        if (!TrySplitPath(path, out string rest)) return false;
        if (rest.Length == 0 || rest == LibsDirectory)
        {
            isDirectory = true;
            name = rest;
            return true;
        }
        if (rest.StartsWith(LibsPrefix, StringComparison.Ordinal))
        {
            string libName = rest.Substring(LibsPrefix.Length);
            string? text = GetLibContents(libName);
            if (text is null) return false;
            name = libName;
            size = Encoding.UTF8.GetByteCount(text);
            return true;
        }
        return false;
    }

    /// <summary>The assembly that carries the embedded lib files.</summary>
    internal static Assembly ResourceAssembly => typeof(BundledUtil).Assembly;
}
