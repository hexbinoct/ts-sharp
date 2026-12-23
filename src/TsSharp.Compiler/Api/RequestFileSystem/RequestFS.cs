// Ported from TypeScript v7.1.2: tsc/internal/api/requestfilesystem/requestfilesystem.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Projects;
using TsSharp.Semver;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Api;

public sealed partial class RequestFileSystem
{
    /// <summary>The supplied file system is all there is.</summary>
    public const string KindFull = "full";

    /// <summary>The supplied file system comes before the host's.</summary>
    public const string KindLayer = "layer";

    /// <summary>The entries of a retained snapshot's requests come before the optional <see cref="FileSystem"/>.</summary>
    public const string KindSnapshot = "snapshot";

    /// <summary>Whether the request includes an explicit full replacement. (Go: also of a nil request.)</summary>
    public bool ReplacesFileSystem() => Kind == KindFull || (Kind == KindSnapshot && FileSystem is { Kind: KindFull });
}

/// <summary>
/// Go: <c>requestFileSystem</c>. The files that requests of the client brought along: all there are, or a layer over
/// the session's host file system. Its base is always the host, which may ask the client in turn; what the snapshots
/// before this one had is part of <see cref="paths"/>. Does not change.
/// </summary>
internal sealed partial class RequestFS : LayeredFileSystem, RebasableFileSystem, FileChangeExpander
{
    internal readonly bool isFull;
    private readonly IFS @base;
    internal readonly RootedDirectoryPath currentDirectory;
    private readonly CaseSensitivity caseSensitivity;
    internal readonly RequestPathNode paths;

    private RequestFS(bool isFull, IFS @base, RootedDirectoryPath currentDirectory, CaseSensitivity caseSensitivity, RequestPathNode paths)
    {
        this.isFull = isFull;
        this.@base = @base;
        this.currentDirectory = currentDirectory;
        this.caseSensitivity = caseSensitivity;
        this.paths = paths;
    }

    /// <summary>
    /// The file system of a snapshot's update. A layer over the files of earlier requests is made one with them, so
    /// that it does not hold on to the file system of the snapshot it came from.
    /// </summary>
    public static (IFS? fs, Exception? err) NewForUpdate(RequestFileSystem? request, IFS baseFS, RootedDirectoryPath currentDirectory, ref FileChangeSummary fileChanges)
    {
        if (request is null)
        {
            return (baseFS, null);
        }
        var requestBase = baseFS as RequestFS;
        if (request.Kind == RequestFileSystem.KindFull && requestBase is not null)
        {
            baseFS = requestBase.@base;
            requestBase = baseFS as RequestFS;
        }
        (RequestFS? result, Exception? err) = FromRequest(request, baseFS, currentDirectory);
        if (err is not null)
        {
            return (null, err);
        }
        if (requestBase is not null)
        {
            RequestPathNode composed = RequestPathNode.Compose(requestBase.paths, result!.paths, RequestFallback.Allowed, result.caseSensitivity)!;
            result = new RequestFS(requestBase.isFull, requestBase.@base, currentDirectory, result.caseSensitivity, composed);
        }
        if (request.Kind == RequestFileSystem.KindLayer)
        {
            AddFileChanges(ref fileChanges, request, baseFS, result!, currentDirectory);
        }
        return (result, null);
    }

    /// <summary>Whether a file system is all that a request supplied. Go: <c>HasFullFileSystem</c>.</summary>
    public static bool IsFull(IFS fileSystem) => fileSystem is RequestFS { isFull: true };

