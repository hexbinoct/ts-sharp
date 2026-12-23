// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.Lsp;

/// <summary>
/// What the server needs from a session: it takes the client's changes, and gives a view of its state for each request.
/// <see cref="SingleProjectSession"/> has one project at a time; the project system (Go: <c>project.Session</c>) will take
/// its place. The caller makes one call at a time, in the order of the client's messages; no call may take the time of a
/// whole request, except that <see cref="GetSnapshot"/> brings the program up to date.
/// </summary>
public interface IServerSession : IDisposable
{
    void DidOpen(DidOpenTextDocumentParams @params);

    void DidChange(DidChangeTextDocumentParams @params);

    void DidClose(DidCloseTextDocumentParams @params);

    void DidChangeWatchedFiles(DidChangeWatchedFilesParams @params);

    void Configure(UserPreferences preferences);

    /// <summary>For files without a tsconfig. Go: <c>DidChangeCompilerOptionsForInferredProjects</c>.</summary>
    void SetInferredOptions(CompilerOptions options);

    /// <summary>
    /// The state after all changes so far. Later changes do not affect it, so the request can use it on any thread while
    /// the session goes on.
    /// </summary>
    /// <param name="uri">The file that the request is about, or null if it does not say so before it is handled.</param>
    ILanguageServiceSession GetSnapshot(DocumentUri? uri);
}

/// <summary>
/// The session as one request sees it: frozen at the place of the request among the client's messages. May be used by
/// several threads; a <see cref="LanguageService"/> may not.
/// </summary>
public interface ILanguageServiceSession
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
public sealed class NoProjectException(DocumentUri uri) : Exception("no project found for URI " + uri);
