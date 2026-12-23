// Ported from TypeScript v7.1.2: tsc/internal/fourslash/fourslash.go (definitions, references, highlights, symbols, folding, selection, call hierarchy)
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

internal sealed class FoldingRangeLineExpected
{
    public uint StartLine;
    public uint EndLine;
}

internal sealed class VerifyWorkspaceSymbolCase
{
    public string Pattern = "";
    public SymbolInformation[]? Includes;
    public SymbolInformation[]? Exact;
    public UserPreferences? Preferences;
}

internal sealed partial class FourslashTest
{
    /// <summary>Collects all named markers if provided, or defaults to anonymous ranges.</summary>
    private MarkerOrRange[] lookupMarkersOrGetRanges(T t, string[] markers) =>
        markers.Length == 0 ? testData.Ranges : Array.ConvertAll(markers, name => (MarkerOrRange)markerNamed(t, name));

    /// <summary>Go: the parameter type <c>MarkerOrRangeOrName</c>: string | Marker | RangeMarker.</summary>
    private MarkerOrRange markerOrRangeOf(T t, object markerOrRangeOrName) => markerOrRangeOrName switch
    {
        string name => markerNamed(t, name),
        MarkerOrRange markerOrRange => markerOrRange,
        _ => throw new InvalidOperationException($"Invalid marker or range type: {markerOrRangeOrName?.GetType()}. Expected string, Marker, or RangeMarker."),
    };

    // ---- references --------------------------------------------------------------------------------------------

    private ReferenceParams referenceParams() => new()
    {
        TextDocument = activeDocument(),
        Position = currentCaretPosition,
        Context = new ReferenceContext { IncludeDeclaration = true },
    };

    public void VerifyBaselineFindAllReferences(T t, params string[] markers)
    {
        foreach (MarkerOrRange markerOrRange in lookupMarkersOrGetRanges(t, markers))
        {
            // worker in `baselineEachMarkerOrRange`
            GoToMarkerOrRange(t, markerOrRange);
            Location[]? locations = sendRequest(t, Methods.TextDocumentReferencesInfo, referenceParams()).Locations;
            if (locations is null) t.Fatal(getCurrentPositionPrefix() + "Expected references but got nil");
            addResultToBaseline(t, findAllReferencesCmd, getBaselineForLocationsWithFileContents(locations, new baselineFourslashLocationsOptions
            {
                marker = markerOrRange,
                markerName = "/*FIND ALL REFS*/",
            }));
        }
    }

    public void VerifyBaselineVSFindAllReferences(T t, params string[] markers)
    {
        foreach (MarkerOrRange markerOrRange in lookupMarkersOrGetRanges(t, markers))
        {
            GoToMarkerOrRange(t, markerOrRange);
            VSReferenceItemsOrNull result = sendRequest(t, Methods.TextDocumentVSReferencesInfo, referenceParams());
            VSReferenceItem[] items = result.VSReferenceItems ?? [];
            // Sort cross-project results for deterministic baselines
            GoSort.SortStableFunc<VSReferenceItem>(items, static (a, b) =>
            {
                int c = StringUtil.CompareCodePoints(a.VSProjectName ?? "", b.VSProjectName ?? "");
                if (c == 0) c = a.VSLocation.Uri.CompareTo(b.VSLocation.Uri);
                return c != 0 ? c : LsProtoUtil.ComparePositions(a.VSLocation.Range.Start, b.VSLocation.Range.Start);
            });
            // Re-number IDs sequentially after sort
            var idRemap = new Dictionary<int, int>();
            for (int i = 0; i < items.Length; i++)
            {
                idRemap[items[i].VSId] = i;
                items[i].VSId = i;
            }
            foreach (VSReferenceItem item in items)
            {
                if (item.VSDefinitionId is { } definitionId) item.VSDefinitionId = idRemap.GetValueOrDefault(definitionId);
            }
            // Include file contents with markers
            string fileContents = getBaselineForLocationsWithFileContents(Array.ConvertAll(items, static item => item.VSLocation), new baselineFourslashLocationsOptions
            {
                marker = markerOrRange,
                markerName = "/*FIND ALL REFS*/",
            });
            addResultToBaseline(t, vsFindAllReferencesCmd, fileContents + "\n\n" + LspJson.MarshalIndent(result, "  "));
        }
    }