    /// <summary>
    /// The request entries of <paramref name="fileSystem"/> over another file system.
    /// </summary>
    /// <param name="baseContents">
    /// What the target snapshot has, in its cache and from the editor: only to tell what changes for that snapshot.
    /// </param>
    public static IFS Rebase(IFS? fileSystem, IFS baseFS, IFS baseContents, ref FileChangeSummary fileChanges)
    {
        if (fileSystem is not RequestFS source)
        {
            return baseFS;
        }
        RequestPathNode paths = source.paths;
        bool isFull = source.isFull;
        IFS host = baseFS;
        var target = baseFS as RequestFS;
        if (target is not null)
        {
            host = target.@base;
            if (!source.isFull)
            {
                paths = RequestPathNode.Compose(target.paths, source.paths, RequestFallback.Allowed, source.caseSensitivity)!;
                isFull = target.isFull;
            }
        }
        var result = new RequestFS(isFull, host, source.currentDirectory, source.caseSensitivity, paths);
        if (source != target)
        {
            AddRebaseFileChanges(ref fileChanges, source, baseFS, baseContents, result);

            // Listings need not have every file that can be read, so only a rebase onto itself is sure to keep all paths
            // of the target if it replaces them.
            if (source.isFull)
            {
                fileChanges.InvalidateAll = true;
            }
        }
        return result;
    }

    private static (RequestFS? fs, Exception? err) FromRequest(RequestFileSystem request, IFS baseFS, RootedDirectoryPath currentDirectory)
    {
        if (request.Kind is not (RequestFileSystem.KindFull or RequestFileSystem.KindLayer))
        {
            return (null, GoErrors.Errorf("unknown request filesystem kind " + SemverUtil.GoQuote(request.Kind)));
        }

        CaseSensitivity caseSensitivity = baseFS.CaseSensitivity();
        var root = new RequestPathNode("");
        RegisterDirectory(currentDirectory);
        var fileNames = new List<string>(request.Files.Keys);
        fileNames.Sort(StringUtil.CompareCodePoints);
        foreach (string name in fileNames)
        {
            RootedFilePath fileName = TsPathUtil.ToRootedFilePath(name, currentDirectory);
            RequestPathNode node = root.Ensure(caseSensitivity.PathKey(fileName.AsPath()));
            if (node.Entry is RequestFile existing)
            {
                return (null, GoErrors.Errorf($"duplicate request filesystem file path {Quote(existing.FileName.AsString())} and {Quote(fileName.AsString())}"));
            }
            node.Entry = new RequestFile(fileName, request.Files[name]);
            RegisterDirectory(fileName.Directory());
        }

        var listedDirectories = new List<RootedDirectoryPath>();
        var seen = new HashSet<PathKey>();
        foreach ((string name, RequestDirectoryEntries entries) in request.Directories ?? [])
        {
            RootedDirectoryPath directoryName = TsPathUtil.ToRootedDirectoryPath(name, currentDirectory);
            PathKey path = caseSensitivity.PathKey(directoryName.AsPath());
            RequestPathNode node = root.Ensure(path);
            if (!seen.Add(path))
            {
                return (null, GoErrors.Errorf($"duplicate request filesystem directory path {Quote(directoryName.AsString())}"));
            }
            if (node.Entry is not RequestFile)
            {
                node.Entry = new RequestDirectory(directoryName, new Entries(entries.Files, entries.Directories));
            }
            RegisterDirectory(directoryName.AsPath().Directory());
            foreach (string child in entries.Directories)
            {
                listedDirectories.Add(directoryName.ResolveDirectory(child));
            }
        }

        foreach (string name in (request.Symlinks ?? []).Keys)
        {
            RegisterDirectory(TsPathUtil.ToRootedPath(name, currentDirectory).Directory());
        }
        var links = new Dictionary<PathKey, RootedPath>();
        foreach ((string name, RequestSymlink symlink) in request.Symlinks ?? [])
        {
            RootedPath linkName = TsPathUtil.ToRootedPath(name, currentDirectory);
            PathKey path = caseSensitivity.PathKey(linkName);
            RequestPathNode node = root.Ensure(path);
            if (!links.TryAdd(path, linkName))
            {
                return (null, GoErrors.Errorf($"duplicate request filesystem symlink path {Quote(links[path].AsString())} and {Quote(linkName.AsString())}"));
            }
            node.Entry ??= new RequestLink(linkName, TsPathUtil.ToRootedPath(symlink.Target, linkName.Directory()), symlink.Host);
        }

        foreach (RootedDirectoryPath directoryName in listedDirectories)
        {
            RegisterDirectory(directoryName);
        }
        foreach (string removed in request.RemovedPaths)
        {
            RootedPath path = TsPathUtil.ToRootedPath(removed, currentDirectory);
            RequestPathNode node = root.Ensure(caseSensitivity.PathKey(path));
            node.Fallback = RequestFallback.Missing;
            node.FallbackPath = path;
        }
        root = RequestPathNode.Compose(null, root, RequestFallback.Allowed, caseSensitivity)!;
        return (new RequestFS(request.Kind == RequestFileSystem.KindFull, baseFS, currentDirectory, caseSensitivity, root), null);

        void RegisterDirectory(RootedDirectoryPath directoryName)
        {
            while (true)
            {
                RequestPathNode node = root.Ensure(caseSensitivity.PathKey(directoryName.AsPath()));
                if (node.Entry is not null)
                {
                    return;
                }
                node.Entry = new RequestDirectory(directoryName);
                RootedDirectoryPath parent = directoryName.AsPath().Directory();
                if (parent == directoryName)
                {
                    return;
                }
                directoryName = parent;
            }
        }

        static string Quote(string text) => SemverUtil.GoQuote(text);
    }

