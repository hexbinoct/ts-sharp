// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (handleWillRenameFiles)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.Lsp.LsProto;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.Lsp;

public sealed partial class RequestHandlers
{
    partial void RegisterFileRename() =>
        Request(Methods.WorkspaceWillRenameFilesInfo, static (session, ctx, @params) => willRenameFiles(session, ctx, @params.Files, false /*sendRenameFile*/));

    /// <summary>
    /// Go: <c>handleWillRenameFilesWorker</c>.
    /// If `sendRenameFile` is true, the original `willRenameFiles` request is being handled as part of a rename operation
    /// where the client doesn't support `willRenameFiles`,
    /// so we should include the file rename in the edits we return
    /// </summary>
    private static (WorkspaceEditOrNull result, Exception? err) willRenameFiles(ILanguageServiceSession session, Context ctx, FileRename[] files, bool sendRenameFile)
    {
        if (files.Length == 0) return (default, null);

        var seenEdits = new Dictionary<(DocumentUri, Range), string>();
        var seenRenames = new HashSet<DocumentUri>();
        var documentChanges = new List<TextDocumentEditOrCreateFileOrRenameFileOrDeleteFile>();

        foreach (LanguageService languageService in session.GetLanguageServicesForDocumentsLoadingProjectTree(Array.ConvertAll(files, static file => file.OldUri)))
        {
            foreach (FileRename file in files)
            {
                foreach (TextDocumentEditOrCreateFileOrRenameFileOrDeleteFile change in languageService.GetEditsForFileRename(ctx, file.OldUri, file.NewUri))
                {
                    if (change.RenameFile is { } renameFile)
                    {
                        if (seenRenames.Add(renameFile.OldUri)) documentChanges.Add(change);
                    }
                    else if (change.TextDocumentEdit is { } documentEdit)
                    {
                        var deduped = new List<TextEditOrAnnotatedTextEditOrSnippetTextEdit>();
                        foreach (TextEditOrAnnotatedTextEditOrSnippetTextEdit edit in documentEdit.Edits)
                        {
                            if (edit.TextEdit is { } textEdit)
                            {
                                var key = (documentEdit.TextDocument.Uri, textEdit.Range);
                                if (seenEdits.TryGetValue(key, out string? previous) && previous == textEdit.NewText) continue;
                                seenEdits[key] = textEdit.NewText;
                            }
                            deduped.Add(edit);
                        }
                        if (deduped.Count > 0) documentChanges.Add(new TextDocumentEdit { TextDocument = documentEdit.TextDocument, Edits = [.. deduped] });
                    }
                }
            }
        }

        if (sendRenameFile)
        {
            foreach (FileRename file in files) documentChanges.Add(new RenameFile { OldUri = file.OldUri, NewUri = file.NewUri });
        }

        if (documentChanges.Count == 0) return (default, null);

        if (LanguageServiceUtil.ClientSupportsDocumentChanges(ctx)) return (new WorkspaceEdit { DocumentChanges = [.. documentChanges] }, null);

        var edits = new Dictionary<DocumentUri, List<TextEdit>>();
        foreach (TextDocumentEditOrCreateFileOrRenameFileOrDeleteFile change in documentChanges)
        {
            if (change.TextDocumentEdit is not { } documentEdit) continue;
            foreach (TextEditOrAnnotatedTextEditOrSnippetTextEdit edit in documentEdit.Edits)
            {
                if (edit.TextEdit is not { } textEdit) continue;
                if (!edits.TryGetValue(documentEdit.TextDocument.Uri, out List<TextEdit>? editsOfFile)) edits.Add(documentEdit.TextDocument.Uri, editsOfFile = []);
                editsOfFile.Add(textEdit);
            }
        }
        var changes = new Dictionary<DocumentUri, TextEdit[]>(edits.Count);
        foreach ((DocumentUri uri, List<TextEdit> editsOfFile) in edits) changes.Add(uri, [.. editsOfFile]);
        return (new WorkspaceEdit { Changes = changes }, null);
    }
}
