// Ported from TypeScript v7.1.2: tsc/internal/fourslash/baselineutil.go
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

/// <summary>
/// Go: <c>documentSpan</c>. A class: Go compares pointers to spans and to context spans, and every span has its own.
/// </summary>
internal sealed class documentSpan(DocumentUri uri, Range textSpan, Range? contextSpan = null)
{
    internal readonly DocumentUri uri = uri;
    internal readonly Range textSpan = textSpan;
    internal readonly Range? contextSpan = contextSpan;
}

internal sealed class baselineFourslashLocationsOptions
{
    // markerInfo
    internal MarkerOrRange? marker; // location
    internal string markerName = ""; // name of the marker to be printed in baseline

    internal string? endMarker;

    internal Func<documentSpan, string?>? startMarkerPrefix;
    internal Func<documentSpan, string?>? endMarkerSuffix;
    internal Func<documentSpan, string>? getLocationData;

    internal documentSpan? additionalSpan;
    internal bool preserveResultOrder;
}

internal enum detailKind
{
    Marker, // /*MARKER*/
    ContextStart, // <|
    TextStart, // [|
    TextEnd, // |]
    ContextEnd, // |>
}

internal sealed class baselineDetail
{
    internal Position pos;
    internal string positionMarker = "";
    internal documentSpan? span;
    internal detailKind kind;
    internal string prefix = "";
    internal string suffix = "";

    internal bool isEnd => kind is detailKind.ContextEnd or detailKind.TextEnd;

    internal bool isStart => kind is detailKind.ContextStart or detailKind.TextStart;

    internal Range getRange() => kind switch
    {
        detailKind.ContextStart or detailKind.ContextEnd => span!.contextSpan!.Value,
        detailKind.TextStart or detailKind.TextEnd => span!.textSpan,
        _ => new Range(pos, pos),
    };
}

internal sealed partial class FourslashTest
{
    private const string autoImportsCmd = "Auto Imports";
    private const string callHierarchyCmd = "Call Hierarchy";
    private const string closingTagCmd = "Closing Tag";
    private const string documentHighlightsCmd = "documentHighlights";
    private const string findAllReferencesCmd = "findAllReferences";
    private const string vsFindAllReferencesCmd = "vsFindAllReferences";
    private const string goToDefinitionCmd = "goToDefinition";
    private const string goToImplementationCmd = "goToImplementation";
    private const string goToSourceDefinitionCmd = "goToSourceDefinition";
    private const string goToTypeDefinitionCmd = "goToType";
    private const string inlayHintsCmd = "Inlay Hints";
    private const string nonSuggestionDiagnosticsCmd = "Syntax and Semantic Diagnostics";
    private const string quickInfoCmd = "QuickInfo";
    private const string vsQuickInfoCmd = "VSQuickInfo";
    private const string linkedEditingCmd = "linkedEditing";
    private const string renameCmd = "findRenameLocations";
    private const string signatureHelpCmd = "SignatureHelp";
    private const string smartSelectionCmd = "Smart Selection";
    private const string codeLensesCmd = "Code Lenses";
    private const string documentSymbolsCmd = "Document Symbols";

    private StringBuilder baselineOf(string command)
    {
        // Single baseline for all commands
        if (state is not null) return state.baseline;
        if (!baselines.TryGetValue(command, out StringBuilder? b)) baselines[command] = b = new StringBuilder();
        return b;
    }

    private void addResultToBaseline(T t, string command, string actual)
    {
        StringBuilder b = baselineOf(command);
        if (b.Length != 0) b.Append("\n\n\n\n");
        b.Append("// === ").Append(command).Append(" ===\n").Append(actual);
    }

    private void writeToBaseline(string command, string content) => baselineOf(command).Append(content);

    private void verifyBaselines(T t)
    {
        if (state is not null) BaselineFiles.Compare(t, "fourslash/state", getBaseFileNameFromTest(t) + ".baseline", state.baseline.ToString());
        foreach ((string command, StringBuilder content) in baselines)
        {
            BaselineFiles.Compare(t, "fourslash/" + normalizeCommandName(command), getBaseFileNameFromTest(t) + "." + getBaselineExtension(command), content.ToString());
        }
    }

