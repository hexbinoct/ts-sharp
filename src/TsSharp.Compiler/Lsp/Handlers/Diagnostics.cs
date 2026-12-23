// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handleDocumentDiagnostic)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Core;
using TsSharp.Lsp.LsProto;

namespace TsSharp.Lsp;

public sealed partial class RequestHandlers
{
    partial void RegisterDiagnostics() =>
        Document(Methods.TextDocumentDiagnosticInfo, static (ls, ctx, @params) =>
            ls.ProvideDiagnostics(CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Diagnostics), @params.TextDocument.Uri));
}
