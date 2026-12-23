// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;

namespace TsSharp.Fourslash;

/// <summary>A test, and the features (rows of the scoreboard) that its calls belong to.</summary>
internal sealed record TestCase(string Name, string File, string? SkipReason, IReadOnlyList<string> Features, Action<T> Body);

internal sealed class TestTable
{
    /// <summary>The features in the order of docs/M8.md 4.3, with the names to use for <c>--feature</c>.</summary>
    internal static readonly (string Key, string Title)[] Features =
    [
        ("completions", "Completions"),
        ("hover", "Hover"),
        ("references", "References, implementations, code lens"),
        ("definition", "Definition, type and source definition"),
        ("codefixes", "Code fixes"),
        ("importfixes", "Auto-import fixes"),
        ("formatting", "Formatting and typing"),
        ("diagnostics", "Diagnostics"),
        ("rename", "Rename"),
        ("signaturehelp", "Signature help"),
        ("highlights", "Document highlights"),
        ("symbols", "Symbols"),
        ("organizeimports", "Organize imports"),
        ("inlayhints", "Inlay hints"),
        ("nocrash", "No assertion, must not crash"),
        ("editing", "Linked editing, selection, closing tags"),
        ("semantictokens", "Semantic tokens"),
        ("folding", "Folding"),
        ("callhierarchy", "Call hierarchy"),
        ("filerename", "Edits for file rename"),
        ("jsdoc", "JSDoc snippets"),
    ];

    internal readonly List<TestCase> Tests = [];

    /// <param name="calls">The names of the harness methods that the test calls, separated by spaces.</param>
    internal void Add(Action<T> body, string file, string? skipReason, string calls)
    {
        var features = new List<string>();
        foreach (string call in calls.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (FeatureOf(call) is { } feature && !features.Contains(feature)) features.Add(feature);
        }
        if (features.Count == 0) features.Add("nocrash");
        // Edits are how most tests of the other features get to the text they check.
        if (features.Count > 1 && !calls.Contains("Format", StringComparison.Ordinal) && !calls.Contains("Content", StringComparison.Ordinal)) features.Remove("formatting");
        Tests.Add(new TestCase(body.Method.Name, file, skipReason, features, body));
    }

    private static string? FeatureOf(string call) => call switch
    {
        "VerifyCompletions" or "GetCompletions" or "ResolveCompletionItem" or "VerifyApplyCodeActionFromCompletion" or "BaselineAutoImportsCompletions"
            or "verifyObjectLiteralKeyCompletions" or "verifyImportStatementFilterText" => "completions",
        "VerifyQuickInfoAt" or "VerifyQuickInfoIs" or "VerifyQuickInfoExists" or "VerifyNotQuickInfoExists" or "VerifyBaselineHover"
            or "VerifyBaselineHoverWithVerbosity" or "VerifyBaselineVSHover" => "hover",
        "VerifyBaselineFindAllReferences" or "VerifyBaselineVSFindAllReferences" or "VerifyBaselineGoToImplementation" or "VerifyBaselineCodeLens" => "references",
        "VerifyBaselineGoToDefinition" or "VerifyBaselineGoToTypeDefinition" or "VerifyBaselineGoToSourceDefinition" => "definition",
        "VerifyCodeFix" or "VerifyCodeFixAll" or "VerifyCodeFixAvailable" or "VerifyCodeFixNotAvailable" or "VerifyCodeFixAvailableExact"
            or "VerifyRangeAfterCodeFix" or "VerifySourceFixAll" => "codefixes",
        "VerifyImportFixAtPosition" or "VerifyImportFixModuleSpecifiers" => "importfixes",
        "FormatDocument" or "FormatSelection" or "VerifyCurrentLineContent" or "VerifyCurrentFileContent" or "VerifyIndentation" => "formatting",
        "VerifyDiagnostics" or "VerifyNonSuggestionDiagnostics" or "VerifySuggestionDiagnostics" or "VerifyBaselineNonSuggestionDiagnostics" or "VerifyNoErrors"
            or "VerifyNumberOfErrorsInCurrentFile" or "VerifyErrorExistsAtRange" or "VerifyErrorExistsBetweenMarkers" or "VerifyErrorExistsAfterMarker"
            or "VerifyErrorExistsBeforeMarker" => "diagnostics",
        "VerifyBaselineRename" or "VerifyBaselineRenameAtRangesWithText" or "VerifyRename" or "VerifyRenameSucceeded" or "VerifyRenameFailed" or "VerifyRenameRange"
            or "RenameAtCaret" => "rename",
        "VerifyBaselineDocumentHighlights" or "VerifyBaselineDocumentHighlightsWithOptions" => "highlights",
        "VerifyBaselineDocumentSymbol" or "VerifyBaselineWorkspaceSymbol" or "VerifyWorkspaceSymbol" => "symbols",
        "VerifyOrganizeImports" or "VerifyOrganizeImportsWithRequestKind" => "organizeimports",
        "VerifyBaselineInlayHints" => "inlayhints",
        "VerifyLinkedEditing" or "VerifyBaselineLinkedEditing" or "VerifyBaselineSelectionRanges" or "VerifyJsxClosingTag" or "VerifyBaselineClosingTags" => "editing",
        "VerifySemanticTokens" => "semantictokens",
        "VerifyOutliningSpans" or "VerifyFoldingRangeLines" => "folding",
        "VerifyBaselineCallHierarchy" => "callhierarchy",
        "VerifyWillRenameFilesEdits" or "WillRenameFiles" => "filerename",
        "VerifyJSDocCompletion" or "VerifyNoJSDocCompletion" => "jsdoc",
        _ when call.Contains("SignatureHelp", StringComparison.Ordinal) => "signaturehelp",
        _ when call.StartsWith("Verify", StringComparison.Ordinal) => throw new InvalidOperationException($"TestTable.FeatureOf does not know {call}: add it to a feature"),
        _ => null,
    };
}

/// <summary>Holds the tests: those translated from Go (Generated/) and those of Handwritten.cs.</summary>
internal static partial class Tests
{
    static partial void AddTranslated(TestTable table);

    internal static TestTable All()
    {
        var table = new TestTable();
        AddTranslated(table);
        return table;
    }
}
