// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handleInlayHint)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Lsp.LsProto;

namespace TsSharp.Lsp;

public sealed partial class RequestHandlers
{
    partial void RegisterInlayHints() =>
        Document(Methods.TextDocumentInlayHintInfo, static (ls, ctx, @params) => ls.ProvideInlayHint(ctx, @params));
}
