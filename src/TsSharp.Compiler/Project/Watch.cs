// Ported from TypeScript v7.1.2: tsc/internal/project/watch.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;
using TsSharp.NativePath;

namespace TsSharp.Projects;

public readonly record struct WatcherID(string Value)
{
    public bool IsEmpty => string.IsNullOrEmpty(Value);

    public override string ToString() => Value ?? "";
}

/// <summary>
/// watchRegistry tracks the current watch globs and how many individual
/// WatchedFiles reference each glob. It provides ref-count helpers so callers
/// don't manipulate the map directly.
///
/// All methods are safe for concurrent use; locking is handled internally.
/// </summary>
internal sealed class WatchRegistry
{
    internal readonly record struct Key(string Pattern, WatchKind Kind);

    private sealed class Value(WatcherID id)
    {
        public int count;
        public readonly WatcherID id = id;
    }

    private readonly Lock mu = new();
    private readonly Dictionary<Key, Value> entries = [];
    private readonly HashSet<WatcherID> pending = [];

    /// <summary>
    /// Acquire increments the ref count for a watcher. If this is the first
    /// reference (count goes from 0 to 1), it returns true so the caller knows
    /// to register the watcher with the client.
    /// </summary>
    public bool Acquire(FileSystemWatcher watcher, WatcherID id)
    {
        Key key = KeyOf(watcher);
        lock (mu)
        {
            if (!entries.TryGetValue(key, out Value? value)) entries.Add(key, value = new Value(id));
            return ++value.count == 1;
        }
    }

    /// <summary>
    /// Release decrements the ref count for a watcher. If no references remain,
    /// the entry is removed and the function returns the WatcherID and true so
    /// the caller knows to unregister the watcher from the client.
    /// </summary>
    public (WatcherID id, bool removed) Release(FileSystemWatcher watcher)
    {
        Key key = KeyOf(watcher);
        lock (mu)
        {
            if (!entries.TryGetValue(key, out Value? value)) return default;
            if (value.count <= 1)
            {
                entries.Remove(key);
                return (value.id, true);
            }
            value.count--;
            return default;
        }
    }

    /// <summary>MarkPending records that a watcher's registration failed and needs retry.</summary>
    public void MarkPending(WatcherID id)
    {
        lock (mu) pending.Add(id);
    }

    /// <summary>ClearPending removes a watcher from the pending set after successful registration.</summary>
    public void ClearPending(WatcherID id)
    {
        lock (mu) pending.Remove(id);
    }

    /// <summary>IsPending returns true if the watcher needs retry due to a previous failure.</summary>
    public bool IsPending(WatcherID id)
    {
        lock (mu) return pending.Contains(id);
    }

    /// <summary>
    /// toFileSystemWatcherKey produces a deduplication key for a file system watcher.
    /// Note: this key is a simple string concatenation of the base and pattern, so
    /// structurally different watchers (Pattern vs RelativePattern, URI vs WorkspaceFolder)
    /// could theoretically collide. In practice, workspace watchers use plain Pattern
    /// with filesystem paths while outside-workspace watchers use RelativePattern with
    /// file:// URIs, so collisions don't occur.
    /// </summary>
    internal static Key KeyOf(FileSystemWatcher w) => new(WatchUtil.GlobString(w), w.Kind ?? WatchKind.Create | WatchKind.Change | WatchKind.Delete);

    // ---- for tests

    internal int Count
    {
        get
        {
            lock (mu) return entries.Count;
        }
    }
}

public sealed class PatternsAndIgnored
{
    internal static readonly PatternsAndIgnored Empty = new();

    public List<RootedDirectoryPath>? directoriesOutsideWorkspace;
    public List<string>? patternsInsideWorkspace;

    /// <summary>Only for the log.</summary>
    public HashSet<RootedDirectoryPath>? ignored;
}

public readonly record struct Watchers(
    WatcherID WatcherID, FileSystemWatcher[] WorkspaceWatchers, FileSystemWatcher[] OutsideWorkspaceWatchers, HashSet<RootedDirectoryPath>? IgnoredPaths);

/// <summary>Some files that the client is asked to watch, for one reason. What to watch is worked out when it is asked for.</summary>
public sealed class WatchedFiles<T>
{
    private readonly string name;
    private readonly WatchKind watchKind;
    private readonly bool hasRelativePatternCapability;
    private readonly Func<T?, PatternsAndIgnored> computeGlobPatterns;
    private readonly T? input;

