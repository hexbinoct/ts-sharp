// Ported from TypeScript v7.1.2: tsc/internal/fswatch/canonicalize_other.go, canonicalize_darwin.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go selects one file per platform at build time; the port selects at run time (OperatingSystem.IsMacOS()).
#nullable disable
using System;
using System.IO;
using System.Runtime.InteropServices;
using TsSharp.Core;

namespace TsSharp.FsWatch;

internal sealed partial class fsWatcher
{
    internal (pathComparer comparer, Exception err) pathComparerFor(string dir)
    {
        if (!OperatingSystem.IsMacOS())
        {
            // canonicalize_other.go
            return (default, null);
        }
        // canonicalize_darwin.go
        if (name != "fsevents" && name != "kqueue")
        {
            return (default, null);
        }
        var (c, err) = FsWatchUtil.PathComparerForPath(dir);
        return (c.comparer, err);
    }
}

public static partial class FsWatchUtil
{
    internal static bool nativePathFolding => OperatingSystem.IsMacOS();

    internal static string foldNativePath(string s)
    {
        if (!OperatingSystem.IsMacOS())
        {
            throw new InvalidOperationException("fswatch: native path folding is only available on Darwin");
        }
        return darwinFfi.foldNativePath(s);
    }

    /// <summary>
    /// canonicalizePath is a no-op on platforms whose watchers report paths using the same bytes the caller provided.
    /// On macOS it normalizes watch keys, subscribed filenames, and incoming FSEvents paths to NFC. kqueue retains
    /// on-disk child spellings for its fd bookkeeping and directory events; on case-insensitive volumes, the native path
    /// comparer handles normalization differences when filtering WatchFile.
    /// </summary>
    internal static string canonicalizePath(string p) => OperatingSystem.IsMacOS() ? darwinFfi.normalizeNFC(p) : p;

    /// <summary>
    /// PathComparerForPath returns exact comparison on platforms without native Darwin watch aliases (it does not
    /// inspect the host filesystem). On macOS it queries an existing path's volume. Errors are returned to the caller; a
    /// failed query must not silently enable or disable native folding.
    /// </summary>
    public static (PathComparer comparer, Exception err) PathComparerForPath(string path)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return (default, null);
        }
        // _PC_CASE_SENSITIVE from sys/unistd.h. Query the watched volume rather
        // than assuming every volume mounted on macOS is case-insensitive.
        const int pcCaseSensitive = 11;
        long sensitive = darwinFfi.pathconf(path, pcCaseSensitive);
        if (sensitive < 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            return (default, GoErrors.Errorf("pathconf " + path + ": " + Marshal.GetPInvokeErrorMessage(errno), new IOException(Marshal.GetPInvokeErrorMessage(errno), errno)));
        }
        return (new PathComparer(new pathComparer(sensitive == 0)), null);
    }
}
