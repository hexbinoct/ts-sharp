// The parts of tsc/internal/project of TypeScript v7.1.2 that one project at a time needs: overlayfs.go, session.go,
// snapshot.go and snapshotfs.go (the update of auto-imports).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.TsPath;
using TsSharp.Vfs;
using WorkspaceFolder = TsSharp.LanguageServices.WorkspaceFolder;

namespace TsSharp.Lsp;

/// <summary>
/// A session with one project at a time: that of the file that was asked for last. It is the project of the tsconfig.json or
/// jsconfig.json that has the file, or else one of all open files that have none, and what they import. Changing to a file
/// of another project drops the first program, so requests do not search other projects. There is no automatic type
/// acquisition, and there are no content mappers.
///
/// This class has the state that changes, and is used by one thread. What it gives out, <see cref="Snapshot"/>, does not change.
/// </summary>
public sealed partial class SingleProjectSession : IServerSession
{
    private readonly RootedDirectoryPath _currentDirectory;
    private CompilerOptions _inferredOptions;
    private readonly PositionEncodingKind _positionEncoding;
    private readonly Converters _converters;

    private OverlayFS _fs;
    private UserPreferences _preferences = UserPreferences.Default;

    // ---- the project, and what has changed since it was brought up to date

    private Configs _configs;
    private LoadedProject? _project;
    private readonly HashSet<PathKey> _changedFiles = [];

    /// <summary>Files came or went, or something changed that is not a source file.</summary>
    private bool _isStructureDirty;

    /// <summary>The file of the last request: the next one that names no file is about its project.</summary>
    private RootedFilePath? _lastRequested;

    /// <summary>Files without a project that are not open, but were asked for.</summary>
    private readonly Dictionary<PathKey, RootedFilePath> _closedRoots = [];

    // ---- auto-imports

    /// <summary>Taken by whoever updates the registry, which may take long. The fields below it need <see cref="_registryLock"/>.</summary>
    private readonly SemaphoreSlim _registryGate = new(1);
    private readonly Lock _registryLock = new();
    private Registry? _registry;

    /// <summary>The number of the last change that <see cref="_registry"/> knows.</summary>
    private long _registrySequence;

    /// <summary>The changes that <see cref="_registry"/> does not know, with their numbers. Replaced, never changed.</summary>
    private RegistryChanges _registryChanges = new([], [], 0);
    private long _sequence;

    /// <param name="inferredOptions">For files without a tsconfig. Null for the defaults.</param>
    public SingleProjectSession(RootedDirectoryPath currentDirectory, IFS fs, PositionEncodingKind positionEncoding, CompilerOptions? inferredOptions)
    {
        _currentDirectory = currentDirectory;
        _positionEncoding = positionEncoding;
        _fs = new OverlayFS(fs, []);
        _converters = new Converters(positionEncoding, fileName => GetLineMap(_fs, null, fileName));
        _configs = new Configs(_fs);
        _inferredOptions = inferredOptions ?? new CompilerOptions
        {
            AllowJs = Tristate.TSTrue,
            Module = ModuleKind.ESNext,
            ModuleResolution = ModuleResolutionKind.Bundler,
            Target = ScriptTarget.LatestStandard,
            Jsx = JsxEmit.ReactJSX,
            AllowImportingTsExtensions = Tristate.TSTrue,
            StrictNullChecks = Tristate.TSTrue,
            StrictFunctionTypes = Tristate.TSTrue,
            SourceMap = Tristate.TSTrue,
            AllowNonTsExtensions = Tristate.TSTrue,
            ResolveJsonModule = Tristate.TSTrue,
        };
    }

    /// <summary>The folders that the client opened. Go: <c>InitialWorkspaceFolders</c>.</summary>
    public WorkspaceFolder[] WorkspaceFolders { get; init; } = [];

    /// <summary>
    /// For tests that compare with Go: throws <see cref="NotImplementedException"/> where the answers may differ from those of
    /// the project system, because more than one project would have to be loaded.
    /// </summary>
    public bool ThrowsWithoutProjectSystem { get; init; }

    /// <summary>
    /// The client tells of all changes on disk in these directories: loaded files there are not read again when the program is
    /// rebuilt. Those in node_modules are, because editors let users exclude them from watching.
    /// </summary>
    internal RootedDirectoryPath[] WatchedDirectories = [];

    private readonly SessionInit? _init;

    /// <summary>The session of a server.</summary>
    public SingleProjectSession(SessionInit init) : this(init.CurrentDirectory, init.FS, init.PositionEncoding, init.InferredOptions)
    {
        _init = init;
        WorkspaceFolders = init.WorkspaceFolders;
    }

