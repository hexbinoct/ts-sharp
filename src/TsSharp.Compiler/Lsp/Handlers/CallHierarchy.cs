// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handlers of call hierarchy)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.LanguageServices;
using TsSharp.Lsp.LsProto;

namespace TsSharp.Lsp;

public sealed partial class RequestHandlers
{
    partial void RegisterCallHierarchy()
    {
        Document(Methods.TextDocumentPrepareCallHierarchyInfo, static (ls, ctx, @params) =>
            ls.ProvidePrepareCallHierarchy(ctx, @params.TextDocument.Uri, @params.Position));
        Request(Methods.CallHierarchyIncomingCallsInfo, static (session, ctx, @params) =>
        {
            (LanguageService defaultLs, CrossProjectOrchestrator orchestrator) = session.GetLanguageServiceAndCrossProjectOrchestrator(@params.Item.Uri);
            return defaultLs.ProvideCallHierarchyIncomingCalls(ctx, @params.Item, orchestrator);
        });
        Request(Methods.CallHierarchyOutgoingCallsInfo, static (session, ctx, @params) =>
            session.GetLanguageService(@params.Item.Uri).ProvideCallHierarchyOutgoingCalls(ctx, @params.Item));
    }
}
