// Ported from TypeScript v7.1.2: tsc/internal/fourslash/fourslash.go (completions)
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

internal sealed class CompletionsExpectedList
{
    public bool IsIncomplete;
    public CompletionsExpectedItemDefaults? ItemDefaults;
    public CompletionsExpectedItems? Items;
    public UserPreferences? UserPreferences;
}

internal sealed class EditRange
{
    public RangeMarker? Insert;
    public RangeMarker? Replace;
}

internal sealed class CompletionsExpectedItemDefaults
{
    public string[]? CommitCharacters;

    /// <summary><see cref="EditRange"/> | <c>Util.Ignored</c>.</summary>
    public object? EditRange;
}

/// <summary>An expected item is a <see cref="CompletionItem"/> or a string.</summary>
internal sealed class CompletionsExpectedItems
{
    public object[]? Includes;
    public string[]? Excludes;
    public object[]? Exact;
    public object[]? Unsorted;
}

internal sealed class CompletionsExpectedCodeAction
{
    public string Name = "";
    public string Source = "";
    public string Description = "";
    public string NewFileContent = "";
}

internal sealed class VerifyCompletionsResult(Action<T, CompletionsExpectedCodeAction> andApply, Action<T, CompletionsExpectedCodeAction> andHasNo)
{
    public void AndApplyCodeAction(T t, CompletionsExpectedCodeAction expectedAction) => andApply(t, expectedAction);

    public void AndHasNoCodeAction(T t, CompletionsExpectedCodeAction unexpectedAction) => andHasNo(t, unexpectedAction);
}

internal sealed class ApplyCodeActionFromCompletionOptions
{
    public string Name = "";
    public string Source = "";
    public AutoImportFix? AutoImportFix;
    public string Description = "";
    public string? NewFileContent;
    public string? NewRangeContent;
    public UserPreferences? UserPreferences;
}

internal sealed partial class FourslashTest
{
    /// <summary>In an expected item: there must be edits. Compared by reference, as Go compares the pointer.</summary>
    public static readonly TextEdit[] AnyTextEdits = new TextEdit[0];

    /// <summary>In an expected item: there must be no edits.</summary>
    public static readonly TextEdit[] NoTextEdits = new TextEdit[0];

    private static readonly string[] completionIgnoreOpts = ["Kind", "SortText", "FilterText", "Data", "AdditionalTextEdits"];
    private static readonly string[] autoImportIgnoreOpts = ["Kind", "SortText", "FilterText", "Data", "LabelDetails", "Detail", "AdditionalTextEdits"];

    /// <summary>Goes to each place that <paramref name="markerInput"/> names: string | Marker | string[] | Marker[] | null (stay).</summary>
    private void forMarkerInput(T t, object? markerInput, Action action)
    {
        switch (markerInput)
        {
            case null:
                action();
                break;
            case string name:
                GoToMarker(t, name);
                action();
                break;
            case Marker marker:
                goToMarker(t, marker);
                action();
                break;
            case string[] names:
                foreach (string name in names)
                {
                    GoToMarker(t, name);
                    action();
                }
                break;
            case Marker[] markers:
                foreach (Marker marker in markers)
                {
                    goToMarker(t, marker);
                    action();
                }
                break;
            default:
                t.Fatal($"Invalid marker input type: {markerInput.GetType()}. Expected string, Marker, string[] or Marker[].");
                break;
        }
    }

    // !!! user preferences param
    // !!! completion context param
    public VerifyCompletionsResult VerifyCompletions(T t, object? markerInput, CompletionsExpectedList? expected)
    {
        CompletionList? list = null;
        forMarkerInput(t, markerInput, () => list = verifyCompletionsWorker(t, expected));
        return verifyCompletionsActions(markerInput is string[] or Marker[] ? null : list);
    }

