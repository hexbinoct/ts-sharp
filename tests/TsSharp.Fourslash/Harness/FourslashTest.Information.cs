// Ported from TypeScript v7.1.2: tsc/internal/fourslash/fourslash.go (hover, signature help, JSX closing tags, linked editing, inlay hints)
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

/// <summary>All fields are optional: only specified fields will be verified.</summary>
internal sealed class VerifySignatureHelpOptions
{
    /// <summary>The full signature text (e.g., "fn(x: string, y: number): void").</summary>
    public string Text = "";

    /// <summary>The documentation comment for the signature.</summary>
    public string DocComment = "";

    /// <summary>The expected number of parameters.</summary>
    public int ParameterCount;

    /// <summary>The expected name of the active parameter.</summary>
    public string ParameterName = "";

    /// <summary>The expected label of the active parameter (e.g., "x: string").</summary>
    public string ParameterSpan = "";

    /// <summary>The documentation for the active parameter.</summary>
    public string ParameterDocComment = "";

    /// <summary>The expected number of overloads (signatures).</summary>
    public int OverloadsCount;

    /// <summary>Overrides which signature to check (default: ActiveSignature).</summary>
    public int OverrideSelectedItemIndex;

    /// <summary>If the signature has a rest parameter.</summary>
    public bool IsVariadic;

    /// <summary>True when IsVariadic was explicitly set (to distinguish from default false).</summary>
    public bool IsVariadicSet;
}

internal sealed class SignatureHelpCase
{
    public SignatureHelpContext? Context;
    public object? MarkerInput;
    public SignatureHelp? Expected;
}

internal sealed partial class FourslashTest
{
    // ---- hover -------------------------------------------------------------------------------------------------

    private Hover? hoverAt(T t, RootedFilePath fileName, Position position, int? verbosityLevel = null) =>
        sendRequest(t, Methods.TextDocumentHoverInfo, new HoverParams { TextDocument = documentOf(fileName), Position = position, VerbosityLevel = verbosityLevel }).Hover;

    private void baselineTooltips<TItem>(T t, string command, string opName, markersAndItems<TItem> markersAndItems,
        Func<TItem?, Range?> getRange, Func<TItem, IReadOnlyList<string>?> getTooltipLines) where TItem : class, ILspWritable
    {
        addResultToBaseline(t, command, annotateContentWithTooltips(t, markersAndItems, opName, getRange, getTooltipLines));
        writeToBaseline(command, markersAndItems.ToJson());
    }

    public void VerifyBaselineHover(T t) =>
        baselineTooltips(t, quickInfoCmd, "quickinfo", forNamedMarkers(marker => hoverAt(t, marker.FileName(), marker.LSPosition)), static item => item?.Range, hoverLines);

    private static List<string> hoverLines(Hover item)
    {
        var result = new List<string>();
        if (item.Contents.MarkupContent is { } markup) result.AddRange(markup.Value.Split('\n'));
        if (item.Contents.String is { } text) result.AddRange(text.Split('\n'));
        if (item.Contents.MarkedStringWithLanguage is { } marked) addMarkedString(marked);
        foreach (StringOrMarkedStringWithLanguage ms in item.Contents.MarkedStrings ?? [])
        {
            if (ms.MarkedStringWithLanguage is { } withLanguage) addMarkedString(withLanguage);
            else result.Add(ms.String!);
        }
        return result;

        void addMarkedString(MarkedStringWithLanguage ms) => result.AddRange(["```" + ms.Language, ms.Value, "```"]);
    }

    /// <summary>
    /// Like <see cref="VerifyBaselineHover"/>, but asserts on the VS-specific rich hover content (Hover.VSRawContent, the
    /// "_vs_rawContent" wire field) that the LSP server emits for clients advertising VSSupportsVisualStudioExtensions.
    /// </summary>
    public void VerifyBaselineVSHover(T t) =>
        baselineTooltips(t, vsQuickInfoCmd, "vsquickinfo", forNamedMarkers(marker => hoverAt(t, marker.FileName(), marker.LSPosition)), static item => item?.Range, static item =>
        {
            if (item.VSRawContent is null) return ["(no _vs_rawContent; is VSSupportsVisualStudioExtensions set on the test's ClientCapabilities?)"];
            var lines = new List<string>();
            renderVSContainerElement(item.VSRawContent, "", lines);
            return lines;
        });