    public void VerifyBaselineCodeLens(T t, UserPreferences? preferences)
    {
        using Deferred reset = configureUntilDisposed(t, preferences);

        bool foundAtLeastOneCodeLens = false;
        var sortedFiles = new List<RootedFilePath>(openFiles);
        sortedFiles.Sort();
        foreach (RootedFilePath openFile in sortedFiles)
        {
            CodeLens[] unresolvedCodeLensList = sendRequest(t, Methods.TextDocumentCodeLensInfo, new CodeLensParams { TextDocument = documentOf(openFile) }).CodeLenses ?? [];
            foreach (CodeLens unresolvedCodeLens in unresolvedCodeLensList)
            {
                foundAtLeastOneCodeLens = true;
                CodeLens? resolvedCodeLens = sendRequest(t, Methods.CodeLensResolveInfo, unresolvedCodeLens);
                if (resolvedCodeLens?.Command is not { } command)
                {
                    t.Fatal("Expected resolved code lens to have a command.");
                    return;
                }
                if (command.CommandName != "") Assert.Equal(t, command.CommandName, showCodeLensLocationsCommandName);

                Location[] locations = [];
                // commandArgs: (DocumentUri, Position, Location[])
                if (command.Arguments is { } commandArgs)
                {
                    (LspArray<Location> list, Exception? err) = LspJson.Unmarshal<LspArray<Location>>(LspJson.Marshal(new LspAnyArray((object?[])commandArgs[2]!)));
                    if (err is not null) t.Fatal($"failed to re-encode code lens locations: {err.Message}");
                    locations = list;
                }

                scriptInfo script = getScriptInfo(openFile);
                MappedSpan<Script>[] ranges = converters.Converters.FromLSPRange<Script>(script, resolvedCodeLens.Range, SpanMapping.Feature.All);
                if (ranges.Length != 1) continue;
                addResultToBaseline(t, codeLensesCmd, getBaselineForLocationsWithFileContents(locations, new baselineFourslashLocationsOptions
                {
                    marker = new RangeMarker { fileName = script.fileName, LSRange = resolvedCodeLens.Range, Range = ranges[0].Span },
                    markerName = "/*CODELENS: " + command.Title + "*/",
                }));
            }
        }

        if (!foundAtLeastOneCodeLens) t.Fatal("Expected at least one code lens in any open file, but got none.");
    }

    // ---- definitions -------------------------------------------------------------------------------------------

    public void VerifyBaselineGoToDefinition(T t, bool includeOriginalSelectionRange, params string[] markers) =>
        verifyBaselineDefinitions(t, goToDefinitionCmd, "/*GOTO DEF*/",
            () => sendRequest(t, Methods.TextDocumentDefinitionInfo, new DefinitionParams { TextDocument = activeDocument(), Position = currentCaretPosition }),
            includeOriginalSelectionRange, markers);

    public void VerifyBaselineGoToTypeDefinition(T t, params string[] markers) =>
        verifyBaselineDefinitions(t, goToTypeDefinitionCmd, "/*GOTO TYPE*/",
            () => sendRequest(t, Methods.TextDocumentTypeDefinitionInfo, new TypeDefinitionParams { TextDocument = activeDocument(), Position = currentCaretPosition }),
            includeOriginalSelectionRange: false, markers);

    public void VerifyBaselineGoToSourceDefinition(T t, params string[] markers) =>
        verifyBaselineDefinitions(t, goToSourceDefinitionCmd, "/*GOTO SOURCE DEF*/",
            () => sendRequest(t, Methods.CustomTextDocumentSourceDefinitionInfo, new TextDocumentPositionParams { TextDocument = activeDocument(), Position = currentCaretPosition }),
            includeOriginalSelectionRange: false, markers);

