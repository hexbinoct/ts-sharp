// Ported from TypeScript v7.1.2: tsc/internal/api/requestfilesystem/pathtree.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Api;

/// <summary>Whether a path that the request does not have may be looked for below it.</summary>
internal enum RequestFallback : byte
{
    Inherit,
    Allowed,
    Missing,
}

/// <summary>What a request says about a path: a <see cref="RequestFile"/>, <see cref="RequestLink"/> or <see cref="RequestDirectory"/>.</summary>
internal abstract class RequestEntry;

/// <summary>An entry that is there itself, and so has a <c>stat</c>.</summary>
internal abstract class RequestFileInfo : RequestEntry, IFileInfo
{
    public abstract string Name { get; }
    public abstract long Size { get; }
    public abstract FileMode Mode { get; }
    public abstract bool IsDir { get; }
    public DateTime ModTime => DateTime.MinValue;
    public object? Sys => null;
}

internal sealed class RequestFile(RootedFilePath fileName, string content) : RequestFileInfo
{
    public readonly RootedFilePath FileName = fileName;
    public readonly string Content = content;

    public override string Name => FileName.BaseName();
    public override long Size => StringUtil.Wtf8Length(Content);
    public override FileMode Mode => (FileMode)0b100_100_100;
    public override bool IsDir => false;
}

/// <param name="listing">What the request says is in the directory; null if that follows from the files.</param>
internal sealed class RequestDirectory(RootedDirectoryPath directoryName, Entries? listing = null) : RequestFileInfo
{
    public readonly RootedDirectoryPath DirectoryName = directoryName;
    public readonly Entries? Listing = listing;

    public override string Name => DirectoryName.BaseName();
    public override long Size => 0;
    public override FileMode Mode => FileMode.ModeDir | (FileMode)0b101_101_101;
    public override bool IsDir => true;
}

internal sealed class RequestLink(RootedPath linkName, RootedPath target, bool host) : RequestEntry
{
    public readonly RootedPath LinkName = linkName;
    public readonly RootedPath Target = target;
    public readonly bool Host = host;

    public bool Equals(RequestLink other) => LinkName == other.LinkName && Target == other.Target && Host == other.Host;
}

/// <summary>
/// The paths of a request as a tree. The children of a node are found by one component of the path (Go: by the path up
/// to there), so that nothing is allocated to look for a path. After <see cref="Compose"/> a tree does not change.
/// </summary>
internal sealed class RequestPathNode(string path)
{
    /// <summary>The path to here; empty above the roots.</summary>
    public readonly string Path = path;
    public RequestEntry? Entry;
    public RequestFallback Fallback;
    public RootedPath FallbackPath;
    public bool HasSymlinks;
    private Dictionary<string, RequestPathNode>? children;

    public Dictionary<string, RequestPathNode>.ValueCollection Children => (children ?? s_none).Values;

    private static readonly Dictionary<string, RequestPathNode> s_none = [];

    public bool ReplacesSubtree => Entry is RequestFile or RequestLink;

    /// <summary>The end of the component of <paramref name="path"/> that starts at <paramref name="start"/>. The first is the root.</summary>
    private static int ComponentEnd(string path, int start)
    {
        if (start == 0)
        {
            return TsPathUtil.GetRootLength(path);
        }
        int end = path.IndexOf('/', start);
        return end < 0 ? path.Length : end;
    }

    private static int NextComponent(string path, int end) => end < path.Length && path[end] == '/' ? end + 1 : end;

    private RequestPathNode? Child(ReadOnlySpan<char> component) =>
        children is not null && children.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(component, out RequestPathNode? child) ? child : null;

    public RequestPathNode Ensure(PathKey key)
    {
        string path = key.AsString();
        RequestPathNode node = this;
        for (int start = 0; start < path.Length;)
        {
            int end = ComponentEnd(path, start);
            ReadOnlySpan<char> component = path.AsSpan(start, end - start);
            RequestPathNode? child = node.Child(component);
            if (child is null)
            {
                child = new RequestPathNode(path[..end]);
                (node.children ??= []).Add(component.ToString(), child);
            }
            node = child;
            start = NextComponent(path, end);
        }
        return node;
    }

    /// <summary>The node of a path, and what holds for a path without one.</summary>
    public (RequestPathNode? node, RequestFallback fallback) Lookup(PathKey key)
    {
        string path = key.AsString();
        RequestPathNode? node = this;
        RequestFallback fallback = Fallback;
        for (int start = 0; start < path.Length;)
        {
            int end = ComponentEnd(path, start);
            node = node.Child(path.AsSpan(start, end - start));
            if (node is null)
            {
                break;
            }
            if (node.Fallback != RequestFallback.Inherit)
            {
                fallback = node.Fallback;
            }
            start = NextComponent(path, end);
        }
        return (node, fallback);
    }