    /// <summary>
    /// Renders a VS rich-content container element (icon + colorized runs, possibly nested for the stacked
    /// display-line/documentation shape) into readable baseline lines.
    /// </summary>
    private static void renderVSContainerElement(VSContainerElement el, string indent, List<string> lines)
    {
        lines.Add($"{indent}ContainerElement (Style={el.Style})");
        string childIndent = indent + "  ";
        foreach (VSImageElementOrClassifiedTextElementOrContainerElement child in el.Elements)
        {
            if (child.ImageElement is { } image)
            {
                lines.Add($"{childIndent}ImageElement {{ Guid: {image.ImageId.Guid}, Id: 0x{image.ImageId.Id:X} }}");
            }
            else if (child.ClassifiedTextElement is { } text)
            {
                lines.Add(childIndent + "ClassifiedTextElement");
                foreach (VSClassifiedTextRun run in text.Runs) lines.Add($"{childIndent}  [{run.ClassificationTypeName}] {Strconv.Quote(run.Text)}");
            }
            else if (child.ContainerElement is { } container)
            {
                renderVSContainerElement(container, childIndent, lines);
            }
            else
            {
                lines.Add(childIndent + "<empty union element>");
            }
        }
    }

    private sealed class hoverWithVerbosity(Hover? hover, int verbosityLevel) : ILspWritable
    {
        internal readonly Hover? Hover = hover;
        internal readonly int VerbosityLevel = verbosityLevel;

        public void Write(LspWriter w)
        {
            w.BeginObject();
            w.Name("\"hover\":"u8);
            w.Value(Hover);
            w.Name("\"verbosityLevel\":"u8);
            w.Integer(VerbosityLevel);
            w.EndObject();
        }
    }

    /// <summary>Extracts the text content from a hover response for comparison.</summary>
    private static string hoverContentString(Hover? hover) => hover?.Contents.MarkupContent?.Value ?? hover?.Contents.String ?? "";

    public void VerifyBaselineHoverWithVerbosity(T t, Dictionary<string, int[]> verbosityLevels)
    {
        var markersAndItems = new markersAndItems<hoverWithVerbosity>(this);
        foreach (Marker marker in Markers())
        {
            if (marker.Name is null) continue;
            int[] levels = verbosityLevels.GetValueOrDefault(marker.Name) ?? [0];
            for (int i = 0; i < levels.Length; i++)
            {
                int level = levels[i];
                var item = new hoverWithVerbosity(hoverAt(t, marker.FileName(), marker.LSPosition, level > 0 ? level : null), level);
                // If the previous level said it can't expand further, verify the hover
                // content is identical, meaning the flag was accurate.
                if (i > 0 && level > levels[i - 1] && markersAndItems.Items[^1].item?.Hover is { CanIncreaseVerbosity: false } previous)
                {
                    string prevContent = hoverContentString(previous);
                    string curContent = hoverContentString(item.Hover);
                    if (prevContent != curContent)
                    {
                        t.Error($"At marker {Strconv.Quote(marker.Name)}: verbosity level {level} response differs from level {levels[i - 1]}, but level {levels[i - 1]} had canIncreaseVerbosity=false.\n"
                            + $"  level {levels[i - 1]}: {prevContent}\n  level {level}: {curContent}");
                    }
                }
                markersAndItems.Items.Add((marker, item));
            }
        }

        baselineTooltips(t, quickInfoCmd, "quickinfo", markersAndItems, static item => item?.Hover?.Range, static item =>
            item.Hover is null ? null : [.. hoverLines(item.Hover), $"(verbosity level: {item.VerbosityLevel})"]);
    }

    // !!! expected tags
    public void VerifyQuickInfoAt(T t, string marker, string expectedText, string expectedDocumentation)
    {
        GoToMarker(t, marker);
        VerifyQuickInfoIs(t, expectedText, expectedDocumentation);
    }

    public void VerifyQuickInfoIs(T t, string expectedText, string expectedDocumentation)
    {
        string prefix = getCurrentPositionPrefix();
        Hover? hover = hoverAt(t, activeFilename, currentCaretPosition);
        if (hover is null) t.Fatal(prefix + "Expected hover result but got nil");
        if (hover.Contents.MarkupContent is null) t.Fatal($"{prefix}Expected markup content, got: {Comparison.Diff.Show(hover.Contents)}");
        Assert.Equal(t, hover.Contents.MarkupContent.Value, $"```typescript\n{expectedText}\n```\n{expectedDocumentation}", prefix + "Hover markdown content mismatch");
    }

