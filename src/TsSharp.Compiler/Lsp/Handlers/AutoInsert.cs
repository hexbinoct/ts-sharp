// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handleVSOnAutoInsert)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Lsp.LsProto;

namespace TsSharp.Lsp;

public sealed partial class RequestHandlers
{
    partial void RegisterAutoInsert() =>
        Document(Methods.TextDocumentVSOnAutoInsertInfo, static (ls, ctx, @params) => ls.ProvideOnAutoInsert(ctx, @params));
}
