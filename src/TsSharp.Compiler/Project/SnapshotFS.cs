// Ported from TypeScript v7.1.2: tsc/internal/project/snapshotfs.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.CachedVfs;
using CacheDirectory = TsSharp.Projects.Dirty.CloneableMap<TsSharp.TsPath.PathKey, string>;

namespace TsSharp.Projects;

public interface FileSource : FileHandleSource
{
    IFS FS();
    bool FileExists(RootedFilePath fileName, PathKey path);
    Entries GetAccessibleEntries(RootedDirectoryPath path);
}

/// <summary>Go: <c>cachedLayeredFileSystem</c>. Remembers what exists; not the contents.</summary>
internal sealed class CachedLayeredFileSystem(LayeredFileSystem layered) : LayeredFileSystem, FileChangeExpander
{
    private readonly CachedFS cached = CachedFS.From(layered);

    public CaseSensitivity CaseSensitivity() => cached.CaseSensitivity();

    public bool FileExists(RootedFilePath path) => cached.FileExists(path);

    public (string contents, bool ok) ReadFile(RootedFilePath path) => cached.ReadFile(path);

    public Exception? WriteFile(RootedFilePath path, string data) => cached.WriteFile(path, data);

    public Exception? AppendFile(RootedFilePath path, string data) => cached.AppendFile(path, data);

    public Exception? Remove(RootedPath path) => cached.Remove(path);

    public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => cached.Chtimes(path, aTime, mTime);

    public bool DirectoryExists(RootedDirectoryPath path) => cached.DirectoryExists(path);

    public Entries GetAccessibleEntries(RootedDirectoryPath path) => cached.GetAccessibleEntries(path);

    public IFileInfo? Stat(RootedPath path) => cached.Stat(path);

    public RootedPath Realpath(RootedPath path) => cached.Realpath(path);

    public FileHandle? GetFile(RootedFilePath fileName) => layered.GetFile(fileName);

    public FileHandle? GetFileByPath(RootedFilePath fileName, PathKey path) => layered.GetFileByPath(fileName, path);

    public Dictionary<PathKey, Overlay> Overlays() => layered.Overlays();

    public FileChangeSummary ExpandFileChanges(FileChangeSummary change) => layered is FileChangeExpander expander ? expander.ExpandFileChanges(change) : change;
}

/// <summary>
/// realpathAliasSet is a thread-safe set of symlink paths that alias a single realpath.
/// It implements dirty.Cloneable so it can be used as a value in dirty.SyncMap.
/// </summary>
internal sealed class RealpathAliasSet : Dirty.Cloneable<RealpathAliasSet>
{
    private readonly Lock mu = new();
    internal readonly Dictionary<PathKey, RootedFilePath> paths;

    internal RealpathAliasSet() => paths = [];

    private RealpathAliasSet(Dictionary<PathKey, RootedFilePath> paths) => this.paths = paths;

    public void Add(PathKey path, RootedFilePath fileName)
    {
        lock (mu) paths[path] = fileName;
    }

    public RealpathAliasSet Clone()
    {
        lock (mu) return new RealpathAliasSet(new Dictionary<PathKey, RootedFilePath>(paths));
    }
}

/// <summary>The files as one snapshot sees them: a file that was read once keeps its text.</summary>
public sealed class SnapshotFS : FileSource
{
    private readonly CaseSensitivity caseSensitivity;
    internal readonly LayeredFileSystem fs;
    internal readonly Dictionary<PathKey, CachedFile> cacheFiles;
    internal readonly Dictionary<PathKey, CacheDirectory> cacheDirectories;
    private readonly SyncMap<PathKey, MemoizedFile> readFiles = new();

    /// <summary>
    /// nodeModulesRealpathAliases maps realpath-based keys to sets of symlink-based keys,
    /// for files inside node_modules that are accessed through directory symlinks.
    /// This allows watch events (which use realpaths) to invalidate files cached under symlink paths.
    /// </summary>
    internal readonly Dictionary<PathKey, RealpathAliasSet> nodeModulesRealpathAliases;

    /// <summary>Go: <c>memoizedCachedFile</c>, a <c>sync.OnceValue</c>.</summary>
    private sealed class MemoizedFile
    {
        private readonly Lock mu = new();
        private bool done;
        private FileHandle? file;