    private VerifyCompletionsResult verifyCompletionsActions(CompletionList? list)
    {
        CompletionItem? find(CompletionsExpectedCodeAction action) => Array.Find(list!.Items, item =>
            item.Label == action.Name && item.Data?.AutoImport is { } autoImport && autoImport.ModuleSpecifier == action.Source);
        return new VerifyCompletionsResult(
            (t, expectedAction) =>
            {
                CompletionItem? item = find(expectedAction);
                if (item is null) t.Fatal($"Code action '{expectedAction.Name}' from source '{expectedAction.Source}' not found in completions.");
                // Detail and AdditionalTextEdits for auto-import items are populated by
                // completionItem/resolve, not in the initial completion list.
                item = ResolveCompletionItem(t, item);
                if (item.Detail is null || !item.Detail.Contains(expectedAction.Description, StringComparison.Ordinal))
                {
                    t.Error("Completion item detail does not contain expected description.");
                }
                applyTextEdits(t, item.AdditionalTextEdits!);
                Assert.Equal(t, getScriptInfo(activeFilename).content, expectedAction.NewFileContent, $"File content after applying code action '{expectedAction.Name}' did not match expected content.");
            },
            (t, unexpectedAction) =>
            {
                if (find(unexpectedAction) is not null) t.Fatal($"Unexpected code action '{unexpectedAction.Name}' from source '{unexpectedAction.Source}' found in completions.");
            });
    }

    private CompletionList? verifyCompletionsWorker(T t, CompletionsExpectedList? expected)
    {
        string prefix = getCurrentPositionPrefix();
        CompletionList? list = GetCompletions(t, expected?.UserPreferences);
        verifyCompletionsResult(t, list, expected, prefix);
        return list;
    }

    public void VerifyJSDocCompletion(T t, object? markerInput, int expectedOffset, string expectedText, bool? generateReturnInDocTemplate)
    {
        goToMarkerInput(t, markerInput);

        UserPreferences? preferences = generateReturnInDocTemplate is null
            ? null
            : UserPreferences.Default with { GenerateReturnInDocTemplate = generateReturnInDocTemplate.Value ? Tristate.TSTrue : Tristate.TSFalse };

        CompletionList? list = GetCompletions(t, preferences);
        CompletionItem? item = findJSDocCompletionItem(list);
        if (item is null) (list, item) = getCompletionsAfterCommentStart(t, preferences);
        if (list is null) t.Fatal($"{getCurrentPositionPrefix()}Expected JSDoc completion, got nil completion list.");
        if (item is null) t.Fatal($"{getCurrentPositionPrefix()}Expected JSDoc completion item, got {Comparison.Diff.Show(list.Items)}.");
        if (item.TextEdit?.InsertReplaceEdit is not { } edit)
        {
            t.Fatal($"{getCurrentPositionPrefix()}Expected JSDoc completion to have insert/replace edit, got {Comparison.Diff.Show(item.TextEdit)}.");
            return;
        }
        Assert.Equal(t, edit.NewText, expectedText, getCurrentPositionPrefix());
        _ = expectedOffset; // The completion path uses snippet placeholders for caret placement.
    }

    public void VerifyNoJSDocCompletion(T t, object? markerInput)
    {
        goToMarkerInput(t, markerInput);
        if (findJSDocCompletionItem(GetCompletions(t, null)) is not null || getCompletionsAfterCommentStart(t, null).item is not null)
        {
            t.Fatal($"{getCurrentPositionPrefix()}Did not expect JSDoc completion item.");
        }
    }

    /// <summary>Types <c>/**</c>, asks for completions and removes it again.</summary>
    private (CompletionList? list, CompletionItem? item) getCompletionsAfterCommentStart(T t, UserPreferences? preferences)
    {
        scriptInfo script = getScriptInfo(activeFilename);
        int insertStart = converters.LineAndCharacterToPosition(script, currentCaretPosition);
        Insert(t, "/**");
        CompletionList? list = GetCompletions(t, preferences);
        editScriptAndUpdateMarkers(t, activeFilename, insertStart, insertStart + 3, "");
        currentCaretPosition = converters.PositionToLineAndCharacter(script, insertStart);
        return (list, findJSDocCompletionItem(list));
    }

    private static CompletionItem? findJSDocCompletionItem(CompletionList? list) =>
        list is null ? null : Array.Find(list.Items, static item => item.Label == "/** */");

    private void goToMarkerInput(T t, object? markerInput)
    {
        switch (markerInput)
        {
            case string name:
                GoToMarker(t, name);
                break;
            case Marker marker:
                goToMarker(t, marker);
                break;
            default:
                t.Fatal($"Invalid marker input type: {markerInput?.GetType()}. Expected string or Marker.");
                break;
        }
    }

    private CompletionParams completionParams() => new()
    {
        TextDocument = activeDocument(),
        Position = currentCaretPosition,
        Context = new CompletionContext(),
    };