    public void VerifyBaselineGoToImplementation(T t, params string[] markers) =>
        verifyBaselineDefinitions(t, goToImplementationCmd, "/*GOTO IMPL*/",
            () => sendRequest(t, Methods.TextDocumentImplementationInfo, new ImplementationParams { TextDocument = activeDocument(), Position = currentCaretPosition }),
            includeOriginalSelectionRange: false, markers);

    private void verifyBaselineDefinitions(T t, string definitionCommand, string definitionMarker, Func<LocationOrLocationsOrDefinitionLinksOrNull> getDefinitions,
        bool includeOriginalSelectionRange, string[] markers)
    {
        foreach (MarkerOrRange markerOrRange in lookupMarkersOrGetRanges(t, markers))
        {
            // worker in `baselineEachMarkerOrRange`
            GoToMarkerOrRange(t, markerOrRange);
            LocationOrLocationsOrDefinitionLinksOrNull result = getDefinitions();

            var resultAsSpans = new List<documentSpan>();
            documentSpan? additionalSpan = null;
            if (result.Locations is { } locations)
            {
                foreach (Location location in locations) resultAsSpans.Add(locationToSpan(location));
            }
            else if (result.Location is { } location)
            {
                resultAsSpans.Add(locationToSpan(location));
            }
            else if (result.DefinitionLinks is { } links)
            {
                Range? originRange = null;
                foreach (LocationLink link in links)
                {
                    if (originRange is not null && originRange != link.OriginSelectionRange)
                    {
                        throw new InvalidOperationException("multiple different origin ranges in definition links");
                    }
                    originRange = link.OriginSelectionRange;
                    Range? contextSpan = link.TargetRange != link.TargetSelectionRange && !isStradaServer ? link.TargetRange : null;
                    resultAsSpans.Add(new documentSpan(link.TargetUri, link.TargetSelectionRange, contextSpan));
                }
                if (originRange is not null && includeOriginalSelectionRange)
                {
                    additionalSpan = new documentSpan(LsConvUtil.FileNameToDocumentURI(activeFilename), originRange.Value);
                }
            }

            addResultToBaseline(t, definitionCommand, getBaselineForSpansWithFileContents(resultAsSpans, new baselineFourslashLocationsOptions
            {
                marker = markerOrRange,
                markerName = definitionMarker,
                additionalSpan = additionalSpan,
                preserveResultOrder = definitionCommand == goToSourceDefinitionCmd,
            }));
        }
    }

    // ---- highlights --------------------------------------------------------------------------------------------

    public void VerifyBaselineDocumentHighlights(T t, UserPreferences? preferences, params object[] markerOrRangeOrNames) =>
        VerifyBaselineDocumentHighlightsWithOptions(t, preferences, null, markerOrRangeOrNames);

    public void VerifyBaselineDocumentHighlightsWithOptions(T t, UserPreferences? preferences, string[]? filesToSearch, params object[] markerOrRangeOrNames)
    {
        foreach (object markerOrRangeOrName in markerOrRangeOrNames)
        {
            MarkerOrRange markerOrRange = markerOrRangeOf(t, markerOrRangeOrName);
            goToMarker(t, markerOrRange);

            var spans = new List<Location>();
            string header = "";
            if (filesToSearch is { Length: > 0 })
            {
                // Multi-file: use the custom method.
                MultiDocumentHighlight[]? multiHighlights = sendRequest(t, Methods.CustomTextDocumentMultiDocumentHighlightInfo, new MultiDocumentHighlightParams
                {
                    TextDocument = activeDocument(),
                    Position = currentCaretPosition,
                    FilesToSearch = Array.ConvertAll(filesToSearch, static file => LsConvUtil.FileNameToDocumentURI(TsPathUtil.ToRootedFilePath(file, rootDir))),
                }).MultiDocumentHighlights;
                foreach (MultiDocumentHighlight mh in multiHighlights ?? [])
                {
                    foreach (DocumentHighlight h in mh.Highlights) spans.Add(new Location(mh.Uri, h.Range));
                }

                header = "// filesToSearch:\n";
                foreach (string file in filesToSearch) header += $"//   {file}\n";
                header += "\n";
            }
            else
            {
                // Single-file: use the standard LSP method.
                DocumentHighlight[]? highlights = sendRequest(t, Methods.TextDocumentDocumentHighlightInfo,
                    new DocumentHighlightParams { TextDocument = activeDocument(), Position = currentCaretPosition }).DocumentHighlights;
                foreach (DocumentHighlight h in highlights ?? []) spans.Add(new Location(LsConvUtil.FileNameToDocumentURI(activeFilename), h.Range));
            }

            // Add result to baseline
            addResultToBaseline(t, documentHighlightsCmd, header + getBaselineForLocationsWithFileContents(spans, new baselineFourslashLocationsOptions
            {
                marker = markerOrRange,
                markerName = "/*HIGHLIGHTS*/",
            }));
        }
    }

