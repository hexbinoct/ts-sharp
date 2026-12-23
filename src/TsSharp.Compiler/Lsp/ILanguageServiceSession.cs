// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;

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

    /// <summary>The language service of the project of the file, with all changes so far. Use it for one request.</summary>
    LanguageService GetLanguageService(DocumentUri uri);

    /// <summary>The same, after it has read the exports that the file could import. Go: <c>CloneSnapshotWithAutoImports</c>.</summary>
    LanguageService GetLanguageServiceWithAutoImports(Context ctx, DocumentUri uri);
}
