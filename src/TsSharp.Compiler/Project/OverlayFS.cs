// Ported from TypeScript v7.1.2: tsc/internal/project/overlayfs.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.SourceMap;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Projects;

public interface FileContent
{
    string Content();
    UInt128 Hash();
}

public interface FileHandle : FileContent
{
    RootedFilePath FileName();
    int Version();
    bool MatchesDiskText();
    bool IsOverlay();
    LSPLineMap LSPLineMap();
    ECMALineInfo ECMALineInfo();
    ScriptKind Kind();
}

public abstract class FileBase
{
    internal RootedFilePath fileName;
    internal string content = "";
    internal UInt128 hash;

    // (Two threads may both compute them; one result is as good as the other.)
    private LSPLineMap? lineMap;
    private ECMALineInfo? lineInfo;

    public RootedFilePath FileName() => fileName;

    public UInt128 Hash() => hash;

    public string Content() => content;

    public LSPLineMap LSPLineMap() => lineMap ??= LsConvUtil.ComputeLSPLineStarts(content);

    public ECMALineInfo ECMALineInfo() => lineInfo ??= SourceMapUtil.CreateECMALineInfo(content, CoreUtil.ComputeECMALineStarts(content));

    /// <summary>Go does not change the text of a file whose lines were asked for. Used by the clone that is changed.</summary>
    internal void SetContent(string content, UInt128 hash)
    {
        this.content = content;
        this.hash = hash;
        lineMap = null;
        lineInfo = null;
    }
}

/// <summary>A file as it was read from the disk.</summary>
public sealed class CachedFile : FileBase, FileHandle, Dirty.Cloneable<CachedFile>
{
    internal bool needsReload;
    internal PathKey realpathPath;

    private CachedFile()
    {
    }

    internal CachedFile(RootedFilePath fileName, string content, UInt128 hash)
    {
        this.fileName = fileName;
        this.content = content;
        this.hash = hash;
    }

    /// <summary>Go: <c>NewCachedFileHandle</c>.</summary>
    public CachedFile(RootedFilePath fileName, string content) : this(fileName, content, HashExtensions.HashText(content))
    {
    }

    internal static CachedFile NotRead(RootedFilePath fileName) => new() { fileName = fileName, needsReload = true };

    public int Version() => 0;

    public bool MatchesDiskText() => !needsReload;

    public bool IsOverlay() => false;

    public ScriptKind Kind() => CoreUtil.GetScriptKindFromFileName(fileName);

    public CachedFile Clone() => new(fileName, content, hash) { realpathPath = realpathPath };
}

/// <summary>A file that is open in the editor.</summary>
public sealed class Overlay : FileBase, FileHandle, Script
{
    internal readonly int version;
    internal readonly ScriptKind kind;
    internal readonly bool matchesDiskText;

    internal Overlay(RootedFilePath fileName, string content, int version, ScriptKind kind)
        : this(fileName, content, HashExtensions.HashText(content), version, kind, matchesDiskText: false)
    {
    }

    internal Overlay(RootedFilePath fileName, string content, UInt128 hash, int version, ScriptKind kind, bool matchesDiskText)
    {
        this.fileName = fileName;
        this.content = content;
        this.hash = hash;
        this.version = version;
        this.kind = kind;
        this.matchesDiskText = matchesDiskText;
    }

    internal Overlay WithMatchesDiskText(bool matchesDiskText) => new(fileName, content, hash, version, kind, matchesDiskText);

    public int Version() => version;

    public string Text() => content;

    public RootedFilePath OriginalFileName() => FileName();

    // SpanMap and OriginalText satisfy lsconv.Script. An overlay holds the editor's raw text (for a
    // content-mapped file, that is the original foreign text, not the transformed output), so it never
    // carries a span map and its original text is its own text.
    public SpanMap? SpanMap() => null;

    public string OriginalText() => content;

    /// <summary>MatchesDiskText may return false negatives, but never false positives.</summary>
    public bool MatchesDiskText() => matchesDiskText;

    internal bool ComputeMatchesDiskText(IFS fs)
    {
        if (fileName.IsDynamic()) return false;
        (string diskContent, bool ok) = fs.ReadFile(fileName);
        return ok && diskContent == content;
    }

    public bool IsOverlay() => true;

    public ScriptKind Kind() => kind;
}

public interface FileHandleSource
{
    FileHandle? GetFile(RootedFilePath fileName);
    FileHandle? GetFileByPath(RootedFilePath fileName, PathKey path);
}