    // ---- symbols -----------------------------------------------------------------------------------------------

    public void VerifyBaselineWorkspaceSymbol(T t, string query)
    {
        SymbolInformation[]? symbols = sendRequest(t, Methods.WorkspaceSymbolInfo, new WorkspaceSymbolParams { Query = query }).SymbolInformations;
        var locationToText = new Dictionary<Location, SymbolInformation>();
        var groupedRanges = new MultiMap<DocumentUri, documentSpan>();
        foreach (SymbolInformation symbol in symbols ?? [])
        {
            groupedRanges.Add(symbol.Location.Uri, locationToSpan(symbol.Location));
            locationToText[symbol.Location] = symbol;
        }
        addResultToBaseline(t, "workspaceSymbol", getBaselineForGroupedSpansWithFileContents(groupedRanges, new baselineFourslashLocationsOptions
        {
            getLocationData = span => symbolInformationToData(locationToText[new Location(span.uri, span.textSpan)]),
        }));
    }

    /// <summary><c>verify.navigateTo</c> in Strada.</summary>
    public void VerifyWorkspaceSymbol(T t, VerifyWorkspaceSymbolCase[] cases)
    {
        UserPreferences originalPreferences = userPreferences;
        foreach (VerifyWorkspaceSymbolCase testCase in cases)
        {
            Configure(t, testCase.Preferences ?? UserPreferences.Default);
            SymbolInformation[]? actual = sendRequest(t, Methods.WorkspaceSymbolInfo, new WorkspaceSymbolParams { Query = testCase.Pattern, TextDocument = activeDocument() }).SymbolInformations;
            if (actual is null) t.Fatal("Expected non-nil symbol information array from workspace symbol request");
            string prefix = $"Workspace symbols mismatch with pattern '{testCase.Pattern}'";
            if (testCase.Includes is not null)
            {
                if (testCase.Exact is not null) t.Fatal("Test case cannot have both 'Includes' and 'Exact' fields set");
                foreach (SymbolInformation sym in testCase.Includes)
                {
                    SymbolInformation? actualSym = Array.FindLast(actual, candidate => candidate.Name == sym.Name && candidate.Location == sym.Location);
                    if (actualSym is null) t.Fatal($"{prefix}: Expected symbol '{sym.Name}' at location '{sym.Location}' not found");
                    assertDeepEqual(t, actualSym, sym, $"{prefix}: Symbol '{sym.Name}' at location '{sym.Location}' mismatch");
                }
            }
            else
            {
                if (testCase.Exact is null) t.Fatal("Test case must have either 'Includes' or 'Exact' field set");
                assertDeepEqual(t, actual, testCase.Exact, prefix);
            }
        }
        Configure(t, originalPreferences);
    }

