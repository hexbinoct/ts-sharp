// The parts of tsc/internal/project of TypeScript v7.1.2 that one inferred project needs: overlayfs.go, checkerpool.go,
// compilerhost.go, project.go (NewInferredProject, CreateProgram), snapshot.go and snapshotfs.go (the update of auto-imports).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Parsing;
using TsSharp.Projects;
using TsSharp.SourceMap;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsMatch;
using DiagnosticMessage = TsSharp.DiagnosticMessages.Message;
using Program = TsSharp.Compiling.Program;
using WorkspaceFolder = TsSharp.LanguageServices.WorkspaceFolder;

namespace TsSharp.Lsp;

/// <summary>
/// A session with one project: all open files, and what they import. It has no tsconfig files, automatic type
/// acquisition or content mappers; a file that would need them throws <see cref="NotImplementedException"/>.
/// </summary>
public sealed class SingleProjectSession : ILanguageServiceSession, LanguageServices.Host
{
    /// <summary>Lib files are parsed once per process. Only the embedded ones: their text cannot change.</summary>
    private static readonly ConcurrentDictionary<(RootedFilePath, bool, bool), SourceFile> s_libFiles = new();

    private static readonly ProjectID s_projectID = new InferredProjectID();

    private readonly RootedDirectoryPath _currentDirectory;
    private readonly OverlayFS _fs;
    private readonly CompilerOptions _compilerOptions;
    private readonly Converters _converters;

    /// <summary>The files of the last program: an edit that changes the imports makes a new program from the same trees.</summary>
    private Dictionary<PathKey, ParsedFile> _parsedFiles = [];

    private UserPreferences _preferences = UserPreferences.Default;
    private Program? _program;

    /// <summary>The only file that changed since <see cref="_program"/>, if it is not <see cref="_isStructureDirty"/>.</summary>
    private PathKey? _dirtyFile;
    private bool _isStructureDirty = true;

    /// <summary>Exports for auto-imports. A request that needs them asks for <see cref="GetLanguageServiceWithAutoImports"/>.</summary>
    private Registry? _registry;

    /// <summary>What <see cref="_registry"/> does not know yet.</summary>
    private RegistryChange _registryChange = new();
    private bool _isRegistryDirty = true;

    /// <summary>Files that are not open, but were asked for.</summary>
    private readonly Dictionary<PathKey, RootedFilePath> _closedRoots = [];

    /// <param name="compilerOptions">Null for the defaults of an inferred project.</param>
    public SingleProjectSession(RootedDirectoryPath currentDirectory, IFS fs, PositionEncodingKind positionEncoding, CompilerOptions? compilerOptions)
    {
        _currentDirectory = currentDirectory;
        _fs = new OverlayFS(fs);
        _converters = new Converters(positionEncoding, GetLineMap);
        _compilerOptions = compilerOptions ?? new CompilerOptions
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

    public void Dispose()
    {
    }

    // ---- changes -----------------------------------------------------------------------------------------------

    public void DidOpen(DidOpenTextDocumentParams @params)
    {
        TextDocumentItem document = @params.TextDocument;
        RootedFilePath fileName = document.Uri.FileName();
        ScriptKind kind = LsConvUtil.LanguageKindToScriptKind(document.LanguageId);
        // Go: convertOpenAndCloseToChanges
        if (!fileName.IsDynamic())
        {
            if (_program?.GetSourceFileByPath(KeyOf(fileName)) is not { } known) _registryChange.Created.Add(document.Uri);
            else if (known.OriginalText() != document.Text) _registryChange.Changed.Add(document.Uri);
        }
        _isRegistryDirty = true;
        _fs.Overlays[KeyOf(fileName)] = new Overlay(fileName, document.Text, kind == ScriptKind.Unknown ? CoreUtil.GetScriptKindFromFileName(fileName) : kind);
        _isStructureDirty = true;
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
            _fs.Overlays[key] = overlay = overlay with { Content = content, LineMap = LsConvUtil.ComputeLSPLineStarts(content) };
        }
        _registryChange.Changed.Add(@params.TextDocument.Uri);
        _isRegistryDirty = true;
        FileChanged(key);
    }