    private static string getBaselineExtension(string command) => command switch
    {
        quickInfoCmd or vsQuickInfoCmd or signatureHelpCmd or smartSelectionCmd or inlayHintsCmd or nonSuggestionDiagnosticsCmd
            or documentSymbolsCmd or closingTagCmd or vsFindAllReferencesCmd => "baseline",
        callHierarchyCmd => "callHierarchy.txt",
        autoImportsCmd => "baseline.md",
        linkedEditingCmd => "linkedEditing.txt",
        _ => "baseline.jsonc",
    };

    private static string normalizeCommandName(string command) => StringUtil.LowerFirstChar(command.Replace(" ", "", StringComparison.Ordinal));

    private static documentSpan locationToSpan(Location loc) => new(loc.Uri, loc.Range);

    private string getBaselineForLocationsWithFileContents(IReadOnlyList<Location> locations, baselineFourslashLocationsOptions options)
    {
        var spans = new List<documentSpan>();
        foreach (Location location in locations) spans.Add(locationToSpan(location));
        return getBaselineForSpansWithFileContents(spans, options);
    }

    private string getBaselineForSpansWithFileContents(List<documentSpan> spans, baselineFourslashLocationsOptions options)
    {
        var spansByFile = new MultiMap<DocumentUri, documentSpan>();
        var orderedFiles = new List<DocumentUri>();
        foreach (documentSpan span in spans)
        {
            if (!spansByFile.Has(span.uri)) orderedFiles.Add(span.uri);
            spansByFile.Add(span.uri, span);
        }
        return getBaselineForGroupedSpansWithFileContents(spansByFile, options, options.preserveResultOrder ? orderedFiles : null);
    }

    private string getBaselineForGroupedSpansWithFileContents(MultiMap<DocumentUri, documentSpan> groupedRanges, baselineFourslashLocationsOptions options, List<DocumentUri>? orderedFiles = null)
    {
        // We must always print the file containing the marker,
        // but don't want to print it twice at the end if it already
        // found in a file with ranges.
        bool foundMarker = false;
        bool foundAdditionalLocation = false;
        var spanToContextId = new Dictionary<documentSpan, int>();

        var baselineEntries = new List<string>();
        void addFileEntry(RootedFilePath path)
        {
            DocumentUri fileName = LsConvUtil.FileNameToDocumentURI(path);
            if (groupedRanges.Get(fileName) is not { Count: > 0 } ranges) return;

            (string content, bool ok) = textOfFile(path);
            if (!ok) return;

            if (options.marker is not null && options.marker.FileName() == path) foundMarker = true;
            if (options.additionalSpan is not null && options.additionalSpan.uri == fileName) foundAdditionalLocation = true;
            baselineEntries.Add(getBaselineContentForFile(path, content, ranges, spanToContextId, options));
        }
        if (orderedFiles is not null)
        {
            foreach (DocumentUri uri in orderedFiles) addFileEntry(uri.FileName());
        }
        else if (groupedRanges.Len() != 0)
        {
            foreach (RootedFilePath path in getAccessibleFilePaths(rootDir)) addFileEntry(path);
            foreach (RootedFilePath path in getAccessibleFilePaths(Bundled.BundledUtil.LibDirectoryPath())) addFileEntry(path);
        }

        // In Strada, there is a bug where we only ever add additional spans to baselines if we haven't
        // already added the file to the baseline.
        if (options.additionalSpan is not null && !foundAdditionalLocation)
        {
            RootedFilePath fileName = options.additionalSpan.uri.FileName();
            (string content, bool ok) = textOfFile(fileName);
            if (ok)
            {
                baselineEntries.Add(getBaselineContentForFile(fileName, content, [options.additionalSpan], spanToContextId, options));
                if (options.marker is not null && options.marker.FileName() == fileName) foundMarker = true;
            }
        }

        if (!foundMarker && options.marker is not null)
        {
            // If we didn't find the marker in any file, we need to add it.
            RootedFilePath markerFileName = options.marker.FileName();
            (string content, bool ok) = textOfFile(markerFileName);
            if (ok) baselineEntries.Add(getBaselineContentForFile(markerFileName, content, [], spanToContextId, options));
        }

        // !!! skipDocumentContainingOnlyMarker

        return string.Join("\n\n", baselineEntries);
    }

