// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handlers of references and implementations, registerMultiProjectReferenceRequestHandler)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.Lsp.LsProto;

namespace TsSharp.Lsp;

public sealed partial class RequestHandlers
{
    partial void RegisterReferences()
    {
        MultiProject(Methods.TextDocumentReferencesInfo, static (ls, ctx, @params, orchestrator) => ls.ProvideReferences(ctx, @params, orchestrator));
        MultiProject(Methods.TextDocumentVSReferencesInfo, static (ls, ctx, @params, orchestrator) => ls.ProvideVSReferences(ctx, @params, orchestrator));
        MultiProject(Methods.TextDocumentImplementationInfo, static (ls, ctx, @params, orchestrator) => ls.ProvideImplementations(ctx, @params, orchestrator));
    }

    /// <summary>Go: <c>registerMultiProjectReferenceRequestHandler</c>: for requests that search all projects that may use a symbol.</summary>
    private void MultiProject<TParams, TResult>(
        RequestInfo<TParams, TResult> info,
        Func<LanguageService, Context, TParams, CrossProjectOrchestrator, (TResult result, Exception? err)> handler)
        where TParams : ILspValue<TParams>, HasTextDocumentPosition where TResult : ILspValue<TResult> =>
        Request(info, (session, ctx, @params) =>
        {
            // !!! sheetal: multiple projects that contain the file through symlinks
            (LanguageService defaultLs, CrossProjectOrchestrator orchestrator) = session.GetLanguageServiceAndCrossProjectOrchestrator(@params.TextDocumentURI());
            return handler(defaultLs, ctx, @params, orchestrator);
        });
}