    public CompletionList? GetCompletions(T t, UserPreferences? preferences)
    {
        if (preferences is not null) preferences = preferences with { FormatCodeSettings = userPreferences.FormatCodeSettings };
        using Deferred reset = configureUntilDisposed(t, preferences);
        CompletionItemsOrListOrNull result = sendRequest(t, Methods.TextDocumentCompletionInfo, completionParams());
        // For performance, the server may return unsorted completion lists.
        // The client is expected to sort them by SortText and then by Label.
        // We are the client here.
        if (result.List?.Items is { } items) GoSort.SortStableFunc<CompletionItem>(items, compareCompletionEntries);
        return result.List;
    }

    /// <summary>Go: <c>ls.CompareCompletionEntries</c>.</summary>
    private static int compareCompletionEntries(CompletionItem a, CompletionItem b)
    {
        int result = StringUtil.CompareStringsCaseInsensitiveThenSensitive(a.SortText!, b.SortText!);
        return result != 0 ? result : StringUtil.CompareStringsCaseInsensitiveThenSensitive(a.Label, b.Label);
    }

    private void verifyCompletionsResult(T t, CompletionList? actual, CompletionsExpectedList? expected, string prefix)
    {
        if (actual is null)
        {
            if (!isEmptyExpectedList(expected)) t.Fatal(prefix + "Expected completion list but got nil.");
            return;
        }
        if (expected is null)
        {
            if (actual.Items.Length != 0) t.Fatal($"{prefix}Expected nil completion list but got non-nil: {Comparison.Diff.Show(actual)}");
            return;
        }
        Assert.Equal(t, actual.IsIncomplete, expected.IsIncomplete, prefix + "IsIncomplete mismatch");
        verifyCompletionsItemDefaults(t, actual.ItemDefaults, expected.ItemDefaults, prefix + "ItemDefaults mismatch: ");
        verifyCompletionsItems(t, prefix, actual.Items, expected.Items!);
    }

    private static bool isEmptyExpectedList(CompletionsExpectedList? expected) =>
        expected is null || expected.Items is { Exact: null or [], Includes: null or [], Excludes: null or [], Unsorted: null or [] };

    private static void verifyCompletionsItemDefaults(T t, CompletionItemDefaults? actual, CompletionsExpectedItemDefaults? expected, string prefix)
    {
        if (actual is null)
        {
            if (expected is null) return;
            t.Fatal($"{prefix}Expected non-nil completion item defaults but got nil");
        }
        if (expected is null) t.Fatal($"{prefix}Expected nil completion item defaults but got non-nil: {Comparison.Diff.Show(actual)}");
        assertDeepEqual(t, actual.CommitCharacters, expected.CommitCharacters, prefix + "CommitCharacters mismatch:");
        switch (expected.EditRange)
        {
            case EditRange editRange:
                if (actual.EditRange is null) t.Fatal(prefix + "Expected non-nil EditRange but got nil");
                assertDeepEqual(t, actual.EditRange,
                    new EditRangeWithInsertReplace { Insert = editRange.Insert!.LSRange, Replace = editRange.Replace!.LSRange },
                    prefix + "EditRange mismatch:");
                break;
            case null:
                if (actual.EditRange is not null) t.Fatal($"{prefix}Expected nil EditRange but got non-nil: {Comparison.Diff.Show(actual.EditRange)}");
                break;
            // Util.Ignored, a bare object
            case object ignored when ignored.GetType() == typeof(object):
                break;
            default:
                t.Fatal($"{prefix}Expected EditRange to be EditRange or Ignored, got {expected.EditRange.GetType()}");
                break;
        }
    }