    private List<RootedFilePath> getAccessibleFilePaths(RootedDirectoryPath root)
    {
        var files = new List<RootedFilePath>();
        if (!vfs.DirectoryExists(root)) return files;
        Exception? err = Vfs.VfsUtil.WalkDir(vfs, (RootedPath)root, (path, entry, err) =>
        {
            if (err is null && entry!.Type == 0) files.Add(TsPathUtil.RootedFilePathFromPath(path));
            return err;
        });
        return err is null ? files : throw new InvalidOperationException("walkdir error during fourslash baseline: " + err.Message, err);
    }

    private (string, bool) textOfFile(RootedFilePath fileName) =>
        openFiles.Contains(fileName) ? (getScriptInfo(fileName).content, true) : vfs.ReadFile(fileName);

    private static string getBaselineContentForFile(RootedFilePath fileName, string content, IReadOnlyList<documentSpan> spansInFile,
        Dictionary<documentSpan, int> spanToContextId, baselineFourslashLocationsOptions options)
    {
        var details = new List<baselineDetail>();
        bool canDetermineContextIdInline = true;

        bool hasMarker = options.marker is not null && options.marker.FileName() == fileName;
        if (hasMarker) details.Add(new baselineDetail { pos = options.marker!.LSPos(), positionMarker = options.markerName });

        foreach (documentSpan span in spansInFile)
        {
            int contextSpanIndex = details.Count;

            // Add context span markers if present
            if (span.contextSpan is { } contextSpan)
            {
                details.Add(new baselineDetail { pos = contextSpan.Start, positionMarker = "<|", span = span, kind = detailKind.ContextStart });

                // Check if context span starts after text span
                if (LsProtoUtil.ComparePositions(contextSpan.Start, span.textSpan.Start) > 0) canDetermineContextIdInline = false;
            }

            int textSpanIndex = details.Count;
            string startMarker = "[|" + options.getLocationData?.Invoke(span);
            details.Add(new baselineDetail { pos = span.textSpan.Start, positionMarker = startMarker, span = span, kind = detailKind.TextStart });
            details.Add(new baselineDetail { pos = span.textSpan.End, positionMarker = options.endMarker ?? "|]", span = span, kind = detailKind.TextEnd });

            if (span.contextSpan is { } context)
            {
                details.Add(new baselineDetail { pos = context.End, positionMarker = "|>", span = span, kind = detailKind.ContextEnd });
            }

            if (options.startMarkerPrefix?.Invoke(span) is { } startPrefix)
            {
                // Special case: if this span starts at the same position as the provided marker,
                // we want the span's prefix to appear before the marker name.
                // i.e. We want `/*START PREFIX*/A: /*RENAME*/[|ARENAME|]`,
                // not `/*RENAME*//*START PREFIX*/A: [|ARENAME|]`
                if (hasMarker && span.textSpan.Start == options.marker!.LSPos())
                {
                    if (details[0].prefix != "") throw new InvalidOperationException("Expected only single prefix at marker location");
                    details[0].prefix = startPrefix;
                }
                else if (span.contextSpan?.Start == span.textSpan.Start)
                {
                    details[contextSpanIndex].prefix = startPrefix;
                }
                else
                {
                    details[textSpanIndex].prefix = startPrefix;
                }
            }

            if (options.endMarkerSuffix?.Invoke(span) is { } endSuffix)
            {
                // Same as above for suffixes:
                if (hasMarker && span.textSpan.End == options.marker!.LSPos()) details[0].suffix = endSuffix;
                else if (span.contextSpan?.End == span.textSpan.End) details[textSpanIndex + 2].suffix = endSuffix;
                else details[textSpanIndex + 1].suffix = endSuffix;
            }
        }

        // Our preferred way to write markers is
        // /*MARKER*/[| some text |]
        // [| some /*MARKER*/ text |]
        // [| some text |]/*MARKER*/
        GoSort.SortStableFunc(details, static (d1, d2) =>
        {
            int c = LsProtoUtil.ComparePositions(d1.pos, d2.pos);
            if (c != 0 || d1.kind == detailKind.Marker && d2.kind == detailKind.Marker) return c;

            // /*MARKER*/[| some text |]
            if (d1.kind == detailKind.Marker && d2.isStart) return -1;
            if (d2.kind == detailKind.Marker && d1.isStart) return 1;

            // [| some text |]/*MARKER*/
            if (d1.kind == detailKind.Marker && d2.isEnd) return 1;
            if (d2.kind == detailKind.Marker && d1.isEnd) return -1;

            // [||] or <||>
            if (d1.span == d2.span) return d1.kind - d2.kind;

            // ...|><|...
            if (d1.isStart && d2.isEnd) return 1;
            if (d1.isEnd && d2.isStart) return -1;

            // <| ... [| ... |]|>
            if (d1.isEnd && d2.isEnd)
            {
                c = LsProtoUtil.ComparePositions(d2.getRange().Start, d1.getRange().Start);
                return c != 0 ? c : d1.kind - d2.kind;
            }

            // <|[| ... |] ... |>
            // (Go compares d2's end with itself here, so the ends never decide.)
            return d1.kind - d2.kind;
        });
        // !!! if canDetermineContextIdInline

        var textWithContext = new textWithContext(fileName, content);
        for (int index = 0; index < details.Count; index++)
        {
            baselineDetail detail = details[index];
            textWithContext.add(detail);
            textWithContext.pos = detail.pos;
            textWithContext.newContent.Append(detail.prefix).Append(detail.positionMarker);
            switch (detail.kind)
            {
                case detailKind.TextStart when spanToContextId.TryGetValue(detail.span!, out int contextId):
                    bool isAfterContextStart = false;
                    for (int textStartIndex = index - 1; textStartIndex >= 0; textStartIndex--)
                    {
                        baselineDetail textStartDetail = details[textStartIndex];
                        if (textStartDetail.kind == detailKind.ContextStart && textStartDetail.span == detail.span)
                        {
                            isAfterContextStart = true;
                            break;
                        }
                        // Marker is ok to skip over
                        if (textStartDetail.span is not null) break;
                    }
                    // Skip contextId on span thats surrounded by context span immediately
                    if (!isAfterContextStart) textWithContext.newContent.Append(CultureInfo.InvariantCulture, $"{{ contextId: {contextId} |}}");
                    break;
                case detailKind.ContextStart when canDetermineContextIdInline:
                    spanToContextId[detail.span!] = spanToContextId.Count;
                    break;
            }
            textWithContext.newContent.Append(detail.suffix);
        }
        textWithContext.add(null);
        if (textWithContext.newContent.Length != 0)
        {
            textWithContext.readableContents.Append('\n');
            textWithContext.readableJsoncBaseline(textWithContext.newContent.ToString());
        }
        return textWithContext.readableContents.ToString();
    }

