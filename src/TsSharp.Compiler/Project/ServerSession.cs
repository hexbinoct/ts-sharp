// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (how the server uses the session)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Bundled;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Localization;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects.Ata;
using TsSharp.TsPath;
using Message = TsSharp.DiagnosticMessages.Message;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.Projects;

/// <summary>What a session gets from the program that it runs in, and not from the client. All of it is optional.</summary>
public sealed class SessionHost
{
    public RootedDirectoryPath TypingsLocation { get; init; }

    public NpmExecutor? NpmExecutor { get; init; }

    public Spawner? Spawner { get; init; }

    public ContentMapping.Logger? ContentMapperLogger { get; init; }

    /// <summary>To share parsed files with other sessions.</summary>
    public ParseCache? ParseCache { get; init; }

    public Action? ReleaseMemory { get; init; }
}

/// <summary>The project system, as the server sees it.</summary>
public sealed class ServerSession : IServerSession
{
    private readonly ISessionClient _client;
    private readonly CompilerOptions? _inferredOptions;
    private bool _isConfigured;

    public ServerSession(Lsp.SessionInit init, SessionHost? host = null)
    {
        host ??= new SessionHost();
        _client = init.Client;
        _inferredOptions = init.InferredOptions;
        Session = new Session(new SessionInit
        {
            BackgroundCtx = init.Background,
            Options = new SessionOptions
            {
                CurrentDirectory = init.CurrentDirectory,
                DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                TypingsLocation = host.TypingsLocation,
                PositionEncoding = init.PositionEncoding,
                WatchEnabled = init.Client.CanWatchFiles,
                LoggingEnabled = true,
                TelemetryEnabled = init.Client.IsTelemetryEnabled,
                DebounceDelay = TimeSpan.FromMilliseconds(500),
                ClientDebouncesRefresh = true,
                PushDiagnosticsEnabled = init.PushesDiagnostics,
                RunExternalCode = init.RunExternalCode,
                InitialWorkspaceRoots = init.WorkspaceRoots,
                InitialWorkspaceFolders = init.WorkspaceFolders,
            },
            FS = init.FS,
            Client = new ServerClient(init.Client),
            Logger = init.Logger,
            NpmExecutor = host.NpmExecutor,
            Spawner = host.Spawner,
            ContentMapperLogger = host.ContentMapperLogger,
            ParseCache = host.ParseCache,
            ReleaseMemory = host.ReleaseMemory,
        });
    }

    public Session Session { get; }

    /// <summary>For what the client did not ask for, or what goes on when it no longer wants the answer.</summary>
    private Context Background => Session.backgroundContext();

    public void DidOpen(DidOpenTextDocumentParams @params) =>
        Session.DidOpenFile(Background, @params.TextDocument.Uri, @params.TextDocument.Version, @params.TextDocument.Text, @params.TextDocument.LanguageId);

    public void DidChange(DidChangeTextDocumentParams @params) =>
        Session.DidChangeFile(@params.TextDocument.Uri, @params.TextDocument.Version, @params.ContentChanges);

    public void DidSave(DidSaveTextDocumentParams @params) => Session.DidSaveFile(@params.TextDocument.Uri);

    public void DidClose(DidCloseTextDocumentParams @params) => Session.DidCloseFile(@params.TextDocument.Uri);

    public void DidChangeWatchedFiles(DidChangeWatchedFilesParams @params) => Session.DidChangeWatchedFiles(@params.Changes);

    public void Configure(UserPreferences preferences)
    {
        Session.Configure(preferences);
        if (_isConfigured) return;
        _isConfigured = true;
        if (_inferredOptions is not null) SetInferredOptions(_inferredOptions);
        Session.StartPerformanceTelemetry();
    }

    public void SetInferredOptions(CompilerOptions options) => Session.DidChangeCompilerOptionsForInferredProjects(Background, options);

    public void SetContentMapperContributions(ContentMapperContributions contributions, DocumentUri[] openDocuments) =>
        Session.SetContentMapperContributions(Background, contributions, openDocuments);

    public ILanguageServiceSession GetSnapshot(DocumentUri? uri) =>
        new RequestView(Session, uri is { } document ? Session.AcquireSnapshotForDocument(Background, document) : Session.AcquireUpdatedSnapshot(Background));

    public void Dispose() => Session.Close();

    /// <summary>
    /// The session of one request. As in Go, only the projects of the file that the request is about are frozen: a search
    /// that loads others gets them with what the client has changed since.
    /// </summary>
    private sealed class RequestView(Session session, Snapshot snapshot) : ILanguageServiceSession
    {
        /// <summary>Snapshots with projects that the first one does not have. The request has a reference to each.</summary>
        private List<(DocumentUri uri, Snapshot snapshot)>? _others;
        private readonly Lock _lock = new();
        private bool _hasUsedChecker;
        private int _isDisposed;

        private Context Background => session.backgroundContext();

        private Snapshot SnapshotFor(DocumentUri uri)
        {
            if (snapshot.GetDefaultProject(uri) is { dirty: false, Program: not null }) return snapshot;
            lock (_lock)
            {
                foreach ((DocumentUri other, Snapshot loaded) in _others ?? [])
                {
                    if (other == uri) return loaded;
                }
            }
            // Not under the lock: this can take long. If two threads do it, that is only slower.
            Snapshot acquired = session.AcquireSnapshotForDocument(Background, uri);
            lock (_lock) (_others ??= []).Add((uri, acquired));
            return acquired;
        }

