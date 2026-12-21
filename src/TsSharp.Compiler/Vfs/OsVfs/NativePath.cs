// Ported from TypeScript v7.1.2: tsc/internal/nativepath/{network.go, realpath_windows.go, realpath_linux.go,
// realpath_other.go, symlink_windows.go, symlink_other.go}
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// nativepath is only used by osvfs, so it lives in the Vfs folder (namespace TsSharp.NativePath).
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TsSharp.NativePath;

public static partial class NativePathUtil
{
    /// <summary>
    /// Go: <c>nativepath.IsNetworkPath</c>. Reports whether Windows may resolve path over the network: UNC paths
    /// (<c>//server/share</c>), Win32 device paths (<c>//?/...</c>, <c>//./...</c>), and NT object paths (<c>/??/...</c>),
    /// with either separator. Accessing such a path can make Windows authenticate to an arbitrary host, leaking
    /// credentials, so these paths are never accessed on any platform.
    /// </summary>
    public static bool IsNetworkPath(ReadOnlySpan<char> path)
    {
        if (path.Length < 2 || !IsAnyDirectorySeparator(path[0])) return false;
        if (IsAnyDirectorySeparator(path[1])) return true;
        return path.Length >= 3 && path[1] == '?' && path[2] == '?' && (path.Length == 3 || IsAnyDirectorySeparator(path[3]));
    }

    private static bool IsAnyDirectorySeparator(char c) => c is '/' or '\\';

    /// <summary>
    /// Go: <c>nativepath.Realpath</c>. On Windows this is what Node's fs.realpath.native does via libuv
    /// (CreateFile + GetFinalPathNameByHandle). Elsewhere it is realpath(3).
    /// </summary>
    public static (string path, Exception? err) Realpath(string path)
    {
        if (OperatingSystem.IsWindows()) return RealpathWindows(path);
        // DIVERGENCE: Go uses O_PATH + /proc/self/fd on Linux and filepath.EvalSymlinks elsewhere; realpath(3) gives
        // the same canonical path.
        return RealpathPosix(path);
    }