    /// <summary>Go: <c>lineSplitter.Split(text, -1)</c> with <c>\r?\n</c>.</summary>
    private static string[] splitLines(string text)
    {
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length - 1; i++)
        {
            if (lines[i].EndsWith('\r')) lines[i] = lines[i][..^1];
        }
        return lines;
    }

    private sealed class textWithContext : Script
    {
        private const int nLinesContext = 4; // number of context lines to write to baseline

        internal readonly StringBuilder readableContents = new(); // builds what will be returned to be written to baseline

        internal readonly StringBuilder newContent = new(); // helper; the part of the original file content to write between details
        internal Position pos;
        private readonly bool isLibFile;
        private readonly RootedFilePath fileName;
        private readonly string content; // content of the original file
        private readonly LSPLineMap lineStarts;
        private readonly testConverters converters;

        // posLineInfo
        private Position? posInfo;
        private int lineInfo;

        internal textWithContext(RootedFilePath fileName, string content)
        {
            isLibFile = FourslashTest.isLibFile(fileName.AsString());
            this.fileName = fileName;
            this.content = content;
            lineStarts = LsConvUtil.ComputeLSPLineStarts(content);
            converters = new testConverters(_ => lineStarts);
            readableContents.Append("// === ").Append(fileName.AsString()).Append(" ===");
        }

        public RootedFilePath FileName() => fileName;

        public RootedFilePath OriginalFileName() => fileName;

        public string Text() => content;

        public string OriginalText() => content;

        public SpanMapping.SpanMap? SpanMap() => null;

        internal void add(baselineDetail? detail)
        {
            if (newContent.Length == 0 && detail is null) throw new InvalidOperationException("Unsupported");
            if (detail is null || !detail.isEnd)
            {
                // Calculate pos to location number of lines
                int posLineIndex = lineInfo;
                if (posInfo != pos) posLineIndex = lineStarts.ComputeIndexOfLineStart(converters.LineAndCharacterToPosition(this, pos));

                int locationLineIndex = lineStarts.LineStarts.Length - 1;
                if (detail is not null)
                {
                    locationLineIndex = lineStarts.ComputeIndexOfLineStart(converters.LineAndCharacterToPosition(this, detail.pos));
                    posInfo = detail.pos;
                    lineInfo = locationLineIndex;
                }

                int nLines = 0;
                if (newContent.Length != 0) nLines += nLinesContext + 1;
                if (detail is not null) nLines += nLinesContext + 1;
                // first nLinesContext and last nLinesContext
                if (locationLineIndex - posLineIndex > nLines)
                {
                    if (newContent.Length != 0)
                    {
                        string skippedString = isLibFile
                            ? "--- (line: --) skipped ---\n"
                            : string.Create(CultureInfo.InvariantCulture, $"--- (line: {posLineIndex + nLinesContext + 1}) skipped ---");

                        readableContents.Append('\n');
                        readableJsoncBaseline(newContent + sliceOfContent(getIndex(pos), lineStarts.LineStarts[posLineIndex + nLinesContext]) + skippedString);

                        if (detail is not null) readableContents.Append('\n');
                        newContent.Clear();
                    }
                    if (detail is not null)
                    {
                        if (isLibFile) newContent.Append("--- (line: --) skipped ---\n");
                        else newContent.Append(CultureInfo.InvariantCulture, $"--- (line: {locationLineIndex - nLinesContext + 1}) skipped ---\n");
                        newContent.Append(sliceOfContent(lineStarts.LineStarts[locationLineIndex - nLinesContext + 1], getIndex(detail.pos)));
                    }
                    return;
                }
            }
            newContent.Append(sliceOfContent(getIndex(pos), detail is null ? content.Length : getIndex(detail.pos)));
        }

        internal void readableJsoncBaseline(string text)
        {
            string[] lines = splitLines(text);
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) readableContents.Append('\n');
                readableContents.Append("// ").Append(lines[i]);
            }
        }

        private int getIndex(Position position) => converters.LineAndCharacterToPosition(this, position);

        private string sliceOfContent(int start, int end) => start > end ? "" : content[start..Math.Min(end, content.Length)];
    }

    /// <summary>Go: <c>[]markerAndItem[T]</c> with its JSON form.</summary>
    private sealed class markersAndItems<TItem>(FourslashTest f) : ILspWritable where TItem : class, ILspWritable
    {
        internal readonly List<(Marker marker, TItem? item)> Items = [];

        public void Write(LspWriter w)
        {
            // An array of objects with the names that Go's encoder uses; Marker has no JSON names of its own.
            w.Array([.. Items.ConvertAll(pair => new markerEntry(f, pair.marker, pair.item))]);
        }

        internal string ToJson() => LspJson.MarshalIndent(this, "  ");

        private sealed class markerEntry(FourslashTest f, Marker marker, TItem? item) : ILspWritable
        {
            public void Write(LspWriter w)
            {
                w.BeginObject();
                w.Name("\"marker\":"u8);
                w.BeginObject();
                w.Name("\"Position\":"u8);
                // UTF16: Go writes the position in bytes.
                w.Integer(Encoding.UTF8.GetByteCount(f.getScriptInfo(marker.fileName).content.AsSpan(0, marker.Position)));
                w.Name("\"LSPosition\":"u8);
                marker.LSPosition.Write(w);
                w.Name("\"Name\":"u8);
                if (marker.Name is null) w.Null();
                else w.String(marker.Name);
                w.Name("\"Data\":"u8);
                w.Any(marker.Data?.Values ?? []);
                w.EndObject();
                w.Name("\"item\":"u8);
                w.Value(item);
                w.EndObject();
            }
        }
    }

    /// <summary>The answers at all named markers (Go: <c>core.MapFiltered(f.Markers(), ...)</c>).</summary>
    private markersAndItems<TItem> forNamedMarkers<TItem>(Func<Marker, TItem?> request) where TItem : class, ILspWritable
    {
        var result = new markersAndItems<TItem>(this);
        foreach (Marker marker in Markers())
        {
            if (marker.Name is not null) result.Items.Add((marker, request(marker)));
        }
        return result;
    }

    private string annotateContentWithTooltips<TItem>(T t, markersAndItems<TItem> markersAndItems, string opName,
        Func<TItem?, Range?> getRange, Func<TItem, IReadOnlyList<string>?> getTooltipLines) where TItem : class, ILspWritable
    {
        string barWithGutter = "| " + new string('-', 70);

        // sort by file, then *backwards* by position in the file
        // so we can insert multiple times on a line without counting.
        var sorted = new List<(Marker marker, TItem? item)>(markersAndItems.Items);
        GoSort.SortStableFunc(sorted, static (a, b) =>
        {
            int c = a.marker.FileName().Compare(b.marker.FileName());
            return c != 0 ? c : -a.marker.Position.CompareTo(b.marker.Position);
        });

        var filesToLines = new OrderedMap<RootedFilePath, List<string>>();
        foreach ((Marker marker, TItem? item) in sorted)
        {
            Range textRange = getRange(item) ?? new Range(marker.LSPosition, marker.LSPosition with { Character = marker.LSPosition.Character + 1 });
            if (textRange.Start.Line != textRange.End.Line) t.Fatal($"Expected text range to be on a single line, got {textRange}");
            string underline = new string(' ', (int)textRange.Start.Character) + new string('^', (int)(textRange.End.Character - textRange.Start.Character));

            RootedFilePath fileName = marker.FileName();
            (List<string>? lines, bool ok) = filesToLines.Get(fileName);
            if (!ok) filesToLines.Set(fileName, lines = [.. splitLines(getScriptInfo(fileName).content)]);

            IReadOnlyList<string>? tooltipLines = item is null ? null : getTooltipLines(item);
            if (tooltipLines is null or { Count: 0 }) tooltipLines = [$"No {opName} at /*{marker.Name}*/."];

            var linesToInsert = new List<string> { underline, barWithGutter };
            foreach (string line in tooltipLines) linesToInsert.Add("| " + line);
            linesToInsert.Add(barWithGutter);
            lines!.InsertRange((int)textRange.Start.Line + 1, linesToInsert);
        }

        var builder = new StringBuilder();
        bool seenFirst = false;
        foreach ((RootedFilePath fileName, List<string> lines) in filesToLines.Entries())
        {
            builder.Append("=== ").Append(fileName.AsString()).Append(" ===\n");
            foreach (string line in lines) builder.Append("// ").Append(line).Append('\n');

            if (seenFirst) builder.Append("\n\n");
            else seenFirst = true;
        }
        return builder.ToString();
    }

    private static string codeFence(string lang, string code) => "```" + lang + "\n" + code + "\n```";

    private static string symbolInformationToData(SymbolInformation symbol) => $"{{| name: {symbol.Name}, kind: {symbol.Kind.String()} |}}";
}
