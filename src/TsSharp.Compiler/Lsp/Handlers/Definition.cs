// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handleDefinition, handleTypeDefinition,
// handleSourceDefinition)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Lsp.LsProto;

namespace TsSharp.Lsp;

public sealed partial class RequestHandlers
{
    partial void RegisterDefinition()
    {
        Document(Methods.TextDocumentDefinitionInfo, static (ls, ctx, @params) =>
            ls.ProvideDefinition(ctx, @params.TextDocument.Uri, @params.Position));
        Document(Methods.TextDocumentTypeDefinitionInfo, static (ls, ctx, @params) =>
            ls.ProvideTypeDefinition(ctx, @params.TextDocument.Uri, @params.Position));
    }

    partial void RegisterSourceDefinition() =>
        Document(Methods.CustomTextDocumentSourceDefinitionInfo, static (ls, ctx, @params) =>
            ls.ProvideSourceDefinition(ctx, @params.TextDocument.Uri, @params.Position));
}