    public void VerifyQuickInfoExists(T t)
    {
        if (existingQuickInfo(t) is null) t.Fatal($"Expected non-nil hover content at marker '{lastKnownMarkerName}'");
    }

    public void VerifyNotQuickInfoExists(T t)
    {
        if (existingQuickInfo(t) is { } hover) t.Fatal($"Expected empty hover content at marker '{lastKnownMarkerName}', got '{Comparison.Diff.Show(hover)}'");
    }

    /// <summary>Go: <c>quickInfoIsEmpty</c>.</summary>
    private Hover? existingQuickInfo(T t)
    {
        Hover? hover = hoverAt(t, activeFilename, currentCaretPosition);
        return hover?.Contents is { MarkupContent: null, MarkedStrings: null, String: null } ? null : hover;
    }

    // ---- signature help ----------------------------------------------------------------------------------------

    private SignatureHelp? signatureHelpAt(T t, RootedFilePath fileName, Position position, SignatureHelpContext? context = null) =>
        sendRequest(t, Methods.TextDocumentSignatureHelpInfo, new SignatureHelpParams { TextDocument = documentOf(fileName), Position = position, Context = context }).SignatureHelp;

    public void VerifyBaselineSignatureHelp(T t) =>
        // SignatureHelp doesn't have a range like hover does
        baselineTooltips(t, signatureHelpCmd, "signaturehelp", forNamedMarkers(marker => signatureHelpAt(t, marker.FileName(), marker.LSPosition)), static _ => null, item => signatureHelpLines(t, item));

    private static List<string> signatureHelpLines(T t, SignatureHelp item)
    {
        // (Go writes this also for null, but then never asks for the lines.)
        if (item.Signatures.Length == 0) return ["No signature help available"];

        // Show active signature if specified, otherwise first signature
        SignatureInformation sig = item.Signatures[item.ActiveSignature < item.Signatures.Length ? (int)item.ActiveSignature.Value : 0];

        // Build signature display
        string signatureLine = sig.Label;
        string activeParamLine = "";

        // Show active parameter if specified, and the signature text.
        // Determine active parameter: per-signature takes precedence over top-level per LSP spec
        // "If provided (or `null`), this is used in place of `SignatureHelp.activeParameter`."
        if ((sig.ActiveParameter ?? item.ActiveParameter)?.Uinteger is { } activeParamIndex && activeParamIndex < sig.Parameters?.Length)
        {
            ParameterInformation activeParam = sig.Parameters[activeParamIndex];

            // Get the parameter label and bold the parameter text within the original string.
            string activeParamLabel = "";
            if (activeParam.Label.String is { } label)
            {
                activeParamLabel = label;
            }
            else if (activeParam.Label.Tuple is (uint start, uint end))
            {
                // UTF16: Go slices the bytes of the label.
                byte[] bytes = Encoding.UTF8.GetBytes(signatureLine);
                activeParamLabel = Encoding.UTF8.GetString(bytes[(int)start..(int)end]);
            }
            else
            {
                t.Fatal("Unsupported param label kind.");
            }
            int index = signatureLine.IndexOf(activeParamLabel, StringComparison.Ordinal);
            if (index >= 0) signatureLine = $"{signatureLine[..index]}**{activeParamLabel}**{signatureLine[(index + activeParamLabel.Length)..]}";

            if (activeParam.Documentation is { } documentation) activeParamLine = $"- `{activeParamLabel}`: {documentation.AsString()}";
        }

        var result = new List<string> { signatureLine };
        if (activeParamLine != "") result.Add(activeParamLine);

        // ORIGINALLY we would "only display signature documentation on the last argument when multiple arguments are marked".
        // !!!
        // Note that this is harder than in Strada, because LSP signature help has no concept of
        // applicable spans.
        if (sig.Documentation is { } signatureDocumentation) result.AddRange(signatureDocumentation.AsString().Split('\n'));
        return result;
    }