        public FileHandle? Get(LayeredFileSystem fs, RootedFilePath fileName, PathKey path)
        {
            if (Volatile.Read(ref done)) return file;
            lock (mu)
            {
                if (done) return file;
                file = fs.GetFileByPath(fileName, path);
                Volatile.Write(ref done, true);
                return file;
            }
        }
    }

    internal SnapshotFS(
        LayeredFileSystem fs,
        Dictionary<PathKey, CachedFile>? cacheFiles = null,
        Dictionary<PathKey, CacheDirectory>? cacheDirectories = null,
        Dictionary<PathKey, RealpathAliasSet>? nodeModulesRealpathAliases = null)
    {
        caseSensitivity = fs.CaseSensitivity();
        this.fs = fs;
        this.cacheFiles = cacheFiles ?? [];
        this.cacheDirectories = cacheDirectories ?? [];
        this.nodeModulesRealpathAliases = nodeModulesRealpathAliases ?? [];
    }

    public IFS FS() => fs;

    public FileHandle? GetFile(RootedFilePath fileName) => GetFileByPath(fileName, caseSensitivity.PathKey(fileName.AsPath()));

    public bool FileExists(RootedFilePath fileName, PathKey path) => cacheFiles.ContainsKey(path) || fs.FileExists(fileName);

    public FileHandle? GetFileByPath(RootedFilePath fileName, PathKey path)
    {
        if (cacheFiles.TryGetValue(path, out CachedFile? file)) return file;
        if (!readFiles.TryLoad(path, out MemoizedFile entry)) (entry, _) = readFiles.LoadOrStore(path, new MemoizedFile());
        return entry.Get(fs, fileName, path);
    }

    public Entries GetAccessibleEntries(RootedDirectoryPath directoryName)
    {
        Entries lowerEntries = fs.GetAccessibleEntries(directoryName);
        return cacheDirectories.TryGetValue(caseSensitivity.PathKey(directoryName.AsPath()), out CacheDirectory? directory)
            ? MergeCachedDirectoryEntries(
                lowerEntries, directory, (path, childName) => cacheFiles.ContainsKey(path) || fs.FileExists(directoryName.ResolveFile(childName)),
                fs.CaseSensitivity())
            : lowerEntries;
    }

    internal static Entries MergeCachedDirectoryEntries(Entries directoryEntries, CacheDirectory cachedEntries, Func<PathKey, string, bool> isCachedFile, CaseSensitivity caseSensitivity)
    {
        Comparison<string> compare = caseSensitivity.GetComparer();
        var files = new List<string>();
        var directories = new List<string>();
        HashSet<string>? symlinks = directoryEntries.Symlinks is null ? null : [.. directoryEntries.Symlinks];
        // PERF: Go compares every name with every other.
        var names = new HashSet<string>(caseSensitivity.IsCaseSensitive() ? StringComparer.Ordinal : new NameComparer(compare));
        foreach ((PathKey childPath, string childName) in cachedEntries)
        {
            if (symlinks is { Count: > 0 }) symlinks.RemoveWhere(name => compare(name, childName) == 0);
            (isCachedFile(childPath, childName) ? files : directories).Add(childName);
            names.Add(childName);
        }
        foreach (string fileName in directoryEntries.Files)
        {
            if (names.Add(fileName)) files.Add(fileName);
        }
        foreach (string directoryName in directoryEntries.Directories)
        {
            if (names.Add(directoryName)) directories.Add(directoryName);
        }
        return new Entries([.. files], [.. directories], symlinks);
    }