    public void DidClose(DidCloseTextDocumentParams @params)
    {
        DocumentUri uri = @params.TextDocument.Uri;
        if (_fs.Overlays.Remove(KeyOf(uri.FileName()), out Overlay? overlay) && !uri.FileName().IsDynamic())
        {
            (string text, bool ok) = _fs.ReadFile(uri.FileName());
            if (!ok) _registryChange.Deleted.Add(uri);
            else if (text != overlay.Content) _registryChange.Changed.Add(uri);
        }
        _isRegistryDirty = true;
        _isStructureDirty = true;
    }

    public void DidChangeWatchedFiles(DidChangeWatchedFilesParams @params)
    {
        foreach (FileEvent change in @params.Changes)
        {
            Set<DocumentUri> uris = change.Type switch
            {
                FileChangeType.Created => _registryChange.Created,
                FileChangeType.Deleted => _registryChange.Deleted,
                _ => _registryChange.Changed,
            };
            uris.Add(change.Uri);
        }
        _isRegistryDirty = true;
        _isStructureDirty = true;
    }

    public void Configure(UserPreferences preferences)
    {
        _registry ??= new Registry(_fs.CaseSensitivity(), _preferences);
        _registryChange.UserPreferences = _preferences = preferences;
        _isRegistryDirty = true;
    }

    private void FileChanged(PathKey key)
    {
        if (_dirtyFile is not null && _dirtyFile != key || _program?.GetSourceFileByPath(key) is null) _isStructureDirty = true;
        _dirtyFile = key;
    }

    private PathKey KeyOf(RootedFilePath fileName) => _fs.CaseSensitivity().PathKey(fileName.AsPath());

    // ---- what a language service asks for (Go: Snapshot) -------------------------------------------------------

    // The session itself is the snapshot: it changes only between requests.

    CaseSensitivity LanguageServices.Host.CaseSensitivity() => _fs.CaseSensitivity();

    (string contents, bool ok) LanguageServices.Host.ReadFile(RootedFilePath path) => _fs.ReadFile(path);

    Converters LanguageServices.Host.Converters() => _converters;

    UserPreferences LanguageServices.Host.GetPreferences(string activeFile) => _preferences;

    WorkspaceFolder[] LanguageServices.Host.GetWorkspaceFolders() => WorkspaceFolders;

    ECMALineInfo? LanguageServices.Host.GetECMALineInfo(RootedFilePath fileName)
    {
        (string text, bool ok) = _fs.ReadFile(fileName);
        return ok ? SourceMapUtil.CreateECMALineInfo(text, CoreUtil.ComputeECMALineStarts(text)) : null;
    }

    Registry? LanguageServices.Host.AutoImportRegistry() => _registry;

    RootedFilePath[] LanguageServices.Host.ReadDirectory(RootedDirectoryPath path, string[]? extensions, string[]? excludes, string[]? includes, int depth) =>
        VfsMatchUtil.ReadDirectory<string>(_fs, path, extensions, excludes, includes, depth);

    string[] LanguageServices.Host.GetDirectories(RootedDirectoryPath path) => _fs.GetAccessibleEntries(path).Directories;

    bool LanguageServices.Host.DirectoryExists(RootedDirectoryPath path) => _fs.DirectoryExists(path);

    bool LanguageServices.Host.FileExists(RootedFilePath path) => _fs.FileExists(path);

    // ---- the project -------------------------------------------------------------------------------------------

    public LanguageService GetLanguageService(DocumentUri uri)
    {
        Program program = GetProgramWithFile(uri);
        UpdateRegistry(Context.Background, null);
        return new LanguageService(s_projectID, program, this, uri.FileName().AsString());
    }

    public LanguageService GetLanguageServiceWithAutoImports(Context ctx, DocumentUri uri)
    {
        Program program = GetProgramWithFile(uri);
        UpdateRegistry(ctx, uri);
        return new LanguageService(s_projectID, program, this, uri.FileName().AsString());
    }

