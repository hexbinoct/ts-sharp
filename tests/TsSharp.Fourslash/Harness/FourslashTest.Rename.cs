// Ported from TypeScript v7.1.2: tsc/internal/fourslash/fourslash.go (rename)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.Fourslash;

internal sealed partial class FourslashTest
{
    /// <summary>An identifier, so rename edits take the same form as renames to an ordinary new name.</summary>
    private const string renameBaselinePlaceholder = "RENAME_PLACEHOLDER";

    private WorkspaceEdit? renameAt(T t, string newName) =>
        sendRequest(t, Methods.TextDocumentRenameInfo, new RenameParams { TextDocument = activeDocument(), Position = currentCaretPosition, NewName = newName }).WorkspaceEdit;

    public void VerifyBaselineRename(T t, UserPreferences? preferences, params object[] markerOrNameOrRanges) =>
        verifyBaselineRename(t, preferences, Array.ConvertAll(markerOrNameOrRanges, item => markerOrRangeOf(t, item)));

    public void VerifyBaselineRenameAtRangesWithText(T t, UserPreferences? preferences, params string[] texts)
    {
        var ranges = new List<MarkerOrRange>();
        foreach (string text in texts) ranges.AddRange(getRangesByText().Get(text) ?? []);
        verifyBaselineRename(t, preferences, ranges);
    }

    private void verifyBaselineRename(T t, UserPreferences? preferences, IEnumerable<MarkerOrRange> markerOrRanges)
    {
        using Deferred reset = configureUntilDisposed(t, preferences);

        foreach (MarkerOrRange markerOrRange in markerOrRanges)
        {
            GoToMarkerOrRange(t, markerOrRange);
            Dictionary<DocumentUri, TextEdit[]> changes = renameAt(t, renameBaselinePlaceholder)?.Changes ?? [];
            var spanToText = new Dictionary<Location, string[]>();
            var fileToSpan = new MultiMap<DocumentUri, documentSpan>();
            foreach ((DocumentUri uri, TextEdit[] edits) in changes)
            {
                foreach (TextEdit edit in edits)
                {
                    fileToSpan.Add(uri, new documentSpan(uri, edit.Range));
                    spanToText[new Location(uri, edit.Range)] = edit.NewText.Split(renameBaselinePlaceholder);
                }
            }

            string renameOptions = "";
            if (preferences is not null)
            {
                if (preferences.ProvidePrefixAndSuffixTextForRename != Tristate.TSUnknown)
                {
                    renameOptions += $"// @useAliasesForRename: {(preferences.ProvidePrefixAndSuffixTextForRename == Tristate.TSTrue ? "true" : "false")}\n";
                }
                if (preferences.QuotePreference != QuotePreference.Unknown) renameOptions += $"// @quotePreference: {Go.String(preferences.QuotePreference)}\n";
            }
            if (renameOptions != "") renameOptions += "\n";

            addResultToBaseline(t, renameCmd, renameOptions + getBaselineForGroupedSpansWithFileContents(fileToSpan, new baselineFourslashLocationsOptions
            {
                marker = markerOrRange,
                markerName = "/*RENAME*/",
                endMarker = "RENAME|]",
                startMarkerPrefix = span => spanToText[new Location(span.uri, span.textSpan)][0] is { Length: > 0 } text ? "/*START PREFIX*/" + text : null,
                endMarkerSuffix = span => spanToText[new Location(span.uri, span.textSpan)][1] is { Length: > 0 } text ? text + "/*END SUFFIX*/" : null,
            }));
        }
    }

    private RangeOrPrepareRenamePlaceholderOrPrepareRenameDefaultBehaviorOrNull prepareRename(T t) =>
        sendRequest(t, Methods.TextDocumentPrepareRenameInfo, new PrepareRenameParams { TextDocument = activeDocument(), Position = currentCaretPosition });

    private static bool hasChanges(WorkspaceEdit? edit) => edit is { Changes.Count: > 0 } or { DocumentChanges.Length: > 0 };

    public void VerifyRenameSucceeded(T t, UserPreferences? preferences)
    {
        using Deferred reset = configureUntilDisposed(t, preferences);
        string prefix = getCurrentPositionPrefix();
        if (!prepareRename(t).HasValue) t.Fatal(prefix + "Expected rename to succeed, but prepareRename returned null");
        // Also verify that textDocument/rename produces edits, since prepareRename is optional.
        if (!hasChanges(renameAt(t, "RENAME_SUCCEEDED_TEST"))) t.Fatal(prefix + "prepareRename succeeded but textDocument/rename returned no changes");
    }

    public void VerifyRenameRange(T t, Range expectedRange, string expectedPlaceholder, UserPreferences? preferences)
    {
        using Deferred reset = configureUntilDisposed(t, preferences);
        PrepareRenamePlaceholder? result = prepareRename(t).PrepareRenamePlaceholder;
        if (result is null) t.Fatal(getCurrentPositionPrefix() + "Expected prepareRename to return a range and placeholder");
        Assert.Equal(t, result.Range, expectedRange);
        Assert.Equal(t, result.Placeholder, expectedPlaceholder);
    }