    private sealed class NameComparer(Comparison<string> compare) : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y) => compare(x!, y!) == 0;

        // The comparer ignores case with Go's rules, which may not be those of .NET for all letters.
        public int GetHashCode(string name) => name.Length;
    }

    /// <summary>
    /// expandRealpathAliases adds synthetic URIs to the Changed, Created, Deleted, and DiskChanged sets for
    /// files that were accessed through node_modules symlinks. When a watch event arrives
    /// using a realpath, this expands it to include the symlink-based path so that
    /// downstream consumers (markDirtyFiles, markFilesChanged) can find cached entries.
    /// </summary>
    internal FileChangeSummary ExpandRealpathAliases(FileChangeSummary change)
    {
        if (nodeModulesRealpathAliases.Count == 0) return change;

        ExpandSet(change.Changed);
        ExpandSet(change.Created);
        ExpandSet(change.Deleted);
        ExpandSet(change.DiskChanged);

        if (change.Created.Len() > 0)
        {
            var createdDirectories = new HashSet<PathKey>(change.Created.Len());
            foreach (DocumentUri uri in change.Created.Keys()!) createdDirectories.Add(caseSensitivity.PathKey(uri.FileName().AsPath()));
            foreach ((PathKey realpath, RealpathAliasSet aliases) in nodeModulesRealpathAliases)
            {
                PathKey path = realpath;
                while (true)
                {
                    if (createdDirectories.Contains(path))
                    {
                        foreach (RootedFilePath aliasFileName in aliases.paths.Values) change.Created!.Add(LsConvUtil.FileNameToDocumentURI(aliasFileName));
                        break;
                    }
                    PathKey parent = path.Parent();
                    if (parent == path) break;
                    path = parent;
                }
            }
        }
        return change;
    }

    private void ExpandSet(Set<DocumentUri>? set)
    {
        if (set.Len() == 0) return;
        var additional = new List<DocumentUri>();
        foreach (DocumentUri uri in set.Keys()!)
        {
            PathKey path = caseSensitivity.PathKey(uri.FileName().AsPath());
            if (!nodeModulesRealpathAliases.TryGetValue(path, out RealpathAliasSet? aliases)) continue;
            foreach (RootedFilePath aliasFileName in aliases.paths.Values) additional.Add(LsConvUtil.FileNameToDocumentURI(aliasFileName));
        }
        foreach (DocumentUri uri in additional) set!.Add(uri);
    }
}

/// <summary>Go: <c>snapshotFSBuilder</c>. The files of a snapshot that is being made; several threads may read them.</summary>
internal sealed class SnapshotFSBuilder : FileSource
{
    internal readonly LayeredFileSystem fs;
    internal readonly Dirty.SyncMap<PathKey, CachedFile> cacheFiles;
    internal readonly Dirty.Map<PathKey, CacheDirectory> cacheDirectories;
    private readonly HashSet<PathKey> sourceBackedReplacements = [];
    internal readonly Dirty.SyncMap<PathKey, RealpathAliasSet> nodeModulesRealpathAliases;
    private readonly CaseSensitivity caseSensitivity;

    /// <summary>Go: <c>newSnapshotFSBuilderFromSource</c>.</summary>
    internal SnapshotFSBuilder(
        LayeredFileSystem fs,
        Dictionary<PathKey, CachedFile>? cacheFiles,
        Dictionary<PathKey, CacheDirectory>? cacheDirectories,
        Dictionary<PathKey, RealpathAliasSet>? nodeModulesRealpathAliases)
    {
        this.fs = new CachedLayeredFileSystem(fs);
        this.cacheFiles = new Dirty.SyncMap<PathKey, CachedFile>(cacheFiles);
        this.cacheDirectories = new Dirty.Map<PathKey, CacheDirectory>(cacheDirectories);
        this.nodeModulesRealpathAliases = new Dirty.SyncMap<PathKey, RealpathAliasSet>(nodeModulesRealpathAliases);
        caseSensitivity = fs.CaseSensitivity();
    }

    public IFS FS() => fs;

    private PathKey KeyOf(DocumentUri uri) => caseSensitivity.PathKey(uri.FileName().AsPath());

    private static bool IsInNodeModules(PathKey path) => path.AsString().Contains("/node_modules/", StringComparison.Ordinal);

    internal (SnapshotFS fs, bool changed) Finalize()
    {
        // Synchronize directory structure based on added and deleted cache entries.
        Dictionary<PathKey, CachedFile?>? deleted = null;
        (Dictionary<PathKey, CachedFile>? files, bool changed) = cacheFiles.FinalizeWith(new Dirty.FinalizationHooks<PathKey, CachedFile>
        {
            OnDelete = (key, value) =>
            {
                if (!sourceBackedReplacements.Contains(key)) (deleted ??= [])[key] = value;
            },
            OnAdd = (key, value) => OnAddedFile(key, value.FileName()),
        });

        if (deleted is not null)
        {
            foreach (PathKey path in deleted.Keys) OnDeletedFileOrDirectory(path);

            // Prune deleted symlink paths from realpath alias sets before finalizing,
            // so that empty sets are dropped during finalization.
            foreach ((PathKey deletedPath, CachedFile? deletedFile) in deleted)
            {
                if (deletedFile is null || deletedFile.realpathPath.IsEmpty) continue;
                if (nodeModulesRealpathAliases.Load(deletedFile.realpathPath) is not ({ } entry, true)) continue;
                entry.Locked(e =>
                {
                    e.Change(aliasSet => aliasSet.paths.Remove(deletedPath));
                    if (e.Value()!.paths.Count == 0) e.Delete();
                });
            }
        }

        (Dictionary<PathKey, RealpathAliasSet>? aliases, bool aliasesChanged) = nodeModulesRealpathAliases.Finalize();
        return (new SnapshotFS(fs, files, cacheDirectories.Finalize().result, aliases), changed || aliasesChanged);
    }