    public void VerifyBaselineDocumentSymbol(T t)
    {
        DocumentSymbol[] symbols = sendRequest(t, Methods.TextDocumentDocumentSymbolInfo, new DocumentSymbolParams { TextDocument = activeDocument() }).DocumentSymbols ?? [];
        DocumentUri uri = LsConvUtil.FileNameToDocumentURI(activeFilename);
        // The same logical symbol can be reached more than once (e.g. a merged declaration): deduplicate by value.
        var symbolBySpan = new Dictionary<(Range textSpan, Range contextSpan), DocumentSymbol>();
        var spans = new List<documentSpan>();
        void collectDocumentSymbolSpans(DocumentSymbol symbol)
        {
            if (symbolBySpan.TryAdd((symbol.SelectionRange, symbol.Range), symbol)) spans.Add(new documentSpan(uri, symbol.SelectionRange, symbol.Range));
            foreach (DocumentSymbol child in symbol.Children ?? []) collectDocumentSymbolSpans(child);
        }
        foreach (DocumentSymbol symbol in symbols) collectDocumentSymbolSpans(symbol);

        addResultToBaseline(t, documentSymbolsCmd, getBaselineForSpansWithFileContents(spans, new baselineFourslashLocationsOptions
        {
            getLocationData = span =>
            {
                DocumentSymbol symbol = symbolBySpan[(span.textSpan, span.contextSpan!.Value)];
                return $"{{| name: {symbol.Name}, kind: {symbol.Kind.String()} |}}";
            },
        }));

        var detailsBuilder = new StringBuilder();
        void writeDocumentSymbolDetails(DocumentSymbol[] list, int indent)
        {
            foreach (DocumentSymbol symbol in list)
            {
                detailsBuilder.Append(' ', indent * 2).Append('(').Append(symbol.Kind.String()).Append(") ").Append(symbol.Name).Append('\n');
                if (symbol.Children is not null) writeDocumentSymbolDetails(symbol.Children, indent + 1);
            }
        }
        writeDocumentSymbolDetails(symbols, 0);
        writeToBaseline(documentSymbolsCmd, "\n\n// === Details ===\n" + detailsBuilder);
    }

    // ---- folding -----------------------------------------------------------------------------------------------

    private FoldingRange[] foldingRanges(T t)
    {
        FoldingRange[]? ranges = sendRequest(t, Methods.TextDocumentFoldingRangeInfo, new FoldingRangeParams { TextDocument = activeDocument() }).FoldingRanges;
        if (ranges is null) t.Fatal("Nil response received for folding range request");
        return ranges;
    }

    public void VerifyOutliningSpans(T t, params FoldingRangeKind[] foldingRangeKind)
    {
        FoldingRange[] actualRanges = foldingRanges(t);
        // Filter by kind if specified
        if (foldingRangeKind.Length > 0) actualRanges = Array.FindAll(actualRanges, r => r.Kind == foldingRangeKind[0]);

        if (actualRanges.Length != Ranges().Length)
        {
            t.Fatal($"verifyOutliningSpans failed - expected total spans to be {Ranges().Length}, but was {actualRanges.Length}");
        }

        GoSort.SortFunc<RangeMarker>(Ranges(), static (a, b) => LsProtoUtil.ComparePositions(a.LSPos(), b.LSPos()));

        for (int i = 0; i < actualRanges.Length; i++)
        {
            FoldingRange actualRange = actualRanges[i];
            var actual = new Range(new Position(actualRange.StartLine, actualRange.StartCharacter!.Value), new Position(actualRange.EndLine, actualRange.EndCharacter!.Value));
            Range expected = Ranges()[i].LSRange;
            if (actual != expected) t.Fatal($"verifyOutliningSpans failed - span {i + 1} has invalid positions:\n  actual: {actual}\n  expected: {expected}");
        }
    }

    /// <summary>
    /// Verifies folding ranges by comparing only start and end lines. This is useful for testing with lineFoldingOnly where
    /// character positions are ignored.
    /// </summary>
    public void VerifyFoldingRangeLines(T t, FoldingRangeLineExpected[]? expected)
    {
        expected ??= [];
        FoldingRange[] actualRanges = foldingRanges(t);
        if (actualRanges.Length != expected.Length) t.Fatal($"verifyFoldingRangeLines failed - expected {expected.Length} ranges, got {actualRanges.Length}");
        for (int i = 0; i < expected.Length; i++)
        {
            FoldingRangeLineExpected exp = expected[i];
            FoldingRange got = actualRanges[i];
            if (got.StartLine != exp.StartLine || got.EndLine != exp.EndLine)
            {
                t.Error($"verifyFoldingRangeLines failed - range {i}: expected (startLine={exp.StartLine}, endLine={exp.EndLine}), got (startLine={got.StartLine}, endLine={got.EndLine})");
            }
        }
    }