    // Protects what follows. Go: a RWMutex and a Once.
    private readonly Lock mu = new();
    private bool isComputed;
    private FileSystemWatcher[] workspaceWatchers;
    private FileSystemWatcher[] outsideWorkspaceWatchers;
    private HashSet<RootedDirectoryPath>? ignored;
    private ulong id;

    public WatchedFiles(string name, WatchKind watchKind, bool hasRelativePatternCapability, Func<T?, PatternsAndIgnored> computeGlobPatterns)
        : this(name, watchKind, hasRelativePatternCapability, computeGlobPatterns, default, [], []) =>
        id = WatchUtil.NextWatcherID();

    private WatchedFiles(
        string name, WatchKind watchKind, bool hasRelativePatternCapability, Func<T?, PatternsAndIgnored> computeGlobPatterns, T? input,
        FileSystemWatcher[] workspaceWatchers, FileSystemWatcher[] outsideWorkspaceWatchers)
    {
        this.name = name;
        this.watchKind = watchKind;
        this.hasRelativePatternCapability = hasRelativePatternCapability;
        this.computeGlobPatterns = computeGlobPatterns;
        this.input = input;
        this.workspaceWatchers = workspaceWatchers;
        this.outsideWorkspaceWatchers = outsideWorkspaceWatchers;
    }

    public Watchers Watchers()
    {
        lock (mu)
        {
            if (!isComputed)
            {
                Compute();
                isComputed = true;
            }
            return new Watchers(new WatcherID(name + " watcher " + id), workspaceWatchers, outsideWorkspaceWatchers, ignored);
        }
    }

    private void Compute()
    {
        PatternsAndIgnored result = computeGlobPatterns(input);
        // Never ask the client to watch network locations; see nativepath.IsNetworkPath.
        List<string> globs = result.patternsInsideWorkspace?.FindAll(static pattern => !NativePathUtil.IsNetworkPath(pattern)) ?? [];
        List<RootedDirectoryPath> dirsOutside = result.directoriesOutsideWorkspace?.FindAll(static dir => !NativePathUtil.IsNetworkPath(dir.AsString())) ?? [];
        WatchUtil.SortAndCompact(globs, StringUtil.CompareCodePoints);
        WatchUtil.SortAndCompact(dirsOutside, static (a, b) => a.Compare(b));

        // ignored is only used for logging and doesn't affect watcher identity
        ignored = result.ignored;
        bool changed = false;
        if (!Matches(workspaceWatchers, globs, static glob => glob))
        {
            workspaceWatchers = [.. globs.ConvertAll(glob => new FileSystemWatcher { GlobPattern = new PatternOrRelativePattern(glob), Kind = watchKind })];
            changed = true;
        }
        if (!Matches(outsideWorkspaceWatchers, dirsOutside, dir => WatchUtil.RecursiveDirectoryGlobPattern(dir, hasRelativePatternCapability)))
        {
            outsideWorkspaceWatchers = [.. dirsOutside.ConvertAll(dir => WatchUtil.NewRecursiveDirectoryWatcher(dir, watchKind, hasRelativePatternCapability))];
            changed = true;
        }
        if (changed) id = WatchUtil.NextWatcherID();
    }

    private static bool Matches<E>(FileSystemWatcher[] watchers, List<E> wanted, Func<E, string> glob)
    {
        if (watchers.Length != wanted.Count) return false;
        for (int i = 0; i < watchers.Length; i++)
        {
            if (WatchUtil.GlobString(watchers[i]) != glob(wanted[i])) return false;
        }
        return true;
    }

    public WatcherID ID() => Watchers().WatcherID;

    public string Name() => name;

    public WatchKind WatchKind() => watchKind;

    public WatchedFiles<T> Clone(T input)
    {
        lock (mu)
        {
            return new WatchedFiles<T>(name, watchKind, hasRelativePatternCapability, computeGlobPatterns, input, workspaceWatchers, outsideWorkspaceWatchers);
        }
    }
}

internal static class WatchUtil
{
    private const int minWatchLocationDepth = 2;

    private static ulong s_watcherID;

    internal static ulong NextWatcherID() => Interlocked.Increment(ref s_watcherID);

    internal static PatternsAndIgnored Identity(PatternsAndIgnored? input) => input ?? PatternsAndIgnored.Empty;

    internal static void SortAndCompact<T>(List<T> items, Comparison<T> compare)
    {
        items.Sort(compare);
        int count = 0;
        for (int i = 0; i < items.Count; i++)
        {
            if (i == 0 || compare(items[count - 1], items[i]) != 0) items[count++] = items[i];
        }
        items.RemoveRange(count, items.Count - count);
    }