    /// <summary>Go: the end of <c>(*Snapshot).Clone</c>.</summary>
    /// <param name="requested">The file that will import something, or null to note only what is out of date.</param>
    private void UpdateRegistry(Context ctx, DocumentUri? requested)
    {
        if (requested is null && !_isRegistryDirty) return;
        RegistryChange change = _registryChange;
        if (requested is { } uri)
        {
            change.RequestedFileName = uri.FileName();
            change.RequestedFile = KeyOf(change.RequestedFileName);
        }
        foreach ((PathKey key, Overlay overlay) in _fs.Overlays) change.OpenFiles.Add(key, overlay.FileName());
        var host = new AutoImportRegistryCloneHost(_fs, _ => (s_projectID, _program!), id => s_projectID.Equals(id) ? _program! : null!);
        _registry ??= new Registry(_fs.CaseSensitivity(), _preferences);
        (_registry, _) = _registry.Clone(ctx, change, host, _currentDirectory, null);
        _registryChange = new RegistryChange();
        _isRegistryDirty = false;
    }

    private Program GetProgramWithFile(DocumentUri uri)
    {
        RootedFilePath fileName = uri.FileName();
        Program program = GetProgram();
        if (program.GetSourceFile(fileName) is null && _closedRoots.TryAdd(KeyOf(fileName), fileName))
        {
            _isStructureDirty = true;
            program = GetProgram();
        }
        if (program.GetSourceFile(fileName) is null) throw new NoProjectException(uri);
        return program;
    }

    public (Program[] programs, Converters converters, UserPreferences preferences) GetPrograms(TextDocumentIdentifier? currentDocument) =>
        ([GetProgram()], _converters, _preferences);

    public (LanguageService defaultLs, CrossProjectOrchestrator orchestrator) GetLanguageServiceAndCrossProjectOrchestrator(DocumentUri uri)
    {
        LanguageService defaultLs = GetLanguageService(uri);
        return (defaultLs, new SingleProject(this, defaultLs.GetProgram()));
    }

    public LanguageService[] GetLanguageServicesForDocumentsLoadingProjectTree(DocumentUri[] uris) =>
        [new LanguageService(s_projectID, GetProgram(), this, uris.Length > 0 ? uris[0].FileName().AsString() : "")];

    private Program GetProgram()
    {
        if (_program is not null && !_isStructureDirty && _dirtyFile is null) return _program;

        var host = new Host(this);
        Exception? err;
        Program? oldProgram = _program;
        bool isReused = false;
        if (_program is not null && !_isStructureDirty)
        {
            (_program, _, isReused, err) = _program.UpdateProgram(Context.Background, _dirtyFile!.Value, host, static program => new CheckerPool(program), null);
            // The files of the old program are still in use then.
            if (isReused) foreach ((PathKey key, ParsedFile file) in _parsedFiles) host.ParsedFiles.TryAdd(key, file);
        }
        else
        {
            ParsedCommandLine commandLine = TsOptionsUtil.NewParsedCommandLine(_compilerOptions, RootFiles(), null, _currentDirectory, _fs.CaseSensitivity());
            (_program, err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions
            {
                Host = host,
                Config = commandLine,
                UseSourceOfProjectReference = true,
                CreateCheckerPool = static program => new CheckerPool(program),
            });
        }
        if (err is not null) throw new InvalidOperationException("cannot create the program: " + err.Message, err);
        if (!isReused)
        {
            _registryChange.RebuiltPrograms.TryGetValue(s_projectID, out bool hasNewFiles);
            _registryChange.RebuiltPrograms[s_projectID] = hasNewFiles || oldProgram is null || !oldProgram.HasSameFileNames(_program!);
            _isRegistryDirty = true;
        }
        _program!.BindSourceFiles(); // Go: (*Project).CreateProgram. Some features read symbols without a checker.
        _parsedFiles = new Dictionary<PathKey, ParsedFile>(host.ParsedFiles);
        _isStructureDirty = false;
        _dirtyFile = null;
        return _program;
    }

