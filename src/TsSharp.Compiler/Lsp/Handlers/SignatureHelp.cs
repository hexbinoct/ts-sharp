// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handleSignatureHelp)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Lsp.LsProto;

namespace TsSharp.Lsp;

public sealed partial class RequestHandlers
{
    partial void RegisterSignatureHelp() =>
        Document(Methods.TextDocumentSignatureHelpInfo, static (ls, ctx, @params) =>
            ls.ProvideSignatureHelp(ctx, @params.TextDocument.Uri, @params.Position, @params.Context));
}
