// Ported from TypeScript v7.1.2: tsc/internal/vfs/vfsmatch/prefetch.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.Vfs.VfsMatch;

/// <summary>Go: <c>prefetchedDirectory</c>.</summary>
internal readonly struct PrefetchedDirectory
{
    internal readonly RootedDirectoryPath RealPath;
    internal readonly Entries Entries;

    internal PrefetchedDirectory(RootedDirectoryPath realPath, Entries entries)
    {
        RealPath = realPath;
        Entries = entries;
    }
}

public static partial class VfsMatchUtil
{
    /// <summary>
    /// PrefetchDirectories reads the directories that globVisitor.visit is expected
    /// to walk using up to maxWorkers concurrent readers, so the subsequent ordered
    /// walk does not wait on sequential directory reads. The walk remains the source
    /// of truth and reads anything missing from the result itself.
    ///
    /// Each directory is queued at most once. Base paths are all marked as queued
    /// before any is read, so a walk from an ancestor base path stops at a
    /// descendant base path rather than reading its subtree again.
    ///
    /// Symlinked directories are not followed. Every prefetched directory is then
    /// reached through its only non-aliased spelling below a base path, so the
    /// prefetch cannot cycle and its result does not depend on scheduling. The walk
    /// reads symlinked subtrees itself, exactly as it would without a prefetch.
    ///
    /// If the host panics (throws), the remaining work is abandoned and the exception is
    /// re-thrown on the calling thread.
    /// </summary>
    internal static Dictionary<RootedDirectoryPath, PrefetchedDirectory> PrefetchDirectories(
        IFS host,
        GlobMatcher directoryMatcher,
        CaseSensitivity caseSensitivity,
        List<RootedDirectoryPath> basePaths,
        int depth,
        int maxWorkers)
    {
        DirectoryPrefetcher p = new(host, directoryMatcher, caseSensitivity, CoreUtil.NewWorkGroup(maxWorkers), basePaths.Count);
        List<PrefetchItem> items = new(basePaths.Count);
        foreach (RootedDirectoryPath basePath in basePaths)
        {
            if (p.Scheduled.Add(basePath))
            {
                items.Add(new PrefetchItem(basePath, default, depth));
            }
        }
        foreach (PrefetchItem item in items)
        {
            p.Queue(item);
        }
        p.Wg.RunAndWait();

        if (p.Panicked)
        {
            p.PanicValue!.Throw();
        }
        return p.Results;
    }
}

/// <summary>Go: <c>prefetchItem</c>.</summary>
internal readonly struct PrefetchItem
{
    internal readonly RootedDirectoryPath Path;

    // RealPath is empty when it must be resolved with the host.
    internal readonly RootedDirectoryPath RealPath;
    internal readonly int Depth;

    internal PrefetchItem(RootedDirectoryPath path, RootedDirectoryPath realPath, int depth)
    {
        Path = path;
        RealPath = realPath;
        Depth = depth;
    }
}

/// <summary>Go: <c>directoryPrefetcher</c>.</summary>
internal sealed class DirectoryPrefetcher
{
    private readonly IFS _host;
    private readonly GlobMatcher _directoryMatcher;
    private readonly CaseSensitivity _caseSensitivity;
    internal readonly IWorkGroup Wg;

    private readonly Lock _mu = new();
    internal readonly HashSet<RootedDirectoryPath> Scheduled; // Go: map[tspath.RootedDirectoryPath]struct{}
    internal bool Panicked;
    internal ExceptionDispatchInfo? PanicValue; // Go: panicValue any (the recovered panic)
    internal readonly Dictionary<RootedDirectoryPath, PrefetchedDirectory> Results = [];

    internal DirectoryPrefetcher(IFS host, GlobMatcher directoryMatcher, CaseSensitivity caseSensitivity, IWorkGroup wg, int scheduledHint)
    {
        _host = host;
        _directoryMatcher = directoryMatcher;
        _caseSensitivity = caseSensitivity;
        Wg = wg;
        Scheduled = new HashSet<RootedDirectoryPath>(scheduledHint);
    }

    internal void Queue(PrefetchItem item) => Wg.Queue(() => Run(item));

    private void Run(PrefetchItem item)
    {
        bool stop;
        lock (_mu)
        {
            stop = Panicked;
        }
        if (stop)
        {
            return;
        }

        (PrefetchedDirectory dir, List<PrefetchItem>? children, bool panicked, ExceptionDispatchInfo? panicValue) = Fetch(item);

        int unscheduledCount = 0;
        lock (_mu)
        {
            if (panicked)
            {
                if (!Panicked)
                {
                    Panicked = true;
                    PanicValue = panicValue;
                }
                return;
            }
            Results[item.Path] = dir;
            // unscheduled := children[:0] (filtered in place)
            if (children is not null)
            {
                for (int i = 0; i < children.Count; i++)
                {
                    PrefetchItem child = children[i];
                    if (Scheduled.Add(child.Path))
                    {
                        children[unscheduledCount++] = child;
                    }
                }
            }
        }

        for (int i = 0; i < unscheduledCount; i++)
        {
            Queue(children![i]);
        }
    }

    private (PrefetchedDirectory dir, List<PrefetchItem>? children, bool panicked, ExceptionDispatchInfo? panicValue) Fetch(PrefetchItem item)
    {
        // Go: defer func() { if r := recover(); r != nil { panicked, panicValue = true, r } }()
        try
        {
            RootedDirectoryPath realPath = item.RealPath;
            if (realPath.IsEmpty)
            {
                realPath = TsPathUtil.RootedDirectoryPathFromPath(_host.Realpath(item.Path.AsPath()));
            }
            Entries entries = _host.GetAccessibleEntries(item.Path);
            PrefetchedDirectory dir = new(realPath, entries);

            int depth = item.Depth;
            if (depth != VfsMatchUtil.UnlimitedDepth)
            {
                depth--;
                if (depth == 0)
                {
                    return (dir, null, false, null);
                }
            }

            List<PrefetchItem>? children = null;
            string absPrefix = TsPathUtil.EnsureTrailingDirectorySeparator(item.Path.AsString());
            foreach (string name in entries.Directories)
            {
                if (!_directoryMatcher.MatchesDirectoryParts(absPrefix, name))
                {
                    continue;
                }
                RootedDirectoryPath childPath = item.Path.ResolveDirectory(name);
                RootedDirectoryPath childRealPath = realPath.ResolveDirectory(name);
                if (entries.Symlinks is not null)
                {
                    if (entries.Symlinks.Contains(name))
                    {
                        continue;
                    }
                }
                else
                {
                    // The host does not report symlinks; resolve the child to find out.
                    RootedDirectoryPath resolved = TsPathUtil.RootedDirectoryPathFromPath(_host.Realpath(childPath.AsPath()));
                    if (_caseSensitivity.PathKey(resolved.AsPath()) != _caseSensitivity.PathKey(childRealPath.AsPath()))
                    {
                        continue;
                    }
                    childRealPath = resolved;
                }
                (children ??= []).Add(new PrefetchItem(childPath, childRealPath, depth));
            }
            return (dir, children, false, null);
        }
        catch (Exception e)
        {
            return (default, null, true, ExceptionDispatchInfo.Capture(e));
        }
    }
}
