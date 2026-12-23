// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Projects.Logging;
using TsSharp.TsPath;
using TsSharp.Vfs;
using DiagnosticMessage = TsSharp.DiagnosticMessages.Message;
using Program = TsSharp.Compiling.Program;
using WorkspaceFolder = TsSharp.LanguageServices.WorkspaceFolder;

namespace TsSharp.Lsp;

/// <summary>What a session is made from. Go: <c>project.SessionInit</c> and <c>SessionOptions</c>.</summary>
public sealed class SessionInit
{
    public required RootedDirectoryPath CurrentDirectory { get; init; }

    public required IFS FS { get; init; }

    public required PositionEncodingKind PositionEncoding { get; init; }

    /// <summary>The folders that the client opened. Go: <c>InitialWorkspaceFolders</c>.</summary>
    public required WorkspaceFolder[] WorkspaceFolders { get; init; }

    /// <summary>The same as directories, only those on the disk. Go: <c>InitialWorkspaceRoots</c>.</summary>
    public required RootedDirectoryPath[] WorkspaceRoots { get; init; }

    /// <summary>For files without a tsconfig; null for the defaults. See <see cref="IServerSession.SetInferredOptions"/>.</summary>
    public CompilerOptions? InferredOptions { get; init; }

    /// <summary>Whether content mappers may run their processes.</summary>
    public bool RunExternalCode { get; init; }

    /// <summary>Whether the client takes the errors of config files. Go: <c>PushDiagnosticsEnabled</c>.</summary>
    public bool PushesDiagnostics { get; init; }

    public required ISessionClient Client { get; init; }

    public required Logger Logger { get; init; }

    /// <summary>Canceled when the server ends.</summary>
    public required Context Background { get; init; }
}

/// <summary>
/// What a session needs from the server. Go: <c>project.Client</c>. All of it may be called from any thread.
///
/// What the server does itself: it debounces the refresh of diagnostics, and asks for one after changes on disk or of
/// preferences; it sets the locale, and refreshes inlay hints and code lenses, when preferences change.
/// </summary>
public interface ISessionClient
{
    /// <summary>
    /// Runs work of the session that is not part of a request, on a thread with a large stack that may block and that is not
    /// taken from the thread pool. Everything that waits for a lock, a program, a checker or the client must run on such a
    /// thread, or on that of a request; a timer of the session should only call this. Exceptions are logged.
    /// The work must watch <see cref="SessionInit.Background"/>.
    /// </summary>
    void Run(Action work);

    /// <summary>Whether <see cref="WatchFiles"/> does anything. Go: <c>SessionOptions.WatchEnabled</c>.</summary>
    bool CanWatchFiles { get; }

    /// <summary>
    /// Asks for <see cref="IServerSession.DidChangeWatchedFiles"/> when these files change. This waits for the answer of the
    /// client, which other messages of the client do not hold up.
    /// </summary>
    Exception? WatchFiles(Context ctx, string id, FileSystemWatcher[] watchers);

    Exception? UnwatchFiles(Context ctx, string id);

    /// <summary>Has the client ask for all diagnostics again, a moment after the last of these calls.</summary>
    void RefreshDiagnostics();

    void PublishDiagnostics(PublishDiagnosticsParams @params);

    /// <summary>
    /// Has the client send everything about the files of content mappers, too; replaces what the last call asked for. This waits
    /// for the client, as <see cref="WatchFiles"/> does.
    /// </summary>
    Exception? RegisterContentMapperSelectors(Context ctx, ContentMapperSelector[] selectors) => null;

    /// <summary>
    /// Shows what takes long, if it does. Each start needs a finish with the same arguments, and there may be several at a time.
    /// </summary>
    void ProgressStart(DiagnosticMessage message, params object[] args);

    void ProgressFinish(DiagnosticMessage message, params object[] args);

    /// <summary>False if the client has not asked for anything for a minute.</summary>
    bool IsActive { get; }

    /// <summary>The language of messages, for work that is not part of a request: that has it in its context.</summary>
    Locale Locale { get; }

    bool IsTelemetryEnabled { get; }

    void SendTelemetry(TelemetryEvent telemetry);
}

