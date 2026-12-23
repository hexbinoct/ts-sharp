// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handlers of code lenses)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.Lsp.LsProto;

namespace TsSharp.Lsp;

public sealed partial class RequestHandlers
{
    private static readonly object s_showLocationsCommandKey = new();

    /// <summary>
    /// The command of the client that a code lens runs to show its locations; without it a code lens only has a title.
    /// For the context of all requests. Go: <c>s.initializationOptions.CodeLensShowLocationsCommandName</c>.
    /// </summary>
    public static Context WithCodeLensShowLocationsCommandName(Context ctx, string? commandName) => Context.WithValue(ctx, s_showLocationsCommandKey, commandName);

    partial void RegisterCodeLens()
    {
        Document(Methods.TextDocumentCodeLensInfo, static (ls, ctx, @params) => ls.ProvideCodeLenses(ctx, @params.TextDocument.Uri));
        Request(Methods.CodeLensResolveInfo, handleCodeLensResolve);
    }

    private static (CodeLens result, Exception? err) handleCodeLensResolve(ILanguageServiceSession session, Context ctx, CodeLens codeLens)
    {
        LanguageService defaultLs;
        CrossProjectOrchestrator orchestrator;
        try
        {
            (defaultLs, orchestrator) = session.GetLanguageServiceAndCrossProjectOrchestrator(codeLens.Data!.Uri);
        }
        catch (NoProjectException)
        {
            // This can happen if a codeLens/resolve request comes in after a program change.
            // While it's true that handlers should latch onto a specific snapshot
            // while processing requests, we just set `Data.Uri` based on
            // some older snapshot's contents. The content could have been modified,
            // or the file itself could have been removed from the session entirely.
            // Note this won't bail out on every change, but will prevent crashing
            // based on non-existent files and line maps from shortened files.
            return (codeLens, ctx.Err() ?? LspErrorCode.ContentModified);
        }
        if (ctx.Err() is { } canceled) return (codeLens, canceled);
        return defaultLs.ResolveCodeLens(ctx, codeLens, ctx.Value(s_showLocationsCommandKey) as string, orchestrator);
    }
}