    /// <summary>Go registers watchers for each project. Here, the workspace is watched, from before the first program is made.</summary>
    private void WatchWorkspace(SessionInit init)
    {
        if (!init.Client.CanWatchFiles || init.WorkspaceRoots.Length == 0) return;
        // Not RelativePattern: Go's patterns are absolute, too, unless they are for content mappers.
        FileSystemWatcher[] watchers = Array.ConvertAll(init.WorkspaceRoots, static root => new FileSystemWatcher { GlobPattern = root.ResolveFile("**/*").AsString() });
        if (init.Client.WatchFiles(init.Background, "typescript-file-watch-id", watchers) is { } err) init.Logger.Error(err.Message);
        else WatchedDirectories = init.WorkspaceRoots;
    }

    private bool _isConfigured;

    public void Dispose() => _project?.CheckerPool.Discard();

    // ---- changes -----------------------------------------------------------------------------------------------

    public void DidOpen(DidOpenTextDocumentParams @params)
    {
        TextDocumentItem document = @params.TextDocument;
        RootedFilePath fileName = document.Uri.FileName();
        PathKey key = KeyOf(fileName);
        ScriptKind kind = LsConvUtil.LanguageKindToScriptKind(document.LanguageId);
        if (kind == ScriptKind.Unknown) kind = CoreUtil.GetScriptKindFromFileName(fileName);
        SourceFile? known = _project?.Program.GetSourceFileByPath(key);

        // Go: convertOpenAndCloseToChanges
        if (!fileName.IsDynamic())
        {
            if (known is null) RegistryFileChanged(document.Uri, FileChangeType.Created);
            else if (known.OriginalText() != document.Text) RegistryFileChanged(document.Uri, FileChangeType.Changed);
        }

        bool isNew = !_fs.FileExists(fileName);
        _fs = _fs.With(key, new Overlay(fileName, document.Text, kind));
        _closedRoots.Remove(key);
        if (isNew) StructureChanged();
        else TextChanged(key, known is not null && known.ScriptKind == kind && known.OriginalText() == document.Text);
    }

    public void DidChange(DidChangeTextDocumentParams @params)
    {
        RootedFilePath fileName = @params.TextDocument.Uri.FileName();
        PathKey key = KeyOf(fileName);
        if (!_fs.Overlays.TryGetValue(key, out Overlay? overlay)) throw new InvalidOperationException("overlay not found for changed file: " + fileName.AsString());
        foreach (TextDocumentContentChangePartialOrWholeDocument change in @params.ContentChanges)
        {
            string content = change.Partial is { } partial
                ? new TextChange(_converters.FromLSPRangeToOriginal(overlay, partial.Range), partial.Text).ApplyTo(overlay.Content)
                : change.WholeDocument!.Text;
            overlay = new Overlay(overlay.Name, content, overlay.Kind);
            // The next change has positions in the text after this one.
            _fs = _fs.With(key, overlay);
        }
        RegistryFileChanged(@params.TextDocument.Uri, FileChangeType.Changed);
        TextChanged(key, isSame: false);
    }

    public void DidClose(DidCloseTextDocumentParams @params)
    {
        DocumentUri uri = @params.TextDocument.Uri;
        PathKey key = KeyOf(uri.FileName());
        if (!_fs.Overlays.TryGetValue(key, out Overlay? overlay)) return;
        _fs = _fs.With(key, null);
        (string text, bool ok) = uri.FileName().IsDynamic() ? ("", false) : _fs.ReadFile(uri.FileName());
        if (!uri.FileName().IsDynamic())
        {
            if (!ok) RegistryFileChanged(uri, FileChangeType.Deleted);
            else if (text != overlay.Content) RegistryFileChanged(uri, FileChangeType.Changed);
        }
        if (!ok) StructureChanged();
        else TextChanged(key, text == overlay.Content && CoreUtil.GetScriptKindFromFileName(uri.FileName()) == overlay.Kind);
    }

    public void DidChangeWatchedFiles(DidChangeWatchedFilesParams @params)
    {
        bool isStructureChanged = false;
        RegistryFilesChanged(@params.Changes);
        foreach (FileEvent change in @params.Changes)
        {
            PathKey key = KeyOf(change.Uri.FileName());
            _staleFiles.Add(key);
            // The disk does not matter while the file is open.
            if (change.Type == FileChangeType.Changed && _fs.Overlays.ContainsKey(key)) continue;
            // (A file that the program does not have can be a package.json.)
            if (change.Type != FileChangeType.Changed || _configs.IsConfigFile(key) || _project?.Program.GetSourceFileByPath(key) is null) isStructureChanged = true;
            else TextChanged(key, isSame: false);
        }
        if (isStructureChanged) StructureChanged();
    }

    public void Configure(UserPreferences preferences)
    {
        if (!_isConfigured && _init is not null) WatchWorkspace(_init);
        _isConfigured = true;
        _preferences = preferences;
        lock (_registryLock)
        {
            _registry ??= new Registry(_fs.CaseSensitivity(), _preferences);
            _registryChanges = _registryChanges with { PreferencesSequence = ++_sequence };
        }
    }