    private void OnAddedFile(PathKey path, RootedFilePath fileName)
    {
        PathKey childPath = path;
        RootedPath child = fileName.AsPath();
        while (true)
        {
            PathKey parentPath = childPath.Parent();
            if (childPath == parentPath) break; // reached root
            string baseName = child.BaseName();
            if (cacheDirectories.Get(parentPath) is ({ } dirEntry, true))
            {
                // PERF: the entry is there already if the file is a new version of an old one; Go copies the directory anyway.
                if (!dirEntry.Value()!.TryGetValue(childPath, out string? oldName) || oldName != baseName) dirEntry.Change(dir => dir[childPath] = baseName);
                break;
            }
            cacheDirectories.Add(parentPath, new CacheDirectory { [childPath] = baseName });
            childPath = parentPath;
            child = child.Directory().AsPath();
        }
    }

    private void OnDeletedFileOrDirectory(PathKey path)
    {
        while (cacheDirectories.Get(path.Parent()) is ({ } dirEntry, true))
        {
            dirEntry.Change(dir => dir.Remove(path));
            if (dirEntry.Value()!.Count != 0) return;
            dirEntry.Delete();
            path = dirEntry.Key();
        }
    }

    public FileHandle? GetFile(RootedFilePath fileName) => GetFileByPath(fileName, caseSensitivity.PathKey(fileName.AsPath()));

    internal void DeleteCacheEntry(Dirty.SyncMapEntry<PathKey, CachedFile> entry)
    {
        if (entry.Value() is { } file && fs.FileExists(file.FileName())) sourceBackedReplacements.Add(entry.Key());
        entry.Delete();
    }

    public bool FileExists(RootedFilePath fileName, PathKey path)
    {
        if (cacheFiles.LoadClean(path) is ({ } file, true) && file.MatchesDiskText()) return true;
        if (cacheFiles.Load(path) is ({ } entry, true))
        {
            // Entry may be dirty - reload to check current state in the source filesystem.
            return entry.Value() is not null && ReloadEntryIfNeeded(entry) is not null;
        }
        // Path never loaded into cacheFiles - use cached stat (no file read).
        return fs.FileExists(fileName);
    }

    public FileHandle? GetFileByPath(RootedFilePath fileName, PathKey path)
    {
        if (cacheFiles.LoadClean(path) is ({ } clean, true) && clean.MatchesDiskText()) return clean;
        if (cacheFiles.Load(path) is ({ } entry, true)) return ReloadEntryIfNeeded(entry);
        FileHandle? file = fs.GetFileByPath(fileName, path);
        return file is null || file.IsOverlay() ? file : CacheSourceFile(fileName, path, file);
    }

    public Entries GetAccessibleEntries(RootedDirectoryPath path)
    {
        Entries lowerEntries = fs.GetAccessibleEntries(path);
        return cacheDirectories.Get(caseSensitivity.PathKey(path.AsPath())) is ({ } directory, true)
            ? SnapshotFS.MergeCachedDirectoryEntries(
                lowerEntries, directory.Value()!,
                (key, childName) => (cacheFiles.LoadClean(key) is (var file, true) ? file is not null : cacheFiles.Load(key) is ({ } entry, true) && entry.Value() is not null)
                    || fs.FileExists(path.ResolveFile(childName)),
                fs.CaseSensitivity())
            : lowerEntries;
    }

    private CachedFile? CacheSourceFile(RootedFilePath fileName, PathKey path, FileHandle source)
    {
        var file = new CachedFile(fileName, source.Content(), source.Hash());
        (Dirty.SyncMapEntry<PathKey, CachedFile>? entry, bool loaded) = cacheFiles.LoadOrStore(path, file);
        if (entry is null) return null;
        if (!loaded && IsInNodeModules(path)) RecordRealpathAlias(entry, fileName, path);
        return ReloadEntryIfNeeded(entry);
    }

