// Ported from TypeScript v7.1.2: tsc/internal/fourslash/fourslash.go (code fixes and organize imports)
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

internal sealed class VerifyCodeFixOptions
{
    public string Description = "";
    public string NewFileContent = "";
    public string NewRangeContent = "";
    public int Index;
    public bool ApplyChanges;
    public UserPreferences? UserPreferences;
}

internal sealed class VerifyCodeFixAllOptions
{
    public string FixID = "";
    public string NewFileContent = "";
}

internal sealed partial class FourslashTest
{
    /// <summary>Verifies that applying a code fix produces the expected file content.</summary>
    public void VerifyCodeFix(T t, VerifyCodeFixOptions options)
    {
        using Deferred reset = configureUntilDisposed(t, options.UserPreferences);
        List<CodeAction> actions = getCodeFixActions(t);

        if (actions.Count == 0) t.Fatal("No code fixes returned.");
        if (options.Index >= actions.Count) t.Fatal($"Code fix index {options.Index} out of range (got {actions.Count} fixes)");

        CodeAction? matchingAction = actions[options.Index];
        if (matchingAction.Title != options.Description)
        {
            matchingAction = actions.Find(action => action.Title == options.Description);
            if (matchingAction is null)
            {
                t.Fatal($"No code fix with description {Strconv.Quote(options.Description)} at index {options.Index} found. Available fixes: {titlesOf(actions)}");
            }
        }

        string originalContent = getScriptInfo(activeFilename).content;
        string expectedContent = options.NewFileContent;
        if (options.NewRangeContent != "")
        {
            TextRange selection = getSelection();
            if (selection.Pos == selection.End)
            {
                List<RangeMarker> ranges = getRangesInFile(activeFilename);
                if (ranges.Count == 0) t.Fatal("Expected a selected range or fourslash range for NewRangeContent verification.");
                selection = ranges[0].Range;
            }
            expectedContent = originalContent[..selection.Pos] + options.NewRangeContent + originalContent[selection.End..];
        }

        string actual;
        if (options.ApplyChanges)
        {
            applyEditsOfActiveFile(t, matchingAction, "Code fix");
            actual = getScriptInfo(activeFilename).content;
        }
        else
        {
            actual = originalContent;
            foreach (TextEdit[] edits in editsOfActiveFile(t, matchingAction, "Code fix")) actual = applyEditsToContent(actual, edits);
        }
        Assert.Equal(t, actual, expectedContent, "File content after applying code fix did not match expected content.");
    }

    private static string titlesOf(List<CodeAction> actions) => "[" + string.Join(", ", actions.ConvertAll(static action => action.Title)) + "]";

    /// <summary>The edits of the action, which must all be in the active file.</summary>
    private List<TextEdit[]> editsOfActiveFile(T t, CodeAction action, string what)
    {
        var result = new List<TextEdit[]>();
        DocumentUri expectedURI = LsConvUtil.FileNameToDocumentURI(activeFilename);
        foreach ((DocumentUri uri, TextEdit[] edits) in action.Edit?.Changes ?? [])
        {
            if (uri != expectedURI) t.Fatal($"{what} returned edits for unexpected URI \"{uri}\" (expected \"{expectedURI}\")");
            result.Add(edits);
        }
        return result;
    }

    private void applyEditsOfActiveFile(T t, CodeAction action, string what)
    {
        foreach (TextEdit[] edits in editsOfActiveFile(t, action, what)) applyTextEdits(t, edits);
    }

