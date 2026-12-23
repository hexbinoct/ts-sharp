// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handleDocumentFormat, handleDocumentRangeFormat,
// handleDocumentOnTypeFormat)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Lsp.LsProto;

namespace TsSharp.Lsp;

public sealed partial class RequestHandlers
{
    partial void RegisterFormatting()
    {
        Document(Methods.TextDocumentFormattingInfo, static (ls, ctx, @params) =>
            ls.ProvideFormatDocument(ctx, @params.TextDocument.Uri, @params.Options));
        Document(Methods.TextDocumentRangeFormattingInfo, static (ls, ctx, @params) =>
            ls.ProvideFormatDocumentRange(ctx, @params.TextDocument.Uri, @params.Options, @params.Range));
        Document(Methods.TextDocumentOnTypeFormattingInfo, static (ls, ctx, @params) =>
            ls.ProvideFormatDocumentOnType(ctx, @params.TextDocument.Uri, @params.Options, @params.Position, @params.Ch));
    }
}
