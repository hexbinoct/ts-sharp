// Ported from TypeScript v7.1.2: tsc/internal/fourslash/fourslash.go (editing and formatting)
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
    public void FormatDocument(T t, string filename)
    {
        RootedFilePath fileName = filename == "" ? activeFilename : TsPathUtil.ToRootedFilePath(filename, rootDir);
        TextEditsOrNull result = sendRequest(t, Methods.TextDocumentFormattingInfo, new DocumentFormattingParams
        {
            TextDocument = documentOf(fileName),
            Options = userPreferences.FormatCodeSettings.ToLSFormatOptions(),
        });
        if (result.TextEdits is not null) applyTextEdits(t, result.TextEdits);
    }

    public void FormatSelection(T t, string startMarkerName, string endMarkerName)
    {
        Marker startMarker = markerNamed(t, startMarkerName);
        Marker endMarker = markerNamed(t, endMarkerName);
        if (startMarker.FileName() != endMarker.FileName()) t.Fatal($"Markers '{startMarkerName}' and '{endMarkerName}' are in different files");
        formatRange(t, startMarker.FileName(), new Range(startMarker.LSPosition, endMarker.LSPosition));
    }

    private void formatRange(T t, RootedFilePath fileName, Range range, bool baselineProjects = true)
    {
        TextEditsOrNull result = sendRequest(t, Methods.TextDocumentRangeFormattingInfo, new DocumentRangeFormattingParams
        {
            TextDocument = documentOf(fileName),
            Range = range,
            Options = userPreferences.FormatCodeSettings.ToLSFormatOptions(),
        }, baselineProjects);
        if (result.TextEdits is not null) applyTextEdits(t, result.TextEdits);
    }

    public void VerifyCurrentFileContent(T t, string expectedContent) => Assert.Equal(t, getScriptInfo(activeFilename).content, expectedContent);

    public void VerifyCurrentLineContent(T t, string expectedContent) =>
        Assert.Equal(t, getScriptInfo(activeFilename).GetLineContent((int)currentCaretPosition.Line), expectedContent, "line content");

    /// <summary>Go: not implemented either.</summary>
    public void VerifyIndentation(T t, int numSpaces)
    {
    }

    /// <summary>Insert text at the current caret position.</summary>
    public void Insert(T t, string text)
    {
        baselineState();
        typeText(t, text);
    }

    /// <summary>Insert text and a new line at the current caret position.</summary>
    public void InsertLine(T t, string text) => Insert(t, text + "\n");

    /// <summary>Removes the text at the current caret position as if the user pressed backspace <paramref name="count"/> times.</summary>
    public void Backspace(T t, int count)
    {
        scriptInfo script = getScriptInfo(activeFilename);
        int offset = converters.LineAndCharacterToPosition(script, currentCaretPosition);
        baselineState();
        for (int i = 0; i < count; i++)
        {
            offset--;
            editScriptAndUpdateMarkers(t, activeFilename, offset, offset + 1, "");
            currentCaretPosition = converters.PositionToLineAndCharacter(script, offset);
            // Don't need to examine formatting because there are no formatting changes on backspace.
        }
    }

    /// <summary>Removes the text at the current caret position as if the user pressed delete <paramref name="count"/> times.</summary>
    public void DeleteAtCaret(T t, int count)
    {
        int offset = converters.LineAndCharacterToPosition(getScriptInfo(activeFilename), currentCaretPosition);
        baselineState();
        for (int i = 0; i < count; i++)
        {
            // Position stays the same after delete (unlike backspace)
            editScriptAndUpdateMarkers(t, activeFilename, offset, offset + 1, "");
        }
    }

    /// <summary>Enters text as if the user had pasted it.</summary>
    public void Paste(T t, string text)
    {
        scriptInfo script = getScriptInfo(activeFilename);
        int start = converters.LineAndCharacterToPosition(script, currentCaretPosition);
        baselineState();
        editScriptAndUpdateMarkers(t, activeFilename, start, start, text);

        // post-paste fomatting
        if (stateEnableFormatting)
        {
            formatRange(t, activeFilename, new Range(currentCaretPosition, converters.PositionToLineAndCharacter(script, start + text.Length)), baselineProjects: false);
        }
    }

    /// <summary>Selects a line and replaces it with a new text.</summary>
    public void ReplaceLine(T t, int lineIndex, string text)
    {
        baselineState();
        scriptInfo script = getScriptInfo(activeFilename);
        int[] lineStarts = script.lineMap.LineStarts;
        int end = lineIndex + 1 >= lineStarts.Length ? script.content.Length : lineStarts[lineIndex + 1] - 1;
        goToPosition(converters.PositionToLineAndCharacter(script, lineStarts[lineIndex]));
        selectionEnd = converters.PositionToLineAndCharacter(script, end);
        typeText(t, text);
    }

    private TextRange getSelection()
    {
        scriptInfo script = getScriptInfo(activeFilename);
        return new TextRange(
            converters.LineAndCharacterToPosition(script, currentCaretPosition),
            converters.LineAndCharacterToPosition(script, selectionEnd ?? currentCaretPosition));
    }

    private void sortByStart(TextEdit[] edits)
    {
        scriptInfo script = getScriptInfo(activeFilename);
        GoSort.SortFunc<TextEdit>(edits, (a, b) =>
            converters.LineAndCharacterToPosition(script, a.Range.Start) - converters.LineAndCharacterToPosition(script, b.Range.Start));
    }

    /// <summary>Updates <c>currentCaretPosition</c>.</summary>
    private int applyTextEdits(T t, TextEdit[] edits)
    {
        scriptInfo script = getScriptInfo(activeFilename);
        sortByStart(edits);

        int totalOffset = 0;
        int caret = converters.LineAndCharacterToPosition(script, currentCaretPosition);
        // Apply edits in reverse order to avoid affecting the positions of earlier edits.
        for (int i = edits.Length - 1; i >= 0; i--)
        {
            TextEdit edit = edits[i];
            int start = converters.LineAndCharacterToPosition(script, edit.Range.Start);
            int end = converters.LineAndCharacterToPosition(script, edit.Range.End);
            editScriptAndUpdateMarkers(t, activeFilename, start, end, edit.NewText);

            int delta = edit.NewText.Length - (end - start);
            if (start <= caret)
            {
                if (end <= caret)
                {
                    // The entirety of the edit span falls before the caret position, shift the caret accordingly
                    caret += delta;
                }
                else
                {
                    // The span being replaced includes the caret position, place the caret at the beginning of the span
                    caret = start;
                }
            }
            totalOffset += delta;
        }
        currentCaretPosition = converters.PositionToLineAndCharacter(script, caret);
        return totalOffset;
    }

    public void Replace(T t, int start, int length, string text)
    {
        baselineState();
        editScriptAndUpdateMarkers(t, activeFilename, start, start + length, text);
    }

    /// <summary>Inserts the text currently at the caret position character by character, as if the user typed it.</summary>
    private void typeText(T t, string text)
    {
        // temprorary -- this disables tests failing if format crashes; this unblocks unrelated tests such as codefixes
        reportFormatOnTypeCrash = false;

        scriptInfo script = getScriptInfo(activeFilename);
        TextRange selection = getSelection();
        editScriptAndUpdateMarkers(t, activeFilename, selection.Pos, selection.End, "");

        int offset = converters.LineAndCharacterToPosition(script, currentCaretPosition);
        foreach (Rune r in text.EnumerateRunes())
        {
            editScriptAndUpdateMarkers(t, activeFilename, offset, offset, r.ToString());

            offset += r.Utf16SequenceLength;
            currentCaretPosition = converters.PositionToLineAndCharacter(script, offset);

            // Handle post-keystroke formatting
            if (stateEnableFormatting)
            {
                TextEditsOrNull result = sendRequest(t, Methods.TextDocumentOnTypeFormattingInfo, new DocumentOnTypeFormattingParams
                {
                    TextDocument = activeDocument(),
                    Position = currentCaretPosition,
                    Ch = r.ToString(),
                    Options = userPreferences.FormatCodeSettings.ToLSFormatOptions(),
                }, baselineProjects: false);
                if (result.TextEdits is not null) offset += applyTextEdits(t, result.TextEdits);
            }
        }
        reportFormatOnTypeCrash = true;
    }

    /// <summary>
    /// Edits the script and updates marker and range positions accordingly. This does not update the current caret position.
    /// </summary>
    private void editScriptAndUpdateMarkers(T t, RootedFilePath fileName, int editStart, int editEnd, string newText) =>
        editScriptAndUpdateMarkersWorker(t, fileName, [new TextChange(new TextRange(editStart, editEnd), newText)]);

    private void editScriptAndUpdateMarkersWorker(T t, RootedFilePath fileName, TextChange[] changes)
    {
        // Sort changes by position (ascending) so we can apply in reverse
        var sortedChanges = (TextChange[])changes.Clone();
        GoSort.SortFunc<TextChange>(sortedChanges, static (a, b) => a.TextRange.Pos - b.TextRange.Pos);

        // Apply changes in reverse order to preserve positions of earlier changes
        for (int i = sortedChanges.Length - 1; i >= 0; i--)
        {
            TextChange change = sortedChanges[i];
            int editStart = change.TextRange.Pos;
            int editEnd = change.TextRange.End;
            scriptInfo script = editScript(t, fileName, change);
            foreach (Marker marker in testData.Markers)
            {
                if (marker.FileName() == fileName)
                {
                    marker.Position = updatePosition(marker.Position, editStart, editEnd, change.NewText.Length);
                    marker.LSPosition = converters.PositionToLineAndCharacter(script, marker.Position);
                }
            }
            foreach (RangeMarker rangeMarker in testData.Ranges)
            {
                if (rangeMarker.FileName() == fileName)
                {
                    rangeMarker.Range = new TextRange(
                        updatePosition(rangeMarker.Range.Pos, editStart, editEnd, change.NewText.Length),
                        updatePosition(rangeMarker.Range.End, editStart, editEnd, change.NewText.Length));
                    rangeMarker.LSRange = converters.ToLSPRange(script, rangeMarker.Range);
                }
            }
        }
        rangesByText = null;
    }

    /// <summary>Go: <c>updatePosition</c> and <c>updatePositionForTextEdit</c>. -1 marks a position inside the edit as invalid.</summary>
    private static int updatePosition(int pos, int editStart, int editEnd, int newTextLength)
    {
        if (pos <= editStart) return pos;
        return pos < editEnd ? -1 : pos + newTextLength - (editEnd - editStart);
    }

    private TextRange fromLSPRange(scriptInfo script, Range r)
    {
        MappedSpan<Script>[] ranges = converters.Converters.FromLSPRange<Script>(script, r, SpanMapping.Feature.All);
        return ranges.Length == 1 ? ranges[0].Span : default;
    }

    private scriptInfo editScript(T t, RootedFilePath fileName, TextChange change)
    {
        scriptInfo script = getOrLoadScriptInfo(fileName) ?? throw new InvalidOperationException($"Script info for file {fileName.AsString()} not found");
        Range changeRange = converters.ToLSPRange(script, change.TextRange);
        script.editContent(change);
        // DIVERGENCE: a dynamic file is not in the file system. (Go writes it there, under a name that nothing asks for.)
        if (!fileName.IsDynamic() && vfs.WriteFile(fileName, script.content) is { } err) t.Fatal($"failed to write to VFS for {fileName.AsString()}: {err.Message}");
        sendNotification(Methods.TextDocumentDidChangeInfo, new DidChangeTextDocumentParams
        {
            TextDocument = new VersionedTextDocumentIdentifier { Uri = LsConvUtil.FileNameToDocumentURI(fileName), Version = script.version },
            ContentChanges = [new TextDocumentContentChangePartial { Range = changeRange, Text = change.NewText }],
        });
        return script;
    }

    private MultiMap<string, RangeMarker> getRangesByText()
    {
        if (rangesByText is not null) return rangesByText;
        rangesByText = new MultiMap<string, RangeMarker>();
        foreach (RangeMarker r in testData.Ranges) rangesByText.Add(getRangeText(r), r);
        return rangesByText;
    }

    public RangesByText GetRangesByText() => new(getRangesByText());

    /// <summary>Go: <c>collections.MultiMap</c>, whose Get gives a slice.</summary>
    internal readonly struct RangesByText(MultiMap<string, RangeMarker> ranges)
    {
        public RangeMarker[] Get(string text) => [.. ranges.Get(text) ?? []];
    }

    private string getRangeText(RangeMarker r) => getScriptInfo(r.FileName()).content[r.Range.Pos..r.Range.End];
}