    public void VerifyRenameFailed(T t, UserPreferences? preferences)
    {
        using Deferred reset = configureUntilDisposed(t, preferences);
        string prefix = getCurrentPositionPrefix();

        // prepareRename can reject via an error response (with a localized message) or a null result.
        var prepareParams = new PrepareRenameParams { TextDocument = activeDocument(), Position = currentCaretPosition };
        baselineState();
        baselineRequestOrNotification(Method.TextDocumentPrepareRename, prepareParams);
        (RangeOrPrepareRenamePlaceholderOrPrepareRenameDefaultBehaviorOrNull result, JsonRpc.ResponseError? error) = client.SendRequest(
            Methods.TextDocumentPrepareRenameInfo, prepareParams);
        baselineState();
        if (error is null && result.HasValue) t.Fatal($"{prefix}Expected rename to fail, but prepareRename returned a result");

        // Also verify that textDocument/rename does not produce usable edits, since prepareRename is optional.
        (WorkspaceEditOrNull renameResult, JsonRpc.ResponseError? renameError) = client.SendRequest(
            Methods.TextDocumentRenameInfo, new RenameParams { TextDocument = activeDocument(), Position = currentCaretPosition, NewName = "RENAME_FAILED_TEST" });
        if (renameError is null && hasChanges(renameResult.WorkspaceEdit)) t.Fatal($"{prefix}prepareRename returned null but textDocument/rename returned changes");
    }

    public WorkspaceEditOrNull RenameAtCaret(T t, string newName)
    {
        WorkspaceEditOrNull result = sendRequest(t, Methods.TextDocumentRenameInfo,
            new RenameParams { TextDocument = activeDocument(), Position = currentCaretPosition, NewName = newName });
        if (result.WorkspaceEdit is null) return result;

        FileRename[] fileRenames = applyWorkspaceEdit(t, result.WorkspaceEdit);
        if (fileRenames.Length > 0)
        {
            if (capabilities?.Workspace?.FileOperations?.WillRename == true) willRenameFilesWorker(t, fileRenames);
            else renameFiles(t, fileRenames);
        }
        return result;
    }

    /// <summary>Applies the text edits and returns the files to rename.</summary>
    private FileRename[] applyWorkspaceEdit(T t, WorkspaceEdit edit)
    {
        void apply(DocumentUri uri, TextEdit[] edits)
        {
            RootedFilePath fileName = uri.FileName();
            scriptInfo script = getOrLoadScriptInfo(fileName)!;
            editScriptAndUpdateMarkersWorker(t, fileName, Array.ConvertAll(edits, textEdit => new TextChange(fromLSPRange(script, textEdit.Range), textEdit.NewText)));
        }

        foreach ((DocumentUri uri, TextEdit[] edits) in edit.Changes ?? []) apply(uri, edits);

        var fileRenames = new List<FileRename>();
        foreach (TextDocumentEditOrCreateFileOrRenameFileOrDeleteFile docChange in edit.DocumentChanges ?? [])
        {
            if (docChange.TextDocumentEdit is { } textDocumentEdit)
            {
                apply(textDocumentEdit.TextDocument.Uri, Array.ConvertAll(textDocumentEdit.Edits, static item => item.TextEdit!));
            }
            else if (docChange.RenameFile is { } renameFile)
            {
                fileRenames.Add(new FileRename { OldUri = renameFile.OldUri, NewUri = renameFile.NewUri });
            }
        }
        return [.. fileRenames];
    }

    public WorkspaceEditOrNull WillRenameFiles(T t, params FileRename[] files) =>
        sendRequest(t, Methods.WorkspaceWillRenameFilesInfo, new RenameFilesParams { Files = files });

    /// <summary>Emulates a file rename by sending a workspace/willRenameFiles request and applying the resulting edits and file renames.</summary>
    private void willRenameFilesWorker(T t, params FileRename[] files)
    {
        if (WillRenameFiles(t, files).WorkspaceEdit is { } edit)
        {
            // DIVERGENCE: Go also asks when there is nothing more to rename; the answer has no edits, so it ends there.
            FileRename[] more = applyWorkspaceEdit(t, edit);
            if (more.Length > 0) willRenameFilesWorker(t, more);
        }
        renameFiles(t, files);
    }

    private void renameFiles(T t, FileRename[] files)
    {
        foreach (FileRename file in files) renameFileOrDirectory(t, ((DocumentUri)file.OldUri).FileName().AsPath(), ((DocumentUri)file.NewUri).FileName().AsPath());
    }

    public void VerifyRename(T t, string markerName, string newName, Dictionary<string, string> expectedFileContents)
    {
        GoToMarker(t, markerName);
        RenameAtCaret(t, newName);
        verifyFileContents(t, expectedFileContents, "rename");
    }

