// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handlers of rename and prepareRename)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;

namespace TsSharp.Lsp;

public sealed partial class RequestHandlers
{
    partial void RegisterRename()
    {
        Document(Methods.TextDocumentPrepareRenameInfo, handlePrepareRename);
        Request(Methods.TextDocumentRenameInfo, handleRename);
    }

    private static (RangeOrPrepareRenamePlaceholderOrPrepareRenameDefaultBehaviorOrNull result, Exception? err) handlePrepareRename(LanguageService languageService, Context ctx, PrepareRenameParams @params)
    {
        RenameInfo info = languageService.GetRenameInfo(ctx, "" /*newName*/, @params.TextDocument.Uri, @params.Position);
        // Go: userFacingRequestFailedError.
        return info.CanRename
            ? (new PrepareRenamePlaceholder { Range = info.TriggerSpan, Placeholder = info.DisplayName }, null)
            : (default, GoErrors.Errorf(info.LocalizedErrorMessage ?? "", LspErrorCode.RequestFailed));
    }

    private static (WorkspaceEditOrNull result, Exception? err) handleRename(ILanguageServiceSession session, Context ctx, RenameParams @params)
    {
        (LanguageService defaultLs, CrossProjectOrchestrator orchestrator) = session.GetLanguageServiceAndCrossProjectOrchestrator(@params.TextDocument.Uri);
        RenameInfo info = defaultLs.GetRenameInfo(ctx, @params.NewName, @params.TextDocument.Uri, @params.Position);
        if (!info.CanRename || info.FileToRename.AsString() == "") return defaultLs.ProvideRename(ctx, @params, orchestrator);

        // We send a `willRenameFiles` request if the client allows;
        // otherwise we directly compute the edits for renaming the file.
        DocumentUri oldUri = LsConvUtil.PathToDocumentURI(info.FileToRename);
        DocumentUri newUri = LsConvUtil.PathToDocumentURI(info.NewFileName);
        return LanguageServiceUtil.ClientSupportsWillRenameFiles(ctx)
            ? (new WorkspaceEdit { DocumentChanges = [new RenameFile { OldUri = oldUri, NewUri = newUri }] }, null)
            : willRenameFiles(session, ctx, [new FileRename { OldUri = oldUri, NewUri = newUri }], true /*sendRenameFile*/);
    }
}
