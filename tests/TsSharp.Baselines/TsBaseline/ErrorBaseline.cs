// Ported from TypeScript v7.1.2: tsc/internal/testutil/tsbaseline/error_baseline.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using TsSharp.Ast;
using TsSharp.Baselines.Harness;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.DiagnosticWriter;
using TsSharp.Localization;
using TsSharp.TsPath;
using static TsSharp.Baselines.TsBaseline.TsBaselineUtil;

namespace TsSharp.Baselines.TsBaseline;

public static partial class ErrorBaseline
{
    private static readonly FormattingOptions s_formatOpts = new() { NewLine = HarnessNewLine };

    // error_baseline.go: diagnosticsLocationPrefix = `(?im)^(lib.*\.d\.ts)\(\d+,\d+\)` (RE2 \d is ASCII)
    [GeneratedRegex(@"^(lib.*\.d\.ts)\([0-9]+,[0-9]+\)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex DiagnosticsLocationPrefix();

    // error_baseline.go: diagnosticsLocationPattern = `(?i)(lib.*\.d\.ts):\d+:\d+`
    [GeneratedRegex(@"(lib.*\.d\.ts):[0-9]+:[0-9]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiagnosticsLocationPattern();

    /// <summary>error_baseline.go: DoErrorBaseline. Returns the baseline text, or null for NoContent.</summary>
    public static string? DoErrorBaseline(List<TestFile> inputFiles, Diagnostic[] errors, bool pretty)
    {
        if (errors.Length == 0) return null;
        // (Go then fails the test, after baselining, if a diagnostic has code -1.)
        return GetErrorBaseline(inputFiles, DiagnosticWriterUtil.WrapASTDiagnostics(errors), pretty);
    }

    private static string MinimalDiagnosticsToString(IDiagnostic[] diagnostics, bool pretty)
    {
        var output = new StringWriter();
        if (pretty)
        {
            DiagnosticWriterUtil.FormatDiagnosticsWithColorAndContext(output, diagnostics, s_formatOpts);
        }
        else
        {
            DiagnosticWriterUtil.WriteFormatDiagnostics(output, diagnostics, s_formatOpts);
        }
        return output.ToString();
    }

    /// <summary>error_baseline.go: GetErrorBaseline (with T = *ASTDiagnostic and CompareASTDiagnostics).</summary>
    public static string GetErrorBaseline(List<TestFile> inputFiles, ASTDiagnostic[] diagnostics, bool pretty) =>
        GetErrorBaseline(inputFiles, diagnostics, DiagnosticWriterUtil.CompareASTDiagnostics, pretty);

    /// <summary>error_baseline.go: GetErrorBaseline.</summary>
    public static string GetErrorBaseline<T>(List<TestFile> inputFiles, T[] diagnostics, Comparison<T> compareDiagnostics, bool pretty) where T : class, IDiagnostic
    {
        List<string> outputLines = IterateErrorBaseline(inputFiles, diagnostics, compareDiagnostics, pretty);
        if (pretty)
        {
            var summaryBuilder = new StringWriter();
            DiagnosticWriterUtil.WriteErrorSummaryText(summaryBuilder, DiagnosticWriterUtil.ToDiagnostics<T>(diagnostics), s_formatOpts);
            string summary = RemoveTestPathPrefixes(summaryBuilder.ToString(), false);
            outputLines.Add(summary);
        }
        return string.Concat(outputLines);
    }

    private static List<string> IterateErrorBaseline<T>(List<TestFile> inputFiles, T[] inputDiagnostics, Comparison<T> compareDiagnostics, bool pretty) where T : class, IDiagnostic
    {
        var diagnostics = (T[])inputDiagnostics.Clone();
        GoSort.SortFunc<T>(diagnostics, compareDiagnostics);

        var outputLines = new StringBuilder();
        // Count up all errors that were found in files other than lib.d.ts so we don't miss any
        int totalErrorsReportedInNonLibraryNonTsconfigFiles = 0;
        int errorsReported = 0;
        bool firstLine = true;
        string NewLine()
        {
            if (firstLine)
            {
                firstLine = false;
                return "";
            }
            return "\r\n";
        }

        var result = new List<string>();

        void OutputErrorText(IDiagnostic diag)
        {
            string message = DiagnosticWriterUtil.FlattenDiagnosticMessage(diag, HarnessNewLine, Locale.Default);
            var errLines = new List<string>();
            foreach (string rawLine in RemoveTestPathPrefixes(message, false).Split('\n'))
            {
                string line = rawLine.EndsWith('\r') ? rawLine[..^1] : rawLine;
                if (line.Length == 0) continue;
                errLines.Add("!!! " + diag.Category().Name() + " TS" + diag.Code().ToString(CultureInfo.InvariantCulture) + ": " + line);
            }
            foreach (IDiagnostic info in diag.RelatedInformation() ?? [])
            {
                string location = "";
                if (info.File() != null)
                {
                    location = " " + FormatLocation(info.File()!, info.Pos(), s_formatOpts, static (output, text, formatStyle) => output.Write(text));
                }
                location = RemoveTestPathPrefixes(location, false);
                if (location.Length > 0 && IsDefaultLibraryFile(info.File()!.FileName().AsString()))
                {
                    location = DiagnosticsLocationPattern().Replace(location, "$1:--:--");
                }
                errLines.Add("!!! related TS" + info.Code().ToString(CultureInfo.InvariantCulture) + location + ": " + DiagnosticWriterUtil.FlattenDiagnosticMessage(info, HarnessNewLine, Locale.Default));
            }
            foreach (string e in errLines)
            {
                outputLines.Append(NewLine());
                outputLines.Append(e);
            }
            errorsReported++;
            // do not count errors from lib.d.ts here, they are computed separately as numLibraryDiagnostics
            if (diag.File() == null || !IsDefaultLibraryFile(diag.File()!.FileName().AsString()) && !IsTsConfigFile(diag.File()!.FileName().AsString()))
            {
                totalErrorsReportedInNonLibraryNonTsconfigFiles++;
            }
        }

        string topDiagnostics = MinimalDiagnosticsToString(DiagnosticWriterUtil.ToDiagnostics<T>(diagnostics), pretty);
        topDiagnostics = RemoveTestPathPrefixes(topDiagnostics, false);
        topDiagnostics = DiagnosticsLocationPrefix().Replace(topDiagnostics, "$1(--,--)");
        result.Add(topDiagnostics + HarnessNewLine + HarnessNewLine);

        // Report global errors
        foreach (T error in diagnostics)
        {
            if (error.File() == null) OutputErrorText(error);
        }
        result.Add(outputLines.ToString());
        outputLines.Clear();
        errorsReported = 0;

        // 'merge' the lines of each input file with any errors associated with it
        var dupeCase = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (TestFile inputFile in inputFiles)
        {
            // Filter down to the errors in the file
            var fileErrors = new List<T>();
            foreach (T e in diagnostics)
            {
                if (e.File() != null && TsPathUtil.ComparePaths(
                        RemoveTestPathPrefixes(e.File()!.FileName().AsString(), false),
                        RemoveTestPathPrefixes(inputFile.UnitName, false),
                        TsPathUtil.CaseInsensitive) == 0)
                {
                    fileErrors.Add(e);
                }
            }

            // Header
            outputLines.Append(NewLine()).Append("==== ").Append(RemoveTestPathPrefixes(inputFile.UnitName, false))
                .Append(" (").Append(fileErrors.Count.ToString(CultureInfo.InvariantCulture)).Append(" errors) ====");

            // Make sure we emit something for every error
            int markedErrorCount = 0;
            // For each line, emit the line followed by any error squiggles matching this line
            int[] lineStarts = CoreUtil.ComputeECMALineStarts(inputFile.Content);
            string[] lines = LineDelimiter().Split(inputFile.Content);

            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                string line = lines[lineIndex];
                if (line.Length > 0 && line[^1] == '\r') line = line[..^1];
                int thisLineStart = lineStarts[lineIndex];
                int nextLineStart;
                // On the last line of the file, fake the next line start number so that we handle errors on the last character of the file correctly
                if (lineIndex == lines.Length - 1)
                {
                    nextLineStart = inputFile.Content.Length;
                }
                else
                {
                    nextLineStart = lineStarts[lineIndex + 1];
                }
                // Emit this line from the original file
                outputLines.Append(NewLine());
                outputLines.Append("    ");
                outputLines.Append(line);
                foreach (T errDiagnostic in fileErrors)
                {
                    // Does any error start or continue on to this line? Emit squiggles
                    int errStart = errDiagnostic.Pos();
                    int end = errStart + errDiagnostic.Len();
                    if (end >= thisLineStart && (errStart < nextLineStart || lineIndex == lines.Length - 1))
                    {
                        // How many characters from the start of this line the error starts at (could be positive or negative)
                        int relativeOffset = errStart - thisLineStart;
                        // How many characters of the error are on this line (might be longer than this line in reality)
                        int length = (end - errStart) - Math.Max(0, thisLineStart - errStart);
                        // Calculate the start of the squiggle
                        int squiggleStart = Math.Max(0, relativeOffset);
                        outputLines.Append(NewLine());
                        outputLines.Append("    ");
                        outputLines.Append(ReplaceNonWhitespace(line.AsSpan(0, squiggleStart)));
                        // This was `new Array(count).join("~")`; which maps 0 to "", 1 to "", 2 to "~", 3 to "~~", etc.
                        int squiggleEnd = Math.Max(squiggleStart, Math.Min(squiggleStart + length, line.Length));
                        outputLines.Append('~', RuneCount(line.AsSpan(squiggleStart, squiggleEnd - squiggleStart)));
                        // If the error ended here, or we're at the end of the file, emit its message
                        if (lineIndex == lines.Length - 1 || nextLineStart > end)
                        {
                            OutputErrorText(errDiagnostic);
                            markedErrorCount++;
                        }
                    }
                }
            }

            // (Go: assert.Check(markedErrorCount == len(fileErrors)); a failed check does not stop the baseline.)
            bool isDupe = dupeCase.ContainsKey(SanitizeTestFilePath(inputFile.UnitName));
            result.Add(outputLines.ToString());
            if (isDupe)
            {
                totalErrorsReportedInNonLibraryNonTsconfigFiles -= errorsReported;
            }
            outputLines.Clear();
            errorsReported = 0;
        }
        // (Go: assert.Check on the total number of errors.)
        _ = totalErrorsReportedInNonLibraryNonTsconfigFiles;
        return result;
    }

    private static string FormatLocation(FileLike file, int pos, FormattingOptions formatOpts, FormattedWriter writeWithStyleAndReset)
    {
        var output = new StringWriter();
        DiagnosticWriterUtil.WriteLocation(output, file, pos, formatOpts, writeWithStyleAndReset);
        return output.ToString();
    }
}