    /// <summary>Go: <c>nativepath.IsSymlinkOrReparsePoint</c>.</summary>
    public static bool IsSymlinkOrReparsePoint(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            if (path.Length >= 248) path = @"\\?\" + path;
            uint attributes = GetFileAttributesW(path);
            if (attributes == InvalidFileAttributes) return false;
            return (attributes & FileAttributeReparsePoint) != 0;
        }
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists && !Directory.Exists(path)) return false;
            return info.LinkTarget is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private const uint InvalidFileAttributes = 0xFFFFFFFF;
    private const uint FileAttributeReparsePoint = 0x400;

    private static (string path, Exception? err) RealpathWindows(string path)
    {
        SafeFileHandle? h;
        Exception? err;
        if (path.Length < 248)
        {
            (h, err) = OpenMetadata(path, useExtendedPath: false);
        }
        else
        {
            // For long paths Go defers to os.Open, which runs the path through fixLongPath (\\?\ prefix).
            (h, err) = OpenMetadata(path, useExtendedPath: true);
        }

        // Reserved DOS device names like "con" are interpreted as devices in the normal namespace, even when used as
        // path components. Avoid scanning every path; on failure, detect this rare case and retry with the extended
        // path syntax, which treats the components literally.
        if (err is not null && HasReservedPathComponent(path)) (h, err) = OpenMetadata(path, useExtendedPath: true);
        if (err is not null) return ("", err);

        using (h)
        {
            const uint VolumeNameDos = 0;
            Span<char> stackBuf = stackalloc char[310];
            char[]? heapBuf = null;
            Span<char> buf = stackBuf;
            uint n;
            while (true)
            {
                unsafe
                {
                    fixed (char* p = buf) n = GetFinalPathNameByHandleW(h!, p, (uint)buf.Length, VolumeNameDos);
                }
                if (n == 0) return ("", new IOException("GetFinalPathNameByHandle failed", Marshal.GetHRForLastWin32Error()));
                if (n < (uint)buf.Length) break;
                heapBuf = new char[n];
                buf = heapBuf;
            }

            ReadOnlySpan<char> s = buf[..(int)n];
            int nul = s.IndexOf('\0');
            if (nul >= 0) s = s[..nul];
            if (s.Length > 4 && s.StartsWith(@"\\?\"))
            {
                s = s[4..];
                if (s.Length > 3 && s.StartsWith("UNC"))
                {
                    // return path like \\server\share\...
                    return (string.Concat("\\", s[3..]), null);
                }
                return (new string(s), null);
            }
            return ("", new IOException("GetFinalPathNameByHandle returned unexpected path: " + new string(s)));
        }
    }

    private static (SafeFileHandle? handle, Exception? err) OpenMetadata(string path, bool useExtendedPath)
    {
        // based on https://github.com/microsoft/go-winio/blob/3c9576c9346a1892dee136329e7e15309e82fb4f/pkg/fs/resolve.go#L113
        string originalPath = path;
        if (useExtendedPath && (path.Length < 4 || (!path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal))))
        {
            try
            {
                path = Path.GetFullPath(path);
            }
            catch (Exception e)
            {
                return (null, e);
            }
            path = path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
        }

        const uint FileAnyAccess = 0;
        const uint FileShareAll = 0x01 | 0x02 | 0x04;
        const uint OpenExisting = 0x03;
        const uint FileFlagBackupSemantics = 0x0200_0000;

        SafeFileHandle h = CreateFileW(path, FileAnyAccess, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        if (h.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            h.Dispose();
            return (null, new IOException($"CreateFile {originalPath}: error {error}", error));
        }
        return (h, null);
    }

    private static bool HasReservedPathComponent(string path)
    {
        int componentStart = 0;
        for (int i = 0; i <= path.Length; i++)
        {
            if (i == path.Length || path[i] == '\\' || path[i] == '/')
            {
                ReadOnlySpan<char> component = path.AsSpan(componentStart, i - componentStart);
                if (HasReservedNamePrefix(component) && !IsLocalWindows(component)) return true;
                componentStart = i + 1;
            }
        }
        return false;
    }

    private static bool HasReservedNamePrefix(ReadOnlySpan<char> name)
    {
        if (name.Length < 3) return false;
        int a = name[0] | 0x20;
        int b = name[1] | 0x20;
        int c = name[2] | 0x20;
        return (a == 'c' && b == 'o' && (c == 'n' || c == 'm')) ||
            (a == 'p' && b == 'r' && c == 'n') ||
            (a == 'a' && b == 'u' && c == 'x') ||
            (a == 'n' && b == 'u' && c == 'l') ||
            (a == 'l' && b == 'p' && c == 't');
    }

    /// <summary>Go's <c>filepath.IsLocal</c> on Windows for one component: false for reserved device names
    /// (CON, PRN, AUX, NUL, COM1-9, LPT1-9, also with an extension or trailing spaces/dots, and CONIN$/CONOUT$).</summary>
    private static bool IsLocalWindows(ReadOnlySpan<char> component)
    {
        if (component.Length == 0) return false;
        // Trim everything after the first '.' and trailing spaces, as Windows does for device names.
        int dot = component.IndexOf('.');
        ReadOnlySpan<char> stem = dot >= 0 ? component[..dot] : component;
        stem = stem.TrimEnd(' ');
        if (stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) || stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase)) return false;
        if (stem.Length == 3)
        {
            return !(stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase));
        }
        if (stem.Length == 4 && (stem[..3].Equals("COM", StringComparison.OrdinalIgnoreCase) || stem[..3].Equals("LPT", StringComparison.OrdinalIgnoreCase)))
        {
            char d = stem[3];
            return !((d >= '1' && d <= '9') || d is '\u00B9' or '\u00B2' or '\u00B3');
        }
        return true;
    }

    private static (string path, Exception? err) RealpathPosix(string path)
    {
        IntPtr resolved = realpath(path, IntPtr.Zero);
        if (resolved == IntPtr.Zero)
        {
            return ("", new IOException($"realpath {path}: error {Marshal.GetLastPInvokeError()}"));
        }
        try
        {
            return (Marshal.PtrToStringUTF8(resolved) ?? "", null);
        }
        finally
        {
            free(resolved);
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static unsafe partial uint GetFinalPathNameByHandleW(SafeFileHandle hFile, char* lpszFilePath, uint cchFilePath, uint dwFlags);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileAttributesW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetFileAttributesW(string lpFileName);

    [LibraryImport("libc", EntryPoint = "realpath", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr realpath(string path, IntPtr resolvedPath);

    [LibraryImport("libc", EntryPoint = "free")]
    private static partial void free(IntPtr ptr);
}