    private CachedFile? GetCachedFile(RootedFilePath fileName, PathKey path)
    {
        (Dirty.SyncMapEntry<PathKey, CachedFile>? entry, bool loaded) = cacheFiles.LoadOrStore(path, CachedFile.NotRead(fileName));
        if (entry is null) return null;
        if (!loaded && IsInNodeModules(path)) RecordRealpathAlias(entry, fileName, path);
        return Reload(entry, force: true);
    }

    /// <summary>
    /// recordRealpathAlias checks if fileName is accessed through a symlink and, if so,
    /// records a mapping from the realpath-based key to the symlink-based key.
    /// This is only called for files inside node_modules where symlinks are common.
    /// </summary>
    private void RecordRealpathAlias(Dirty.SyncMapEntry<PathKey, CachedFile> cachedFileEntry, RootedFilePath symlinkFileName, PathKey symlinkPath)
    {
        PathKey realpathPath = caseSensitivity.PathKey(fs.Realpath(symlinkFileName.AsPath()));
        if (realpathPath == symlinkPath) return;
        cachedFileEntry.Change(file => file.realpathPath = realpathPath);
        (Dirty.SyncMapEntry<PathKey, RealpathAliasSet>? entry, _) = nodeModulesRealpathAliases.LoadOrStore(realpathPath, new RealpathAliasSet());
        entry!.Change(aliasSet => aliasSet.Add(symlinkPath, symlinkFileName));
    }

    internal CachedFile? ReloadEntryIfNeeded(Dirty.SyncMapEntry<PathKey, CachedFile> entry) => Reload(entry, force: false);

    /// <summary>Go: <c>reloadEntry</c> and <c>reloadEntryIfNeeded</c>.</summary>
    private CachedFile? Reload(Dirty.SyncMapEntry<PathKey, CachedFile> entry, bool force)
    {
        CachedFile? current = entry.Value();
        if (current is null) return null;
        if (!force && current.MatchesDiskText()) return current;
        // Read file outside the lock to avoid blocking other threads.
        (string content, bool ok) = fs.ReadFile(current.fileName);
        entry.Locked(e =>
        {
            if (e.Value() is not { } file || !force && file.MatchesDiskText()) return; // another thread already reloaded it
            if (ok) SetContent(e, content);
            else e.Delete();
        });
        return entry.Value();
    }

    private static void SetContent(Dirty.Value<CachedFile> e, string content) => e.Change(file =>
    {
        file.SetContent(content, HashExtensions.HashText(content));
        file.needsReload = false;
    });

    internal bool WatchChangesOverlapCache(FileChangeSummary change, Dictionary<PathKey, FileHandle> previousOpenFiles, Dictionary<PathKey, FileHandle> openFiles)
    {
        return Overlaps(change.Changed) || Overlaps(change.Created) || Overlaps(change.Deleted);

        bool Overlaps(Set<DocumentUri>? changes)
        {
            if (changes.Len() == 0) return false;
            foreach (DocumentUri uri in changes.Keys()!)
            {
                PathKey path = KeyOf(uri);
                if (previousOpenFiles.ContainsKey(path) || openFiles.ContainsKey(path) || cacheFiles.Load(path).ok || nodeModulesRealpathAliases.Load(path).ok) return true;
            }
            return false;
        }
    }

    internal FileChangeSummary ExpandCreatedCacheEntries(FileChangeSummary change)
    {
        if (change.Created.Len() == 0) return change;
        var createdDirectories = new HashSet<PathKey>();
        foreach (DocumentUri uri in change.Created.Keys()!)
        {
            PathKey path = KeyOf(uri);
            if (cacheDirectories.Get(path).ok) createdDirectories.Add(path);
        }
        foreach (PathKey path in createdDirectories) CollectFilesRecursive(path, change.Created!, null, null);
        return change;
    }

    internal void InvalidateCache() => cacheFiles.Range(static entry =>
    {
        entry.Change(static file => file.needsReload = true);
        return true;
    });

    internal void InvalidateNodeModulesCache() => cacheFiles.Range(static entry =>
    {
        if (IsInNodeModules(entry.Key())) entry.Change(static file => file.needsReload = true);
        return true;
    });