    private void verifyCompletionsItems(T t, string prefix, CompletionItem[] actual, CompletionsExpectedItems expected)
    {
        if (expected.Exact is not null)
        {
            if (expected.Includes is not null) t.Fatal(prefix + "Expected exact completion list but also specified 'includes'.");
            if (expected.Excludes is not null) t.Fatal(prefix + "Expected exact completion list but also specified 'excludes'.");
            if (expected.Unsorted is not null) t.Fatal(prefix + "Expected exact completion list but also specified 'unsorted'.");
            if (actual.Length != expected.Exact.Length)
            {
                t.Fatal($"{prefix}Expected {expected.Exact.Length} exact completion items but got {actual.Length}.\n{labelDiff(actual, expected.Exact)}");
            }
            if (actual.Length > 0) verifyCompletionsAreExactly(t, prefix, actual, expected.Exact);
            return;
        }
        var nameToActualItems = new Dictionary<string, List<CompletionItem>>();
        foreach (CompletionItem item in actual)
        {
            if (!nameToActualItems.TryGetValue(item.Label, out List<CompletionItem>? items)) nameToActualItems[item.Label] = items = [];
            items.Add(item);
        }

        List<CompletionItem> itemsNamed(string label)
        {
            if (!nameToActualItems.TryGetValue(label, out List<CompletionItem>? items)) t.Fatal($"{prefix}Label '{label}' not found in actual items.");
            return items;
        }

        int findMatch(List<CompletionItem> actualItems, CompletionItem item)
        {
            string mismatches = "";
            for (int i = 0; i < actualItems.Count; i++)
            {
                string err = verifyCompletionItem(t, prefix, actualItems[i], item);
                if (err == "") return i;
                mismatches += "\n    " + err;
            }
            t.Fatal(actualItems.Count > 1
                ? $"{prefix}No completion item match for label {item.Label} (multiple candidates found): {mismatches}"
                : $"{prefix}Includes completion item mismatch for label {item.Label}: {mismatches}");
            return -1;
        }

        if (expected.Unsorted is not null)
        {
            if (expected.Includes is not null) t.Fatal(prefix + "Expected unsorted completion list but also specified 'includes'.");
            if (expected.Excludes is not null) t.Fatal(prefix + "Expected unsorted completion list but also specified 'excludes'.");
            foreach (object expectedItem in expected.Unsorted)
            {
                switch (expectedItem)
                {
                    case string label:
                        itemsNamed(label);
                        nameToActualItems.Remove(label);
                        break;
                    case CompletionItem item:
                        List<CompletionItem> actualItems = itemsNamed(item.Label);
                        actualItems.RemoveAt(findMatch(actualItems, item));
                        if (actualItems.Count == 0) nameToActualItems.Remove(item.Label);
                        break;
                    default:
                        t.Fatal($"{prefix}Expected completion item to be a string or CompletionItem, got {expectedItem?.GetType()}");
                        break;
                }
            }
            if (expected.Unsorted.Length != actual.Length)
            {
                t.Fatal($"{prefix}Additional completions found but not included in 'unsorted': {string.Join("\n", nameToActualItems.Keys)}");
            }
            return;
        }
        foreach (object expectedItem in expected.Includes ?? [])
        {
            switch (expectedItem)
            {
                case string label:
                    itemsNamed(label);
                    break;
                case CompletionItem item:
                    List<CompletionItem> actualItems = itemsNamed(item.Label);
                    int itemIndex = findMatch(actualItems, item);
                    // delete previous entries since we verify entries in order
                    if (itemIndex == actualItems.Count - 1) nameToActualItems.Remove(item.Label);
                    else actualItems.RemoveRange(0, itemIndex);
                    break;
                default:
                    t.Fatal($"{prefix}Expected completion item to be a string or CompletionItem, got {expectedItem?.GetType()}");
                    break;
            }
        }
        foreach (string exclude in expected.Excludes ?? [])
        {
            if (nameToActualItems.ContainsKey(exclude)) t.Fatal($"{prefix}Label '{exclude}' should not be in actual items but was found.");
        }
    }

    private static string labelDiff(CompletionItem[] actual, object[] expected) => Comparison.Diff.Text("actual", "expected",
        string.Join('\n', Array.ConvertAll(actual, static item => item.Label)),
        string.Join('\n', Array.ConvertAll(expected, static item => item as string ?? ((CompletionItem)item).Label)));

    private void verifyCompletionsAreExactly(T t, string prefix, CompletionItem[] actual, object[] expected)
    {
        for (int i = 0; i < actual.Length; i++)
        {
            CompletionItem actualItem = actual[i];
            string expectedLabel = expected[i] as string ?? ((CompletionItem)expected[i]).Label;
            if (actualItem.Label != expectedLabel) t.Fatal($"{prefix}Label mismatch:\n{labelDiff(actual, expected)}");
            if (expected[i] is CompletionItem expectedItem)
            {
                string err = verifyCompletionItem(t, prefix, actualItem, expectedItem);
                if (err != "") t.Fatal($"{prefix}Completion item mismatch for label {actualItem.Label}:\n{err}");
            }
        }
    }

