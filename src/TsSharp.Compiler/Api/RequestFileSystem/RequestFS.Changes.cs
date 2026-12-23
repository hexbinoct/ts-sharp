// Ported from TypeScript v7.1.2: tsc/internal/api/requestfilesystem/filechanges.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Api;

internal sealed partial class RequestFS
{
    private static DocumentUri Uri(RootedPath path) => LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromPath(path));

    private static bool Exists(IFS fileSystem, RootedPath path) =>
        fileSystem.FileExists(TsPathUtil.RootedFilePathFromPath(path)) || fileSystem.DirectoryExists(TsPathUtil.RootedDirectoryPathFromPath(path));

    /// <summary>What changed below a link's target changed below the link, too.</summary>
    public FileChangeSummary ExpandFileChanges(FileChangeSummary summary)
    {
        if (paths.HasSymlinks)
        {
            summary = summary.Clone();
            Expand(summary.Changed);
            Expand(summary.Created);
            Expand(summary.Deleted);
            Expand(summary.DiskChanged);
        }
        return summary;

        void Expand(Set<DocumentUri>? uris)
        {
            if (uris.Len() == 0)
            {
                return;
            }
            foreach (DocumentUri uri in (DocumentUri[])[.. uris.Keys()!])
            {
                foreach (RootedPath alias in AliasesForPath(uri.FileName().AsPath()))
                {
                    uris!.Add(Uri(alias));
                }
            }
        }
    }

    private static void SetIncludesChange(ref FileChangeSummary summary)
    {
        if (summary.Changed.Len() + summary.Created.Len() + summary.Deleted.Len() > 0)
        {
            summary.IncludesWatchChangeOutsideNodeModules = true;
        }
    }

    /// <summary>What changes for the target snapshot when the entries of <paramref name="source"/> come over it.</summary>
    private static void AddRebaseFileChanges(ref FileChangeSummary fileChanges, RequestFS source, IFS baseFS, IFS baseContents, RequestFS rebased)
    {
        FileChangeSummary summary = fileChanges;
        var baseRequestFS = baseFS as RequestFS;
        Visit(source.paths);
        SetIncludesChange(ref summary);
        fileChanges = summary;

        void Visit(RequestPathNode node)
        {
            foreach (RequestPathNode child in node.Children)
            {
                PathKey path = TsPathUtil.PathKeyFromCanonical(child.Path);
                (RequestPathNode? previousNode, RequestFallback previousFallback) = baseRequestFS?.paths.Lookup(path) ?? (null, RequestFallback.Allowed);
                if (child.Fallback == RequestFallback.Missing && !child.FallbackPath.IsEmpty && child.Entry is not RequestFile)
                {
                    if (previousFallback != RequestFallback.Missing)
                    {
                        AddDeleted(child.FallbackPath);
                    }
                    else
                    {
                        // A tombstone can still have explicit descendants. Reapplying it drops target descendants not
                        // supplied by the source.
                        AddRemovedEntries(previousNode);
                    }
                }
                switch (child.Entry)
                {
                    case RequestFile file:
                        if (baseContents.ReadFile(file.FileName) is not (var previous, true) || previous != file.Content)
                        {
                            ForAliases(file.FileName.AsPath(), path =>
                                FileChangeSummary.Add(ref baseContents.FileExists(TsPathUtil.RootedFilePathFromPath(path)) ? ref summary.Changed : ref summary.Created, Uri(path)));
                        }
                        break;
                    case RequestDirectory directory:
                        VisitDirectory(directory);
                        break;
                    case RequestLink link:
                        if (previousNode?.Entry is not RequestLink previousLink || !previousLink.Equals(link))
                        {
                            Replace(link.LinkName);
                        }
                        break;
                }
                Visit(child);
            }
        }

        void VisitDirectory(RequestDirectory directory)
        {
            RootedDirectoryPath name = directory.DirectoryName;
            if (directory.Listing is not null)
            {
                // The snapshot view merges cached files into listings, even when omitted explicitly. Compare the supplied
                // listings.
                Entries previous = baseFS.GetAccessibleEntries(name);
                Entries current = rebased.GetAccessibleEntries(name);
                if (!previous.Files.AsSpan().SequenceEqual(current.Files) || !previous.Directories.AsSpan().SequenceEqual(current.Directories)
                    || !(previous.Symlinks ?? []).SetEquals(current.Symlinks ?? []))
                {
                    Replace(name.AsPath());
                }
            }
            if (source.isFull)
            {
                Entries previous = baseContents.GetAccessibleEntries(name);
                foreach (string file in previous.Files)
                {
                    RootedFilePath fileName = name.ResolveFile(file);
                    if (!rebased.FileExists(fileName))
                    {
                        AddDeleted(fileName.AsPath());
                    }
                }
                foreach (string child in previous.Directories)
                {
                    RootedDirectoryPath directoryName = name.ResolveDirectory(child);
                    if (!rebased.DirectoryExists(directoryName))
                    {
                        AddDeleted(directoryName.AsPath());
                    }
                }
            }
        }

        void AddRemovedEntries(RequestPathNode? node)
        {
            if (node is null)
            {
                return;
            }
            RootedPath? removed = node.Entry switch
            {
                RequestFile file when !rebased.FileExists(file.FileName) => file.FileName.AsPath(),
                RequestDirectory directory when !rebased.DirectoryExists(directory.DirectoryName) => directory.DirectoryName.AsPath(),
                RequestLink link when !Exists(rebased, link.LinkName) => link.LinkName,
                _ => null,
            };
            if (removed is { } path)
            {
                AddDeleted(path);
                return;
            }
            foreach (RequestPathNode child in node.Children)
            {
                AddRemovedEntries(child);
            }
        }

        void Replace(RootedPath path)
        {
            AddDeleted(path);
            ForAliases(path, path => FileChangeSummary.Add(ref summary.Created, Uri(path)));
        }

        void AddDeleted(RootedPath path) => ForAliases(path, path =>
        {
            if (Exists(baseContents, path))
            {
                FileChangeSummary.Add(ref summary.Deleted, Uri(path));
            }
        });

        void ForAliases(RootedPath path, Action<RootedPath> add) => RequestFS.ForAliases(baseRequestFS, path, add);
    }

    /// <summary>Calls <paramref name="add"/> with a path and its other names in <paramref name="fileSystem"/>.</summary>
    private static void ForAliases(RequestFS? fileSystem, RootedPath path, Action<RootedPath> add)
    {
        add(path);
        foreach (RootedPath alias in fileSystem?.AliasesForPath(path) ?? [])
        {
            add(alias);
        }
    }

    /// <summary>What changes when a layer comes over <paramref name="baseFS"/>.</summary>
    private static void AddFileChanges(ref FileChangeSummary fileChanges, RequestFileSystem request, IFS baseFS, RequestFS fileSystem, RootedDirectoryPath currentDirectory)
    {
        FileChangeSummary summary = fileChanges;
        CaseSensitivity caseSensitivity = baseFS.CaseSensitivity();
        var baseRequestFS = baseFS as RequestFS;
        var overlayFiles = new HashSet<PathKey>();
        foreach (string name in request.Files.Keys)
        {
            RootedPath path = TsPathUtil.ToRootedFilePath(name, currentDirectory).AsPath();
            overlayFiles.Add(caseSensitivity.PathKey(path));
            ForAliases(baseRequestFS, path, path =>
                FileChangeSummary.Add(ref baseFS.FileExists(TsPathUtil.RootedFilePathFromPath(path)) ? ref summary.Changed : ref summary.Created, Uri(path)));
        }
        foreach (string name in request.RemovedPaths)
        {
            RootedPath path = TsPathUtil.ToRootedPath(name, currentDirectory);
            if (!overlayFiles.Contains(caseSensitivity.PathKey(path)))
            {
                ForAliases(baseRequestFS, path, AddDeleted);
            }
        }
        // Replacing a listing or a symlink can change every cached descendant. Delete events expand through the snapshot's
        // cached directory tree and create events that refresh wildcard roots and previously missing module resolutions.
        foreach (string name in (request.Directories ?? []).Keys)
        {
            AddReplacement(name);
        }
        foreach (string name in (request.Symlinks ?? []).Keys)
        {
            AddReplacement(name);
        }
        if (baseFS is LayeredFileSystem layeredBase)
        {
            Dictionary<PathKey, Overlay> overlays = fileSystem.Overlays();
            foreach ((PathKey path, Overlay overlay) in layeredBase.Overlays())
            {
                DocumentUri uri = Uri(overlay.FileName().AsPath());
                if (overlays.ContainsKey(path) || summary.Closed.Has(uri))
                {
                    continue;
                }
                summary.Created?.Delete(uri);
                if (fileSystem.FileExists(overlay.FileName()))
                {
                    summary.Deleted?.Delete(uri);
                    FileChangeSummary.Add(ref summary.Changed, uri);
                }
                else
                {
                    summary.Changed?.Delete(uri);
                    FileChangeSummary.Add(ref summary.Deleted, uri);
                }
            }
        }
        SetIncludesChange(ref summary);
        fileChanges = summary;

        void AddDeleted(RootedPath path)
        {
            if (Exists(baseFS, path))
            {
                FileChangeSummary.Add(ref summary.Deleted, Uri(path));
            }
        }

        void AddReplacement(string name)
        {
            RootedPath path = TsPathUtil.ToRootedPath(name, currentDirectory);
            ForAliases(baseRequestFS, path, AddDeleted);
            ForAliases(baseRequestFS, path, path => FileChangeSummary.Add(ref summary.Created, Uri(path)));
        }
    }
}