    internal FileChangeSummary MarkDirtyFiles(FileChangeSummary change)
    {
        change.Changed = FilterChanges(change.Changed, created: false);
        change.Created = FilterChanges(change.Created, created: true);
        if (change.Deleted.Len() != 0)
        {
            foreach (DocumentUri uri in change.Deleted.Keys()!)
            {
                if (cacheFiles.Load(KeyOf(uri)) is ({ } entry, true)) DeleteCacheEntry(entry);
            }
        }
        return change;
    }

    private Set<DocumentUri>? FilterChanges(Set<DocumentUri>? changes, bool created)
    {
        if (changes.Len() == 0) return changes;
        var filteredChanged = new Set<DocumentUri>(changes.Len());
        List<(DocumentUri uri, Dirty.SyncMapEntry<PathKey, CachedFile> entry)>? toRead = null;
        Dictionary<PathKey, Overlay> overlays = fs.Overlays();
        foreach (DocumentUri uri in changes.Keys()!)
        {
            PathKey path = KeyOf(uri);
            if (overlays.ContainsKey(path))
            {
                // Cached Created paths represent replacements of files we already knew about.
                // If the disk content is unchanged, registries already contain the path and
                // there is no filesystem change to propagate. Open overlays remain authoritative,
                // so a Created event cannot change their active contents either.
                if (!created) filteredChanged.Add(uri);
                continue;
            }
            if (cacheFiles.Load(path) is ({ } entry, true)) (toRead ??= []).Add((uri, entry));
            else filteredChanged.Add(uri);
        }
        if (toRead is null) return filteredChanged;
        // PERF: Go reads one file on another goroutine, too. An edit of the user has no file to read.
        var changed = new bool[toRead.Count];
        IWorkGroup wg = CoreUtil.NewWorkGroup(toRead.Count == 1 ? 1 : 0);
        for (int i = 0; i < changed.Length; i++)
        {
            int index = i;
            wg.Queue(() => changed[index] = ReloadEntryIfContentChanged(toRead[index].entry));
        }
        wg.RunAndWait();
        for (int i = 0; i < changed.Length; i++)
        {
            if (changed[i]) filteredChanged.Add(toRead[i].uri);
        }
        return filteredChanged;
    }

    private bool ReloadEntryIfContentChanged(Dirty.SyncMapEntry<PathKey, CachedFile> entry)
    {
        if (entry.Value() is not { } file) return true;
        (string content, bool ok) = fs.ReadFile(file.fileName);
        bool changed = true;
        entry.Locked(e =>
        {
            if (e.Value() is not { } cur) return;
            if (!ok)
            {
                e.Delete();
                return;
            }
            if (content == cur.content)
            {
                changed = false;
                if (!cur.MatchesDiskText()) e.Change(static file => file.needsReload = false);
                return;
            }
            SetContent(e, content);
        });
        return changed;
    }

    /// <summary>
    /// isRelevantFileName returns true if the given URI refers to a file that
    /// could affect the project: it has a TypeScript-relevant or configured content-mapper extension,
    /// is dynamic (e.g. untitled), or is present in the supplied open-file state.
    /// </summary>
    private bool IsRelevantFileName(DocumentUri uri, string[] contentMapperExtensions, Set<PathKey>? contentMapperWatchedFiles, Dictionary<PathKey, FileHandle> openFiles)
    {
        RootedFilePath fileName = uri.FileName();
        PathKey path = caseSensitivity.PathKey(fileName.AsPath());
        return contentMapperWatchedFiles.Has(path) || fileName.ExtensionIsOneOf(contentMapperExtensions) || fileName.IsDynamic() || openFiles.ContainsKey(path)
            || IsRelevantExtension(fileName.AnyExtension([], TsPathUtil.CaseSensitive));
    }

    /// <summary>
    /// isRelevantExtension returns true if the given extension is a known TypeScript
    /// or JavaScript extension that can affect the project.
    /// </summary>
    internal static bool IsRelevantExtension(string ext) => ext is ".js" or ".jsx" or ".mjs" or ".cjs" or ".ts" or ".tsx" or ".mts" or ".cts" or ".json";

