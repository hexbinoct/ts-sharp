// The parts of tsc/internal/project of TypeScript v7.1.2 that one project at a time needs: snapshot.go.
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
using TsSharp.SourceMap;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsMatch;
using Program = TsSharp.Compiling.Program;
using WorkspaceFolder = TsSharp.LanguageServices.WorkspaceFolder;

namespace TsSharp.Lsp;

public sealed partial class SingleProjectSession
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SourceFile, LSPLineMap> s_lineMaps = [];

    private static LSPLineMap GetLineMap(OverlayFS fs, Program? program, RootedFilePath fileName)
    {
        if (fs.Overlays.TryGetValue(fs.CaseSensitivity().PathKey(fileName.AsPath()), out Overlay? overlay)) return overlay.LineMap;
        return program?.GetSourceFile(fileName) is { } file
            ? s_lineMaps.GetValue(file, static file => LsConvUtil.ComputeLSPLineStarts(file.OriginalText()))
            : LsConvUtil.ComputeLSPLineStarts(fs.ReadFile(fileName).contents);
    }

    /// <summary>What one request sees. Go: <c>project.Snapshot</c>.</summary>
    private sealed class Snapshot : ILanguageServiceSession
    {
        internal readonly OverlayFS FS;
        internal readonly UserPreferences Preferences;
        internal readonly Registry? BaseRegistry;
        internal readonly long BaseRegistrySequence;
        internal readonly RegistryChanges RegistryChanges;

        /// <summary>The number of the last change that this snapshot has.</summary>
        internal readonly long Sequence;

        private readonly SingleProjectSession _session;
        private readonly Configs _configs;

        /// <summary>The project of the session. Null only if no file is open.</summary>
        private readonly LoadedProject? _project;

        /// <summary>Projects of other files that this request asked for. The session does not keep them.</summary>
        private Dictionary<PathKey, LoadedProject>? _others;
        private readonly Lock _othersLock = new();

        internal Snapshot(
            SingleProjectSession session, OverlayFS fs, Configs configs, LoadedProject? project, UserPreferences preferences,
            Registry? registry, long registrySequence, RegistryChanges registryChanges, long sequence)
        {
            _session = session;
            FS = fs;
            _configs = configs;
            _project = project;
            Preferences = preferences;
            BaseRegistry = registry;
            BaseRegistrySequence = registrySequence;
            RegistryChanges = registryChanges;
            Sequence = sequence;
        }

        /// <summary>Nothing is counted here: the garbage collector is enough for one project.</summary>
        public void Dispose()
        {
        }

        internal PathKey KeyOf(RootedFilePath fileName) => FS.CaseSensitivity().PathKey(fileName.AsPath());

        private LoadedProject GetProject(DocumentUri uri)
        {
            RootedFilePath fileName = uri.FileName();
            PathKey key = KeyOf(fileName);
            if (_project?.Program.GetSourceFileByPath(key) is not null) return _project;
            lock (_othersLock)
            {
                if (_others is not null && _others.TryGetValue(key, out LoadedProject? project)) return project;
                (project, RootedFilePath? config) = _session.FindProject(FS, _configs, fileName, _project);
                project ??= _session.Load(FS, _configs, config, config is null ? _session.InferredRoots(FS, _configs, [fileName]) : [], _project, null);
                if (project.Program.GetSourceFileByPath(key) is null) throw new NoProjectException(uri);
                (_others ??= []).Add(key, project);
                return project;
            }
        }

        private LanguageService NewLanguageService(LoadedProject project, DocumentUri? uri, Registry? registry = null) =>
            new(project.Id, project.Program, new Host(this, project, registry), uri?.FileName().AsString() ?? "");

        public LanguageService GetLanguageService(DocumentUri uri) => NewLanguageService(GetProject(uri), uri);

        public LanguageService GetLanguageServiceWithAutoImports(Context ctx, DocumentUri uri)
        {
            LoadedProject project = GetProject(uri);
            return NewLanguageService(project, uri, _session.UpdateRegistry(ctx, this, project, uri));
        }

        public (Program[] programs, Converters converters, UserPreferences preferences) GetPrograms(TextDocumentIdentifier? currentDocument)
        {
            LoadedProject? project = currentDocument is { } document && Preferences.WorkspaceSymbolsScope == WorkspaceSymbolsScope.CurrentProject
                ? GetProject(document.Uri)
                : _project;
            Program? program = project?.Program;
            return (program is null ? [] : [program], new Converters(_session._positionEncoding, fileName => GetLineMap(FS, program, fileName)), Preferences);
        }

        public (LanguageService defaultLs, CrossProjectOrchestrator orchestrator) GetLanguageServiceAndCrossProjectOrchestrator(DocumentUri uri)
        {
            LoadedProject project = GetProject(uri);
            return (NewLanguageService(project, uri), new SingleProject(this, project));
        }

        public LanguageService[] GetLanguageServicesForDocumentsLoadingProjectTree(DocumentUri[] uris) =>
            _project is null ? [] : [NewLanguageService(_project, uris.Length > 0 ? uris[0] : null)];

        /// <summary>What a language service asks for.</summary>
        private sealed class Host : LanguageServices.Host
        {
            private readonly Snapshot _snapshot;
            private readonly LoadedProject _project;
            private readonly Converters _converters;
            private Registry? _registry;

            /// <param name="registry">Null for one that is made when it is asked for, and does not have the exports of all packages.</param>
            internal Host(Snapshot snapshot, LoadedProject project, Registry? registry)
            {
                _snapshot = snapshot;
                _project = project;
                _registry = registry;
                _converters = new Converters(snapshot._session._positionEncoding, fileName => GetLineMap(_snapshot.FS, _project.Program, fileName));
            }

            public CaseSensitivity CaseSensitivity() => _snapshot.FS.CaseSensitivity();

            public (string contents, bool ok) ReadFile(RootedFilePath path) => _snapshot.FS.ReadFile(path);

            public Converters Converters() => _converters;

            public UserPreferences GetPreferences(string activeFile) => _snapshot.Preferences;

            public WorkspaceFolder[] GetWorkspaceFolders() => _snapshot._session.WorkspaceFolders;

            public ECMALineInfo? GetECMALineInfo(RootedFilePath fileName)
            {
                (string text, bool ok) = _snapshot.FS.ReadFile(fileName);
                return ok ? SourceMapUtil.CreateECMALineInfo(text, CoreUtil.ComputeECMALineStarts(text)) : null;
            }

            public Registry? AutoImportRegistry() => _registry ??= _snapshot._session.UpdateRegistry(Context.Background, _snapshot, _project, null);

            public RootedFilePath[] ReadDirectory(RootedDirectoryPath path, string[]? extensions, string[]? excludes, string[]? includes, int depth) =>
                VfsMatchUtil.ReadDirectory<string>(_snapshot.FS, path, extensions, excludes, includes, depth);

            public string[] GetDirectories(RootedDirectoryPath path) => _snapshot.FS.GetAccessibleEntries(path).Directories;

            public bool DirectoryExists(RootedDirectoryPath path) => _snapshot.FS.DirectoryExists(path);

            public bool FileExists(RootedFilePath path) => _snapshot.FS.FileExists(path);
        }

        private sealed class SingleProject(Snapshot snapshot, LoadedProject project) : LanguageServices.Project, CrossProjectOrchestrator
        {
            public string Id() => project.Id.String();

            public Program GetProgram() => project.Program;

            public bool HasFile(RootedFilePath fileName) => project.Program.GetSourceFile(fileName) is not null;

            public LanguageServices.Project GetDefaultProject() => this;

            public LanguageServices.Project[] GetAllProjectsForInitialRequest() => [this];

            public LanguageService? GetLanguageServiceForProjectWithFile(Context ctx, LanguageServices.Project _, DocumentUri uri) =>
                HasFile(uri.FileName()) ? snapshot.NewLanguageService(project, uri) : null;

            public (LanguageServices.Project[] projects, Exception? err) GetProjectsForFile(Context ctx, DocumentUri uri) => ([this], null);

            public IEnumerable<LanguageServices.Project> GetProjectsLoadingProjectTree(Context ctx, IReadOnlySet<PathKey> requestedProjectTrees) => [this];
        }
    }
}