    /// <summary>The first link on the way to a path, the path itself included.</summary>
    public RequestLink? FirstSymlink(PathKey key, out string linkPath)
    {
        string path = key.AsString();
        RequestPathNode? node = this;
        for (int start = 0; start < path.Length && node.HasSymlinks;)
        {
            int end = ComponentEnd(path, start);
            node = node.Child(path.AsSpan(start, end - start));
            if (node is null)
            {
                break;
            }
            if (node.Entry is RequestLink link)
            {
                linkPath = node.Path;
                return link;
            }
            start = NextComponent(path, end);
        }
        linkPath = "";
        return null;
    }

    public bool ContainsFileAncestor(PathKey key)
    {
        string path = key.AsString();
        RequestPathNode? node = this;
        for (int start = 0; start < path.Length;)
        {
            int end = ComponentEnd(path, start);
            node = node.Child(path.AsSpan(start, end - start));
            if (node is null || end == path.Length)
            {
                return false;
            }
            if (node.Entry is RequestFile)
            {
                return true;
            }
            start = NextComponent(path, end);
        }
        return false;
    }

    /// <summary>All links below this node.</summary>
    public void CollectSymlinks(List<RequestLink> links)
    {
        if (!HasSymlinks)
        {
            return;
        }
        foreach (RequestPathNode child in Children)
        {
            if (child.Entry is RequestLink link)
            {
                links.Add(link);
            }
            child.CollectSymlinks(links);
        }
    }

    /// <summary>What is in this directory according to the request alone.</summary>
    public Entries Entries()
    {
        if (Entry is not RequestDirectory directory)
        {
            return default;
        }
        if (directory.Listing is { } listing)
        {
            return listing;
        }
        var files = new List<string>();
        var directories = new List<string>();
        foreach (RequestPathNode child in Children)
        {
            switch (child.Entry)
            {
                case RequestFile file:
                    files.Add(file.Name);
                    break;
                case RequestDirectory childDirectory:
                    directories.Add(childDirectory.Name);
                    break;
            }
        }
        files.Sort(StringUtil.CompareCodePoints);
        directories.Sort(StringUtil.CompareCodePoints);
        return new Entries(files.ToArray(), directories.ToArray());
    }

    /// <summary>
    /// A tree with the entries of <paramref name="overlay"/> over those of <paramref name="baseNode"/>. Neither is
    /// changed; the result shares what it can with the base.
    /// </summary>
    /// <param name="fallback">What holds above the overlay's node.</param>
    public static RequestPathNode? Compose(RequestPathNode? baseNode, RequestPathNode? overlay, RequestFallback fallback, CaseSensitivity caseSensitivity)
    {
        if (overlay is null)
        {
            return baseNode;
        }
        bool replaces = overlay.ReplacesSubtree;
        if (overlay.Fallback != RequestFallback.Inherit)
        {
            fallback = overlay.Fallback;
            replaces = true;
        }
        if (replaces)
        {
            baseNode = null;
        }

        var result = new RequestPathNode(overlay.Path)
        {
            Entry = baseNode?.Entry,
            Fallback = replaces ? fallback : baseNode?.Fallback ?? RequestFallback.Inherit,
            FallbackPath = replaces ? overlay.FallbackPath : baseNode?.FallbackPath ?? default,
        };
        if (baseNode?.children is { } baseChildren)
        {
            result.children = new Dictionary<string, RequestPathNode>(baseChildren);
        }
        var previousDirectory = result.Entry as RequestDirectory;
        var overlayDirectory = overlay.Entry as RequestDirectory;
        if (overlay.Entry is not null)
        {
            result.Entry = overlayDirectory is { Listing: null } && previousDirectory is not null
                ? new RequestDirectory(overlayDirectory.DirectoryName, previousDirectory.Listing)
                : overlay.Entry;
        }
        if (overlay.children is not null)
        {
            result.children ??= new Dictionary<string, RequestPathNode>(overlay.children.Count);
            foreach ((string component, RequestPathNode child) in overlay.children)
            {
                result.children[component] = Compose(result.children.GetValueOrDefault(component), child, fallback, caseSensitivity)!;
            }
        }

        // A listing of the base goes on to hold, but for what the overlay says of the paths in it.
        if (result.Entry is RequestDirectory { Listing: { } entries } directory && overlayDirectory?.Listing is null)
        {
            Func<string, string, bool> equal = caseSensitivity.GetEqualityComparer();
            foreach (RequestPathNode child in overlay.Children)
            {
                string name = TsPathUtil.PathKeyFromCanonical(child.Path).BaseName();
                if (child.Fallback == RequestFallback.Missing || child.ReplacesSubtree)
                {
                    entries = RequestFS.WithoutEntry(entries, name, equal);
                }
                entries = child.Entry switch
                {
                    RequestFile file => RequestFS.MergeEntries(entries, new Entries([file.Name], []), equal),
                    RequestDirectory childDirectory => RequestFS.MergeEntries(entries, new Entries([], [childDirectory.Name]), equal),
                    _ => entries,
                };
            }
            result.Entry = new RequestDirectory(directory.DirectoryName, entries);
        }
        result.HasSymlinks = result.Entry is RequestLink;
        foreach (RequestPathNode child in result.Children)
        {
            result.HasSymlinks |= child.HasSymlinks;
        }
        return result;
    }
}
