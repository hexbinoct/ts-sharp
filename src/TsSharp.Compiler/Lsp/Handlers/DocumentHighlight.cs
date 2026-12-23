// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handlers of document highlights)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Lsp.LsProto;

namespace TsSharp.Lsp;

public sealed partial class RequestHandlers
{
    partial void RegisterDocumentHighlight()
    {
        Document(Methods.TextDocumentDocumentHighlightInfo, static (ls, ctx, @params) =>
            ls.ProvideDocumentHighlights(ctx, @params.TextDocument.Uri, @params.Position));
        Document(Methods.CustomTextDocumentMultiDocumentHighlightInfo, static (ls, ctx, @params) =>
            ls.ProvideMultiDocumentHighlights(ctx, @params.TextDocument.Uri, @params.Position, @params.FilesToSearch));
    }
}
