// Backends of tsc/internal/fswatch that are not ported yet: kqueue.go (macOS fallback, BSDs) and fanotify_linux.go.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Default() never selects them (FSEvents is available on every supported macOS, inotify on Linux), so the only way to
// reach them is to ask for Kqueue() or Fanotify() explicitly, which fails clearly.
#nullable disable
using System;

namespace TsSharp.FsWatch;

/// <summary>Go: <c>kqueueBackend</c> (kqueue.go), not ported.</summary>
internal static class kqueueBackendStub
{
    internal static void init()
    {
        FsWatchUtil.kqueueWatcher.factory = static () => throw new NotImplementedException("port: fswatch/kqueue.go:newKqueueBackend");
    }
}

/// <summary>
/// Go: <c>fanotifyBackend</c> (fanotify_linux.go), not ported. DIVERGENCE: Go reports fanotify as available on
/// kernels ≥ 5.13 and Default() prefers it on Linux; here it stays unavailable, so Default() returns inotify (Go's own
/// fallback when fanotify is unavailable, and the backend fanotify falls back to per directory).
/// </summary>
internal static class fanotifyBackendStub
{
    internal static void init()
    {
    }
}