        public LanguageService GetLanguageService(DocumentUri uri)
        {
            _hasUsedChecker = true;
            return Session.LanguageServiceOf(SnapshotFor(uri), uri).languageService;
        }

        public LanguageService GetLanguageServiceWithAutoImports(Context ctx, DocumentUri uri)
        {
            try
            {
                return session.GetLanguageServiceWithAutoImports(ctx, SnapshotFor(uri), uri);
            }
            catch (Exception) when (ctx.Err() is not null)
            {
                // The caller looks at that.
                return GetLanguageService(uri);
            }
        }

        public (Program[] programs, Converters converters, UserPreferences preferences) GetPrograms(TextDocumentIdentifier? currentDocument)
        {
            Snapshot source;
            Project[] projects;
            if (currentDocument is { } document && session.Config().WorkspaceSymbolsScope == WorkspaceSymbolsScope.CurrentProject)
            {
                source = SnapshotFor(document.Uri);
                projects = source.GetLanguageServiceProjectsContainingFile(document.Uri);
            }
            else
            {
                source = session.AcquireSnapshotLoadingProjectTree(Background, null);
                lock (_lock) (_others ??= []).Add((default, source));
                projects = source.ProjectCollection.LanguageServiceProjects();
            }
            // DIVERGENCE: a project without a program is left out; Go would fail on it.
            var programs = new List<Program>(projects.Length);
            foreach (Project project in projects)
            {
                if (project.Program is { } program) programs.Add(program);
            }
            return ([.. programs], source.Converters(), source.UserPreferences());
        }

        public (LanguageService defaultLs, CrossProjectOrchestrator orchestrator) GetLanguageServiceAndCrossProjectOrchestrator(DocumentUri uri)
        {
            Snapshot source = SnapshotFor(uri);
            (Project defaultProject, LanguageService defaultLs) = Session.LanguageServiceOf(source, uri);
            return (defaultLs, new Orchestrator(session, defaultProject, source.GetLanguageServiceProjectsContainingFile(uri)));
        }

        public LanguageService[] GetLanguageServicesForDocumentsLoadingProjectTree(DocumentUri[] uris) =>
            session.GetLanguageServicesForDocumentsLoadingProjectTree(Background, uris);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _isDisposed, 1) != 0) return;
            // After any language service request, check if new global diagnostics were
            // discovered during checking and push updated tsconfig diagnostics if so.
            if (_hasUsedChecker) session.EnqueuePublishGlobalDiagnostics();
            foreach ((_, Snapshot other) in _others ?? []) other.Deref();
            snapshot.Deref();
        }
    }

    /// <summary>Go: <c>crossProjectOrchestrator</c>.</summary>
    private sealed class Orchestrator(Session session, Project defaultProject, Project[] allProjects) : CrossProjectOrchestrator
    {
        public LanguageServices.Project GetDefaultProject() => defaultProject;

        public LanguageServices.Project[] GetAllProjectsForInitialRequest() => allProjects;

        public LanguageService? GetLanguageServiceForProjectWithFile(Context ctx, LanguageServices.Project project, DocumentUri uri) =>
            session.GetLanguageServiceForProjectWithFile(ctx, ((Project)project).ID(), uri);

        public (LanguageServices.Project[] projects, Exception? err) GetProjectsForFile(Context ctx, DocumentUri uri) => (session.GetProjectsForFile(ctx, uri), null);

        public IEnumerable<LanguageServices.Project> GetProjectsLoadingProjectTree(Context ctx, IReadOnlySet<PathKey> requestedProjectTrees)
        {
            Snapshot snapshot = session.AcquireSnapshotLoadingProjectTree(ctx, requestedProjectTrees);
            try
            {
                foreach (Project project in snapshot.ProjectCollection.LanguageServiceProjects()) yield return project;
            }
            finally
            {
                snapshot.Deref();
            }
        }
    }

    /// <summary>What the server does itself when it hears of a change is not done again: see <see cref="ISessionClient"/>.</summary>
    private sealed class ServerClient(ISessionClient client) : Client
    {
        public Exception? WatchFiles(Context ctx, WatcherID id, FileSystemWatcher[] watchers) => client.WatchFiles(ctx, id.ToString(), watchers);

        public Exception? UnwatchFiles(Context ctx, WatcherID id) => client.UnwatchFiles(ctx, id.ToString());

        public Exception? RegisterContentMapperSelectors(Context ctx, ContentMapperSelector[] selectors) => client.RegisterContentMapperSelectors(ctx, selectors);

        public Exception? RefreshDiagnostics(Context ctx)
        {
            client.RefreshDiagnostics();
            return null;
        }

        public Exception? PublishDiagnostics(Context ctx, PublishDiagnosticsParams @params)
        {
            client.PublishDiagnostics(@params);
            return null;
        }

        public Exception? RefreshInlayHints(Context ctx) => null;

        public Exception? RefreshCodeLens(Context ctx) => null;

        public void ProgressStart(Message message, params object[] args) => client.ProgressStart(message, args);

        public void ProgressFinish(Message message, params object[] args) => client.ProgressFinish(message, args);

        public Exception? SendTelemetry(Context ctx, TelemetryEvent telemetry)
        {
            client.SendTelemetry(telemetry);
            return null;
        }

        public bool IsActive() => client.IsActive;

        public void SetLocale(string locale)
        {
        }

        public Locale GetLocale() => client.Locale;
    }
}