    public void VerifyWillRenameFilesEdits(T t, string oldPath, string newPath, Dictionary<string, string> expectedFileContents, UserPreferences? preferences)
    {
        using Deferred reset = configureUntilDisposed(t, preferences);
        willRenameFilesWorker(t, new FileRename
        {
            OldUri = LsConvUtil.FileNameToDocumentURI(TsPathUtil.ToRootedFilePath(oldPath, rootDir)),
            NewUri = LsConvUtil.FileNameToDocumentURI(TsPathUtil.ToRootedFilePath(newPath, rootDir)),
        });
        verifyFileContents(t, expectedFileContents, "workspace/willRenameFiles edits");
    }

    private void verifyFileContents(T t, Dictionary<string, string> expectedFileContents, string after)
    {
        foreach ((string fileName, string expectedContent) in expectedFileContents)
        {
            scriptInfo? script = getOrLoadScriptInfo(TsPathUtil.ToRootedFilePath(fileName, rootDir));
            if (script is null) t.Fatal($"Expected script info for {fileName}, but got nil");
            Assert.Equal(t, script.content, expectedContent, $"File content after {after} did not match expected content for {fileName}.");
        }
    }

    private void renameFileOrDirectory(T t, RootedPath oldPath, RootedPath newPath)
    {
        // Collect all file paths that need to be renamed.
        RootedFilePath oldFileName = TsPathUtil.RootedFilePathFromPath(oldPath);
        bool isFile = vfs.ReadFile(oldFileName).ok;
        RootedDirectoryPath oldDirectory = TsPathUtil.RootedDirectoryPathFromPath(oldPath);
        RootedDirectoryPath newDirectory = TsPathUtil.RootedDirectoryPathFromPath(newPath);
        List<RootedFilePath> oldFileNames = isFile ? [oldFileName] : getAccessibleFilePaths(oldDirectory);
        if (oldFileNames.Count == 0) t.Fatal($"rename source {oldPath.AsString()} did not exist in test environment");

        // !!! TODO: handle overwrites if we need to.
        // For each file: close if open, update script infos, write to VFS at new path, and collect file-watch events.
        var fileEvents = new List<FileEvent>();
        var reopenAtNewPath = new List<(RootedFilePath name, string content)>(); // for files that were open
        foreach (RootedFilePath file in oldFileNames)
        {
            RootedFilePath renamed = isFile ? TsPathUtil.RootedFilePathFromPath(newPath) : relocated(file) ?? throw new InvalidOperationException($"failed to compute renamed path for {file.AsString()}");

            // Send didClose for open files; get content from the old script info.
            if (openFiles.Contains(file))
            {
                reopenAtNewPath.Add((renamed, scriptInfos[file].content));
                closeFile(file);
            }

            // DIVERGENCE: Go fails with a nil pointer for a file that the test has not loaded.
            (string content, bool ok) = vfs.ReadFile(file);
            if (!ok) t.Fatal($"failed to read content for {file.AsString()} during rename to {renamed.AsString()}");
            scriptInfos[renamed] = new scriptInfo(renamed, getScriptInfo(file)?.content ?? content);
            scriptInfos.Remove(file);

            // Write renamed file to VFS.
            if (vfs.WriteFile(renamed, content) is { } err) t.Fatal($"failed to write renamed file {renamed.AsString()}: {err.Message}");

            fileEvents.Add(new FileEvent { Uri = LsConvUtil.FileNameToDocumentURI(file), Type = FileChangeType.Deleted });
            fileEvents.Add(new FileEvent { Uri = LsConvUtil.FileNameToDocumentURI(renamed), Type = FileChangeType.Created });
        }

        // Remove the old path from VFS and notify the server of all file-system changes.
        if (vfs.Remove(oldPath) is { } removeError) t.Fatal($"failed to remove old path {oldPath.AsString()}: {removeError.Message}");
        sendNotification(Methods.WorkspaceDidChangeWatchedFilesInfo, new DidChangeWatchedFilesParams { Changes = [.. fileEvents] });

        // Reopen files that were previously open at their new paths.
        foreach ((RootedFilePath name, string content) in reopenAtNewPath) sendDidOpen(name, content);

        // Update active filename if it was under the renamed path.
        if (isFile)
        {
            if (activeFilename == oldFileName) activeFilename = TsPathUtil.RootedFilePathFromPath(newPath);
        }
        else if (relocated(activeFilename) is { } relocatedActive)
        {
            activeFilename = relocatedActive;
        }

        RootedFilePath? relocated(RootedFilePath file)
        {
            string directory = oldDirectory.AsString().TrimEnd('/') + "/";
            return file.AsString().StartsWith(directory, StringComparison.Ordinal)
                ? TsPathUtil.ToRootedFilePath(file.AsString()[directory.Length..], newDirectory)
                : null;
        }
    }
}
