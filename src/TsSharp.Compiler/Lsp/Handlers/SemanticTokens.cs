// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handleSemanticTokensFull, handleSemanticTokensRange)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Lsp.LsProto;

namespace TsSharp.Lsp;

public sealed partial class RequestHandlers
{
    partial void RegisterSemanticTokens()
    {
        Document(Methods.TextDocumentSemanticTokensFullInfo, static (ls, ctx, @params) => ls.ProvideSemanticTokens(ctx, @params.TextDocument.Uri));
        Document(Methods.TextDocumentSemanticTokensRangeInfo, static (ls, ctx, @params) => ls.ProvideSemanticTokensRange(ctx, @params.TextDocument.Uri, @params.Range));
    }
}
