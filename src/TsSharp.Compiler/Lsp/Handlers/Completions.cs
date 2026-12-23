// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handleCompletion, handleCompletionItemResolve)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;

namespace TsSharp.Lsp;

public sealed partial class RequestHandlers
{
    partial void RegisterCompletions()
    {
        DocumentWithAutoImports(Methods.TextDocumentCompletionInfo, static (ls, ctx, @params) =>
            ls.ProvideCompletion(ctx, @params.TextDocument.Uri, @params.Position, @params.Context));
        Request(Methods.CompletionItemResolveInfo, static (session, ctx, @params) => HandleCompletionItemResolve(session, ctx, @params));
    }

    private static (CompletionResolveResponse, Exception?) HandleCompletionItemResolve(ILanguageServiceSession session, Context ctx, CompletionItem @params)
    {
        CompletionItemData? data = @params.Data;
        if (data is null)
        {
            return (default!, GoErrors.New("completion item data is nil"));
        }
        (RootedFilePath fileName, bool ok) = TsPathUtil.TryRootedFilePathFromAbsolute(data.FileName);
        if (!ok)
        {
            return (default!, GoErrors.New("completion item data fileName must be absolute"));
        }
        DocumentUri uri;
        if (fileName.IsDynamic())
        {
            (uri, ok) = LsProtoUtil.TryDynamicFileNameToDocumentUri(fileName.AsPath());
            if (!ok)
            {
                return (default!, GoErrors.New("completion item data fileName must be a valid dynamic path"));
            }
        }
        else
        {
            uri = LsConvUtil.FileNameToDocumentURI(fileName);
        }
        return session.GetLanguageService(uri).ResolveCompletionItem(ctx, @params, data, fileName);
    }
}