    /// <summary>Verifies signature help at the current position matches the expected options.</summary>
    public void VerifySignatureHelp(T t, VerifySignatureHelpOptions expected)
    {
        string prefix = getCurrentPositionPrefix();
        SignatureHelp? help = signatureHelpAt(t, activeFilename, currentCaretPosition);
        if (help is null) t.Fatal($"{prefix}Could not get signature help");

        // Determine which signature to check
        int selectedIndex = expected.OverrideSelectedItemIndex > 0 ? expected.OverrideSelectedItemIndex : (int)(help.ActiveSignature ?? 0);
        if (selectedIndex >= help.Signatures.Length) t.Fatal($"{prefix}Selected signature index {selectedIndex} out of range (have {help.Signatures.Length} signatures)");
        SignatureInformation selectedSig = help.Signatures[selectedIndex];

        void expect(string what, string expectedValue, string actualValue)
        {
            if (expectedValue != "" && expectedValue != actualValue) t.Error($"{prefix}Expected {what} {Strconv.Quote(expectedValue)}, got {Strconv.Quote(actualValue)}");
        }

        if (expected.OverloadsCount > 0 && help.Signatures.Length != expected.OverloadsCount)
        {
            t.Error($"{prefix}Expected {expected.OverloadsCount} overloads, got {help.Signatures.Length}");
        }
        expect("signature text", expected.Text, selectedSig.Label);
        expect("doc comment", expected.DocComment, selectedSig.Documentation?.AsString() ?? "");
        ParameterInformation[] parameters = selectedSig.Parameters ?? [];
        if (expected.ParameterCount > 0 && parameters.Length != expected.ParameterCount)
        {
            t.Error($"{prefix}Expected {expected.ParameterCount} parameters, got {parameters.Length}");
        }

        // Get active parameter
        uint activeParamIndex = selectedSig.ActiveParameter?.Uinteger ?? help.ActiveParameter?.Uinteger ?? 0;
        ParameterInformation? activeParam = activeParamIndex < parameters.Length ? parameters[activeParamIndex] : null;
        if (activeParam is null && (expected.ParameterName != "" || expected.ParameterSpan != "" || expected.ParameterDocComment != ""))
        {
            t.Error($"{prefix}Expected parameter name {Strconv.Quote(expected.ParameterName)}, span {Strconv.Quote(expected.ParameterSpan)}, "
                + $"doc comment {Strconv.Quote(expected.ParameterDocComment)}, but no active parameter");
        }
        if (activeParam is not null)
        {
            string label = activeParam.Label.String ?? "";
            expect("parameter name", expected.ParameterName, parameterName(label));
            expect("parameter span", expected.ParameterSpan, label);
            expect("parameter doc comment", expected.ParameterDocComment, activeParam.Documentation?.AsString() ?? "");
        }

        // Verify isVariadic (check if any parameter starts with "...")
        if (expected.IsVariadicSet)
        {
            bool actualIsVariadic = Array.Exists(parameters, static param => param.Label.String?.StartsWith("...", StringComparison.Ordinal) == true);
            if (actualIsVariadic != expected.IsVariadic) t.Error($"{prefix}Expected isVariadic={expected.IsVariadic}, got {actualIsVariadic}");
        }
    }

    /// <summary>Extracts the name from a label like "x: string" → "x" or "T extends Foo" → "T" or "...x: any[]" → "x".</summary>
    private static string parameterName(string label)
    {
        if (label.StartsWith("...", StringComparison.Ordinal)) label = label[3..];
        int end = label.IndexOf(':');
        if (end < 0) end = label.IndexOf(" extends ", StringComparison.Ordinal);
        return end < 0 ? label : label[..end].Trim();
    }

    public void VerifyNoSignatureHelp(T t) => VerifyNoSignatureHelpWithContext(t, null);

    /// <summary>Verifies that no signature help is available at the current position with a given context.</summary>
    public void VerifyNoSignatureHelpWithContext(T t, SignatureHelpContext? context)
    {
        if (signatureHelpAt(t, activeFilename, currentCaretPosition, context) is { Signatures.Length: > 0 } help)
        {
            t.Error($"{getCurrentPositionPrefix()}Expected no signature help, but got {help.Signatures.Length} signatures");
        }
    }

    public void VerifyNoSignatureHelpForMarkers(T t, params string[] markers) => VerifyNoSignatureHelpForMarkersWithContext(t, null, markers);

    /// <summary>Verifies that no signature help is available at the given markers with a given context.</summary>
    public void VerifyNoSignatureHelpForMarkersWithContext(T t, SignatureHelpContext? context, params string[] markers) =>
        forMarkerInput(t, markers, () => VerifyNoSignatureHelpWithContext(t, context));

    /// <summary>Verifies that signature help is available at the current position with a given context.</summary>
    public void VerifySignatureHelpPresent(T t, SignatureHelpContext? context)
    {
        if (signatureHelpAt(t, activeFilename, currentCaretPosition, context) is not { Signatures.Length: > 0 })
        {
            t.Error($"{getCurrentPositionPrefix()}Expected signature help to be present, but got none");
        }
    }