    // ---- the parts that the project system replaces -------------------------------------------------------------------

    public IFS BaseFileSystem() => @base;

    public LayeredFileSystem WithBaseFileSystem(IFS newBase) => new RequestFS(isFull, newBase, currentDirectory, caseSensitivity, paths);

    public Dictionary<PathKey, Overlay> Overlays()
    {
        var result = new Dictionary<PathKey, Overlay>();
        if (@base is LayeredFileSystem layered)
        {
            foreach ((PathKey path, Overlay overlay) in layered.Overlays())
            {
                RequestPath found = Find(overlay.FileName().AsPath());
                if (found.FileSystem is not null && caseSensitivity.PathKey(found.Path) == path)
                {
                    result.Add(path, overlay);
                }
            }
        }
        return result;
    }

    // ---- looking for a path ------------------------------------------------------------------------------------------

    /// <summary>Where a path leads: to an entry of the request (<paramref name="Info"/>), to another file system, or to nothing.</summary>
    /// <param name="Ok">False if there can be nothing.</param>
    private readonly record struct RequestPath(RootedPath Path, RequestFileInfo? Info, IFS? FileSystem, bool FollowedSymlink, bool Ok)
    {
        public bool IsDirectory => Ok && Info is null or { IsDir: true };
        public bool IsFile => Ok && Info is null or { IsDir: false };
    }

    private RequestPath Find(RootedPath path)
    {
        (RequestFileInfo? info, RequestFallback fallback) = Local(path);
        if (info is not null)
        {
            return new RequestPath(path, info, null, FollowedSymlink: false, Ok: true);
        }
        if (fallback == RequestFallback.Missing || !Resolve(path, out RootedPath resolved, out bool followedSymlink, out bool isHost))
        {
            return default;
        }
        (info, fallback) = Local(resolved);
        if (!isHost && info is not null)
        {
            return new RequestPath(resolved, info, null, followedSymlink, Ok: true);
        }
        if (!isHost && isFull)
        {
            return new RequestPath(resolved, null, null, followedSymlink, Ok: true);
        }
        return fallback == RequestFallback.Missing ? default : new RequestPath(resolved, null, @base, followedSymlink, Ok: true);
    }

    private (RequestFileInfo? info, RequestFallback fallback) Local(RootedPath path)
    {
        (RequestPathNode? node, RequestFallback fallback) = paths.Lookup(caseSensitivity.PathKey(path));
        return (node?.Entry as RequestFileInfo, fallback);
    }