    public void VerifyRangeAfterCodeFix(T t, string expectedText, bool includeWhitespace, int errorCode, int index)
    {
        List<CodeAction> actions = getCodeFixActions(t, errorCode);
        if (actions.Count == 0) t.Fatal("No code fixes returned.");
        if (index >= actions.Count) t.Fatal($"Code fix index {index} out of range (got {actions.Count} fixes)");

        CodeAction action = actions[index];
        List<RangeMarker> ranges = getRangesInFile(activeFilename);
        if (ranges.Count != 1) t.Fatal($"Expected exactly one range in {activeFilename.AsString()}, got {ranges.Count}.");

        TextEdit[] edits = getCodeActionEditsForActiveFile(t, action);
        TextRange updatedRange = updateTextRangeForTextEdits(ranges[0].Range, edits);
        if (updatedRange.Pos < 0 || updatedRange.End < 0)
        {
            t.Fatal($"Code fix {Strconv.Quote(action.Title)} replaced part of the expected range; unable to compute rangeAfterCodeFix result.");
        }

        applyTextEdits(t, edits);
        string actualText = getScriptInfo(activeFilename).content[updatedRange.Pos..updatedRange.End];
        if (!includeWhitespace)
        {
            actualText = removeWhitespace(actualText);
            expectedText = removeWhitespace(expectedText);
        }
        Assert.Equal(t, actualText, expectedText, "Range content after applying code fix did not match expected content.");
    }

    private TextEdit[] getCodeActionEditsForActiveFile(T t, CodeAction action)
    {
        if (action.Edit?.Changes is not { } changes)
        {
            t.Fatal($"Code fix {Strconv.Quote(action.Title)} did not return text edits.");
            return [];
        }
        if (changes.Count != 1)
        {
            t.Fatal($"Code fix {Strconv.Quote(action.Title)} returned edits for multiple files; rangeAfterCodeFix expects only the active file.");
        }
        if (!changes.TryGetValue(LsConvUtil.FileNameToDocumentURI(activeFilename), out TextEdit[]? edits))
        {
            t.Fatal($"Code fix {Strconv.Quote(action.Title)} did not return edits for active file {activeFilename.AsString()}.");
        }
        return edits;
    }

    /// <summary>Verifies that code fixes with the given descriptions are available.</summary>
    public void VerifyCodeFixAvailable(T t, string[]? expectedDescriptions)
    {
        if (expectedDescriptions is [])
        {
            VerifyCodeFixNotAvailable(t);
            return;
        }
        List<CodeAction> actions = getCodeFixActions(t);
        if (expectedDescriptions is null)
        {
            if (actions.Count == 0) t.Fatal("Expected code fixes to be available, but got none.");
            return;
        }
        expectTitles(t, actions, expectedDescriptions);
    }

    private static void expectTitles(T t, List<CodeAction> actions, string[] expectedDescriptions)
    {
        foreach (string expected in expectedDescriptions)
        {
            if (!actions.Exists(action => action.Title == expected))
            {
                t.Fatal($"Expected code fix with description {Strconv.Quote(expected)} not found. Available fixes: {titlesOf(actions)}");
            }
        }
    }

    public void VerifyCodeFixNotAvailable(T t, params string[] expected)
    {
        List<CodeAction> actions = getCodeFixActions(t);
        if (expected.Length == 0 && actions.Count != 0) t.Fatal($"Expected no code fixes, but got: {titlesOf(actions)}");
        foreach (string title in expected)
        {
            if (actions.Exists(action => action.Title == title)) t.Fatal($"Expected code fix with description {Strconv.Quote(title)} not to be available.");
        }
    }

    /// <summary>
    /// Verifies that the exact set of code fix descriptions matches. Unlike VerifyCodeFixAvailable, this checks both that all
    /// expected descriptions are present and that no additional unexpected code fixes exist (exact count match).
    /// </summary>
    public void VerifyCodeFixAvailableExact(T t, string[] expectedDescriptions)
    {
        List<CodeAction> actions = getCodeFixActions(t);
        if (actions.Count != expectedDescriptions.Length)
        {
            t.Fatal($"Expected exactly {expectedDescriptions.Length} code fixes, but got {actions.Count}. Available fixes: {titlesOf(actions)}");
        }
        expectTitles(t, actions, expectedDescriptions);
    }