    // ---- selection ranges --------------------------------------------------------------------------------------

    public void VerifyBaselineSelectionRanges(T t)
    {
        var result = new StringBuilder();
        Marker[] markers = Markers();
        for (int i = 0; i < markers.Length; i++)
        {
            Marker marker = markers[i];
            if (i > 0) result.Append('\n').Append('=', 80).Append("\n\n");

            scriptInfo script = getScriptInfo(marker.FileName());
            string fileContent = script.content;

            // Add the marker position indicator
            result.Append(fileContent, 0, marker.Position).Append("/**/").Append(fileContent, marker.Position, fileContent.Length - marker.Position).Append('\n');

            // Get selection ranges at this marker
            SelectionRange[]? selectionRanges = sendRequest(t, Methods.TextDocumentSelectionRangeInfo,
                new SelectionRangeParams { TextDocument = documentOf(marker.FileName()), Positions = [marker.LSPosition] }).SelectionRanges;
            if (selectionRanges is null or [])
            {
                result.Append("No selection ranges available\n");
                continue;
            }

            // Add blank line after source code section
            result.Append('\n');

            // Walk through the selection range chain
            for (SelectionRange? selectionRange = selectionRanges[0]; selectionRange is not null; selectionRange = selectionRange.Parent)
            {
                string masked = maskOutside(fileContent, converters.LineAndCharacterToPosition(script, selectionRange.Range.Start), converters.LineAndCharacterToPosition(script, selectionRange.Range.End));
                // Add blank line before multi-line ranges
                if (masked.Contains('\n')) result.Append('\n');
                result.Append(masked);
                if (!masked.EndsWith('\n')) result.Append('\n');
            }
        }
        string text = result.ToString();
        addResultToBaseline(t, smartSelectionCmd, text.EndsWith('\n') ? text[..^1] : text);
    }

    /// <summary>Creates a masked version of the file showing only the range.</summary>
    private static string maskOutside(string fileContent, int start, int end)
    {
        // UTF16: Go compares the index of a character with byte offsets; do the same.
        start = Encoding.UTF8.GetByteCount(fileContent.AsSpan(0, start));
        end = Encoding.UTF8.GetByteCount(fileContent.AsSpan(0, end));
        var masked = new StringBuilder();
        int index = 0;
        foreach (Rune ch in fileContent.EnumerateRunes())
        {
            bool isInside = index >= start && index < end;
            index++;
            // Keep line breaks as-is, with an arrow; keep characters in the selection range and replace those outside
            if (ch.Value is '\n' or '\r') masked.Append('↲').Append((char)ch.Value);
            else if (!isInside) masked.Append(' ');
            else if (ch.Value == ' ') masked.Append('•');
            else masked.Append(ch.ToString());
        }

        // Remove blank lines
        var nonBlankLines = new List<string>();
        foreach (string line in masked.ToString().Split('\n'))
        {
            if (line.Trim() is not ("" or "↲")) nonBlankLines.Add(line);
        }
        string text = string.Join('\n', nonBlankLines);

        // Find leading and trailing width of non-whitespace characters
        int leadingWidth = 0;
        while (leadingWidth < text.Length && !isRealCharacter(text[leadingWidth])) leadingWidth++;
        if (leadingWidth == text.Length) return text;
        int trailingWidth = text.Length - 1;
        while (!isRealCharacter(text[trailingWidth])) trailingWidth--;

        // Clean up middle section
        string middle = text[leadingWidth..(trailingWidth + 1)].Replace('•', ' ').Replace("↲", "", StringComparison.Ordinal);
        return text[..leadingWidth] + middle + text[(trailingWidth + 1)..];

        static bool isRealCharacter(char ch) => ch is not ('•' or '↲') && !StringUtil.IsWhiteSpaceLike(ch);
    }

    // ---- call hierarchy ----------------------------------------------------------------------------------------

