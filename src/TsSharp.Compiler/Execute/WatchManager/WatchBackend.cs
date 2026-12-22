// Ported from TypeScript v7.1.2: tsc/internal/execute/watchmanager/watchbackend.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.FsWatch;
using TsSharp.TsPath;

namespace TsSharp.Execute.WatchManaging;

/// <summary>Go: <c>watchmanager.WatchBackend</c>. WatchBackend abstracts fswatch.Watcher for testing.</summary>
public interface WatchBackend
{
    (IGoCloser[] closers, Exception err) WatchDirectories(WatchDirectoryRequest[] requests);
}

/// <summary>Go: <c>watchmanager.WatchEvent</c>.</summary>
public struct WatchEvent
{
    public RootedPath Path;
    public EventKind Kind;
}

/// <summary>Go: <c>watchmanager.WatchCallback</c>.</summary>
public delegate void WatchCallback(List<WatchEvent> events, Exception err);

/// <summary>Go: <c>watchmanager.WatchDirectoryRequest</c>.</summary>
public struct WatchDirectoryRequest
{
    public RootedDirectoryPath Dir;
    public WatchCallback Callback;
    public bool Recursive;
    public Func<RootedPath, bool> Ignore;
}

/// <summary>
/// Go: <c>watchmanager.CommandLineTestingWithWatchBackend</c>. CommandLineTestingWithWatchBackend is an optional
/// extension of CommandLineTesting that supplies a WatchBackend for test mode.
/// </summary>
public interface CommandLineTestingWithWatchBackend
{
    WatchBackend WatchBackend();
}

/// <summary>Go: <c>watchmanager.FSWatchBackend</c>.</summary>
public sealed class FSWatchBackend : WatchBackend
{
    public TsSharp.FsWatch.Watcher Inner;

    public (IGoCloser[] closers, Exception err) WatchDirectories(WatchDirectoryRequest[] requests)
    {
        var fswatchRequests = new TsSharp.FsWatch.WatchDirectoryRequest[requests.Length];
        for (int i = 0; i < requests.Length; i++)
        {
            var request = requests[i];
            var opts = new List<WatchOption>();
            if (request.Recursive)
            {
                opts.Add(FsWatchUtil.WithRecursive());
            }
            if (request.Ignore != null)
            {
                opts.Add(FsWatchUtil.WithIgnore(path => request.Ignore(TsPathUtil.RootedPathFromAbsolute(path))));
            }
            fswatchRequests[i] = new TsSharp.FsWatch.WatchDirectoryRequest
            {
                Dir = request.Dir.AsString(),
                Callback = (events, err) =>
                {
                    var typedEvents = new List<WatchEvent>(events?.Count ?? 0);
                    if (events != null)
                    {
                        foreach (var e in events)
                        {
                            typedEvents.Add(new WatchEvent
                            {
                                Path = TsPathUtil.RootedPathFromAbsolute(e.Path),
                                Kind = e.Kind,
                            });
                        }
                    }
                    request.Callback(typedEvents, err);
                },
                Options = opts.ToArray(),
            };
        }
        var (watches, werr) = Inner.WatchDirectories(fswatchRequests);
        if (werr != null)
        {
            return (null, werr);
        }
        var closers = new IGoCloser[watches.Length];
        for (int i = 0; i < watches.Length; i++)
        {
            closers[i] = watches[i];
        }
        return (closers, null);
    }
}

public static partial class WatchManagerUtil
{
    public static bool ShouldIgnoreWatchPath(RootedPath path)
    {
        string text = path.AsString();
        return text.EndsWith("/.git", StringComparison.Ordinal) ||
            text.Contains("/.git/", StringComparison.Ordinal) ||
            text.Contains("/node_modules/.", StringComparison.Ordinal) ||
            text.Contains("/.#", StringComparison.Ordinal);
    }

    public static bool CanWatchDirectory(RootedDirectoryPath dir)
    {
        var components = dir.Components();
        int length = components.Length;
        if (length <= 2)
        {
            return false;
        }
        int rootLength = PerceivedOsRootLengthForWatching(components);
        return length > rootLength + 1;
    }

    public static int PerceivedOsRootLengthForWatching(string[] components)
    {
        int length = components.Length;
        if (length <= 1)
        {
            return 1;
        }
        string root = components[0];
        int indexAfterOsRoot = 1;
        bool isDosStyle = root.Length >= 2 && TsPathUtil.IsVolumeCharacter(root[0]) && root[1] == ':';

        if (root != "/" && !isDosStyle && components.Length > 1)
        {
            if (components[1].Length >= 2 && TsPathUtil.IsVolumeCharacter(components[1][0]) && components[1].EndsWith('$'))
            {
                if (length == 2)
                {
                    return 2;
                }
                indexAfterOsRoot = 2;
                isDosStyle = true;
            }
        }

        if (isDosStyle && (indexAfterOsRoot >= length || !StringUtil.EqualFold(components[indexAfterOsRoot], "users")))
        {
            return indexAfterOsRoot;
        }

        if (indexAfterOsRoot < length && StringUtil.EqualFold(components[indexAfterOsRoot], "workspaces"))
        {
            return indexAfterOsRoot + 1;
        }

        return indexAfterOsRoot + 2;
    }
}