    /// <summary>Follows the request's links; false if they lead nowhere.</summary>
    /// <param name="isHost">Whether the path is one of the host's even if the request has it.</param>
    private bool Resolve(RootedPath path, out RootedPath resolved, out bool followedSymlink, out bool isHost)
    {
        resolved = path;
        followedSymlink = isHost = false;
        HashSet<string>? seen = null;
        while (true)
        {
            PathKey key = caseSensitivity.PathKey(resolved);
            if (paths.ContainsFileAncestor(key))
            {
                return false;
            }
            if (paths.FirstSymlink(key, out string linkPath) is not { } link)
            {
                isHost = paths.HasSymlinks && IsHostPath(key);
                return true;
            }
            followedSymlink = true;
            if (!(seen ??= []).Add(linkPath) || caseSensitivity.TrimPrefix(resolved.AsString(), link.LinkName.AsString()) is not (var suffix, true))
            {
                return false;
            }
            resolved = Join(link.Target, suffix);
            if (link.Host)
            {
                isHost = true;
                return true;
            }
        }
    }

    private static RootedPath Join(RootedPath directory, string suffix) =>
        TsPathUtil.RootedPathFromAbsolute(TsPathUtil.CombinePaths(directory.AsString(), suffix.StartsWith('/') ? suffix[1..] : suffix));

    private bool IsHostPath(PathKey path)
    {
        foreach (RequestLink link in Links())
        {
            if (link.Host && caseSensitivity.PathKey(link.Target).ContainsPath(path))
            {
                return true;
            }
        }
        return false;
    }

    private List<RequestLink> Links()
    {
        var links = new List<RequestLink>();
        paths.CollectSymlinks(links);
        return links;
    }

    /// <summary>The other names that a path has through the request's links.</summary>
    private List<RootedPath> AliasesForPath(RootedPath path)
    {
        var aliases = new List<RootedPath>();
        List<RequestLink> links = Links();
        if (links.Count == 0)
        {
            return aliases;
        }
        var seen = new HashSet<PathKey> { caseSensitivity.PathKey(path) };
        for (int next = -1; next < aliases.Count; next++)
        {
            RootedPath candidate = next < 0 ? path : aliases[next];
            foreach (RequestLink link in links)
            {
                if (caseSensitivity.TrimPrefix(candidate.AsString(), link.Target.AsString()) is not (var suffix, true)
                    || (suffix != "" && !TsPathUtil.HasTrailingDirectorySeparator(link.Target.AsString()) && !suffix.StartsWith('/')))
                {
                    continue;
                }
                RootedPath alias = Join(link.LinkName, suffix);
                PathKey key = caseSensitivity.PathKey(alias);
                if (!seen.Contains(key) && Resolve(alias, out _, out _, out _))
                {
                    seen.Add(key);
                    aliases.Add(alias);
                }
            }
        }
        return aliases;
    }

    private bool BlocksFallback(RootedPath path) => paths.Lookup(caseSensitivity.PathKey(path)).fallback == RequestFallback.Missing;

    // ---- reading -----------------------------------------------------------------------------------------------------

    public CaseSensitivity CaseSensitivity() => caseSensitivity;

    public FileHandle? GetFile(RootedFilePath fileName)
    {
        RequestPath found = Find(fileName.AsPath());
        if (!found.IsFile)
        {
            return null;
        }
        switch (found.FileSystem)
        {
            case null:
                return found.Info is RequestFile file ? new CachedFile(fileName, file.Content) : null;
            case FileHandleSource source:
                return source.GetFile(TsPathUtil.RootedFilePathFromPath(found.Path));
            default:
                return found.FileSystem.ReadFile(TsPathUtil.RootedFilePathFromPath(found.Path)) is (var content, true) ? new CachedFile(fileName, content) : null;
        }
    }