    private enum callHierarchyItemDirection
    {
        Root,
        Incoming,
        Outgoing,
    }

    public void VerifyBaselineCallHierarchy(T t)
    {
        CallHierarchyItem[]? items = sendRequest(t, Methods.TextDocumentPrepareCallHierarchyInfo,
            new CallHierarchyPrepareParams { TextDocument = activeDocument(), Position = currentCaretPosition }).CallHierarchyItems;
        if (items is null or [])
        {
            addResultToBaseline(t, callHierarchyCmd, "No call hierarchy items available");
            return;
        }

        var result = new StringBuilder();
        foreach (CallHierarchyItem callHierarchyItem in items)
        {
            formatCallHierarchyItem(t, getOrLoadScriptInfo(callHierarchyItem.Uri.FileName())!, result, callHierarchyItem, callHierarchyItemDirection.Root, [], "");
        }
        string text = result.ToString();
        addResultToBaseline(t, callHierarchyCmd, text.EndsWith('\n') ? text[..^1] : text);
    }

    private void formatCallHierarchyItem(T t, scriptInfo file, StringBuilder result, CallHierarchyItem callHierarchyItem, callHierarchyItemDirection direction,
        HashSet<(DocumentUri, Range, callHierarchyItemDirection)> seen, string prefix)
    {
        bool alreadySeen = !seen.Add((callHierarchyItem.Uri, callHierarchyItem.Range, direction));

        bool skipIncoming = direction == callHierarchyItemDirection.Outgoing;
        bool skipOutgoing = direction == callHierarchyItemDirection.Incoming;
        CallHierarchyIncomingCall[] incomingCalls = [];
        CallHierarchyOutgoingCall[] outgoingCalls = [];
        if (!skipIncoming && !alreadySeen)
        {
            incomingCalls = sendRequest(t, Methods.CallHierarchyIncomingCallsInfo, new CallHierarchyIncomingCallsParams { Item = callHierarchyItem }).CallHierarchyIncomingCalls ?? [];
        }
        if (!skipOutgoing && !alreadySeen)
        {
            outgoingCalls = sendRequest(t, Methods.CallHierarchyOutgoingCallsInfo, new CallHierarchyOutgoingCallsParams { Item = callHierarchyItem }).CallHierarchyOutgoingCalls ?? [];
        }

        string trailingPrefix = prefix;
        result.Append(prefix).Append("╭ name: ").Append(callHierarchyItem.Name).Append('\n');
        result.Append(prefix).Append("├ kind: ").Append(callHierarchyItem.Kind.String().ToLowerInvariant()).Append('\n');
        if (!string.IsNullOrEmpty(callHierarchyItem.Detail)) result.Append(prefix).Append("├ containerName: ").Append(callHierarchyItem.Detail).Append('\n');
        result.Append(prefix).Append("├ file: ").Append(callHierarchyItem.Uri.FileName().AsString()).Append('\n');
        result.Append(prefix).Append("├ span:\n");
        formatCallHierarchyItemSpan(file, result, callHierarchyItem.Range, prefix + "│ ", prefix + "│ ");
        result.Append(prefix).Append("├ selectionSpan:\n");
        formatCallHierarchyItemSpan(file, result, callHierarchyItem.SelectionRange, prefix + "│ ", prefix + "│ ");

        // Handle incoming calls
        if (!skipIncoming)
        {
            if (incomingCalls.Length == 0)
            {
                result.Append(skipOutgoing ? trailingPrefix + "╰" : prefix + "├").Append(" incoming: ").Append(alreadySeen ? "...\n" : "none\n");
            }
            else
            {
                result.Append(prefix).Append("├ incoming:\n");
                for (int i = 0; i < incomingCalls.Length; i++)
                {
                    CallHierarchyIncomingCall incomingCall = incomingCalls[i];
                    scriptInfo fromFile = getOrLoadScriptInfo(incomingCall.From.Uri.FileName())!;
                    result.Append(prefix).Append("│ ╭ from:\n");
                    formatCallHierarchyItem(t, fromFile, result, incomingCall.From, callHierarchyItemDirection.Incoming, seen, prefix + "│ │ ");
                    result.Append(prefix).Append("│ ├ fromSpans:\n");

                    // (outgoingCalls.seen is false here: it is only true together with incomingCalls.seen or without incoming calls)
                    bool isLast = i == incomingCalls.Length - 1 && skipOutgoing;
                    formatCallHierarchyItemSpans(fromFile, result, incomingCall.FromRanges, prefix + "│ │ ", isLast ? trailingPrefix + "╰ ╰ " : prefix + "│ ╰ ");
                }
            }
        }

        // Handle outgoing calls
        if (!skipOutgoing)
        {
            if (outgoingCalls.Length == 0)
            {
                result.Append(trailingPrefix).Append("╰ outgoing: ").Append(alreadySeen ? "...\n" : "none\n");
            }
            else
            {
                result.Append(prefix).Append("├ outgoing:\n");
                for (int i = 0; i < outgoingCalls.Length; i++)
                {
                    CallHierarchyOutgoingCall outgoingCall = outgoingCalls[i];
                    scriptInfo toFile = getOrLoadScriptInfo(outgoingCall.To.Uri.FileName())!;
                    result.Append(prefix).Append("│ ╭ to:\n");
                    formatCallHierarchyItem(t, toFile, result, outgoingCall.To, callHierarchyItemDirection.Outgoing, seen, prefix + "│ │ ");
                    result.Append(prefix).Append("│ ├ fromSpans:\n");
                    formatCallHierarchyItemSpans(file, result, outgoingCall.FromRanges, prefix + "│ │ ",
                        i < outgoingCalls.Length - 1 ? prefix + "│ ╰ " : trailingPrefix + "╰ ╰ ");
                }
            }
        }
    }