    /// <summary>Verifies that signature help is available at the given markers with a given context.</summary>
    public void VerifySignatureHelpPresentForMarkers(T t, SignatureHelpContext? context, params string[] markers) =>
        forMarkerInput(t, markers, () => VerifySignatureHelpPresent(t, context));

    /// <summary>
    /// Verifies signature help using detailed SignatureHelpCase objects. This is useful for more complex tests that need to
    /// verify the full signature help response.
    /// </summary>
    public void VerifySignatureHelpWithCases(T t, params SignatureHelpCase[] signatureHelpCases)
    {
        foreach (SignatureHelpCase option in signatureHelpCases)
        {
            forMarkerInput(t, option.MarkerInput, () => assertDeepEqual(t,
                signatureHelpAt(t, activeFilename, currentCaretPosition, option.Context), option.Expected, getCurrentPositionPrefix() + " SignatureHelp mismatch"));
        }
    }

    // ---- JSX closing tags --------------------------------------------------------------------------------------

    private VSOnAutoInsertResponseItem? closingTagAt(T t, RootedFilePath fileName, Position position) =>
        sendRequest(t, Methods.TextDocumentVSOnAutoInsertInfo, new VSOnAutoInsertParams { VSTextDocument = documentOf(fileName), VSPosition = position, VSCh = ">" }).VSOnAutoInsertResponseItem;

    public void VerifyJsxClosingTag(T t, Dictionary<string, string?> markersToNewText)
    {
        foreach ((string marker, string? expectedText) in markersToNewText)
        {
            GoToMarker(t, marker);
            VSOnAutoInsertResponseItem? item = closingTagAt(t, activeFilename, currentCaretPosition);
            string? actualText = item?.VSTextEdit?.NewText;
            if (actualText is not null && item!.VSTextEditFormat == InsertTextFormat.Snippet)
            {
                if (!actualText.StartsWith("$0", StringComparison.Ordinal))
                {
                    t.Fatal($"{getCurrentPositionPrefix()}expected JSX closing tag snippet to begin with $0, got {Strconv.Quote(actualText)}");
                }
                actualText = actualText[2..];
            }
            Assert.Equal(t, actualText, expectedText, getCurrentPositionPrefix() + "JSX closing tag text mismatch");
        }
    }

    /// <summary>Generates a baseline for JSX closing tag completions at all markers.</summary>
    public void VerifyBaselineClosingTags(T t) =>
        // Without a range, annotateContentWithTooltips renders the caret marker at the marker position. The text edit's range
        // is zero-width at the cursor, which would render as an empty underline.
        addResultToBaseline(t, closingTagCmd, annotateContentWithTooltips(t, forNamedMarkers(marker => closingTagAt(t, marker.FileName(), marker.LSPosition)), "closing tag", static _ => null,
            static item => item.VSTextEdit is null
                ? ["No closing tag"]
                : [$"{(item.VSTextEditFormat == InsertTextFormat.Snippet ? "snippet" : "plaintext")}: {Strconv.Quote(item.VSTextEdit.NewText)}"]));

    // ---- linked editing ----------------------------------------------------------------------------------------

    private LinkedEditingRanges? linkedEditingRangesAt(T t, RootedFilePath fileName, Position position) =>
        sendRequest(t, Methods.TextDocumentLinkedEditingRangeInfo, new LinkedEditingRangeParams { TextDocument = documentOf(fileName), Position = position }).LinkedEditingRanges;