    /// <summary>
    /// Verifies that applying all code fixes with the given fixId produces the expected file content. It gets all quickfix code
    /// actions for the file (which includes per-fixId "Fix all" entries when multiple diagnostics match the same provider),
    /// finds the fix-all entry, and applies its edits.
    /// </summary>
    public void VerifyCodeFixAll(T t, VerifyCodeFixAllOptions options)
    {
        List<CodeAction> actions = getAllQuickFixActions(t);
        if (actions.Count == 0) t.Fatal($"No code fixes available for fixId {Strconv.Quote(options.FixID)}");

        // Find fix-all actions. The server returns these as quickfix entries with titles like
        // "Add all missing imports" when multiple diagnostics match the same provider.
        // We look for actions that are NOT single-diagnostic fixes (i.e., have no Diagnostics attached).
        List<CodeAction> fixAllCandidates = actions.FindAll(static action => action.Diagnostics is null or []);

        // If there are multiple fix-all candidates, match by FixID in the title.
        CodeAction? fixAllAction = fixAllCandidates.Count == 1
            ? fixAllCandidates[0]
            : fixAllCandidates.Find(action => action.Title.Contains(options.FixID, StringComparison.OrdinalIgnoreCase));
        if (fixAllAction is null) t.Fatal($"No fix-all code action found for fixId {Strconv.Quote(options.FixID)}. Available fixes: {titlesOf(actions)}");

        applyEditsOfActiveFile(t, fixAllAction, "Fix-all code action");
        Assert.Equal(t, getScriptInfo(activeFilename).content, options.NewFileContent, "File content after applying all code fixes did not match expected content.");
    }

    /// <summary>
    /// Verifies that requesting a source.fixAll code action produces the expected file content. This tests the on-save code
    /// path where VS Code requests source.fixAll.
    /// </summary>
    public void VerifySourceFixAll(T t, string expectedContent)
    {
        CodeAction? selected = findCodeAction(
            requestCodeActions(t, new Range(currentCaretPosition, currentCaretPosition), new CodeActionContext { Diagnostics = [], Only = [CodeActionKind.SourceFixAll] }),
            CodeActionKind.SourceFixAllTs);
        if (selected is null) t.Fatal("No source.fixAll code action found");
        applyEditsOfActiveFile(t, selected, "source.fixAll");
        Assert.Equal(t, getScriptInfo(activeFilename).content, expectedContent, "File content after source.fixAll did not match expected content.");
    }

    private CommandOrCodeAction[] requestCodeActions(T t, Range range, CodeActionContext context) =>
        sendRequest(t, Methods.TextDocumentCodeActionInfo, new CodeActionParams { TextDocument = activeDocument(), Range = range, Context = context })
            .CommandOrCodeActionArray ?? [];

    private static CodeAction? findCodeAction(CommandOrCodeAction[] actions, CodeActionKind kind) =>
        Array.Find(actions, item => item.CodeAction?.Kind == kind).CodeAction;

    /// <summary>Gets per-diagnostic quick fix code actions (those with diagnostics attached), excluding fix-all entries.</summary>
    private List<CodeAction> getCodeFixActions(T t, int errorCode = 0) =>
        getAllQuickFixActions(t, errorCode).FindAll(static action => action.Diagnostics is { Length: > 0 });

    /// <summary>Gets all quick fix code actions including fix-all entries.</summary>
    private List<CodeAction> getAllQuickFixActions(T t, int errorCode = 0)
    {
        Diagnostic[] diagnostics = getDiagnostics(t, activeFilename);
        Diagnostic? diagnostic = errorCode == 0
            ? (diagnostics.Length == 0 ? null : diagnostics[0])
            : Array.Find(diagnostics, diagnostic => diagnostic.Code?.Integer == errorCode);
        if (diagnostic is null) return [];
        return quickFixes(requestCodeActions(t, diagnostic.Range, new CodeActionContext { Diagnostics = diagnostics }));
    }