    /// <summary>
    /// expandAndFilterWatchEvents expands directory deletion URIs into individual
    /// file deletion URIs using the cached directory structure, and filters out
    /// watch events for paths that are neither known directories nor have relevant
    /// file extensions.
    /// </summary>
    internal FileChangeSummary ExpandAndFilterWatchEvents(
        FileChangeSummary change, string[] contentMapperExtensions, Set<PathKey>? contentMapperWatchedFiles, Dictionary<PathKey, FileHandle> previousOpenFiles,
        Dictionary<PathKey, FileHandle> openFiles)
    {
        if (change.Deleted.Len() > 0)
        {
            var filteredDeleted = new Set<DocumentUri>();
            foreach (DocumentUri uri in change.Deleted.Keys()!)
            {
                PathKey path = KeyOf(uri);
                if (cacheDirectories.Get(path).ok || HasOpenFileWithin(path, openFiles) || HasOpenFileWithin(path, previousOpenFiles))
                {
                    CollectFilesRecursive(path, filteredDeleted, previousOpenFiles, openFiles);
                }
                else if (IsRelevantFileName(uri, contentMapperExtensions, contentMapperWatchedFiles, openFiles) || IsNodeModulesPath(path))
                {
                    // node_modules deletions must always be preserved for auto-import registry change handlers.
                    // They won't be in cacheDirectories since the registry doesn't use the snapshotFSBuilder for
                    // its file system, since we don't want to retain files read there.
                    filteredDeleted.Add(uri);
                }
            }
            change.Deleted = filteredDeleted;
        }

        if (change.Changed.Len() > 0)
        {
            var filteredChanged = new Set<DocumentUri>();
            foreach (DocumentUri uri in change.Changed.Keys()!)
            {
                if (IsRelevantFileName(uri, contentMapperExtensions, contentMapperWatchedFiles, openFiles)) filteredChanged.Add(uri);
            }
            change.Changed = filteredChanged;
        }

        // We can't filter created events because any created path could be a directory symlink
        // that includes relevant files. configFileRegistryBuilder will do check if these paths
        // are directories if they fall within a config's wildcard directories.
        return change;
    }

    /// <summary>
    /// isNodeModulesPath reports whether path is a node_modules directory itself or
    /// lives inside one. Used to preserve node_modules watch deletions, whose package
    /// files are read transiently and therefore never tracked in cacheDirectories.
    /// </summary>
    internal static bool IsNodeModulesPath(PathKey path) => path.AsString().EndsWith("/node_modules", StringComparison.Ordinal) || IsInNodeModules(path);

    private static bool HasOpenFileWithin(PathKey path, Dictionary<PathKey, FileHandle> openFiles)
    {
        foreach (PathKey openFilePath in openFiles.Keys)
        {
            if (path.ContainsPath(openFilePath)) return true;
        }
        return false;
    }

    /// <summary>
    /// collectFilesRecursive recursively collects all cached file URIs under the
    /// given directory path using the cacheDirectories and cacheFiles maps.
    /// </summary>
    private void CollectFilesRecursive(PathKey dirPath, Set<DocumentUri> files, Dictionary<PathKey, FileHandle>? previousOpenFiles, Dictionary<PathKey, FileHandle>? openFiles)
    {
        CollectOpenFiles(openFiles);
        CollectOpenFiles(previousOpenFiles);
        CollectCachedFiles(dirPath);

        void CollectOpenFiles(Dictionary<PathKey, FileHandle>? open)
        {
            if (open is null) return;
            foreach ((PathKey path, FileHandle file) in open)
            {
                if (dirPath.ContainsPath(path)) files.Add(LsConvUtil.FileNameToDocumentURI(file.FileName()));
            }
        }

        // PERF: Go looks for the open files again in each directory.
        void CollectCachedFiles(PathKey directory)
        {
            if (cacheDirectories.Get(directory) is not ({ } dirEntry, true)) return;
            foreach (PathKey childPath in dirEntry.Value()!.Keys)
            {
                if (cacheFiles.Load(childPath) is ({ } entry, true) && entry.Value() is { } file) files.Add(LsConvUtil.FileNameToDocumentURI(file.FileName()));
                CollectCachedFiles(childPath);
            }
        }
    }