    public void VerifyBaselineLinkedEditing(T t)
    {
        var baselineBuilder = new StringBuilder();
        int offset = 0;

        // write to baseline in order of file appearance in test data
        foreach (TestFileInfo file in testData.Files)
        {
            baselineBuilder.Append("// === Linked Editing ===\n");
            baselineBuilder.Append("=== ").Append(file.FileName().AsString()).Append(" ===\n");
            var results = new List<LinkedEditingRanges>();
            var found = new HashSet<Range>();
            scriptInfo script = getScriptInfo(file.FileName());

            // request linkedEditing at every position in the file
            for (int i = 0; i < file.Content.Length; i++)
            {
                if (char.IsLowSurrogate(file.Content[i])) continue;
                LinkedEditingRanges? result = linkedEditingRangesAt(t, file.FileName(), converters.PositionToLineAndCharacter(script, i));
                if (result is { Ranges.Length: > 0 } && found.Add(result.Ranges[0])) results.Add(result);
            }

            if (results.Count == 0)
            {
                baselineBuilder.Append(file.Content).Append("\n\n--No linked edits found--\n\n\n");
                continue;
            }

            // sort entries in each file
            GoSort.SortFunc(results, static (a, b) => LsProtoUtil.ComparePositions(a.Ranges[0].Start, b.Ranges[0].Start));
            var baselineDetails = new List<(Position pos, string positionMarker)>();
            var foundEditInfoBuilder = new StringBuilder();
            foreach (LinkedEditingRanges edit in results)
            {
                foreach (Range range in edit.Ranges.AsSpan(0, 2))
                {
                    baselineDetails.Add((range.Start, $"[|/*{offset}*/"));
                    baselineDetails.Add((range.End, "|]"));
                }
                foundEditInfoBuilder.Append(CultureInfo.InvariantCulture, $"\n\n=== {offset} ===\n").Append(LspJson.MarshalIndent(edit, "  "));
                offset++;
            }

            // sort baselineDetails by position
            GoSort.SortStableFunc(baselineDetails, static (a, b) => LsProtoUtil.ComparePositions(a.pos, b.pos));

            // write file content with inline annotations for linked edits
            int lastPosition = 0;
            foreach ((Position pos, string positionMarker) in baselineDetails)
            {
                int currentPosition = converters.LineAndCharacterToPosition(script, pos);
                baselineBuilder.Append(file.Content, lastPosition, currentPosition - lastPosition).Append(positionMarker);
                lastPosition = currentPosition;
            }
            baselineBuilder.Append(file.Content, lastPosition, file.Content.Length - lastPosition).Append(foundEditInfoBuilder).Append("\n\n\n");
        }

        writeToBaseline(linkedEditingCmd, baselineBuilder.ToString());
    }

    public void VerifyLinkedEditing(T t, Dictionary<string, Range[]?> markerNamesToExpected)
    {
        foreach ((string markerName, Range[]? expectedRanges) in markerNamesToExpected)
        {
            GoToMarker(t, markerName);
            Range[] actualRanges = linkedEditingRangesAt(t, activeFilename, currentCaretPosition)?.Ranges ?? [];
            if (expectedRanges is null or [])
            {
                if (actualRanges.Length != 0) t.Fatal($"Expected no linked editing ranges for marker '{markerName}', but found {Comparison.Diff.Show(actualRanges)}");
                continue;
            }
            if (actualRanges.Length == 0) t.Fatal($"Expected linked editing ranges for marker '{markerName}', but found none");
            Assert.Equal(t, actualRanges[0], expectedRanges[0], $"Linked editing ranges for opening element do not match expected for marker '{markerName}'");
            Assert.Equal(t, actualRanges[1], expectedRanges[1], $"Linked editing ranges for closing element do not match expected for marker '{markerName}'");
        }
    }

    // ---- inlay hints -------------------------------------------------------------------------------------------

    public void VerifyBaselineInlayHints(T t, Range? span, UserPreferences? testPreferences)
    {
        scriptInfo script = getScriptInfo(activeFilename);
        Range lspRange = span ?? converters.ToLSPRange(script, new TextRange(0, script.content.Length));
        using Deferred reset = configureUntilDisposed(t, testPreferences ?? UserPreferences.Default);
        InlayHint[] hints = sendRequest(t, Methods.TextDocumentInlayHintInfo, new InlayHintParams { TextDocument = activeDocument(), Range = lspRange }).InlayHints ?? [];

        string[] fileLines = script.content.Split('\n');
        GoSort.SortFunc<InlayHint>(hints, static (a, b) => LsProtoUtil.ComparePositions(a.Position, b.Position));
        var annotations = new List<string>();
        foreach (InlayHint hint in hints)
        {
            foreach (InlayHintLabelPart part in hint.Label.InlayHintLabelParts ?? [])
            {
                // Avoid diffs caused by lib file updates.
                if (part.Location is { } location && isLibFile(location.Uri.FileName().AsString())) part.Location = location with { Range = default };
            }
            annotations.Add($"{fileLines[hint.Position.Line]}\n{new string(' ', (int)hint.Position.Character)}^\n{LspJson.MarshalIndent(hint, "  ")}");
        }

        if (annotations.Count == 0) annotations.Add("=== No inlay hints ===");
        addResultToBaseline(t, inlayHintsCmd, string.Join("\n\n", annotations));
    }
}
