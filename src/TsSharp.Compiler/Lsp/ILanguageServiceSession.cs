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
/// What request handlers need from a session. <see cref="SingleProjectSession"/> has one project without a tsconfig;
/// the project system (Go: <c>project.Session</c>) will take its place.
/// The caller sends one call at a time, in the order of the client's messages.
/// </summary>
public interface ILanguageServiceSession : IDisposable
{
    void DidOpen(DidOpenTextDocumentParams @params);

    void DidChange(DidChangeTextDocumentParams @params);

    void DidClose(DidCloseTextDocumentParams @params);

    void DidChangeWatchedFiles(DidChangeWatchedFilesParams @params);

    void Configure(UserPreferences preferences);

    /// <summary>
    /// The language service of the project of the file, with all changes so far. Use it for one request.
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
    /// and what gives that request the other projects. Both are for one request, and for the state of the session at this call.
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