    private static List<CodeAction> quickFixes(CommandOrCodeAction[] items)
    {
        var actions = new List<CodeAction>();
        foreach (CommandOrCodeAction item in items)
        {
            if (item.CodeAction?.Kind == CodeActionKind.QuickFix) actions.Add(item.CodeAction);
        }
        return actions;
    }

    private TextRange updateTextRangeForTextEdits(TextRange textRange, TextEdit[] edits)
    {
        scriptInfo script = getScriptInfo(activeFilename);
        (int start, int end, int length)[] spans = Array.ConvertAll(edits, edit => (
            converters.LineAndCharacterToPosition(script, edit.Range.Start),
            converters.LineAndCharacterToPosition(script, edit.Range.End),
            edit.NewText.Length));
        GoSort.SortFunc<(int start, int end, int length)>(spans, static (a, b) => a.start - b.start);

        int pos = textRange.Pos;
        int end = textRange.End;
        for (int i = 0; i < spans.Length; i++)
        {
            (int start, int end, int length) edit = spans[i];
            pos = updatePosition(pos, edit.start, edit.end, edit.length);
            end = updatePosition(end, edit.start, edit.end, edit.length);

            int delta = edit.length - (edit.end - edit.start);
            for (int j = i + 1; j < spans.Length; j++)
            {
                if (spans[j].start >= edit.start)
                {
                    spans[j].start += delta;
                    spans[j].end += delta;
                }
            }
        }
        return new TextRange(pos, end);
    }

    /// <summary>Applies text edits to a content string without mutating the file.</summary>
    private string applyEditsToContent(string content, TextEdit[] edits)
    {
        scriptInfo script = getScriptInfo(activeFilename);
        sortByStart(edits);
        for (int i = edits.Length - 1; i >= 0; i--)
        {
            int start = converters.LineAndCharacterToPosition(script, edits[i].Range.Start);
            int end = converters.LineAndCharacterToPosition(script, edits[i].Range.End);
            content = content[..start] + edits[i].NewText + content[end..];
        }
        return content;
    }

    private static string removeWhitespace(string text)
    {
        var builder = new StringBuilder();
        foreach (char ch in text)
        {
            if (!StringUtil.IsWhiteSpaceLike(ch)) builder.Append(ch);
        }
        return builder.ToString();
    }

    public void VerifyOrganizeImports(T t, string expectedContent, CodeActionKind codeActionKind, UserPreferences? preferences) =>
        VerifyOrganizeImportsWithRequestKind(t, expectedContent, codeActionKind, codeActionKind, preferences);

    public void VerifyOrganizeImportsWithRequestKind(T t, string expectedContent, CodeActionKind requestedKind, CodeActionKind expectedKind, UserPreferences? preferences)
    {
        using Deferred reset = configureUntilDisposed(t, preferences);
        scriptInfo script = getScriptInfo(activeFilename);
        CodeAction? organizeAction = findCodeAction(
            requestCodeActions(t, new Range(default, converters.PositionToLineAndCharacter(script, script.content.Length)), new CodeActionContext { Only = [requestedKind] }),
            expectedKind);
        if (organizeAction is null) t.Fatal("No organize imports code action found");
        applyEditsOfActiveFile(t, organizeAction, "Organize imports");
        Assert.Equal(t, script.content, expectedContent, "Organize imports result doesn't match.");
    }