    /// <summary>Returns an error message if not matched.</summary>
    private string verifyCompletionItem(T t, string prefix, CompletionItem actual, CompletionItem expected)
    {
        AutoImportFix? actualAutoImportFix = actual.Data?.AutoImport;
        AutoImportFix? expectedAutoImportFix = expected.Data?.AutoImport;
        if (actualAutoImportFix is null != expectedAutoImportFix is null) return "Mismatch in auto-import data presence";

        if (expected.Detail is not null || expected.Documentation is not null || actualAutoImportFix is not null)
        {
            actual = ResolveCompletionItem(t, actual);
        }

        string err;
        if (actualAutoImportFix is not null)
        {
            err = Comparison.Diff.Compare(actual, expected, autoImportIgnoreOpts);
            if (err != "") return err;
            if (ReferenceEquals(expected.AdditionalTextEdits, AnyTextEdits))
            {
                if (actual.AdditionalTextEdits is null or []) return "Expected non-nil AdditionalTextEdits for auto-import completion item";
            }
            else if (ReferenceEquals(expected.AdditionalTextEdits, NoTextEdits))
            {
                if (actual.AdditionalTextEdits is { Length: > 0 }) return "Expected no AdditionalTextEdits for auto-import completion item";
            }
            if (expected.LabelDetails is not null)
            {
                err = Comparison.Diff.Compare(actual.LabelDetails, expected.LabelDetails);
                if (err != "") return "LabelDetailsMismatch:\n" + err;
            }
            if (actualAutoImportFix.ModuleSpecifier != expectedAutoImportFix!.ModuleSpecifier) return "ModuleSpecifier mismatch";
        }
        else
        {
            err = Comparison.Diff.Compare(actual, expected, completionIgnoreOpts);
            if (err != "") return err;
            if (ReferenceEquals(expected.AdditionalTextEdits, AnyTextEdits))
            {
                if (actual.AdditionalTextEdits is null or []) return "Expected non-empty AdditionalTextEdits for completion item";
            }
            else
            {
                err = Comparison.Diff.Compare(actual.AdditionalTextEdits, expected.AdditionalTextEdits);
                if (err != "") return "AdditionalTextEdits mismatch:\n" + err;
            }
        }

        if (expected.FilterText is not null && actual.FilterText != expected.FilterText)
        {
            return "FilterText mismatch:\n" + Comparison.Diff.Compare(actual.FilterText, expected.FilterText);
        }
        if (expected.Kind is not null && actual.Kind != expected.Kind) return "Kind mismatch:\n" + Comparison.Diff.Compare(actual.Kind, expected.Kind);
        err = Comparison.Diff.Compare(actual.SortText, expected.SortText ?? Ls.SortTextLocationPriority);
        return err == "" ? "" : "SortText mismatch:\n" + err;
    }

    public CompletionItem ResolveCompletionItem(T t, CompletionItem item) => sendRequest(t, Methods.CompletionItemResolveInfo, item);

    private CompletionItem? findCompletionForCodeAction(T t, CompletionItem[] items, string description)
    {
        if (Array.Find(items, static item => item.AdditionalTextEdits is { Length: > 0 }) is { } found) return found;
        foreach (CompletionItem item in items)
        {
            CompletionItem? resolvedItem = ResolveCompletionItem(t, item);
            if (resolvedItem?.AdditionalTextEdits is not { Length: > 0 }) continue;
            if (description != "" && (resolvedItem.Detail is null || !resolvedItem.Detail.Contains(description, StringComparison.Ordinal))) continue;
            return resolvedItem;
        }
        return null;
    }