/// <summary>
/// What the server needs from a session: it takes the client's changes, and gives a view of its state for each request.
/// <see cref="ServerSession"/> is the project system (Go: <c>project.Session</c>); <see cref="SingleProjectSession"/> has one
/// project at a time. See <see cref="ServerOptions.NewSession"/>.
///
/// The server makes all these calls, and that of the constructor, on one thread, in the order of the client's messages. Until
/// a call returns, nothing else is handled; only cancellations and answers of the client get through. So none may take long,
/// except that <see cref="GetSnapshot"/> brings programs up to date. An exception in the methods for changes ends the server,
/// because the session and the editor would no longer have the same text; one in <see cref="GetSnapshot"/> fails the request.
/// </summary>
public interface IServerSession : IDisposable
{
    void DidOpen(DidOpenTextDocumentParams @params);

    void DidChange(DidChangeTextDocumentParams @params);

    void DidClose(DidCloseTextDocumentParams @params);

    void DidChangeWatchedFiles(DidChangeWatchedFilesParams @params);

    /// <summary>Called once before any of the other methods, and then for each change. The locale of the client is already the new one.</summary>
    void Configure(UserPreferences preferences);

    void DidSave(DidSaveTextDocumentParams @params)
    {
    }

    /// <summary>The content mappers that extensions of the editor bring along for files without a tsconfig.</summary>
    void SetContentMapperContributions(ContentMapperContributions contributions, DocumentUri[] openDocuments)
    {
    }

    /// <summary>For files without a tsconfig. Go: <c>DidChangeCompilerOptionsForInferredProjects</c>.</summary>
    void SetInferredOptions(CompilerOptions options);

    /// <summary>
    /// The state after all changes so far. Later changes do not affect it, so the request can use it on any thread while
    /// the session goes on. The request disposes it, perhaps after the session.
    /// </summary>
    /// <param name="uri">The file that the request is about, or null if it does not say so before it is handled.</param>
    ILanguageServiceSession GetSnapshot(DocumentUri? uri);
}

/// <summary>
/// The session as one request sees it: frozen at the place of the request among the client's messages. May be used by
/// several threads; a <see cref="LanguageService"/> may not. Its methods run on the thread of the request, which has a large
/// stack and may block: they may load projects that the snapshot does not have.
/// </summary>
public interface ILanguageServiceSession : IDisposable
{
    /// <summary>
    /// The language service of the project of the file. Use it for one request.
    /// Throws <see cref="NoProjectException"/> if no project has the file.
    /// </summary>
    LanguageService GetLanguageService(DocumentUri uri);

    /// <summary>The same, after it has read the exports that the file could import. Go: <c>CloneSnapshotWithAutoImports</c>.</summary>
    LanguageService GetLanguageServiceWithAutoImports(Context ctx, DocumentUri uri);

    /// <summary>
    /// The programs of all projects, for requests about the whole workspace. With <paramref name="currentDocument"/>, and
    /// if the preferences limit such requests to the current project: only of the projects that contain this document.
    /// </summary>
    (Program[] programs, Converters converters, UserPreferences preferences) GetPrograms(TextDocumentIdentifier? currentDocument);

    /// <summary>
    /// For a request that searches all projects that may use a symbol: the language service of the default project of the file,
    /// and what gives that request the other projects. Both are for one request.
    /// Go: <c>(*Server).getLanguageServiceAndCrossProjectOrchestrator</c>.
    /// </summary>
    (LanguageService defaultLs, CrossProjectOrchestrator orchestrator) GetLanguageServiceAndCrossProjectOrchestrator(DocumentUri uri);

    /// <summary>
    /// For the rename of files: a language service for every project of the session, after loading all projects that
    /// reference (directly or not) a project of the documents. A document can be a directory.
    /// Go: <c>(*Session).GetLanguageServicesForDocumentsLoadingProjectTree</c>.
    /// </summary>
    LanguageService[] GetLanguageServicesForDocumentsLoadingProjectTree(DocumentUri[] uris);
}

/// <summary>Go: the error "no project found for URI" of <c>(*Session).GetLanguageService</c>.</summary>
/// <param name="isUnknownScriptKind">Go: <c>ErrNoProjectForUnknownScriptKind</c>.</param>
public sealed class NoProjectException(DocumentUri uri, bool isUnknownScriptKind = false)
    : Exception((isUnknownScriptKind ? "no project for unknown script kind: " : "") + "no project found for URI " + uri)
{
    /// <summary>Whether the file is there, but only a content mapper could read it.</summary>
    public bool IsUnknownScriptKind { get; } = isUnknownScriptKind;
}