    public void SetInferredOptions(CompilerOptions options)
    {
        _inferredOptions = options;
        StructureChanged();
    }

    private void StructureChanged()
    {
        _isStructureDirty = true;
        _configs = new Configs(_fs);
    }

    private void TextChanged(PathKey key, bool isSame)
    {
        if (isSame) return;
        // A package.json decides what imports mean, even if it is itself a file of the program.
        if (_configs.IsConfigFile(key) || key.BaseName() == "package.json") StructureChanged();
        _changedFiles.Add(key);
    }

    private PathKey KeyOf(RootedFilePath fileName) => _fs.CaseSensitivity().PathKey(fileName.AsPath());

    /// <summary>For tests of a language service: that of a new snapshot.</summary>
    internal LanguageService GetLanguageService(DocumentUri uri) => GetSnapshot(uri).GetLanguageService(uri);

    // ---- snapshots ---------------------------------------------------------------------------------------------

    public ILanguageServiceSession GetSnapshot(DocumentUri? uri)
    {
        if (uri is { } requested) _lastRequested = requested.FileName();
        else if (_lastRequested is not { } last || !_fs.Overlays.ContainsKey(KeyOf(last)))
        {
            // Any open file will do.
            _lastRequested = null;
            foreach (Overlay overlay in _fs.Overlays.Values)
            {
                _lastRequested = overlay.Name;
                break;
            }
        }
        LoadedProject? project = _lastRequested is { } fileName ? UpdateProject(fileName) : _project;
        lock (_registryLock)
        {
            return new Snapshot(this, _fs, _configs, project, _preferences, _registry, _registrySequence, _registryChanges, _sequence);
        }
    }

    // ---- auto-imports ------------------------------------------------------------------------------------------

    /// <param name="Files">What happened to a file, and the number of the last time that it did.</param>
    /// <param name="Programs">New programs, by project: whether one had other files than the program before it.</param>
    private sealed record RegistryChanges(
        Dictionary<(DocumentUri uri, FileChangeType type), long> Files,
        Dictionary<ProjectID, (bool hasNewFiles, long sequence)> Programs,
        long PreferencesSequence)
    {
        internal RegistryChanges After(long sequence)
        {
            var files = new Dictionary<(DocumentUri, FileChangeType), long>();
            foreach (var (key, last) in Files)
            {
                if (last > sequence) files.Add(key, last);
            }
            var programs = new Dictionary<ProjectID, (bool, long)>();
            foreach (var (key, change) in Programs)
            {
                if (change.sequence > sequence) programs.Add(key, change);
            }
            return new RegistryChanges(files, programs, PreferencesSequence);
        }
    }

    private void RegistryFileChanged(DocumentUri uri, FileChangeType type) => RegistryFilesChanged([new FileEvent { Uri = uri, Type = type }]);

    private void RegistryFilesChanged(ReadOnlySpan<FileEvent> changes)
    {
        lock (_registryLock)
        {
            // An edit of the same file again is the common case.
            if (changes.Length == 1 && _registryChanges.Files.TryGetValue((changes[0].Uri, changes[0].Type), out long last) && last == _sequence) return;
            var files = new Dictionary<(DocumentUri, FileChangeType), long>(_registryChanges.Files);
            _sequence++;
            foreach (FileEvent change in changes) files[(change.Uri, change.Type)] = _sequence;
            _registryChanges = _registryChanges with { Files = files };
        }
    }

    private void RegistryProgramChanged(ProjectID project, bool hasNewFiles)
    {
        lock (_registryLock)
        {
            hasNewFiles |= _registryChanges.Programs.TryGetValue(project, out var earlier) && earlier.hasNewFiles;
            _registryChanges = _registryChanges with
            {
                Programs = new Dictionary<ProjectID, (bool, long)>(_registryChanges.Programs) { [project] = (hasNewFiles, ++_sequence) },
            };
        }
    }