public interface LayeredFileSystem : IFS, FileHandleSource
{
    /// <summary>The open files. Not changed after it is returned.</summary>
    Dictionary<PathKey, Overlay> Overlays();
}

public interface RebasableFileSystem : IFS
{
    IFS BaseFileSystem();
    LayeredFileSystem WithBaseFileSystem(IFS @base);
}

/// <summary>
/// The files of the disk below the files that are open in the editor.
/// DIVERGENCE: Go has a reader-writer lock around the maps; here both are replaced at once and never changed.
/// </summary>
internal sealed class OverlayFS : LayeredFileSystem
{
    /// <param name="Directories">For each directory that has an open file below it: its entries that lead there.</param>
    private sealed record State(Dictionary<PathKey, Overlay> Overlays, Dictionary<PathKey, Dictionary<PathKey, string>> Directories);

    private readonly CaseSensitivity caseSensitivity;
    internal readonly IFS host;
    private readonly PositionEncodingKind positionEncoding;
    private readonly Lock mu = new();
    private State state;

    internal OverlayFS(IFS fs, Dictionary<PathKey, Overlay> overlays, PositionEncodingKind positionEncoding)
    {
        caseSensitivity = fs.CaseSensitivity();
        host = fs;
        this.positionEncoding = positionEncoding;
        state = new State(overlays, CreateOverlayDirectories(overlays));
    }

    private State Current => Volatile.Read(ref state);

    public Dictionary<PathKey, Overlay> Overlays() => Current.Overlays;

    internal static LayeredFileSystem Layer(IFS fileSystem, Dictionary<PathKey, Overlay> overlays, PositionEncodingKind positionEncoding)
    {
        IFS @base = fileSystem;
        var layer = fileSystem as RebasableFileSystem;
        if (layer is not null) @base = layer.BaseFileSystem();
        if (@base is OverlayFS previous) @base = previous.host;
        var overlay = new OverlayFS(@base, overlays, positionEncoding);
        return layer is null ? overlay : layer.WithBaseFileSystem(overlay);
    }

    public FileHandle? GetFile(RootedFilePath fileName) => GetFileByPath(fileName, caseSensitivity.PathKey(fileName.AsPath()));

    public FileHandle? GetFileByPath(RootedFilePath fileName, PathKey path)
    {
        State state = Current;
        if (state.Overlays.TryGetValue(path, out Overlay? overlay)) return overlay;
        if (state.Directories.ContainsKey(path)) return null;
        if (host is FileHandleSource source) return source.GetFileByPath(fileName, path);
        (string content, bool ok) = host.ReadFile(fileName);
        return ok ? new CachedFile(fileName, content) : null;
    }

    public CaseSensitivity CaseSensitivity() => caseSensitivity;

    public bool FileExists(RootedFilePath fileName)
    {
        State state = Current;
        PathKey path = caseSensitivity.PathKey(fileName.AsPath());
        return state.Overlays.ContainsKey(path) || !state.Directories.ContainsKey(path) && host.FileExists(fileName);
    }

    public (string contents, bool ok) ReadFile(RootedFilePath fileName) => GetFile(fileName) is { } file ? (file.Content(), true) : ("", false);

    public Exception? WriteFile(RootedFilePath path, string data) => host.WriteFile(path, data);

    public Exception? AppendFile(RootedFilePath path, string data) => host.AppendFile(path, data);

    public Exception? Remove(RootedPath path) => host.Remove(path);

    public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => host.Chtimes(path, aTime, mTime);

    public bool DirectoryExists(RootedDirectoryPath directoryName)
    {
        State state = Current;
        PathKey path = caseSensitivity.PathKey(directoryName.AsPath());
        return state.Directories.ContainsKey(path) || !state.Overlays.ContainsKey(path) && host.DirectoryExists(directoryName);
    }

    public Entries GetAccessibleEntries(RootedDirectoryPath directoryName)
    {
        State state = Current;
        PathKey path = caseSensitivity.PathKey(directoryName.AsPath());
        if (state.Overlays.ContainsKey(path)) return default;
        Entries hostEntries = host.GetAccessibleEntries(directoryName);
        if (!state.Directories.TryGetValue(path, out Dictionary<PathKey, string>? directory)) return hostEntries;
        var files = new List<string>(hostEntries.Files);
        var directories = new List<string>(hostEntries.Directories);
        HashSet<string>? symlinks = hostEntries.Symlinks is null ? null : [.. hostEntries.Symlinks];
        Comparison<string> compare = caseSensitivity.GetComparer();
        foreach ((PathKey childPath, string childName) in directory)
        {
            files.RemoveAll(name => compare(name, childName) == 0);
            directories.RemoveAll(name => compare(name, childName) == 0);
            symlinks?.RemoveWhere(name => compare(name, childName) == 0);
            (state.Overlays.ContainsKey(childPath) ? files : directories).Add(childName);
        }
        return new Entries([.. files], [.. directories], symlinks);
    }

