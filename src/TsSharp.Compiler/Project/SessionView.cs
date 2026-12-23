// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (how the server uses the session)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.Projects;

/// <summary>
/// The session of one request. As in Go, only the projects of the file that the request is about are frozen: a search
/// that loads others gets them with what the client has changed since.
/// </summary>
public sealed class SessionView : ILanguageServiceSession
{
    private readonly Session session;

    /// <summary>The request has a reference to it.</summary>
    private readonly Snapshot snapshot;

    /// <summary>Snapshots with projects that the first one does not have. The request has a reference to each.</summary>
    private List<(DocumentUri uri, Snapshot snapshot)>? _others;
    private readonly Lock _lock = new();
    private bool _hasUsedChecker;
    private int _isDisposed;

    /// <summary>The state after all changes so far, with the projects of the file up to date.</summary>
    /// <param name="uri">The file that the request is about, or null if it does not say so before it is handled.</param>
    public SessionView(Session session, DocumentUri? uri)
    {
        this.session = session;
        snapshot = uri is { } document ? session.AcquireSnapshotForDocument(Background, document) : session.AcquireUpdatedSnapshot(Background);
    }

    /// <summary>For what goes on when the client no longer wants the answer.</summary>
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
}
