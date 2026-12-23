// Ported from TypeScript v7.1.2: tsc/internal/fourslash/fourslash.go (diagnostics)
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
    private static readonly string[] diagnosticsIgnoreOpts = ["Severity", "Source", "RelatedInformation"];

    public void VerifyDiagnostics(T t, Diagnostic[]? expected) => verifyDiagnostics(t, expected, static _ => true);

    /// <summary>Similar to <see cref="VerifyDiagnostics"/>, but excludes suggestion diagnostics returned from server.</summary>
    public void VerifyNonSuggestionDiagnostics(T t, Diagnostic[]? expected) => verifyDiagnostics(t, expected, static d => !isSuggestionDiagnostic(d));

    /// <summary>Similar to <see cref="VerifyDiagnostics"/>, but includes only suggestion diagnostics returned from server.</summary>
    public void VerifySuggestionDiagnostics(T t, Diagnostic[]? expected) => verifyDiagnostics(t, expected, isSuggestionDiagnostic);

    private void verifyDiagnostics(T t, Diagnostic[]? expected, Predicate<Diagnostic> filterDiagnostics)
    {
        Diagnostic[] actualDiagnostics = Array.FindAll(getDiagnostics(t, activeFilename), filterDiagnostics);
        expected ??= [];
        foreach (Diagnostic diag in expected)
        {
            if (diag.Range != default) continue;
            List<RangeMarker> rangesInFile = getRangesInFile(activeFilename);
            if (rangesInFile.Count == 0) t.Fatal($"No ranges found in file {activeFilename.AsString()} to assign to diagnostic with empty range");
            // DIVERGENCE: Go changes a copy. The tests write the diagnostics in the call, so nobody sees the difference.
            diag.Range = rangesInFile[0].LSRange;
        }
        assertDeepEqual(t, actualDiagnostics, expected, "Diagnostics do not match expected", diagnosticsIgnoreOpts);
    }

    private Diagnostic[] getDiagnostics(T t, RootedFilePath fileName) =>
        sendRequest(t, Methods.TextDocumentDiagnosticInfo, new DocumentDiagnosticParams { TextDocument = documentOf(fileName) })
            .FullDocumentDiagnosticReport?.Items ?? [];

    private static bool isSuggestionDiagnostic(Diagnostic diag) => diag.Severity == DiagnosticSeverity.Hint;

    public void VerifyBaselineNonSuggestionDiagnostics(T t)
    {
        var diagnostics = new List<fourslashDiagnostic>();
        var files = new List<Baselines.Harness.TestFile>();
        foreach ((RootedFilePath fileName, scriptInfo script) in new Dictionary<RootedFilePath, scriptInfo>(scriptInfos))
        {
            if (fileName.HasJSONFileExtension()) continue;
            files.Add(testFileOf(script));
            foreach (Diagnostic d in getDiagnostics(t, fileName))
            {
                if (!isSuggestionDiagnostic(d)) diagnostics.Add(toDiagnostic(script, d));
            }
        }
        GoSort.SortFunc(files, static (a, b) => StringUtil.CompareCodePoints(a.UnitName, b.UnitName));
        string result = Baselines.TsBaseline.ErrorBaseline.GetErrorBaseline(files, [.. diagnostics], fourslashDiagnostic.compareDiagnostics, pretty: false);
        addResultToBaseline(t, nonSuggestionDiagnosticsCmd, result);
    }

    private static Baselines.Harness.TestFile testFileOf(scriptInfo script) => new() { UnitName = script.fileName.AsString(), Content = script.content };

    private fourslashDiagnostic toDiagnostic(scriptInfo scriptInfo, Diagnostic lspDiagnostic)
    {
        DiagnosticMessages.Category category = lspDiagnostic.Severity switch
        {
            DiagnosticSeverity.Warning => DiagnosticMessages.Category.Warning,
            DiagnosticSeverity.Information => DiagnosticMessages.Category.Message,
            DiagnosticSeverity.Hint => DiagnosticMessages.Category.Suggestion,
            _ => DiagnosticMessages.Category.Error,
        };
        int code = lspDiagnostic.Code!.Value.Integer!.Value;

        var relatedDiagnostics = new List<fourslashDiagnostic>();
        foreach (DiagnosticRelatedInformation info in lspDiagnostic.RelatedInformation ?? [])
        {
            if (getScriptInfo(info.Location.Uri.FileName()) is { } relatedScriptInfo)
            {
                relatedDiagnostics.Add(new fourslashDiagnostic(new fourslashDiagnosticFile(relatedScriptInfo),
                    fromLSPRange(relatedScriptInfo, info.Location.Range), code, category, info.Message, []));
            }
        }
        return new fourslashDiagnostic(new fourslashDiagnosticFile(scriptInfo), fromLSPRange(scriptInfo, lspDiagnostic.Range), code, category,
            lspDiagnostic.Message.AsString(), [.. relatedDiagnostics]);
    }

    private sealed class fourslashDiagnosticFile(scriptInfo script) : DiagnosticWriter.FileLike
    {
        private int[]? ecmaLineMap;

        public RootedFilePath FileName() => script.fileName;

        public RootedFilePath OriginalFileName() => script.fileName;

        public string Text() => script.content;

        public string OriginalText() => script.content;

        public SpanMapping.SpanMap? SpanMap() => null;

        public int[] ECMALineMap() => ecmaLineMap ??= CoreUtil.ComputeECMALineStarts(script.content);
    }

    private sealed class fourslashDiagnostic(fourslashDiagnosticFile file, TextRange loc, int code, DiagnosticMessages.Category category, string message,
        fourslashDiagnostic[] relatedDiagnostics) : DiagnosticWriter.IDiagnostic
    {
        public DiagnosticWriter.FileLike File() => file;

        public int Pos() => loc.Pos;

        public int End() => loc.End;

        public int Len() => loc.Len;

        public int Code() => code;

        public DiagnosticMessages.Category Category() => category;

        public string Source() => "";

        public string Localize(Localization.Locale locale) => message;

        public DiagnosticWriter.IDiagnostic[]? MessageChain() => null;

        public DiagnosticWriter.IDiagnostic[] RelatedInformation() => relatedDiagnostics;

        internal static int compareDiagnostics(fourslashDiagnostic d1, fourslashDiagnostic d2)
        {
            int c = d1.File().FileName().Compare(d2.File().FileName());
            if (c == 0) c = d1.Pos() - d2.Pos();
            if (c == 0) c = d1.End() - d2.End();
            if (c == 0) c = d1.Code() - d2.Code();
            if (c == 0) c = StringUtil.CompareCodePoints(d1.Localize(default), d2.Localize(default));
            fourslashDiagnostic[] related1 = d1.related, related2 = d2.related;
            if (c == 0) c = related2.Length - related1.Length;
            for (int i = 0; c == 0 && i < related1.Length; i++) c = compareDiagnostics(related1[i], related2[i]);
            return c;
        }

        private fourslashDiagnostic[] related => relatedDiagnostics;
    }

    internal static bool isLibFile(string fileName)
    {
        string baseName = TsPathUtil.GetBaseFileName(fileName);
        return baseName.StartsWith("lib.", StringComparison.Ordinal) && baseName.EndsWith(".d.ts", StringComparison.Ordinal);
    }

    /// <summary>Verifies that the current file has the expected number of errors (not suggestions).</summary>
    public void VerifyNumberOfErrorsInCurrentFile(T t, int expectedCount)
    {
        Diagnostic[] errors = Array.FindAll(getDiagnostics(t, activeFilename), static d => !isSuggestionDiagnostic(d));
        if (errors.Length != expectedCount) t.Fatal($"Expected {expectedCount} errors in current file, but got {errors.Length}: {messagesOf(errors)}");
    }

    private static string messagesOf(Diagnostic[] errors) => "[" + string.Join(", ", Array.ConvertAll(errors, static err => err.Message.AsString())) + "]";

    /// <summary>Verifies that no errors exist in any open files.</summary>
    public void VerifyNoErrors(T t)
    {
        foreach (RootedFilePath fileName in new List<RootedFilePath>(openFiles))
        {
            Diagnostic[] errors = Array.FindAll(getDiagnostics(t, fileName), static d => !isSuggestionDiagnostic(d));
            if (errors.Length > 0) t.Fatal($"Expected no errors but found {errors.Length} in {fileName.AsString()}: {messagesOf(errors)}");
        }
    }

    /// <summary>Verifies that an error with the given code exists at the given range.</summary>
    public void VerifyErrorExistsAtRange(T t, RangeMarker rangeMarker, int code, string message)
    {
        foreach (Diagnostic diag in getDiagnostics(t, rangeMarker.FileName()))
        {
            if (diag.Code?.Integer == code && diag.Range == rangeMarker.LSRange)
            {
                // If message is provided, verify it matches
                if (message != "" && diag.Message.AsString() != message)
                {
                    t.Fatal($"Error at range has code {code} but message mismatch. Expected: {Strconv.Quote(message)}, Got: {Strconv.Quote(diag.Message.AsString())}");
                }
                return;
            }
        }
        t.Fatal($"Expected error with code {code} at range {rangeMarker.LSRange} but it was not found");
    }

    /// <summary>Verifies that an error exists between the two markers.</summary>
    public void VerifyErrorExistsBetweenMarkers(T t, string startMarkerName, string endMarkerName)
    {
        Marker startMarker = markerNamed(t, startMarkerName);
        Marker endMarker = markerNamed(t, endMarkerName);
        if (startMarker.FileName() != endMarker.FileName()) t.Fatal($"Markers '{startMarkerName}' and '{endMarkerName}' are in different files");
        if (!errorExists(t, startMarker.FileName(), range => range.Pos >= startMarker.Position && range.End <= endMarker.Position))
        {
            t.Fatal($"Expected error between markers '{startMarkerName}' and '{endMarkerName}' but none was found");
        }
    }

    /// <summary>Verifies that an error exists after the given marker, or the current position if the name is empty.</summary>
    public void VerifyErrorExistsAfterMarker(T t, string markerName)
    {
        (RootedFilePath fileName, int markerPos) = positionOfMarker(t, markerName);
        if (!errorExists(t, fileName, range => range.Pos >= markerPos)) t.Fatal($"Expected error after marker '{markerName}' but none was found");
    }

    /// <summary>Verifies that an error exists before the given marker, or the current position if the name is empty.</summary>
    public void VerifyErrorExistsBeforeMarker(T t, string markerName)
    {
        (RootedFilePath fileName, int markerPos) = positionOfMarker(t, markerName);
        if (!errorExists(t, fileName, range => range.End <= markerPos)) t.Fatal($"Expected error before marker '{markerName}' but none was found");
    }

    private (RootedFilePath, int) positionOfMarker(T t, string markerName)
    {
        if (markerName == "") return (activeFilename, converters.LineAndCharacterToPosition(getScriptInfo(activeFilename), currentCaretPosition));
        Marker marker = markerNamed(t, markerName);
        return (marker.FileName(), marker.Position);
    }

    private bool errorExists(T t, RootedFilePath fileName, Predicate<TextRange> isInPlace)
    {
        scriptInfo script = getScriptInfo(fileName);
        return Array.Exists(getDiagnostics(t, fileName), diag => !isSuggestionDiagnostic(diag) && isInPlace(new TextRange(
            converters.LineAndCharacterToPosition(script, diag.Range.Start),
            converters.LineAndCharacterToPosition(script, diag.Range.End))));
    }
}