    public IFileInfo? Stat(RootedPath path)
    {
        State state = Current;
        PathKey canonicalPath = caseSensitivity.PathKey(path);
        if (state.Overlays.TryGetValue(canonicalPath, out Overlay? overlay)) return new OverlayFileInfo(overlay);
        if (state.Directories.ContainsKey(canonicalPath)) return new OverlayDirectoryInfo(path.BaseName());
        return host.Stat(path);
    }

    public RootedPath Realpath(RootedPath path) => host.Realpath(path);

    private sealed class OverlayFileInfo(Overlay overlay) : IFileInfo
    {
        public string Name => overlay.FileName().BaseName();
        public long Size => Encoding.UTF8.GetByteCount(overlay.Content());
        public FileMode Mode => (FileMode)0x124; // 0o444
        public DateTime ModTime => DateTime.MinValue;
        public bool IsDir => false;
        public object? Sys => null;
    }

    private sealed class OverlayDirectoryInfo(string name) : IFileInfo
    {
        public string Name => name;
        public long Size => 0;
        public FileMode Mode => FileMode.ModeDir | (FileMode)0x16D; // 0o555
        public DateTime ModTime => DateTime.MinValue;
        public bool IsDir => true;
        public object? Sys => null;
    }

    private static Dictionary<PathKey, Dictionary<PathKey, string>> CreateOverlayDirectories(Dictionary<PathKey, Overlay> overlays)
    {
        var overlayDirectories = new Dictionary<PathKey, Dictionary<PathKey, string>>();
        foreach ((PathKey path, Overlay overlay) in overlays)
        {
            PathKey childPath = path;
            RootedPath child = overlay.FileName().AsPath();
            while (true)
            {
                PathKey parentPath = childPath.Parent();
                if (childPath == parentPath) break;
                if (!overlayDirectories.TryGetValue(parentPath, out Dictionary<PathKey, string>? directory)) overlayDirectories.Add(parentPath, directory = []);
                directory[childPath] = child.BaseName();
                childPath = parentPath;
                child = child.Directory().AsPath();
            }
        }
        return overlayDirectories;
    }

    /// <summary>Reduced collection of changes that occurred on a single file</summary>
    private sealed class FileEvents
    {
        public FileChange? openChange;
        public FileChange? closeChange;
        public bool watchChanged;
        public List<FileChange>? changes;
        public bool saved;
        public bool saveObserved;
        public bool created;
        public bool deleted;
        public bool watchObserved;
    }