    /// <summary>
    /// The registry with all changes up to the snapshot. If the session's own registry does not know more yet, it becomes this
    /// one, so that the next request has less to do. Go: the end of <c>(*Snapshot).Clone</c>.
    /// </summary>
    /// <param name="requested">The file that will import something, or null to note only what is out of date.</param>
    private Registry UpdateRegistry(Context ctx, Snapshot snapshot, LoadedProject project, DocumentUri? requested)
    {
        _registryGate.Wait(ctx.CancellationToken);
        try
        {
            Registry? registry;
            long sequence;
            lock (_registryLock)
            {
                (registry, sequence) = _registrySequence <= snapshot.Sequence ? (_registry, _registrySequence) : (snapshot.BaseRegistry, snapshot.BaseRegistrySequence);
            }
            registry ??= new Registry(snapshot.FS.CaseSensitivity(), snapshot.Preferences);

            var change = new RegistryChange();
            foreach (var ((uri, type), last) in snapshot.RegistryChanges.Files)
            {
                if (last > sequence) (type == FileChangeType.Created ? change.Created : type == FileChangeType.Deleted ? change.Deleted : change.Changed).Add(uri);
            }
            foreach (var (id, program) in snapshot.RegistryChanges.Programs)
            {
                if (program.sequence > sequence) change.RebuiltPrograms.Add(id, program.hasNewFiles);
            }
            if (snapshot.RegistryChanges.PreferencesSequence > sequence) change.UserPreferences = snapshot.Preferences;
            if (requested is { } file)
            {
                change.RequestedFileName = file.FileName();
                change.RequestedFile = snapshot.KeyOf(change.RequestedFileName);
            }
            foreach ((PathKey key, Overlay overlay) in snapshot.FS.Overlays) change.OpenFiles.Add(key, overlay.FileName());

            var host = new AutoImportRegistryCloneHost(snapshot.FS, _ => (project.Id, project.Program), id => project.Id.Equals(id) ? project.Program : null!);
            (registry, _) = registry.Clone(ctx, change, host, _currentDirectory, null);
            if (ctx.Err() is not null) return registry;
            lock (_registryLock)
            {
                if (_registrySequence <= snapshot.Sequence)
                {
                    (_registry, _registrySequence) = (registry, snapshot.Sequence);
                    _registryChanges = _registryChanges.After(snapshot.Sequence);
                }
            }
            return registry;
        }
        finally
        {
            _registryGate.Release();
        }
    }

    /// <summary>Go: <c>project.Overlay</c>: a file that is open in the editor.</summary>
    internal sealed record Overlay(RootedFilePath Name, string Content, ScriptKind Kind) : Script
    {
        internal LSPLineMap LineMap = LsConvUtil.ComputeLSPLineStarts(Content);

        public RootedFilePath FileName() => Name;

        public RootedFilePath OriginalFileName() => Name;

        public string Text() => Content;

        public string OriginalText() => Content;

        public SpanMapping.SpanMap? SpanMap() => null;
    }

    /// <summary>Go: <c>project.overlayFS</c>. Unlike there, no directory exists only because of an open file.</summary>
    /// <remarks>Immutable: a change makes a new one, so that the snapshots of earlier requests keep the text that they are about.</remarks>
    internal sealed class OverlayFS(IFS inner, Dictionary<PathKey, Overlay> overlays) : IFS
    {
        internal OverlayFS(IFS inner) : this(inner, []) { }

        /// <summary>Only changed by tests that have their own session: here, <see cref="With"/> makes a new one.</summary>
        internal Dictionary<PathKey, Overlay> Overlays => overlays;

        internal IFS Inner => inner;

        internal OverlayFS With(PathKey key, Overlay? overlay)
        {
            var changed = new Dictionary<PathKey, Overlay>(overlays);
            if (overlay is null) changed.Remove(key);
            else changed[key] = overlay;
            return new OverlayFS(inner, changed);
        }

        private Overlay? Find(RootedPath path) => overlays.GetValueOrDefault(inner.CaseSensitivity().PathKey(path));

        public CaseSensitivity CaseSensitivity() => inner.CaseSensitivity();

        public bool FileExists(RootedFilePath path) => Find(path.AsPath()) is not null || inner.FileExists(path);

        public (string contents, bool ok) ReadFile(RootedFilePath path) => Find(path.AsPath()) is { } overlay ? (overlay.Content, true) : inner.ReadFile(path);

        public bool DirectoryExists(RootedDirectoryPath path) => inner.DirectoryExists(path);

        public Entries GetAccessibleEntries(RootedDirectoryPath path)
        {
            Entries entries = inner.GetAccessibleEntries(path);
            PathKey directory = inner.CaseSensitivity().PathKey(path.AsPath());
            foreach ((PathKey key, Overlay overlay) in overlays)
            {
                if (key.Parent() != directory || inner.FileExists(overlay.Name)) continue;
                entries.Files = [.. entries.Files, overlay.Name.BaseName()];
            }
            return entries;
        }

        public IFileInfo? Stat(RootedPath path) => inner.Stat(path);

        public RootedPath Realpath(RootedPath path) => inner.Realpath(path);

        // Go panics in these, too: a language service never writes.
        public Exception? WriteFile(RootedFilePath path, string data) => throw new NotSupportedException();

        public Exception? AppendFile(RootedFilePath path, string data) => throw new NotSupportedException();

        public Exception? Remove(RootedPath path) => throw new NotSupportedException();

        public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => throw new NotSupportedException();
    }
}