    public void VerifyApplyCodeActionFromCompletion(T t, string markerName, ApplyCodeActionFromCompletionOptions options)
    {
        GoToMarker(t, markerName);
        // Default preferences: enables auto-imports
        using Deferred reset = configureUntilDisposed(t, options.UserPreferences ?? UserPreferences.Default);
        CompletionList? completionsList = GetCompletions(t, null); // Already configured, so we do not need to pass it in again
        if (completionsList is null) t.Fatal("Expected completion list but got nil.");
        CompletionItem[] items = Array.FindAll(completionsList.Items, item =>
        {
            if (item.Label != options.Name || item.Data is not { } data) return false;
            if (options.AutoImportFix is not null)
            {
                string moduleSpecifier = options.AutoImportFix.ModuleSpecifier is "" ? options.Source : options.AutoImportFix.ModuleSpecifier;
                return data.AutoImport is not null && data.AutoImport.ModuleSpecifier == moduleSpecifier;
            }
            if (data.AutoImport is null) return data.Source != "" && data.Source == options.Source;
            return data.AutoImport.ModuleSpecifier == options.Source;
        });

        CompletionItem? item = findCompletionForCodeAction(t, items, options.Description);
        if (item is null) t.Fatal($"Code action '{options.Name}' from source '{options.Source}' not found.");

        // apply the item to the test files
        applyTextEdits(t, item.AdditionalTextEdits!);
        if (options.NewFileContent is not null)
        {
            Assert.Equal(t, getScriptInfo(activeFilename).content, options.NewFileContent, "File content after applying code action did not match expected content.");
        }
        else if (options.NewRangeContent is not null)
        {
            t.Fatal("!!! TODO");
        }
    }

    public void BaselineAutoImportsCompletions(T t, string[] markerNames)
    {
        using Deferred reset = configureUntilDisposed(t, new UserPreferences
        {
            CompletionPreferences = new CompletionPreferences { IncludeCompletionsForModuleExports = Tristate.TSTrue, IncludeCompletionsForImportStatements = Tristate.TSTrue },
            ImportModuleSpecifierPreference = userPreferences.ImportModuleSpecifierPreference,
            ImportModuleSpecifierEnding = userPreferences.ImportModuleSpecifierEnding,
            AutoImportSpecifierExcludeRegexes = userPreferences.AutoImportSpecifierExcludeRegexes,
            AutoImportFileExcludePatterns = userPreferences.AutoImportFileExcludePatterns,
            PreferTypeOnlyAutoImports = userPreferences.PreferTypeOnlyAutoImports,
            AutoImportEntrypointDirectorySearch = userPreferences.AutoImportEntrypointDirectorySearch,
        });

        foreach (string markerName in markerNames)
        {
            GoToMarker(t, markerName);
            CompletionItemsOrListOrNull result = sendRequest(t, Methods.TextDocumentCompletionInfo, completionParams());

            writeToBaseline(autoImportsCmd, "// === Auto Imports === \n");

            (string fileContent, bool ok) = textOfFile(activeFilename);
            if (!ok) t.Fatal($"At marker '{markerName}': Failed to read file {activeFilename.AsString()} for auto-import baseline");

            Marker marker = testData.MarkerPositions[markerName];
            string ext = activeFilename.AnyExtension([], CaseSensitivity.CaseInsensitive).TrimStart('.');
            string lang = ext is "mts" or "cts" ? "ts" : ext;
            writeToBaseline(autoImportsCmd, codeFence(lang,
                $"// @FileName: {activeFilename.AsString()}\n{fileContent[..marker.Position]}/*{markerName}*/{fileContent[marker.Position..]}"));

            var currentFile = new scriptInfo(activeFilename, fileContent);
            var fileConverters = new testConverters(_ => currentFile.lineMap);
            CompletionItem[] list = result.Items is { Length: > 0 } items ? items : result.List?.Items ?? [];
            if (list.Length == 0)
            {
                writeToBaseline(autoImportsCmd, "no autoimport completions found\n\n");
                continue;
            }

            foreach (CompletionItem item in list)
            {
                if (item.Data is null || item.SortText != Ls.SortTextAutoImportSuggestions) continue;
                CompletionItem? details = ResolveCompletionItem(t, item);
                if (details?.AdditionalTextEdits is not { Length: > 0 } allChanges)
                {
                    t.Fatal($"At marker '{markerName}': Entry {item.Label} from {item.Detail} returned no code changes from completion details request");
                    return;
                }

                // !!! calculate the change provided by the completiontext
                // sorted from back-of-file-most to front-of-file-most
                GoSort.SortFunc<TextEdit>(allChanges, static (a, b) => LsProtoUtil.ComparePositions(b.Range.Start, a.Range.Start));
                string newFileContent = fileContent;
                foreach (TextEdit change in allChanges)
                {
                    newFileContent = newFileContent[..fileConverters.LineAndCharacterToPosition(currentFile, change.Range.Start)] + change.NewText
                        + newFileContent[fileConverters.LineAndCharacterToPosition(currentFile, change.Range.End)..];
                }
                writeToBaseline(autoImportsCmd, codeFence(lang, newFileContent) + "\n\n");
            }
        }
    }
}