    private RootedFilePath[] RootFiles()
    {
        var files = new List<RootedFilePath>();
        foreach ((PathKey key, Overlay overlay) in _fs.Overlays)
        {
            _closedRoots.Remove(key);
            files.Add(overlay.FileName());
        }
        files.AddRange(_closedRoots.Values);
        // Go: isSupportedInInferredProject. An open file without an extension is one, too.
        files.RemoveAll(file => !file.IsDynamic() && CoreUtil.GetScriptKindFromFileName(file) == ScriptKind.Unknown
            && !(_fs.Overlays.ContainsKey(KeyOf(file)) && file.AnyExtension([], CaseSensitivity.CaseSensitive) == ""));
        foreach (RootedFilePath file in files) ThrowIfConfigured(file);
        files.Sort(static (a, b) => a.Compare(b));
        return [.. files];
    }

    /// <summary>A file below a directory with a tsconfig.json or a jsconfig.json is in another project.</summary>
    private void ThrowIfConfigured(RootedFilePath file)
    {
        if (file.IsDynamic()) return;
        for (string directory = TsPathUtil.GetDirectoryPath(file.AsString()); ;)
        {
            foreach (string name in (ReadOnlySpan<string>)["tsconfig.json", "jsconfig.json"])
            {
                RootedFilePath config = TsPathUtil.RootedFilePathFromNormalized(TsPathUtil.CombinePaths(directory, name));
                if (_fs.FileExists(config)) throw new NotImplementedException($"port: project (the project of {config.AsString()})");
            }
            string parent = TsPathUtil.GetDirectoryPath(directory);
            if (parent == directory) return;
            directory = parent;
        }
    }