    internal FileChangeSummary ConvertOpenAndCloseToChanges(FileChangeSummary change, Dictionary<PathKey, FileHandle> previousOpenFiles, Dictionary<PathKey, FileHandle> openFiles)
    {
        if (change.Opened != default && !change.Opened.FileName().IsDynamic())
        {
            PathKey path = KeyOf(change.Opened);
            if (cacheFiles.Load(path) is not ({ } entry, true) || entry.Original() is not { } cachedFile) FileChangeSummary.Add(ref change.Created, change.Opened);
            else if (openFiles.TryGetValue(path, out FileHandle? openFile))
            {
                // The file already exists in the program, but the open-file content from
                // didOpen may differ from what was originally read from the source (e.g. the
                // editor normalizes line endings, or the source file changed since the
                // project was loaded). Mark it as Changed so the project rebuilds.
                if (openFile.Hash() != cachedFile.Hash()) FileChangeSummary.Add(ref change.Changed, change.Opened);
                DeleteCacheEntry(entry);
            }
        }
        if (change.Closed.Len() != 0)
        {
            foreach (DocumentUri uri in change.Closed.Keys()!)
            {
                RootedFilePath fileName = uri.FileName();
                if (fileName.IsDynamic()) continue;
                PathKey path = caseSensitivity.PathKey(fileName.AsPath());
                // We may have ignored watcher events while the file was open, so force a reload.
                if (GetCachedFile(fileName, path) is not { } fh) FileChangeSummary.Add(ref change.Deleted, uri);
                else if (previousOpenFiles.TryGetValue(path, out FileHandle? previousOpenFile) && fh.Hash() != previousOpenFile.Hash()) FileChangeSummary.Add(ref change.Changed, uri);
            }
        }
        return change;
    }
}

/// <summary>Go: <c>sourceFS</c>, a vfs.FS that sources files from a FileSource and tracks seen files.</summary>
internal sealed class SourceFS : IFS
{
    private bool tracking;
    private readonly SyncSet<PathKey>? missingDirectories;
    internal SyncMap<PathKey, RootedFilePath>? seenFiles;
    internal FileSource source;
    private readonly CaseSensitivity caseSensitivity;

    internal SourceFS(bool tracking, FileSource source)
    {
        this.tracking = tracking;
        this.source = source;
        caseSensitivity = source.FS().CaseSensitivity();
        if (tracking)
        {
            seenFiles = new SyncMap<PathKey, RootedFilePath>();
            missingDirectories = new SyncSet<PathKey>();
        }
    }

    internal void DisableTracking() => tracking = false;

    internal void Track(RootedFilePath fileName)
    {
        if (tracking) Track(fileName, caseSensitivity.PathKey(fileName.AsPath()));
    }

    private void Track(RootedFilePath fileName, PathKey path)
    {
        if (tracking && !seenFiles!.TryLoad(path, out _)) seenFiles.Store(path, fileName);
    }

    internal bool SeenFile(PathKey path) => seenFiles is not null && seenFiles.TryLoad(path, out _);

    internal bool SeenFileOrMissingParentDirectory(PathKey path)
    {
        if (SeenFile(path)) return true;
        if (missingDirectories is null || missingDirectories.IsEmpty()) return false;
        while (true)
        {
            if (missingDirectories.Has(path)) return true;
            PathKey parent = path.Parent();
            if (parent == path) return false;
            path = parent;
        }
    }

    internal FileHandle? GetFile(RootedFilePath fileName) => GetFileByPath(fileName, caseSensitivity.PathKey(fileName.AsPath()));

    internal FileHandle? GetFileByPath(RootedFilePath fileName, PathKey path)
    {
        Track(fileName, path);
        return source.GetFileByPath(fileName, path);
    }

    public bool DirectoryExists(RootedDirectoryPath path)
    {
        bool exists = source.FS().DirectoryExists(path);
        if (!exists && tracking) missingDirectories!.Add(caseSensitivity.PathKey(path.AsPath()));
        return exists;
    }

    public bool FileExists(RootedFilePath path)
    {
        PathKey pathKey = caseSensitivity.PathKey(path.AsPath());
        Track(path, pathKey);
        return source.FileExists(path, pathKey);
    }

    public Entries GetAccessibleEntries(RootedDirectoryPath path) => source.GetAccessibleEntries(path);

    public (string contents, bool ok) ReadFile(RootedFilePath path) => GetFile(path) is { } fh ? (fh.Content(), true) : ("", false);

    public RootedPath Realpath(RootedPath path) => source.FS().Realpath(path);

    public IFileInfo? Stat(RootedPath path) => source.FS().Stat(path);

    public CaseSensitivity CaseSensitivity() => caseSensitivity;

    public Exception? WriteFile(RootedFilePath path, string data) => throw new InvalidOperationException("unimplemented");

    public Exception? AppendFile(RootedFilePath path, string data) => throw new InvalidOperationException("unimplemented");

    public Exception? Remove(RootedPath path) => throw new InvalidOperationException("unimplemented");

    public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => throw new InvalidOperationException("unimplemented");
}
