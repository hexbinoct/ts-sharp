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
/// The session as one request sees it: frozen at the place of the request among the client's messages. May be used by
/// several threads; a <see cref="LanguageService"/> may not. Its methods run on the thread of the request, which has a large
/// stack and may block: they may load projects that the snapshot does not have. The request disposes it, perhaps after the
/// session has been closed.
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
