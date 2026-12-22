// Ported from TypeScript v7.1.2: tsc/internal/vfs/internal/internal.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using TsSharp.TsPath;

namespace TsSharp.Vfs.Internal;

/// <summary>Go: <c>internal.Common</c> — the parts of an <see cref="IFS"/> implemented on top of an <see cref="IGoFS"/>.</summary>
public sealed class Common
{
    /// <summary>Returns the file system rooted at <c>root</c> (e.g. "/" or "c:/"), or null.</summary>
    public required Func<string, IGoFS?> RootFor { get; init; }

    public Func<string, bool>? IsReparsePoint { get; init; }

    public (IGoFS? fsys, RootedDirectoryPath root, string rest) RootAndPath(RootedPath path)
    {
        _ = InternalUtil.RootLength(path.AsString());
        (RootedDirectoryPath root, string rest) = path.RootAndRelativePath();
        if (rest.Length == 0) rest = ".";
        return (RootFor(root.AsString()), root, rest);
    }

    public IFileInfo? Stat(RootedPath path)
    {
        (IGoFS? fsys, _, string rest) = RootAndPath(path);
        if (fsys is null) return null;
        (IFileInfo? stat, Exception? err) = GoFsUtil.Stat(fsys, rest);
        if (err is not null) return null;
        return stat;
    }

    public bool FileExists(RootedFilePath path)
    {
        IFileInfo? stat = Stat(path.AsPath());
        return stat is not null && !stat.IsDir;
    }

    public bool DirectoryExists(RootedDirectoryPath path)
    {
        IFileInfo? stat = Stat(path.AsPath());
        return stat is not null && stat.IsDir;
    }

    public Entries GetAccessibleEntries(RootedDirectoryPath path)
    {
        var files = new List<string>();
        var directories = new List<string>();
        var symlinks = new HashSet<string>();

        bool AddToResult(string name, FileMode mode, bool isLink)
        {
            if (mode.IsDir()) directories.Add(name);
            else if (mode.IsRegular()) files.Add(name);
            else return false;

            if (isLink) symlinks.Add(name);
            return true;
        }

        foreach (IDirEntry entry in GetEntries(path))
        {
            FileMode entryType = entry.Type;

            if (AddToResult(entry.Name, entryType, false)) continue;

            if ((entryType & FileMode.ModeSymlink) != 0)
            {
                // Easy case; UNIX-like system will clearly mark symlinks.
                IFileInfo? stat = Stat(path.ResolveFile(entry.Name).AsPath());
                if (stat is not null) AddToResult(entry.Name, stat.Mode, true);
                continue;
            }

            if ((entryType & FileMode.ModeIrregular) != 0 && IsReparsePoint is not null)
            {
                // Could be a Windows junction or other reparse point.
                // Check using the OS-specific helper.
                RootedFilePath fullPath = path.ResolveFile(entry.Name);
                if (IsReparsePoint(fullPath.AsString()))
                {
                    IFileInfo? stat = Stat(fullPath.AsPath());
                    if (stat is not null) AddToResult(entry.Name, stat.Mode, true);
                }
                continue;
            }
        }

        return new Entries(files.ToArray(), directories.ToArray(), symlinks);
    }

    private IDirEntry[] GetEntries(RootedDirectoryPath path)
    {
        (IGoFS? fsys, _, string rest) = RootAndPath(path.AsPath());
        if (fsys is null) return [];
        (IDirEntry[]? entries, Exception? err) = GoFsUtil.ReadDir(fsys, rest);
        if (err is not null || entries is null) return [];
        return entries;
    }

    public (string contents, bool ok) ReadFile(RootedFilePath path)
    {
        (IGoFS? fsys, _, string rest) = RootAndPath(path.AsPath());
        if (fsys is null) return ("", false);

        // PERF: Go reads the bytes into a fresh slice and reinterprets them as a string (decoding only for BOMs).
        // We decode straight from the source buffer (pooled for OS files) into the UTF-16 string.
        (string contents, Exception? err) = GoFsUtil.ReadFile(fsys, rest, static bytes => InternalUtil.DecodeBytes(bytes));
        if (err is not null) return ("", false);
        return (contents, true);
    }
}

public static class InternalUtil
{
    /// <summary>Go: <c>internal.RootLength</c>.</summary>
    public static int RootLength(string p)
    {
        int l = TsPathUtil.GetEncodedRootLength(p);
        if (l == 0) throw new InvalidOperationException($"vfs: path \"{p}\" is not absolute");
        if (l < 0) return ~l;
        return l;
    }

