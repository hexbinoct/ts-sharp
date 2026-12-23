// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handleDocumentSymbol, handleWorkspaceSymbol)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.LanguageServices;
using TsSharp.Lsp.LsProto;

namespace TsSharp.Lsp;

public sealed partial class RequestHandlers
{
    partial void RegisterSymbols()
    {
        Document(Methods.TextDocumentDocumentSymbolInfo, static (ls, ctx, @params) => ls.ProvideDocumentSymbols(ctx, @params.TextDocument.Uri));
        Request(Methods.WorkspaceSymbolInfo, static (session, ctx, @params) =>
        {
            var (programs, converters, preferences) = session.GetPrograms(@params.TextDocument);
            return LanguageServiceUtil.ProvideWorkspaceSymbols(ctx, programs, converters, preferences, @params.Query);
        });
    }
}