    private LSPLineMap GetLineMap(RootedFilePath fileName)
    {
        if (_fs.Overlays.TryGetValue(KeyOf(fileName), out Overlay? overlay)) return overlay.LineMap;
        // (Positions in a file of an earlier program are not asked for after a change.)
        return _program?.GetSourceFile(fileName) is { } file ? s_lineMaps.GetValue(file, static file => LsConvUtil.ComputeLSPLineStarts(file.OriginalText())) :
            LsConvUtil.ComputeLSPLineStarts(_fs.ReadFile(fileName).contents);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SourceFile, LSPLineMap> s_lineMaps = [];

    private sealed record InferredProjectID : ProjectID
    {
        public string String() => "/dev/null/inferred";
    }

    /// <summary>The project as the only answer to all questions of a request that searches several projects.</summary>
    private sealed class SingleProject(SingleProjectSession session, Program program) : LanguageServices.Project, CrossProjectOrchestrator
    {
        public string Id() => s_projectID.String();

        public Program GetProgram() => program;

        public bool HasFile(RootedFilePath fileName) => program.GetSourceFile(fileName) is not null;

        public LanguageServices.Project GetDefaultProject() => this;

        public LanguageServices.Project[] GetAllProjectsForInitialRequest() => [this];

        public LanguageService? GetLanguageServiceForProjectWithFile(Context ctx, LanguageServices.Project project, DocumentUri uri) =>
            HasFile(uri.FileName()) ? new LanguageService(s_projectID, program, session, uri.FileName().AsString()) : null;

        public (LanguageServices.Project[] projects, Exception? err) GetProjectsForFile(Context ctx, DocumentUri uri) => ([this], null);

        public IEnumerable<LanguageServices.Project> GetProjectsLoadingProjectTree(Context ctx, IReadOnlySet<PathKey> requestedProjectTrees) => [this];
    }

    private sealed record ParsedFile(SourceFileParseOptions Options, ScriptKind Kind, string Text, SourceFile File);

    /// <summary>Go: <c>project.compilerHost</c>.</summary>
    private sealed class Host(SingleProjectSession session) : CompilerHost
    {
        internal readonly ConcurrentDictionary<PathKey, ParsedFile> ParsedFiles = new();
        private readonly Dictionary<PathKey, ParsedFile> _oldFiles = session._parsedFiles;

        public IFS FS() => session._fs;

        public RootedDirectoryPath DefaultLibraryPath() => Bundled.BundledUtil.LibDirectoryPath();

        public void Trace(DiagnosticMessage msg, params object[] args)
        {
        }

        public SourceFile? GetSourceFile(SourceFileParseOptions opts)
        {
            string text;
            ScriptKind kind;
            if (session._fs.Overlays.TryGetValue(opts.PathKey, out Overlay? overlay))
            {
                (text, kind) = (overlay.Content, overlay.Kind);
            }
            else
            {
                (text, bool ok) = session._fs.ReadFile(opts.FileName);
                if (!ok) return null;
                kind = CoreUtil.GetScriptKindFromFileName(opts.FileName);
                if (Bundled.BundledUtil.IsBundled(opts.FileName.AsString()))
                {
                    ExternalModuleIndicatorOptions indicator = opts.ExternalModuleIndicatorOptions;
                    return s_libFiles.GetOrAdd((opts.FileName, indicator.JSX, indicator.Force), static (_, file) => ParserUtil.ParseSourceFile(file.opts, file.text, ScriptKind.TS), (opts, text));
                }
            }
            if (!_oldFiles.TryGetValue(opts.PathKey, out ParsedFile? parsed) || parsed.Kind != kind || !parsed.Options.Equals(opts) || parsed.Text != text)
            {
                parsed = new ParsedFile(opts, kind, text, ParserUtil.ParseSourceFile(opts, text, kind));
            }
            ParsedFiles[opts.PathKey] = parsed;
            return parsed.File;
        }

        public (SourceFiles files, Exception? err) GetContentMappedSourceFiles(SourceFileParseOptions parseOptions, Mapper mapper) =>
            throw new NotImplementedException("port: project/compilerhost.go:GetContentMappedSourceFiles");

        public ContentMapping.Project? ContentMapperProject() => null;

        public ParsedCommandLine? GetResolvedProjectReference(RootedFilePath fileName, PathKey path) =>
            throw new NotImplementedException("port: project/compilerhost.go:GetResolvedProjectReference");
    }

    /// <summary>
    /// Go: <c>project.checkerPool</c>, with one checker for diagnostics and one for the other requests: diagnostics must
    /// not depend on what hover and completions have asked for before.
    /// </summary>
    private sealed class CheckerPool(Program program) : Compiling.CheckerPool
    {
        private readonly Lock _diagnosticsLock = new();
        private readonly Lock _queryLock = new();
        private Checker? _diagnostics;
        private Checker? _query;

        public (Checker checker, Action done) GetChecker(Context ctx, SourceFile file) =>
            CoreUtil.GetCheckerLifetime(ctx) == CheckerLifetime.Diagnostics ? Acquire(_diagnosticsLock, ref _diagnostics) : Acquire(_queryLock, ref _query);

        private (Checker checker, Action done) Acquire(Lock guard, ref Checker? checker)
        {
            guard.Enter();
            // A canceled checker cannot be used again.
            if (checker is null || checker.WasCanceled()) (checker, _) = CheckerUtil.NewChecker(program, null);
            bool isReleased = false;
            return (checker, () =>
            {
                if (isReleased) return;
                isReleased = true;
                guard.Exit();
            });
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
    internal sealed class OverlayFS(IFS inner) : IFS
    {
        internal readonly Dictionary<PathKey, Overlay> Overlays = [];

        private Overlay? Find(RootedPath path) => Overlays.GetValueOrDefault(inner.CaseSensitivity().PathKey(path));

        public CaseSensitivity CaseSensitivity() => inner.CaseSensitivity();

        public bool FileExists(RootedFilePath path) => Find(path.AsPath()) is not null || inner.FileExists(path);

        public (string contents, bool ok) ReadFile(RootedFilePath path) => Find(path.AsPath()) is { } overlay ? (overlay.Content, true) : inner.ReadFile(path);

        public bool DirectoryExists(RootedDirectoryPath path) => inner.DirectoryExists(path);

        public Entries GetAccessibleEntries(RootedDirectoryPath path)
        {
            Entries entries = inner.GetAccessibleEntries(path);
            PathKey directory = inner.CaseSensitivity().PathKey(path.AsPath());
            foreach ((PathKey key, Overlay overlay) in Overlays)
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