    public FileHandle? GetFileByPath(RootedFilePath fileName, PathKey path) => GetFile(fileName);

    public (string contents, bool ok) ReadFile(RootedFilePath fileName)
    {
        RequestPath found = Find(fileName.AsPath());
        return !found.IsFile ? ("", false)
            : found.FileSystem is not null ? found.FileSystem.ReadFile(TsPathUtil.RootedFilePathFromPath(found.Path))
            : found.Info is RequestFile file ? (file.Content, true)
            : ("", false);
    }

    public bool FileExists(RootedFilePath fileName)
    {
        RequestPath found = Find(fileName.AsPath());
        return found.IsFile && (found.Info is not null || (found.FileSystem?.FileExists(TsPathUtil.RootedFilePathFromPath(found.Path)) ?? false));
    }

    public bool DirectoryExists(RootedDirectoryPath directoryName)
    {
        RequestPath found = Find(directoryName.AsPath());
        return found.IsDirectory && (found.Info is not null || (found.FileSystem?.DirectoryExists(TsPathUtil.RootedDirectoryPathFromPath(found.Path)) ?? false));
    }

    public IFileInfo? Stat(RootedPath path)
    {
        RequestPath found = Find(path);
        if (found.FileSystem is not { } fileSystem)
        {
            return found.Info;
        }
        if (fileSystem.Stat(found.Path) is { } info)
        {
            return info;
        }
        RootedDirectoryPath directory = TsPathUtil.RootedDirectoryPathFromPath(found.Path);
        if (fileSystem.DirectoryExists(directory))
        {
            return new RequestDirectory(directory);
        }
        RootedFilePath file = TsPathUtil.RootedFilePathFromPath(found.Path);
        return fileSystem.FileExists(file) ? new RequestFile(file, "") : null;
    }

    public RootedPath Realpath(RootedPath path)
    {
        RequestPath found = Find(path);
        return !found.Ok ? path
            : found.FileSystem is not null ? found.FileSystem.Realpath(found.Path)
            : found.Info is not null || !found.FollowedSymlink ? found.Path
            : path;
    }

    public Entries GetAccessibleEntries(RootedDirectoryPath directoryName)
    {
        RequestPath found = Find(directoryName.AsPath());
        if (!found.IsDirectory)
        {
            return new Entries([], [], []);
        }
        RootedDirectoryPath resolved = TsPathUtil.RootedDirectoryPathFromPath(found.Path);
        Entries result;
        if (found.FileSystem is not null)
        {
            result = Filter(found.FileSystem.GetAccessibleEntries(resolved), name => !BlocksFallback(resolved.ResolveDirectory(name).AsPath()));
        }
        else
        {
            RequestPathNode? node = paths.Lookup(caseSensitivity.PathKey(found.Path)).node;
            result = node?.Entries() ?? default;
            if (!isFull && node?.Entry is not RequestDirectory { Listing: not null } && !BlocksFallback(directoryName.AsPath()) && !BlocksFallback(found.Path))
            {
                Entries below = Filter(@base.GetAccessibleEntries(resolved), name => !BlocksFallback(resolved.ResolveDirectory(name).AsPath()));
                result = MergeEntries(below, result, caseSensitivity.GetEqualityComparer());
            }
            result = AddSymlinkEntries(node, result);
        }
        return Filter(result, name =>
        {
            RootedPath path = directoryName.ResolveDirectory(name).AsPath();
            (RequestFileInfo? info, RequestFallback fallback) = Local(path);
            return info is not null || fallback != RequestFallback.Missing;
        });
    }

