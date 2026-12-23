// Ported from TypeScript v7.1.2: tsc/internal/project/filechange.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Collections;
using TsSharp.Lsp.LsProto;

namespace TsSharp.Projects;

public interface FileChangeExpander
{
    FileChangeSummary ExpandFileChanges(FileChangeSummary summary);
}

public enum FileChangeKind
{
    Open,
    Close,
    Change,
    Save,
    WatchCreate,
    WatchChange,
    WatchDelete,
}

public static class FileChangeKindExtensions
{
    public static bool IsWatchKind(this FileChangeKind k) => k is FileChangeKind.WatchCreate or FileChangeKind.WatchChange or FileChangeKind.WatchDelete;
}

public sealed class FileChange
{
    public FileChangeKind Kind { get; init; }
    public DocumentUri URI { get; init; }

    /// <summary>Only set for Open/Change</summary>
    public int Version { get; init; }

    /// <summary>Only set for Open</summary>
    public string Content { get; init; } = "";

    /// <summary>Only set for Open</summary>
    public LanguageKind LanguageKind { get; init; }

    /// <summary>Only set for Change</summary>
    public TextDocumentContentChangePartialOrWholeDocument[] Changes { get; init; } = [];
}

/// <summary>
/// What changed since the last snapshot. As in Go, a copy shares the sets that are not null; use <see cref="Clone"/> to
/// change one. Null is an empty set, and <see cref="Add"/> makes one.
/// </summary>
public struct FileChangeSummary
{
    internal const int excessiveChangeThreshold = 1000;

    /// <summary>Only one file can be opened at a time per request</summary>
    public DocumentUri Opened;

    /// <summary>Reopened is set if a close and open occurred for the same file in a single batch of changes.</summary>
    public DocumentUri Reopened;
    public Set<DocumentUri>? Closed;
    public Set<DocumentUri>? Changed;

    /// <summary>Only set when file watching is enabled</summary>
    public Set<DocumentUri>? Created;

    /// <summary>Only set when file watching is enabled</summary>
    public Set<DocumentUri>? Deleted;

    /// <summary>DiskChanged records disk changes, including those hidden by overlays, for consumers that read directly from disk.</summary>
    public Set<DocumentUri>? DiskChanged;

    /// <summary>
    /// IncludesWatchChangeOutsideNodeModules is true if the summary includes a create, change, or delete watch
    /// event of a file outside a node_modules directory.
    /// </summary>
    public bool IncludesWatchChangeOutsideNodeModules;

    /// <summary>InvalidateAll indicates that all cached file state should be discarded.</summary>
    public bool InvalidateAll;

    public static void Add(ref Set<DocumentUri>? set, DocumentUri uri) => (set ??= new Set<DocumentUri>()).Add(uri);

    public readonly FileChangeSummary Clone()
    {
        FileChangeSummary f = this;
        f.Closed = Closed.Clone();
        f.Changed = Changed.Clone();
        f.Created = Created.Clone();
        f.Deleted = Deleted.Clone();
        f.DiskChanged = DiskChanged.Clone();
        return f;
    }

    public readonly bool IsEmpty() =>
        !InvalidateAll && Opened == default && Reopened == default && Closed.Len() == 0 && Changed.Len() == 0 && Created.Len() == 0
        && Deleted.Len() == 0 && DiskChanged.Len() == 0;

    public readonly bool HasExcessiveWatchEvents() => InvalidateAll || Created.Len() + Deleted.Len() + Changed.Len() > excessiveChangeThreshold;

    public readonly bool HasExcessiveNonCreateWatchEvents() => InvalidateAll || Deleted.Len() + Changed.Len() > excessiveChangeThreshold;

    /// <summary>mergeFileChangeSummary merges src into this, combining their change sets.</summary>
    internal void Merge(FileChangeSummary src)
    {
        if (src.IsEmpty()) return;
        InvalidateAll |= src.InvalidateAll;
        AddAll(ref Changed, src.Changed);
        AddAll(ref Created, src.Created);
        AddAll(ref Deleted, src.Deleted);
        AddAll(ref DiskChanged, src.DiskChanged);
        IncludesWatchChangeOutsideNodeModules |= src.IncludesWatchChangeOutsideNodeModules;
    }

    private static void AddAll(ref Set<DocumentUri>? dst, Set<DocumentUri>? src)
    {
        if (src.Len() != 0) (dst ??= new Set<DocumentUri>()).Union(src);
    }
}