    /// <summary>
    /// NewWatchedFilesForPaths creates a watcher for exact file paths, routing files outside the workspace
    /// through directory-based external watchers so clients can use URI-based RelativePatterns when supported.
    /// </summary>
    internal static WatchedFiles<RootedFilePath[]> NewWatchedFilesForPaths(
        string name, WatchKind watchKind, bool hasRelativePatternCapability, RootedDirectoryPath workspaceDirectory, CaseSensitivity caseSensitivity) =>
        new(name, watchKind, hasRelativePatternCapability, files =>
        {
            var result = new PatternsAndIgnored();
            PathKey workspace = caseSensitivity.PathKey(workspaceDirectory.AsPath());
            foreach (RootedFilePath fileName in files ?? [])
            {
                if (workspace.ContainsPath(caseSensitivity.PathKey(fileName.AsPath()))) (result.patternsInsideWorkspace ??= []).Add(fileName.AsString());
                else (result.directoriesOutsideWorkspace ??= []).Add(fileName.Directory());
            }
            return result;
        });

    /// <summary>Go: <c>fileSystemWatcherGlobString</c>.</summary>
    internal static string GlobString(FileSystemWatcher w)
    {
        if (w.GlobPattern.Pattern is { } pattern) return pattern;
        if (w.GlobPattern.RelativePattern is not { } relative) return "";
        if (relative.BaseUri.WorkspaceFolder is not null) throw new InvalidOperationException("workspace folder-based relative patterns not implemented");
        return (relative.BaseUri.URI is { } uri ? uri.ToString() : "") + "/" + relative.Pattern;
    }

    internal static Func<SyncMap<PathKey, RootedFilePath>?, PatternsAndIgnored> CreateResolutionLookupGlobMapper(
        RootedDirectoryPath workspaceDirectory, RootedDirectoryPath libDirectory, RootedDirectoryPath projectDirectory, CaseSensitivity caseSensitivity)
    {
        PathKey workspaceDirectoryPath = caseSensitivity.PathKey(workspaceDirectory.AsPath());
        PathKey projectDirectoryPath = caseSensitivity.PathKey(projectDirectory.AsPath());
        PathKey libDirectoryPath = caseSensitivity.PathKey(libDirectory.AsPath());

        return data =>
        {
            var seenDirs = new HashSet<PathKey>();
            bool includeWorkspace = false, includeRoot = false, includeLib = false;
            var nodeModulesDirectories = new Dictionary<PathKey, RootedDirectoryPath>();
            var externalDirectories = new Dictionary<PathKey, RootedDirectoryPath>();
            data?.Range((path, fileName) =>
            {
                if (path.IsDynamic()) return true;
                // Assuming all of the input paths are file paths, we can avoid
                // duplicate work by only taking one file per dir, since their outputs
                // will always be the same.
                PathKey parent = path.Parent();
                if (!seenDirs.Add(parent)) return true;

                if (workspaceDirectoryPath.ContainsPath(path)) includeWorkspace = true;
                else if (projectDirectoryPath.ContainsPath(path)) includeRoot = true;
                else if (libDirectoryPath.ContainsPath(path)) includeLib = true;
                else if (path.SplitAtCanonicalComponent("node_modules") is (_, var nodeModulesDirectory, true))
                {
                    (_, RootedDirectoryPath presentationDirectory, bool presentationOK) = caseSensitivity.SplitFilePathAtComponent(fileName, "node_modules");
                    if (!presentationOK) throw new InvalidOperationException("canonical node_modules path did not have a presentation component");
                    nodeModulesDirectories[nodeModulesDirectory] = presentationDirectory;
                }
                else externalDirectories[parent] = fileName.Directory();
                return true;
            });

            var globs = new List<string>();
            if (includeWorkspace) globs.Add(GetRecursiveGlobPattern(workspaceDirectory));
            if (includeRoot) globs.Add(GetRecursiveGlobPattern(projectDirectory));
            if (includeLib) globs.Add(GetRecursiveGlobPattern(libDirectory));
            foreach (RootedDirectoryPath dir in nodeModulesDirectories.Values) globs.Add(GetRecursiveGlobPattern(dir));
            (List<RootedDirectoryPath>? outsideDirs, HashSet<RootedDirectoryPath>? ignored) = CommonParents(externalDirectories.Values, caseSensitivity);
            return new PatternsAndIgnored { directoriesOutsideWorkspace = outsideDirs, patternsInsideWorkspace = globs, ignored = ignored };
        };
    }