    /// <summary>The links of a directory, each as what it leads to.</summary>
    private Entries AddSymlinkEntries(RequestPathNode? node, Entries entries)
    {
        entries.Symlinks ??= [];
        if (node is null)
        {
            return entries;
        }
        bool any = false;
        foreach (RequestPathNode child in node.Children)
        {
            if (child.Entry is not RequestLink link)
            {
                continue;
            }
            if (!any)
            {
                entries.Symlinks = [.. entries.Symlinks ?? []];
                any = true;
            }
            string name = link.LinkName.BaseName();
            entries = WithoutEntry(entries, name, caseSensitivity.GetEqualityComparer());
            if (DirectoryExists(TsPathUtil.RootedDirectoryPathFromPath(link.LinkName)))
            {
                entries.Directories = [.. entries.Directories, name];
                entries.Symlinks!.Add(name);
            }
            else if (FileExists(TsPathUtil.RootedFilePathFromPath(link.LinkName)))
            {
                entries.Files = [.. entries.Files, name];
                entries.Symlinks!.Add(name);
            }
        }
        return any ? Sorted(entries) : entries;
    }

    // ---- entries of directories: none of these changes its arguments ----------------------------------------------------

    private static Entries Filter(Entries entries, Predicate<string> keep)
    {
        HashSet<string>? symlinks = entries.Symlinks;
        if (symlinks is { Count: > 0 })
        {
            symlinks = [.. symlinks];
            symlinks.RemoveWhere(name => !keep(name));
        }
        return new Entries(Array.FindAll(entries.Files, keep), Array.FindAll(entries.Directories, keep), symlinks);
    }

    internal static Entries WithoutEntry(Entries entries, string name, Func<string, string, bool> equal) => Filter(entries, entry => !equal(entry, name));

    private static Entries Sorted(Entries entries)
    {
        string[] files = [.. entries.Files];
        string[] directories = [.. entries.Directories];
        Array.Sort(files, StringUtil.CompareCodePoints);
        Array.Sort(directories, StringUtil.CompareCodePoints);
        return new Entries(files, directories, entries.Symlinks);
    }

    /// <summary>The entries of <paramref name="overlay"/> in place of those of the same names in <paramref name="below"/>.</summary>
    internal static Entries MergeEntries(Entries below, Entries overlay, Func<string, string, bool> equal)
    {
        var files = new List<string>(below.Files);
        var directories = new List<string>(below.Directories);
        HashSet<string> symlinks = below.Symlinks is null ? [] : [.. below.Symlinks];
        foreach (string name in overlay.Files)
        {
            Put(name, files, directories);
        }
        foreach (string name in overlay.Directories)
        {
            Put(name, directories, files);
        }
        symlinks.UnionWith(overlay.Symlinks ?? []);
        return Sorted(new Entries([.. files], [.. directories], symlinks));

        void Put(string name, List<string> to, List<string> other)
        {
            other.RemoveAll(entry => equal(entry, name));
            if (!to.Exists(entry => equal(entry, name)))
            {
                to.Add(name);
            }
            symlinks.RemoveWhere(entry => equal(entry, name));
        }
    }

    // ---- writing: to the host, below a layer only -------------------------------------------------------------------

    private bool CanWrite(RootedPath path, out RootedPath resolved)
    {
        resolved = default;
        return !isFull && Resolve(path, out resolved, out _, out _);
    }

    public Exception? WriteFile(RootedFilePath path, string data) =>
        CanWrite(path.AsPath(), out RootedPath resolved) ? @base.WriteFile(TsPathUtil.RootedFilePathFromPath(resolved), data) : VfsUtil.ErrInvalid;

    public Exception? AppendFile(RootedFilePath path, string data) =>
        CanWrite(path.AsPath(), out RootedPath resolved) ? @base.AppendFile(TsPathUtil.RootedFilePathFromPath(resolved), data) : VfsUtil.ErrInvalid;

    public Exception? Remove(RootedPath path) => CanWrite(path, out RootedPath resolved) ? @base.Remove(resolved) : VfsUtil.ErrInvalid;

    public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime) =>
        CanWrite(path, out RootedPath resolved) ? @base.Chtimes(resolved, aTime, mTime) : VfsUtil.ErrInvalid;
}