    public void VerifyImportFixAtPosition(T t, string[] expectedTexts, UserPreferences? preferences)
    {
        List<RangeMarker> ranges = getRangesInFile(activeFilename);
        if (ranges.Count > 1) t.Fatal("Exactly one range should be specified in the testfile.");
        RangeMarker? rangeMarker = ranges.Count == 1 ? ranges[0] : null;

        using Deferred reset = configureUntilDisposed(t, preferences);

        // Get diagnostics at the current position to find errors that need import fixes
        Diagnostic[] diagnostics = getDiagnostics(t, activeFilename);

        Position caret = currentCaretPosition;
        // Find all auto-import code actions (fixes with fixId/fixName related to imports)
        // Skip fix-all entries (those without diagnostics attached)
        List<CodeAction> importActions = quickFixes(requestCodeActions(t, new Range(caret, caret), new CodeActionContext { Diagnostics = diagnostics }))
            .FindAll(static action => action.Diagnostics is { Length: > 0 });

        if (importActions.Count == 0)
        {
            if (expectedTexts.Length != 0) t.Fatal("No codefixes returned.");
            return;
        }

        // Save the original content before any edits
        scriptInfo script = getScriptInfo(activeFilename);
        string originalContent = script.content;
        // For each import action, apply it and check the result
        var actualTextArray = new List<string>();
        foreach (CodeAction action in importActions)
        {
            // Apply the code action
            if (action.Edit?.Changes is { } changes)
            {
                if (changes.Count != 1) t.Fatal($"Expected exactly 1 change, got {changes.Count}");
                applyEditsOfActiveFile(t, action, "Import fix");
            }

            // Get the result text
            actualTextArray.Add(rangeMarker is not null ? getRangeText(rangeMarker) : script.content);

            // Restore original content for next fix
            editScriptAndUpdateMarkers(t, activeFilename, 0, script.content.Length, originalContent);
            currentCaretPosition = caret;
        }

        // Compare results
        if (expectedTexts.Length != actualTextArray.Count)
        {
            t.Fatal($"Expected {expectedTexts.Length} import fixes, got {actualTextArray.Count}:\n\n{string.Join($"\n\n{new string('-', 20)}\n\n", actualTextArray)}");
        }
        for (int i = 0; i < expectedTexts.Length; i++) Assert.Equal(t, actualTextArray[i], expectedTexts[i], $"Import fix at index {i} doesn't match.");
    }

    public void VerifyImportFixModuleSpecifiers(T t, string markerName, string[] expectedModuleSpecifiers, UserPreferences? preferences)
    {
        GoToMarker(t, markerName);
        using Deferred reset = configureUntilDisposed(t, preferences);

        // Get diagnostics at the current position to find errors that need import fixes
        Diagnostic[] diagnostics = getDiagnostics(t, activeFilename);
        List<CodeAction> actions = quickFixes(requestCodeActions(t, new Range(currentCaretPosition, currentCaretPosition), new CodeActionContext { Diagnostics = diagnostics }));

        // Extract module specifiers from import fix code actions
        var actualModuleSpecifiers = new List<string>();
        foreach (CodeAction action in actions)
        {
            foreach (TextEdit[] changeEdits in action.Edit?.Changes?.Values ?? (IEnumerable<TextEdit[]>)[])
            {
                foreach (TextEdit edit in changeEdits)
                {
                    string moduleSpec = extractModuleSpecifier(edit.NewText);
                    if (moduleSpec != "" && !actualModuleSpecifiers.Contains(moduleSpec)) actualModuleSpecifiers.Add(moduleSpec);
                }
            }
        }

        // Compare results
        if (!actualModuleSpecifiers.ToArray().AsSpan().SequenceEqual(expectedModuleSpecifiers))
        {
            t.Fatal($"Module specifiers do not match.\nExpected: {Comparison.Diff.Show(expectedModuleSpecifiers)}\nActual: {Comparison.Diff.Show(actualModuleSpecifiers)}");
        }
    }

    private static string extractModuleSpecifier(string text)
    {
        // from "..." or from '...', then require("...") or require('...')
        foreach (string start in (ReadOnlySpan<string>)["from \"", "from '", "require(\"", "require('"])
        {
            int index = text.IndexOf(start, StringComparison.Ordinal);
            if (index < 0) continue;
            index += start.Length;
            int end = text.IndexOf(start[^1], index);
            if (end >= 0) return text[index..end];
        }
        return "";
    }
}
