// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handlerMap; redesigned)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;

namespace TsSharp.Lsp;

/// <summary>
/// The first part of a request: decodes the params, and takes the state of the session that the request is about. It must run
/// at the request's place in the order of the client's messages. What it returns is the second part, the work, which can run
/// on any thread at any time, and gives the response to send.
/// </summary>
public delegate Func<ResponseMessage> RequestStarter(Session session, Context ctx, RequestMessage request);

/// <summary>Both parts of a request at once, for whoever handles one at a time.</summary>
public delegate ResponseMessage RequestHandler(Session session, Context ctx, RequestMessage request);

/// <summary>
/// The handlers of the requests that are ported. A feature has a file in <c>Lsp/Handlers</c> that implements its
/// Register method below; nothing else has to know about it. The server and the fourslash tests both use this table.
/// </summary>
public sealed partial class RequestHandlers
{
    private static readonly Lazy<RequestHandlers> s_all = new(static () => new RequestHandlers());

    private readonly Dictionary<Method, RequestStarter> _handlers = [];

    private RequestHandlers()
    {
        RegisterAutoInsert();
        RegisterCallHierarchy();
        RegisterCodeActions();
        RegisterCodeLens();
        RegisterCompletions();
        RegisterDefinition();
        RegisterDiagnostics();
        RegisterDocumentHighlight();
        RegisterFileRename();
        RegisterFolding();
        RegisterFormatting();
        RegisterHover();
        RegisterInlayHints();
        RegisterLinkedEditing();
        RegisterReferences();
        RegisterRename();
        RegisterSelectionRanges();
        RegisterSemanticTokens();
        RegisterSignatureHelp();
        RegisterSourceDefinition();
        RegisterSymbols();
    }

    // A partial method without an implementation costs nothing and registers nothing.
    partial void RegisterAutoInsert();
    partial void RegisterCallHierarchy();
    partial void RegisterCodeActions();
    partial void RegisterCodeLens();
    partial void RegisterCompletions();
    partial void RegisterDefinition();
    partial void RegisterDiagnostics();
    partial void RegisterDocumentHighlight();
    partial void RegisterFileRename();
    partial void RegisterFolding();
    partial void RegisterFormatting();
    partial void RegisterHover();
    partial void RegisterInlayHints();
    partial void RegisterLinkedEditing();
    partial void RegisterReferences();
    partial void RegisterRename();
    partial void RegisterSelectionRanges();
    partial void RegisterSemanticTokens();
    partial void RegisterSignatureHelp();
    partial void RegisterSourceDefinition();
    partial void RegisterSymbols();

    /// <summary>The handler of the method, or null if it is not ported (or not a request to the language service).</summary>
    public static RequestStarter? FindStarter(Method method) => s_all.Value._handlers.GetValueOrDefault(method);

    /// <summary>The same for a handler that runs both parts.</summary>
    public static RequestHandler? Find(Method method) =>
        FindStarter(method) is { } start ? (session, ctx, request) => start(session, ctx, request)() : null;

    /// <summary>The methods that have a handler: what the server can offer to a client.</summary>
    public static bool Has(Method method) => s_all.Value._handlers.ContainsKey(method);

    /// <summary>
    /// Go: <c>registerRequestHandler</c>: for requests that do not name a document, or need more than one project.
    /// All of <paramref name="handler"/> runs in the second part of the request.
    /// </summary>
    private void Request<TParams, TResult>(RequestInfo<TParams, TResult> info, Func<ILanguageServiceSession, Context, TParams, (TResult result, Exception? err)> handler)
        where TParams : ILspValue<TParams> where TResult : ILspValue<TResult> =>
        _handlers.Add(info.Method, (session, ctx, request) =>
        {
            (TParams @params, Exception? err) = request.UnmarshalParams<TParams>();
            if (err is not null)
            {
                ResponseMessage failure = Failure(request, err);
                return () => failure;
            }
            ILanguageServiceSession snapshot = new SessionView(session, @params is HasTextDocumentURI document ? document.TextDocumentURI() : null);
            return () =>
            {
                using ILanguageServiceSession _ = snapshot;
                try
                {
                    (TResult result, Exception? err) = handler(snapshot, ctx, @params);
                    return err is null ? ResponseMessage.Success(request.ID, result) : Failure(request, err);
                }
                catch (NoProjectException noProject)
                {
                    return Failure(request, noProject);
                }
            };
        });

    /// <summary>Go: <c>registerLanguageServiceDocumentRequestHandler</c>: for requests about one document.</summary>
    private void Document<TParams, TResult>(RequestInfo<TParams, TResult> info, Func<LanguageService, Context, TParams, (TResult result, Exception? err)> handler)
        where TParams : ILspValue<TParams>, HasTextDocumentURI where TResult : ILspValue<TResult> =>
        Request(info, (session, ctx, @params) => handler(session.GetLanguageService(@params.TextDocumentURI()), ctx, @params));

    /// <summary>
    /// Go: <c>registerLanguageServiceWithAutoImportsRequestHandler</c>: for requests that may need the auto-import registry.
    /// The handler asks for it with <see cref="LanguageServiceUtil.ErrNeedsAutoImports"/>, and is then called again.
    /// </summary>
    private void DocumentWithAutoImports<TParams, TResult>(RequestInfo<TParams, TResult> info, Func<LanguageService, Context, TParams, (TResult result, Exception? err)> handler)
        where TParams : ILspValue<TParams>, HasTextDocumentURI where TResult : ILspValue<TResult> =>
        Request(info, (session, ctx, @params) =>
        {
            DocumentUri uri = @params.TextDocumentURI();
            (TResult result, Exception? err) = handler(session.GetLanguageService(uri), ctx, @params);
            if (!GoErrors.Is(err, LanguageServiceUtil.ErrNeedsAutoImports)) return (result, err);
            LanguageService languageService = session.GetLanguageServiceWithAutoImports(ctx, uri);
            if (ctx.Err() is { } canceled) return (result, canceled);
            (result, err) = handler(languageService, ctx, @params);
            return GoErrors.Is(err, LanguageServiceUtil.ErrNeedsAutoImports)
                ? throw new InvalidOperationException(info.Method + " returned ErrNeedsAutoImports even after enabling auto imports")
                : (result, err);
        });

    /// <summary>Go: <c>(*Server).sendError</c>.</summary>
    public static ResponseMessage Failure(RequestMessage request, Exception err)
    {
        if (GoErrors.AsType<NoProjectException>(err).value is { } noProject && Server.ContentMapperFallbackResponse(request, noProject) is { } empty) return empty;
        LspErrorCode code = GoErrors.AsType<LspErrorCode>(err).value ?? LspErrorCode.InternalError;
        return new ResponseMessage { ID = request.ID, Error = new JsonRpc.ResponseError { Code = (int)code.Code, Message = err.Message } };
    }
}