    internal (FileChangeSummary summary, Dictionary<PathKey, Overlay> overlays) ProcessChanges(IReadOnlyList<FileChange> changes)
    {
        lock (mu)
        {
            var result = new FileChangeSummary();
            State oldState = state;
            var newOverlays = new Dictionary<PathKey, Overlay>(oldState.Overlays);
            bool hasSameFiles = true;

            // (Ordered by first change. Go's map has no order.)
            var fileEventMap = new Dictionary<DocumentUri, FileEvents>();
            foreach (FileChange change in changes)
            {
                DocumentUri uri = change.URI;
                if (fileEventMap.TryGetValue(uri, out FileEvents? events))
                {
                    if (events.openChange is not null) throw new InvalidOperationException("should see no changes after open");
                }
                else fileEventMap.Add(uri, events = new FileEvents());
                bool isWatchKind = change.Kind.IsWatchKind();
                events.watchObserved |= isWatchKind;

                if (!result.IncludesWatchChangeOutsideNodeModules && isWatchKind && !uri.ToString().Contains("/node_modules/", StringComparison.Ordinal))
                {
                    result.IncludesWatchChangeOutsideNodeModules = true;
                }

                switch (change.Kind)
                {
                    case FileChangeKind.Open:
                        events.closeChange = null;
                        events.openChange = change;
                        events.watchChanged = false;
                        events.changes = null;
                        events.saved = false;
                        events.created = false;
                        events.deleted = false;
                        break;
                    case FileChangeKind.Close:
                        events.closeChange = change;
                        events.changes = null;
                        events.saved = false;
                        events.watchChanged = false;
                        break;
                    case FileChangeKind.Change:
                        if (events.closeChange is not null) throw new InvalidOperationException("should see no changes after close");
                        (events.changes ??= []).Add(change);
                        events.saved = false;
                        events.watchChanged = false;
                        break;
                    case FileChangeKind.Save:
                        events.saved = true;
                        events.saveObserved = true;
                        break;
                    case FileChangeKind.WatchCreate:
                        if (events.deleted)
                        {
                            // Delete followed by create becomes a change
                            events.deleted = false;
                            events.watchChanged = true;
                        }
                        else events.created = true;
                        break;
                    case FileChangeKind.WatchChange:
                        if (!events.created)
                        {
                            events.watchChanged = true;
                            events.saved = false;
                        }
                        break;
                    case FileChangeKind.WatchDelete:
                        events.watchChanged = false;
                        events.saved = false;
                        // Delete after create cancels out
                        if (events.created) events.created = false;
                        else events.deleted = true;
                        break;
                }
            }

            // Process deduplicated events per file
            foreach ((DocumentUri uri, FileEvents events) in fileEventMap)
            {
                PathKey path = uri.PathKey(caseSensitivity);
                newOverlays.TryGetValue(path, out Overlay? o);

                if (events.saveObserved || events.watchChanged || (o is not null || events.openChange is not null) && events.watchObserved)
                {
                    FileChangeSummary.Add(ref result.DiskChanged, uri);
                }

                if (events.openChange is { } open)
                {
                    if (result.Opened != default || result.Reopened != default) throw new InvalidOperationException("can only process one file open event at a time");
                    if (o is null) result.Opened = uri;
                    else if (o.Content() != open.Content) FileChangeSummary.Add(ref result.Changed, uri);
                    else result.Reopened = uri;
                    RootedFilePath fileName = uri.FileName();
                    ScriptKind scriptKind = LsConvUtil.LanguageKindToScriptKind(open.LanguageKind);
                    if (scriptKind == ScriptKind.Unknown) scriptKind = CoreUtil.GetScriptKindFromFileName(fileName);
                    newOverlays[path] = new Overlay(fileName, open.Content, open.Version, scriptKind);
                    hasSameFiles &= o is not null && o.FileName() == fileName;
                    continue;
                }

                if (events.closeChange is not null && o is not null)
                {
                    FileChangeSummary.Add(ref result.Closed, uri);
                    newOverlays.Remove(path);
                    hasSameFiles = false;
                    o = null;
                }

                if (events.watchChanged && o is null) FileChangeSummary.Add(ref result.Changed, uri);

                if (events.changes is not null && o is not null)
                {
                    FileChangeSummary.Add(ref result.Changed, uri);
                    var converters = new Converters(positionEncoding, _ => o.LSPLineMap());
                    foreach (FileChange change in events.changes)
                    {
                        foreach (TextDocumentContentChangePartialOrWholeDocument textChange in change.Changes)
                        {
                            string content;
                            if (textChange.Partial is { } partialChange)
                            {
                                MappedSpan<Overlay>[] ranges = converters.FromLSPRange(o, partialChange.Range, Feature.All);
                                Debug.Assert(ranges.Length == 1, "expected exactly one range for partial change");
                                content = new TextChange(ranges[0].Span, partialChange.Text).ApplyTo(o.content);
                            }
                            else if (textChange.WholeDocument is { } wholeChange) content = wholeChange.Text;
                            else continue;
                            o = new Overlay(o.fileName, content, hash: default, change.Version, o.kind, matchesDiskText: false);
                        }
                    }
                    // PERF: Go hashes the text after each of the changes.
                    if (o.hash == default) o.hash = HashExtensions.HashText(o.content);
                    newOverlays[path] = o;
                }

                if (o is not null && (events.watchObserved || events.saveObserved))
                {
                    bool matchesDiskText = o.ComputeMatchesDiskText(host);
                    if (matchesDiskText != o.MatchesDiskText()) newOverlays[path] = o = o.WithMatchesDiskText(matchesDiskText);
                }
                else if (events.saved && o is null && !events.watchChanged)
                {
                    // File was saved but never opened via didOpen; treat as a disk change.
                    FileChangeSummary.Add(ref result.Changed, uri);
                }

                if (events.created && o is null) FileChangeSummary.Add(ref result.Created, uri);
                if (events.deleted && o is null) FileChangeSummary.Add(ref result.Deleted, uri);
            }

            // PERF: Go makes the directories again after every key that the user presses.
            Volatile.Write(ref state, new State(newOverlays, hasSameFiles ? oldState.Directories : CreateOverlayDirectories(newOverlays)));
            return (result, newOverlays);
        }
    }
}