    /// <summary>Go: <c>internal.SplitPath</c>.</summary>
    public static (string rootName, string rest) SplitPath(string p)
    {
        p = TsPathUtil.NormalizePath(p);
        int l = RootLength(p);
        string rootName = p[..l];
        string rest = p[l..];
        rest = TsPathUtil.RemoveTrailingDirectorySeparator(rest);
        return (rootName, rest);
    }

    /// <summary>
    /// Go: <c>decodeBytes</c>, producing UTF-16. A UTF-16 BOM (FF FE / FE FF) decodes the rest as UTF-16 (unpaired
    /// surrogates become U+FFFD; a trailing odd byte is dropped, like Go's <c>binary.Read</c> + <c>utf16.Decode</c>);
    /// a UTF-8 BOM is stripped; everything else is UTF-8. Go keeps invalid UTF-8 bytes in its strings and every
    /// consumer decodes each such byte as one U+FFFD (<c>utf8.DecodeRuneInString</c>), so we decode every invalid byte
    /// to exactly one U+FFFD (not .NET's "maximal subpart" rule). This keeps UTF-16 positions equal to tsgo's
    /// converted positions (see docs/ORACLE.md).
    /// </summary>
    public static string DecodeBytes(ReadOnlySpan<byte> s)
    {
        if (s.Length >= 2)
        {
            if (s[0] == 0xFF && s[1] == 0xFE) return DecodeUtf16(s[2..], littleEndian: true);
            if (s[0] == 0xFE && s[1] == 0xFF) return DecodeUtf16(s[2..], littleEndian: false);
        }
        if (s.Length >= 3 && s[0] == 0xEF && s[1] == 0xBB && s[2] == 0xBF) s = s[3..];
        return DecodeUtf8(s);
    }

    /// <summary>Decodes UTF-8 the way Go reads a string rune by rune: each invalid byte is one U+FFFD.</summary>
    public static string DecodeUtf8(ReadOnlySpan<byte> s)
    {
        if (s.IsEmpty) return "";
        if (Utf8.IsValid(s)) return Encoding.UTF8.GetString(s);
        return DecodeInvalidUtf8(s);
    }

    private static string DecodeInvalidUtf8(ReadOnlySpan<byte> s)
    {
        // Every byte yields at most one UTF-16 unit (a 4-byte sequence yields 2), so s.Length units always suffice.
        char[]? rented = null;
        Span<char> buffer = s.Length <= 512 ? stackalloc char[512] : (rented = TsSharp.Core.BufferPool<char>.Rent(s.Length));
        try
        {
            int w = 0;
            int i = 0;
            while (i < s.Length)
            {
                // Bulk-convert the valid run; ToUtf16 stops at the first byte that does not start a complete, valid
                // sequence, which is exactly where Go's utf8.DecodeRune returns (RuneError, 1).
                OperationStatus status = Utf8.ToUtf16(s[i..], buffer[w..], out int read, out int written,
                    replaceInvalidSequences: false, isFinalBlock: true);
                i += read;
                w += written;
                if (status == OperationStatus.Done) break;
                buffer[w++] = '\uFFFD';
                i++;
            }
            return new string(buffer[..w]);
        }
        finally
        {
            if (rented is not null) TsSharp.Core.BufferPool<char>.Return(rented);
        }
    }

    /// <summary>Go: <c>decodeUtf16</c>: <c>string(utf16.Decode(ints))</c> — unpaired surrogates become U+FFFD; an odd
    /// trailing byte is ignored.</summary>
    private static string DecodeUtf16(ReadOnlySpan<byte> s, bool littleEndian)
    {
        int n = s.Length / 2;
        if (n == 0) return "";
        ReadOnlySpan<ushort> source = MemoryMarshal.Cast<byte, ushort>(s[..(n * 2)]);
        char[]? rented = null;
        Span<char> units = n <= 512 ? stackalloc char[512] : (rented = TsSharp.Core.BufferPool<char>.Rent(n));
        try
        {
            units = units[..n];
            Span<ushort> dest = MemoryMarshal.Cast<char, ushort>(units);
            if (littleEndian == BitConverter.IsLittleEndian) source.CopyTo(dest);
            else BinaryPrimitives.ReverseEndianness(source, dest);
            for (int i = 0; i < units.Length; i++)
            {
                char c = units[i];
                if (char.IsHighSurrogate(c) && i + 1 < units.Length && char.IsLowSurrogate(units[i + 1])) i++;
                else if (char.IsSurrogate(c)) units[i] = '\uFFFD';
            }
            return new string(units);
        }
        finally
        {
            if (rented is not null) TsSharp.Core.BufferPool<char>.Return(rented);
        }
    }
}