    internal static (List<RootedDirectoryPath>? parents, HashSet<RootedDirectoryPath>? ignored) CommonParents(ICollection<RootedDirectoryPath> directories, CaseSensitivity caseSensitivity)
    {
        if (directories.Count == 0) return (null, null);
        (RootedDirectoryPath[]? parents, HashSet<RootedDirectoryPath>? ignored) =
            TsPathUtil.GetCommonParentDirectories([.. directories], minWatchLocationDepth, GetPathComponentsForWatching, caseSensitivity);
        return (parents is null ? null : [.. parents], ignored);
    }

    internal static PatternsAndIgnored GetTypingsLocationsGlobs(
        IReadOnlyCollection<RootedPath> typingsFiles, RootedDirectoryPath typingsLocation, RootedDirectoryPath workspaceDirectory, CaseSensitivity caseSensitivity)
    {
        bool includeTypingsLocation = false, includeWorkspace = false;
        var externalDirectories = new Dictionary<PathKey, RootedDirectoryPath>();
        foreach (RootedPath fileName in typingsFiles)
        {
            if (caseSensitivity.ContainsPath(typingsLocation, fileName)) includeTypingsLocation = true;
            else if (caseSensitivity.ContainsPath(workspaceDirectory, fileName)) includeWorkspace = true;
            else
            {
                RootedDirectoryPath directory = fileName.Directory();
                externalDirectories[caseSensitivity.PathKey(directory.AsPath())] = directory;
            }
        }
        (List<RootedDirectoryPath>? externalDirectoryParents, HashSet<RootedDirectoryPath>? ignored) = CommonParents(externalDirectories.Values, caseSensitivity);
        var globs = new List<string>();
        if (includeWorkspace) globs.Add(GetRecursiveGlobPattern(workspaceDirectory));
        if (includeTypingsLocation) globs.Add(GetRecursiveGlobPattern(typingsLocation));
        return new PatternsAndIgnored { directoriesOutsideWorkspace = externalDirectoryParents, patternsInsideWorkspace = globs, ignored = ignored };
    }

    internal static string[] GetPathComponentsForWatching(RootedDirectoryPath path)
    {
        string[] components = path.Components();
        int rootLength = PerceivedOsRootLengthForWatching(components);
        if (rootLength <= 1) return components;
        string newRoot = TsPathUtil.CombinePaths(components[0], components[1..rootLength]);
        return [newRoot, .. components.AsSpan(rootLength)];
    }

    private static int PerceivedOsRootLengthForWatching(string[] pathComponents)
    {
        int length = pathComponents.Length;
        if (length <= 1) return length;
        string root = pathComponents[0];
        // Group UNC roots (//server/share) into a single component
        if (root.StartsWith("//", StringComparison.Ordinal)) return 2;
        if (root.Length == 3 && TsPathUtil.IsVolumeCharacter(root[0]) && root[1] == ':' && root[2] == '/')
        {
            // Windows-style volume
            // Group C:/Users/username into a single component
            return pathComponents[1].Equals("users", StringComparison.OrdinalIgnoreCase) ? Math.Min(3, length) : 1;
        }
        // Group /home/username or /Users/username into a single component
        return pathComponents[1] == "home" || pathComponents[1].Equals("Users", StringComparison.OrdinalIgnoreCase) ? Math.Min(3, length) : 1;
    }

    internal static string GetRecursiveGlobPattern(RootedDirectoryPath directory) => TsPathUtil.RemoveTrailingDirectorySeparator(directory.AsString()) + "/**/*";

    /// <summary>
    /// recursiveDirectoryGlobPattern returns the string form of a recursive watcher
    /// for the given directory that would be produced by newRecursiveDirectoryWatcher.
    /// </summary>
    internal static string RecursiveDirectoryGlobPattern(RootedDirectoryPath directory, bool useRelativePattern) =>
        useRelativePattern ? LsConvUtil.PathToDocumentURI(directory.AsPath()) + "/**/*" : GetRecursiveGlobPattern(directory);

    /// <summary>
    /// newRecursiveDirectoryWatcher creates a FileSystemWatcher for recursively
    /// watching a directory. When useRelativePattern is true, a RelativePattern with
    /// a file:// base URI is used; otherwise a plain glob Pattern is used.
    /// </summary>
    internal static FileSystemWatcher NewRecursiveDirectoryWatcher(RootedDirectoryPath directory, WatchKind kind, bool useRelativePattern) => new()
    {
        GlobPattern = useRelativePattern
            ? new PatternOrRelativePattern(new RelativePattern { BaseUri = new WorkspaceFolderOrURI(new URI(LsConvUtil.PathToDocumentURI(directory.AsPath()))), Pattern = "**/*" })
            : new PatternOrRelativePattern(GetRecursiveGlobPattern(directory)),
        Kind = kind,
    };
}