    // UTF16: characters of positions and lengths of lines are counted in UTF-8 bytes, as in Go.
    private static void formatCallHierarchyItemSpan(scriptInfo file, StringBuilder result, Range span, string prefix, string closingPrefix)
    {
        Position startLc = span.Start;
        Position endLc = span.End;
        string[] lines = file.content.Split('\n');

        // Calculate line number padding
        int lineNumWidth = (endLc.Line + 1).ToString(CultureInfo.InvariantCulture).Length + 2;

        result.Append(CultureInfo.InvariantCulture, $"{prefix}╭ {file.fileName.AsString()}:{startLc.Line + 1}:{startLc.Character + 1}-{endLc.Line + 1}:{endLc.Character + 1}\n");

        for (uint lineNum = startLc.Line; lineNum <= endLc.Line; lineNum++)
        {
            // Format with line number
            string lineContent = lines[lineNum].TrimEnd('\r', '\n');
            string paddedLineNum = string.Create(CultureInfo.InvariantCulture, $"{lineNum + 1}:").PadLeft(lineNumWidth - 1);
            result.Append(prefix).Append("│ ").Append(paddedLineNum);
            if (lineContent != "") result.Append(' ').Append(lineContent);
            result.Append('\n').Append(prefix).Append("│ ");

            // Add selection carets
            if (startLc == endLc)
            {
                // For empty selections, show a single "<" character
                result.Append(' ', lineNumWidth + (int)startLc.Character).Append("<\n");
                continue;
            }
            int selStart = lineNum == startLc.Line ? (int)startLc.Character : 0;
            int selEnd = lineNum == endLc.Line ? (int)endLc.Character : Encoding.UTF8.GetByteCount(lineContent);
            // Calculate selection length (at least 1)
            result.Append(' ', lineNumWidth + selStart).Append('^', Math.Max(selEnd - selStart, 1)).Append('\n');
        }

        result.Append(closingPrefix).Append("╰\n");
    }

    private static void formatCallHierarchyItemSpans(scriptInfo file, StringBuilder result, Range[] spans, string prefix, string trailingPrefix)
    {
        for (int i = 0; i < spans.Length; i++) formatCallHierarchyItemSpan(file, result, spans[i], prefix, i == spans.Length - 1 ? trailingPrefix : prefix);
    }
}
